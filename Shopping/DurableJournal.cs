// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace AppShelf.Shopping
{
    [DataContract]
    internal sealed class PendingShopping
    {
        [DataMember] internal string Name, Json;
        [DataMember] internal bool Confirmed;
    }

    [DataContract]
    internal sealed class ShoppingLink
    {
        [DataMember] internal string Space, Proof;
        [DataMember] internal bool Enabled;
        [DataMember] internal List<PendingShopping> Events = new List<PendingShopping>();
    }

    internal sealed class ShoppingSession
    {
        internal readonly string Space, Proof;
        internal readonly IShoppingFolderV2 Folder;
        private readonly Action<Action> commitGuard;
        internal ShoppingSession(string space, string proof, IShoppingFolderV2 folder, Action<Action> commitGuard = null)
        { Space = space; Proof = proof; Folder = folder; this.commitGuard = commitGuard; }
        internal void Commit(Action action) { if (commitGuard == null) action(); else commitGuard(action); }
        internal bool Matches(ShoppingLink link)
        { return link != null && Space == link.Space && Proof == link.Proof; }
    }

    internal static class JournalLocal
    {
        private static readonly StringComparer Ordinal = StringComparer.Ordinal;

        internal static LocalBoard Duplicate(LocalBoard source)
        {
            return new LocalBoard { SelectedId = source.SelectedId, Lists = source.Lists.Select(l => new LocalList {
                Id = l.Id, Title = l.Title, Collapsed = l.Collapsed, Items = l.Items.Select(i => new LocalItem {
                    Id = i.Id, Title = i.Title, Quantity = i.Quantity, Purchased = i.Purchased }).ToList() }).ToList() };
        }

        internal static ShoppingEvent[] Read(ShoppingLink link)
        {
            if (link == null || link.Events == null || link.Events.Count > ShoppingGraph.MaxEvents ||
                link.Proof == null || !System.Text.RegularExpressions.Regex.IsMatch(link.Proof, @"\A[0-9a-f]{64}\z"))
                throw new InvalidDataException("Invalid shopping journal.");
            int size = 0;
            return link.Events.Select(x => {
                if (x == null || x.Json == null) throw new InvalidDataException();
                byte[] bytes = EventWire.Utf8.GetBytes(x.Json);
                if ((size += bytes.Length) > EventWire.MaxInventory) throw new InvalidDataException("Shopping inventory limit.");
                return EventWire.Read(x.Name, bytes, link.Space);
            }).ToArray();
        }

        private sealed class Writer
        {
            private readonly ShoppingLink link;
            private readonly List<ShoppingEvent> events;
            internal Writer(ShoppingLink value) { link = value; events = Read(value).ToList(); }
            private ShoppingEvent[] Heads(string entity)
            {
                var history = events.Where(e => e.Entity == entity).ToArray();
                var parents = new HashSet<string>(history.SelectMany(e => e.Parents), Ordinal);
                return history.Where(e => !parents.Contains(e.Id)).ToArray();
            }
            private string[] Anchors(Place place)
            {
                var index = events.ToDictionary(x => x.Id, Ordinal);
                var result = new List<string>();
                foreach (string anchor in new[] { place.Left, place.Right }.Where(x => x != null))
                {
                    var placements = events.Where(x => x.Entity == anchor && x.Placement != null).ToArray();
                    var ancestors = new HashSet<string>(Ordinal);
                    foreach (var entry in placements)
                    {
                        var todo = new Stack<string>(Dependencies(entry));
                        while (todo.Count != 0)
                        {
                            string id = todo.Pop();
                            if (!ancestors.Add(id)) continue;
                            foreach (var prior in Dependencies(index[id])) todo.Push(prior);
                        }
                    }
                    result.AddRange(placements.Where(e => !ancestors.Contains(e.Id)).Select(e => e.Id));
                }
                return result.Distinct().OrderBy(x => x, Ordinal).ToArray();
            }
            private static IEnumerable<string> Dependencies(ShoppingEvent e)
            { return e.Parents.Concat(e.After ?? new string[0]).Concat(e.Observed ?? new string[0]); }

            internal void Add(string list, string item, string title, string quantity, bool? purchased, bool? deleted, Place place)
            {
                if (events.Count >= ShoppingGraph.MaxEvents) throw new InvalidDataException("Shopping journal limit.");
                var e = new ShoppingEvent { Space = link.Space, Id = PersonalLists.Identity(), List = list, Item = item,
                    Parents = Heads(item ?? list).Select(x => x.Id).OrderBy(x => x, Ordinal).ToArray(),
                    Title = title, Quantity = quantity, Purchased = purchased, Deleted = deleted, Placement = place,
                    After = place == null ? null : Anchors(place) };
                if (item == null && deleted.HasValue)
                    e.Observed = events.Where(x => x.List == list && x.Item != null).Select(x => x.Item).Distinct()
                        .SelectMany(Heads).Select(x => x.Id).OrderBy(x => x, Ordinal).ToArray();
                byte[] bytes = EventWire.Write(e, link.Space);
                link.Events.Add(new PendingShopping { Name = EventWire.Prefix + e.Id + ".json", Json = EventWire.Utf8.GetString(bytes) });
                events.Add(e);
            }
        }

        internal static void Bind(LocalBoard board, string space, string proof)
        {
            if (board.Link != null)
            {
                if (board.Link.Space != space || board.Link.Proof != proof)
                    throw new IOException("Shopping data is already attached to a different account.");
                board.Link.Enabled = true;
                return;
            }
            var link = new ShoppingLink { Space = space, Proof = proof, Enabled = true };
            board.Link = link;
            var writer = new Writer(link);
            string previousList = null;
            foreach (var list in board.Lists)
            {
                writer.Add(list.Id, null, list.Title, null, null, null, new Place(previousList, null));
                previousList = list.Id;
                string previousItem = null;
                foreach (var item in list.Items)
                {
                    writer.Add(list.Id, item.Id, item.Title, item.Quantity, item.Purchased, null, new Place(previousItem, null));
                    previousItem = item.Id;
                }
            }
        }

        private static Place Positions(string[] ids, string id)
        {
            int index = Array.IndexOf(ids, id);
            if (index < 0) throw new InvalidDataException();
            return new Place(index > 0 ? ids[index - 1] : null, index + 1 < ids.Length ? ids[index + 1] : null);
        }

        internal static void Record(LocalBoard before, LocalBoard after, string moved)
        {
            var w = new Writer(after.Link);
            var previousLists = before.Lists.ToDictionary(x => x.Id, Ordinal);
            var lists = after.Lists.ToDictionary(x => x.Id, Ordinal);
            foreach (var old in before.Lists)
                if (!lists.ContainsKey(old.Id)) w.Add(old.Id, null, null, null, null, true, null);
            foreach (var list in after.Lists)
            {
                LocalList old;
                if (!previousLists.TryGetValue(list.Id, out old))
                    w.Add(list.Id, null, list.Title, null, null, null, Positions(after.Lists.Select(x => x.Id).ToArray(), list.Id));
                else if (old.Title != list.Title || moved == list.Id)
                    w.Add(list.Id, null, old.Title == list.Title ? null : list.Title, null, null, null,
                        moved == list.Id ? Positions(after.Lists.Select(x => x.Id).ToArray(), list.Id) : null);
                var oldItems = (old == null ? Enumerable.Empty<LocalItem>() : old.Items).ToDictionary(x => x.Id, Ordinal);
                var items = list.Items.ToDictionary(x => x.Id, Ordinal);
                foreach (var item in oldItems.Values)
                    if (!items.ContainsKey(item.Id)) w.Add(list.Id, item.Id, null, null, null, true, null);
                foreach (var item in list.Items)
                {
                    LocalItem prior;
                    if (!oldItems.TryGetValue(item.Id, out prior))
                        w.Add(list.Id, item.Id, item.Title, item.Quantity, item.Purchased, null,
                            Positions(list.Items.Select(x => x.Id).ToArray(), item.Id));
                    else if (item.Title != prior.Title || item.Quantity != prior.Quantity || item.Purchased != prior.Purchased || moved == item.Id)
                        w.Add(list.Id, item.Id, item.Title == prior.Title ? null : item.Title,
                            item.Quantity == prior.Quantity ? null : item.Quantity,
                            item.Purchased == prior.Purchased ? (bool?)null : item.Purchased, null,
                            moved == item.Id ? Positions(list.Items.Select(x => x.Id).ToArray(), item.Id) : null);
                }
            }
        }

        internal static ShoppingExchangeResult Transfer(IShoppingFolderV2 target, ShoppingLink captured)
        {
            if (captured == null || !captured.Enabled) throw new IOException("Shopping sync is disabled.");
            Read(captured);
            return CreateOnlyExchange.Run(target, captured.Space, !captured.Events.Any(e => e.Confirmed),
                captured.Events.Where(x => x.Confirmed).ToDictionary(x => x.Name, x => EventWire.Utf8.GetBytes(x.Json), Ordinal),
                captured.Events.Where(x => !x.Confirmed).ToDictionary(x => x.Name, x => EventWire.Utf8.GetBytes(x.Json), Ordinal));
        }

        internal static void Resolve(LocalBoard board, ShoppingChoice expected, string eventId)
        {
            if (board.Link == null || !board.Link.Enabled) throw new IOException("Shopping sync is disabled.");
            var events = Read(board.Link);
            var projection = ShoppingGraph.Project(board.Link.Space, events);
            bool exact = projection.Conflicts.Any(c => c.List == expected.List && c.Item == expected.Item &&
                c.Field == expected.Field && c.EventIds.SequenceEqual(expected.EventIds));
            if (!exact || !expected.EventIds.Contains(eventId, Ordinal)) throw new IOException("Shopping conflict changed.");
            var chosen = events.Single(e => e.Id == eventId);
            string field = expected.Field;
            bool? deleted = field == "deleted" ? chosen.Deleted :
                field == "delete/edit" ? (bool?)(chosen.Deleted == true) : null;
            new Writer(board.Link).Add(expected.List, expected.Item, field == "title" ? chosen.Title : null,
                field == "quantity" ? chosen.Quantity : null, field == "purchased" ? chosen.Purchased : null,
                deleted, field == "place" ? chosen.Placement : null);
            UpdateVisible(board, ShoppingGraph.Project(board.Link.Space, Read(board.Link)).Board);
        }

        private static void UpdateVisible(LocalBoard board, LocalBoard projected)
        {
            var collapsed = board.Lists.ToDictionary(x => x.Id, x => x.Collapsed, Ordinal);
            board.Lists = projected.Lists;
            foreach (var list in board.Lists)
            {
                bool value;
                if (collapsed.TryGetValue(list.Id, out value)) list.Collapsed = value;
            }
            if (!board.Lists.Any(l => l.Id == board.SelectedId)) board.SelectedId = board.Lists.Select(l => l.Id).FirstOrDefault();
        }

        internal static void Accept(LocalBoard board, string expectedRevision, ShoppingExchangeResult result)
        {
            if (board.Link == null || !board.Link.Enabled || board.Revision != expectedRevision)
                throw new IOException("Shopping changed during exchange; retry the same events.");
            UpdateVisible(board, result.Projection.Board);
            board.Link.Events = result.Objects.OrderBy(x => x.Key, Ordinal).Select(x => new PendingShopping {
                Name = x.Key, Json = EventWire.Utf8.GetString(x.Value), Confirmed = true }).ToList();
        }
    }
}
