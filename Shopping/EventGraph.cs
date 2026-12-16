// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppShelf.Shopping
{
    internal sealed class Place
    {
        internal readonly string Left, Right;
        internal Place(string left, string right) { Left = left; Right = right; }
        public override bool Equals(object other)
        { var p = other as Place; return p != null && Left == p.Left && Right == p.Right; }
        public override int GetHashCode() { return (Left ?? "").GetHashCode() ^ (Right ?? "").GetHashCode(); }
    }

    internal sealed class ShoppingEvent
    {
        internal string Space, Id, List, Item;
        internal string[] Parents, Observed, After;
        internal string Title, Quantity;
        internal bool? Purchased, Deleted;
        internal Place Placement;
        internal string Entity { get { return Item ?? List; } }
    }

    internal sealed class ShoppingChoice
    {
        internal readonly string List, Item, Field;
        internal readonly string[] EventIds;
        internal ShoppingChoice(ShoppingEvent e, string field, IEnumerable<string> ids)
        { List = e.List; Item = e.Item; Field = field; EventIds = ids.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray(); }
    }

    internal sealed class ShoppingProjection
    {
        internal readonly LocalBoard Board = new LocalBoard();
        internal readonly List<ShoppingChoice> Conflicts = new List<ShoppingChoice>();
    }

    internal static class ShoppingGraph
    {
        internal const int MaxEvents = 4096, MaxVisibleLists = 100, MaxItemsPerList = 2048;
        private static readonly StringComparer Ordinal = StringComparer.Ordinal;

        private static bool IsId(string s)
        {
            Guid g;
            return s != null && Guid.TryParseExact(s, "D", out g) && g != Guid.Empty && g.ToString("D") == s;
        }

        private static void Require(bool value) { if (!value) throw new InvalidDataException("Invalid shopping event history."); }

        private static void ValidIds(string[] ids, int max)
        {
            Require(ids != null && ids.Length <= max);
            string last = null;
            foreach (var id in ids)
            {
                Require(IsId(id) && (last == null || String.CompareOrdinal(last, id) < 0));
                last = id;
            }
        }

        internal static void Validate(ShoppingEvent e, string space)
        {
            Require(e != null && IsId(space) && e.Space == space && IsId(e.Id) && IsId(e.List) &&
                (e.Item == null || IsId(e.Item) && e.Item != e.List));
            ValidIds(e.Parents, 64);
            Require(e.Parents.Length != 0 || e.Title != null && e.Placement != null && e.Deleted != true);
            Require(e.Title != null || e.Quantity != null || e.Placement != null || e.Purchased.HasValue || e.Deleted.HasValue);
            if (e.Title != null) Require(PersonalLists.Clean(e.Title, 100, false) == e.Title);
            if (e.Quantity != null) Require(e.Item != null && PersonalLists.Clean(e.Quantity, 40, true) == e.Quantity);
            if (e.Purchased.HasValue) Require(e.Item != null);
            if (e.Placement != null)
            {
                var p = e.Placement;
                Require((p.Left == null || IsId(p.Left) && p.Left != e.Entity) &&
                    (p.Right == null || IsId(p.Right) && p.Right != e.Entity) &&
                    (p.Left == null || p.Right == null || p.Left != p.Right));
            }
            if (e.Item == null && e.Deleted.HasValue) ValidIds(e.Observed, 1024);
            else Require(e.Observed == null);
            if (e.Parents.Length == 0) Require(e.Observed == null || e.Observed.Length == 0);
            if (e.After != null) { Require(e.Placement != null); ValidIds(e.After, 64); }
        }

        private sealed class Node
        {
            internal readonly ShoppingEvent Event;
            internal readonly List<Node> Children = new List<Node>();
            internal readonly ulong[] Ancestors;
            internal int Remaining, Index;
            internal Node(ShoppingEvent e, int words) { Event = e; Ancestors = new ulong[words]; }
            internal bool After(Node other) { return (Ancestors[other.Index / 64] & (1UL << (other.Index % 64))) != 0; }
        }

        private static bool SameScope(ShoppingEvent a, ShoppingEvent b)
        { return a.Item == null ? b.Item == null : b.Item != null && a.List == b.List; }

        private static List<Node> Ordered(ShoppingEvent[] events, string space)
        {
            var map = new Dictionary<string, Node>(Ordinal);
            var entities = new Dictionary<string, ShoppingEvent>(Ordinal);
            int words = (events.Length + 63) / 64;
            foreach (var e in events)
            {
                Validate(e, space);
                Require(!map.ContainsKey(e.Id));
                map.Add(e.Id, new Node(e, words) { Index = map.Count });
                ShoppingEvent old;
                if (entities.TryGetValue(e.Entity, out old)) Require(old.Item == e.Item && old.List == e.List);
                else entities.Add(e.Entity, e);
            }
            var roots = map.Values.Where(n => n.Event.Item == null && n.Event.Parents.Length == 0)
                .GroupBy(n => n.Event.List).ToDictionary(g => g.Key, g => g.Select(n => n.Event.Id).ToArray(), Ordinal);
            foreach (var n in map.Values)
            {
                var e = n.Event;
                ShoppingEvent list;
                Require(entities.TryGetValue(e.List, out list) && list.Item == null);
                var dependencies = new HashSet<string>(Ordinal);
                foreach (var id in e.Parents)
                {
                    Node parent;
                    Require(map.TryGetValue(id, out parent) && id != e.Id && parent.Event.Entity == e.Entity);
                    dependencies.Add(id);
                }
                foreach (var id in e.Observed ?? new string[0])
                {
                    Node parent;
                    Require(map.TryGetValue(id, out parent) && parent.Event.Item != null && parent.Event.List == e.List);
                    dependencies.Add(id);
                }
                foreach (var id in e.After ?? new string[0])
                {
                    Node parent;
                    Require(map.TryGetValue(id, out parent) && parent.Event.Placement != null &&
                        parent.Event.Entity != e.Entity && SameScope(e, parent.Event));
                    dependencies.Add(id);
                }
                if (e.Placement != null)
                    foreach (var anchor in new[] { e.Placement.Left, e.Placement.Right })
                    {
                        ShoppingEvent other;
                        if (anchor != null && entities.TryGetValue(anchor, out other)) Require(SameScope(e, other));
                    }
                if (e.Item != null && roots.ContainsKey(e.List)) dependencies.UnionWith(roots[e.List]);
                foreach (var id in dependencies)
                {
                    map[id].Children.Add(n);
                    n.Remaining++;
                }
            }
            var ready = new SortedSet<string>(map.Values.Where(x => x.Remaining == 0).Select(x => x.Event.Id), Ordinal);
            var ordered = new List<Node>(events.Length);
            while (ready.Count != 0)
            {
                string id = ready.Min; ready.Remove(id);
                var n = map[id]; ordered.Add(n);
                foreach (var child in n.Children)
                {
                    for (int i = 0; i < words; i++) child.Ancestors[i] |= n.Ancestors[i];
                    child.Ancestors[n.Index / 64] |= 1UL << (n.Index % 64);
                    if (--child.Remaining == 0) ready.Add(child.Event.Id);
                }
            }
            Require(ordered.Count == events.Length);
            return ordered;
        }

        private static List<Node> Heads(IEnumerable<Node> nodes, Func<ShoppingEvent, object> get)
        {
            var heads = new List<Node>();
            foreach (var n in nodes)
                if (get(n.Event) != null)
                {
                    heads.RemoveAll(n.After);
                    heads.Add(n);
                    Require(heads.Count <= 64);
                }
            return heads;
        }

        private static object Field(ShoppingProjection result, Node[] history, string name, Func<ShoppingEvent, object> value)
        {
            var heads = Heads(history, value);
            if (heads.Select(x => value(x.Event)).Distinct().Skip(1).Any())
                result.Conflicts.Add(new ShoppingChoice(history[0].Event, name, heads.Select(x => x.Event.Id)));
            return heads.Count == 0 ? null : value(heads[heads.Count - 1].Event);
        }

        internal static void PlaceIn(List<string> order, string id, Place place)
        {
            order.Remove(id);
            int left = place.Left == null ? -1 : order.IndexOf(place.Left);
            int right = place.Right == null ? -1 : order.IndexOf(place.Right);
            int at = right >= 0 && (left < 0 || left < right) ? right : left >= 0 ? left + 1 : order.Count;
            order.Insert(at, id);
        }

        internal static ShoppingEvent[] PublicationOrder(string space, IEnumerable<ShoppingEvent> source)
        {
            var input = source.Take(MaxEvents + 1).ToArray();
            Require(input.Length <= MaxEvents);
            return Ordered(input, space).Select(n => n.Event).ToArray();
        }

        internal static ShoppingProjection Project(string space, IEnumerable<ShoppingEvent> source)
        {
            var input = source.Take(MaxEvents + 1).ToArray();
            Require(input.Length <= MaxEvents);
            var order = Ordered(input, space);
            var result = new ShoppingProjection();
            var groups = order.GroupBy(x => x.Event.Entity).ToDictionary(x => x.Key, x => x.ToArray(), Ordinal);
            var hidden = new HashSet<string>(Ordinal);
            var lists = new Dictionary<string, LocalList>(Ordinal);
            var items = new Dictionary<string, LocalItem>(Ordinal);
            foreach (var pair in groups.OrderBy(x => x.Key, Ordinal))
            {
                var h = pair.Value; var e = h[0].Event; string id = e.Entity;
                string title = (string)Field(result, h, "title", x => x.Title);
                Require(title != null);
                Field(result, h, "place", x => x.Placement);
                bool deleted = (bool?)Field(result, h, "deleted", x => x.Deleted) == true;
                var tombstones = Heads(h, x => x.Deleted).Where(x => x.Event.Deleted == true).ToArray();
                foreach (var tomb in tombstones)
                {
                    var concurrent = h.Where(x => x != tomb && x.Event.Deleted == null &&
                        !x.After(tomb) && !tomb.After(x)).ToArray();
                    if (e.Item == null)
                        concurrent = concurrent.Concat(order.Where(x => x.Event.Item != null &&
                            x.Event.List == e.List && !tomb.After(x))).ToArray();
                    if (concurrent.Length != 0)
                        result.Conflicts.Add(new ShoppingChoice(e, "delete/edit", concurrent.Select(x => x.Event.Id).Concat(new[] { tomb.Event.Id })));
                }
                // Do not resurrect a list or item merely because a concurrent
                // false flag sorted after a tombstone. Resolution must cite it.
                if (deleted || tombstones.Length != 0) hidden.Add(id);
                if (e.Item == null) lists[id] = new LocalList { Id = id, Title = title };
                else items[id] = new LocalItem { Id = id, Title = title,
                    Quantity = (string)Field(result, h, "quantity", x => x.Quantity) ?? "",
                    Purchased = (bool?)Field(result, h, "purchased", x => x.Purchased) == true };
            }
            var listOrder = new List<string>();
            var childOrder = lists.Keys.ToDictionary(x => x, x => new List<string>(), Ordinal);
            foreach (var n in order)
            {
                var e = n.Event;
                if (e.Placement == null || hidden.Contains(e.Entity)) continue;
                PlaceIn(e.Item == null ? listOrder : childOrder[e.List], e.Entity, e.Placement);
            }
            Require(listOrder.Count <= MaxVisibleLists);
            foreach (var id in listOrder)
            {
                var list = lists[id];
                Require(childOrder[id].Count <= MaxItemsPerList);
                foreach (var item in childOrder[id]) list.Items.Add(items[item]);
                result.Board.Lists.Add(list);
            }
            return result;
        }
    }
}
