// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace AppShelf.Shopping
{
    // Trusted adapter boundary, not a public wire format. An implementation
    // must derive Author from authenticated provenance, never from event text.
    internal interface ISharedListReplayTransport
    {
        SharedListObservation Observe();
        SharedListManifest ReadManifest();
        // Return one complete observed inventory or fail; never return a partial page.
        IList<string> Inventory();
        SharedListRecord ReadVerified(string name, int maxBytes);
        // Atomic create OR existing object, never a mutable PUT. Unknown result must throw.
        void CreateOnly(string name, byte[] bytes);
    }

    internal sealed class SharedListRecord
    {
        internal readonly string Author;
        private readonly byte[] bytes;
        internal SharedListRecord(string author, byte[] data)
        {
            if (!SharedListManifest.ValidId(author) || data == null ||
                data.Length == 0 || data.Length > EventWire.MaxBytes)
                throw new InvalidDataException("Unverified shared list object.");
            Author = author; bytes = (byte[])data.Clone();
        }
        internal byte[] CopyBytes() { return (byte[])bytes.Clone(); }
        internal int Length { get { return bytes.Length; } }
        internal bool EqualsRecord(SharedListRecord other)
        {
            return other != null && Author == other.Author && bytes.SequenceEqual(other.bytes);
        }
    }

    internal sealed class SharedListReceipt
    {
        internal readonly SharedListPin Pin;
        internal readonly IReadOnlyDictionary<string, SharedListRecord> Records;
        internal SharedListReceipt(SharedListPin pin, IDictionary<string, SharedListRecord> records)
        {
            Pin = pin;
            Records = new ReadOnlyDictionary<string, SharedListRecord>(
                new Dictionary<string, SharedListRecord>(records, StringComparer.Ordinal));
        }
    }

    internal sealed class SharedListReplayResult
    {
        internal readonly SharedListReceipt Receipt;
        internal readonly ShoppingProjection Projection;
        internal readonly IReadOnlyList<string> Confirmed;
        internal SharedListReplayResult(SharedListReceipt receipt, ShoppingProjection projection,
            IEnumerable<string> confirmed)
        {
            Receipt = receipt; Projection = projection;
            Confirmed = Array.AsReadOnly(confirmed.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }
    }

    // Caller owns persistence: compare-and-swap the same pinned generation and
    // journal revision before committing receipt/projection and clearing only
    // the confirmed (exact) pending revision. An exception is never an ack.
    internal static class SharedListReplay
    {
        private static readonly StringComparer Ordinal = StringComparer.Ordinal;

        internal static SharedListReplayResult Run(ISharedListReplayTransport transport, SharedListPin pin,
            Func<string> activeGeneration, SharedListReceipt trusted, IReadOnlyDictionary<string, byte[]> pending)
        {
            if (transport == null || pin == null || activeGeneration == null || pending == null ||
                pending.Count > ShoppingGraph.MaxEvents)
                throw new InvalidDataException("Invalid shared replay input.");
            if (trusted != null && (!SamePin(pin, trusted.Pin) || trusted.Records.Count > ShoppingGraph.MaxEvents))
                throw new InvalidDataException("Invalid shared replay receipt.");
            // Snapshot exact local bytes before I/O. Later queue edits are a
            // different revision and cannot inherit this run's acknowledgment.
            var pendingSnapshot = new Dictionary<string, SharedListRecord>(Ordinal);
            foreach (var entry in pending)
            {
                if (pendingSnapshot.Count >= ShoppingGraph.MaxEvents || !SafeName(entry.Key))
                    throw new InvalidDataException("Invalid pending operation name or count.");
                pendingSnapshot.Add(entry.Key, new SharedListRecord(pin.Actor, entry.Value));
            }
            Action<bool> guard = write => {
                string before = activeGeneration();
                if (before != pin.Generation) throw new IOException("Shared list session changed.");
                var proof = transport.Observe();
                if (proof == null || proof.Scope != pin.Scope || proof.Actor != pin.Actor ||
                    proof.Generation != before || !proof.IdentityProven || !proof.AclProven ||
                    (proof.Role != SharedListRole.Owner && proof.Role != SharedListRole.Editor &&
                     proof.Role != SharedListRole.Viewer) ||
                    write && (proof.Role == SharedListRole.Viewer || !proof.AtomicCreateProven) ||
                    before != activeGeneration())
                    throw new IOException("Shared list authorization changed or is unverified.");
                var manifest = transport.ReadManifest();
                string after = activeGeneration();
                var state = SharedListBinding.Decide(pin, manifest, proof, before);
                if (before != after || state == SharedListAccess.Refused || write && state != SharedListAccess.ReadWrite)
                    throw new IOException("Shared list authorization changed or is unverified.");
            };
            Func<string[]> listing = () => {
                guard(false);
                var names = transport.Inventory();
                guard(false);
                if (names == null || names.Count > ShoppingGraph.MaxEvents ||
                    names.Any(x => !SafeName(x)) || names.Distinct(Ordinal).Count() != names.Count)
                    throw new IOException("Shared list inventory incomplete or invalid.");
                return names.OrderBy(x => x, Ordinal).ToArray();
            };
            Func<string, SharedListRecord> read = name => {
                guard(false);
                var record = transport.ReadVerified(name, EventWire.MaxBytes);
                guard(false);
                if (record == null) throw new IOException("Shared list object or provenance unavailable.");
                return record;
            };

            if (pendingSnapshot.Count > 0) guard(true);
            var initial = listing();
            var received = new Dictionary<string, SharedListRecord>(Ordinal);
            var edits = new List<ShoppingEvent>();
            int total = 0;
            foreach (string name in initial)
            {
                var record = read(name);
                total += record.Length;
                if (total > EventWire.MaxInventory) throw new IOException("Shared list inventory over size limit.");
                edits.Add(EventWire.Read(name, record.CopyBytes(), pin.Manifest.Room));
                received.Add(name, record);
            }
            if (trusted != null)
                foreach (var previous in trusted.Records)
                {
                    SharedListRecord current;
                    if (!received.TryGetValue(previous.Key, out current) || !previous.Value.EqualsRecord(current))
                        throw new IOException("Previously verified shared operation changed or disappeared.");
                }
            ShoppingGraph.Project(pin.Manifest.Room, edits);
            var toWrite = new Dictionary<string, SharedListRecord>(Ordinal);
            foreach (var edit in pendingSnapshot)
            {
                var intended = edit.Value;
                SharedListRecord current;
                if (received.TryGetValue(edit.Key, out current))
                {
                    if (!intended.EqualsRecord(current)) throw new IOException("Shared operation identity collision.");
                    continue;
                }
                total += intended.Length;
                if (total > EventWire.MaxInventory) throw new IOException("Shared list inventory over size limit.");
                edits.Add(EventWire.Read(edit.Key, intended.CopyBytes(), pin.Manifest.Room));
                toWrite.Add(edit.Key, intended);
            }
            var projection = ShoppingGraph.Project(pin.Manifest.Room, edits);
            if (!listing().SequenceEqual(initial)) throw new IOException("Shared inventory changed; retry.");
            foreach (var edit in ShoppingGraph.PublicationOrder(pin.Manifest.Room, edits))
            {
                var name = EventWire.Prefix + edit.Id + ".json";
                SharedListRecord intended;
                if (!toWrite.TryGetValue(name, out intended)) continue;
                guard(true);
                transport.CreateOnly(name, intended.CopyBytes());
                guard(true);
                var actual = read(name);
                if (!intended.EqualsRecord(actual)) throw new IOException("Shared operation receipt differs.");
                received.Add(name, actual);
            }
            if (!listing().SequenceEqual(received.Keys.OrderBy(x => x, Ordinal)))
                throw new IOException("Shared inventory changed; retry.");
            // Revalidate content/provenance, not merely filenames, before ack.
            foreach (var entry in received)
                if (!entry.Value.EqualsRecord(read(entry.Key)))
                    throw new IOException("Shared operation changed during replay.");
            if (!listing().SequenceEqual(received.Keys.OrderBy(x => x, Ordinal)))
                throw new IOException("Shared inventory changed; retry.");
            guard(pendingSnapshot.Count > 0);
            return new SharedListReplayResult(new SharedListReceipt(pin, received), projection, pendingSnapshot.Keys);
        }

        private static bool SamePin(SharedListPin x, SharedListPin y)
        {
            return y != null && x.Scope == y.Scope && x.Actor == y.Actor && x.Generation == y.Generation &&
                x.Manifest.Room == y.Manifest.Room && x.Manifest.Owner == y.Manifest.Owner &&
                x.Manifest.Epoch == y.Manifest.Epoch;
        }

        private static bool SafeName(string value)
        {
            return value != null && value.Length == EventWire.Prefix.Length + 41 &&
                value.StartsWith(EventWire.Prefix, StringComparison.Ordinal) &&
                value.EndsWith(".json", StringComparison.Ordinal) &&
                SharedListManifest.ValidId(value.Substring(EventWire.Prefix.Length, 36));
        }
    }
}
