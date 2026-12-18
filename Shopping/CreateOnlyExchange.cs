// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppShelf.Shopping
{
    // The caller supplies a confirmed, immutable account capability; no
    // account is selected or authorized by this transport-neutral adapter.
    internal interface IShoppingFolderV2
    {
        bool IsCurrent();
        string ReadConfirmedParentSpace();
        void Open(bool allowFolderCreation);
        IList<string> Inventory();
        byte[] Read(string name, int maxBytes);
        bool CreateIfAbsent(string name, byte[] bytes); // True only on actual creation.
    }

    internal interface IShoppingMailStage
    {
        bool UsesVerifiedMailStage { get; }
    }

    internal sealed class ShoppingExchangeResult
    {
        internal readonly Dictionary<string, byte[]> Objects;
        internal readonly ShoppingProjection Projection;
        internal ShoppingExchangeResult(Dictionary<string, byte[]> objects, ShoppingProjection projection)
        { Objects = objects; Projection = projection; }
    }

    internal static class CreateOnlyExchange
    {
        private static readonly StringComparer Ordinal = StringComparer.Ordinal;

        internal static ShoppingExchangeResult Run(IShoppingFolderV2 folder, string space, bool first,
            IReadOnlyDictionary<string, byte[]> trusted, IReadOnlyDictionary<string, byte[]> pending)
        {
            if (folder == null || space == null || trusted == null || pending == null ||
                trusted.Count > ShoppingGraph.MaxEvents || pending.Count > ShoppingGraph.MaxEvents)
                throw new InvalidDataException();
            Action guard = delegate { if (!folder.IsCurrent()) throw new IOException("Shopping connection changed."); };
            guard();
            if (folder.ReadConfirmedParentSpace() != space) throw new IOException("Shopping space changed.");
            guard();
            folder.Open(first);
            guard();

            Func<string[]> listing = delegate {
                guard();
                var names = folder.Inventory();
                guard();
                if (names == null || names.Count > ShoppingGraph.MaxEvents + 1 ||
                    names.Any(n => n != EventWire.Probe && !EventName(n)) ||
                    names.Distinct(Ordinal).Count() != names.Count) throw new IOException("Invalid shopping inventory.");
                return names.OrderBy(x => x, Ordinal).ToArray();
            };
            Func<string, byte[]> read = delegate(string name) {
                guard(); byte[] data = folder.Read(name, EventWire.MaxBytes); guard();
                if (data == null || data.Length == 0 || data.Length > EventWire.MaxBytes) throw new IOException("Incomplete shopping object.");
                return data;
            };
            Func<string, byte[], bool> create = delegate(string name, byte[] data) {
                guard();
                if (folder.ReadConfirmedParentSpace() != space) throw new IOException("Shopping space changed.");
                guard(); bool made = folder.CreateIfAbsent(name, data); guard(); return made;
            };
            byte[] checkedProbe = EventWire.Utf8.GetBytes(EventWire.ProbeBody);
            string[] initial = listing();
            // Only the harmless probe may be sent before checking that the
            // service rejects a conflicting second PUT and preserves bytes.
            if (!initial.Contains(EventWire.Probe, Ordinal))
            {
                if (initial.Length != 0) throw new IOException("Shopping create-only marker missing from populated inventory.");
                create(EventWire.Probe, checkedProbe);
                var withProbe = initial.Concat(new[] { EventWire.Probe }).OrderBy(x => x, Ordinal).ToArray();
                if (!listing().SequenceEqual(withProbe)) throw new IOException("Shopping inventory changed.");
                initial = withProbe;
            }
            var beforeProbe = read(EventWire.Probe);
            var legacyRejected = EventWire.Utf8.GetBytes(EventWire.RejectedProbe);
            var mailStage = folder as IShoppingMailStage;
            bool legacyMail = mailStage != null && mailStage.UsesVerifiedMailStage &&
                beforeProbe.SequenceEqual(legacyRejected);
            if (!beforeProbe.SequenceEqual(checkedProbe) && !legacyMail)
                throw new IOException("Shopping create-only marker initial readback mismatch.");
            // Leave the exact legacy Mail.ru sentinel intact; the opposite bytes must be rejected.
            if (create(EventWire.Probe, legacyMail ? checkedProbe : legacyRejected))
                throw new IOException("Shopping create-only conflict was accepted.");
            if (!read(EventWire.Probe).SequenceEqual(beforeProbe))
                throw new IOException("Shopping create-only marker changed despite conflict rejection.");

            var remote = new Dictionary<string, byte[]>(Ordinal);
            var models = new List<ShoppingEvent>();
            int total = 0;
            foreach (string name in initial.Where(n => n != EventWire.Probe))
            {
                var value = read(name);
                if ((total += value.Length) > EventWire.MaxInventory) throw new IOException("Shopping inventory limit.");
                models.Add(EventWire.Read(name, value, space));
                remote.Add(name, value);
            }
            foreach (var entry in trusted)
            {
                byte[] live;
                if (!remote.TryGetValue(entry.Key, out live) || !live.SequenceEqual(entry.Value))
                    throw new IOException("An existing shopping record changed or disappeared.");
            }
            // The remote graph must be complete without relying on pending bytes.
            ShoppingGraph.Project(space, models);
            var upload = new Dictionary<string, byte[]>(Ordinal);
            foreach (var entry in pending)
            {
                byte[] live;
                if (entry.Value == null || entry.Value.Length > EventWire.MaxBytes) throw new InvalidDataException();
                if (remote.TryGetValue(entry.Key, out live))
                {
                    if (!live.SequenceEqual(entry.Value)) throw new IOException("Shopping event identity collision.");
                    continue;
                }
                if ((total += entry.Value.Length) > EventWire.MaxInventory) throw new IOException("Shopping inventory limit.");
                models.Add(EventWire.Read(entry.Key, entry.Value, space));
                upload.Add(entry.Key, entry.Value);
            }
            var projection = ShoppingGraph.Project(space, models);
            if (!listing().SequenceEqual(initial)) throw new IOException("Shopping inventory changed.");
            foreach (var item in ShoppingGraph.PublicationOrder(space, models))
            {
                string name = EventWire.Prefix + item.Id + ".json";
                byte[] bytes;
                if (!upload.TryGetValue(name, out bytes)) continue;
                create(name, bytes);
                if (!read(name).SequenceEqual(bytes)) throw new IOException("Shopping read-back differs.");
                remote.Add(name, bytes);
            }
            if (!listing().SequenceEqual(remote.Keys.Concat(new[] { EventWire.Probe }).OrderBy(x => x, Ordinal)))
                throw new IOException("Shopping inventory changed; safely retry the same events.");
            guard();
            if (folder.ReadConfirmedParentSpace() != space) throw new IOException("Shopping space changed.");
            guard();
            return new ShoppingExchangeResult(remote, projection);
        }

        private static bool EventName(string name)
        {
            Guid id;
            if (name == null || name.Length != 46 || !name.StartsWith(EventWire.Prefix, StringComparison.Ordinal) ||
                !name.EndsWith(".json", StringComparison.Ordinal)) return false;
            string raw = name.Substring(EventWire.Prefix.Length, 36);
            return Guid.TryParseExact(raw, "D", out id) && id != Guid.Empty && id.ToString("D") == raw;
        }
    }
}
