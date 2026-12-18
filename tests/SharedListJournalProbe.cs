// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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

    sealed class LeaseProvider : ISharedListGenerationLease
    {
        private readonly object gate = new object();
        private string current = Gen;
        internal bool ChangeOnAcquire;
        internal string Current { get { lock (gate) return current; } }
        internal void Restore() { lock (gate) current = Gen; }
        public IDisposable TryAcquire(string expectedGeneration)
        {
            Monitor.Enter(gate);
            if (ChangeOnAcquire)
            {
                ChangeOnAcquire = false;
                current = "changed-before-rename";
            }
            if (current == expectedGeneration) return new Held(gate);
            Monitor.Exit(gate);
            return null;
        }
        private sealed class Held : IDisposable
        {
            private readonly object gate;
            internal Held(object gate) { this.gate = gate; }
            public void Dispose() { Monitor.Exit(gate); }
        }
    }

    sealed class Fixture : ISharedListReplayTransport
    {
        internal readonly Dictionary<string, SharedListRecord> Files = new Dictionary<string, SharedListRecord>();
        internal Action AfterCreate;
        internal Action BeforeInventoryReturns;
        internal bool Timeout;
        internal bool Viewer;
        internal int Writes;
        public SharedListObservation Observe()
        { return new SharedListObservation(Scope, B, Gen, Viewer ? SharedListRole.Viewer : SharedListRole.Editor, true, !Viewer, true); }
        public SharedListManifest ReadManifest() { return Manifest; }
        public IList<string> Inventory()
        {
            var names = Files.Keys.ToArray();
            if (BeforeInventoryReturns != null) BeforeInventoryReturns();
            return names;
        }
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
        var leases = new LeaseProvider();
        var j = new SharedListJournal(root, leases);
        var provider = new Fixture();
        Func<string> active = () => leases.Current;
        provider.Files.Add(Name(Seed), new SharedListRecord(A, Event(Seed, "Initial", null)));
        long first = j.Initialize(Pin, Manifest, provider.Observe(), active);
        long joined = j.Exchange(provider, Pin, active);
        Check(joined > first && j.NoticeBatchesAfter(Pin, 0, active).Length == 0, "Initial history is silent");
        long queued = j.Queue(Pin, joined, Name(Rename), Event(Rename, "Edited offline", Seed), active);
        provider.Timeout = true;
        Refuses(() => j.Exchange(provider, Pin, active), "Unknown result confirmed");
        var reopened = new SharedListJournal(root, leases);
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
        state = new SharedListJournal(root, leases).Snapshot(Pin, active);
        var receipt = reopened.NoticeBatchesAfter(Pin, joined, active).Single();
        Check(state.Revision == committed && state.Pending.Count == 0 && provider.Writes == 3 &&
            state.Project().Board.Lists.Single().Title == "Another offline edit" && receipt.OwnActor == B &&
            receipt.NewRecords.Values.All(x => x.Author == B) &&
            receipt.Before.Board.Lists.Single().Title == "Initial" &&
            receipt.After.Board.Lists.Single().Title == "Another offline edit", "Durable own-source receipt after retry");
        reopened.Revoke(Pin);
        Refuses(() => new SharedListJournal(root, leases).Exchange(provider, Pin, active), "Revoked journal reopened");
        Refuses(() => reopened.NoticeBatchesAfter(Pin, joined, active), "Revoked receipt exposed");
        Check(provider.Writes == 3, "Revoked journal wrote remotely");
        string secondRoot = Path.Combine(root, "before-append");
        var guarded = new SharedListJournal(secondRoot, leases);
        var guardTransport = new Fixture();
        guardTransport.Files.Add(Name(Seed), new SharedListRecord(A, Event(Seed, "Initial", null)));
        guarded.Initialize(Pin, Manifest, guardTransport.Observe(), active);
        long joinedAgain = guarded.Exchange(guardTransport, Pin, active);
        leases.ChangeOnAcquire = true;
        Refuses(() => guarded.Queue(Pin, joinedAgain, Name(Rename), Event(Rename, "Not committed", Seed), active),
            "Generation changed after flush but rename still proceeded");
        leases.Restore();
        var unchanged = new SharedListJournal(secondRoot, leases).Snapshot(Pin, active);
        Check(unchanged.Revision == joinedAgain && unchanged.Pending.Count == 0, "Expired lease replaced journal");
        guarded.Queue(Pin, joinedAgain, Name(Rename), Event(Rename, "Still queued", Seed), active);
        int inventories = 0;
        guardTransport.BeforeInventoryReturns = () => { if (++inventories == 2) guarded.Revoke(Pin); };
        Refuses(() => guarded.Exchange(guardTransport, Pin, active), "Revoke before append was ignored");
        Check(inventories == 2 && guardTransport.Writes == 0, "Stale remote append reached provider");
        string demoRoot = Path.Combine(root, "demotion-after-create");
        var demo = new SharedListJournal(demoRoot, leases);
        var demoTransport = new Fixture();
        demoTransport.Files.Add(Name(Seed), new SharedListRecord(A, Event(Seed, "Initial", null)));
        demo.Initialize(Pin, Manifest, demoTransport.Observe(), active);
        long demoJoined = demo.Exchange(demoTransport, Pin, active);
        long demoQueued = demo.Queue(Pin, demoJoined, Name(Rename), Event(Rename, "Pending", Seed), active);
        demoTransport.AfterCreate = () => demoTransport.Viewer = true;
        Refuses(() => demo.Exchange(demoTransport, Pin, active), "Demoted editor acknowledged its write");
        var demoState = new SharedListJournal(demoRoot, leases).Snapshot(Pin, active);
        Check(demoState.Revision == demoQueued && demoState.Pending.ContainsKey(Name(Rename)) &&
            demoState.Project().Board.Lists.Single().Title == "Initial" && demoTransport.Writes == 1 &&
            demo.NoticeBatchesAfter(Pin, demoJoined, active).Length == 0,
            "Demotion cleared pending work, advanced projection, or wrote a receipt");
        demoTransport.Viewer = false;
        demoTransport.AfterCreate = null;
        demo.Exchange(demoTransport, Pin, active);
        Check(demo.Snapshot(Pin, active).Pending.Count == 0 && demoTransport.Writes == 1,
            "Reauthorized retry did not reconcile the same append without duplication");
        Console.WriteLine("PASS shared journal durable CAS, pre-append revoke, generation lease, unknown result, and silent baseline.");
    }
}
