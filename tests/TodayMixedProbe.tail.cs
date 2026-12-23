    private static readonly DateTime Start = new DateTime(2032,4,10,11,0,0);
    private const string SpaceId = "11111111-1111-4111-8111-111111111111";
    private static void SaveCloud(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder,"cloud"));
        Directory.CreateDirectory(Path.Combine(folder,"cloud","child"));
        foreach (var row in root.Files) File.WriteAllText(Path.Combine(folder,"cloud",row.Key),row.Value);
        foreach (var row in root.Child.Files) File.WriteAllText(Path.Combine(folder,"cloud","child",row.Key),row.Value);
    }
    private static void LoadCloud(string folder)
    {
        root = new Cloud { Child=new Cloud() };
        foreach (string f in Directory.GetFiles(Path.Combine(folder,"cloud"))) root.Files.Add(Path.GetFileName(f),File.ReadAllText(f));
        foreach (string f in Directory.GetFiles(Path.Combine(folder,"cloud","child"))) root.Child.Files.Add(Path.GetFileName(f),File.ReadAllText(f));
    }
    private static void CheckSlots(ReminderDocument document, int count)
    {
        var rule=document.Reminders.Single(r=>r.Id=="today-25");
        Check(rule.ExcludedSlots.Length==count && rule.DueLocal==ReminderStore.ToValue(Start),"Unexpected exclusion count / cursor");
        int checkedCount=0;
        for (int i=1;i<=25;i++)
        {
            var original=Start.AddDays(i);
            var id=ReminderStore.OccurrenceId(rule,original);
            var rows=document.Reminders.Where(x=>x.Id==id).ToList();
            if(rows.Count==0) { Check(!ReminderStore.IsExcludedSlot(rule,original),"Lost row with exclusion"); continue; }
            Check(rows.Count==1,"Duplicated occurrence");
            var row=rows[0];
            Check(row.ParentId==rule.Id && row.MovedByUser && row.Active &&
                row.OriginalDueLocal==ReminderStore.ToValue(original) &&
                row.DueLocal==ReminderStore.ToValue(original.AddHours(3)) &&
                ReminderStore.IsExcludedSlot(rule,original),"Wrong effective/original slot");
            checkedCount++;
        }
        Check(checkedCount==count,"Unexpected number of intact moved rows");
        Check(document.Reminders.Any(r=>r.Id=="as048-pair"),"Unrelated series lost");
    }
    private static void OldMixed(string fixtures)
    {
        root=new Cloud { Child=new Cloud() };
        var space=new ReminderSyncSpace{ SpaceId=SpaceId };
        root.Files.Add(ReminderSyncSpace.ObjectName,space.Encode());
        foreach(string f in Directory.GetFiles(fixtures,"ph2-*.json"))
        {
            string raw=File.ReadAllText(f), name=Path.GetFileName(f);
            if(ReminderSnapshotV2.Decode(SpaceId,name,raw).Writer=="pc") root.Child.Files.Add(name,raw);
        }
        Check(root.Child.Files.Count==1,"Missing PC snapshot");
        string replyFile=Directory.GetFiles(Path.Combine(fixtures,"reply"),"ph2-*.json").Single();
        string body=File.ReadAllText(replyFile);
        var reply=ReminderSnapshotV2.Decode(SpaceId,Path.GetFileName(replyFile),body);
        var finalSlots=reply.Records.Where(e=>e.Payload!=null && e.Collection=="reminder_occurrences")
            .Where(e=>{var slot=ReminderSlotAction.Decode(e); return slot!=null && slot.Series=="today-25";}).ToList();
        Check(finalSlots.Count==25,"Expected exactly 25 genuine Android future exception records");
        var last=finalSlots.Single(e=>ReminderSlotAction.Decode(e).Original==ReminderStore.ToValue(Start.AddDays(25)));
        var before=ReminderSnapshotV2.Create(SpaceId,reply.Writer,reply.Sequence,reply.Records.Where(e=>!Object.ReferenceEquals(e,last)).ToList());
        string beforeBody=before.Encode(),beforeName=before.Name(beforeBody);
        root.Child.Files.Add(beforeName,beforeBody);
        var db=Join("mixed",false);
        CheckSlots(Read(db),24);
        var client=new ReminderSyncClient(db,root);
        var pass24=client.Synchronize();
        Check(pass24.ConflictCount==0 && pass24.SkippedOccurrences==0,"Stable rejected 24 exclusions");
        Console.WriteLine("PASS old Windows accepts 24 exact future exceptions from new Android fixture");
        var after=ReminderSnapshotV2.Create(SpaceId,reply.Writer,checked(reply.Sequence+1),reply.Records);
        string afterBody=after.Encode(),afterName=after.Name(afterBody);
        root.Child.Files.Add(afterName,afterBody);
        root.Child.Files.Remove(beforeName);
        var pass25=client.Synchronize();
        Console.WriteLine("Old client at 25: conflicts="+pass25.ConflictCount+" skipped="+pass25.SkippedOccurrences+" pending="+pass25.PendingCount);
        Check(pass25.ConflictCount>0 || pass25.SkippedOccurrences>0,"Stable silently reported full sync at 25");
        CheckSlots(Read(db),24);
        Check(root.Child.Files.ContainsKey(afterName)&&root.Child.Files[afterName]==afterBody,"Remote 25-slot snapshot corrupted");
        var draft=Read(db);
        draft.Reminders.Single(x=>x.Id=="as048-pair").Title="Mixed-version independent edit";
        db.Save(draft);
        var edit=client.Synchronize();
        Console.WriteLine("Old independent edit: conflicts="+edit.ConflictCount+" skipped="+edit.SkippedOccurrences+" pending="+edit.PendingCount+" uploaded="+edit.Uploaded);
        Check(root.Child.Files.ContainsKey(afterName)&&root.Child.Files[afterName]==afterBody,"Old writer corrupted Android head");
        CheckSlots(Read(db),24);
        SaveCloud(dir);
        Console.WriteLine("PASS old Windows protects 25th cloud record, surfaces incomplete exchange, keeps 24 intact");
    }
    private static void NewUpgrade()
    {
        LoadCloud(dir);
        var db=new SqliteReminderStore(Path.Combine(dir,"mixed.sqlite"));
        CheckSlots(Read(db),24);
        Check(db.ReadSyncBinding()==SpaceId,"Cloud binding lost at upgrade");
        var client=new ReminderSyncClient(db,root);
        var upgraded=client.Synchronize();
        Console.WriteLine("Upgrade sync: conflicts="+upgraded.ConflictCount+" skipped="+upgraded.SkippedOccurrences+" pending="+upgraded.PendingCount+" applied="+upgraded.Applied);
        Check(upgraded.ConflictCount==0 && upgraded.SkippedOccurrences==0 && upgraded.PendingCount==0,"New client did not resolve older compatibility block");
        CheckSlots(Read(db),25);
        Check(Read(db).Reminders.Single(r=>r.Id=="as048-pair").Title=="Mixed-version independent edit","Old independent edit lost");
        var retry=client.Synchronize();
        Check(retry.ConflictCount==0 && retry.SkippedOccurrences==0 && retry.PendingCount==0,"Replay after upgrade incomplete");
        CheckSlots(Read(db),25);
        Console.WriteLine("PASS same real-format SQLite profile stable -> candidate, catches up all 25, unrelated edit and binding, replay");
    }
    private static void OldDowngrade()
    {
        var db=new SqliteReminderStore(Path.Combine(dir,"mixed.sqlite"));
        bool refused=false;
        try { Read(db); } catch(InvalidDataException) { refused=true; }
        Check(refused,"Old Windows unexpectedly read >24; re-evaluate compatibility");
        Console.WriteLine("PASS old stable refuses changed database at 25 rather than exposing invalid rows (downgrade NOT supported)");
    }
    private static void NewReadback()
    {
        var db=new SqliteReminderStore(Path.Combine(dir,"mixed.sqlite"));
        CheckSlots(Read(db),25);
        Check(db.ReadSyncBinding()==SpaceId,"Binding changed after old read attempt");
        Check(Read(db).Reminders.Single(r=>r.Id=="as048-pair").Title=="Mixed-version independent edit","Independent edit changed after old read");
        Console.WriteLine("PASS new database still fully readable after old read refusal");
    }
    public static int Main(string[] args)
    {
        try {
            dir=args[1]; Directory.CreateDirectory(dir);
            switch(args[0]) {
                case "old": OldMixed(args[2]); break;
                case "new": NewUpgrade(); break;
                case "downgrade": OldDowngrade(); break;
                case "readback": NewReadback(); break;
                default: throw new ArgumentException("Unexpected phase");
            }
            return 0;
        } catch(Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
