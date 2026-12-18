// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using AppShelf.Shopping;

internal static class ShoppingExchangeV2Probe
{
    private static void Check(bool pass, string evidence)
    { if (!pass) throw new Exception(evidence); }
    private static Dictionary<string, object> Obj(object o) { return (Dictionary<string, object>)o; }
    private static IEnumerable<object> Seq(object o) { return ((IEnumerable)o).Cast<object>(); }
    private static string Id(object o) { return (string)o; }

    private static string Select(string list, string item, string field)
    { return list + "/" + (item ?? "") + "/" + field; }

    private static void Match(ShoppingProjection p, Dictionary<string,object> e)
    {
        string name = (string)e["name"];
        Check(p.Board.Lists.Select(l => l.Id).SequenceEqual(Seq(e["lists"]).Select(Id)), name + ": list order");
        foreach (var list in p.Board.Lists)
            Check(list.Items.Select(i => i.Id).SequenceEqual(Seq(Obj(e["items"])[list.Id]).Select(Id)), name + ": item order");
        var expected = Seq(e["conflicts"]).Select(Obj).Select(c =>
            Select(Id(c["listId"]), Id(c["itemId"]), Id(c["field"]))).OrderBy(x => x, StringComparer.Ordinal);
        var actual = p.Conflicts.Select(c => Select(c.List, c.Item, c.Field)).OrderBy(x => x, StringComparer.Ordinal);
        Check(actual.SequenceEqual(expected), name + ": conflict projection");
        if (name == "independent-fields-and-concurrent-move")
            Check(p.Board.Lists[0].Items[0].Title == "Ряженка" && p.Board.Lists[0].Items[0].Quantity == "2,5 л",
                "Independent fields were not merged.");
    }

    private sealed class Fake : IShoppingFolderV2, IShoppingMailStage
    {
        internal readonly Dictionary<string,byte[]> Values = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        internal string Space;
        internal bool AllowOverwrite, Current = true;
        internal int EventWrites;
        public bool UsesVerifiedMailStage { get; set; }
        public bool IsCurrent() { return Current; }
        public string ReadConfirmedParentSpace() { return Space; }
        public void Open(bool allowFolderCreation) { }
        public IList<string> Inventory() { return Values.Keys.ToArray(); }
        public byte[] Read(string name, int maxBytes) { return Values[name]; }
        public bool CreateIfAbsent(string name, byte[] bytes)
        {
            if (Values.ContainsKey(name) && !AllowOverwrite) return false;
            Values[name] = bytes;
            if (name.StartsWith(EventWire.Prefix, StringComparison.Ordinal)) EventWrites++;
            return true;
        }
    }

    private static void Fails(Action operation, string context)
    {
        bool failed = false;
        try { operation(); }
        catch (InvalidDataException) { failed = true; }
        catch (IOException) { failed = true; }
        catch (System.Xml.XmlException) { failed = true; }
        Check(failed, context);
    }

    private static void DurableOutbox(string folder, string space, JavaScriptSerializer json)
    {
        var first = new PersonalLists(folder);
        string list = PersonalLists.Identity(), oats = PersonalLists.Identity(), apples = PersonalLists.Identity();
        first.Change(b => { b.Lists.Add(new LocalList { Id = list, Title = "Синтетический список" }); b.SelectedId = list; });
        string proof = new String('a', 64);
        first.ChangeSync(b => JournalLocal.Bind(b, space, proof), true);
        first.Change(b => b.Lists[0].Items.Add(new LocalItem { Id = oats, Title = "Овёс", Quantity = "" }));
        first.Change(b => b.Lists[0].Items.Add(new LocalItem { Id = apples, Title = "Яблоки", Quantity = "" }));
        first.Change(b => {
            var items = b.Lists[0].Items;
            items[1].Quantity = "2,5 кг";
            var move = items[1]; items.RemoveAt(1); items.Insert(0, move);
        }, apples);
        var reopened = new PersonalLists(folder);
        var captured = reopened.Snapshot();
        Check(captured.Link.Events.Count == 4 && captured.Link.Events.All(x => !x.Confirmed), "Outbox was not durable.");
        var target = new Fake { Space = space };
        var response = JournalLocal.Transfer(target, captured.Link);
        Check(response.Projection.Board.Lists[0].Items.Select(x => x.Id).SequenceEqual(new[] { apples, oats }), "Move was not synced.");
        Check(response.Projection.Board.Lists[0].Items[0].Quantity == "2,5 кг", "Quantity was not synced.");
        first.Change(b => b.Lists[0].Items.Single(i => i.Id == oats).Title = "Овсянка");
        Fails(() => reopened.ChangeSync(b => JournalLocal.Accept(b, captured.Revision, response)), "Stale response replaced a local edit.");
        captured = reopened.Snapshot();
        response = JournalLocal.Transfer(target, captured.Link);
        reopened.ChangeSync(b => JournalLocal.Accept(b, captured.Revision, response));
        var final = reopened.Snapshot();
        Check(final.SelectedId == list && final.Link.Events.All(x => x.Confirmed) && target.EventWrites == 5,
            "Replay duplicated events or lost local state.");
        Check(final.Lists[0].Items[1].Title == "Овсянка", "Local concurrent edit was lost.");
        var transfer = json.Serialize(new {
            spaceId = space, listId = list, order = new[] { apples, oats }, events = final.Link.Events.Select(e => e.Json).ToArray()
        });
        Console.WriteLine("SHOPPING-OUTBOX " + Convert.ToBase64String(EventWire.Utf8.GetBytes(transfer)));
        Console.WriteLine("PASS durable local mutation/outbox, restart, stale commit guard and second safe exchange.");
    }

    private static void FromAndroid(string source, string profile, JavaScriptSerializer json)
    {
        var bytes = File.ReadAllBytes(source);
        using (var hash = SHA256.Create())
            Check(BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() ==
                "507be1638ce22039808a61303049f1d7220de9029e1ad564d47edec83d65e690", "Android production fixture pin changed.");
        if (bytes.Length < 1 || bytes.Length > EventWire.MaxInventory) throw new InvalidDataException("Malformed Android fixture.");
        var lines = EventWire.Utf8.GetString(bytes).Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        Check(lines.Length == 4, "Android CI produced an unexpected fixture shape.");
        var first = Obj(json.DeserializeObject(lines[0]));
        string space = Id(first["spaceId"]);
        var endpoint = new Fake { Space = space };
        // Model an initialized provider inventory without changing the pinned Android event bytes.
        endpoint.Values.Add(EventWire.Probe, EventWire.Utf8.GetBytes(EventWire.ProbeBody));
        foreach (string line in lines)
        {
            var value = EventWire.Utf8.GetBytes(line);
            var doc = Obj(json.DeserializeObject(line));
            string key = EventWire.Prefix + Id(doc["eventId"]) + ".json";
            EventWire.Read(key, value, space);
            endpoint.Values.Add(key, value);
        }
        var store = new PersonalLists(profile);
        var captured = store.ChangeSync(b => JournalLocal.Bind(b, space, new String('d', 64)), true);
        var response = JournalLocal.Transfer(endpoint, captured.Link);
        store.ChangeSync(b => JournalLocal.Accept(b, captured.Revision, response));
        var board = new PersonalLists(profile).Snapshot();
        var list = board.Lists.Single(x => x.Title == "Android smoke");
        var tea = list.Items.Single(x => x.Title == "Synthetic tea");
        Check(tea.Quantity == "2,75 кг" && list.Items.Count == 2 && list.Items[0].Title == "Synthetic rice" &&
            board.Link.Events.All(x => x.Confirmed) && endpoint.EventWrites == 0,
            "Android outbox did not enter the native Windows history in exact order.");
        Console.WriteLine("PASS Android production outbox → fake cloud → Windows shopping journal, exact order and quantity after reopen.");
    }

    private static void Main(string[] args)
    {
        byte[] fixtureBytes = File.ReadAllBytes(args[0]);
        using (var sha = SHA256.Create())
            Check(BitConverter.ToString(sha.ComputeHash(fixtureBytes)).Replace("-", "").ToLowerInvariant() ==
                "9e9b0cd6437b91d23c45f5d7ca37b675cf47312324b3a33703981751b10ddba5", "Shared fixture drifted.");
        var json = new JavaScriptSerializer();
        var fixture = Obj(json.DeserializeObject(EventWire.Utf8.GetString(fixtureBytes)));
        string space = Id(fixture["spaceId"]);
        DurableOutbox(args[1], space, json);
        var events = new Dictionary<string,ShoppingEvent>();
        foreach (var raw in Seq(fixture["events"]).Select(Obj))
        {
            string id = Id(raw["eventId"]), key = EventWire.Prefix + id + ".json";
            var e = EventWire.Read(key, EventWire.Utf8.GetBytes(json.Serialize(raw)), space);
            events.Add(id, EventWire.Read(key, EventWire.Write(e, space), space));
        }
        var cases = Seq(fixture["cases"]).Select(Obj).ToArray();
        foreach (var c in cases)
        {
            var order = Seq(c["events"]).Select(Id).Select(id => events[id]).ToArray();
            Match(ShoppingGraph.Project(space, order), c);
            Match(ShoppingGraph.Project(space, order.Reverse()), c);
        }

        var pending = Seq(cases[0]["events"]).Select(Id).Select(id => events[id]).ToDictionary(
            e => EventWire.Prefix + e.Id + ".json", e => EventWire.Write(e, space));
        var missing = new Dictionary<string,byte[]>();
        var server = new Fake { Space = space };
        Match(CreateOnlyExchange.Run(server, space, true, missing, pending).Projection, cases[0]);
        Check(server.EventWrites == pending.Count, "Events were not written once.");
        var accepted = CreateOnlyExchange.Run(server, space, false, missing, pending);
        byte[] poisoned = EventWire.Utf8.GetBytes(EventWire.RejectedProbe);
        var mail = new Fake { Space = space, UsesVerifiedMailStage = true };
        mail.Values.Add(EventWire.Probe, poisoned);
        foreach (var pair in accepted.Objects) mail.Values.Add(pair.Key, pair.Value);
        Match(CreateOnlyExchange.Run(mail, space, false, accepted.Objects, missing).Projection, cases[0]);
        Check(mail.Values[EventWire.Probe].SequenceEqual(poisoned) && mail.EventWrites == 0,
            "Recovery should preserve the marker and existing events.");
        mail.UsesVerifiedMailStage = false;
        Fails(() => CreateOnlyExchange.Run(mail, space, false, accepted.Objects, missing),
            "Legacy poison was accepted by a non-Mail transport.");
        mail.UsesVerifiedMailStage = true;
        mail.AllowOverwrite = true;
        Fails(() => CreateOnlyExchange.Run(mail, space, false, accepted.Objects, missing),
            "Mail conflict check did not block an unsafe transport.");
        Check(mail.EventWrites == 0, "An unsafe provider received a list event.");
        mail.AllowOverwrite = false;
        mail.Values[EventWire.Probe] = EventWire.Utf8.GetBytes("Unknown marker");
        Fails(() => CreateOnlyExchange.Run(mail, space, false, accepted.Objects, missing),
            "Unexpected Mail marker was accepted.");
        Check(server.EventWrites == pending.Count && accepted.Objects.Count == pending.Count, "Replay duplicated events.");
        var bad = new Fake { Space = space, AllowOverwrite = true };
        Fails(delegate { CreateOnlyExchange.Run(bad, space, true, missing, pending); }, "Unconditional provider accepted.");
        Check(bad.EventWrites == 0, "Unconditional provider received real shopping events.");
        var unverified = new Fake { Space = space };
        var recorded = pending.First();
        unverified.Values.Add(recorded.Key, recorded.Value);
        Fails(() => CreateOnlyExchange.Run(unverified, space, true, missing, pending),
            "Populated folder without the create-only marker was accepted.");
        Check(unverified.Values.Count == 1 && unverified.Values[recorded.Key].SequenceEqual(recorded.Value) &&
            unverified.EventWrites == 0, "Missing marker on a populated folder caused a write.");
        var changed = new Fake { Space = space, Current = false };
        Fails(delegate { CreateOnlyExchange.Run(changed, space, true, missing, pending); }, "Changed profile accepted.");
        Check(changed.Values.Count == 0, "Changed profile was contacted.");
        server.Values.Remove(pending.Keys.First());
        Fails(delegate { CreateOnlyExchange.Run(server, space, false, accepted.Objects, missing); }, "Missing trusted event accepted.");
        var valid = pending.First();
        string duplicate = EventWire.Utf8.GetString(valid.Value).Insert(1, "\"schemaVersion\":2,");
        Fails(delegate { EventWire.Read(valid.Key, EventWire.Utf8.GetBytes(duplicate), space); }, "Duplicate JSON key accepted.");
        var large = Enumerable.Range(0, ShoppingGraph.MaxVisibleLists + 1).Select(_ => {
            var e = new ShoppingEvent { Space = space, Id = PersonalLists.Identity(), List = PersonalLists.Identity(),
                Title = "Synthetic", Parents = new string[0], Placement = new Place(null, null) };
            return new KeyValuePair<string,byte[]>(EventWire.Prefix + e.Id + ".json", EventWire.Write(e, space));
        }).ToDictionary(x => x.Key, x => x.Value);
        var overflow = new Fake { Space = space };
        Fails(() => CreateOnlyExchange.Run(overflow, space, true, missing, large), "Excess visible lists were uploaded.");
        Check(overflow.EventWrites == 0, "The provider received shopping data before the projection failed.");
        var conflictBoard = new LocalBoard { Link = new ShoppingLink { Space = space, Proof = new String('b', 64), Enabled = true } };
        foreach (var entry in pending)
            conflictBoard.Link.Events.Add(new PendingShopping { Name = entry.Key, Json = EventWire.Utf8.GetString(entry.Value), Confirmed = true });
        var orderConflict = ShoppingGraph.Project(space, JournalLocal.Read(conflictBoard.Link)).Conflicts.Single(c => c.Field == "place");
        JournalLocal.Resolve(conflictBoard, orderConflict, orderConflict.EventIds[0]);
        Check(!ShoppingGraph.Project(space, JournalLocal.Read(conflictBoard.Link)).Conflicts.Any(c => c.Field == "place"),
            "Explicit placement choice was not persisted.");
        Fails(() => JournalLocal.Resolve(conflictBoard, orderConflict, orderConflict.EventIds[1]), "Stale choice was applied.");
        if (args.Length == 4) FromAndroid(args[2], args[3], json);
        Console.WriteLine("PASS 4 shared shopping-v2 cases and reversed delivery; conditional write, replay and immutable inventory guards.");
    }
}
