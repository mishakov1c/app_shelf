using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AppShelf;

public static partial class IndependentAudit
{
    public const string PairDevice = "04800000-0000-4000-8000-000000000001";

    private static string PairDigest(byte[] bytes)
    {
        using (var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
    }

    public static void RunOccurrencePair(string replyFile)
    {
        // PocketHub CI 50498408273, commit 6f839f593c559adeaa021728c84b3800f4a56b65, android-return.jsonl.
        Assert(PairDigest(File.ReadAllBytes(replyFile))=="F7542FD90C3FF49BBA0A7BA9068CD11A09EBEFBF3E9E59E52D43FB77C613BF8F",
            "Expected the original PocketHub reply, including final LF");
        var reply=File.ReadAllLines(replyFile,new UTF8Encoding(false,true));
        Assert(reply.Length==3,"Expected three Android actions");
        PairExchange(reply,false);
        PairExchange(reply,true);
        Console.WriteLine("PASS AS-048 Windows -> PocketHub -> Windows: move, snooze, skip, conflict, replay");
    }

    // Use the actual SQLite outbox and v1 sync client against a private in-memory object store.
    private static void PairExchange(string[] reply,bool collide)
    {
        DateTime first = new DateTime(2032,4,10,18,0,0);
        DateTime shared = first.AddDays(1).AddHours(2);
        Now = first.AddDays(-1).Date.AddHours(8);
        var seed = new ReminderDocument();
        var series = Item("as048-pair",true,"daily",first);
        seed.Reminders.Add(series);
        string prefix = collide ? "competing" : "pair";
        string db = Path.Combine(Artifacts,prefix+".sqlite");
        SqliteReminderStore.Create(db,seed);
        var store = new SqliteReminderStore(db);
        var cloud = new PlanningCloud();
        var client = new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(Artifacts,"before-"+prefix+".sqlite")));
        client.Synchronize();
        var names = cloud.ListNames();
        Assert(names.Count==2,"Expected a room marker and the initial series");
        string root = names.Single(n => n.StartsWith("ph1-",StringComparison.Ordinal));
        var head = ReminderSyncEnvelope.Decode(root,cloud.Read(root));
        Assert(head.Collection=="reminders" && head.RecordId==series.Id && head.DeviceId==PairDevice &&
            ReminderSyncPayload.DecodeSeries(head).ToLocalCandidate().DueLocal==ReminderStore.ToValue(first),
            "Wrong series or anchor");

        long revision;
        var doc = store.ReadSnapshot(out revision);
        string[] states = { "moved","snoozed","skipped" };
        for(int i=0;i<states.Length;i++)
        {
            DateTime slot = first.AddDays(i);
            bool skip = i==2;
            int index=doc.Reminders.FindIndex(r=>r.Id==series.Id);
            ReminderItem advanced;
            var row=MainWindow.DetachFutureSlot(doc.Reminders[index],slot,skip?"skip":"reschedule",shared,out advanced);
            Assert(row!=null && advanced!=null,"Windows could not detach "+states[i]);
            doc.Reminders[index]=advanced;
            row.MovedByUser=i==0;
            if(skip) row.SkipReason="manual";
            doc.Reminders.Add(row);
        }
        store.Save(doc);
        var pass = client.Synchronize();
        Assert(pass.Uploaded==3 && pass.ConflictCount==0 && pass.SkippedOccurrences==0 && !pass.MorePending,
            "Three Windows actions must leave the outbox independently");
        var objects = cloud.ListNames().Except(names).ToDictionary(
            n => ReminderSyncEnvelope.Decode(n,cloud.Read(n)).RecordId,n => n);
        var output = new List<string> { cloud.Read(root) };
        for(int i=0;i<states.Length;i++)
        {
            DateTime slot = first.AddDays(i);
            string name = objects[ReminderStore.OccurrenceId(series,slot)];
            string json = cloud.Read(name);
            var envelope = ReminderSyncEnvelope.Decode(name,json);
            var action = ReminderSlotAction.Decode(envelope);
            Assert(envelope.DeviceId==PairDevice && envelope.Collection=="reminder_occurrences" &&
                action!=null && action.Original==ReminderStore.ToValue(slot) && action.Series==series.Id &&
                action.ChangedLocal==ReminderStore.ToValue(Now) && action.State==states[i] &&
                action.Effective==(i==2?null:ReminderStore.ToValue(shared)), "Slot identity or action changed");
            output.Add(json);
        }
        var replay = client.Synchronize();
        Assert(replay.Uploaded==0 && replay.ConflictCount==0 && !replay.MorePending &&
            cloud.ListNames().Count==5,"Windows replay created a duplicate");
        // Exact input consumed by PocketHub, from Windows Actions run 50498126897.
        byte[] wire = new UTF8Encoding(false,true).GetBytes(String.Join("\n",output)+"\n");
        Assert(PairDigest(wire)=="545E9BCE754BADC8E858BE7E660280601A4B3EDCA88CF8696EE9277D251B51E2",
            "Windows export changed; refresh both halves of the paired exchange");
        if(!collide)
        {
            File.WriteAllBytes(Path.Combine(Artifacts,"windows-occurrences.jsonl"),wire);
            string exchange=Environment.GetEnvironmentVariable("REMINDER_V2_EXPORT");
            if(!String.IsNullOrEmpty(exchange))
            {
                var records=new List<ReminderSyncEnvelope> { head };
                foreach(string name in objects.Values)
                    records.Add(ReminderSyncEnvelope.Decode(name,cloud.Read(name)));
                const string space="11111111-1111-4111-8111-111111111111";
                var snapshot=ReminderSnapshotV2.Create(space,"pc",1,records);
                string body=snapshot.Encode();
                Directory.CreateDirectory(exchange);
                File.WriteAllText(Path.Combine(exchange,snapshot.Name(body)),body,new UTF8Encoding(false,true));
            }
        }

        var before = store.ReadSnapshot(out revision);
        var slots = MainWindow.BuildReminderPlan(before,shared.Date,null,Now).Days[0].Slots;
        Assert(slots.Count==2 && slots.All(s=>s.Due==shared) &&
            slots.Select(s=>MainWindow.PlanOriginalSlot(s)).OrderBy(d=>d)
                .SequenceEqual(new DateTime?[] {first,first.AddDays(1)}),
            "Two occurrences with a shared deadline must be independently selectable");
        string[] ids = Enumerable.Range(0,4).Select(i=>ReminderStore.OccurrenceId(series,first.AddDays(i))).ToArray();
        var unchanged = before.Reminders.Single(r=>r.Id==ids[2]).Copy();
        string competing = ReminderStore.ToValue(shared.AddMinutes(15));
        if(collide)
        {
            before.Reminders.Single(r=>r.Id==ids[1]).DueLocal=competing;
            store.Save(before);
        }

        // Recover the immutable object name, then let the Windows client read the original bytes.
        var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(ReminderSyncEnvelope));
        string remoteSecond = null;
        foreach(string line in reply)
        {
            string name;
            using(var input=new MemoryStream(new UTF8Encoding(false,true).GetBytes(line)))
                name=((ReminderSyncEnvelope)serializer.ReadObject(input)).ObjectName();
            var remote=ReminderSyncEnvelope.Decode(name,line);
            var action=ReminderSlotAction.Decode(remote);
            Assert(remote.DeviceId=="04800000-0000-4000-8000-000000000002" &&
                action!=null && action.Series==series.Id,"Invalid PocketHub occurrence");
            string previous;
            if(objects.TryGetValue(remote.RecordId,out previous))
            {
                var parent=ReminderSyncEnvelope.Decode(previous,cloud.Read(previous));
                Assert(action.BaseDevice==PairDevice &&
                    action.BaseCounter==parent.Counter.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "Android did not reference the specific prior Windows action");
            }
            else Assert(remote.RecordId==ids[3] && !action.HasOrigin,"Unexpected new Android occurrence");
            if(remote.RecordId==ids[1]) remoteSecond=name;
            cloud.CreateIfAbsent(name,line);
        }
        var imported = client.Synchronize();
        Assert(imported.Applied==(collide?2:3) && imported.Uploaded==0 && imported.SkippedOccurrences==0 &&
            imported.ConflictCount==(collide?1:0),"Unexpected Android import counts");
        if(collide)
        {
            var pending=store.ReadSnapshot(out revision);
            Assert(imported.Conflicts[0].RecordId==ids[1] && pending.Reminders.Single(r=>r.Id==ids[1]).DueLocal==competing &&
                pending.Reminders.Single(r=>r.Id==ids[0]).TaskSkipped && pending.Reminders.Single(r=>r.Id==ids[3]).Snoozed,
                "Conflict must preserve the local edit and allow the two independent changes");
            var selected=ReminderSyncEnvelope.Decode(remoteSecond,cloud.Read(remoteSecond));
            var localPending=store.ReadPendingChanges(Int32.MaxValue).Single(e=>e.RecordId==ids[1]);
            var accepted=client.ResolveConflict(ids[1],false,remoteSecond);
            Assert(accepted.Status=="resolved" && accepted.Pass.ConflictCount==0 && accepted.Pass.Uploaded==1,
                "Could not publish the chosen Android move as an authoritative decision");
            var chosen=cloud.ListNames().Where(n=>ReminderSyncWire.IsChangeName(n)).Select(n=>ReminderSyncEnvelope.Decode(n,cloud.Read(n)))
                .Where(e=>e.RecordId==ids[1]).OrderByDescending(e=>e.Counter).First();
            var chosenAction=ReminderSlotAction.Decode(chosen);
            Assert(chosen.DeviceId==PairDevice&&chosen.Counter>Math.Max(selected.Counter,localPending.Counter)&&
                chosenAction.BaseCounter==selected.Counter.ToString(System.Globalization.CultureInfo.InvariantCulture)&&
                chosenAction.BaseDevice==selected.DeviceId&&ReminderSlotAction.Same(chosenAction,ReminderSlotAction.Decode(selected)),
                "Explicit cross-platform cloud choice did not preserve selected effective state and exact causal origin");
        }

        var reopened = new SqliteReminderStore(db);
        var restarted = new ReminderSyncClient(reopened,cloud);
        for(int attempt=0;attempt<2;attempt++)
        {
            var idle=restarted.Synchronize();
            Assert(idle.Applied==0 && idle.Uploaded==0 && idle.SkippedOccurrences==0 && idle.ConflictCount==0 &&
                !idle.MorePending && reopened.ReadPendingChanges(1).Count==0 && cloud.ListNames().Count==(collide?9:8),
                "Android replay produced extra objects, pending changes, or a conflict");
        }
        var after=reopened.ReadSnapshot(out revision);
        var rule=after.Reminders.Single(r=>r.Id==series.Id);
        Assert(after.Reminders.Count==5 && rule.Repeat=="daily" && rule.Title==series.Title &&
            rule.DueLocal==ReminderStore.ToValue(first.AddDays(4)) &&
            ReminderSyncSeries.Project(rule).DueLocal==ReminderStore.ToValue(first) &&
            unchanged.SameState(after.Reminders.Single(r=>r.Id==ids[2])),
            "Android altered the anchor, unrelated skip, or row count");
        DateTime moved=first.AddDays(2).AddHours(2).AddMinutes(30);
        DateTime snoozed=first.AddDays(3).AddMinutes(10);
        DateTime[] deadlines={first,moved,first.AddDays(2),snoozed};
        for(int i=0;i<ids.Length;i++)
        {
            var row=after.Reminders.Single(r=>r.Id==ids[i]);
            bool skip=i==0||i==2;
            Assert(row.ParentId==series.Id && row.OriginalDueLocal==ReminderStore.ToValue(first.AddDays(i)) &&
                row.DueLocal==ReminderStore.ToValue(deadlines[i]) && row.TaskSkipped==skip && row.Snoozed==!skip &&
                row.MovedByUser==(i==1) && row.Active==!skip && !row.PendingAlert,"Wrong returned state for "+ids[i]);
        }
        var day=MainWindow.BuildReminderPlan(after,moved.Date,null,Now).Days[0];
        var next=MainWindow.BuildReminderPlan(after,snoozed.Date,null,Now).Days[0];
        // The skipped slots remain technical suppressions in SQLite (checked
        // above), but no longer appear alongside outstanding work in the plan.
        Assert(day.Slots.Count==1 && day.Slots[0].Expected.Id==ids[1] &&
            !day.Slots[0].Skipped && day.Slots[0].Due==moved &&
            next.Slots.Count==1 && next.Slots[0].Expected.Id==ids[3] &&
            !next.Slots[0].Skipped && next.Slots[0].Due==snoozed &&
            MainWindow.BuildReminderPlan(after,first.Date,null,Now).Days[0].Slots.Count==0,
            "Plan duplicated, revived or lost a returned occurrence");
    }
}
