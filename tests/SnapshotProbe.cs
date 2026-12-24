using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AppShelf;

internal static class SnapshotProbe
{
    private sealed class Cloud : IReminderSnapshotFolder, IReminderInventoryStore
    {
        internal Dictionary<string,string> Files=new Dictionary<string,string>();
        internal Cloud Child;
        internal bool Lose, FailDelete, FailRead;
        internal HashSet<string> TimeoutOnce = new HashSet<string>();
        internal string PersistentTimeout;
        internal Dictionary<string,int> LegacyReads = new Dictionary<string,int>();
        private readonly string scope=Guid.NewGuid().ToString("D");
        public string CacheScope { get { return scope; } }
        public string Validator(string name) { return null; }
        public string ReadHistory(string name) { return Read(name); }
        internal IList<string> DelayedListing;
        internal Dictionary<string,string> DelayedReads;
        internal int Requests;
        public IList<string> ListNames() { Requests++; return DelayedListing??Files.Keys.ToList(); }
        public IList<string> ListIfPresent() { return ListNames(); }
        public IReminderSnapshotFolder SnapshotFolder() { return Child; }
        public void EnsureFolder() {}
        public void Retire(string name)
        {
            Requests++;
            if(FailDelete) throw new IOException("delete");
            Files.Remove(name);
        }
        public string Read(string name)
        {
            Requests++;
            if(ReminderSyncWire.IsChangeName(name))
            {
                int count;
                LegacyReads.TryGetValue(name,out count);
                LegacyReads[name]=count+1;
            }
            if(FailRead) throw new IOException("read");
            if(TimeoutOnce.Remove(name)||name==PersistentTimeout) throw new IOException("Cloud request timed out.");
            string body;
            if(Files.TryGetValue(name,out body) || (DelayedReads!=null && DelayedReads.TryGetValue(name,out body)))
                return body;
            throw new IOException("Object no longer available");
        }
        public void CreateIfAbsent(string name,string body)
        {
            Requests++;
            if(Files.ContainsKey(name)&&Files[name]!=body) throw new IOException("collision");
            Files[name]=body;
            if(Lose) throw new IOException("timeout");
        }
    }
    private static Cloud root = new Cloud { Child=new Cloud() };
    private static string dir;
    private static int Count() { int n=root.Requests+root.Child.Requests; root.Requests=root.Child.Requests=0; return n; }
    private static void Check(bool ok,string label) { if(!ok) throw new Exception(label); }
    private static void Fails(Action action)
    {
        try { action(); } catch(IOException) { return; } catch(InvalidDataException) { return; }
        throw new Exception("Expected failure");
    }
    private static ReminderDocument Read(SqliteReminderStore db)
    {
        long revision; return db.ReadSnapshot(out revision);
    }
    private static SqliteReminderStore Join(string id,bool seed)
    {
        var doc=new ReminderDocument();
        if(seed) for(int i=0;i<4;i++) doc.Reminders.Add(new ReminderItem { Id="item-"+i,Title="Test "+i,Active=true,
            Repeat="daily",DueLocal=ReminderStore.ToValue(new DateTime(2035,2,8,10,0,0)) });
        var path=Path.Combine(dir,id+".sqlite");
        SqliteReminderStore.Create(path,doc);
        var db=new SqliteReminderStore(path);
        var client=new ReminderSyncClient(db,root);
        client.ConfirmFirstSync(client.PrepareFirstSync(path+".backup"));
        client.Synchronize();
        return db;
    }
    private static void Edit(SqliteReminderStore db,string title,int n)
    {
        var doc=Read(db);
        foreach(var row in doc.Reminders.Take(n)) row.Title=title+row.Id;
        db.Save(doc);
    }
    public static int Main()
    {
        try { Run(); return 0; } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    private static void Stress(ReminderSnapshotV2 seed)
    {
        var value=seed.Records.First(e=>e.Collection=="reminders");
        var held=new HashSet<string>();
        var disk=new Cloud();
        string last=null;
        var started=System.Diagnostics.Stopwatch.StartNew();
        for(int i=1;i<=10000;i++)
        {
            var series=ReminderSyncPayload.DecodeSeries(value);
            series.Title="Change "+i;
            var update=new ReminderSyncEnvelope { Collection=value.Collection,RecordId=value.RecordId,
                Counter=value.Counter+1,DeviceId=value.DeviceId,SchemaVersion=1,Payload=series.Encode() };
            update.Payload=ReminderFieldMerge.Stamp(update,value);
            var records=ReminderSnapshotV2.Compact(new[]{value,update},DateTime.Today,held);
            var next=ReminderSnapshotV2.Create(seed.Space,value.DeviceId,i,records);
            string raw=next.Encode(),name=next.Name(raw);
            disk.CreateIfAbsent(name,raw);
            var read=ReminderSnapshotV2.Decode(seed.Space,name,disk.Read(name));
            Check(read.Records.Single().SameEnvelope(update),"stale revision");
            if(last!=null) disk.Retire(last);
            last=name;
            value=update;
        }
        Check(disk.Files.Count==1&&ReminderSyncPayload.DecodeSeries(value).Title=="Change 10000","stress final");
        Console.WriteLine("PASS codec + immutable mock, 10000 sequential changes, one head, {0} ms",started.ElapsedMilliseconds);
    }
    private sealed class Legacy : IReminderSyncObjectStore
    {
        public IList<string> ListNames() { return root.ListNames(); }
        public string Read(string key) { return root.Read(key); }
        public void CreateIfAbsent(string key,string text) { root.CreateIfAbsent(key,text); }
    }

    private static bool Unchanged(Cloud cloud,Dictionary<string,string> before)
    {
        return before.Count==cloud.Files.Count && before.All(p=>cloud.Files.ContainsKey(p.Key)&&cloud.Files[p.Key]==p.Value);
    }

    private static void ReadWithTimeouts(string[] names,string phase,Action run)
    {
        root.LegacyReads.Clear();
        foreach(var n in new[]{218,404}) root.TimeoutOnce.Add(names[n-1]);
        run();
        Check(root.TimeoutOnce.Count==0 && root.LegacyReads.Count==505 &&
            names.All(name=>root.LegacyReads[name]==(name==names[217]||name==names[403]?2:1)),
            phase+" retried more than the failed object or skipped an unvalidated object");
        Console.WriteLine("PASS {0}: no usable validators, 505 legacy objects + 2 retries",phase);
    }

    private static void MigrationEntryPoints()
    {
        root=new Cloud { Child=new Cloud() };
        string space=Guid.NewGuid().ToString("D");
        root.Files[ReminderSyncSpace.ObjectName]=new ReminderSyncSpace { SpaceId=space }.Encode();
        var remote=new ReminderItem { Id="legacy-remote",Title="Remote",Active=true,Repeat="daily",
            DueLocal="2035-02-08T10:00:00" };
        var names=new string[505];
        for(int n=1;n<=names.Length;n++)
        {
            remote.Title="Remote "+n;
            var row=new ReminderSyncEnvelope { Collection="reminders",RecordId=remote.Id,
                DeviceId="legacy-phone",Counter=n,SchemaVersion=1,Payload=ReminderSyncSeries.Project(remote).Encode() };
            names[n-1]=row.ObjectName(); root.Files.Add(names[n-1],row.Encode());
        }
        var before=new Dictionary<string,string>(root.Files);
        var seed=new ReminderDocument();
        var local=remote.Copy(); local.Id="local-only-before-merge"; local.Title="Offline";
        seed.Reminders.Add(local);
        string path=Path.Combine(dir,"migration-entry.sqlite");
        SqliteReminderStore.Create(path,seed);
        var db=new SqliteReminderStore(path);
        var client=new ReminderSyncClient(db,root);
        root.PersistentTimeout=names[403];
        Fails(delegate { client.PrepareFirstSync(path+".failed"); });
        Check(root.LegacyReads.Count==404 && root.LegacyReads[names[403]]==3 &&
            root.LegacyReads.Values.Sum()==406 && !db.HasSyncBinding() && !db.SnapshotEnabled() &&
            Read(db).Reminders.Single().SameState(local) && Unchanged(root,before) && root.Child.Files.Count==0,
            "failed preview changed the source or retried the successful prefix");
        root.PersistentTimeout=null;
        ReminderSyncFirstPreview preview=null;
        ReadWithTimeouts(names,"preview",delegate { preview=client.PrepareFirstSync(path+".original"); });
        Check(preview.CanProceed && preview.LocalAdditions==1 && preview.RemoteAdditions==1 &&
            !db.HasSyncBinding() && Read(db).Reminders.Single().SameState(local),"preview changed the profile");
        // A well-formed replacement under the old object name is still corruption.
        var changed=ReminderSyncEnvelope.Decode(names[217],before[names[217]]);
        var replacement=remote.Copy(); replacement.Title="Replaced";
        changed.Payload=ReminderSyncSeries.Project(replacement).Encode();
        root.Files[names[217]]=changed.Encode();
        Fails(delegate { client.ConfirmFirstSync(preview); });
        Check(!db.HasSyncBinding() && !db.SnapshotEnabled() && Read(db).Reminders.Single().SameState(local) &&
            root.Child.Files.Count==0,"altered preview was committed");
        root.Files[names[217]]=before[names[217]];
        ReadWithTimeouts(names,"confirmation",delegate { client.ConfirmFirstSync(preview); });
        Check(db.SnapshotEnabled() && db.ReadSyncBinding()==space && db.PendingChangeCount()==1 &&
            Read(db).Reminders.Single(r=>r.Id==remote.Id).Title==remote.Title,"wrong v1 merge or missing local change");
        var original=new SqliteReminderStore(path+".original");
        var transition=new SqliteReminderStore(path+".original.v2.sqlite");
        Check(!original.HasSyncBinding() && Read(original).Reminders.Single().SameState(local) &&
            !transition.SnapshotEnabled() && transition.PendingChangeCount()==1,"invalid migration backup");
        var pending=db.ReadPendingChanges(1).Single();
        var merged=Read(db);
        root.LegacyReads.Clear();
        root.PersistentTimeout=names[217];
        bool exhausted=false;
        try { client.Synchronize(); }
        catch(ReminderMigrationReadException error)
        {
            exhausted=true;
            Check(!MainWindow.ShouldRetryReminderSync(error) && error.InnerException is IOException,
                "exhausted migration scheduled a full background retry");
        }
        Check(exhausted && !db.SnapshotReadyForAutomaticSync() &&
            MainWindow.ShouldRetryReminderSync(new IOException("Cloud request timed out.")) &&
            MainWindow.ShouldRetryReminderSync(new ReminderWebDavException(503)) &&
            !MainWindow.ShouldRetryReminderSync(new ReminderWebDavException(401)) &&
            !MainWindow.ShouldRetryReminderSync(new ReminderWebDavException(403)),
            "migration guard changed ordinary sync retry policy");
        Check(root.LegacyReads.Count==218 && root.LegacyReads[names[217]]==3 &&
            root.LegacyReads.Values.Sum()==220 && Unchanged(root,before) && root.Child.Files.Count==0 &&
            db.ReadPendingChanges(1).Single().SameEnvelope(pending) &&
            ReminderInitialSeriesSync.SameDocument(merged,Read(db)) && db.LoadSnapshots(space)["phase"]=="import",
            "persistent import error lost a queued edit, modified data or advanced phase");
        root.PersistentTimeout=null;
        var legacy=new ReminderSyncClient(db,new Legacy());
        Count();
        Fails(delegate { legacy.Synchronize(); });
        Check(Count()==0 && db.PendingChangeCount()==1,"old client reached the provider after transition");
        db=new SqliteReminderStore(path);
        string warning; bool safe;
        db.Load(out warning,out safe);
        Check(safe&&warning==null,"migration database failed to reopen");
        Check(db.SnapshotEnabled() && !db.SnapshotReadyForAutomaticSync() && Count()==0,
            "startup or timer could restart an incomplete legacy scan");
        client=new ReminderSyncClient(db,root);
        ReadWithTimeouts(names,"transition after restart",delegate { client.Synchronize(); });
        Check(db.PendingChangeCount()==0 && db.LoadSnapshots(space)["phase"]=="active" && db.SnapshotReadyForAutomaticSync() &&
            root.Child.Files.Count==1 && Unchanged(root,before),"migration failed or changed legacy objects");
        root.LegacyReads.Clear();
        client.Synchronize();
        Fails(delegate { legacy.Synchronize(); });
        string copy=path+".restored";
        db.CreateSnapshot(copy);
        var edited=Read(db); edited.Reminders.RemoveAll(r=>r.Id==remote.Id); db.Save(edited);
        Check(client.Synchronize().PendingCount==0,"imported record deletion was not published");
        var frozen=new Dictionary<string,string>(root.Child.Files);
        Fails(delegate { db.RestoreSnapshot(copy); });
        Fails(delegate { new ReminderSyncClient(new SqliteReminderStore(copy),root).Synchronize(); });
        string separate=path+".recovery";
        SqliteReminderStore.Create(separate,new ReminderDocument());
        var recovery=new SqliteReminderStore(separate);
        recovery.Load(out warning,out safe);
        Check(safe&&warning==null,"recovery database failed to open");
        recovery.RestoreSnapshot(copy);
        var recovered=new ReminderSyncClient(recovery,root);
        var conflict=recovered.PrepareFirstSync(separate+".preview");
        Check(!conflict.CanProceed && conflict.RemoteDeletions==1 &&
            Read(recovery).Reminders.Single(r=>r.Id==remote.Id).AwaitingRestoreCheck,
            "restored deleted reminder can deliver or upload before review");
        bool disconnected=false;
        Check(db.DisconnectSync(space,delegate { disconnected=true; }) && disconnected && !db.SnapshotEnabled() &&
            !db.HasSyncBinding() && Read(db).Reminders.Single().Id==local.Id && Unchanged(root.Child,frozen),
            "disconnect failed or modified remote state");
        var peer=Join("after-legacy-restore",false);
        Check(Read(peer).Reminders.Single().Id==local.Id && root.LegacyReads.Count==0 && Unchanged(root,before),
            "v1 exchange resumed or a restored reminder reappeared");
        Console.WriteLine("PASS migration failures, durable queue, same-name replacement, old writer rejection, restore and disconnect");
    }

    private static void Migration()
    {
        root=new Cloud { Child=new Cloud() };
        var seed=new ReminderDocument();
        seed.Reminders.Add(new ReminderItem { Id="legacy",Title="Legacy",Active=true,Repeat="daily",
            DueLocal=ReminderStore.ToValue(new DateTime(2034,5,2,10,0,0)) });
        string path=Path.Combine(dir,"legacy.sqlite");
        SqliteReminderStore.Create(path,seed);
        var db=new SqliteReminderStore(path);
        var old=new ReminderSyncClient(db,new Legacy());
        old.ConfirmFirstSync(old.PrepareFirstSync(path+".pre"));
        old.Synchronize();
        // Transient timeouts after many distinct reads, no validators.
        var history=new Cloud();
        var initial=root.Files.First(p=>p.Key.StartsWith("ph1-"));
        var original=ReminderSyncEnvelope.Decode(initial.Key,initial.Value);
        for(int n=1;n<=505;n++)
        {
            var row=new ReminderSyncEnvelope { Collection=original.Collection, RecordId=original.RecordId,
                Counter=n, DeviceId=original.DeviceId, SchemaVersion=original.SchemaVersion, Payload=original.Payload };
            history.Files.Add(row.ObjectName(),row.Encode());
            if(n==218||n==404) history.TimeoutOnce.Add(row.ObjectName());
        }
        var inventory=new ReminderImmutableSyncTransport(history).ReadListedWithReceipts(
            history.Files.Keys.ToList(),null,null,true);
        Check(inventory.Count==505&&history.Requests==507&&history.TimeoutOnce.Count==0,
            "migration restarted history or dropped data");
        var frozen=new Dictionary<string,string>(root.Files);
        var space=db.ReadSyncBinding();
        Edit(db,"pending",1);
        var client=new ReminderSyncClient(db,root);
        Check(!db.SnapshotEnabled() && !db.SnapshotReadyForAutomaticSync() && db.PendingChangeCount()==1,
            "premature transition or automatic v1 exchange");
        client.PrepareSnapshotTransition(path+".copy",true);
        var backup=new SqliteReminderStore(path+".copy");
        Check(!backup.SnapshotEnabled() && backup.PendingChangeCount()==1 && backup.ReadSyncBinding()==space,"bad backup");
        root.Child.Lose=true;
        Fails(delegate { client.Synchronize(); });
        Check(db.PendingChangeCount()==1,"migration acknowledged timeout");
        root.Child.Lose=false;
        db=new SqliteReminderStore(path);
        Check(db.LoadSnapshots(space)["phase"]=="import" && db.SnapshotReadyForAutomaticSync(),
            "frozen upload lost permission to finish verification after restart");
        root.LegacyReads.Clear();
        client=new ReminderSyncClient(db,root);
        client.Synchronize();
        Check(db.PendingChangeCount()==0 && db.ReadSyncBinding()==space && root.Child.Files.Count==1 &&
            db.SnapshotReadyForAutomaticSync() && root.LegacyReads.Count==0,"resume migration");
        Check(root.Files.Count==frozen.Count && frozen.All(pair=>root.Files[pair.Key]==pair.Value),"legacy changed");
        var peer=Join("after",false);
        Check(Read(peer).Reminders.Single().Title=="pendinglegacy","pending state lost");
        Console.WriteLine("PASS v1 -> v2 migration, binding, verified original, outbox, lost response, untouched legacy");
        client.Synchronize(); Count();
        // Produce an offline backlog using the actual transactional journal.
        using(var sql=new ReminderSqlConnection(path,2))
        {
            sql.Exec("BEGIN IMMEDIATE;");
            var journal=new ReminderSqlSyncJournal(sql);
            var current=journal.Current("reminders","legacy");
            var fields=ReminderSyncPayload.DecodeSeries(current);
            for(int i=1;i<=10000;i++)
            {
                fields.Title=i==10000?"pendinglegacy":"Offline "+i;
                journal.RecordLocal("reminders","legacy",fields.Encode(),true);
            }
            sql.Exec("COMMIT;");
        }
        Check(db.PendingChangeCount()==10000,"missing backlog");
        var pass=client.Synchronize();
        int send=Count();
        Check(pass.Uploaded==10000&&pass.PendingCount==0&&send==19,"backlog not compacted");
        client.Synchronize();
        Check(Count()==4 && root.Child.Files.Count==2,"history-dependent cost");
        Console.WriteLine("PASS SQLite 10000 queued revisions, 19 operations to publish (12 gate safety checks), 4 idle, two heads");
    }
    private static void PocketHub()
    {
        string folder=Environment.GetEnvironmentVariable("REMINDER_V2_INTEROP");
        if(String.IsNullOrEmpty(folder)) return;
        root=new Cloud { Child=new Cloud() };
        var space=new ReminderSyncSpace { SpaceId="11111111-1111-4111-8111-111111111111" };
        root.Files.Add(ReminderSyncSpace.ObjectName,space.Encode());
        foreach(string file in Directory.GetFiles(folder,"ph2-*.json"))
        {
            string raw=File.ReadAllText(file);
            string name=Path.GetFileName(file);
            if(ReminderSnapshotV2.Decode(space.SpaceId,name,raw).Writer=="pc") root.Child.Files.Add(name,raw);
        }
        Check(root.Child.Files.Count==1,"missing Windows input");
        var db=Join("interop",false);
        var before=Read(db);
        Check(before.Reminders.Count==4,"Windows input slots");
        foreach(string file in Directory.GetFiles(Path.Combine(folder,"reply"),"ph2-*.json"))
            root.Child.Files.Add(Path.GetFileName(file),File.ReadAllText(file));
        var pass=new ReminderSyncClient(db,root).Synchronize();
        Check(pass.ConflictCount==0&&pass.SkippedOccurrences==0&&pass.PendingCount==0,"Android response conflict");
        var doc=Read(db);
        var series=doc.Reminders.Single(r=>r.Id=="as048-pair");
        Check(series.Title=="\u041e\u0431\u043c\u0435\u043d PocketHub"&&series.Favorite,"Android series fields");
        foreach(var slot in before.Reminders.Where(r=>r.ParentId==series.Id))
            Check(doc.Reminders.Any(r=>r.Id==slot.Id&&r.DueLocal==slot.DueLocal&&
                ReminderStore.IsTaskClosed(r)==ReminderStore.IsTaskClosed(slot)),"slot lost during interop");
        Console.WriteLine("PASS Windows -> PocketHub Room -> Windows SQLite with title, favorite and three slots");
        if(Environment.GetEnvironmentVariable("REMINDER_TODAY_PAIR")=="1")
        {
            var schedule=doc.Reminders.Single(r=>r.Id=="today-25");
            var start=new DateTime(2032,4,10,11,0,0);
            Check(schedule.DueLocal==ReminderStore.ToValue(start)&&schedule.ExcludedSlots.Length==25,
                "Android 25-slot snapshot changed the cursor or truncated exclusions");
            for(int i=1;i<=25;i++)
            {
                var original=start.AddDays(i);
                var id=ReminderStore.OccurrenceId(schedule,original);
                var row=doc.Reminders.Single(r=>r.Id==id);
                Check(row.ParentId==schedule.Id&&row.MovedByUser&&row.Active&&
                    row.OriginalDueLocal==ReminderStore.ToValue(original)&&
                    row.DueLocal==ReminderStore.ToValue(original.AddHours(3))&&
                    ReminderStore.IsExcludedSlot(schedule,original),"Lost Android exception "+i);
            }
            var retry=new ReminderSyncClient(db,root).Synchronize();
            Check(retry.PendingCount==0&&retry.ConflictCount==0&&retry.SkippedOccurrences==0&&
                Read(db).Reminders.Count==30,"Replay duplicated or rejected an Android exception");
            Console.WriteLine("PASS R-T4 Android Room -> Windows SQLite 25 future exceptions including replay");
        }
    }
    private static ReminderItem ClosedStandalone(string id,DateTime due,bool skipped)
    {
        return new ReminderItem { Id=id,Title="Synthetic legacy task",Repeat="once",Active=false,
            DueLocal=ReminderStore.ToValue(due),TaskCompleted=!skipped,TaskSkipped=skipped,
            SkipReason=skipped?"manual":null,
            CompletedLocal=skipped?null:ReminderStore.ToValue(due.AddMinutes(12)) };
    }
    private static void HistoricalLocalWarning()
    {
        root=new Cloud { Child=new Cloud() };
        var doc=new ReminderDocument();
        var old=DateTime.Today.AddDays(-3).AddHours(11);
        var completed=ClosedStandalone("legacy-closed-completed",old,false);
        var skipped=ClosedStandalone("legacy-closed-skipped",old.AddHours(2),true);
        doc.Reminders.Add(completed); doc.Reminders.Add(skipped);
        string path=Path.Combine(dir,"closed-local.sqlite");
        SqliteReminderStore.Create(path,doc);
        var db=new SqliteReminderStore(path);
        var client=new ReminderSyncClient(db,root);
        client.ConfirmFirstSync(client.PrepareFirstSync(path+".backup"));
        var initial=Read(db);
        long beforeRevision; db.ReadSnapshot(out beforeRevision);
        var result=client.Synchronize();
        long afterRevision; var after=db.ReadSnapshot(out afterRevision);
        Check(result.SkippedOccurrences==0&&result.ConflictCount==0&&
            result.PendingCount==0&&result.Applied==0&&result.Uploaded==0,
            "historical standalone closure caused partial exchange");
        Check(beforeRevision==afterRevision&&after.Reminders.Count==2&&
            initial.Reminders.All(row=>after.Reminders.Single(r=>r.Id==row.Id).SameState(row)),
            "historical-only classification changed local reminder rows");
        Check(root.Child.Files.Count==1,"unexpected publication");
        var head=root.Child.Files.Single();
        Check(ReminderSnapshotV2.Decode(db.ReadSyncBinding(),head.Key,head.Value).Records.Count==0,
            "legacy closures incorrectly exported");
        Check(client.Synchronize().SkippedOccurrences==0,"repeat historical-only warning");

        var action=ReminderSlotAction.Project(completed,completed,old);
        var incoming=new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=action.Id,
            DeviceId="synthetic-peer",Counter=17,SchemaVersion=1,Payload=action.Encode() };
        var remotePass=db.ApplyRemoteSeries(new[]{incoming},db.ReadSyncBinding());
        Check(remotePass.SkippedOccurrences==1,"unmapped remote action warning was suppressed");

        var openCopy=Read(db);
        openCopy.Reminders.Add(ClosedStandalone("today-closed",DateTime.Today.AddHours(8),false));
        db.Save(openCopy);
        Check(client.Synchronize().SkippedOccurrences==1,"current-day closed action warning suppressed");

        using(var sql=new ReminderSqlConnection(path,2))
        {
            sql.Exec("BEGIN IMMEDIATE;");
            var journal=new ReminderSqlSyncJournal(sql);
            journal.RecordLocal("reminder_occurrences",action.Id,action.Encode());
            sql.Exec("COMMIT;");
        }
        var pendingPass=db.ApplyRemoteSeries(new ReminderSyncEnvelope[0],db.ReadSyncBinding());
        Check(pendingPass.SkippedOccurrences>=2&&db.PendingChangeCount()==1&&
            pendingPass.UploadBatch.Count==0,"unmapped queued action warning or queue lost");
        Console.WriteLine("PASS historical standalone closures stay local without partial status; incoming, current and pending warnings remain");
    }
    private static void Run()
    {
        dir=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        AppProfile.Configure(dir);
        ConfigStore.UseDataDirectory(dir);
        Check(ConfigStore.DirectoryPath==dir,"test isolation");
        PocketHub();
        root=new Cloud { Child=new Cloud() };
        var a=Join("a",true);
        var b=Join("b",false);
        var x=new ReminderSyncClient(a,root);
        var y=new ReminderSyncClient(b,root);
        x.Synchronize(); Count();
        x.Synchronize(); var empty=Count();
        Edit(a,"updated",4);
        var sent=x.Synchronize(); var send=Count();
        var applied=y.Synchronize(); var get=Count();
        Console.WriteLine("objects={0}+{1}, idle={2}, send4={3}, receive={4}, uploaded={5}, applied={6}",
            root.Files.Count,root.Child.Files.Count,empty,send,get,sent.Uploaded,applied.Applied);
        Check(empty==4&&send==19&&get==4&&sent.Uploaded==4&&applied.Applied==4,"cost and delivery");
        Check(Read(b).Reminders.All(r=>r.Title.StartsWith("updated")),"merged titles");
        var old=root.Child.Files.Keys.ToList();
        string restored=Path.Combine(dir,"stale.sqlite");
        a.CreateSnapshot(restored);
        Edit(a,"lost",1);
        root.Child.Lose=true;
        Fails(delegate { x.Synchronize(); });
        Check(old.All(k=>root.Child.Files.ContainsKey(k))&&a.PendingChangeCount()==1,"old snapshot/queue lost");
        root.Child.Lose=false;
        a=new SqliteReminderStore(Path.Combine(dir,"a.sqlite"));
        string warning;
        bool safe;
        a.Load(out warning,out safe);
        Check(safe,"reopen");
        x=new ReminderSyncClient(a,root);
        root.Child.FailRead=true;
        Fails(delegate { x.Synchronize(); });
        Check(a.PendingChangeCount()==1,"cache acknowledged");
        root.Child.FailRead=false;
        root.Child.FailDelete=true;
        Fails(delegate { x.Synchronize(); });
        Check(a.PendingChangeCount()==0&&root.Child.Files.Count==3,"delete recovery");
        root.Child.FailDelete=false;
        var waiting=root.Child.Files.Keys.Except(old).Single();
        var verified=root.Child.Files[waiting];
        root.Child.Files[waiting]=verified+" ";
        Fails(delegate { x.Synchronize(); });
        Check(old.All(k=>root.Child.Files.ContainsKey(k)),"retired a valid predecessor before checking the damaged head");
        root.Child.Files[waiting]=verified;
        x.Synchronize();
        Check(root.Child.Files.Count==2,"retry created duplicates");
        var changed=root.Child.Files.Keys.Except(old).Single();
        var body=root.Child.Files[changed];
        var stale=new ReminderSyncClient(new SqliteReminderStore(restored),root);
        Fails(delegate { stale.Synchronize(); });
        Check(root.Child.Files.Count==2 && root.Child.Files[changed]==body,"restored backup overwrote writer");
        var fork=ReminderSnapshotV2.Decode(a.ReadSyncBinding(),changed,body);
        string forkName=fork.Name(body+" ");
        root.Child.Files.Add(forkName,body+" ");
        Fails(delegate { y.Synchronize(); });
        root.Child.Files.Remove(forkName);
        root.Child.Files[changed]=body+" ";
        Fails(delegate { y.Synchronize(); });
        root.Child.Files.Remove(changed);
        Fails(delegate { y.Synchronize(); });
        root.Child.Files[changed]=body;
        y.Synchronize();
        Check(Read(b).Reminders.Any(r=>r.Title.StartsWith("lost")),"recovery");
        root.Child.Files[changed]=body+" ";
        Fails(delegate { y.Synchronize(); }); // Previously cached name must still detect overwrite.
        root.Child.Files[changed]=body;
        y.Synchronize();
        var c=Join("c",false);
        Check(Read(c).Reminders.Count==4&&root.Child.Files.Count==3,"third peer");
        Console.WriteLine("PASS recovery, direct receipts, rollback, fork, missing and corrupt heads, third device");
        Edit(a,"pc",1);
        Edit(b,"phone",1);
        Check(x.Synchronize().Uploaded==1,"initial rename");
        var blocked=y.Synchronize();
        Check(blocked.ConflictCount==1&&blocked.PendingCount==1&&blocked.Uploaded==0,"hidden concurrent title loss");
        var conflict=b.ReadSyncConflicts().Single();
        Check(conflict.SeriesKind=="fields-1","wrong conflict");
        var resolution=y.ResolveSeriesConflict(conflict.RecordId,true,conflict.RemoteObject);
        Check(resolution.Status=="resolved"&&resolution.Pass.ConflictCount==0&&resolution.Pass.PendingCount==0,"recurrent conflict");
        x.Synchronize();
        Check(Read(a).Reminders.Any(r=>r.Title.StartsWith("phone")),"resolution missing");
        var doc=Read(b);
        var series=doc.Reminders.First(r=>r.Id=="item-1");
        var first=new DateTime(2035,2,8,10,0,0);
        ReminderItem advanced;
        var snooze=MainWindow.DetachFutureSlot(series,first,"reschedule",first.AddMinutes(45),out advanced);
        doc.Reminders[doc.Reminders.IndexOf(series)]=advanced;
        doc.Reminders.Add(snooze);
        b.Save(doc);
        Edit(a,"independent",2);
        x.Synchronize();
        var delivered=y.Synchronize();
        Check(delivered.ConflictCount==0&&delivered.PendingCount==0&&delivered.Uploaded>0,"snooze conflict");
        x.Synchronize();
        Check(Read(a).Reminders.Exists(r=>r.Id==snooze.Id&&r.DueLocal==snooze.DueLocal)&&
              Read(b).Reminders.Exists(r=>r.Id==series.Id&&r.Title=="independentitem-1"),"lost title or snooze");
        Console.WriteLine("PASS concurrent title conflict + explicit resolution, independent snooze and title");
        for(int i=1;i<=2;i++)
        {
            var later=Read(b);
            later.Reminders.Single(r=>r.Id==snooze.Id).DueLocal=ReminderStore.ToValue(first.AddMinutes(45+i));
            b.Save(later);
            Check(y.Synchronize().PendingCount==0,"repeat snooze upload");
        }
        Check(x.Synchronize().ConflictCount==0 &&
            Read(a).Reminders.Single(r=>r.Id==snooze.Id).DueLocal==ReminderStore.ToValue(first.AddMinutes(47)),
            "missing intermediate snooze produced conflict");
        doc=Read(a);
        doc.Reminders.RemoveAll(r=>r.Id==series.Id||r.ParentId==series.Id);
        a.Save(doc);
        var deletion=x.Synchronize();
        Check(deletion.ConflictCount==0&&deletion.PendingCount==0,"pending deletion");
        var deletedB=y.Synchronize();
        var deletedC=new ReminderSyncClient(c,root).Synchronize();
        Check(deletedB.ConflictCount==0&&deletedB.SkippedOccurrences==0,"peer rejected observed snooze deletion");
        Check(deletedC.ConflictCount==0&&deletedC.SkippedOccurrences==0,"offline peer rejected deletion");
        foreach(var db in new[]{a,b,c}) Check(!Read(db).Reminders.Exists(r=>r.Id==series.Id||r.ParentId==series.Id),"resurrection");
        Console.WriteLine("PASS deletion after snooze, offline third peer");
        x.Synchronize(); y.Synchronize();
        var simultaneous=root.Child.ListNames();
        var previousHeads=new Dictionary<string,string>(root.Child.Files);
        Edit(a,"left",1);
        Edit(b,"right",1);
        Check(x.Synchronize().Uploaded==1,"first writer");
        root.Child.DelayedListing=simultaneous;
        string deferredRetire=null;
        try
        {
            // A stale listing alone cannot stand in for reading the actual
            // object. With a delayed replica both requests can still race.
            Fails(delegate { y.Synchronize(); });
            Check(b.PendingChangeCount()==1,"missing head consumed a pending change");
            root.Child.DelayedReads=previousHeads;
            Check(y.Synchronize().Uploaded==1,"second writer");
            var acknowledged=b.LoadSnapshots(b.ReadSyncBinding());
            Check(b.PendingChangeCount()==0&&acknowledged.TryGetValue("retire",out deferredRetire)&&
                root.Child.Files.ContainsKey(deferredRetire),"legacy delayed listing retired predecessor prematurely");
        }
        finally { root.Child.DelayedListing=null; root.Child.DelayedReads=null; }
        Fails(delegate { new ReminderSyncClient(c,root).Synchronize(); });
        Check(x.Synchronize().ConflictCount==1,"missed concurrent publications");
        conflict=a.ReadSyncConflicts().Single();
        resolution=x.ResolveSeriesConflict(conflict.RecordId,false,conflict.RemoteObject);
        Check(resolution.Status=="resolved"&&resolution.Pass.ConflictCount==0,"pending field decision");
        new ReminderSyncClient(c,root).Synchronize();
        Check(Read(c).Reminders.Exists(r=>r.Title=="rightitem-0"),"third peer missed resolution");
        y.Synchronize();
        Check(!b.LoadSnapshots(b.ReadSyncBinding()).ContainsKey("retire")&&!root.Child.Files.ContainsKey(deferredRetire),
            "fresh listing did not finish deferred retirement");
        Console.WriteLine("PASS racing publications, deferred retirement and third device waits for author's decision");
        MigrationEntryPoints();
        Stress(ReminderSnapshotV2.Decode(a.ReadSyncBinding(),changed,body));
        Migration();
        HistoricalLocalWarning();
    }
}
