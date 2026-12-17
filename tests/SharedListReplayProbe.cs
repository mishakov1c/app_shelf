// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AppShelf.Shopping;

internal static class SharedListReplayProbe
{
    const string Room = "11111111-1111-4111-8111-111111111111";
    const string A = "22222222-2222-4222-8222-222222222222", B = "33333333-3333-4333-8333-333333333333";
    const string Scope = "fixture:shared-A", Generation = "fixture-generation";
    const string List = "44444444-4444-4444-8444-444444444444";
    const string Create = "55555555-5555-4555-8555-555555555555";
    const string Rename = "66666666-6666-4666-8666-666666666666";
    const string Delete = "77777777-7777-4777-8777-777777777777";
    static readonly SharedListManifest Manifest = new SharedListManifest(Room, 1, A);
    static void Check(bool valid, string label) { if (!valid) throw new InvalidOperationException(label); }
    static string Name(string id) { return EventWire.Prefix + id + ".json"; }

    private sealed class Fixture : ISharedListReplayTransport
    {
        internal readonly Dictionary<string, SharedListRecord> Records;
        internal string Actor;
        internal bool TimeoutAfterCreate, Revoked, Offline;
        internal int Writes;
        internal Fixture(string actor, Dictionary<string, SharedListRecord> records)
        { Actor = actor; Records = records; }
        public SharedListObservation Observe()
        {
            if (Offline) throw new IOException("Offline fixture");
            return Revoked ? null : new SharedListObservation(Scope, Actor, Generation,
                Actor == A ? SharedListRole.Owner : SharedListRole.Editor, true, true, true);
        }
        public SharedListManifest ReadManifest() { return Manifest; }
        public IList<string> Inventory() { return Records.Keys.ToArray(); }
        public SharedListRecord ReadVerified(string name, int maxBytes) { return Records[name]; }
        public void CreateOnly(string name, byte[] bytes)
        {
            if (!Records.ContainsKey(name))
            {
                Records.Add(name, new SharedListRecord(Actor, bytes));
                Writes++;
                if (TimeoutAfterCreate) throw new IOException("Unknown result");
            }
        }
    }

    private static Dictionary<string, byte[]> Ops(ShoppingEvent edit = null)
    {
        var result = new Dictionary<string, byte[]>();
        if (edit != null)
        {
            edit.Space = Room;
            edit.List = List;
            result.Add(Name(edit.Id), EventWire.Write(edit, Room));
        }
        return result;
    }

    private static SharedListReplayResult Run(Fixture fixture, SharedListReceipt receipt, Dictionary<string, byte[]> pending)
    {
        return SharedListReplay.Run(fixture, new SharedListPin(Scope, fixture.Actor, Generation, Manifest),
            () => Generation, receipt, pending);
    }

    private static void ExpectFailure(Action operation, string name)
    {
        try { operation(); }
        catch (IOException) { return; }
        throw new InvalidOperationException(name);
    }

    static void Main()
    {
        var files = new Dictionary<string, SharedListRecord>();
        var one = new Fixture(A, files);
        var two = new Fixture(B, files);
        var seed = Ops(new ShoppingEvent { Id = Create, Title = "Groceries", Parents = new string[0],
            Placement = new Place(null, null) });
        var a1 = Run(one, null, seed);
        var b1 = Run(two, null, Ops());
        Check(a1.Confirmed.Single() == Name(Create) && b1.Projection.Board.Lists.Single().Title == "Groceries",
            "Create and first join");
        var edit = Ops(new ShoppingEvent { Id = Rename, Title = "Picnic", Parents = new[] { Create } });
        two.Offline = true;
        ExpectFailure(() => Run(two, b1.Receipt, edit), "Offline appeared synced");
        two.Offline = false;
        two.TimeoutAfterCreate = true;
        ExpectFailure(() => Run(two, b1.Receipt, edit), "Unknown upload acknowledged");
        Check(edit.Count == 1 && two.Writes == 1, "Offline edit or pending op lost");
        two.TimeoutAfterCreate = false;
        var b2 = Run(two, b1.Receipt, edit);
        var a2 = Run(one, a1.Receipt, Ops());
        Check(two.Writes == 1 && b2.Confirmed.Single() == Name(Rename) && a2.Receipt.Records[Name(Rename)].Author == B &&
            a2.Projection.Board.Lists.Single().Title == "Picnic", "Replay without duplicate write or author loss");
        var tombstone = Ops(new ShoppingEvent { Id = Delete, Deleted = true, Parents = new[] { Rename },
            Observed = new string[0] });
        Run(one, a2.Receipt, tombstone);
        var b3 = Run(two, b2.Receipt, Ops());
        Check(!b3.Projection.Board.Lists.Any(), "Deleted list resurrected");
        var deleted = files[Name(Delete)];
        files.Remove(Name(Delete));
        ExpectFailure(() => Run(two, b3.Receipt, Ops()), "Missing known tombstone accepted");
        files.Add(Name(Delete), deleted);
        files[Name(Rename)] = new SharedListRecord(A, edit[Name(Rename)]);
        ExpectFailure(() => Run(two, b3.Receipt, Ops()), "Changed author accepted");
        two.Revoked = true;
        ExpectFailure(() => Run(two, b3.Receipt, edit), "Revoked actor accepted");
        Check(two.Writes == 1, "Unexpected extra write");
        Console.WriteLine("PASS shared replay offline, exact retry, author, tombstone and revocation.");
    }
}
