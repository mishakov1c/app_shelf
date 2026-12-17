// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AppShelf.Shopping;

internal static class SharedListJournalProbe
{
    const string Room = "11111111-1111-4111-8111-111111111111";
    const string A = "22222222-2222-4222-8222-222222222222", B = "33333333-3333-4333-8333-333333333333";
    const string List = "44444444-4444-4444-8444-444444444444";
    const string Seed = "55555555-5555-4555-8555-555555555555", Rename = "66666666-6666-4666-8666-666666666666";
    const string Later = "77777777-7777-4777-8777-777777777777", Revoked = "88888888-8888-4888-8888-888888888888";
    const string Scope = "fixture:shared-room", Gen = "local-generation";
    static readonly SharedListManifest Manifest = new SharedListManifest(Room, 1, A);
    static readonly SharedListPin Pin = new SharedListPin(Scope, B, Gen, Manifest);
    static void Check(bool valid, string label) { if (!valid) throw new InvalidOperationException(label); }
    static string Name(string id) { return EventWire.Prefix + id + ".json"; }
    static byte[] Event(string id, string title, string parent)
    {
        return EventWire.Write(new ShoppingEvent {
            Id = id, Space = Room, List = List, Title = title,
            Parents = parent == null ? new string[0] : new[] { parent },
            Placement = parent == null ? new Place(null, null) : null
        }, Room);
    }

    sealed class Fixture : ISharedListReplayTransport
    {
        internal readonly Dictionary<string, SharedListRecord> Files = new Dictionary<string, SharedListRecord>();
        internal Action AfterCreate;
        internal bool Timeout;
        internal int Writes;
        public SharedListObservation Observe()
        { return new SharedListObservation(Scope, B, Gen, SharedListRole.Editor, true, true, true); }
        public SharedListManifest ReadManifest() { return Manifest; }
        public IList<string> Inventory() { return Files.Keys.ToArray(); }
        public SharedListRecord ReadVerified(string name, int maxBytes) { return Files[name]; }
        public void CreateOnly(string name, byte[] bytes)
        {
            if (Files.ContainsKey(name)) return;
            Files.Add(name, new SharedListRecord(B, bytes)); Writes++;
            if (AfterCreate != null) AfterCreate();
            if (Timeout) throw new IOException("Uncertain acknowledgment");
        }
    }

    static void Refuses(Action a, string label)
    {
        try { a(); }
        catch (IOException) { return; }
        throw new InvalidOperationException(label);
    }

    static void Main(string[] args)
    {
        string root = Path.Combine(args[0], "journal-probe-" + Guid.NewGuid().ToString("N"));
        var j = new SharedListJournal(root);
        var provider = new Fixture();
        Func<string> active = () => Gen;
        provider.Files.Add(Name(Seed), new SharedListRecord(A, Event(Seed, "Initial", null)));
        long first = j.Initialize(Pin, Manifest, provider.Observe(), active);
        long joined = j.Exchange(provider, Pin, active);
        Check(joined > first && j.NoticeBatchesAfter(Pin, 0, active).Length == 0, "Initial history is silent");
        long queued = j.Queue(Pin, joined, Name(Rename), Event(Rename, "Edited offline", Seed), active);
        provider.Timeout = true;
        Refuses(() => j.Exchange(provider, Pin, active), "Unknown result confirmed");
        var reopened = new SharedListJournal(root);
        var state = reopened.Snapshot(Pin, active);
        Check(state.Revision == queued && state.Pending.ContainsKey(Name(Rename)) &&
            state.Project().Board.Lists.Single().Title == "Initial", "Uncertain write cleared or projected pending data");
        provider.Timeout = false;
        provider.AfterCreate = () => reopened.Queue(Pin, reopened.Snapshot(Pin, active).Revision, Name(Revoked),
            Event(Revoked, "Another offline edit", Later), active);
        long second = reopened.Queue(Pin, queued, Name(Later), Event(Later, "Concurrent", Rename), active);
        Refuses(() => reopened.Exchange(provider, Pin, active), "Racing journal write acknowledged");
        state = reopened.Snapshot(Pin, active);
        Check(state.Revision == second + 1 && state.Pending.Count == 3 && provider.Writes == 2,
            "CAS race discarded queue or duplicated upload");
        provider.AfterCreate = null;
        long committed = reopened.Exchange(provider, Pin, active);
        state = new SharedListJournal(root).Snapshot(Pin, active);
        var receipt = reopened.NoticeBatchesAfter(Pin, joined, active).Single();
        Check(state.Revision == committed && state.Pending.Count == 0 && provider.Writes == 3 &&
            state.Project().Board.Lists.Single().Title == "Another offline edit" && receipt.OwnActor == B &&
            receipt.NewRecords.Values.All(x => x.Author == B) &&
            receipt.Before.Board.Lists.Single().Title == "Initial" &&
            receipt.After.Board.Lists.Single().Title == "Another offline edit", "Durable own-source receipt after retry");
        reopened.Revoke(Pin);
        Refuses(() => new SharedListJournal(root).Exchange(provider, Pin, active), "Revoked journal reopened");
        Refuses(() => reopened.NoticeBatchesAfter(Pin, joined, active), "Revoked receipt exposed");
        Check(provider.Writes == 3, "Revoked journal wrote remotely");
        Console.WriteLine("PASS shared journal durable CAS, unknown remote result, silent baseline, and revoke.");
    }
}
