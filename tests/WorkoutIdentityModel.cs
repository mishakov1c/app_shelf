// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using AppShelf.Workouts;

internal static class WorkoutIdentityModel
{
    const string Space = "00000000-0000-4000-8000-000000000001";
    const string Other = "00000000-0000-4000-8000-000000000002";
    static readonly string First = Id(101), Second = Id(102), Unrelated = Id(103), CustomA = Id(104), CustomB = Id(105);
    static string Id(int n) { return "71000000-0000-4000-8000-" + n.ToString("000000000000"); }
    static int passed;
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        Console.WriteLine("PASS " + label);
        passed++;
    }
    static AliasEvent Make(int n, string source, string target, params int[] parents)
    { return new AliasEvent { Space = Space, Id = Id(n), Legacy = source, Target = target, Parents = parents.Select(Id).ToArray() }; }
    static KeyValuePair<string, byte[]> Row(AliasEvent e)
    { return new KeyValuePair<string, byte[]>(AliasWire.Name(e.Id), Wire.Encode(e)); }
    static AliasGraph Graph(params AliasEvent[] items) { return new AliasGraph(Space, items.Select(Row)); }
    static void Reject(Action inspect, string label)
    {
        try { inspect(); }
        catch (InvalidDataException) { Check(true, label); return; }
        catch (SerializationException) { Check(true, label); return; }
        throw new Exception("Not rejected: " + label);
    }
    static bool Resolves(AliasGraph graph, string id, ISet<string> known, string expected, Resolution state)
    {
        Resolution actual;
        return graph.Effective(id, known, out actual) == expected && actual == state;
    }
    static Workout Session(int index, string exerciseId, string label, string date, params SetResult[] sets)
    {
        var workout = new Workout { Id = Id(500 + index), LocalDate = date, UpdatedAtUtc = date + "T12:00:00.000Z", RestSeconds = 90 };
        var row = new Entry { ExerciseId = exerciseId, NameAtTime = label }; row.Sets.AddRange(sets);
        workout.Entries.Add(row);
        return workout;
    }
    static SetResult One(int reps, int? grams = null) { return new SetResult { Reps = reps, WeightGrams = grams }; }

    private sealed class FakeAliasCloud
    {
        internal bool Exists, Active = true, FailAfterNextUpload;
        internal string Marker = Space;
        internal int Creates, Writes;
        internal readonly Dictionary<string, string> Objects = new Dictionary<string, string>(StringComparer.Ordinal);
        internal WorkoutEndpoint Endpoint(string identity, bool alias = true)
        {
            return new WorkoutEndpoint("webdav", Space, identity, delegate { return Active; },
                delegate { return Marker; },
                delegate(bool create) { if (create && !Exists) { Exists = true; Creates++; } },
                delegate { if (!Exists) throw new FileNotFoundException(); return Objects.Keys.Reverse().ToArray(); },
                delegate(string name) { return Objects[name]; },
                delegate(string name, string body)
                {
                    if (!Exists || !AliasWire.IsName(name)) throw new IOException("Wrong synthetic namespace.");
                    if (!Objects.ContainsKey(name)) { Objects.Add(name, body); Writes++; }
                    if (FailAfterNextUpload) { FailAfterNextUpload = false; throw new IOException("Synthetic response lost."); }
                }, alias);
        }
    }

    private static ExerciseAliasStore NewAliasDevice(string directory, Journal source, WorkoutEndpoint endpoint, out Storage store)
    {
        store = new Storage(directory);
        store.Commit(source);
        return new ExerciseAliasStore(store, endpoint.Space, endpoint.Key);
    }

    private static void SyncDevice(ExerciseAliasStore state, WorkoutEndpoint endpoint, bool optedIn = true)
    {
        Func<bool> active = delegate { return optedIn; };
        int version = state.Revision;
        List<ExerciseAliasCacheFile> received = new ExerciseAliasTransfer(endpoint, active).Exchange(state);
        state.ApplyRemote(endpoint, version, received, active);
    }

    private static void RejectCancel(Action action, string title)
    {
        try { action(); }
        catch (OperationCanceledException) { Check(true, title); return; }
        throw new Exception("Not rejected: " + title);
    }

    private static void TransportCases(Journal journal, ISet<string> known, string scratch)
    {
        var cloud = new FakeAliasCloud();
        var endpoint = cloud.Endpoint("Synthetic same confirmed scope");
        var other = cloud.Endpoint("Synthetic changed credential");
        var wrongArea = cloud.Endpoint("Synthetic same confirmed scope", false);
        Storage oneStore, twoStore, threeStore;
        var one = NewAliasDevice(Path.Combine(scratch, "alias-device-one"), journal, endpoint, out oneStore);
        var two = NewAliasDevice(Path.Combine(scratch, "alias-device-two"), journal, endpoint, out twoStore);
        var fresh = NewAliasDevice(Path.Combine(scratch, "alias-device-new"), journal, endpoint, out threeStore);
        byte[] firstBytes = File.ReadAllBytes(Path.Combine(oneStore.Folder,"journal.json"));
        SyncDevice(one, endpoint);
        Check(cloud.Creates == 0 && cloud.Writes == 0 && one.Snapshot().Count == 0,
            "read-only initialization does not create a new cloud folder or pending mapping");
        one.RecordConfirmedChoice(First, StandardExercise.PushUp);
        two.RecordConfirmedChoice(Second, StandardExercise.PushUp);
        RejectCancel(delegate { SyncDevice(one, endpoint, false); }, "disabled opt-in cannot publish an exercise alias");
        RejectCancel(delegate { SyncDevice(one, wrongArea); }, "the distinct namespace is required even for the same authenticated binding");
        RejectCancel(delegate { SyncDevice(one, other); }, "new credentials do not carry an old alias outbox");
        Check(cloud.Creates == 0 && cloud.Writes == 0, "denied passes did not create or write a cloud object");
        cloud.Marker = Other;
        Reject(delegate { SyncDevice(one, endpoint); }, "copying another space marker does not authorize exercise alias upload");
        cloud.Marker = Space;
        cloud.FailAfterNextUpload = true;
        try
        {
            SyncDevice(one, endpoint);
            throw new Exception("The synthetic interrupted transport incorrectly reported success.");
        }
        catch (IOException)
        {
            Check(cloud.Writes == 1 && !one.Snapshot()[0].Confirmed,
                "lost response keeps the original outbox event for idempotent retry");
        }
        SyncDevice(one, endpoint);
        SyncDevice(two, endpoint);
        SyncDevice(one, endpoint);
        SyncDevice(fresh, endpoint);
        Check(cloud.Creates == 1 && cloud.Writes == 2 && cloud.Objects.Count == 2 &&
            fresh.Snapshot().Count == 2 && fresh.Snapshot().All(x => x.Confirmed),
            "devices reconcile both immutable mappings with one folder and no duplicate upload");
        Check(Resolves(fresh.Graph, First, known, StandardExercise.PushUp, Resolution.Linked) &&
            Resolves(fresh.Graph, Second, known, StandardExercise.PushUp, Resolution.Linked) &&
            Resolves(fresh.Graph, Unrelated, known, Unrelated, Resolution.Separate),
            "a fresh device replay applies exact aliases but leaves an unrelated same-name exercise alone");
        Check(firstBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(oneStore.Folder,"journal.json"))) &&
            firstBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(threeStore.Folder,"journal.json"))),
            "alias exchange leaves raw training dates, sessions and sets byte-identical");
        string missing = cloud.Objects.Keys.First();
        string content = cloud.Objects[missing];
        cloud.Objects.Remove(missing);
        Reject(delegate { SyncDevice(fresh, endpoint); }, "partial inventory never erases a confirmed association");
        cloud.Objects.Add(missing, content);
        one.RecordConfirmedChoice(First, StandardExercise.PullUp);
        two.RecordConfirmedChoice(First, StandardExercise.Squat);
        SyncDevice(one, endpoint); SyncDevice(two, endpoint); SyncDevice(one, endpoint);
        Check(Resolves(one.Graph, First, known, First, Resolution.Competing) &&
            Resolves(two.Graph, First, known, First, Resolution.Competing),
            "two offline edits of the same identity surface a conflict on both devices");
        one.RecordConfirmedChoice(First, StandardExercise.PushUp); SyncDevice(one, endpoint); SyncDevice(two, endpoint);
        Check(Resolves(two.Graph, First, known, StandardExercise.PushUp, Resolution.Linked),
            "explicit reconciliation persists and reaches the other device");
        int priorVersion = one.Revision;
        var late = new ExerciseAliasTransfer(endpoint, delegate { return true; }).Exchange(one);
        one.RecordConfirmedChoice(First, StandardExercise.PullUp);
        try
        {
            one.ApplyRemote(endpoint, priorVersion, late, delegate { return true; });
            throw new Exception("An old incoming inventory erased a just-saved choice.");
        }
        catch (Problem e) { Check(e.Fault == Fault.Changed && one.Snapshot().Any(x => !x.Confirmed),
            "late sync cannot overwrite a just-saved local alias or its outbox"); }
        SyncDevice(one, endpoint);
        cloud.Exists = false;
        try { SyncDevice(one, endpoint); throw new Exception("Missing alias folder was treated as new."); }
        catch (FileNotFoundException)
        { Check(cloud.Creates == 1 && one.Snapshot().Count == cloud.Objects.Count, "unexpected folder loss fails closed without recreation"); }
    }

    private static void StoreCases(Journal baseline, ISet<string> known, string scratch)
    {
        const string binding = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string otherBinding = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        const string oldUppercaseId = "71ABCDEF-0000-4000-8000-000000000101";
        Journal withLegacyCase = baseline.Fork();
        withLegacyCase.Exercises.Add(new Exercise { Id = oldUppercaseId, Name = "Synthetic exercise" });
        string path = Path.Combine(scratch, "scoped-aliases");
        var history = new Storage(path);
        history.Commit(withLegacyCase);
        string journalPath = Path.Combine(path, "journal.json");
        string aliasPath = Path.Combine(path, "exercise-aliases-v1-" + binding + ".json");
        string recover = Path.Combine(path, ExerciseAliasStore.BackupName);
        byte[] original = File.ReadAllBytes(journalPath);
        var first = new ExerciseAliasStore(history, Space, binding);
        var stale = new ExerciseAliasStore(history, Space, binding);
        Check(!File.Exists(aliasPath) && !File.Exists(recover) && first.Snapshot().Count == 0,
            "inspecting a legacy profile does not write an alias or backup");
        Check(first.RecordConfirmedChoice(First, StandardExercise.PushUp) &&
            !first.RecordConfirmedChoice(First, StandardExercise.PushUp) &&
            first.Snapshot().Count == 1 && !first.Snapshot()[0].Confirmed,
            "first and repeated explicit choice persist a single pending immutable event");
        Check(File.Exists(recover) && original.SequenceEqual(File.ReadAllBytes(recover)) &&
            original.SequenceEqual(File.ReadAllBytes(journalPath)), "guarded snapshot preserves the exact old journal before alias write");
        var restart = new ExerciseAliasStore(new Storage(path), Space, binding);
        Check(Resolves(restart.Graph, First, known, StandardExercise.PushUp, Resolution.Linked) &&
            Resolves(restart.Graph, Unrelated, known, Unrelated, Resolution.Separate), "restart resolves only the chosen exercise");
        Check(restart.RecordConfirmedChoice(oldUppercaseId, StandardExercise.PullUp) &&
            Resolves(restart.Graph, oldUppercaseId, known, StandardExercise.PullUp, Resolution.Linked),
            "a restored uppercase local Guid resolves without rewriting its historical spelling");
        try
        {
            stale.RecordConfirmedChoice(First, StandardExercise.PullUp);
            throw new Exception("Stale writer unexpectedly updated alias snapshot");
        }
        catch (Problem e) { Check(e.Fault == Fault.Changed, "stale aliases cannot overwrite a concurrent choice"); }
        Check(new ExerciseAliasStore(new Storage(path), Other, otherBinding).Snapshot().Count == 0,
            "same local journal with a different binding cannot inherit the old scope outbox");
        Reject(delegate { new ExerciseAliasStore(new Storage(path), Other, binding); }, "cached events cannot be opened under a foreign space");
        Check(restart.RecordConfirmedChoice(First, null) &&
            new ExerciseAliasStore(new Storage(path), Space, binding).Snapshot().Count == 3,
            "explicit unlink is a new revision rather than deletion or event rewrite");
        Check(original.SequenceEqual(File.ReadAllBytes(recover)) && original.SequenceEqual(File.ReadAllBytes(journalPath)),
            "later choices do not overwrite the first recovery copy or raw journal");
        string failed = Path.Combine(scratch, "backup-failure");
        var second = new Storage(failed);
        second.Commit(withLegacyCase);
        string broken = Path.Combine(failed, ExerciseAliasStore.BackupName);
        Directory.CreateDirectory(broken);
        var secondAliases = new ExerciseAliasStore(second, Space, "local");
        try
        {
            secondAliases.RecordConfirmedChoice(Second, StandardExercise.PushUp);
            throw new Exception("Alias was written without a valid recovery copy.");
        }
        catch (IOException)
        {
            Check(!File.Exists(Path.Combine(failed, "exercise-aliases-v1-local.json")) &&
                original.SequenceEqual(File.ReadAllBytes(Path.Combine(failed,"journal.json"))),
                "backup failure refuses the identity change before mutating identity metadata");
        }
        Directory.Delete(broken);
        Check(secondAliases.RecordConfirmedChoice(Second, StandardExercise.PushUp) && File.Exists(broken),
            "retry after backup repair preserves the raw journal and can record the alias");
        // Restore of the original workout journal cannot restore already decided
        // duplicate identities because the choice is independent metadata.
        File.WriteAllBytes(Path.Combine(failed, "journal.json"), original);
        var restored = new ExerciseAliasStore(new Storage(failed), Space, "local");
        Check(Resolves(restored.Graph, Second, known, StandardExercise.PushUp, Resolution.Linked),
            "restoring a pre-alias JSON copy does not resurrect a previously resolved duplicate");
    }

    private static Draft DraftFor(string name)
    {
        var draft = new Draft(new DateTime(2026, 2, 1), 1);
        draft.Rows[0].Name = name;
        draft.Rows[0].Sets[0].Reps = "5";
        return draft;
    }

    private static void PickerCases(Journal baseline)
    {
        var utc = new DateTime(2026, 2, 1, 13, 0, 0, DateTimeKind.Utc);
        const string known = "Push-ups";
        var standard = DraftFor(known);
        standard.Rows[0].ChooseExercise(StandardExercise.PushUp, known);
        string id;
        var pc = new Journal().Save(standard, utc, out id);
        var phone = DraftFor("Отжимания");
        phone.Rows[0].ChooseExercise(StandardExercise.PushUp, "Отжимания");
        var other = new Journal().Save(phone, utc, out id);
        Check(pc.Exercises.Single().Id == StandardExercise.PushUp && other.Exercises.Single().Id == StandardExercise.PushUp &&
            pc.Workouts.Single().Entries.Single().NameAtTime == known &&
            other.Workouts.Single().Entries.Single().NameAtTime == "Отжимания",
            "the explicit standard has one identity while each device retains its chosen display label");
        var reused = pc.Save(phone, utc, out id);
        Check(reused.Exercises.Count == 1 && reused.Workouts.Count == 2, "two recorded workouts never duplicate a selected standard catalog entry");
        var custom = DraftFor(known);
        custom.Rows[0].ChooseExercise(null, known);
        var separate = pc.Save(custom, utc, out id);
        Check(separate.Exercises.Count == 2 && separate.Workouts[0].Entries[0].ExerciseId != StandardExercise.PushUp,
            "a deliberate custom exercise may have the exact standard display name and its own UUID");
        try
        {
            separate.Save(DraftFor(known), utc, out id);
            throw new Exception("Ambiguous spelling guessed.");
        }
        catch (Problem e) { Check(e.Fault == Fault.ExerciseChoice, "typing an ambiguous standard label requires a discrete choice"); }
        try
        {
            new Journal().Save(DraftFor(known), utc, out id);
            throw new Exception("A label alone created a duplicate standard.");
        }
        catch (Problem e) { Check(e.Fault == Fault.ExerciseChoice, "an independent device cannot silently create a fake standard by typing its name"); }
        var picked = DraftFor("Synthetic exercise");
        picked.Rows[0].ChooseExercise(Second,"Synthetic exercise");
        var edited = baseline.Save(picked, utc, out id);
        Check(edited.Workouts[0].Entries[0].ExerciseId == Second && edited.Exercises.Count == baseline.Exercises.Count,
            "two legacy custom exercises with the same spelling are selectable by exact ID");
        try
        {
            baseline.Save(DraftFor("Synthetic exercise"), utc, out id);
            throw new Exception("Ambiguous custom exercise guessed.");
        }
        catch (Problem e) { Check(e.Fault == Fault.ExerciseChoice, "two unrelated legacy custom IDs are not resolved by their label"); }
        var old = baseline.Workouts[0];
        var existing = Draft.Edit(old, System.Globalization.CultureInfo.InvariantCulture);
        existing.Rows[0].Sets[0].Reps = "8";
        edited = baseline.Save(existing, utc, out id);
        Check(id == old.Id && edited.Find(id).Entries[0].ExerciseId == old.Entries[0].ExerciseId,
            "an ordinary saved legacy workout edit never replaces its original exercise ID");
        picked.Rows[0].NameTyped("New synthetic movement");
        edited = baseline.Save(picked, utc, out id);
        Check(edited.Workouts[0].Entries[0].ExerciseId != Second,
            "manual renaming clears a previously explicit ID choice");
    }

    internal static void Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Golden JSONL and isolated test path required.");
        string push = StandardExercise.PushUp, pull = StandardExercise.PullUp;
        Check(StandardExercise.Derive("push-up") == push && StandardExercise.Derive("pull-up") == pull &&
            StandardExercise.Derive("squat") == StandardExercise.Squat, "RFC4122 v5 matches all three independently derived golden identifiers");
        var a = Make(10, First, push);
        var aAgain = Make(11, First, push);
        var b = Make(12, Second, push);
        var edit = Make(13, First, pull, 10, 11);
        var unlink = Make(14, First, null, 10, 11);
        var resolve = Make(15, First, push, 13, 14);
        var custom = Make(16, CustomA, CustomB);
        var cycle = Make(17, CustomB, CustomA);
        var stopCycle = Make(18, CustomB, null, 17);
        var known = new HashSet<string>(new[] { First, Second, Unrelated, CustomA, CustomB, push });
        Check(Resolves(Graph(a,b), First, known, push, Resolution.Linked) &&
            Resolves(Graph(a,b), Second, known, push, Resolution.Linked), "two devices explicitly link different old IDs to one standard");
        Check(Resolves(Graph(a,aAgain,b,a), First, known, push, Resolution.Linked), "identical heads and replay do not duplicate a standard");
        Check(Resolves(Graph(a,aAgain,edit,unlink), First, known, First, Resolution.Competing),
            "conflicting offline mapping/unlink keeps original exercise separate");
        Check(Resolves(Graph(resolve,unlink,edit,b,aAgain,a), First, known, push, Resolution.Linked), "explicit decision converges in reverse order");
        Check(Resolves(Graph(a,aAgain,unlink), First, known, First, Resolution.Separate), "explicit unlink leaves old identity intact");
        Check(Resolves(Graph(custom), CustomA, known, CustomB, Resolution.Linked) &&
            Resolves(Graph(custom), CustomB, known, CustomB, Resolution.Separate), "explicit custom-to-custom maps exact known IDs");
        var partial = new HashSet<string>(known); partial.Remove(CustomB);
        Check(Resolves(Graph(custom), CustomA, partial, CustomA, Resolution.UnknownTarget), "unknown target never combines history prematurely");
        Check(Resolves(Graph(custom,cycle), CustomA, known, CustomA, Resolution.Cycle) &&
            Resolves(Graph(custom,cycle), CustomB, known, CustomB, Resolution.Cycle), "custom cycle leaves both exercises separate");
        Check(Resolves(Graph(custom,cycle,stopCycle), CustomA, known, CustomB, Resolution.Linked),
            "explicitly breaking a custom cycle recovers the valid link");
        Check(Resolves(Graph(a,b,custom), Unrelated, known, Unrelated, Resolution.Separate),
            "an unselected third ID with identical name is never guessed");
        Reject(delegate { Graph(edit); }, "incomplete inventory cannot fabricate references");
        Reject(delegate { Graph(a, Make(20, Second, push, 10)); }, "foreign exercise parent is not a valid revision");
        Reject(delegate { Graph(Make(30, First, push, 31), Make(31, First, push, 30)); }, "cyclic event history rejected");
        Reject(delegate { Graph(a, Make(10, First, pull)); }, "same event ID with different data rejected");
        Reject(delegate { Graph(Make(22, push, CustomA)); }, "standard cannot be an alias source");
        Reject(delegate { Graph(Make(23, CustomA, CustomA)); }, "self custom alias rejected");
        Reject(delegate { Graph(Make(24, CustomA, null)); }, "root unlink rejected");
        Reject(delegate { Graph(a,aAgain,Make(24, First, null, 11,10)); }, "unsorted parents rejected");
        Reject(delegate { Graph(a,Make(24, First, null, 10,10)); }, "duplicate parents rejected");
        Reject(delegate { AliasWire.Read(Other, Row(a).Key, Row(a).Value); }, "foreign scope rejected");
        Reject(delegate { AliasWire.Read(Space, AliasWire.Name(Id(999)), Row(a).Value); }, "file ID mismatch rejected");
        string raw = SyncWire.Utf8.GetString(Row(a).Value);
        Reject(delegate { AliasWire.Read(Space, Row(a).Key, SyncWire.Utf8.GetBytes(raw.Remove(raw.Length - 1) + ",\"unknown\":1}")); },
            "unknown envelope key rejected");
        Reject(delegate { AliasWire.Read(Space, Row(a).Key, SyncWire.Utf8.GetBytes(raw.Insert(1, "\"schemaVersion\":1,"))); },
            "duplicate envelope key rejected");

        var journal = new Journal();
        string[] ids = { First, Second, push, Unrelated, CustomA, CustomB };
        foreach (string id in ids) journal.Exercises.Add(new Exercise { Id = id, Name = "Synthetic exercise" });
        journal.Workouts.Add(Session(0, First, "Synthetic exercise", "2026-02-01", One(2,1000), One(3,2000)));
        journal.Workouts.Add(Session(1, Second, "Synthetic exercise", "2026-02-01", One(5)));
        journal.Workouts.Add(Session(2, push, "Synthetic exercise", "2026-02-02", One(7)));
        journal.Workouts.Add(Session(3, Unrelated, "Synthetic exercise", "2026-02-02", One(11)));
        journal.Workouts.Add(Session(4, CustomA, "Synthetic exercise", "2026-02-02", One(4)));
        journal.Workouts.Add(Session(5, CustomB, "Synthetic exercise", "2026-02-02", One(6)));
        Rules.Validate(journal);
        byte[] previous = Wire.Encode(journal);
        var model = Graph(a,aAgain,b,edit,unlink,resolve,custom,cycle,stopCycle);
        Dictionary<string,int> totals = new Dictionary<string,int>(StringComparer.Ordinal);
        foreach (var item in journal.Workouts.SelectMany(x => x.Entries))
        {
            Resolution state;
            string key = model.Effective(item.ExerciseId, known, out state);
            int total = 0; totals.TryGetValue(key, out total);
            totals[key] = total + item.Sets.Sum(y => y.Reps);
        }
        Check(totals[push] == 17 && totals[Unrelated] == 11 && totals[CustomB] == 10 && totals.Count == 3,
            "stats aggregate only explicit logical identities, not the common label");
        Check(previous.SequenceEqual(Wire.Encode(journal)) && journal.Workouts.Count == 6 &&
            journal.Workouts[0].LocalDate == journal.Workouts[1].LocalDate &&
            journal.Workouts[0].Entries[0].Sets[1].WeightGrams == 2000 && journal.Workouts[0].RestSeconds == 90,
            "history identities, same-day sessions, original bytes, weights and rest remain untouched");
        string[] replayOrder = new[] { a,aAgain,b,edit,unlink,resolve,custom,cycle,stopCycle }.Select(x => SyncWire.Utf8.GetString(Row(x).Value)).ToArray();
        byte[] fixture = File.ReadAllBytes(args[0]);
        byte[] replay = new UTF8Encoding(false).GetBytes(String.Join("\n", replayOrder) + "\n");
        Check(fixture.SequenceEqual(replay) && SyncWire.Hash(fixture) ==
            "edfb0bc325ad41bf4f8f73987c6082d2218f786879115b8558ab594e1c25f86f", "cross-platform v1 fixture round-trips byte-for-byte");
        var projection = new ExerciseAliasProjection(journal, null, model);
        var modern = new WorkoutProgress(journal, new DateTime(2026, 2, 2), projection.Resolve,
            delegate(string id, string name) { return projection.Label(id, name, false); });
        Check(modern.ExerciseChoices.Count == 3 && modern.SeriesByIdentity(push).Sum(d => d.Reps) == 17 &&
            modern.SeriesByIdentity(Unrelated).Single().Reps == 11 &&
            modern.SeriesByIdentity(CustomB).Single().Reps == 10 && modern.SeriesByIdentity(First).Count == 0,
            "runtime progress uses confirmed canonical/custom IDs while leaving an equally named unrelated exercise separate");
        Check(modern.SeriesByIdentity(push).First().Sessions.Count == 2 &&
            modern.SeriesByIdentity(push).First().Sessions[0].Rows[0].Any(x => x.WeightGrams != null),
            "identity projection retains same-day workout and recorded weight boundaries");
        Check(modern.RecordByIdentity(push).Grams == 2000 &&
            modern.RecordByIdentity(push).Day == new DateTime(2026, 2, 1) &&
            modern.SeriesByIdentity(push).Sum(day => day.VolumeGramReps) == 8000 &&
            modern.RecordByIdentity(Unrelated) == null && modern.RecordByIdentity(CustomB) == null,
            "canonical loads merge only confirmed identities; same-name exercises never inherit another record");
        var divergent = new ExerciseAliasProjection(journal, Graph(Make(88, First, pull)), model);
        Check(divergent.Resolve(First) == First,
            "a differing independent local and cloud choice is not silently projected into one group");
        PickerCases(journal);
        StoreCases(journal, known, args[1]);
        TransportCases(journal, known, args[1]);
        Console.WriteLine("Workout exercise identity passed=" + passed + "; failed=0");
    }
}
