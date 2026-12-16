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

    private sealed class Fake : IShoppingFolderV2
    {
        internal readonly Dictionary<string,byte[]> Values = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        internal string Space;
        internal bool AllowOverwrite, Current = true;
        internal int EventWrites;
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

    private static void Main(string[] args)
    {
        byte[] fixtureBytes = File.ReadAllBytes(args[0]);
        using (var sha = SHA256.Create())
            Check(BitConverter.ToString(sha.ComputeHash(fixtureBytes)).Replace("-", "").ToLowerInvariant() ==
                "9e9b0cd6437b91d23c45f5d7ca37b675cf47312324b3a33703981751b10ddba5", "Shared fixture drifted.");
        var json = new JavaScriptSerializer();
        var fixture = Obj(json.DeserializeObject(EventWire.Utf8.GetString(fixtureBytes)));
        string space = Id(fixture["spaceId"]);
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
        Check(server.EventWrites == pending.Count && accepted.Objects.Count == pending.Count, "Replay duplicated events.");
        var bad = new Fake { Space = space, AllowOverwrite = true };
        Fails(delegate { CreateOnlyExchange.Run(bad, space, true, missing, pending); }, "Unconditional provider accepted.");
        Check(bad.EventWrites == 0, "Unconditional provider received real shopping events.");
        var changed = new Fake { Space = space, Current = false };
        Fails(delegate { CreateOnlyExchange.Run(changed, space, true, missing, pending); }, "Changed profile accepted.");
        Check(changed.Values.Count == 0, "Changed profile was contacted.");
        server.Values.Remove(pending.Keys.First());
        Fails(delegate { CreateOnlyExchange.Run(server, space, false, accepted.Objects, missing); }, "Missing trusted event accepted.");
        var valid = pending.First();
        string duplicate = EventWire.Utf8.GetString(valid.Value).Insert(1, "\"schemaVersion\":2,");
        Fails(delegate { EventWire.Read(valid.Key, EventWire.Utf8.GetBytes(duplicate), space); }, "Duplicate JSON key accepted.");
        Console.WriteLine("PASS 4 shared shopping-v2 cases and reversed delivery; conditional write, replay and immutable inventory guards.");
    }
}
