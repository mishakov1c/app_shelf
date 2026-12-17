// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using AppShelf.Shopping;

internal static class ShoppingReverseProbe
{
    private static void Check(bool pass, string evidence)
    { if (!pass) throw new Exception(evidence); }
    private static Dictionary<string, object> Obj(object o) { return (Dictionary<string, object>)o; }
    private static IEnumerable<object> Seq(object o) { return ((IEnumerable)o).Cast<object>(); }
    private static string Id(object o) { return (string)o; }

    private sealed class Fake : IShoppingFolderV2
    {
        internal readonly Dictionary<string,byte[]> Values = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        internal string Space;
        internal bool Current = true;
        internal int EventWrites;
        public bool IsCurrent() { return Current; }
        public string ReadConfirmedParentSpace() { return Space; }
        public void Open(bool allowFolderCreation) { }
        public IList<string> Inventory() { return Values.Keys.ToArray(); }
        public byte[] Read(string name, int maxBytes) { return Values[name]; }
        public bool CreateIfAbsent(string name, byte[] bytes)
        {
            if (Values.ContainsKey(name)) return false;
            Values[name] = bytes;
            if (name.StartsWith(EventWire.Prefix, StringComparison.Ordinal)) EventWrites++;
            return true;
        }
    }

    private static void Main(string[] args)
    {
        var bytes = File.ReadAllBytes(args[0]);
        string profile = args[1];
        var json = new JavaScriptSerializer();
        using (var hash = SHA256.Create())
            Check(BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() ==
                "bdff5102da1ef45eacd6000b66b611949bb76453c701ab8bb186de127628737a", "Android production fixture pin changed.");
        if (bytes.Length < 1 || bytes.Length > EventWire.MaxInventory) throw new InvalidDataException("Malformed Android fixture.");
        var lines = EventWire.Utf8.GetString(bytes).Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        Check(lines.Length == 8, "Android CI produced an unexpected fixture shape.");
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
        var list = board.Lists.Single(x => x.Title == "Синтетический список");
        var android = board.Lists.Single(x => x.Title == "Synthetic Android copy");
        Check(board.Lists.Count == 2 && android.Items.Single().Title == "Android honey" &&
            list.Items.Select(x => x.Title).SequenceEqual(new[] { "Яблоки", "Овсянка" }) &&
            list.Items[0].Quantity == "3 кг" &&
            board.Link.Events.Count == 8 && board.Link.Events.All(x => x.Confirmed) && endpoint.EventWrites == 0,
            "Windows did not project the real Android edit and original Windows order after reopen.");
        var again = JournalLocal.Transfer(endpoint, board.Link);
        Check(again.Projection.Board.Lists.Single(x => x.Title == list.Title).Items[0].Quantity == "3 кг" &&
            endpoint.EventWrites == 0, "Retry changed the projection or uploaded a duplicate.");
        Console.WriteLine("PASS production Windows journal projected real Android return from prior Windows outbox.");
    }
}
