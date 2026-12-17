// SPDX-License-Identifier: GPL-3.0-only
// This executable has no network provider, credentials, UI or access to the user's profile.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace AppShelf.Workouts
{
    internal static class WorkoutCloudModel
    {
        private const string Space = "00000000-0000-4000-8000-000000000001";
        private const string Item = "00000000-0000-4000-8000-000000000002";
        private static readonly DateTime Day = new DateTime(2026, 2, 1);
        private static int passed;

        [DataContract] private sealed class Fixture
        {
            [DataMember(Name="events", IsRequired=true)] public SyncEvent[] Events = null;
        }

        private static void Check(bool success, string label)
        {
            if (!success) throw new Exception("FAIL " + label);
            Console.WriteLine("PASS cloud: " + label);
            passed++;
        }

        private static void Reject(Action operation, string label)
        {
            try { operation(); }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is SerializationException ||
                    error is Problem || error is InvalidOperationException || error is OperationCanceledException)) throw;
                Check(true, label); return;
            }
            throw new Exception("Unsafe success: " + label);
        }

        private static string Json<T>(T value) { return SyncWire.Utf8.GetString(Wire.Encode(value)); }
        private static CloudNode Node(SyncEvent e) { return new CloudNode(Space, SyncWire.Name(e.Id), Json(e), true); }
        private static SyncGraph Graph(params CloudNode[] nodes) { return new SyncGraph(Space, nodes); }

        private static void Protocol(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            Check(SyncWire.Hash(data) == "59403ab523ed4a452118ec67f40ee2b09393b4671261fd4618349d2a74632586",
                "same A/B/C/D fixture as Android");
            SyncEvent[] events = Wire.Decode<Fixture>(data).Events;
            CloudNode a = Node(events[0]), b = Node(events[1]), c = Node(events[2]), d = Node(events[3]);
            Check(a.Event.Workout.RestSeconds == 90 && a.Raw.Contains("\"future\"") && a.Raw.Contains("\"extra\":\"set\""),
                "unknown workout and set fields and rest retained");
            Journal one = Graph(a).Project(new Journal());
            Check(one.Find(Item).UpdatedAtUtc.EndsWith(".123456789Z") && one.Exercises.Single().Name == "Пример A",
                "stable exact timestamp and historical exercise catalog");
            Draft local = Draft.Edit(one.Find(Item), CultureInfo.InvariantCulture);
            local.Rows[0].Sets[0].Reps = "13";
            string id;
            Journal changed = one.Save(local, DateTime.UtcNow, out id);
            var revised = Graph(a).Record(id, changed.Find(id)).Pending.Single();
            Check(revised.Raw.Contains("\"future\"") && revised.Raw.Contains("\"extra\":\"set\"") &&
                revised.Event.Workout.RestSeconds == 90, "local edit round-trips nested v1 extensions");
            Check(!Graph(b,a,a).Conflicts.Any() && Graph(b,a).Project(one).Find(Item).Entries.Single().Sets.Single().Reps == 8,
                "out-of-order event replay and duplicate delivery");
            Check(Graph(c,a).Project(one).Workouts.Count == 0, "explicit child tombstone");
            SyncGraph conflict = Graph(a,b,c);
            Check(conflict.Conflicts.Single() == Item && conflict.Heads(Item).Count == 2 &&
                conflict.Project(one).Find(Item).RestSeconds == 90, "parallel edit/delete never silently wins");
            Reject(() => conflict.Record(Item, null), "no blind mutation of unresolved heads");
            Check(conflict.Resolve(Item,b.Event.Id).Pending.Single().Event.Parents.SequenceEqual(d.Event.Parents) &&
                !Graph(d,c,b,a).Conflicts.Any() && Graph(d,c,b,a).Project(one).Find(Item).Entries[0].Sets[0].Reps == 8,
                "resolution references all heads and converges independently of delivery order");
            Check(!conflict.Resolve(Item,c.Event.Id).Project(one).Workouts.Any(), "can explicitly choose a deletion");
            Check(!Graph().Merge(one,Graph(a)).Pending.Any(), "equal first-sync snapshots need no duplicate root");
            Check(Graph().Merge(changed,Graph(a)).Conflicts.Single() == Item, "different first-sync snapshots with one UUID stay recoverable");
            Check(Graph(a).Merge(new Journal(),Graph(a)).Project(new Journal()).Workouts.Count == 1,
                "absence from a snapshot does not request deletion");
            Reject(() => Graph(a).Merge(one,Graph()), "missing confirmed inventory fails closed");
            var other = new CloudNode(Space,b.Name,b.Raw.Replace("\"reps\":8","\"reps\":9"),true);
            string competingId = Rules.Id();
            var competing = new CloudNode(Space,SyncWire.Name(competingId),other.Raw.Replace(b.Event.Id,competingId),true);
            Check(Graph(a,b,competing).Project(new Journal()).Workouts.Count == 0,
                "fresh device does not project an arbitrary winner for conflicting remote edits");
            Reject(() => new CloudNode(Space,a.Name,a.Raw.Insert(1,"\"futureEnvelope\":true,"),true),
                "unknown envelope key rejected, nested extensions still round-trip");
            Reject(() => Graph(b), "missing parent");
            Reject(() => Graph(a,new CloudNode(Space,a.Name,a.Raw.Replace("\"reps\":3","\"reps\":4"),true)),
                "immutable id with changed payload rejected");
            Reject(() => new CloudNode(Space,b.Name,a.Raw,true), "event filename mismatch");
            Reject(() => new CloudNode(Rules.Id(),a.Name,a.Raw,true), "wrong space");
            Reject(() => new CloudNode(Space,a.Name,a.Raw.Replace("\"schemaVersion\":1","\"schemaVersion\":2"),true), "unknown event schema");
            Reject(() => new CloudNode(Space,a.Name,a.Raw.Replace("\"restSeconds\":90","\"restSeconds\":6000"),true), "invalid rest");
            Reject(() => new CloudNode(Space,a.Name,a.Raw.Replace("\"reps\":3","\"reps\":3,\"reps\":4"),true),
                "duplicate JSON property");
            Reject(() => new CloudNode(Space,a.Name,a.Raw.Replace("\"workoutId\":\"" + Item,"\"workoutId\":\"" + Rules.Id()),true),
                "payload id mismatch");
            Reject(() => new CloudNode(Space,a.Name,new String('x', SyncWire.MaxBytes + 1),true), "event size cap");
            Reject(() => new CloudNode(Space,c.Name,c.Raw.Replace("\"" + a.Event.Id + "\"",""),true), "root tombstone rejected");
            Reject(() => Graph(new CloudNode(Space,a.Name,a.Raw.Replace("\"parents\":[]","\"parents\":[\"" + b.Event.Id + "\"]"),true), b), "cycle");
            Reject(() => Graph(a, new CloudNode(Space,c.Name,c.Raw.Replace(Item,Rules.Id()),true)), "parent belongs to another workout");
            Reject(() => new CloudNode(Space,d.Name,d.Raw.Replace(c.Event.Id,b.Event.Id),true), "duplicated parent");
            Reject(() => new CloudNode(Space,d.Name,d.Raw.Replace(b.Event.Id + "\",\"" + c.Event.Id,c.Event.Id + "\",\"" + b.Event.Id),true),
                "unsorted parents");
            Check(!SyncWire.IsName("ph-space-v1.json") && !SyncWire.IsName("../" + a.Name) &&
                !SyncWire.IsName("ph1-" + a.Event.Id + ".json") && !SyncWire.IsName("phw1-ABCDEFAB-0000-4000-8000-000000000022.json"),
                "no access to reminder, noncanonical or parent names");
            string reordered = a.Raw.Replace("\"schemaVersion\":1,\"spaceId\":\"" + Space + "\"",
                "\"spaceId\":\"" + Space + "\",\"schemaVersion\":1");
            Check(reordered != a.Raw && new CloudNode(Space,a.Name,reordered,true).Identity == a.Identity, "object key order is irrelevant");
            string optional = a.Raw.Replace("\"weightGrams\":null,","").Replace(",\"restSeconds\":90","");
            string otherId = Rules.Id();
            var absent = new CloudNode(Space,a.Name,optional,true);
            var explicitNull = new CloudNode(Space,SyncWire.Name(otherId),a.Raw.Replace(a.Event.Id,otherId).Replace("\"restSeconds\":90","\"restSeconds\":null"),true);
            Check(!Graph(absent,explicitNull).Conflicts.Any() && Graph(absent,explicitNull).Heads(Item).Count == 2,
                "absent optional fields equal null across distinct heads only");
            Reject(() => Graph(absent,new CloudNode(Space,a.Name,explicitNull.Raw.Replace(otherId,a.Event.Id),true)),
                "presence of null remains significant for an immutable event");
            Reject(() => new SyncGraph(Space,Enumerable.Range(0,65).Select(k => CloudNode.Next(Space,Item,a.Event.Workout,new CloudNode[0]))),
                "head cap");
        }

        private sealed class MemoryCloud
        {
            internal string Marker = Space;
            internal bool Valid = true, Offline, LostAck, Corrupt;
            internal int Reads, Writes, Opens;
            internal readonly Dictionary<string,string> Objects = new Dictionary<string,string>();
            internal WorkoutEndpoint Endpoint(string provider = "webdav", string identity = "synthetic")
            {
                return new WorkoutEndpoint(provider,Space,identity,() => Valid,
                    delegate { Reads++; if (Offline) throw new IOException(); return Marker; },
                    delegate(bool first) { Opens++; },
                    () => (IList<string>)Objects.Keys.OrderByDescending(x => x).ToList(),
                    delegate(string name) { Reads++; return Objects[name]; },
                    delegate(string name, string body)
                    {
                        if (!SyncWire.IsName(name)) throw new InvalidDataException();
                        SyncEvent e = Wire.Decode<SyncEvent>(SyncWire.Utf8.GetBytes(body));
                        if (e.Parents.Any(id => !Objects.ContainsKey(SyncWire.Name(id)))) throw new IOException("Child before parent");
                        if (!Objects.ContainsKey(name)) { Objects.Add(name, Corrupt ? "{}" : body); Writes++; }
                        if (LostAck) throw new IOException();
                    });
            }
        }

        private sealed class Device
        {
            internal readonly Storage Store;
            internal readonly SyncVault Vault;
            internal Device(string folder)
            {
                Store = new Storage(folder);
                Vault = new SyncVault(Store);
            }
            internal string Save(string name, string reps, string id = null)
            {
                Draft draft = id == null ? new Draft(Day) : Draft.Edit(Store.Current.Find(id), CultureInfo.InvariantCulture);
                draft.Rows[0].Name = name;
                draft.Rows[0].Sets[0].Reps = reps;
                draft.Rest = "1:30";
                Journal next = Store.Current.Save(draft, DateTime.UtcNow, out id);
                Vault.Edit(next,id,false);
                return id;
            }
            internal void Run(WorkoutEndpoint target, bool manual = true)
            {
                WorkoutTransfer request = new WorkoutTransfer(target, () => Vault.Active(target.Key));
                SyncGraph remote = request.Pull(Vault.Graph,Vault.Last == null,manual);
                SyncGraph staged = Vault.Graph.Merge(Store.Current,remote);
                Vault.Commit(staged.Project(Store.Current),staged,false);
                SyncGraph sent = request.Push(staged);
                Vault.Commit(Store.Current,sent,true);
            }
        }

        private static void SetRemovalTransfer(string folder)
        {
            var cloud = new MemoryCloud();
            var endpoint = cloud.Endpoint();
            string pa = Path.Combine(folder,"set-edit-pc"), pb = Path.Combine(folder,"set-edit-peer");
            var a = new Device(pa);
            var b = new Device(pb);
            Draft seed = new Draft(Day); seed.Rest = "1:30";
            seed.Rows[0].Name = "Synthetic motion"; seed.Rows[0].Sets[0].Reps = "5";
            seed.Rows[0].Sets[1].Reps = "7"; seed.Rows[0].Sets[2].Reps = "9";
            seed.Rows[1].Name = "Other motion"; seed.Rows[1].Sets[0].Reps = "31";
            string id;
            var original = a.Store.Current.Save(seed,DateTime.UtcNow,out id);
            string mixed = Json(original)
                .Replace("\"reps\":7,\"weightGrams\":null","\"reps\":7,\"weightGrams\":1000,\"syntheticMarker\":\"removed-middle\"")
                .Replace("\"reps\":9,\"weightGrams\":null","\"reps\":9,\"weightGrams\":2500,\"syntheticMarker\":\"preserved-last\"");
            a.Vault.Edit(Storage.Parse(SyncWire.Utf8.GetBytes(mixed)),id,false);
            a.Vault.Set(endpoint.Choice(true)); b.Vault.Set(endpoint.Choice(true));
            a.Run(endpoint); b.Run(endpoint);

            Draft removal = Draft.Edit(a.Store.Current.Find(id),CultureInfo.InvariantCulture);
            removal.RemoveSet(removal.Rows[0],1);
            Draft parallel = Draft.Edit(b.Store.Current.Find(id),CultureInfo.InvariantCulture);
            parallel.Rows[0].Sets[0].Reps = "13";
            Check(a.Store.Current.Find(id).Entries[0].Sets.Count == 3 && cloud.Writes == 1,
                "unsaved removal stays absent from storage and outbox");
            string sameA, sameB;
            Journal editedA = a.Store.Current.Save(removal,DateTime.UtcNow,out sameA);
            Journal editedB = b.Store.Current.Save(parallel,DateTime.UtcNow,out sameB);
            a.Vault.Edit(editedA,sameA,false);
            b.Vault.Edit(editedB,sameB,false);
            CloudNode removalEvent = a.Vault.Graph.Pending.Single();
            Check(sameA == id && sameB == id && removalEvent.Event.Parents.Length == 1 &&
                removalEvent.Event.Workout != null && !removalEvent.Raw.Contains("removed-middle") &&
                removalEvent.Raw.Contains("preserved-last"), "set removal is a child upsert with surviving extension, not a workout tombstone");
            a.Run(endpoint); b.Run(endpoint); a.Run(endpoint);
            Check(a.Vault.Graph.Conflicts.Single() == id && b.Vault.Graph.Conflicts.Single() == id &&
                a.Store.Current.Find(id).Entries[0].Sets.Select(s => s.Reps).SequenceEqual(new [] {5,9}) &&
                b.Store.Current.Find(id).Entries[0].Sets.Select(s => s.Reps).SequenceEqual(new [] {13,7,9}),
                "opposite concurrent edits are preserved, not brought back silently");

            SyncGraph resolved = a.Vault.Graph.Resolve(id,removalEvent.Event.Id);
            a.Vault.Commit(resolved.Project(a.Store.Current),resolved,false);
            a.Run(endpoint); b.Run(endpoint);
            Check(!b.Vault.Graph.Conflicts.Any() && b.Store.Current.Find(id).Entries[0].Sets
                    .Select(s => s.WeightGrams).SequenceEqual(new int?[] {null,2500}),
                "explicit conflict choice propagates the removed middle set and exact survivor weights");

            Draft peerEdit = Draft.Edit(b.Store.Current.Find(id),CultureInfo.InvariantCulture);
            peerEdit.RemoveSet(peerEdit.Rows[0],0);
            Journal editedPeer = b.Store.Current.Save(peerEdit,DateTime.UtcNow,out sameB);
            b.Vault.Edit(editedPeer,sameB,false);
            b.Run(endpoint); a.Run(endpoint);
            a = new Device(pa); b = new Device(pb);
            a.Run(endpoint); b.Run(endpoint,false);
            Workout saved = a.Store.Current.Find(id);
            var last = saved.Entries[0].Sets.Single();
            Check(cloud.Writes == 5 && sameB == id && last.Reps == 9 && last.WeightGrams == 2500 &&
                saved.Entries[1].Sets.Single().Reps == 31 && saved.RestSeconds == 90 &&
                Json(saved).Contains("preserved-last") && !Json(saved).Contains("removed-middle") &&
                Json(saved) == Json(b.Store.Current.Find(id)), "reverse removal, restart and repeated exchange never resurrect sets");
            // CI can replay the exact v1 objects in the Android test harness.
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                Console.WriteLine("SYNTHETIC_SET_REMOVAL_V1 " + Convert.ToBase64String(SyncWire.Utf8.GetBytes(
                    String.Join("\n",a.Vault.Graph.Nodes.Select(n => n.Raw)) + "\n")));
        }

        private static void Transfer(string folder)
        {
            MemoryCloud cloud = new MemoryCloud();
            WorkoutEndpoint endpoint = cloud.Endpoint();
            string pa = Path.Combine(folder,"a"), pb = Path.Combine(folder,"b");
            Device a = new Device(pa), b = new Device(pb);
            string left = a.Save("Local A", "11"), right = b.Save("Local B", "13");
            Check(!a.Vault.Enabled && !b.Vault.Enabled && !File.Exists(Path.Combine(pa,"cloud-v1.json")), "off by default for existing journals");
            Reject(() => new WorkoutTransfer(endpoint,() => false).Pull(Graph(),true,true), "no connection by default");
            Check(cloud.Reads + cloud.Opens + cloud.Writes == 0, "opt-out has zero remote effects");
            a.Vault.Set(endpoint.Choice(true));
            b.Vault.Set(endpoint.Choice(true));
            a.Run(endpoint); b.Run(endpoint); a.Run(endpoint);
            Check(a.Store.Current.Workouts.Count == 2 && b.Store.Current.Workouts.Count == 2 &&
                a.Store.Current.Find(right).RestSeconds == 90 && b.Store.Current.Find(left).RestSeconds == 90 &&
                cloud.Objects.Count == 2, "independent local histories union without overwriting on same date");
            string before = Json(a.Store.Current);
            a.Run(endpoint,false); b.Run(endpoint,false);
            Check(cloud.Writes == 2 && Json(a.Store.Current) == before && a.Vault.Last != null, "automatic replay is idempotent");
            a.Save("Local A","17",left);
            cloud.Offline = true;
            Reject(() => a.Run(endpoint), "offline failure reported");
            cloud.Offline = false;
            a = new Device(pa);
            string pendingId = a.Vault.Graph.Pending.Single().Event.Id;
            Check(a.Vault.Enabled && a.Store.Current.Find(left).Entries[0].Sets[0].Reps == 17, "local work survives offline restart");
            cloud.LostAck = true;
            Reject(() => a.Run(endpoint), "lost upload confirmation reported");
            cloud.LostAck = false;
            a = new Device(pa);
            Check(a.Vault.Graph.Pending.Single().Event.Id == pendingId && cloud.Objects.Count == 3, "outbox retains original UUID");
            a.Run(endpoint);
            Check(!a.Vault.Graph.Pending.Any() && cloud.Writes == 3, "retry consumes existing immutable object without repost");
            b.Save("Local A","19",left);
            b.Run(endpoint);
            a.Run(endpoint);
            Check(a.Vault.Graph.Conflicts.Single() == left && b.Vault.Graph.Conflicts.Single() == left &&
                a.Store.Current.Find(left).Entries[0].Sets[0].Reps == 17 && b.Store.Current.Find(left).Entries[0].Sets[0].Reps == 19,
                "offline competing edits retain both views");
            SyncGraph choice = a.Vault.Graph.Resolve(left,pendingId);
            a.Vault.Commit(choice.Project(a.Store.Current),choice,false);
            a.Run(endpoint); b.Run(endpoint);
            Check(!b.Vault.Graph.Conflicts.Any() && b.Store.Current.Find(left).Entries[0].Sets[0].Reps == 17,
                "explicit resolution converges on both devices");
            a.Vault.Edit(a.Store.Current.Delete(left),left,true);
            a = new Device(pa);
            Check(a.Vault.Graph.Pending.Single().Event.Workout == null, "explicit deletion survives restart as tombstone");
            a.Run(endpoint); b.Run(endpoint);
            Check(b.Store.Current.Workouts.Single().Id == right, "tombstone affects only selected UUID");
            b.Save("Local B","23",right); b.Save("Local B","29",right);
            b.Run(endpoint); a.Run(endpoint);
            Check(a.Store.Current.Find(right).Entries[0].Sets.Single().Reps == 29, "multiple offline edits published parent-first");
            cloud.Marker = Rules.Id();
            int writes = cloud.Writes, opens = cloud.Opens;
            Reject(() => a.Run(endpoint), "changed marker rejected before folder access");
            cloud.Marker = Space;
            cloud.Valid = false;
            Reject(() => a.Run(endpoint), "switched account cancels request");
            cloud.Valid = true;
            Check(writes == cloud.Writes && opens == cloud.Opens && a.Vault.Enabled, "failure preserves opt-in and does not upload");
            string key = cloud.Objects.Keys.First(), body = cloud.Objects[key];
            cloud.Objects.Remove(key);
            Reject(() => a.Run(endpoint,false), "incomplete automatic listing");
            cloud.Objects[key] = body.Replace("\"schemaVersion\":1","\"schemaVersion\":2");
            Reject(() => a.Run(endpoint), "manual pass validates old immutable objects");
            cloud.Objects[key] = body;
            a.Vault.Set(endpoint.Choice(false));
            a = new Device(pa);
            Check(!a.Vault.Enabled && a.Store.Current.Workouts.Single().Id == right && cloud.Writes == writes, "disconnect is nondestructive");
            var second = new MemoryCloud();
            var other = second.Endpoint("yandex");
            a.Vault.Set(other.Choice(true));
            Reject(() => a.Run(endpoint), "no sending old scope to a new binding");
            Check(!a.Vault.Graph.Nodes.Any(), "new provider starts with separate history");
            a.Run(other);
            Check(second.Objects.Count == 1 && cloud.Objects.Count == writes, "new scope gets visible journal only; no old tombstones");
            a.Vault.Set(other.Choice(false)); a.Vault.Set(endpoint.Choice(true));
            Check(a.Vault.Graph.Nodes.Count() == cloud.Objects.Count, "old scope retained across provider change");
            string fresh = a.Save("Copy","31");
            cloud.Corrupt = true;
            Reject(() => a.Run(endpoint), "malformed read-back does not clear outbox");
            Check(a.Vault.Graph.Pending.Single().Event.Workout.Id == fresh && a.Store.Current.Workouts.Count == 2, "failed upload retains local changes");
        }

        // Captured from PocketHub's real workout engine in Android CI using two
        // AppShelf-produced revisions in an in-memory object store. No credentials,
        // personal data or network transports are involved. Replay the received
        // bytes through the durable Windows profile, not a second Android stub.
        // Byte-for-byte output of PocketHub's paired per-set test, including both
        // offline edits to C. Exercise the real Windows outbox, not a merge stub.
        private static void PairedLoads(string path, string folder)
        {
            Check(SyncWire.Hash(File.ReadAllBytes(path)) == "677496ee87b085c567d55ea19abcf8fd017686b9d0b86680c4396d5bea21b1c4",
                "original PocketHub return stream, seven weight events");
            string[] lines = File.ReadAllLines(path, SyncWire.Utf8);
            var records = lines.Select(line => new CloudNode(Space,
                SyncWire.Name(Wire.Decode<SyncEvent>(SyncWire.Utf8.GetBytes(line)).Id),line,true)).ToArray();
            Check(records.Length == 7 && SyncWire.Hash(SyncWire.Utf8.GetBytes(String.Join("\n", lines.Take(3)) + "\n")) ==
                "dfdb5293d27879b924ed584aabed098cb93167e8e19425207fa472799a6da07d" &&
                SyncWire.Hash(SyncWire.Utf8.GetBytes(String.Join("\n", new[] {0,3,1,2,4}.Select(i => lines[i])) + "\n")) ==
                "796e920bb8236f01857f02c7153e88aea8822013a8a919f71ecbb8ca20bd6b1a",
                "Android retained all five Windows events byte-for-byte");
            string a = records[0].Event.WorkoutId, b = records[1].Event.WorkoutId, c = records[2].Event.WorkoutId;
            var remote = new MemoryCloud();
            var endpoint = remote.Endpoint();
            string root = Path.Combine(folder, "paired-loads");
            var desktop = new Device(root);
            desktop.Vault.Set(endpoint.Choice(true));
            var outgoing = Graph(records.Take(5).Select(x => new CloudNode(Space,x.Name,x.Raw,false)).ToArray());
            desktop.Vault.Commit(outgoing.Project(desktop.Store.Current), outgoing, false);
            desktop = new Device(root);
            desktop.Run(endpoint);
            Check(remote.Writes == 5 && records.Take(5).All(x => remote.Objects[x.Name] == x.Raw),
                "Windows replays only the original offline queue");
            foreach (var n in records.Skip(5)) remote.Objects.Add(n.Name, n.Raw);
            desktop.Run(endpoint);
            Func<string,int?[]> loads = id => desktop.Store.Current.Find(id).Entries.Single().Sets.Select(s => s.WeightGrams).ToArray();
            Check(desktop.Store.Current.Workouts.Count == 3 && loads(a).SequenceEqual(new int?[] {8000,12125,16000,null}) &&
                loads(b).SequenceEqual(new int?[] {8125,12000,16000,null}) && loads(c).SequenceEqual(new int?[] {8000,12000,16500,null}) &&
                desktop.Vault.Graph.Conflicts.Single() == c && desktop.Vault.Graph.Heads(c).Count == 2,
                "independent edits converge; conflict keeps both loads and Windows shows its own version");
            desktop = new Device(root);
            desktop.Run(endpoint, false);
            Check(remote.Writes == 5 && desktop.Vault.Graph.Conflicts.Single() == c,
                "conflicting sessions survive an offline restart without duplicate writes");
            SyncGraph chosen = desktop.Vault.Graph.Resolve(c, records[6].Event.Id);
            desktop.Vault.Commit(chosen.Project(desktop.Store.Current), chosen, false);
            desktop.Run(endpoint); desktop.Run(endpoint);
            Check(!desktop.Vault.Graph.Conflicts.Any() && remote.Writes == 6 && remote.Objects.Count == 8 &&
                loads(c).SequenceEqual(new int?[] {8000,12000,17000,null}) && desktop.Store.Current.Workouts.Count == 3 &&
                desktop.Store.Current.Workouts.All(w => w.LocalDate == "2026-02-01" && w.RestSeconds == 75 &&
                    w.Entries.Single().ExerciseId == "641aa356-c2d2-48c8-9e03-a726d9240881" &&
                    w.Entries[0].Sets.Select(s => s.Reps).SequenceEqual(new[] {12,10,8,5}) &&
                    Json(w).Split(new[] {"fixtureExtra"},StringSplitOptions.None).Length == 4),
                "explicit PocketHub choice syncs once; same-day IDs, decimals, blank weights and unknown fields survive");
        }

        private static void RoundTrip(string path, string folder)
        {
            byte[] data = File.ReadAllBytes(path);
            Check(SyncWire.Hash(data) == "f6fe22e46361c843a69ed219dd1d9d5a6f0a2a0048250ba22bb00f791064c2e0",
                "unmodified five-event output of PocketHub's cross-client test");
            List<CloudNode> records = new List<CloudNode>();
            foreach (string line in File.ReadAllLines(path, SyncWire.Utf8))
            {
                string eventId = Wire.Decode<SyncEvent>(SyncWire.Utf8.GetBytes(line)).Id;
                records.Add(new CloudNode(Space,SyncWire.Name(eventId),line,true));
            }
            Check(records.Count == 5 && records.Select(x => x.Name).Distinct().Count() == 5,
                "Android returned five distinct, complete cloud records");
            CloudNode first = records[0], phone = records[1], second = records[2], edit = records[3], decision = records[4];
            Check(SyncWire.Hash(SyncWire.Utf8.GetBytes(first.Raw + "\n" + second.Raw + "\n")) ==
                "f60da1286fc022b97e17a1bacdca7fc07ab62ac932f4d13808eb8e1d4e862473",
                "both AppShelf records survived Android byte-for-byte");
            string pcId = first.Event.WorkoutId, phoneId = phone.Event.WorkoutId;
            Check(pcId != phoneId && first.Event.Workout.Entries[0].Sets[0].Reps == 5 &&
                second.Event.Parents.Single() == first.Event.Id && edit.Event.Parents.Single() == first.Event.Id &&
                second.Event.Workout.Entries[0].Sets[0].Reps == 7 && edit.Event.Workout.Entries[0].Sets[0].Reps == 9,
                "Android and PC independently revised the same five-rep exercise");

            string root = Path.Combine(folder,"roundtrip");
            var remote = new MemoryCloud();
            var endpoint = remote.Endpoint();
            var desktop = new Device(root);
            desktop.Vault.Set(endpoint.Choice(true));
            // Restore the two original outgoing events as the exact pending queue.
            SyncGraph pending = Graph(new CloudNode(Space,first.Name,first.Raw,false),
                new CloudNode(Space,second.Name,second.Raw,false));
            desktop.Vault.Commit(pending.Project(desktop.Store.Current), pending, false);
            desktop = new Device(root);
            desktop.Run(endpoint);
            Check(remote.Writes == 2 && remote.Objects[first.Name] == first.Raw && remote.Objects[second.Name] == second.Raw,
                "AppShelf restarts, sends parent then child and preserves their original IDs");
            remote.Objects.Add(phone.Name,phone.Raw);
            remote.Objects.Add(edit.Name,edit.Raw);
            desktop.Run(endpoint);
            Check(desktop.Vault.Graph.Conflicts.Single() == pcId && desktop.Vault.Graph.Heads(pcId).Count == 2 &&
                desktop.Vault.Graph.Heads(pcId).Select(n => n.Event.Id).SequenceEqual(decision.Event.Parents) &&
                SyncWire.Payload(desktop.Store.Current.Find(pcId)) == second.Payload,
                "Windows sees the same two conflicting versions as Android and retains its local entry");
            var fromPhone = desktop.Store.Current.Find(phoneId);
            Check(desktop.Store.Current.Workouts.Count == 2 && fromPhone.LocalDate == first.Event.Workout.LocalDate &&
                fromPhone.RestSeconds == null && fromPhone.Entries.Single().NameAtTime == "Test A" &&
                fromPhone.Entries.Single().Sets.Select(s => s.Reps).SequenceEqual(new [] {4,6,8}) &&
                fromPhone.Entries.Single().Sets.All(s => s.WeightGrams == 2750) && SyncWire.Payload(fromPhone) == phone.Payload,
                "same-day Android entry, three individual weighted sets, no implied rest");
            desktop = new Device(root);
            desktop.Run(endpoint,false);
            Check(desktop.Vault.Graph.Conflicts.Single() == pcId && remote.Writes == 2,
                "restart while conflicted neither resolves nor publishes another copy");
            remote.Objects.Add(decision.Name,decision.Raw);
            desktop.Run(endpoint);
            var resolved = desktop.Store.Current.Find(pcId);
            Check(!desktop.Vault.Graph.Conflicts.Any() && SyncWire.Payload(resolved) == decision.Payload &&
                resolved.Entries.Single().NameAtTime == "Test W" && resolved.Entries.Single().Sets.Single().Reps == 9 &&
                resolved.Entries.Single().Sets.Single().WeightGrams == 1500 && resolved.RestSeconds == 75 &&
                resolved.Entries[0].ExerciseId == first.Event.Workout.Entries[0].ExerciseId,
                "Android's explicit decision restores nine repetitions, 1500 grams and 75 seconds on Windows");
            string before = Json(desktop.Store.Current);
            desktop = new Device(root);
            desktop.Run(endpoint); desktop.Run(endpoint,false);
            Check(Json(desktop.Store.Current) == before && desktop.Store.Current.Workouts.Count == 2 &&
                desktop.Vault.Graph.Nodes.Count() == 5 && desktop.Vault.Graph.Nodes.All(n => n.Confirmed && remote.Objects[n.Name] == n.Raw) &&
                remote.Writes == 2 && remote.Objects.Count == 5,
                "bidirectional replay remains two workouts, five immutable events, no duplicate writes");
        }

        private static void ReplacedAccount(string folder)
        {
            // Exercise a realistic Windows profile where an account-scoped .pending
            // file fits MAX_PATH but a long temporary suffix on that file would not.
            string root = Path.Combine(folder,new string('x',Math.Max(1,148 - folder.Length)));
            string deviceId = Rules.Id();
            Func<string,string> identity = blob => WorkoutEndpoint.BindingIdentity("disk:/Example","yandex",deviceId,blob);
            var original = new MemoryCloud();
            var first = original.Endpoint("yandex",identity("synthetic-envelope-A"));
            var pc = new Device(root);
            pc.Vault.Set(first.Choice(true));
            string id = pc.Save("Pending-Test","4");
            string eventId = pc.Vault.Graph.Pending.Single().Event.Id;
            string target = Path.Combine(root,"cloud-" + first.Key + ".json");
            Check(File.Exists(target) && (target + ".pending." + Rules.Id() + ".tmp").Length >= 260 &&
                Directory.GetFiles(root,"*.tmp").Length == 0, "offline outbox commits in a long Windows profile with no temporary residue");
            pc = new Device(root);
            var unchanged = original.Endpoint("yandex",identity("synthetic-envelope-A"));
            Check(first.Key == unchanged.Key && pc.Vault.Active(unchanged.Key), "ordinary save and restart preserve consent");
            var different = new MemoryCloud();
            var replacement = different.Endpoint("yandex",identity("synthetic-envelope-B"));
            Reject(() => pc.Run(replacement), "same device, folder, username and copied marker but replaced credential need new opt-in");
            Check(replacement.Key != first.Key && !pc.Vault.Active(replacement.Key) &&
                different.Opens + different.Reads + different.Writes == 0 &&
                pc.Vault.Enabled && pc.Vault.Graph.Pending.Single().Event.Id == eventId && pc.Store.Current.Find(id) != null,
                "old offline queue is neither read into nor sent to the replacement account");
            Check(Directory.GetFiles(root,"*.json").All(p => !File.ReadAllText(p).Contains("synthetic-envelope")),
                "encrypted credential envelope is not copied into the journal, queue or opt-in");
            pc.Run(unchanged);
            Check(original.Writes == 1 && original.Objects.ContainsKey(SyncWire.Name(eventId)) && different.Writes == 0,
                "only the originally approved account can drain that queue");
        }

        private static void ImportCopy(string folder)
        {
            string root = Path.Combine(folder,"pre-import");
            string journal = Path.Combine(root,"journal.json");
            var remote = new MemoryCloud();
            var target = remote.Endpoint();
            var desktop = new Device(root);
            string id = desktop.Save("Synthetic","4");
            string backup = Path.Combine(root,"before-sync-" + target.Key + ".json");
            desktop.Vault.Set(target.Choice(true));
            desktop.Run(target);
            desktop.Save("Synthetic","5",id);
            Check(!File.Exists(backup) && remote.Writes == 1, "upload and offline edit do not count as an import");

            // Distinct IDs, but deliberately identical dates, exercises and values.
            Workout same = Wire.Decode<Workout>(Wire.Encode(desktop.Store.Current.Find(id)));
            same.Id = Rules.Id(); same.Entries[0].ExerciseId = Rules.Id();
            var phone = CloudNode.Next(Space,same.Id,same,new CloudNode[0]);
            remote.Objects.Add(phone.Name,phone.Raw);
            byte[] original = File.ReadAllBytes(journal).Concat(new byte[] {13,10}).ToArray();
            File.WriteAllBytes(journal,original);
            desktop = new Device(root);
            string pendingId = desktop.Vault.Graph.Pending.Single().Event.Id;
            Directory.CreateDirectory(backup); // A portable obstruction on both Windows and Unix.
            bool blocked = false;
            try { desktop.Run(target); } catch (ImportCopyException) { blocked = true; }
            Check(blocked && remote.Writes == 1 && File.ReadAllBytes(journal).SequenceEqual(original) &&
                desktop.Store.Current.Workouts.Single().Id == id && !Directory.GetFiles(root,"*.pending").Any() &&
                !Directory.GetFiles(root,"*.tmp").Any(), "failed copy stops before journal replacement and upload");
            Directory.Delete(backup);
            desktop = new Device(root);
            Check(desktop.Vault.Graph.Pending.Single().Event.Id == pendingId,
                "backup failure leaves the existing outbox intact after restart");
            desktop.Run(target);
            Check(File.ReadAllBytes(backup).SequenceEqual(original) && desktop.Store.Current.Workouts.Count == 2 &&
                desktop.Store.Current.Find(id).RestSeconds == 90 && desktop.Store.Current.Find(same.Id).RestSeconds == 90 &&
                remote.Writes == 2, "first import copies exact pre-import bytes and keeps equal sessions with distinct IDs");
            desktop.Vault.Set(target.Choice(false));
            desktop = new Device(root);
            desktop.Vault.Set(target.Choice(true));
            var deletion = CloudNode.Next(Space,same.Id,null,new [] {phone});
            remote.Objects.Add(deletion.Name,deletion.Raw);
            desktop.Run(target); desktop.Run(target,false);
            Check(desktop.Store.Current.Workouts.Single().Id == id && File.ReadAllBytes(backup).SequenceEqual(original) &&
                Directory.GetFiles(root,"before-sync-*.json").Length == 1 && remote.Writes == 2,
                "reconnect, explicit remote deletion and repeat do not replace or accumulate copies");

            // A re-bound account is a new scope even if its marker is a copy.
            var other = new MemoryCloud();
            var changed = other.Endpoint("webdav","synthetic-rebound");
            other.Objects.Add(phone.Name,phone.Raw);
            byte[] second = File.ReadAllBytes(journal);
            desktop.Vault.Set(target.Choice(false)); desktop.Vault.Set(changed.Choice(true));
            desktop.Run(changed);
            Check(File.ReadAllBytes(Path.Combine(root,"before-sync-" + changed.Key + ".json")).SequenceEqual(second) &&
                File.ReadAllBytes(backup).SequenceEqual(original) && !second.SequenceEqual(original) &&
                Directory.GetFiles(root,"before-sync-*.json").Length == 2 && other.Writes == 1 &&
                other.Objects.Keys.All(SyncWire.IsName), "rebind has its own recovery copy, never uploads copies or old queue");
            string fresh = Path.Combine(folder,"empty-device");
            var empty = new Device(fresh);
            empty.Vault.Set(changed.Choice(true)); empty.Run(changed); empty.Run(changed);
            Check(!Directory.GetFiles(fresh,"before-sync-*.json").Any() && empty.Store.Current.Workouts.Count == 2,
                "first download to an empty journal has no empty recovery copy");
        }

        private static void Recovery(string folder)
        {
            string root = Path.Combine(folder,"recovery");
            Check(SyncVault.InspectChoice(root) == null && !Directory.Exists(root),
                "settings inspect a clean profile without creating the journal directory");
            var remote = new MemoryCloud();
            var endpoint = remote.Endpoint();
            var device = new Device(root);
            string id = device.Save("Synthetic","1");
            device.Vault.Set(endpoint.Choice(true));
            device.Run(endpoint);
            string state = Path.Combine(root,"cloud-" + endpoint.Key + ".json");
            string journal = Path.Combine(root,"journal.json");
            byte[] baseline = File.ReadAllBytes(state), before = File.ReadAllBytes(journal);
            string preferences = File.ReadAllText(Path.Combine(root,"cloud-v1.json"));
            Check(!preferences.Contains("synthetic") && !preferences.Contains("Synthetic") &&
                !preferences.Contains("workouts") && !File.ReadAllText(state).Contains("synthetic"),
                "account identity hashed and no journal embedded in permission file");
            device.Save("Synthetic","2",id);
            byte[] staged = File.ReadAllBytes(state);
            // Simulate each possible ordering at a process crash, in the disposable test profile.
            File.WriteAllBytes(state,baseline);
            File.WriteAllBytes(state + ".pending",staged);
            byte[] written = File.ReadAllBytes(journal);
            SyncChoice inspected = SyncVault.InspectChoice(root);
            Check(inspected.Enabled && inspected.Key == endpoint.Key &&
                File.ReadAllBytes(state).SequenceEqual(baseline) && File.ReadAllBytes(state + ".pending").SequenceEqual(staged) &&
                File.ReadAllBytes(journal).SequenceEqual(written) && preferences == File.ReadAllText(Path.Combine(root,"cloud-v1.json")),
                "opening settings preserves a pending transaction, journal bytes and account binding");
            using (new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.None))
            using (new FileStream(state, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(SyncVault.InspectChoice(root).Enabled, "settings do not read workout entries or the cloud graph");
            var recovered = new Device(root);
            Check(recovered.Vault.Graph.Pending.Single().Event.Workout.Entries[0].Sets[0].Reps == 2 &&
                !File.Exists(state + ".pending"), "interrupted state promotion recovers the committed journal revision");
            File.WriteAllBytes(state,baseline);
            File.WriteAllBytes(journal,before);
            File.WriteAllBytes(state + ".pending",staged);
            recovered = new Device(root);
            Check(!recovered.Vault.Graph.Pending.Any() && !File.Exists(state + ".pending") &&
                recovered.Store.Current.Find(id).Entries.First().Sets.First().Reps == 1, "uncommitted edit must not be uploaded on recovery");
            var stale = new Device(root);
            recovered.Save("Synthetic","3",id);
            Reject(() => stale.Save("Synthetic","4",id), "stale offline writer cannot overwrite another instance");
            Check(new Device(root).Store.Current.Find(id).Entries[0].Sets[0].Reps == 3, "stale edit preserves the newer revision");
            var rebound = remote.Endpoint("webdav","synthetic-rebound-device");
            Reject(() => recovered.Run(rebound), "rebound device with an identical provider and space needs new opt-in");
            Check(recovered.Vault.Enabled && recovered.Vault.Graph.Pending.Count() == 1, "old binding keeps its own queue");
            Check(!Graph().Record(id,null).Nodes.Any(), "purely local removal never creates a root tombstone");
            var beyond = new MemoryCloud();
            for (int i=0; i <= SyncWire.MaxEvents; i++) beyond.Objects.Add(i.ToString(),"ignored");
            Reject(() => new WorkoutTransfer(beyond.Endpoint(),() => true).Pull(Graph(),false,true), "event-count cap checked before download");
            int calls = 0;
            var changing = new WorkoutEndpoint("webdav",Space,"temporary",() => true,() => Space, delegate { },
                () => ++calls == 1 ? new string[0] : new [] { SyncWire.Name(Rules.Id()) },
                name => null, delegate { throw new Exception("Unexpected write"); });
            Reject(() => new WorkoutTransfer(changing,() => true).Pull(Graph(),false,true), "inventory changed between reads");
        }

        private static int Main(string[] args)
        {
            string folder = Path.Combine(Path.GetTempPath(), "WorkoutCloud-" + Guid.NewGuid().ToString("N"));
            try
            {
                Protocol(args.Single());
                RoundTrip(Path.Combine(Path.GetDirectoryName(args.Single()), "workout-pc-android-v1.jsonl"), folder);
                PairedLoads(Path.Combine(Path.GetDirectoryName(args.Single()), "paired-weight-android-return.jsonl"), folder);
                Transfer(folder);
                SetRemovalTransfer(folder);
                ReplacedAccount(folder);
                ImportCopy(folder);
                Recovery(folder);
                Console.WriteLine("Workout cloud model: " + passed + " checks passed.");
                return 0;
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder,true); }
        }
    }
}
