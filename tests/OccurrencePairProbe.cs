using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AppShelf;

public static partial class IndependentAudit
{
    public const string PairDevice = "04800000-0000-4000-8000-000000000001";

    // Use the actual SQLite outbox and v1 sync client against a private in-memory object store.
    public static void RunOccurrencePair()
    {
        DateTime first = new DateTime(2032,4,10,18,0,0);
        DateTime shared = first.AddDays(1).AddHours(2);
        Now = first.AddDays(-1).Date.AddHours(8);
        var seed = new ReminderDocument();
        var series = Item("as048-pair",true,"daily",first);
        seed.Reminders.Add(series);
        string db = Path.Combine(Artifacts,"pair.sqlite");
        SqliteReminderStore.Create(db,seed);
        var store = new SqliteReminderStore(db);
        var cloud = new PlanningCloud();
        var client = new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(Artifacts,"before-pair.sqlite")));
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
            var row = Item(ReminderStore.OccurrenceId(series,slot),!skip,"once",skip?slot:shared);
            row.Title=series.Title; row.ParentId=series.Id; row.OccurrenceRepeat=series.Repeat;
            row.OriginalDueLocal=ReminderStore.ToValue(slot);
            row.Snoozed=!skip; row.MovedByUser=i==0;
            row.TaskCompleted=false; row.TaskSkipped=skip; row.SkipReason=skip?"manual":null;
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
        string file = Path.Combine(Artifacts,"windows-occurrences.jsonl");
        File.WriteAllText(file,String.Join("\n",output)+"\n",new UTF8Encoding(false,true));
        Console.WriteLine("PASS AS-048 Windows v1: one daily rule, move, snooze, skip, stable replay");
    }
}
