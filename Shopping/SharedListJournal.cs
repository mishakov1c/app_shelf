// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AppShelf.Shopping
{
    internal interface ISharedListGenerationLease
    {
        // Must serialize against EVERY owner-generation change until Dispose.
        // Null means unavailable or mismatched, and must not act as approval.
        // Acquire only under the journal lock; generation writers must not
        // hold their generation lock while trying to enter this journal.
        IDisposable TryAcquire(string expectedGeneration);
    }

    // Separate local store. Callers explicitly opt in with a verified binding;
    // nothing here discovers a provider or reads the personal lists directory.
    internal sealed class SharedListJournal
    {
        private const int Magic = 0x31534C4A, MaxJournal = 2 * EventWire.MaxInventory + 2097152;
        private static readonly UTF8Encoding Encoding = new UTF8Encoding(false, true);
        private static readonly StringComparer Ordinal = StringComparer.Ordinal;
        private readonly string path, gate, profile;
        private readonly ISharedListGenerationLease generations;

        internal SharedListJournal(string profileDirectory, ISharedListGenerationLease generations)
        {
            if (String.IsNullOrWhiteSpace(profileDirectory)) throw new ArgumentException("Shared list profile missing.");
            if (generations == null) throw new ArgumentNullException("generations");
            this.generations = generations;
            string root = Path.GetFullPath(profileDirectory);
            string directory = Path.Combine(root, "SharedLists-v1");
            path = Path.Combine(directory, "journal.dat");
            gate = Path.Combine(directory, "journal.lock");
            profile = root;
        }

        internal sealed class State
        {
            internal SharedListPin Pin;
            internal long Revision;
            internal bool Revoked, Baseline;
            // Replayed projection is fully reconstructible from anchored bytes.
            internal readonly Dictionary<string, SharedListRecord> Verified = new Dictionary<string, SharedListRecord>(Ordinal);
            internal readonly Dictionary<string, byte[]> Pending = new Dictionary<string, byte[]>(Ordinal);
            // A zero sequence denotes the imported baseline. Nonzero groups
            // are available for replay by a durable notification consumer.
            internal readonly Dictionary<string, long> ArrivedAt = new Dictionary<string, long>(Ordinal);

            internal ShoppingProjection Project()
            {
                return ShoppingGraph.Project(Pin.Manifest.Room,
                    Verified.Select(x => EventWire.Read(x.Key, x.Value.CopyBytes(), Pin.Manifest.Room)));
            }
        }

        // Consumers open only the active pinned journal, filter author == OwnActor
        // (all devices), and consume groups atomically with their own checkpoint.
        // Attribution should use projection diffs before/after each whole group;
        // raw operation arrival alone does not prove a visible change.
        internal sealed class NoticeBatch
        {
            internal readonly string Profile, Room, Generation, OwnActor;
            internal readonly long Revision;
            internal readonly ShoppingProjection Before, After;
            internal readonly IReadOnlyDictionary<string, SharedListRecord> NewRecords;
            internal NoticeBatch(string profile, State state, long revision, ShoppingProjection before,
                ShoppingProjection after, Dictionary<string, SharedListRecord> records)
            {
                Profile = profile; Room = state.Pin.Manifest.Room; Generation = state.Pin.Generation;
                OwnActor = state.Pin.Actor; Revision = revision; Before = before; After = after;
                NewRecords = new System.Collections.ObjectModel.ReadOnlyDictionary<string, SharedListRecord>(records);
            }
        }

        internal long Initialize(SharedListPin pin, SharedListManifest remote, SharedListObservation verified, Func<string> active)
        {
            if (pin == null || active == null || SharedListBinding.Decide(pin, remote, verified, active()) ==
                SharedListAccess.Refused) throw new IOException("Shared journal binding is unverified.");
            using (Lock(true))
            {
                if (File.Exists(path)) throw new IOException("Shared journal already exists.");
                RequireLive(pin, active);
                var initial = new State { Pin = pin, Revision = 1 };
                Commit(initial, active);
                return initial.Revision;
            }
        }

        internal State Snapshot(SharedListPin pin, Func<string> active)
        {
            using (Lock(false)) return RequireCurrent(pin, active);
        }

        internal long Queue(SharedListPin pin, long expectedRevision, string name, byte[] bytes, Func<string> active)
        {
            using (Lock(false))
            {
                State s = RequireCurrent(pin, active);
                RequireRevision(s, expectedRevision);
                if (bytes == null || bytes.Length == 0 || bytes.Length > EventWire.MaxBytes)
                    throw new InvalidDataException("Invalid shared operation.");
                var data = (byte[])bytes.Clone();
                EventWire.Read(name, data, pin.Manifest.Room);
                SharedListRecord old;
                byte[] queued;
                if (s.Verified.TryGetValue(name, out old))
                {
                    if (!old.EqualsRecord(new SharedListRecord(pin.Actor, data)))
                        throw new IOException("Shared operation identity conflict.");
                    return s.Revision;
                }
                if (s.Pending.TryGetValue(name, out queued))
                {
                    if (!queued.SequenceEqual(data)) throw new IOException("Shared operation identity conflict.");
                    return s.Revision;
                }
                s.Pending.Add(name, data);
                s.Revision = checked(s.Revision + 1);
                RequireLive(pin, active);
                Commit(s, active);
                return s.Revision;
            }
        }

        internal long Exchange(ISharedListReplayTransport transport, SharedListPin pin, Func<string> active)
        {
            State original = Snapshot(pin, active);
            var trusted = new SharedListReceipt(pin, original.Verified);
            if (transport == null) throw new ArgumentNullException("transport");
            var checkedTransport = new RevisionGuardedTransport(transport, () =>
            {
                using (Lock(false)) CheckRevisionAndBinding(pin, original.Revision, active);
            });
            SharedListReplayResult applied = SharedListReplay.Run(checkedTransport, pin, active, trusted, original.Pending);
            using (Lock(false))
            {
                State s = RequireCurrent(pin, active);
                RequireRevision(s, original.Revision);
                if (s.Baseline && applied.Receipt.Records.Count == s.Verified.Count && applied.Confirmed.Count == 0)
                    return s.Revision;
                s.Revision = checked(s.Revision + 1);
                foreach (var entry in applied.Receipt.Records)
                    if (!s.Verified.ContainsKey(entry.Key))
                    {
                        s.Verified.Add(entry.Key, entry.Value);
                        s.ArrivedAt.Add(entry.Key, s.Baseline ? s.Revision : 0);
                    }
                foreach (string name in applied.Confirmed)
                    if (!s.Pending.Remove(name)) throw new IOException("Shared pending revision differs.");
                s.Baseline = true;
                RequireLive(pin, active);
                Commit(s, active);
                return s.Revision;
            }
        }

        // Never hold a local journal lock during a remote operation. If a
        // revoke/race happens after a remote call has started, that call cannot
        // be undone; the next boundary and local receipt commit still refuse.
        private sealed class RevisionGuardedTransport : ISharedListReplayTransport
        {
            private readonly ISharedListReplayTransport inner;
            private readonly Action check;
            internal RevisionGuardedTransport(ISharedListReplayTransport inner, Action check)
            { this.inner = inner; this.check = check; }
            public SharedListObservation Observe() { check(); return inner.Observe(); }
            public SharedListManifest ReadManifest() { check(); return inner.ReadManifest(); }
            public IList<string> Inventory() { check(); return inner.Inventory(); }
            public SharedListRecord ReadVerified(string name, int maxBytes)
            { check(); return inner.ReadVerified(name, maxBytes); }
            public void CreateOnly(string name, byte[] bytes) { check(); inner.CreateOnly(name, bytes); }
        }

        private void CheckRevisionAndBinding(SharedListPin pin, long revision, Func<string> active)
        {
            RequireLive(pin, active);
            // Only the fixed-prefix identity and revision are needed per
            // boundary. Full checksum and graph validation run on snapshot
            // and again before commit, not once per remote object.
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var read = new BinaryReader(f, Encoding))
            {
                if (f.Length < 32 || f.Length > MaxJournal || read.ReadInt32() != Magic)
                    throw new InvalidDataException("Invalid shared journal header.");
                string scope = read.ReadString(), actor = read.ReadString(), generation = read.ReadString();
                var manifest = SharedListManifest.Parse(ReadBlob(read, 256));
                var actual = new SharedListPin(scope, actor, generation, manifest);
                long current = read.ReadInt64();
                bool revoked = read.ReadBoolean();
                if (revoked || current != revision || !SamePin(pin, actual))
                    throw new IOException("Shared journal access or revision changed; retry.");
            }
            RequireLive(pin, active);
        }

        internal NoticeBatch[] NoticeBatchesAfter(SharedListPin pin, long since, Func<string> active)
        {
            var s = Snapshot(pin, active);
            if (since < 0 || since > s.Revision) throw new ArgumentOutOfRangeException("since");
            var groups = s.ArrivedAt.Where(x => x.Value > since).GroupBy(x => x.Value).OrderBy(x => x.Key).Take(16);
            var result = groups.Select(group => new NoticeBatch(profile, s, group.Key, ProjectThrough(s, group.Key - 1),
                ProjectThrough(s, group.Key), group.ToDictionary(x => x.Key, x => s.Verified[x.Key], Ordinal))).ToArray();
            using (Lock(false)) RequireRevision(RequireCurrent(pin, active), s.Revision);
            return result;
        }

        internal void Revoke(SharedListPin pin)
        {
            using (Lock(false))
            {
                State s = Load();
                if (!SamePin(s.Pin, pin)) throw new IOException("Shared journal binding changed.");
                if (s.Revoked) return;
                s.Revoked = true;
                s.Revision = checked(s.Revision + 1);
                Commit(s, null);
            }
        }

        private static ShoppingProjection ProjectThrough(State s, long through)
        {
            return ShoppingGraph.Project(s.Pin.Manifest.Room, s.Verified
                .Where(x => s.ArrivedAt[x.Key] <= through)
                .Select(x => EventWire.Read(x.Key, x.Value.CopyBytes(), s.Pin.Manifest.Room)));
        }

        private FileStream Lock(bool create)
        {
            if (create) Directory.CreateDirectory(Path.GetDirectoryName(path));
            return new FileStream(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private State RequireCurrent(SharedListPin pin, Func<string> active)
        {
            RequireLive(pin, active);
            State s = Load();
            if (s.Revoked || !SamePin(s.Pin, pin)) throw new IOException("Shared journal access revoked or changed.");
            RequireLive(pin, active);
            return s;
        }

        private static void RequireLive(SharedListPin pin, Func<string> active)
        {
            if (pin == null || active == null || active() != pin.Generation)
                throw new IOException("Shared credential generation changed.");
        }

        private static void RequireRevision(State state, long expected)
        {
            if (state.Revision != expected) throw new IOException("Shared journal revision changed; retry.");
        }

        private static bool SamePin(SharedListPin a, SharedListPin b)
        {
            return a != null && b != null && a.Scope == b.Scope && a.Actor == b.Actor &&
                a.Generation == b.Generation && a.Manifest.Room == b.Manifest.Room &&
                a.Manifest.Owner == b.Manifest.Owner && a.Manifest.Epoch == b.Manifest.Epoch;
        }

        private State Load()
        {
            return Decode(ReadBounded(path));
        }

        private static byte[] ReadBounded(string target)
        {
            using (var f = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (f.Length < 32 || f.Length > MaxJournal) throw new InvalidDataException("Invalid shared journal size.");
                byte[] bytes = new byte[(int)f.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int count = f.Read(bytes, read, bytes.Length - read);
                    if (count < 1) throw new IOException("Incomplete shared journal.");
                    read += count;
                }
                if (f.ReadByte() != -1) throw new IOException("Shared journal changed while reading.");
                return bytes;
            }
        }

        private void Commit(State state, Func<string> active)
        {
            byte[] bytes = Encode(state);
            // Verify the complete candidate, including DAG and local bounds,
            // before replacing previously verified on-disk state.
            Decode(bytes);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    f.Write(bytes, 0, bytes.Length);
                    f.Flush(true);
                }
                if (active == null)
                {
                    if (!state.Revoked) throw new IOException("Shared generation lease missing.");
                    ReplaceAndVerify(temp, bytes);
                }
                else
                {
                    using (var hold = generations.TryAcquire(state.Pin.Generation))
                    {
                        if (hold == null) throw new IOException("Shared generation lease unavailable.");
                        RequireLive(state.Pin, active);
                        ReplaceAndVerify(temp, bytes);
                    }
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private void ReplaceAndVerify(string temp, byte[] bytes)
        {
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            if (!ReadBounded(path).SequenceEqual(bytes)) throw new IOException("Shared journal readback differs.");
        }

        private static byte[] Encode(State s)
        {
            if (s.Verified.Count > ShoppingGraph.MaxEvents || s.Pending.Count > ShoppingGraph.MaxEvents ||
                s.Verified.Values.Sum(x => (long)x.Length) > EventWire.MaxInventory ||
                s.Pending.Values.Sum(x => (long)x.Length) > EventWire.MaxInventory)
                throw new InvalidDataException("Shared journal capacity exceeded.");
            using (var body = new MemoryStream())
            using (var write = new BinaryWriter(body, Encoding, true))
            {
                write.Write(Magic);
                write.Write(s.Pin.Scope); write.Write(s.Pin.Actor); write.Write(s.Pin.Generation);
                WriteBlob(write, s.Pin.Manifest.Encode());
                write.Write(s.Revision); write.Write(s.Revoked); write.Write(s.Baseline);
                write.Write(s.Verified.Count);
                foreach (var entry in s.Verified.OrderBy(x => x.Key, Ordinal))
                {
                    write.Write(entry.Key); write.Write(entry.Value.Author);
                    write.Write(s.ArrivedAt[entry.Key]); WriteBlob(write, entry.Value.CopyBytes());
                }
                write.Write(s.Pending.Count);
                foreach (var entry in s.Pending.OrderBy(x => x.Key, Ordinal))
                { write.Write(entry.Key); WriteBlob(write, entry.Value); }
                write.Flush();
                var data = body.ToArray();
                if (data.Length > MaxJournal - 32) throw new InvalidDataException("Shared journal capacity exceeded.");
                using (var hash = SHA256.Create()) return data.Concat(hash.ComputeHash(data)).ToArray();
            }
        }

        private static State Decode(byte[] bytes)
        {
            int count = bytes.Length - 32;
            using (var hash = SHA256.Create())
                if (!hash.ComputeHash(bytes, 0, count).SequenceEqual(bytes.Skip(count)))
                    throw new InvalidDataException("Shared journal integrity check failed.");
            using (var data = new MemoryStream(bytes, 0, count, false))
            using (var read = new BinaryReader(data, Encoding))
            {
                if (read.ReadInt32() != Magic) throw new InvalidDataException("Unsupported shared journal.");
                string scope = read.ReadString(), actor = read.ReadString(), generation = read.ReadString();
                var manifest = SharedListManifest.Parse(ReadBlob(read, 256));
                var s = new State { Pin = new SharedListPin(scope, actor, generation, manifest), Revision = read.ReadInt64(),
                    Revoked = read.ReadBoolean(), Baseline = read.ReadBoolean() };
                if (s.Revision < 1) throw new InvalidDataException("Invalid shared journal revision.");
                int verified = ReadCount(read), total = 0;
                for (int i = 0; i < verified; i++)
                {
                    string name = read.ReadString(), author = read.ReadString();
                    long seq = read.ReadInt64();
                    if (seq < 0 || seq > s.Revision || !s.Baseline)
                        throw new InvalidDataException("Invalid shared operation receipt.");
                    byte[] blob = ReadBlob(read, EventWire.MaxBytes);
                    total += blob.Length;
                    if (total > EventWire.MaxInventory) throw new InvalidDataException("Shared receipt capacity exceeded.");
                    s.Verified.Add(name, new SharedListRecord(author, blob)); s.ArrivedAt.Add(name, seq);
                }
                int pending = ReadCount(read);
                total = 0;
                for (int i = 0; i < pending; i++)
                {
                    string name = read.ReadString();
                    byte[] record = ReadBlob(read, EventWire.MaxBytes);
                    total += record.Length;
                    if (total > EventWire.MaxInventory || s.Verified.ContainsKey(name))
                        throw new InvalidDataException("Invalid shared pending journal.");
                    EventWire.Read(name, record, s.Pin.Manifest.Room);
                    s.Pending.Add(name, record);
                }
                if (data.Position != data.Length) throw new InvalidDataException("Unexpected shared journal contents.");
                s.Project();
                return s;
            }
        }

        private static int ReadCount(BinaryReader read)
        {
            int count = read.ReadInt32();
            if (count < 0 || count > ShoppingGraph.MaxEvents) throw new InvalidDataException("Invalid shared journal count.");
            return count;
        }

        private static void WriteBlob(BinaryWriter write, byte[] data)
        { write.Write(data.Length); write.Write(data); }

        private static byte[] ReadBlob(BinaryReader read, int max)
        {
            int n = read.ReadInt32();
            if (n <= 0 || n > max) throw new InvalidDataException("Invalid shared blob length.");
            byte[] data = read.ReadBytes(n);
            if (data.Length != n) throw new InvalidDataException("Incomplete shared blob.");
            return data;
        }
    }
}
