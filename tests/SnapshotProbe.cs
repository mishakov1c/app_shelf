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
    private static SqliteReminderStore Join(string id,bool seed,DateTime? anchor=null)
    {
        var doc=new ReminderDocument();
        if(seed) for(int i=0;i<4;i++) doc.Reminders.Add(new ReminderItem { Id="item-"+i,Title="Test "+i,Active=true,
            Repeat="daily",DueLocal=ReminderStore.ToValue(anchor??new DateTime(2035,2,8,10,0,0)) });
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
        try
        {
            string mode=Environment.GetEnvironmentVariable("HISTORICAL_OCCURRENCE_PAIR_MODE");
            if(mode=="deleted-terminal-import")
                DeletedTerminalNativeImport(Environment.GetEnvironmentVariable("DELETED_TERMINAL_PAIR_INPUT"));
            else if(mode=="export"||mode=="verify")
                HistoricalNativePair(mode,Environment.GetEnvironmentVariable("HISTORICAL_OCCURRENCE_PAIR"));
            else if(mode=="confirm-export"||mode=="confirm-verify"||mode=="confirm-local")
                SingleHistoricalNativePair(mode,Environment.GetEnvironmentVariable("HISTORICAL_OCCURRENCE_PAIR"));
            else if(mode=="weekday-anchor") WeekdayAnchorHistoricalAgreement();
            else Run();
            return 0;
        }
        catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    // Synthetic exact wire interchange with the Android Room implementation.
    // Only a test profile and mock cloud are used. The SQLite backup is
    // included solely to resume the exact same writer and pre-existing journal.
    private static void HistoricalNativePair(string mode,string output)
    {
        Check(!String.IsNullOrEmpty(output),"pair output required");
        dir=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName()); Directory.CreateDirectory(dir);
        AppProfile.Configure(dir); ConfigStore.UseDataDirectory(dir);
        root=new Cloud{Child=new Cloud()};
        string path=Path.Combine(dir,"historical-pair.sqlite");
        if(mode=="verify")
        {
            File.Copy(Path.Combine(output,"fixture.sqlite"),path);
            foreach(var file in Directory.GetFiles(Path.Combine(output,"resolved"),"*.json"))
            {
                string name=Path.GetFileName(file), raw=File.ReadAllText(file);
                if(name==ReminderSyncSpace.ObjectName) root.Files.Add(name,raw);
                else root.Child.Files.Add(name,raw);
            }
            Check(root.Files.ContainsKey(ReminderSyncSpace.ObjectName),"returned native space marker missing");
            var db=new SqliteReminderStore(path); var client=new ReminderSyncClient(db,root);
            Check(db.CanEditInbox(),"returned fixture not in active v3");
            var before=Read(db);
            var applied=client.Synchronize();
            Check(applied.SkippedOccurrences==0&&applied.ConflictCount==0&&applied.PendingCount==0,
                "Windows did not accept Android historical decisions: partial="+applied.SkippedOccurrences+" conflict="+applied.ConflictCount+" pending="+applied.PendingCount);
            db=new SqliteReminderStore(path); client=new ReminderSyncClient(db,root);
            var repeat=client.Synchronize(); var rows=Read(db).Reminders;
            Check(repeat.SkippedOccurrences==0&&repeat.ConflictCount==0&&repeat.PendingCount==0&&
                rows.Count==4&&rows.All(r=>String.IsNullOrEmpty(r.ParentId))&&
                rows.Exists(r=>r.Id=="historical-pair-android-independent"),
                "Windows repeat/restart resurrected old slot or lost independent Android task");
            foreach(var existing in before.Reminders)
                Check(rows.Exists(r=>r.Id==existing.Id&&r.Title==existing.Title&&r.Repeat==existing.Repeat&&
                    r.DueLocal==existing.DueLocal&&r.ScheduleEpoch==existing.ScheduleEpoch),
                    "Windows historical decision changed independent schedule");
            Check(db.ReadSyncConflicts(true).Count==0,"Windows repeated partial details remained");
            Console.WriteLine("PASS actual Windows SQLite adopted nine Android historical decisions, no repeated partial, no resurrection, independent Android root and original schedules intact");
            return;
        }
        Directory.CreateDirectory(output);
        var anchor=DateTime.Today.AddDays(3).AddHours(9);
        var doc=new ReminderDocument();
        doc.Reminders.Add(new ReminderItem{Id="historical-pair-a",Title="Synthetic book",Repeat="daily",Active=true,
            ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor)});
        doc.Reminders.Add(new ReminderItem{Id="historical-pair-b",Title="Synthetic inbox check",Repeat="daily",Active=true,
            ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor.AddHours(1))});
        doc.Reminders.Add(new ReminderItem{Id="historical-pair-control",Title="Synthetic independent control",Repeat="once",Active=true,
            ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor.AddDays(1))});
        SqliteReminderStore.Create(path,doc);
        var pc=new SqliteReminderStore(path); var x=new ReminderSyncClient(pc,root);
        x.ConfirmFirstSync(x.PrepareFirstSync(path+".backup")); x.Synchronize();
        var peer=Join("historical-pair-peer",false); var y=new ReminderSyncClient(peer,root);
        x.Synchronize(); y.Synchronize();
        x.PrepareInboxActivation(); y.Synchronize(); x.MarkInboxReady(); y.MarkInboxReady(); x.ActivateInbox();
        y.Synchronize(); x.Synchronize();
        Check(pc.CanEditInbox()&&peer.CanEditInbox(),"historical pair gate");
        string space=pc.ReadSyncBinding();
        var records=new List<ReminderSyncEnvelope>(); var accepted=new List<ReminderSyncEnvelope>();
        for(int i=0;i<10;i++)
        {
            string id=i<7?"historical-pair-a":"historical-pair-b";
            DateTime old=DateTime.Today.AddDays(-12+i).AddHours(i<7?9:10);
            var closed=TerminalAction(id,old,"skipped");
            if(i<9)
            {
                var open=TerminalAction(id,old,i%2==0?"moved":"snoozed");
                var rival=RemoteTerminal(open,200+i*10); rival.DeviceId="historical-pair-old";
                records.Add(rival);
                if(i==0)
                {
                    var alternate=TerminalAction(id,old,"snoozed"); alternate.Effective=ReminderStore.ToValue(old.AddMinutes(75));
                    var third=RemoteTerminal(alternate,202+i*10); third.DeviceId="historical-pair-third"; records.Add(third);
                }
                closed.BaseCounter=(201+i*10).ToString(System.Globalization.CultureInfo.InvariantCulture);
                closed.BaseDevice="historical-pair-missing";
            }
            var winner=RemoteTerminal(closed,205+i*10); winner.DeviceId="historical-pair-accepted";
            records.Add(winner); accepted.Add(winner);
        }
        using(var sql=new ReminderSqlConnection(path,2))
        {
            sql.Exec("BEGIN IMMEDIATE;"); var journal=new ReminderSqlSyncJournal(sql);
            foreach(var e in accepted) journal.ApplyRemote(e,delegate {});
            sql.Exec("COMMIT;");
        }
        var localState=pc.LoadSnapshots(space);
        var peerState=peer.LoadSnapshots(space);
        var heads=root.Child.Files.ToList().Where(pair=>!ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Control).ToList();
        Check(heads.Count==2,"historical pair requires two data heads");
        foreach(var pair in heads)
        {
            var old=ReminderSnapshotV2.Decode(space,pair.Key,pair.Value);
            var updated=ReminderSnapshotV2.Create(space,old.Writer,old.Sequence+1,old.Records.Concat(records).ToList());
            updated.Version=old.Version; updated.Gate=old.Gate;
            string raw=updated.Encode(),name=updated.Name(raw);
            root.Child.Files.Remove(pair.Key); root.Child.Files.Add(name,raw);
            localState.Remove(pair.Key); localState[name]=raw;
            if(localState["own"]==pair.Key) localState["own"]=name;
            peerState.Remove(pair.Key); peerState[name]=raw;
            if(peerState["own"]==pair.Key) peerState["own"]=name;
        }
        pc.SaveSnapshots(localState,null); peer.SaveSnapshots(peerState,null);
        var stage=Path.Combine(output,"unresolved"); Directory.CreateDirectory(stage);
        foreach(var pair in root.Child.Files) File.WriteAllText(Path.Combine(stage,pair.Key),pair.Value,new System.Text.UTF8Encoding(false));
        Check(root.Files.ContainsKey(ReminderSyncSpace.ObjectName),"native space marker missing");
        File.WriteAllText(Path.Combine(stage,ReminderSyncSpace.ObjectName),root.Files[ReminderSyncSpace.ObjectName],new System.Text.UTF8Encoding(false));
        pc.CreateSnapshot(Path.Combine(output,"fixture.sqlite"));
        var first=x.Synchronize();
        Check(first.SkippedOccurrences==9&&first.ConflictCount==9&&first.PendingCount==0&&
            pc.ReadSyncConflicts(true).Count==9&&Read(pc).Reminders.Count==3,
            "native pair initial historical count: partial="+first.SkippedOccurrences+" conflicts="+first.ConflictCount);
        Console.WriteLine("PASS Windows synthetic two-head active-v3 export: nine actual ambiguous old slots, one terminal consensus, independent one-off; exact SQLite fixture retained");
    }
    // Android sends the original Sunday lower bound for a weekday recurrence.
    // Windows preserves it, but its actual delivery cursor advances to Monday.
    private static void WeekdayAnchorHistoricalAgreement()
    {
        dir=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName()); Directory.CreateDirectory(dir);
        AppProfile.Configure(dir); ConfigStore.UseDataDirectory(dir);
        root=new Cloud{Child=new Cloud()};
        string path=Path.Combine(dir,"weekdays.sqlite");
        var sunday=DateTime.Today.AddDays(7-(int)DateTime.Today.DayOfWeek).AddHours(9);
        var monday=sunday.AddDays(1);
        var row=new ReminderItem{Id="weekday-anchor-series",Title="Synthetic weekdays",Repeat="weekdays",
            Active=true,ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(monday),SyncAnchorLocal=ReminderStore.ToValue(sunday)};
        var doc=new ReminderDocument(); doc.Reminders.Add(row);
        SqliteReminderStore.Create(path,doc);
        var pc=new SqliteReminderStore(path); var x=new ReminderSyncClient(pc,root);
        x.ConfirmFirstSync(x.PrepareFirstSync(path+".backup")); x.Synchronize();
        var peer=Join("weekday-anchor-peer",false); var y=new ReminderSyncClient(peer,root);
        x.Synchronize(); y.Synchronize();
        x.PrepareInboxActivation(); y.Synchronize(); x.MarkInboxReady(); y.MarkInboxReady(); x.ActivateInbox();
        y.Synchronize(); x.Synchronize();
        string space=pc.ReadSyncBinding(); var local=pc.LoadSnapshots(space); var remote=peer.LoadSnapshots(space);
        var oldSlot=TerminalAction(row.Id,DateTime.Today.AddDays(-4).AddHours(9),"skipped");
        var record=RemoteTerminal(oldSlot,535); record.DeviceId="legacy-weekday-skip-origin";
        var heads=root.Child.Files.Where(pair=>!ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Control).ToList();
        Check(heads.Count==2,"weekday regression needs both actual heads");
        foreach(var pair in heads)
        {
            var old=ReminderSnapshotV2.Decode(space,pair.Key,pair.Value);
            var updated=ReminderSnapshotV2.Create(space,old.Writer,old.Sequence+1,old.Records.Concat(new[]{record}).ToList());
            updated.Version=old.Version; updated.Gate=old.Gate;
            string raw=updated.Encode(),name=updated.Name(raw);
            root.Child.Files.Remove(pair.Key); root.Child.Files.Add(name,raw);
            foreach(var state in new[]{local,remote})
            {
                state.Remove(pair.Key); state[name]=raw;
                if(state["own"]==pair.Key) state["own"]=name;
            }
        }
        pc.SaveSnapshots(local,null); peer.SaveSnapshots(remote,null);
        using(var sql=new ReminderSqlConnection(path,2))
        {
            sql.Exec("BEGIN IMMEDIATE;");
            var journal=new ReminderSqlSyncJournal(sql);
            journal.ApplyRemote(record,delegate {});
            var series=journal.Current("reminders",row.Id);
            var candidate=ReminderSyncPayload.DecodeSeries(series).ToLocalCandidate();
            Check(candidate.SyncAnchorLocal==ReminderStore.ToValue(sunday)&&candidate.DueLocal==ReminderStore.ToValue(monday),
                "fixture must have Sunday portable anchor and Monday projected cursor");
            Check(journal.Current(record.Collection,record.RecordId).SameEnvelope(record),"known exact old terminal required");
            sql.Exec("COMMIT;");
        }
        var before=Read(pc).Reminders.Single();
        Check(before.SyncAnchorLocal==ReminderStore.ToValue(sunday)&&before.DueLocal==ReminderStore.ToValue(monday),
            "established Windows schedule must have separate anchor/cursor");
        var pass=x.Synchronize();
        Check(pass.SkippedOccurrences==0&&pass.ConflictCount==0&&pass.PendingCount==0,
            "exact accepted weekday terminal still partial: "+pass.SkippedOccurrences+"/"+pass.ConflictCount+"/"+pass.PendingCount);
        pc=new SqliteReminderStore(path); x=new ReminderSyncClient(pc,root); pass=x.Synchronize();
        var after=Read(pc).Reminders.Single();
        Check(pass.SkippedOccurrences==0&&pass.ConflictCount==0&&pass.PendingCount==0&&
            after.SyncAnchorLocal==before.SyncAnchorLocal&&after.DueLocal==before.DueLocal&&after.Active==before.Active,
            "weekday regression repeat/restart mutated series or reopened closure");
        var equal=typeof(SqliteReminderStore).GetMethod("SameWireSchedule",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
        Check((bool)equal.Invoke(null,new object[]{before,after}),"same portable anchors must compare equal");
        var different=after.Copy(); different.SyncAnchorLocal=different.DueLocal;
        Check(!(bool)equal.Invoke(null,new object[]{before,different}),"different portable anchors cannot compare equal merely because delivery cursors coincide");
        Console.WriteLine("PASS exact accepted legacy weekday skip; portable Sunday versus Monday cursor, no partial, same schedule, no new occurrence");
    }
    // Exact singleton without a journal baseline: real snapshot/SQLite paths.
    private static void SingleHistoricalNativePair(string mode,string output)
    {
        Check(!String.IsNullOrEmpty(output),"confirmation output required");
        dir=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName()); Directory.CreateDirectory(dir);
        AppProfile.Configure(dir); ConfigStore.UseDataDirectory(dir);
        root=new Cloud{Child=new Cloud()};
        string path=Path.Combine(dir,"confirm-pair.sqlite");
        if(mode=="confirm-verify")
        {
            File.Copy(Path.Combine(output,"fixture.sqlite"),path);
            foreach(var f in Directory.GetFiles(Path.Combine(output,"resolved"),"*.json"))
            {
                string n=Path.GetFileName(f),raw=File.ReadAllText(f);
                if(n==ReminderSyncSpace.ObjectName) root.Files.Add(n,raw); else root.Child.Files.Add(n,raw);
            }
            var db=new SqliteReminderStore(path); var client=new ReminderSyncClient(db,root);
            var importBefore=Read(db);
            var applied=client.Synchronize();
            Check(applied.SkippedOccurrences==0&&applied.ConflictCount==0&&applied.PendingCount==0,
                "Windows did not receive actual Android singleton confirmation: "+applied.SkippedOccurrences+"/"+applied.ConflictCount+"/"+applied.PendingCount);
            CheckSingleConfirmed(db,importBefore,true);
            db=new SqliteReminderStore(path); client=new ReminderSyncClient(db,root); applied=client.Synchronize();
            Check(applied.SkippedOccurrences==0&&applied.ConflictCount==0&&applied.PendingCount==0,"repeat/restart confirmation");
            CheckSingleConfirmed(db,importBefore,true);
            var importFresh=Join("confirmed-importFresh",false);
            var importFreshPass=new ReminderSyncClient(importFresh,root).Synchronize();
            Check(importFreshPass.SkippedOccurrences==0&&importFreshPass.ConflictCount==0,"new device re-opened explicit confirmation");
            CheckSingleConfirmed(importFresh,importBefore,true);
            Console.WriteLine("PASS Android explicit confirmation received by exact Windows established and newly joined profile; no repeat, no old occurrence or schedule mutation");
            return;
        }
        var anchor=DateTime.Today.AddDays(3).AddHours(9);
        var doc=new ReminderDocument();
        doc.Reminders.Add(new ReminderItem{Id="historical-confirm-series",Title="Synthetic books",Repeat="daily",Active=true,
            ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor)});
        doc.Reminders.Add(new ReminderItem{Id="historical-confirm-control",Title="Synthetic control",Repeat="once",Active=true,
            ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor.AddDays(1))});
        SqliteReminderStore.Create(path,doc);
        var pc=new SqliteReminderStore(path); var x=new ReminderSyncClient(pc,root);
        x.ConfirmFirstSync(x.PrepareFirstSync(path+".backup")); x.Synchronize();
        var peer=Join("historical-confirm-peer",false); var y=new ReminderSyncClient(peer,root);
        x.Synchronize(); y.Synchronize();
        x.PrepareInboxActivation(); y.Synchronize(); x.MarkInboxReady(); y.MarkInboxReady(); x.ActivateInbox();
        y.Synchronize(); x.Synchronize();
        string space=pc.ReadSyncBinding(); var localState=pc.LoadSnapshots(space); var peerState=peer.LoadSnapshots(space);
        var action=TerminalAction("historical-confirm-series",DateTime.Today.AddDays(-4).AddHours(9),"skipped");
        var record=RemoteTerminal(action,200); record.DeviceId="historical-confirm-origin";
        var heads=root.Child.Files.ToList().Where(pair=>!ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Control).ToList();
        Check(heads.Count==2,"two current heads");
        foreach(var pair in heads)
        {
            var old=ReminderSnapshotV2.Decode(space,pair.Key,pair.Value);
            var updated=ReminderSnapshotV2.Create(space,old.Writer,old.Sequence+1,old.Records.Concat(new[]{record}).ToList());
            updated.Version=old.Version; updated.Gate=old.Gate;
            string raw=updated.Encode(),name=updated.Name(raw);
            root.Child.Files.Remove(pair.Key); root.Child.Files.Add(name,raw);
            localState.Remove(pair.Key); localState[name]=raw;
            if(localState["own"]==pair.Key) localState["own"]=name;
            peerState.Remove(pair.Key); peerState[name]=raw;
            if(peerState["own"]==pair.Key) peerState["own"]=name;
        }
        pc.SaveSnapshots(localState,null); peer.SaveSnapshots(peerState,null);
        using(var sql=new ReminderSqlConnection(path,2))
        {
            sql.Exec("BEGIN IMMEDIATE;");
            Check(new ReminderSqlSyncJournal(sql).Current(record.Collection,record.RecordId)==null,"fixture must have no accepted baseline");
            sql.Exec("COMMIT;");
        }
        Directory.CreateDirectory(output);
        var stage=Path.Combine(output,"unresolved"); Directory.CreateDirectory(stage);
        foreach(var pair in root.Child.Files) File.WriteAllText(Path.Combine(stage,pair.Key),pair.Value,new System.Text.UTF8Encoding(false));
        File.WriteAllText(Path.Combine(stage,ReminderSyncSpace.ObjectName),root.Files[ReminderSyncSpace.ObjectName],new System.Text.UTF8Encoding(false));
        var before=Read(pc); var pass=x.Synchronize();
        Check(pass.SkippedOccurrences==1&&pass.ConflictCount==1&&pass.PendingCount==0,"singleton should require one explicit historical review");
        var review=pc.ReadSyncConflicts(true).Single();
        Check(review.LocalCounter==0&&review.HistoricalVariants!=null&&review.HistoricalVariants.Count==1&&
            !review.HistoricalVariants[0].Accepted&&review.HistoricalVariants[0].State=="skipped","single actual known option missing");
        using(var sql=new ReminderSqlConnection(path,2))
        {
            sql.Exec("BEGIN IMMEDIATE;");
            Check(new ReminderSqlSyncJournal(sql).Current(record.Collection,record.RecordId)==null,"review silently accepted old terminal");
            sql.Exec("COMMIT;");
        }
        pc.CreateSnapshot(Path.Combine(output,"fixture.sqlite"));
        if(mode=="confirm-export")
        {
            Console.WriteLine("PASS singleton excluded legacy recurring slot, no accepted baseline, one explicit terminal option");
            return;
        }
        // A stale displayed document revision must not commit a witness.
        review.DocumentRevision--;
        var stale=x.ResolveConflict(review.RecordId,false,review.RemoteObject,review,review.HistoricalVariants[0].ObjectName);
        Check(stale.Status=="stale"&&pc.PendingChangeCount()==0,"stale review wrote a decision");
        review=pc.ReadSyncConflicts(true).Single();
        // A verified successor head changed after the dialog was opened.
        var replacement=RemoteTerminal(action,201); replacement.DeviceId=record.DeviceId;
        RewriteSingleFixtureHeads(space,peer,new[]{replacement});
        stale=x.ResolveConflict(review.RecordId,false,review.RemoteObject,review,review.HistoricalVariants[0].ObjectName);
        Check(stale.Status=="stale"&&pc.PendingChangeCount()==0,"stale verified heads allowed an old decision");
        review=pc.ReadSyncConflicts(true).Single();
        var resolved=x.ResolveConflict(review.RecordId,false,review.RemoteObject,review,review.HistoricalVariants[0].ObjectName);
        Check(resolved.Status=="resolved"&&resolved.Pass.SkippedOccurrences==0&&resolved.Pass.PendingCount==0&&
            resolved.Pass.ConflictCount==0,"explicit singleton did not sync: "+resolved.Status+" "+resolved.Pass.SkippedOccurrences);
        CheckSingleConfirmed(pc,before);
        var peerPass=y.Synchronize(); Check(peerPass.SkippedOccurrences==0&&peerPass.ConflictCount==0,"peer did not accept exact terminal witness");
        CheckSingleConfirmed(peer,before);
        pc=new SqliteReminderStore(path); x=new ReminderSyncClient(pc,root);
        pass=x.Synchronize(); Check(pass.SkippedOccurrences==0&&pass.ConflictCount==0&&pass.PendingCount==0,"restart repeated review");
        CheckSingleConfirmed(pc,before);
        // Later equivalent revision and a newer old closed slot, with its
        // own actual confirmation, pass through real compaction and fresh receive.
        var records=root.Child.Files.Where(pair=>!ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Control)
            .SelectMany(pair=>ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Records).ToList();
        var winner=ReminderFieldMerge.Latest(records.Where(e=>e.RecordId==record.RecordId));
        Check(SqliteReminderStore.MatchingTerminalWitness(winner,records)!=null,"actual confirmation missing in current published inventory");
        long next=records.Max(e=>e.Counter)+10;
        var newerEquivalent=RemoteTerminal(action,next); newerEquivalent.DeviceId=winner.DeviceId;
        var laterAction=TerminalAction(action.Series,DateTime.Today.AddDays(-3).AddHours(9),"skipped");
        var laterParent=RemoteTerminal(laterAction,next+1); laterParent.DeviceId="later-confirm-fixture";
        var laterWitness=RemoteTerminal(laterAction.WithOrigin(laterParent,ReminderStore.ToValue(DateTime.Now)),next+2);
        laterWitness.DeviceId=laterParent.DeviceId;
        RewriteSingleFixtureHeads(space,peer,new[]{newerEquivalent,laterParent,laterWitness},true);
        pass=x.Synchronize();
        Check(pass.SkippedOccurrences==0&&pass.ConflictCount==0,"later equivalent successor or newer cycle reopened known closure");
        CheckSingleConfirmed(pc,before);
        var fresh=Join("confirmed-fresh",false); var freshPass=new ReminderSyncClient(fresh,root).Synchronize();
        Check(freshPass.SkippedOccurrences==0&&freshPass.ConflictCount==0,"fresh profile repeated historical review");
        CheckSingleConfirmed(fresh,before);
        // A new real open rival is not a confirmed terminal just because
        // another head retains an actual old matching witness.
        var rival=RemoteTerminal(TerminalAction(action.Series,DateTime.Today.AddDays(-4).AddHours(9),"moved"),next+100);
        rival.DeviceId="new-real-rival";
        RewriteSingleFixtureHeads(space,peer,new[]{rival});
        pass=x.Synchronize();
        Check(pass.SkippedOccurrences>=1&&pc.ReadSyncConflicts(true).Any(r=>r.RecordId==record.RecordId)&&
            Read(pc).Reminders.All(r=>String.IsNullOrEmpty(r.ParentId)),"new real rival was silently closed or resurrected");
        Console.WriteLine("PASS no-baseline legacy singleton explicit confirmation; stale actual heads; peer and fresh profile after newer equivalent and closed cycle; real rival retained; restart/schedule unchanged");
    }

    private static void RewriteSingleFixtureHeads(string space,SqliteReminderStore writer,IEnumerable<ReminderSyncEnvelope> additions,bool compact=false)
    {
        var heads=root.Child.Files.Where(pair=>!ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Control).ToList();
        var state=writer.LoadSnapshots(space);
        string oldName=state["own"];
        var old=ReminderSnapshotV2.Decode(space,oldName,root.Child.Files[oldName]);
        var rows=heads.SelectMany(pair=>ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Records)
            .Concat(additions).GroupBy(e=>e.ObjectName()).Select(g=>g.First()).ToList();
        if(compact) rows=ReminderSnapshotV2.Compact(rows,DateTime.Today,new HashSet<string>());
        var next=ReminderSnapshotV2.Create(space,old.Writer,old.Sequence+1,rows);
        next.Version=old.Version; next.Gate=old.Gate;
        string raw=next.Encode(),name=next.Name(raw);
        root.Child.Files.Remove(oldName); root.Child.Files.Add(name,raw);
        state.Remove(oldName); state[name]=raw; state["own"]=name; writer.SaveSnapshots(state,null);
    }

    private static void CheckSingleConfirmed(SqliteReminderStore db,ReminderDocument before,bool androidIndependent=false)
    {
        var rows=Read(db).Reminders;
        Check(rows.Count==before.Reminders.Count+(androidIndependent?1:0)&&rows.Select(r=>r.Id).Distinct().Count()==rows.Count&&
            (!androidIndependent||rows.Exists(r=>r.Id=="historical-confirm-android-independent"))&&
            rows.All(r=>String.IsNullOrEmpty(r.ParentId))&&db.ReadSyncConflicts(true).Count==0,"old slot, duplicate, independent task or review mismatch");
        foreach(var old in before.Reminders)
            Check(rows.Exists(r=>r.Id==old.Id&&r.DueLocal==old.DueLocal&&r.Repeat==old.Repeat&&r.ScheduleEpoch==old.ScheduleEpoch),
                "current schedule or control changed: "+old.Id);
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
    private sealed class TerminalQueueFixture
    {
        internal SqliteReminderStore Db;
        internal ReminderSyncClient Client;
        internal string Path,Space;
        internal DateTime Anchor;
        internal ReminderSyncEnvelope[] Orphans;
        internal ReminderSyncEnvelope Duplicate,Winner,Later,Unproved;
    }
    private static ReminderSlotAction TerminalAction(string series,DateTime slot,string state,string epoch=null)
    {
        return new ReminderSlotAction { Id=ReminderStore.OccurrenceId(new ReminderItem{Id=series,ScheduleEpoch=epoch},slot),
            Series=series,Original=ReminderStore.ToValue(slot),State=state,ScheduleEpoch=epoch,
            Effective=state=="skipped"?null:ReminderStore.ToValue(slot.AddMinutes(5)) };
    }
    private static ReminderSyncEnvelope RemoteTerminal(ReminderSlotAction action,long counter)
    {
        return new ReminderSyncEnvelope{Collection="reminder_occurrences",RecordId=action.Id,
            DeviceId="historical-peer-fixture",Counter=counter,SchemaVersion=action.ScheduleEpoch==null?1:2,Payload=action.Encode()};
    }
    // Build a synthetic pre-existing journal and two immutable complete heads.
    // The real sync entry point, validation, merge and SQLite transaction below
    // are not mocked. No working profile or cloud account is accessed.
    private static TerminalQueueFixture TerminalFixture(string label,bool active,string negative=null)
    {
        root=new Cloud{Child=new Cloud()};
        var f=new TerminalQueueFixture{Path=Path.Combine(dir,"terminal-"+label+".sqlite"),
            Anchor=DateTime.Today.AddDays(-6).AddHours(8)};
        var doc=new ReminderDocument();
        foreach(string id in new[]{"history-a","history-b","history-c"})
            doc.Reminders.Add(new ReminderItem{Id=id,Title="Synthetic historical queue",Repeat="daily",Active=true,
                ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(f.Anchor)});
        SqliteReminderStore.Create(f.Path,doc);
        f.Db=new SqliteReminderStore(f.Path); f.Client=new ReminderSyncClient(f.Db,root);
        f.Client.ConfirmFirstSync(f.Client.PrepareFirstSync(f.Path+".backup")); f.Client.Synchronize();
        var peer=Join("terminal-peer-"+label,false); var other=new ReminderSyncClient(peer,root);
        f.Client.Synchronize(); other.Synchronize();
        if(active)
        {
            // The real readiness guard forbids currently due reminders.
            // Keep the historical recurrence anchor but advance both local
            // delivery cursors, as an already-settled real profile would.
            foreach(var database in new[]{f.Db,peer})
            {
                var ready=Read(database);
                foreach(var item in ready.Reminders)
                {
                    item.SyncAnchorLocal=ReminderStore.ToValue(f.Anchor);
                    item.DueLocal=ReminderStore.ToValue(DateTime.Today.AddDays(2).AddHours(8));
                }
                database.Save(ready);
                Check(database.PendingChangeCount()==0,"cursor-only fixture generated a series edit");
            }
            f.Client.Synchronize(); other.Synchronize();
            f.Client.PrepareInboxActivation(); other.Synchronize();
            f.Client.MarkInboxReady(); other.MarkInboxReady(); f.Client.ActivateInbox();
            other.Synchronize(); f.Client.Synchronize();
            Check(f.Db.CanEditInbox()&&peer.CanEditInbox(),"historical fixture active gate");
        }
        f.Space=f.Db.ReadSyncBinding();
        using(var sql=new ReminderSqlConnection(f.Path,2))
        {
            sql.Exec("BEGIN IMMEDIATE;"); var journal=new ReminderSqlSyncJournal(sql);
            var first=TerminalAction("history-a",f.Anchor.AddDays(-10),"skipped");
            if(negative=="chain")
                journal.RecordLocal("reminder_occurrences",first.Id,
                    TerminalAction("history-a",f.Anchor.AddDays(-10),"moved").Encode());
            f.Orphans=new[]{
                journal.RecordLocal("reminder_occurrences",first.Id,first.Encode()),
                journal.RecordLocal("reminder_occurrences",
                    TerminalAction("history-a",f.Anchor.AddDays(-8),"skipped").Id,
                    TerminalAction("history-a",f.Anchor.AddDays(-8),"skipped").Encode()),
                journal.RecordLocal("reminder_occurrences",
                    TerminalAction("history-b",f.Anchor.AddDays(-2),"skipped").Id,
                    TerminalAction("history-b",f.Anchor.AddDays(-2),"skipped").Encode())
            };
            var duplicate=TerminalAction("history-b",negative=="today"?DateTime.Today.AddHours(8):f.Anchor.AddDays(3),"skipped");
            f.Duplicate=journal.RecordLocal("reminder_occurrences",duplicate.Id,duplicate.Encode());
            f.Winner=RemoteTerminal(duplicate,f.Duplicate.Counter+10);
            f.Later=RemoteTerminal(TerminalAction("history-a",f.Anchor.AddDays(2),"completed"),f.Duplicate.Counter+11);
            journal.ApplyRemote(f.Winner,delegate {});
            journal.ApplyRemote(f.Later,delegate {});
            if(negative=="mixed")
            {
                var unproved=TerminalAction("history-c",f.Anchor.AddDays(-14),"skipped");
                f.Unproved=journal.RecordLocal("reminder_occurrences",unproved.Id,unproved.Encode());
            }
            if(negative=="nonterminal")
            {
                var moved=TerminalAction("history-a",f.Anchor.AddDays(-20),"moved");
                journal.RecordLocal("reminder_occurrences",moved.Id,moved.Encode());
            }
            sql.Exec("COMMIT;");
        }
        var data=f.Db.LoadSnapshots(f.Space);
        Check(data["phase"]=="active"&&!data.ContainsKey("target")&&!data.ContainsKey("retire"),
            "historical fixture unsettled");
        var heads=root.Child.Files.ToList().Where(pair=>
            !ReminderSnapshotV2.Decode(f.Space,pair.Key,pair.Value).Control).ToList();
        Check(heads.Count==2,"historical fixture needs two peer heads");
        int index=0;
        foreach(var pair in heads)
        {
            var old=ReminderSnapshotV2.Decode(f.Space,pair.Key,pair.Value);
            var records=new List<ReminderSyncEnvelope>(old.Records);
            records.Add(f.Winner);
            if(negative!="missing-proof"||index==0) records.Add(f.Later);
            if(negative=="divergent"&&index==1)
                records.Add(RemoteTerminal(TerminalAction("history-b",f.Anchor.AddDays(3),"completed"),f.Winner.Counter-1));
            // A divergent same-author revision would violate snapshot format;
            // use an independent author to exercise semantic ambiguity.
            if(negative=="divergent"&&index==1)
                records[records.Count-1].DeviceId="independent-terminal-fixture";
            var updated=ReminderSnapshotV2.Create(f.Space,old.Writer,old.Sequence+1,records);
            updated.Version=old.Version; updated.Gate=old.Gate;
            string raw=updated.Encode(),name=updated.Name(raw);
            root.Child.Files.Remove(pair.Key); root.Child.Files.Add(name,raw);
            data.Remove(pair.Key); data[name]=raw;
            if(data["own"]==pair.Key) data["own"]=name;
            index++;
        }
        f.Db.SaveSnapshots(data,null);
        return f;
    }
    private static bool StillPending(TerminalQueueFixture f,ReminderSyncEnvelope envelope)
    {
        return f.Db.ReadPendingChanges(Int32.MaxValue).Any(row=>row.SameEnvelope(envelope));
    }
    // Native Android envelope bytes are decoded by the Windows wire reader.
    // Recreate only the synthetic persisted pre-existing queue in a separate
    // SQLite journal and pass a validated, exact inventory to the same
    // transactional merge, bound snapshot validation and actual sync entry point,
    // including restart. No product code is modified by this fixture.
    private static void DeletedTerminalNativeImport(string folder)
    {
        Check(!String.IsNullOrEmpty(folder)&&Directory.Exists(folder),"native deleted terminal input missing");
        dir=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());Directory.CreateDirectory(dir);
        AppProfile.Configure(dir);ConfigStore.UseDataDirectory(dir);
        string[] files=Directory.GetFiles(folder,"*.jsonl",SearchOption.AllDirectories);
        Check(files.Length>0,"native fixture absent");
        foreach(string file in files)
        {
            var records=new List<ReminderSyncEnvelope>();
            foreach(string line in File.ReadAllLines(file,new System.Text.UTF8Encoding(false,true)))
            {
                if(String.IsNullOrWhiteSpace(line)) continue;
                ReminderSyncEnvelope preliminary;
                using(var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(line)))
                    preliminary=(ReminderSyncEnvelope)new System.Runtime.Serialization.Json.DataContractJsonSerializer(
                        typeof(ReminderSyncEnvelope)).ReadObject(stream);
                records.Add(ReminderSyncEnvelope.Decode(preliminary.ObjectName(),line));
            }
            var deletion=records.Single(e=>e.Collection=="reminders"&&e.Payload==null);
            var pending=records.Where(e=>e.Collection=="reminder_occurrences").ToList();
            var obsolete=pending.Where(e=>ReminderSlotAction.Decode(e).Series==deletion.RecordId).ToList();
            var unrelated=pending.Where(e=>ReminderSlotAction.Decode(e).Series!=deletion.RecordId).ToList();
            Check(obsolete.Count==2&&obsolete.All(e=>e.DeviceId==deletion.DeviceId&&e.Counter<deletion.Counter),
                "native fixture identity/order differs");
            bool active=obsolete.Any(e=>e.SchemaVersion==2);
            foreach(bool crossAuthor in new[]{false,true})
            {
                string label=Path.GetFileNameWithoutExtension(file)+(crossAuthor?"-other":"-same");
                root=new Cloud{Child=new Cloud()};
                var db=Join("native-deleted-"+label,false);
                var peer=Join("native-deleted-peer-"+label,false);
                var client=new ReminderSyncClient(db,root);var other=new ReminderSyncClient(peer,root);
                ActivateChoicePair(client,other,db,peer,active);
                string path=Path.Combine(dir,"native-deleted-"+label+".sqlite"),space=db.ReadSyncBinding();
                var accepted=crossAuthor?new ReminderSyncEnvelope{ Collection=deletion.Collection,RecordId=deletion.RecordId,
                    DeviceId="synthetic-independent-deleting-writer",Counter=deletion.Counter+100,SchemaVersion=1,Payload=null }:deletion;
                using(var sql=new ReminderSqlConnection(path,2))
                {
                    sql.Exec("BEGIN IMMEDIATE;");var journal=new ReminderSqlSyncJournal(sql);
                    using(var q=sql.Prepare("INSERT OR REPLACE INTO sync_clock(id,device_id,counter) VALUES(1,?1,?2)"))
                    {q.Bind(1,deletion.DeviceId);q.Bind(2,records.Max(e=>e.Counter)+100);q.Run();}
                    journal.ApplyRemote(accepted,delegate {});
                    foreach(var row in pending)
                    {
                        journal.ApplyRemote(row,delegate {});
                        using(var q=sql.Prepare("INSERT INTO sync_outbox(device_id,counter,collection,record_id,schema_version,payload) VALUES(?1,?2,?3,?4,?5,?6)"))
                        {q.Bind(1,row.DeviceId);q.Bind(2,row.Counter);q.Bind(3,row.Collection);q.Bind(4,row.RecordId);q.Bind(5,row.SchemaVersion);q.Bind(6,row.Payload);q.Run();}
                    }
                    sql.Exec("COMMIT;");
                }
                var state=db.LoadSnapshots(space);
                var heads=root.Child.Files.ToList().Where(p=>!ReminderSnapshotV2.Decode(space,p.Key,p.Value).Control).ToList();
                Check(heads.Count==2,"native Android fixture needs two verified heads");
                foreach(var pair in heads)
                {
                    var head=ReminderSnapshotV2.Decode(space,pair.Key,pair.Value);
                    var snap=ReminderSnapshotV2.Create(space,head.Writer,head.Sequence+1,new List<ReminderSyncEnvelope>{accepted});
                    snap.Version=head.Version;snap.Gate=head.Gate;
                    string raw=snap.Encode(),name=snap.Name(raw);
                    root.Child.Files.Remove(pair.Key);root.Child.Files.Add(name,raw);
                    state.Remove(pair.Key);state[name]=raw;
                    if(state["own"]==pair.Key)state["own"]=name;
                }
                db.SaveSnapshots(state,null);
                var result=client.Synchronize();
                var remain=db.ReadPendingChanges(Int32.MaxValue);
                Check(result.ConflictCount==0&&result.SkippedOccurrences==(crossAuthor?pending.Count:unrelated.Count)&&
                    result.Uploaded==0&&remain.Count==(crossAuthor?pending.Count:unrelated.Count)&&
                    (crossAuthor?pending:unrelated).All(e=>remain.Any(r=>r.SameEnvelope(e)))&&
                    Read(db).Reminders.Count==0,"native Android terminal queue reconciliation was not exact");
                var restarted=new SqliteReminderStore(path);
                var repeat=new ReminderSyncClient(restarted,root).Synchronize();
                Check(repeat.ConflictCount==0&&repeat.PendingCount==remain.Count&&
                    repeat.SkippedOccurrences==result.SkippedOccurrences&&Read(restarted).Reminders.Count==0,
                    "native paired restart changed retained queue");
                Console.WriteLine("PASS native Android deleted-series wire {0} {1}: exact pending count {2}, no resurrection",
                    Path.GetFileName(file),crossAuthor?"other-author retained":"same-author settled",remain.Count);
            }
        }
    }

    // Exercise the old persisted partial exchange: terminal actions were
    // recorded before deleting the same immutable series while offline.
    // The normal publication pass deliberately did not upload these slots.
    // Once deletion is accepted, the next verified pass settles exactly them.
    private static void DeletedTerminalQueueReconciliation()
    {
        foreach(bool active in new[]{false,true})
        {
            string label=active?"active-v3":"legacy-v2";
            root=new Cloud{Child=new Cloud()};
            DateTime first=new DateTime(2035,2,8,10,0,0);
            var a=Join("deleted-terminal-a-"+label,true,first);
            var b=Join("deleted-terminal-b-"+label,false);
            var ca=new ReminderSyncClient(a,root);var cb=new ReminderSyncClient(b,root);
            ActivateChoicePair(ca,cb,a,b,active);
            string id="item-0";
            var doc=Read(a);
            if(active)
            {
                doc.Reminders.Single(r=>r.Id==id).ScheduleEpoch=Guid.NewGuid().ToString("D");
                a.Save(doc);SettleChoicePair(ca,cb);
                doc=Read(a);
            }
            var skipped=DetachChoice(doc,id,first,first.AddMinutes(30));
            skipped.Active=false;skipped.PendingAlert=false;skipped.TaskSkipped=true;skipped.TaskCompleted=false;
            skipped.SkipReason="manual";skipped.Snoozed=false;skipped.MovedByUser=false;skipped.DueLocal=skipped.OriginalDueLocal;
            var completed=DetachChoice(doc,id,first.AddDays(1),first.AddDays(1).AddMinutes(20));
            completed.Active=false;completed.PendingAlert=false;completed.TaskSkipped=false;completed.TaskCompleted=true;
            completed.CompletedLocal=ReminderStore.ToValue(first.AddDays(1).AddMinutes(20));
            a.Save(doc);
            var old=a.ReadPendingChanges(Int32.MaxValue).Where(e=>e.Collection=="reminder_occurrences").ToList();
            Check(old.Count==2&&old.Any(e=>ReminderSlotAction.Decode(e).State=="skipped")&&
                old.Any(e=>ReminderSlotAction.Decode(e).State=="completed")&&
                old.All(e=>e.SchemaVersion==(active?2:1)),"actual terminal fixture missing");
            doc=Read(a);doc.Reminders.RemoveAll(r=>r.Id==id||r.ParentId==id);
            doc.Reminders.Single(r=>r.Id=="item-1").Title="Independent queued title";
            a.Save(doc);
            var deletion=a.ReadPendingChanges(Int32.MaxValue).Single(e=>e.Collection=="reminders"&&e.RecordId==id&&e.Payload==null);
            Check(old.All(e=>e.DeviceId==deletion.DeviceId&&e.Counter<deletion.Counter),"deletion does not causally supersede fixture");
            var firstPass=ca.Synchronize();
            Check(firstPass.Uploaded>0&&a.ReadPendingChanges(Int32.MaxValue).Count==2&&
                old.All(e=>a.ReadPendingChanges(Int32.MaxValue).Any(r=>r.SameEnvelope(e))),
                "new tombstone must first receive verified publication before old terminals settle");
            Check(deletion.SameEnvelope(ChoiceCloudLatest(a.ReadSyncBinding(),"reminders",id)),"exact tombstone absent from cloud");
            cb.Synchronize();
            var before=Read(a);
            // Add independent unknown slot only in the legacy run. Neither a
            // missing root nor an unrelated deletion may acknowledge this row.
            ReminderSyncEnvelope unknown=null;
            if(!active)
            {
                string path=Path.Combine(dir,"deleted-terminal-a-"+label+".sqlite");
                using(var sql=new ReminderSqlConnection(path,2))
                {
                    sql.Exec("BEGIN IMMEDIATE;");
                    var journal=new ReminderSqlSyncJournal(sql);
                    var orphan=TerminalAction("unknown-series",first,"skipped");
                    unknown=journal.RecordLocal("reminder_occurrences",orphan.Id,orphan.Encode());
                    sql.Exec("COMMIT;");
                }
            }
            string pairOutput=Environment.GetEnvironmentVariable("DELETED_TERMINAL_PAIR_OUTPUT");
            if(!String.IsNullOrEmpty(pairOutput))
            {
                Directory.CreateDirectory(pairOutput);
                var fixture=new List<ReminderSyncEnvelope>(old);fixture.Add(deletion);
                if(unknown!=null) fixture.Add(unknown);
                File.WriteAllLines(Path.Combine(pairOutput,"windows-deleted-terminal-"+label+".jsonl"),
                    fixture.Select(e=>e.Encode()),new System.Text.UTF8Encoding(false));
            }
            var result=ca.Synchronize();
            Check(result.PendingCount==(active?0:1)&&result.SkippedOccurrences==(active?0:1)&&result.ConflictCount==0&&
                result.Uploaded==0&&result.Applied==0,"deleted terminal retirement did not settle exactly");
            if(unknown!=null) Check(a.ReadPendingChanges(Int32.MaxValue).Single().SameEnvelope(unknown),
                "unrelated unproved pending action changed");
            Check(ReminderInitialSeriesSync.SameDocument(before,Read(a)),"retirement modified domain");
            foreach(var database in new[]{a,b})
                Check(!Read(database).Reminders.Any(r=>r.Id==id||r.ParentId==id)&&
                    Read(database).Reminders.Single(r=>r.Id=="item-1").Title=="Independent queued title",
                    "deleted reminder resurrected or unrelated title lost");
            string localPath=Path.Combine(dir,"deleted-terminal-a-"+label+".sqlite");
            using(var sql=new ReminderSqlConnection(localPath,2))
            {
                sql.Exec("BEGIN IMMEDIATE;");var journal=new ReminderSqlSyncJournal(sql);
                Check(deletion.SameEnvelope(journal.Current("reminders",id))&&
                    old.All(e=>journal.Current(e.Collection,e.RecordId)==null),"settled exact baseline or root tombstone wrong");
                sql.Exec("COMMIT;");
            }
            Check(old.All(e=>ChoiceCloudLatest(a.ReadSyncBinding(),e.Collection,e.RecordId)==null),
                "obsolete terminal actions were re-exported");
            var restarted=new SqliteReminderStore(localPath);
            var retry=new ReminderSyncClient(restarted,root).Synchronize();
            Check(retry.PendingCount==(active?0:1)&&retry.SkippedOccurrences==(active?0:1)&&
                retry.ConflictCount==0&&ReminderInitialSeriesSync.SameDocument(before,Read(restarted)),
                "deleted terminal retirement not idempotent after restart");
            Console.WriteLine("PASS deleted-series terminal queue {0}: skip and completion, exact verified tombstone, two SQLite peers, unrelated edit/unknown queue preserved, no resurrection or re-export",label);
        }
        // Narrow causal proof: even a much greater counter by another writer
        // is not the same author's later deletion. No missing/changed
        // inventory, inconsistent generation, or competing slot can qualify.
        var slot=TerminalAction("synthetic-deletion-proof",DateTime.Today.AddHours(8),"skipped");
        var pending=RemoteTerminal(slot,20);
        var tombstone=new ReminderSyncEnvelope{Collection="reminders",RecordId=slot.Series,
            DeviceId=pending.DeviceId,Counter=21,SchemaVersion=1,Payload=null};
        Func<ReminderSyncEnvelope[],bool,bool> check=(rows,verified)=>{
            var proof=new ReminderFieldMerge.Views();proof.PrepareDeletedTerminalQueue(new[]{pending});
            var snap=ReminderSnapshotV2.Create(Guid.NewGuid().ToString("D"),"proof-writer",1,rows.ToList());
            proof.ObserveTerminalHead(snap);proof.VerifiedChoiceInventory=verified;
            return proof.DeletedTerminalProof(pending,tombstone);
        };
        Check(check(new[]{tombstone},true),"exact proof did not pass");
        Check(!check(new[]{tombstone},false)&&!check(new ReminderSyncEnvelope[0],true),"unverified or missing deletion accepted");
        Check(!check(new[]{tombstone,pending},true),"visible occurrence accepted");
        var mismatchedRule=new ReminderItem{Id=slot.Series,Title="Other generation",Repeat="daily",
            Active=true,ExplicitlyActive=true,DueLocal=slot.Original,ScheduleEpoch=Guid.NewGuid().ToString("D")};
        var mismatchedRoot=new ReminderSyncEnvelope{Collection="reminders",RecordId=slot.Series,DeviceId="other-root-author",
            Counter=10,SchemaVersion=2,Payload=ReminderSyncSeries.Project(mismatchedRule).Encode()};
        mismatchedRoot.Payload=ReminderFieldMerge.Stamp(mismatchedRoot,null);
        Check(!check(new[]{tombstone,mismatchedRoot},true),"different generation accepted");
        var wrongAuthor=new ReminderSyncEnvelope{Collection="reminders",RecordId=slot.Series,DeviceId="other-writer",
            Counter=999,SchemaVersion=1,Payload=null};
        Check(!check(new[]{wrongAuthor},true),"other-author counter accepted");
        var proofWrongCounter=new ReminderFieldMerge.Views();proofWrongCounter.PrepareDeletedTerminalQueue(new[]{pending});
        proofWrongCounter.ObserveTerminalHead(ReminderSnapshotV2.Create(Guid.NewGuid().ToString("D"),"proof-writer",1,new List<ReminderSyncEnvelope>{wrongAuthor}));
        proofWrongCounter.VerifiedChoiceInventory=true;
        Check(!proofWrongCounter.DeletedTerminalProof(pending,wrongAuthor),"other author deletion causally inferred");
        var different=ReminderSyncEnvelope.Decode(pending.ObjectName(),pending.Encode());
        var changed=ReminderSlotAction.Decode(different);changed.ChangedLocal=ReminderStore.ToValue(DateTime.Today.AddHours(9));
        different.Payload=changed.Encode();
        var exact=new ReminderFieldMerge.Views();exact.PrepareDeletedTerminalQueue(new[]{pending});
        exact.ObserveTerminalHead(ReminderSnapshotV2.Create(Guid.NewGuid().ToString("D"),"proof-writer",1,new List<ReminderSyncEnvelope>{tombstone}));
        exact.VerifiedChoiceInventory=true;
        Check(!exact.DeletedTerminalProof(different,tombstone),"changed exact pending bytes accepted");
        Console.WriteLine("PASS deleted-series retirement negatives: missing/unverified tombstone, other author, visible occurrence and changed exact pending bytes retained");
    }

    private static void HistoricalQueueReconciliation()
    {
        foreach(bool active in new[]{false,true})
        {
            var f=TerminalFixture(active?"v3":"v2",active);
            var before=Read(f.Db);
            Check(f.Db.PendingChangeCount()==4,"four exact synthetic blocked rows");
            // Same object name (author + counter) alone is not a receipt
            // for modified queued bytes, even if action semantics are equal.
            var proof=new ReminderFieldMerge.Views();
            proof.PrepareTerminalQueue(new[]{f.Orphans[0]});
            ReminderSyncEnvelope settled=null,winner;
            foreach(var pair in root.Child.Files)
            {
                var snapshot=ReminderSnapshotV2.Decode(f.Space,pair.Key,pair.Value);
                if(snapshot.Control) continue;
                proof.ObserveTerminalHead(snapshot);
                if(settled==null) settled=ReminderFieldMerge.Latest(snapshot.Records.Where(r=>
                    r.Collection=="reminders"&&r.RecordId=="history-a"));
            }
            Check(settled!=null&&proof.TerminalProof(f.Orphans[0],settled,out winner)&&winner==null,
                "synthetic per-head historical proof unavailable");
            var altered=ReminderSyncEnvelope.Decode(f.Orphans[0].ObjectName(),f.Orphans[0].Encode());
            var different=ReminderSlotAction.Decode(altered);
            different.ChangedLocal=ReminderStore.ToValue(DateTime.Today.AddHours(1));
            altered.Payload=different.Encode();
            Check(altered.ObjectName()==f.Orphans[0].ObjectName()&&!altered.SameEnvelope(f.Orphans[0])&&
                !proof.TerminalProof(altered,settled,out winner),"same immutable name with changed pending bytes accepted");
            var result=f.Client.Synchronize();
            Check(result.ConflictCount==0&&result.SkippedOccurrences==0&&result.PendingCount==0&&
                result.Uploaded==0&&result.Applied==0,"historical queue reconciliation failed");
            Check(ReminderInitialSeriesSync.SameDocument(before,Read(f.Db)),"historical retirement changed reminders");
            using(var sql=new ReminderSqlConnection(f.Path,2))
            {
                sql.Exec("BEGIN IMMEDIATE;"); var journal=new ReminderSqlSyncJournal(sql);
                foreach(var old in f.Orphans)
                    Check(journal.Current("reminder_occurrences",old.RecordId)==null,"obsolete exact journal baseline retained");
                Check(f.Winner.SameEnvelope(journal.Current("reminder_occurrences",f.Duplicate.RecordId)),
                    "newer cloud terminal was overwritten");
                sql.Exec("COMMIT;");
            }
            f.Db=new SqliteReminderStore(f.Path);
            f.Client=new ReminderSyncClient(f.Db,root);
            var retry=f.Client.Synchronize();
            Check(retry.PendingCount==0&&retry.SkippedOccurrences==0&&retry.ConflictCount==0&&
                ReminderInitialSeriesSync.SameDocument(before,Read(f.Db)),
                "history validation failed after retirement");
            Console.WriteLine("PASS {0}: three obsolete terminal slots and one already covered terminal; domain, exact remote baseline and repeat sync unchanged",active?"active v3":"v2");
        }
        var mixed=TerminalFixture("mixed",false,"mixed");
        var changed=Read(mixed.Db);
        changed.Reminders.Single(row=>row.Id=="history-c").Title="Synthetic later valid edit";
        mixed.Db.Save(changed);
        var expected=Read(mixed.Db);
        var mixedPass=mixed.Client.Synchronize();
        Check(mixedPass.PendingCount==1&&mixedPass.SkippedOccurrences==1&&mixedPass.ConflictCount==0&&mixedPass.Uploaded>0&&
            mixed.Db.ReadPendingChanges(1).Single().SameEnvelope(mixed.Unproved),
            "proved historical rows or later valid edit blocked behind one unproved row");
        Check(root.Child.Files.Any(pair=>ReminderSnapshotV2.Decode(mixed.Space,pair.Key,pair.Value).Records.Any(row=>
            row.Collection=="reminders"&&row.RecordId=="history-c"&&row.Payload!=null&&
            ReminderSyncPayload.DecodeSeries(row).Title=="Synthetic later valid edit")),"later edit not in verified cloud head");
        mixed.Db=new SqliteReminderStore(mixed.Path); mixed.Client=new ReminderSyncClient(mixed.Db,root);
        mixedPass=mixed.Client.Synchronize();
        Check(mixedPass.PendingCount==1&&mixedPass.SkippedOccurrences==1&&
            mixed.Db.ReadPendingChanges(1).Single().SameEnvelope(mixed.Unproved)&&
            ReminderInitialSeriesSync.SameDocument(expected,Read(mixed.Db)),
            "mixed restart lost an unproved row or changed a live reminder");
        Console.WriteLine("PASS mixed queue: four proved rows resolved, exact unproved row retained, later edit delivered, restart idempotent");
        var partial=TerminalFixture("missing-proof",false,"missing-proof");
        var p=partial.Client.Synchronize();
        Check(StillPending(partial,partial.Orphans[0])&&StillPending(partial,partial.Orphans[1])&&
            p.SkippedOccurrences>=2,"missing per-head proof silently retired old pending");
        var divergent=TerminalFixture("divergent",false,"divergent");
        divergent.Client.Synchronize();
        Check(StillPending(divergent,divergent.Duplicate),"divergent same-slot action discarded pending");
        var today=TerminalFixture("today",false,"today");
        today.Client.Synchronize();
        Check(StillPending(today,today.Duplicate),"current-day duplicate discarded pending");
        var chain=TerminalFixture("chain",false,"chain");
        chain.Client.Synchronize();
        Check(StillPending(chain,chain.Orphans[0])&&chain.Db.ReadPendingChanges(Int32.MaxValue).Count(r=>
            r.RecordId==chain.Orphans[0].RecordId)==2,"pending chain discarded");
        var unsettled=TerminalFixture("pending-root",false);
        var edited=Read(unsettled.Db); edited.Reminders.Single(row=>row.Id=="history-a").Title="Unpublished root edit";
        unsettled.Db.Save(edited);
        unsettled.Client.Synchronize();
        Check(StillPending(unsettled,unsettled.Orphans[0])&&StillPending(unsettled,unsettled.Orphans[1]),
            "unsettled root edit allowed old terminal retirement");
        var moved=TerminalFixture("nonterminal",true,"nonterminal");
        var open=moved.Db.ReadPendingChanges(Int32.MaxValue).Single(r=>ReminderSlotAction.Decode(r).State=="moved");
        moved.Client.Synchronize();
        Check(StillPending(moved,open),"active v3 old nonterminal queue discarded");
        var missing=TerminalFixture("missing-head",false);
        var removed=root.Child.Files.First().Key;
        root.Child.DelayedListing=root.Child.Files.Keys.Where(k=>k!=removed).ToList();
        Fails(delegate { missing.Client.Synchronize(); });
        Check(missing.Db.PendingChangeCount()==4,"incomplete inventory retired queue");
        // A schema-2 action for a stale epoch is outside this narrowly scoped
        // legacy terminal reconciliation. Existing generation guards own it.
        var views=new ReminderFieldMerge.Views();
        var stale=TerminalAction("history-a",DateTime.Today.AddDays(-20),"skipped",Guid.NewGuid().ToString("D"));
        views.PrepareTerminalQueue(new[]{RemoteTerminal(stale,15)});
        Check(!views.InspectingTerminalQueue,"stale/explicit generation entered legacy retirement");
        Console.WriteLine("PASS incomplete/shared-proof/contradictory/current-day/pending-chain/pending-root/nonterminal/stale-epoch negatives preserve existing safety");
    }

    private static ReminderSyncEnvelope AlternateTerminal(ReminderSyncEnvelope old,string author,long counter,
        Action<ReminderSlotAction> change=null)
    {
        var action=ReminderSlotAction.Decode(old);
        if(change!=null) change(action);
        var candidate=RemoteTerminal(action,counter); candidate.DeviceId=author;
        return candidate;
    }
    private static void TerminalHistoryProof()
    {
        DateTime past=DateTime.Today.AddDays(-2).AddHours(12);
        foreach(string epoch in new[]{null,Guid.NewGuid().ToString("D")})
        foreach(string state in new[]{"skipped","completed"})
        {
            var slot=TerminalAction("history-equivalent",past,state,epoch);
            slot.BaseCounter="600"; slot.BaseDevice="base-peer"; slot.ChangedLocal=ReminderStore.ToValue(past.AddMinutes(1));
            var old=RemoteTerminal(slot,659); old.DeviceId="peer-old";
            var newer=AlternateTerminal(old,"peer-new",663,x=>x.ChangedLocal=ReminderStore.ToValue(past.AddMinutes(2)));
            var proof=new ReminderSnapshotV2.Coverage(new[]{newer});
            Check(proof.Replaces(old,false)&&!proof.Replaces(old,true)&&!proof.Replaces(old,false,false)&&!proof.Retired(old),
                "equivalent terminal proof must cover only settled history of same exact slot");
            Check(new ReminderSnapshotV2.Coverage(new[]{newer,AlternateTerminal(old,"peer-tie",663)}).Replaces(old,false),
                "equivalent equal-max candidates rejected");
            foreach(var mismatch in new[]{
                AlternateTerminal(old,"peer-new",659),
                AlternateTerminal(old,"peer-new",658),
                AlternateTerminal(old,"peer-new",663,x=>{x.BaseCounter="601";}),
                AlternateTerminal(old,"peer-new",663,x=>{x.BaseDevice="other-base";}),
                AlternateTerminal(old,"peer-new",663,x=>{x.BaseCounter=null;x.BaseDevice=null;}),
                AlternateTerminal(old,"peer-new",663,x=>{x.State=state=="skipped"?"completed":"skipped";x.Effective=x.State=="skipped"?null:ReminderStore.ToValue(past.AddMinutes(5));}),
                AlternateTerminal(old,"peer-new",663,x=>{x.State="moved";x.Effective=ReminderStore.ToValue(past.AddHours(1));}),
                AlternateTerminal(old,"peer-new",663,x=>{x.State="snoozed";x.Effective=ReminderStore.ToValue(past.AddHours(1));}),
                RemoteTerminal(TerminalAction("other-series",past,state,epoch),663),
                RemoteTerminal(TerminalAction("history-equivalent",past,state,Guid.NewGuid().ToString("D")),663) })
                Check(!new ReminderSnapshotV2.Coverage(new[]{mismatch}).Replaces(old,false),"terminal mismatch falsely covered");
            if(state=="completed")
                Check(!new ReminderSnapshotV2.Coverage(new[]{AlternateTerminal(old,"peer-new",663,x=>x.Effective=ReminderStore.ToValue(past.AddMinutes(6)))}).Replaces(old,false),
                    "different completion deadline falsely covered");
            var conflicting=AlternateTerminal(old,"peer-conflict",663,x=>{x.BaseCounter="601";});
            Check(!new ReminderSnapshotV2.Coverage(new[]{newer,conflicting}).Replaces(old,false),"ambiguous max-counter terminal accepted");
            conflicting.Counter++;
            Check(!new ReminderSnapshotV2.Coverage(new[]{newer,conflicting}).Replaces(old,false),"older equivalent covered newer incompatible terminal");
        }
        foreach(string state in new[]{"moved","snoozed","skipped","completed"})
        {
            DateTime slot=state=="moved"||state=="snoozed"?past:DateTime.Today.AddHours(8);
            var old=RemoteTerminal(TerminalAction("history-open",slot,state),659);
            Check(!new ReminderSnapshotV2.Coverage(new[]{AlternateTerminal(old,"other",663)}).Replaces(old,false),
                "active or current-day slot falsely covered");
        }
        var absent=RemoteTerminal(TerminalAction("history-legacy",past,"skipped"),659);
        Check(new ReminderSnapshotV2.Coverage(new[]{AlternateTerminal(absent,"other",663)}).Replaces(absent,false),
            "valid legacy absent base rejected");
        var future=RemoteTerminal(TerminalAction("history-late",past,"completed"),659);
        future=AlternateTerminal(future,"old",659,x=>x.Effective=ReminderStore.ToValue(DateTime.Today.AddHours(10)));
        Check(!new ReminderSnapshotV2.Coverage(new[]{AlternateTerminal(future,"other",663)}).Replaces(future,false),
            "terminal with effective deadline not in past falsely covered");
        string oldLanguage=UiLanguage.Current;
        foreach(string lang in new[]{UiLanguage.Russian,UiLanguage.English})
        {
            UiLanguage.BeginSession(lang,lang);
            string message=MainWindow.SafeReminderSyncError(new ReminderCloudHistoryException());
            string nested=MainWindow.SafeReminderSyncError(new IOException("outer",new ReminderCloudHistoryException()));
            Check(message.Contains(ReminderCloudHistoryException.Code)&&nested==message&&
                message!=MainWindow.SafeReminderSyncError(new IOException("synthetic network"))&&
                !MainWindow.ShouldRetryReminderSync(new ReminderCloudHistoryException())&&
                !MainWindow.ShouldRetryReminderSync(new IOException("outer",new ReminderCloudHistoryException())),
                "incomplete history still disguised/retried as network error");
            var exchange=new ReminderExchange();
            exchange.Finish(null,new IOException("outer",new ReminderCloudHistoryException()));
            Check(exchange.Outcome==ReminderSyncOutcome.Failed&&!exchange.NetworkError&&!exchange.Timeout&&exchange.HistoryIncomplete&&
                exchange.ReportLine().Contains("error="+ReminderCloudHistoryException.Code)&&
                exchange.Failure().Contains(ReminderCloudHistoryException.Code),"history diagnostic classified as transport failure");
            var network=new ReminderExchange();network.Finish(null,new IOException("network"));
            Check(network.NetworkError&&!network.HistoryIncomplete&&network.ReportLine().Contains("error=io"),
                "ordinary network failure classification weakened");
        }
        UiLanguage.BeginSession(oldLanguage,oldLanguage);
        Console.WriteLine("PASS exact terminal history coverage: legacy and epoch, past skipped/completed, same origin, strict max and tie safety; no receipt/queued proof; RU/EN typed diagnostic");
    }

    private static void TerminalCompactionCoverage()
    {
        DateTime latestDay=DateTime.Today.AddDays(-1).AddHours(8);
        var rootSeries=new ReminderSyncSeries{Id="history-compact",Title="Synthetic terminal compaction",Repeat="daily",
            Active=true,DueLocal=ReminderStore.ToValue(latestDay.AddDays(-30))};
        var series=new ReminderSyncEnvelope{Collection="reminders",RecordId=rootSeries.Id,DeviceId="root-author",
            Counter=1,SchemaVersion=1,Payload=rootSeries.Encode()};
        var previous=RemoteTerminal(TerminalAction(rootSeries.Id,latestDay.AddDays(-1),"skipped"),600);
        var older=RemoteTerminal(TerminalAction(rootSeries.Id,latestDay,"skipped"),659);older.DeviceId="old-author";
        var winner=AlternateTerminal(older,"winner-author",663);
        var sameTie=AlternateTerminal(older,"tie-author",663);
        var otherOrigin=AlternateTerminal(older,"other-origin",661,x=>{x.BaseCounter="50";x.BaseDevice="origin-author";});
        var otherState=AlternateTerminal(older,"other-state",662,x=>{x.State="completed";x.Effective=ReminderStore.ToValue(latestDay);});
        // This is the shape of the old winner-only compaction: it cannot
        // prove the divergent historical revision on a peer.
        Check(!new ReminderSnapshotV2.Coverage(new[]{series,winner}).Replaces(otherOrigin,false)&&
            !new ReminderSnapshotV2.Coverage(new[]{series,winner}).Replaces(otherState,false),
            "old winner-only compaction unexpectedly proved divergent history");
        var input=new[]{series,previous,older,winner,sameTie,otherOrigin,otherState};
        var compact=ReminderSnapshotV2.Compact(input,DateTime.Today,new HashSet<string>());
        Check(compact.Count==5&&compact.Any(x=>x.SameEnvelope(winner))&&compact.Any(x=>x.SameEnvelope(sameTie))&&
            compact.Any(x=>x.SameEnvelope(otherOrigin))&&compact.Any(x=>x.SameEnvelope(otherState))&&
            !compact.Any(x=>x.SameEnvelope(older))&&!compact.Any(x=>x.SameEnvelope(previous)),
            "compaction must retain divergent per-author variants of only latest closed slot and omit covered old equivalents");
        var proof=new ReminderSnapshotV2.Coverage(compact);
        Check(input.All(x=>proof.Replaces(x,false))&&proof.Retired(previous)&&!proof.Retired(older),
            "compacted history cannot explain all known durable revisions");
        var ambiguous=AlternateTerminal(older,"ambiguous-max",663,x=>{x.BaseCounter="50";x.BaseDevice="origin-author";});
        var tied=ReminderSnapshotV2.Compact(input.Concat(new[]{ambiguous}),DateTime.Today,new HashSet<string>());
        Check(tied.Any(x=>x.SameEnvelope(older))&&tied.Any(x=>x.SameEnvelope(ambiguous))&&
            tied.All(x=>x.Collection=="reminders"||x.RecordId==older.RecordId),
            "ambiguous max tie did not preserve necessary equivalent variant or accumulated earlier closed slots");
        var repeated=ReminderSnapshotV2.Compact(compact,DateTime.Today,new HashSet<string>());
        Check(repeated.Count==compact.Count&&repeated.Zip(compact,(a,b)=>a.SameEnvelope(b)).All(x=>x),
            "bounded terminal compaction changed on restart");
        Console.WriteLine("PASS bounded terminal compaction: previous winner-only failure reproduced; divergent base/state and equal ties retained, covered equivalents and older closed slots dropped");
    }

    private static ReminderSyncEnvelope ReplaceSettledTerminal(TerminalQueueFixture f,bool mismatch)
    {
        var replacement=AlternateTerminal(f.Winner,"new-terminal-peer-fixture",f.Winner.Counter+100,
            x=>{x.ChangedLocal=ReminderStore.ToValue(DateTime.Today.AddHours(1));
                if(mismatch){x.State="completed";x.Effective=ReminderStore.ToValue(f.Anchor.AddDays(3).AddMinutes(5));}});
        var data=f.Db.LoadSnapshots(f.Space);
        var heads=root.Child.Files.ToList().Where(pair=>!ReminderSnapshotV2.Decode(f.Space,pair.Key,pair.Value).Control).ToList();
        Check(heads.Count==2,"exact cached head fixture count");
        foreach(var pair in heads)
        {
            var old=ReminderSnapshotV2.Decode(f.Space,pair.Key,pair.Value);
            Check(old.Records.Any(e=>e.SameEnvelope(f.Winner)),"accepted previous terminal not in original head");
            var records=old.Records.Where(e=>!e.SameEnvelope(f.Winner)).Concat(new[]{replacement}).ToList();
            var next=ReminderSnapshotV2.Create(f.Space,old.Writer,old.Sequence+1,records);
            next.Version=old.Version;next.Gate=old.Gate;
            string raw=next.Encode(),name=next.Name(raw);
            root.Child.Files.Remove(pair.Key);root.Child.Files.Add(name,raw);
            data.Remove(pair.Key);data[name]=raw;
            if(data["own"]==pair.Key)data["own"]=name;
        }
        f.Db.SaveSnapshots(data,null);
        return replacement;
    }

    private static void TerminalHistorySynchronization()
    {
        foreach(bool active in new[]{false,true})
        {
            var f=TerminalFixture("covered-state-"+(active?"v3":"v2"),active);
            f.Client.Synchronize(); Check(f.Db.PendingChangeCount()==0,"settled coverage fixture has queue");
            var before=Read(f.Db);
            var newer=ReplaceSettledTerminal(f,false);
            var result=f.Client.Synchronize();
            Check(result.PendingCount==0&&result.ConflictCount==0&&result.SkippedOccurrences==0&&
                ReminderInitialSeriesSync.SameDocument(before,Read(f.Db)),"equivalent cloud terminal damaged state or blocked synchronization");
            using(var sql=new ReminderSqlConnection(f.Path,2))
            {
                sql.Exec("BEGIN IMMEDIATE;");var journal=new ReminderSqlSyncJournal(sql);
                Check(newer.SameEnvelope(journal.Current(newer.Collection,newer.RecordId)),"accepted equivalent terminal baseline did not advance");
                sql.Exec("COMMIT;");
            }
            var restarted=new ReminderSyncClient(new SqliteReminderStore(f.Path),root).Synchronize();
            Check(restarted.PendingCount==0&&restarted.ConflictCount==0&&restarted.SkippedOccurrences==0&&
                ReminderInitialSeriesSync.SameDocument(before,Read(f.Db)),"repeat sync after terminal compaction not idempotent");
        }
        foreach(bool pending in new[]{false,true})
        {
            var f=TerminalFixture("coverage-denied-"+(pending?"queue":"different"),false);
            f.Client.Synchronize();Check(f.Db.PendingChangeCount()==0,"negative fixture has queue before edit");
            ReplaceSettledTerminal(f,!pending);
            if(pending)
            {
                var edit=Read(f.Db);edit.Reminders.Single(x=>x.Id=="history-b").Title="Unpublished series edit";
                f.Db.Save(edit);Check(f.Db.PendingChangeCount()>0,"negative fixture pending series edit missing");
            }
            var before=Read(f.Db);var queued=f.Db.ReadPendingChanges(Int32.MaxValue).ToList();
            var inventory=new Dictionary<string,string>(root.Child.Files);
            bool rejected=false;
            try{f.Client.Synchronize();}
            catch(ReminderCloudHistoryException){rejected=true;}
            Check(rejected&&ReminderInitialSeriesSync.SameDocument(before,Read(f.Db))&&
                queued.Count==f.Db.PendingChangeCount()&&queued.All(x=>f.Db.ReadPendingChanges(Int32.MaxValue).Any(y=>x.SameEnvelope(y)))&&
                inventory.Count==root.Child.Files.Count&&inventory.All(x=>root.Child.Files.ContainsKey(x.Key)&&root.Child.Files[x.Key]==x.Value),
                "incomplete/differing history accepted or mutated data, queue, cloud");
            using(var sql=new ReminderSqlConnection(f.Path,2))
            {
                sql.Exec("BEGIN IMMEDIATE;");var journal=new ReminderSqlSyncJournal(sql);
                Check(f.Winner.SameEnvelope(journal.Current(f.Winner.Collection,f.Winner.RecordId)),"rejected history modified known baseline");
                sql.Exec("COMMIT;");
            }
        }
        Console.WriteLine("PASS exact cached two-head terminal history sync v2/v3, journal advance/restart, incompatible and pending-series negatives preserve data and cloud");
    }

    private static void MultiRivalTerminalWitness()
    {
        DateTime old=DateTime.Today.AddDays(-5).AddHours(8);
        var rootRule=new ReminderSyncSeries {Id="multi-rival-proof",Title="Synthetic",Repeat="daily",
            Active=true,DueLocal=ReminderStore.ToValue(old.AddDays(-2))};
        var rootEnvelope=new ReminderSyncEnvelope {Collection="reminders",RecordId=rootRule.Id,DeviceId="root",Counter=1,SchemaVersion=1,Payload=rootRule.Encode()};
        var a=RemoteTerminal(TerminalAction(rootRule.Id,old,"moved"),20); a.DeviceId="author-a";
        var b=RemoteTerminal(TerminalAction(rootRule.Id,old,"snoozed"),25); b.DeviceId="author-b";
        var chosen=TerminalAction(rootRule.Id,old,"skipped");
        var wa=RemoteTerminal(chosen.WithOrigin(a,ReminderStore.ToValue(DateTime.Now)),30); wa.DeviceId="reviewer";
        var wb=RemoteTerminal(chosen.WithOrigin(b,ReminderStore.ToValue(DateTime.Now)),31); wb.DeviceId="reviewer";
        var all=new[]{rootEnvelope,a,b,wa,wb};
        Check(SqliteReminderStore.TerminalBranchCovered(a,wb,all)&&SqliteReminderStore.TerminalBranchCovered(b,wb,all)&&
            !SqliteReminderStore.TerminalBranchCovered(a,wb,new[]{a,b,wb}),"multi-rival exact witnesses not individually required");
        var numericTie=RemoteTerminal(chosen.WithOrigin(a,ReminderStore.ToValue(DateTime.Now)),a.Counter); numericTie.DeviceId="z";
        Check(!SqliteReminderStore.TerminalBranchCovered(a,numericTie,new[]{a,numericTie}),"equal numeric counter inferred causality");
        var compact=ReminderSnapshotV2.Compact(all,DateTime.Today,new HashSet<string>());
        Check(compact.Any(e=>e.SameEnvelope(wa))&&compact.Any(e=>e.SameEnvelope(wb))&&
            SqliteReminderStore.TerminalBranchCovered(a,wb,compact)&&SqliteReminderStore.TerminalBranchCovered(b,wb,compact),
            "compaction lost one actual branch witness");
        var again=ReminderSnapshotV2.Compact(compact,DateTime.Today,new HashSet<string>());
        Check(compact.Count==again.Count&&compact.Zip(again,(x,y)=>x.SameEnvelope(y)).All(x=>x),"witness compaction not idempotent");
        Console.WriteLine("PASS multi-rival bounded terminal witnesses, strict numeric ancestry, missing proof and compaction restart");
        // Same-author overwrite and later closed slot cannot discard the one
        // actual confirmation witness/parent pair.
        var known=RemoteTerminal(chosen,40); known.DeviceId="same-author";
        var confirmed=RemoteTerminal(chosen.WithOrigin(known,ReminderStore.ToValue(DateTime.Now)),41); confirmed.DeviceId=known.DeviceId;
        var equivalent=RemoteTerminal(chosen,42); equivalent.DeviceId=known.DeviceId;
        var later=RemoteTerminal(TerminalAction(rootRule.Id,old.AddDays(1),"skipped"),43); later.DeviceId=known.DeviceId;
        var tie=RemoteTerminal(chosen.WithOrigin(known,ReminderStore.ToValue(DateTime.Now)),40); tie.DeviceId="tie";
        Check(SqliteReminderStore.MatchingTerminalParent(tie,new[]{known,tie})==null&&
            SqliteReminderStore.MatchingTerminalWitness(equivalent,new[]{equivalent,confirmed})==null,
            "singleton proof accepted equal clock or missing actual parent");
        var retained=ReminderSnapshotV2.Compact(new[]{rootEnvelope,known,confirmed,equivalent,later},DateTime.Today,new HashSet<string>());
        Check(retained.Any(e=>e.SameEnvelope(known))&&retained.Any(e=>e.SameEnvelope(confirmed))&&
            retained.Any(e=>e.SameEnvelope(equivalent))&&retained.Any(e=>e.SameEnvelope(later))&&
            SqliteReminderStore.MatchingTerminalWitness(equivalent,retained).SameEnvelope(confirmed),
            "single confirmation lost after newer equivalent revision or later cycle");
        var twice=ReminderSnapshotV2.Compact(retained,DateTime.Today,new HashSet<string>());
        Check(retained.Count==twice.Count&&retained.Zip(twice,(x,y)=>x.SameEnvelope(y)).All(x=>x),"singleton compaction not idempotent");
    }

    private static void HistoricalCloudClosures()
    {
        foreach(bool active in new[]{false,true})
        foreach(bool recurring in new[]{false,true})
        {
            var label=(active?"active":"legacy")+(recurring?"-recurring":"-once");
            root=new Cloud{Child=new Cloud()};
            string path=Path.Combine(dir,"cloud-closed-"+label+".sqlite");
            DateTime anchor=DateTime.Today.AddDays(2).AddHours(9);
            var doc=new ReminderDocument();
            doc.Reminders.Add(new ReminderItem{Id="synthetic-once",Title="Synthetic current schedule",Repeat=recurring?"daily":"once",Active=true,
                ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor)});
            SqliteReminderStore.Create(path,doc);
            var db=new SqliteReminderStore(path); var client=new ReminderSyncClient(db,root);
            client.ConfirmFirstSync(client.PrepareFirstSync(path+".backup")); client.Synchronize();
            var peer=Join("cloud-closed-peer-"+label,false); var other=new ReminderSyncClient(peer,root);
            client.Synchronize(); other.Synchronize();
            if(active)
            {
                client.PrepareInboxActivation(); other.Synchronize();
                client.MarkInboxReady(); other.MarkInboxReady(); client.ActivateInbox();
                other.Synchronize(); client.Synchronize();
                Check(db.CanEditInbox()&&peer.CanEditInbox(),"cloud historical fixture gate");
            }
            string space=db.ReadSyncBinding();
            var winners=new List<ReminderSyncEnvelope>();
            var records=new List<ReminderSyncEnvelope>();
            for(int i=0;i<5;i++)
            {
                DateTime slot=DateTime.Today.AddDays(-8+i).AddHours(9);
                var open=TerminalAction("synthetic-once",slot,i==2?"moved":"snoozed");
                var prior=RemoteTerminal(open,100+i*10); prior.DeviceId="cloud-history-author-a";
                var terminal=TerminalAction("synthetic-once",slot,"skipped");
                // Three exact causal resolutions, one sole terminal, and one
                // missing intermediate ancestor retained as unresolved.
                if(i!=3)
                {
                    records.Add(prior);
                    if(i==0)
                    {
                        var separate=TerminalAction("synthetic-once",slot,"moved");
                        separate.Effective=ReminderStore.ToValue(slot.AddHours(2));
                        var rival=RemoteTerminal(separate,prior.Counter+2); rival.DeviceId="cloud-history-third";
                        records.Add(rival);
                    }
                    terminal.BaseDevice=i==0?"cloud-history-author-b":prior.DeviceId;
                    terminal.BaseCounter=(i==0?prior.Counter+1:prior.Counter).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                var winner=RemoteTerminal(terminal,prior.Counter+5); winner.DeviceId="cloud-history-author-b";
                records.Add(winner); winners.Add(winner);
            }
            using(var sql=new ReminderSqlConnection(path,2))
            {
                sql.Exec("BEGIN IMMEDIATE;"); var journal=new ReminderSqlSyncJournal(sql);
                foreach(var winner in winners) journal.ApplyRemote(winner,delegate {});
                sql.Exec("COMMIT;");
            }
            var state=db.LoadSnapshots(space);
            var peerState=peer.LoadSnapshots(space);
            var heads=root.Child.Files.ToList().Where(pair=>!ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Control).ToList();
            Check(heads.Count==2,"historical cloud fixture heads");
            int headIndex=0;
            foreach(var pair in heads)
            {
                var old=ReminderSnapshotV2.Decode(space,pair.Key,pair.Value);
                // A current verified head may legitimately lack one old
                // terminal. Presence of the exact accepted terminal elsewhere
                // with no contradictory variant is sufficient (sparse proof).
                var headRows=recurring&&headIndex++==1?records.Where(e=>e.RecordId!=winners[3].RecordId):records;
                var updated=ReminderSnapshotV2.Create(space,old.Writer,old.Sequence+1,old.Records.Concat(headRows).ToList());
                updated.Version=old.Version; updated.Gate=old.Gate;
                string raw=updated.Encode(),name=updated.Name(raw);
                root.Child.Files.Remove(pair.Key); root.Child.Files.Add(name,raw);
                state.Remove(pair.Key); state[name]=raw;
                if(state["own"]==pair.Key) state["own"]=name;
                peerState.Remove(pair.Key); peerState[name]=raw;
                if(peerState["own"]==pair.Key) peerState["own"]=name;
            }
            db.SaveSnapshots(state,null); peer.SaveSnapshots(peerState,null);
            var before=Read(db);
            var result=client.Synchronize();
            if(result.SkippedOccurrences!=1)
                Console.WriteLine("SYNTHETIC {0} diagnostics={1}; root restore={2},anchor={3},due={4}",label,
                    String.Join(";",db.ReadSyncConflicts(true).Select(r=>r.Kind+":"+r.Original+":"+r.DiagnosticReason+":"+r.RemoteState)),
                    Read(db).Reminders[0].AwaitingRestoreCheck,Read(db).Reminders[0].SyncAnchorLocal,Read(db).Reminders[0].DueLocal);
            Check(result.SkippedOccurrences==1&&result.ConflictCount==1&&result.PendingCount==0&&result.Applied==0&&
                ReminderInitialSeriesSync.SameDocument(before,Read(db)),
                "confirmed old cloud terminals weren't separated from a missing causal chain; skip="+result.SkippedOccurrences+" conflicts="+result.ConflictCount);
            var initialReview=db.ReadSyncConflicts().Single();
            Check(initialReview.HistoricalVariants!=null&&initialReview.HistoricalVariants.Count==3&&
                initialReview.HistoricalVariants[0].Accepted&&initialReview.HistoricalVariants.Any(v=>v.State=="moved")&&
                initialReview.HistoricalVariants.Any(v=>v.State=="snoozed")&&initialReview.Original!=null&&
                initialReview.Title=="Synthetic current schedule","actual historical variants or title/date missing");
            using(var sql=new ReminderSqlConnection(path,2))
            {
                sql.Exec("BEGIN IMMEDIATE;"); var journal=new ReminderSqlSyncJournal(sql);
                foreach(var winner in winners)
                    Check(winner.SameEnvelope(journal.Current(winner.Collection,winner.RecordId)),"historical cloud baseline rewritten");
                sql.Exec("COMMIT;");
            }
            db=new SqliteReminderStore(path); client=new ReminderSyncClient(db,root);
            result=client.Synchronize();
            Check(result.SkippedOccurrences==1&&result.PendingCount==0&&ReminderInitialSeriesSync.SameDocument(before,Read(db)),
                "historical cloud classification not restart stable");
            // No durable prior terminal on a new device: never silently
            // classify an invalid incoming old action as already accepted.
            result=other.Synchronize();
            Check(result.SkippedOccurrences>=1,"missing baseline allowed historical suppression");
            // Re-read exact current inventory after the peer pass, then
            // choose either the accepted closure or the actual moved rival.
            client.Synchronize();
            var review=db.ReadSyncConflicts().Single(x=>x.HistoricalVariants!=null);
            var selected=active&&recurring?review.HistoricalVariants.Single(v=>v.State=="moved"):review.HistoricalVariants[0];
            bool detached=active&&recurring;
            var resolution=client.ResolveConflict(review.RecordId,true,review.RemoteObject,review,selected.ObjectName);
            Check(resolution.Status=="resolved"&&resolution.Pass!=null&&resolution.Pass.PendingCount==0&&
                resolution.Pass.SkippedOccurrences==0&&resolution.Pass.ConflictCount==0,
                "historical explicit choice failed: "+resolution.Status+" skip="+(resolution.Pass==null?-1:resolution.Pass.SkippedOccurrences)+" pending="+(resolution.Pass==null?-1:resolution.Pass.PendingCount));
            var after=Read(db);
            Check(after.Reminders.Single(r=>r.Id=="synthetic-once").DueLocal==ReminderStore.ToValue(anchor)&&
                after.Reminders.Single(r=>r.Id=="synthetic-once").Repeat==(recurring?"daily":"once")&&
                after.Reminders.Count==(detached?2:1)&&!after.Reminders.Any(r=>r.ParentId=="synthetic-once"),
                "historical selection altered current schedule or resurrected old slot");
            other.Synchronize(); client.Synchronize();
            db=new SqliteReminderStore(path); client=new ReminderSyncClient(db,root);
            var repeat=client.Synchronize();
            Check(repeat.PendingCount==0&&repeat.ConflictCount==0&&repeat.SkippedOccurrences==0&&
                Read(db).Reminders.Count==(detached?2:1),"historical review repeated after restart");
            Console.WriteLine("PASS {0}: pre-anchor terminal consensus, multi-rival historical review, exact selected outcome, preserved schedule, restart idempotence",label);
            // Explicitly delete the entire series through ordinary local
            // persistence, not by rewriting the queue or cloud. Once that
            // tombstone is verified, old slots must not resurrect or block.
            string warning; bool safe; var deleted=db.Load(out warning,out safe); Check(safe,"restarted fixture not writable");
            deleted.Reminders.RemoveAll(row=>row.Id=="synthetic-once"||row.ParentId=="synthetic-once");
            db.Save(deleted);
            var deletion=client.Synchronize(); var remoteDeletion=other.Synchronize();
            var converged=client.Synchronize();
            Check(deletion.PendingCount==0&&remoteDeletion.ConflictCount==0&&converged.SkippedOccurrences==0&&
                Read(db).Reminders.Count==(detached?1:0)&&Read(peer).Reminders.Count==(detached?1:0)&&
                !Read(db).Reminders.Any(r=>r.Id=="synthetic-once"||r.ParentId=="synthetic-once"),
                "explicit series tombstone failed to retire stale cloud closure without resurrection");
            Console.WriteLine("PASS {0}: converged explicit root tombstone clears historical cloud mismatch, no resurrection",label);
            // An incomplete listing must fail closed; no deletion/acknowledgment.
            var victim=root.Child.Files.First(pair=>!ReminderSnapshotV2.Decode(space,pair.Key,pair.Value).Control).Key;
            root.Child.DelayedListing=root.Child.Files.Keys.Where(k=>k!=victim).ToList();
            Fails(delegate { client.Synchronize(); });
            Check(db.PendingChangeCount()==0&&Read(db).Reminders.Count==(detached?1:0),
                "missing inventory changed local reminders");
            root.Child.DelayedListing=null;
        }
    }

    private static void ClosedRootReplan()
    {
        foreach(bool reverse in new[]{false,true})
        {
            root=new Cloud{Child=new Cloud()};
            string label=reverse?"reverse":"forward";
            DateTime oldDue=DateTime.Today.AddDays(-2).AddHours(9), nextDue=DateTime.Today.AddDays(2).AddHours(9);
            string path=Path.Combine(dir,"closed-replan-"+label+".sqlite");
            var seed=new ReminderDocument();
            foreach(string id in new[]{"settled-closed","delivery-open"})
                seed.Reminders.Add(new ReminderItem{Id=id,Title="Synthetic replan",Repeat="once",Active=true,
                    ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(oldDue)});
            SqliteReminderStore.Create(path,seed);
            var a=new SqliteReminderStore(path); var ca=new ReminderSyncClient(a,root);
            ca.ConfirmFirstSync(ca.PrepareFirstSync(path+".backup")); ca.Synchronize();
            var b=Join("closed-replan-peer-"+label,false); var cb=new ReminderSyncClient(b,root);
            ca.Synchronize(); cb.Synchronize();
            var local=reverse?b:a; var remote=reverse?a:b; var lc=reverse?cb:ca; var rc=reverse?ca:cb;
            var closed=Read(local);
            var terminal=closed.Reminders.Single(row=>row.Id=="settled-closed");
            terminal.Active=false; terminal.TaskCompleted=false; terminal.TaskSkipped=true; terminal.SkipReason="manual";
            terminal.OnceDeliveryConsumed=true; terminal.OriginalDueLocal=terminal.DueLocal;
            local.Save(closed);
            lc.Synchronize(); rc.Synchronize(); lc.Synchronize(); rc.Synchronize();
            Check(local.PendingChangeCount()==0&&remote.PendingChangeCount()==0,"terminal replan fixture did not settle");
            // An unrelated unconfirmed delivery must continue to conflict.
            var pending=Read(local); var open=pending.Reminders.Single(row=>row.Id=="delivery-open");
            open.Active=false; open.PendingAlert=true; open.TaskCompleted=false; open.OnceDeliveryConsumed=true;
            local.Save(pending);
            var edited=Read(remote);
            for(int i=0;i<edited.Reminders.Count;i++)
            {
                var old=edited.Reminders[i];
                if(old.Id!="settled-closed"&&old.Id!="delivery-open") continue;
                edited.Reminders[i]=new ReminderItem{Id=old.Id,Title=old.Title,Repeat="once",Active=true,
                    ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(nextDue)};
            }
            remote.Save(edited); rc.Synchronize();
            var result=lc.Synchronize();
            var after=Read(local);
            var accepted=after.Reminders.Single(row=>row.Id=="settled-closed");
            var held=after.Reminders.Single(row=>row.Id=="delivery-open");
            Check(accepted.Active&&accepted.DueLocal==ReminderStore.ToValue(nextDue)&&
                !ReminderStore.IsTaskClosed(accepted)&&!accepted.PendingAlert,
                "proved terminal previous one-off blocked future replan");
            Check(held.PendingAlert&&held.DueLocal==ReminderStore.ToValue(oldDue)&&result.ConflictCount>=1,
                "unconfirmed delivery silently discarded");
            Check(after.Reminders.Count==2,"replan duplicated reminder");
            Console.WriteLine("PASS {0}: exact past terminal allows new same-ID future root, unconfirmed delivery stays conflicted",label);
        }
    }

    private static void RecurringToOnceCloud()
    {
        foreach(bool active in new[]{false,true})
        foreach(bool projected in new[]{false,true})
        {
        string label=(active?"active-":"v2-")+(projected?"cross-author-with-child":"same-author-no-child");
        root=new Cloud{Child=new Cloud()};
        string path=Path.Combine(dir,"recurring-to-once-"+label+".sqlite");
        DateTime anchor=DateTime.Today.AddDays(-5).AddHours(9),next=DateTime.Today.AddDays(3).AddHours(9);
        var doc=new ReminderDocument();
        doc.Reminders.Add(new ReminderItem{Id="synthetic-recurring-conversion",Title="Synthetic conversion",Repeat="daily",
            Active=true,ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor)});
        SqliteReminderStore.Create(path,doc);
        var db=new SqliteReminderStore(path); var client=new ReminderSyncClient(db,root);
        client.ConfirmFirstSync(client.PrepareFirstSync(path+".backup")); client.Synchronize();
        var peer=Join("recurring-to-once-peer-"+label,false); var other=new ReminderSyncClient(peer,root);
        client.Synchronize(); other.Synchronize();
        foreach(var database in new[]{db,peer})
        {
            var ready=Read(database); var item=ready.Reminders.Single();
            item.SyncAnchorLocal=ReminderStore.ToValue(anchor);
            item.DueLocal=ReminderStore.ToValue(DateTime.Today.AddDays(1).AddHours(9));
            database.Save(ready);
            Check(database.PendingChangeCount()==0,"recurrence cursor-only update generated wire edit");
        }
        client.Synchronize(); other.Synchronize();
        if(active)
        {
            client.PrepareInboxActivation();other.Synchronize();client.MarkInboxReady();other.MarkInboxReady();
            client.ActivateInbox();other.Synchronize();client.Synchronize();
            Check(db.CanEditInbox()&&peer.CanEditInbox(),"recurrence active gate");
        }
        var terminal=RemoteTerminal(TerminalAction("synthetic-recurring-conversion",anchor.AddDays(2),"skipped"),150);
        string space=db.ReadSyncBinding(); var state=db.LoadSnapshots(space); var peerState=peer.LoadSnapshots(space);
        foreach(string file in new[]{path,Path.Combine(dir,"recurring-to-once-peer-"+label+".sqlite")})
        using(var sql=new ReminderSqlConnection(file,2))
        {
            sql.Exec("BEGIN IMMEDIATE;");var journal=new ReminderSqlSyncJournal(sql);
            journal.ApplyRemote(terminal,delegate {});sql.Exec("COMMIT;");
        }
        foreach(var pair in root.Child.Files.ToList())
        {
            var old=ReminderSnapshotV2.Decode(space,pair.Key,pair.Value);
            if(old.Control) continue;
            var newer=ReminderSnapshotV2.Create(space,old.Writer,old.Sequence+1,old.Records.Concat(new[]{terminal}).ToList());
            newer.Version=old.Version; newer.Gate=old.Gate;
            string raw=newer.Encode(),name=newer.Name(raw);
            root.Child.Files.Remove(pair.Key);root.Child.Files[name]=raw;
            foreach(var data in new[]{state,peerState})
            {
                data.Remove(pair.Key);data[name]=raw;if(data["own"]==pair.Key)data["own"]=name;
            }
        }
        db.SaveSnapshots(state,null);peer.SaveSnapshots(peerState,null);
        if(projected)
            foreach(var database in new[]{db,peer})
            {
                var value=Read(database);
                value.Reminders.Add(new ReminderItem {Id=terminal.RecordId,ParentId="synthetic-recurring-conversion",Title="Synthetic closed child",
                    Repeat="once",OccurrenceRepeat="daily",Active=false,ExplicitlyActive=true,TaskSkipped=true,TaskCompleted=false,SkipReason="manual",
                    DueLocal=ReminderStore.ToValue(anchor.AddDays(2)),OriginalDueLocal=ReminderStore.ToValue(anchor.AddDays(2))});
                database.Save(value); Check(database.PendingChangeCount()==0,"exact closed child generated a new record");
            }
        Check(client.Synchronize().SkippedOccurrences==0&&other.Synchronize().SkippedOccurrences==0,
            "old terminal not accepted for original recurrence");
        // A local author supersedes its own schedule in the no-child case.
        // In the closed-projection case the other author publishes a new
        // schedule while carrying the exact original root from its peer.
        var author=projected?peer:db;var authorClient=projected?other:client;var oppositeClient=projected?client:other;
        var changed=Read(author);var previous=changed.Reminders.Single(x=>String.IsNullOrEmpty(x.ParentId));
        changed.Reminders[changed.Reminders.IndexOf(previous)]=new ReminderItem{Id=previous.Id,Title=previous.Title,Repeat="once",Active=true,
            ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(next)};
        author.Save(changed);authorClient.Synchronize();oppositeClient.Synchronize();
        var first=client.Synchronize();var second=other.Synchronize();
        var left=Read(db).Reminders.Single(x=>String.IsNullOrEmpty(x.ParentId)); var right=Read(peer).Reminders.Single(x=>String.IsNullOrEmpty(x.ParentId));
        Console.WriteLine("REPEAT-ONCE DIAG {0}: skip {1}/{2} conflicts {3}/{4} pending {5}/{6}, repeat {7}/{8}, due {9}/{10}, expected {11}, rows {12}/{13}",label,
            first.SkippedOccurrences,second.SkippedOccurrences,first.ConflictCount,second.ConflictCount,first.PendingCount,second.PendingCount,
            left.Repeat,right.Repeat,left.DueLocal,right.DueLocal,ReminderStore.ToValue(next),Read(db).Reminders.Count,Read(peer).Reminders.Count);
        Check(first.SkippedOccurrences==0&&second.SkippedOccurrences==0&&first.ConflictCount==0&&second.ConflictCount==0&&
            left.Repeat=="once"&&right.DueLocal==ReminderStore.ToValue(next),
            "repeat-to-once conversion did not converge with expected historical proof status");
        if(projected) Check(Read(db).Reminders.Any(x=>x.Id==terminal.RecordId&&x.TaskSkipped)&&
            Read(peer).Reminders.Any(x=>x.Id==terminal.RecordId&&x.TaskSkipped),"closed child row altered");
        // A third writer whose older schedule was never observed must
        // not be accepted merely because its Lamport counter is smaller.
        var heads=root.Child.Files.Select(pair=>ReminderSnapshotV2.Decode(space,pair.Key,pair.Value)).Where(head=>!head.Control).ToList();
        var all=heads.SelectMany(head=>head.Records).ToList();
        var groups=all.GroupBy(row=>row.Collection+"\n"+row.RecordId).ToDictionary(g=>g.Key,g=>g.ToList(),StringComparer.Ordinal);
        ReminderSyncEnvelope settled;
        using(var sql=new ReminderSqlConnection(path,2))
        { sql.Exec("BEGIN IMMEDIATE;");settled=new ReminderSqlSyncJournal(sql).Current("reminders","synthetic-recurring-conversion");sql.Exec("COMMIT;"); }
        var proof=new ReminderFieldMerge.Views();proof.PrepareHistoricalCloud();
        foreach(var head in heads)proof.ObserveTerminalHead(head);
        Check(proof.HistoricalCloudProof(terminal,settled,groups),"exact current heads do not prove historical terminal");
        var stale=ReminderSyncSeries.Project(new ReminderItem{Id=settled.RecordId,Title="Unseen competing root",Repeat="daily",
            Active=true,ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(anchor.AddDays(-1))});
        var rival=new ReminderSyncEnvelope{Collection="reminders",RecordId=settled.RecordId,DeviceId="unseen-third-author",
            Counter=2,SchemaVersion=1,Payload=stale.Encode()};
        var third=ReminderSnapshotV2.Create(space,"unseen-third-head",1,new List<ReminderSyncEnvelope>{rival,terminal});
        third.Version=heads[0].Version;third.Gate=heads[0].Gate;
        proof.ObserveTerminalHead(third);
        Check(!proof.HistoricalCloudProof(terminal,settled,groups),"unseen cross-author lower schedule falsely dismissed");
        Func<ReminderFieldMerge.Views> verified=delegate {
            var value=new ReminderFieldMerge.Views();value.PrepareHistoricalCloud();
            foreach(var head in heads)value.ObserveTerminalHead(head);return value;
        };
        var missingCurrent=new ReminderFieldMerge.Views();missingCurrent.PrepareHistoricalCloud();missingCurrent.ObserveTerminalHead(third);
        Check(!missingCurrent.HistoricalCloudProof(terminal,settled,groups),"missing authoritative schedule head was accepted");
        var conflicting=ReminderSyncPayload.DecodeSeries(settled);
        conflicting.DueLocal=ReminderStore.ToValue(anchor);
        var sameStamp=new ReminderSyncEnvelope{Collection="reminders",RecordId=settled.RecordId,DeviceId=settled.DeviceId,
            Counter=settled.Counter,SchemaVersion=1,Payload=conflicting.Encode()};
        var badHead=ReminderSnapshotV2.Create(space,"same-stamp-contradictory-head",1,new List<ReminderSyncEnvelope>{sameStamp,terminal});
        badHead.Version=heads[0].Version;badHead.Gate=heads[0].Gate;
        proof=verified();proof.ObserveTerminalHead(badHead);
        Check(!proof.HistoricalCloudProof(terminal,settled,groups),"same schedule revision with a competing rule accepted");
        string scheduleStamp=ReminderFieldMerge.Revisions(settled,ReminderSyncPayload.DecodeSeries(settled))[1];
        int colon=scheduleStamp.IndexOf(':');
        string scheduleAuthor=System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(scheduleStamp.Substring(colon+1)));
        long scheduleCounter=Int64.Parse(scheduleStamp.Substring(0,colon),System.Globalization.CultureInfo.InvariantCulture);
        var laterTitle=new ReminderSyncEnvelope{Collection="reminders",RecordId=settled.RecordId,DeviceId=scheduleAuthor,
            Counter=scheduleCounter+100,SchemaVersion=1};
        string older=(scheduleCounter-1).ToString(System.Globalization.CultureInfo.InvariantCulture)+scheduleStamp.Substring(colon);
        stale.FieldRevisions=ReminderFieldMerge.Revision(laterTitle)+";"+older+";"+older;
        laterTitle.Payload=stale.Encode();
        var unrelated=ReminderSnapshotV2.Create(space,"later-unrelated-title-head",1,new List<ReminderSyncEnvelope>{laterTitle,terminal});
        unrelated.Version=heads[0].Version;unrelated.Gate=heads[0].Gate;
        proof=verified();proof.ObserveTerminalHead(unrelated);
        Check(!proof.HistoricalCloudProof(terminal,settled,groups),"later unrelated envelope obscured inconsistent old author schedule");
        var malformed=new ReminderSyncEnvelope{Collection="reminders",RecordId=settled.RecordId,DeviceId="bad-synthetic-root",
            Counter=1,SchemaVersion=1,Payload="{}"};
        var malformedHead=ReminderSnapshotV2.Create(space,"malformed-root-head",1,new List<ReminderSyncEnvelope>{malformed,terminal});
        malformedHead.Version=heads[0].Version;malformedHead.Gate=heads[0].Gate;
        proof=verified();proof.ObserveTerminalHead(malformedHead);
        Fails(delegate { proof.HistoricalCloudProof(terminal,settled,groups); });
        var restarted=new SqliteReminderStore(path);var restartClient=new ReminderSyncClient(restarted,root);
        var idempotent=restartClient.Synchronize();
        Check(idempotent.SkippedOccurrences==0&&idempotent.ConflictCount==0&&idempotent.PendingCount==0&&
            ReminderInitialSeriesSync.SameDocument(Read(db),Read(restarted)),"restart changed historical conversion");
        if(projected)
        {
            string warning;bool safe;var changedChild=restarted.Load(out warning,out safe);Check(safe,"restart fixture writable");
            var child=changedChild.Reminders.Single(x=>x.Id==terminal.RecordId);
            child.TaskSkipped=false;child.TaskCompleted=true;child.SkipReason=null;child.CompletedLocal=child.DueLocal;
            restarted.Save(changedChild);
            var pending=restarted.ReadPendingChanges(Int32.MaxValue).Single(row=>row.RecordId==terminal.RecordId);
            var unresolved=restartClient.Synchronize();
            Check(unresolved.SkippedOccurrences>=1&&restarted.ReadPendingChanges(Int32.MaxValue).Any(row=>row.SameEnvelope(pending)),
                "changed local historical action silently suppressed or acknowledged");
        }
        Console.WriteLine("PASS actual repeat-to-once {0}: zero unmatched, exact identity/closed row retained, restart and unseen third schedule/pending projection fail closed",label);
        }
    }

    private static void ActivateChoicePair(ReminderSyncClient left,ReminderSyncClient right,SqliteReminderStore a,SqliteReminderStore b,bool active)
    {
        left.Synchronize(); right.Synchronize();
        if(!active) return;
        left.PrepareInboxActivation();right.Synchronize();left.MarkInboxReady();right.MarkInboxReady();
        left.ActivateInbox();right.Synchronize();left.Synchronize();
        Check(a.CanEditInbox()&&b.CanEditInbox(),"explicit choice active gate");
    }
    private static ReminderItem DetachChoice(ReminderDocument doc,string id,DateTime slot,DateTime effective)
    {
        var series=doc.Reminders.Single(r=>r.Id==id); ReminderItem advanced;
        var child=MainWindow.DetachFutureSlot(series,slot,"reschedule",effective,out advanced);
        Check(child!=null&&advanced!=null,"explicit choice fixture cannot detach slot");
        doc.Reminders[doc.Reminders.IndexOf(series)]=advanced;doc.Reminders.Add(child);return child;
    }
    private static ReminderSyncEnvelope ChoiceCloudLatest(string space,string collection,string id)
    {
        return ReminderFieldMerge.Latest(root.Child.Files.Select(p=>ReminderSnapshotV2.Decode(space,p.Key,p.Value)).Where(h=>!h.Control)
            .SelectMany(h=>h.Records).Where(e=>e.Collection==collection&&e.RecordId==id));
    }
    private static void SettleChoicePair(ReminderSyncClient left,ReminderSyncClient right)
    {
        ReminderSyncPassResult l=null,r=null;
        for(int i=0;i<4;i++){l=left.Synchronize();r=right.Synchronize();}
        Check(l.PendingCount==0&&r.PendingCount==0&&l.ConflictCount==0&&r.ConflictCount==0&&l.SkippedOccurrences==0&&r.SkippedOccurrences==0,
            "explicit choice did not converge: pending "+l.PendingCount+"/"+r.PendingCount+" conflict "+l.ConflictCount+"/"+r.ConflictCount+" skipped "+l.SkippedOccurrences+"/"+r.SkippedOccurrences);
    }
    private static string ChoiceHashId(string prefix,string canonical)
    {
        using(var h=System.Security.Cryptography.SHA256.Create())
            return prefix+BitConverter.ToString(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(canonical))).Replace("-","").ToLowerInvariant();
    }
    private static void ExplicitSeriesChoices()
    {
        foreach(bool active in new[]{false,true}) foreach(bool keepLocal in new[]{false,true})
        {
            string label=(active?"active":"v2")+(keepLocal?"-keep":"-cloud");
            root=new Cloud{Child=new Cloud()};
            // Legacy scenario includes a today-original causal skip regardless of the host time.
            // No timer or WPF alert is started in this isolated fixture; active v3 must begin with future reminders.
            DateTime first=active?new DateTime(2035,2,8,10,0,0):DateTime.Today.AddHours(10),next=first.AddDays(2);
            var a=Join("explicit-series-a-"+label,true,first);var b=Join("explicit-series-b-"+label,false);
            var ca=new ReminderSyncClient(a,root);var cb=new ReminderSyncClient(b,root);
            ActivateChoicePair(ca,cb,a,b,active);
            string seriesId="item-0";
            var doc=Read(a); var prior=DetachChoice(doc,seriesId,first,first.AddMinutes(30));
            var incompatible=DetachChoice(doc,seriesId,first.AddDays(1),first.AddDays(1).AddMinutes(35));
            var compatible=DetachChoice(doc,seriesId,next,next.AddMinutes(45));
            a.Save(doc);SettleChoicePair(ca,cb);
            // Local skip descends exactly from the checked cloud open revision; a separate open child keeps the schedule dispute explicit.
            var snoozed=ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",prior.Id);
            doc=Read(b);var skipped=doc.Reminders.Single(r=>r.Id==prior.Id);
            skipped.Active=false;skipped.PendingAlert=false;skipped.TaskSkipped=true;skipped.TaskCompleted=false;skipped.SkipReason="manual";
            skipped.Snoozed=false;skipped.MovedByUser=false;skipped.DueLocal=skipped.OriginalDueLocal;
            doc.Reminders.Single(r=>r.Id=="item-1").Title="Independent queued choice edit";b.Save(doc);
            var queued=b.ReadPendingChanges(Int32.MaxValue).Single(e=>e.Collection=="reminder_occurrences"&&e.RecordId==prior.Id);
            var qa=ReminderSlotAction.Decode(queued);
            Check(qa!=null&&qa.State=="skipped"&&qa.BaseCounter==snoozed.Counter.ToString(System.Globalization.CultureInfo.InvariantCulture)&&qa.BaseDevice==snoozed.DeviceId,"fixture pending skip not causal");
            doc=Read(a);var old=doc.Reminders.Single(r=>r.Id==seriesId);
            doc.Reminders[doc.Reminders.IndexOf(old)]=new ReminderItem{Id=old.Id,Title=old.Title,Repeat="weekly",Active=true,ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(next)};
            doc.Reminders.RemoveAll(r=>r.Id==prior.Id||r.Id==incompatible.Id);a.Save(doc);
            ca.Synchronize();var blocked=cb.Synchronize();
            var shown=b.ReadSyncConflicts().Single(r=>r.Kind=="series"&&r.RecordId==seriesId);
            Check(blocked.ConflictCount>0&&String.IsNullOrEmpty(shown.LocalChoiceUnavailable)&&String.IsNullOrEmpty(shown.RemoteChoiceUnavailable),"known schedule versions not both selectable");
            // Exact older displayed decision cannot overwrite a newer edit; incomplete inventory cannot acknowledge it either.
            if(!keepLocal)
            {
                var local=Read(b);local.Reminders.Single(r=>r.Id==seriesId).Title="Synthetic revised local title";b.Save(local);cb.Synchronize();
                var rejected=cb.ResolveSeriesConflict(seriesId,false,shown.RemoteObject,shown);
                Check(rejected.Status=="stale"&&Read(b).Reminders.Single(r=>r.Id==seriesId).Repeat=="daily","stale screen overwrote new local schedule");
                shown=b.ReadSyncConflicts().Single(r=>r.Kind=="series"&&r.RecordId==seriesId);
                // A missing head in active v3 deliberately sets the sticky
                // recovery gate (covered by existing gate/migration tests).
                // Test refusal + ordinary retry here in legacy snapshots,
                // and keep the active v3 positive decision fixture separate.
                if(!active)
                {
                    var before=Read(b);var pending=b.ReadPendingChanges(Int32.MaxValue).ToList();
                    var victim=root.Child.Files.First(p=>!ReminderSnapshotV2.Decode(b.ReadSyncBinding(),p.Key,p.Value).Control).Key;
                    root.Child.DelayedListing=root.Child.Files.Keys.Where(k=>k!=victim).ToList();
                    bool refused=false;
                    try
                    {
                        var rejectedInventory=cb.ResolveSeriesConflict(seriesId,false,shown.RemoteObject,shown);
                        refused=rejectedInventory.Status!="resolved";
                    }
                    catch(IOException) { refused=true; }
                    catch(InvalidDataException) { refused=true; }
                    finally { root.Child.DelayedListing=null; }
                    Check(refused&&ReminderInitialSeriesSync.SameDocument(before,Read(b))&&pending.All(e=>b.ReadPendingChanges(Int32.MaxValue).Any(p=>p.SameEnvelope(e))),"incomplete decision lost domain or pending data");
                    cb.Synchronize();shown=b.ReadSyncConflicts().Single(r=>r.Kind=="series"&&r.RecordId==seriesId);
                }
            }
            var resolution=cb.ResolveSeriesConflict(seriesId,keepLocal,shown.RemoteObject,shown);
            Check(resolution.Status=="resolved","explicit known series choice rejected: "+resolution.Status);
            SettleChoicePair(ca,cb);
            foreach(var database in new[]{a,b})
            {
                var final=Read(database);var rule=final.Reminders.Single(r=>r.Id==seriesId);
                Check(rule.Repeat==(keepLocal?"daily":"weekly"),"selected rule not synchronized");
                Check(final.Reminders.Single(r=>r.Id=="item-1").Title=="Independent queued choice edit","unrelated edit lost");
                var retained=final.Reminders.Single(r=>r.Id==compatible.Id);
                Check(!ReminderStore.IsTaskClosed(retained)&&retained.DueLocal==compatible.DueLocal,"compatible open action discarded");
                DateTime cursor;
                Check(ReminderStore.TryParse(rule.DueLocal,out cursor)&&(cursor>next||ReminderStore.IsExcludedSlot(rule,next)),"compatible detached occurrence can fire again through root cursor");
                Check(!final.Reminders.Any(r=>r.Id==prior.Id&&(!ReminderStore.IsTaskClosed(r)||r.PendingAlert||r.Active)),"causal skipped slot reopened");
                if(!keepLocal) Check(!final.Reminders.Any(r=>r.Id==incompatible.Id&&(!ReminderStore.IsTaskClosed(r)||r.PendingAlert||r.Active)),"incompatible old alarm resurrected");
                else Check(final.Reminders.Any(r=>r.Id==incompatible.Id&&!ReminderStore.IsTaskClosed(r)&&r.DueLocal==incompatible.DueLocal),"local selected schedule lost old compatible alarm");
            }
            var terminal=ReminderSlotAction.Decode(ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",prior.Id));
            Check(terminal!=null&&terminal.State=="skipped","chosen causal skipped action was not published");
            if(!keepLocal)
            {
                terminal=ReminderSlotAction.Decode(ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",incompatible.Id));
                Check(terminal!=null&&terminal.State=="skipped"&&terminal.HasOrigin,"incompatible action not explicitly closed by causal terminal");
            }
            SettleChoicePair(ca,cb);
            Console.WriteLine("PASS explicit series choice {0}: selected version converges, incompatible old firings handled, compatible open and unrelated edit preserved, no stale overwrite",label);
        }
    }
    private static void ExplicitOccurrenceChoices()
    {
        foreach(bool active in new[]{false,true}) foreach(bool keepLocal in new[]{false,true}) foreach(bool incompatible in new[]{false,true})
        {
            string label=(active?"active":"v2")+(keepLocal?"-keep":"-cloud")+(incompatible?"-excluded":"-valid");
            root=new Cloud{Child=new Cloud()};var a=Join("explicit-slot-a-"+label,true);var b=Join("explicit-slot-b-"+label,false);
            var ca=new ReminderSyncClient(a,root);var cb=new ReminderSyncClient(b,root);ActivateChoicePair(ca,cb,a,b,active);
            DateTime first=new DateTime(2035,2,8,10,0,0),next=first.AddDays(3);
            var ad=Read(a);var remote=DetachChoice(ad,"item-0",first,first.AddMinutes(45));a.Save(ad);
            var bd=Read(b);var local=DetachChoice(bd,"item-0",first,first.AddMinutes(30));b.Save(bd);
            ca.Synchronize();var pending=b.ReadPendingChanges(Int32.MaxValue).Single(e=>e.RecordId==local.Id);
            var remoteEnvelope=ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",remote.Id);
            Check(cb.Synchronize().ConflictCount>0,"fixture occurrence dispute absent");
            if(incompatible)
            {
                // The user has meanwhile deliberately chosen a future rule that no longer includes this contested original slot.
                // Do not run another exchange before displaying the persisted action conflict: that could create a different
                // series conflict or retire the old row. The current local schedule revision is in the durable outbox.
                bd=Read(b);var prior=bd.Reminders.Single(r=>r.Id=="item-0");
                bd.Reminders[bd.Reminders.IndexOf(prior)]=new ReminderItem{Id=prior.Id,Title=prior.Title,Repeat="weekly",Active=true,
                    ExplicitlyActive=true,DueLocal=ReminderStore.ToValue(next)};
                b.Save(bd);
            }
            var shown=b.ReadSyncConflicts().Single(r=>r.Kind=="occurrence"&&r.RecordId==local.Id);
            Check(String.IsNullOrEmpty(shown.LocalChoiceUnavailable)&&String.IsNullOrEmpty(shown.RemoteChoiceUnavailable),"verified occurrence variants unavailable");
            if(!incompatible&&!keepLocal)
            {
                var changed=Read(a);changed.Reminders.Single(r=>r.Id==remote.Id).DueLocal=ReminderStore.ToValue(first.AddMinutes(55));
                a.Save(changed);ca.Synchronize();
                var stale=cb.ResolveConflict(local.Id,false,shown.RemoteObject,shown);
                Check(stale.Status=="stale"&&Read(b).Reminders.Single(r=>r.Id==local.Id).DueLocal==local.DueLocal,"stale remote action silently overwritten");
                cb.Synchronize();shown=b.ReadSyncConflicts().Single(r=>r.Kind=="occurrence"&&r.RecordId==local.Id);
                remote.DueLocal=ReminderStore.ToValue(first.AddMinutes(55));
                remoteEnvelope=ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",remote.Id);
            }
            string chosen=keepLocal?local.DueLocal:remote.DueLocal;
            var result=cb.ResolveConflict(local.Id,keepLocal,shown.RemoteObject,shown);
            Check(result.Status=="resolved","explicit known occurrence rejected: "+result.Status);
            SettleChoicePair(ca,cb);
            var winner=ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",local.Id);
            Check(winner!=null&&winner.Counter>Math.Max(pending.Counter,remoteEnvelope.Counter)&&winner.DeviceId==pending.DeviceId,
                "selected occurrence did not create authoritative newer revision");
            if(!incompatible)
            {
                Check(ReminderSlotAction.Decode(winner).Effective==chosen,"actual winner differs from selected occurrence");
                foreach(var database in new[]{a,b})
                    Check(Read(database).Reminders.Count(r=>r.Id==local.Id&&!ReminderStore.IsTaskClosed(r)&&r.DueLocal==chosen)==1,
                        "selected ordinary occurrence missing or duplicate");
            }
            else
            {
                string successor=ChoiceHashId("restore-slot-","reminder-conflict-restore-slot-v1\n"+local.Id);
                var old=ReminderSlotAction.Decode(winner);
                Check(old!=null&&old.State=="skipped"&&old.HasOrigin,"excluded old slot did not close causally");
                foreach(var database in new[]{a,b})
                {
                    var final=Read(database);
                    Check(final.Reminders.Single(r=>r.Id=="item-0").Repeat=="weekly","selected standalone action modified the new rule");
                    Check(final.Reminders.Count(r=>r.Id==successor&&String.IsNullOrEmpty(r.ParentId)&&r.Repeat=="once"&&r.DueLocal==chosen&&!ReminderStore.IsTaskClosed(r))==1,
                        "selected excluded occurrence not preserved as single deterministic independent task");
                    Check(!final.Reminders.Any(r=>r.Id==local.Id&&(!ReminderStore.IsTaskClosed(r)||r.Active||r.PendingAlert)),"excluded original alarm reopened");
                }
                cb.ResolveConflict(local.Id,keepLocal,shown.RemoteObject,shown);SettleChoicePair(ca,cb);
                Check(Read(a).Reminders.Count(r=>r.Id==successor)==1&&Read(b).Reminders.Count(r=>r.Id==successor)==1,"repeated decision duplicated standalone");
            }
            Console.WriteLine("PASS verified occurrence choice {0}: newer authoritative revision, selected effective time retained, no duplicate old delivery",label);
        }
    }
    private static void ExplicitCloudDeletionChoices()
    {
        foreach(bool active in new[]{false,true}) foreach(bool keepLocal in new[]{false,true})
        {
            string label=(active?"active":"v2")+(keepLocal?"-keep":"-cloud");
            root=new Cloud{Child=new Cloud()};var a=Join("explicit-delete-a-"+label,true);var b=Join("explicit-delete-b-"+label,false);
            var ca=new ReminderSyncClient(a,root);var cb=new ReminderSyncClient(b,root);ActivateChoicePair(ca,cb,a,b,active);
            DateTime first=new DateTime(2035,2,8,10,0,0);string id="item-0";
            var doc=Read(b);var moved=DetachChoice(doc,id,first,first.AddMinutes(42));b.Save(doc);SettleChoicePair(ca,cb);
            doc=Read(b);doc.Reminders.Single(r=>r.Id==id).Title="Synthetic chosen local restore";doc.Reminders.Single(r=>r.Id=="item-1").Title="Unrelated restore edit";b.Save(doc);
            doc=Read(a);doc.Reminders.RemoveAll(r=>r.Id==id||r.ParentId==id);a.Save(doc);ca.Synchronize();
            Check(cb.Synchronize().ConflictCount>0,"fixture cloud deletion dispute absent");
            var shown=b.ReadSyncConflicts().Single(r=>r.Kind=="series"&&r.RecordId==id);
            Check(shown.SeriesKind=="delete"&&String.IsNullOrEmpty(shown.LocalChoiceUnavailable)&&String.IsNullOrEmpty(shown.RemoteChoiceUnavailable),"verified deletion options unavailable");
            var resolved=cb.ResolveSeriesConflict(id,keepLocal,shown.RemoteObject,shown);
            Check(resolved.Status=="resolved","explicit deletion choice rejected: "+resolved.Status);
            SettleChoicePair(ca,cb);string successor=ChoiceHashId("restore-","reminder-conflict-restore-v1\n"+id);
            var old=ChoiceCloudLatest(b.ReadSyncBinding(),"reminders",id);
            Check(old!=null&&old.Payload==null,"old immutable deletion lost");
            foreach(var database in new[]{a,b})
            {
                var final=Read(database);
                Check(!final.Reminders.Any(r=>r.Id==id||r.ParentId==id),"deleted identity or old alarm resurrected");
                Check(final.Reminders.Single(r=>r.Id=="item-1").Title=="Unrelated restore edit","unrelated edit lost during deletion choice");
                if(keepLocal)
                {
                    var restored=final.Reminders.Single(r=>r.Id==successor);
                    Check(!restored.SyncLocalOnly&&restored.Title=="Synthetic chosen local restore"&&restored.Repeat=="daily","local selection failed to synchronize as deterministic new root");
                    var child=ReminderStore.OccurrenceId(restored,first);
                    Check(final.Reminders.Count(r=>r.Id==child&&r.ParentId==successor&&r.DueLocal==moved.DueLocal&&!ReminderStore.IsTaskClosed(r))==1,
                        "selected compatible child not preserved on restored root");
                }
                else Check(!final.Reminders.Any(r=>r.Id==successor||r.ParentId==successor),"accepting deletion restored a task");
            }
            cb.ResolveSeriesConflict(id,keepLocal,shown.RemoteObject,shown);SettleChoicePair(ca,cb);
            Check(Read(a).Reminders.Count(r=>r.Id==successor)==(keepLocal?1:0)&&Read(b).Reminders.Count(r=>r.Id==successor)==(keepLocal?1:0),"retry duplicated deleted root restoration");
            Console.WriteLine("PASS verified cloud deletion choice {0}: old tombstone retained, selected local restoration single and synced, old alarms not replayed",label);
        }
    }
    private static void ExplicitQueuedDeletionChoices()
    {
        foreach(bool keepLocal in new[]{false,true})
        {
            string label=keepLocal?"keep":"cloud";root=new Cloud{Child=new Cloud()};
            var a=Join("explicit-queued-delete-a-"+label,true);var b=Join("explicit-queued-delete-b-"+label,false);
            var ca=new ReminderSyncClient(a,root);var cb=new ReminderSyncClient(b,root);ActivateChoicePair(ca,cb,a,b,false);
            string id="item-0";var doc=Read(b);doc.Reminders.RemoveAll(r=>r.Id==id);b.Save(doc);
            doc=Read(a);doc.Reminders.Single(r=>r.Id==id).Title="New verified cloud title";a.Save(doc);ca.Synchronize();
            Check(cb.Synchronize().ConflictCount>0,"fixture queued deletion dispute absent");
            var shown=b.ReadSyncConflicts().Single(r=>r.Kind=="series"&&r.RecordId==id);
            Check(shown.SeriesKind=="queued-delete"&&String.IsNullOrEmpty(shown.LocalChoiceUnavailable)&&String.IsNullOrEmpty(shown.RemoteChoiceUnavailable),"verified queued deletion options unavailable");
            var result=cb.ResolveSeriesConflict(id,keepLocal,shown.RemoteObject,shown);
            Check(result.Status=="resolved","explicit queued deletion rejected: "+result.Status);SettleChoicePair(ca,cb);
            foreach(var database in new[]{a,b})
            {
                var final=Read(database);
                if(keepLocal) Check(!final.Reminders.Any(r=>r.Id==id),"confirmed local deletion did not propagate");
                else Check(final.Reminders.Single(r=>r.Id==id).Title=="New verified cloud title","accept cloud did not undo unpublished delete on same identity");
            }
            Console.WriteLine("PASS verified queued deletion choice {0}: explicit decision converges without unrelated data loss",label);
        }
    }

    private static void ExplicitQueuedOccurrenceChoices()
    {
        foreach(bool active in new[]{false,true}) foreach(bool keepLocal in new[]{false,true})
        {
            string label=(active?"active":"v2")+(keepLocal?"-keep":"-cloud");root=new Cloud{Child=new Cloud()};
            var a=Join("explicit-queued-slot-a-"+label,true);var b=Join("explicit-queued-slot-b-"+label,false);
            var ca=new ReminderSyncClient(a,root);var cb=new ReminderSyncClient(b,root);ActivateChoicePair(ca,cb,a,b,active);
            DateTime first=new DateTime(2035,2,8,10,0,0);
            var doc=Read(a);var original=DetachChoice(doc,"item-0",first,first.AddMinutes(35));a.Save(doc);SettleChoicePair(ca,cb);
            // Reproduce a pre-existing queued occurrence tombstone, not a newly supported ordinary UI action.
            // Its child was removed locally; the peer still has a valid open action and revises it twice.
            doc=Read(b);doc.Reminders.RemoveAll(r=>r.Id==original.Id);b.Save(doc);
            ReminderSyncEnvelope tombstone;
            using(var sql=new ReminderSqlConnection(Path.Combine(dir,"explicit-queued-slot-b-"+label+".sqlite"),2))
            {
                sql.Exec("BEGIN IMMEDIATE;");var journal=new ReminderSqlSyncJournal(sql);
                tombstone=journal.RecordLocal("reminder_occurrences",original.Id,null);
                // The current writer marks deletions reviewed; emulate the exact legacy writer's unreviewed outbox row.
                using(var mark=sql.Prepare("UPDATE sync_outbox SET reviewed_delete=0 WHERE collection=?1 AND record_id=?2 AND counter=?3 AND device_id=?4"))
                {
                    mark.Bind(1,tombstone.Collection);mark.Bind(2,tombstone.RecordId);mark.Bind(3,tombstone.Counter);mark.Bind(4,tombstone.DeviceId);mark.Run();
                }
                Check(journal.Pending(100).Count(r=>r.SameEnvelope(tombstone)&&r.UnreviewedDelete)==1,"fixture must carry exact unreviewed legacy child deletion");
                sql.Exec("COMMIT;");
            }
            for(int i=0;i<2;i++)
            {
                doc=Read(a);doc.Reminders.Single(r=>r.Id==original.Id).DueLocal=ReminderStore.ToValue(first.AddMinutes(40+i));
                a.Save(doc);
            }
            ca.Synchronize();
            var cloud=ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",original.Id);
            Check(cloud!=null&&cloud.Counter>=tombstone.Counter&&ReminderSlotAction.Decode(cloud).Effective==ReminderStore.ToValue(first.AddMinutes(41)),
                "fixture cloud action not newer than queued occurrence deletion");
            Check(cb.Synchronize().ConflictCount>0,"fixture queued occurrence deletion dispute absent");
            var displayed=b.ReadSyncConflicts();
            Console.WriteLine("QUEUED-CHILD {0} conflict display: {1}",label,String.Join(",",displayed.Select(r=>r.RecordId+":"+r.Kind+":"+r.SeriesKind)));
            var shown=displayed.Single(r=>r.RecordId==original.Id&&r.SeriesKind=="queued-occurrence");
            Check(String.IsNullOrEmpty(shown.LocalChoiceUnavailable)&&String.IsNullOrEmpty(shown.RemoteChoiceUnavailable),"verified queued occurrence options unavailable");
            var result=cb.ResolveSeriesConflict(original.Id,keepLocal,shown.RemoteObject,shown);
            Check(result.Status=="resolved","explicit queued occurrence choice rejected: "+result.Status);
            SettleChoicePair(ca,cb);
            var winner=ChoiceCloudLatest(a.ReadSyncBinding(),"reminder_occurrences",original.Id);
            var chosen=ReminderSlotAction.Decode(winner);
            Check(chosen!=null&&winner.Counter>Math.Max(tombstone.Counter,cloud.Counter)&&chosen.HasOrigin,
                "queued occurrence decision did not publish a newer causal action");
            foreach(var database in new[]{a,b})
            {
                var final=Read(database);
                Check(final.Reminders.Single(r=>r.Id=="item-0").Repeat=="daily","queued occurrence decision changed the series");
                if(keepLocal) Check(chosen.State=="skipped"&&!final.Reminders.Any(r=>r.Id==original.Id&&(!ReminderStore.IsTaskClosed(r)||r.PendingAlert||r.Active)),
                    "confirmed local occurrence deletion rearmed an old firing");
                else Check(chosen.State=="snoozed"&&chosen.Effective==ReminderStore.ToValue(first.AddMinutes(41))&&final.Reminders.Count(r=>r.Id==original.Id&&!ReminderStore.IsTaskClosed(r)&&r.DueLocal==chosen.Effective)==1,
                    "selected verified cloud occurrence not preserved");
            }
            cb.ResolveSeriesConflict(original.Id,keepLocal,shown.RemoteObject,shown);SettleChoicePair(ca,cb);
            Console.WriteLine("PASS verified queued occurrence deletion {0}: causal choice, original state preserved or closed, no duplicate",label);
        }
    }

    private static void ExplicitConcurrentSuccessorChoices()
    {
        foreach(bool same in new[]{true,false})
        {
            string label=same?"same":"different";root=new Cloud{Child=new Cloud()};
            var a=Join("successor-a-"+label,true);var b=Join("successor-b-"+label,false);var c=Join("successor-c-"+label,false);
            var ca=new ReminderSyncClient(a,root);var cb=new ReminderSyncClient(b,root);var cc=new ReminderSyncClient(c,root);
            ca.Synchronize();cb.Synchronize();cc.Synchronize();
            string id="item-0",firstTitle="Synthetic recovered title",otherTitle=same?firstTitle:"Synthetic different recovery";
            var doc=Read(b);doc.Reminders.Single(r=>r.Id==id).Title=firstTitle;b.Save(doc);
            doc=Read(c);doc.Reminders.Single(r=>r.Id==id).Title=otherTitle;c.Save(doc);
            doc=Read(a);doc.Reminders.RemoveAll(r=>r.Id==id);a.Save(doc);ca.Synchronize();
            Check(cb.Synchronize().ConflictCount>0&&cc.Synchronize().ConflictCount>0,"both independent restorers must have a verified deletion dispute");
            // C may have published a new immutable head while reporting its
            // dispute. B must refresh the displayed inventory before applying
            // an exact user choice; the older dialog is correctly stale.
            var stale=b.ReadSyncConflicts().Single(r=>r.RecordId==id);
            Check(cb.ResolveSeriesConflict(id,true,stale.RemoteObject,stale).Status!="resolved","stale reviewed inventory silently applied");
            Check(cb.Synchronize().ConflictCount>0,"first restorer lost its verified deletion dispute");
            var first=b.ReadSyncConflicts().Single(r=>r.RecordId==id);
            Check(cb.ResolveSeriesConflict(id,true,first.RemoteObject,first).Status=="resolved","first restore failed");
            ca.Synchronize();cb.Synchronize();cc.Synchronize();
            string successor=ChoiceHashId("restore-","reminder-conflict-restore-v1\n"+id);
            var visible=Read(c);
            Check(visible.Reminders.Count(r=>r.Id==successor&&r.Title==firstTitle)==1&&
                visible.Reminders.Count(r=>r.Id==id&&r.Title==otherTitle)==1,"second restorer lost either actual variant before review");
            var second=c.ReadSyncConflicts().Single(r=>r.RecordId==id);
            var result=cc.ResolveSeriesConflict(id,true,second.RemoteObject,second);
            if(same)
            {
                Check(result.Status=="resolved","identical deterministic successor trapped a redundant restore");
                SettleChoicePair(ca,cb);SettleChoicePair(cb,cc);
                foreach(var database in new[]{a,b,c})
                    Check(Read(database).Reminders.Count(r=>r.Id==successor&&r.Title==firstTitle)==1&&
                        !Read(database).Reminders.Any(r=>r.Id==id||r.ParentId==id),"same successor cloned or original resurrected");
            }
            else
            {
                // Different selected versions must enter review, not rewrite a newer known successor or create another ID.
                // The rejected/redirected choice must remain represented by actual local content or a successor conflict.
                var persisted=Read(c);var conflicts=c.ReadSyncConflicts();
                var rootEnvelope=ChoiceCloudLatest(c.ReadSyncBinding(),"reminders",successor);
                Check(rootEnvelope!=null&&ReminderSyncPayload.DecodeSeries(rootEnvelope).Title==firstTitle&&
                    persisted.Reminders.Count(r=>r.Id==successor)<=1&&
                    !persisted.Reminders.Any(r=>r.Id!=successor&&r.Id!=id&&r.Id.StartsWith("restore-",StringComparison.Ordinal))&&
                    (persisted.Reminders.Any(r=>(r.Id==id||r.Id==successor)&&r.Title==otherTitle)||conflicts.Any(r=>r.RecordId==successor&&
                        (r.SeriesLocalPayload??"").Contains(otherTitle))),
                    "different deterministic successor silently overwritten, cloned or alternative lost");
                Check(result.Status!="resolved"||conflicts.Any(r=>r.RecordId==successor||r.RecordId==id),"different successor reported success without an actual remaining decision");
            }
            Console.WriteLine("PASS independent deterministic successor {0}: identical choice deduplicates, different choice stays protected",label);
        }
    }

    private static void AndroidManualPeer()
    {
        string[,] fixtures=new string[,]{
            { @"restore-slot-cloud", @"ph2-c1a974bd41f730c912cf8b0ffa9db7f80e0b646abcdc55ed0d9b7ea2f4d155d3-1-eae2226d643a5b31c8c6e63ccf0ae0f87b55e1802068b78b6080c0b2e9a61209.json", @"{""v"":2,""space"":""11111111-1111-4111-8111-111111111111"",""writer"":""18f84ab6-a0a2-4b35-9584-ef5a5cdcf393"",""seq"":1,""records"":[{""collection"":""reminders"",""recordId"":""book"",""deviceId"":""18f84ab6-a0a2-4b35-9584-ef5a5cdcf393"",""counter"":1,""schemaVersion"":1,""payload"":""{\""id\"":\""book\"",\""title\"":\""Книга\"",\""dueLocal\"":\""2026-12-27T07:08:00\"",\""repeat\"":\""once\"",\""active\"":true,\""repeatDay\"":null,\""repeatMonth\"":null,\""hourInterval\"":null,\""fieldRevisions\"":\""1:MThmODRhYjYtYTBhMi00YjM1LTk1ODQtZWY1YTVjZGNmMzkz;1:MThmODRhYjYtYTBhMi00YjM1LTk1ODQtZWY1YTVjZGNmMzkz;1:MThmODRhYjYtYTBhMi00YjM1LTk1ODQtZWY1YTVjZGNmMzkz\""}""},{""collection"":""reminder_occurrences"",""recordId"":""occ-4c4ddedb29efffc50cd4722c78688a38fb071e9a118da345091547d9093a1a1e"",""deviceId"":""18f84ab6-a0a2-4b35-9584-ef5a5cdcf393"",""counter"":101,""schemaVersion"":1,""payload"":""{\""id\"":\""occ-4c4ddedb29efffc50cd4722c78688a38fb071e9a118da345091547d9093a1a1e\"",\""seriesId\"":\""book\"",\""originalSlot\"":\""2026-12-24T07:08:00\"",\""state\"":\""skipped\"",\""effectiveLocal\"":null,\""baseCounter\"":\""100\"",\""baseDevice\"":\""peer\"",\""changedLocal\"":\""2026-12-25T07:08:00\""}""},{""collection"":""reminders"",""recordId"":""restore-slot-0563e6765c266a3bdb27dbea47dc137168a54a49b0233b2f1212b751fac31338"",""deviceId"":""18f84ab6-a0a2-4b35-9584-ef5a5cdcf393"",""counter"":102,""schemaVersion"":1,""payload"":""{\""id\"":\""restore-slot-0563e6765c266a3bdb27dbea47dc137168a54a49b0233b2f1212b751fac31338\"",\""title\"":\""Книга\"",\""dueLocal\"":\""2026-12-25T06:58:00\"",\""repeat\"":\""once\"",\""active\"":true,\""repeatDay\"":null,\""repeatMonth\"":null,\""hourInterval\"":null,\""fieldRevisions\"":\""102:MThmODRhYjYtYTBhMi00YjM1LTk1ODQtZWY1YTVjZGNmMzkz;102:MThmODRhYjYtYTBhMi00YjM1LTk1ODQtZWY1YTVjZGNmMzkz;102:MThmODRhYjYtYTBhMi00YjM1LTk1ODQtZWY1YTVjZGNmMzkz\""}""},{""collection"":""reminder_occurrences"",""recordId"":""occ-c5a5d7b48c61d2e33f885dc486065c79488d98f9aa4958266a244812653d38ea"",""deviceId"":""18f84ab6-a0a2-4b35-9584-ef5a5cdcf393"",""counter"":103,""schemaVersion"":1,""payload"":""{\""id\"":\""occ-c5a5d7b48c61d2e33f885dc486065c79488d98f9aa4958266a244812653d38ea\"",\""seriesId\"":\""restore-slot-0563e6765c266a3bdb27dbea47dc137168a54a49b0233b2f1212b751fac31338\"",\""originalSlot\"":\""2026-12-25T06:58:00\"",\""state\"":\""snoozed\"",\""effectiveLocal\"":\""2026-12-25T06:58:00\""}""}],""seen"":[{""device"":""18f84ab6-a0a2-4b35-9584-ef5a5cdcf393"",""counter"":103}]}" },
            { @"restore-slot-local", @"ph2-bb567298c789fefc88679e88d3cdcf3fe798ccb4d851d8bfc2d7ee410e14937b-1-2e5f06d373dd3e096d36688718f5eb14e48ab733f7b9d09fafab35945e4fa488.json", @"{""v"":2,""space"":""11111111-1111-4111-8111-111111111111"",""writer"":""3c88695d-867f-4bb6-b10f-872b912c7853"",""seq"":1,""records"":[{""collection"":""reminders"",""recordId"":""book"",""deviceId"":""3c88695d-867f-4bb6-b10f-872b912c7853"",""counter"":1,""schemaVersion"":1,""payload"":""{\""id\"":\""book\"",\""title\"":\""Книга\"",\""dueLocal\"":\""2026-12-27T07:07:00\"",\""repeat\"":\""once\"",\""active\"":true,\""repeatDay\"":null,\""repeatMonth\"":null,\""hourInterval\"":null,\""fieldRevisions\"":\""1:M2M4ODY5NWQtODY3Zi00YmI2LWIxMGYtODcyYjkxMmM3ODUz;1:M2M4ODY5NWQtODY3Zi00YmI2LWIxMGYtODcyYjkxMmM3ODUz;1:M2M4ODY5NWQtODY3Zi00YmI2LWIxMGYtODcyYjkxMmM3ODUz\""}""},{""collection"":""reminder_occurrences"",""recordId"":""occ-e26919af66164c318dda5293e18d0222048e47b632df58c373d3dfc1ab72197c"",""deviceId"":""3c88695d-867f-4bb6-b10f-872b912c7853"",""counter"":101,""schemaVersion"":1,""payload"":""{\""id\"":\""occ-e26919af66164c318dda5293e18d0222048e47b632df58c373d3dfc1ab72197c\"",\""seriesId\"":\""book\"",\""originalSlot\"":\""2026-12-24T07:07:00\"",\""state\"":\""skipped\"",\""effectiveLocal\"":null,\""baseCounter\"":\""100\"",\""baseDevice\"":\""peer\"",\""changedLocal\"":\""2026-12-25T07:08:00\""}""},{""collection"":""reminders"",""recordId"":""restore-slot-1c70e0f26f68b3a4945ae09f1dcb6b44ee728a467d093cfce575659dcce690c5"",""deviceId"":""3c88695d-867f-4bb6-b10f-872b912c7853"",""counter"":102,""schemaVersion"":1,""payload"":""{\""id\"":\""restore-slot-1c70e0f26f68b3a4945ae09f1dcb6b44ee728a467d093cfce575659dcce690c5\"",\""title\"":\""Книга\"",\""dueLocal\"":\""2026-12-25T06:47:00\"",\""repeat\"":\""once\"",\""active\"":true,\""repeatDay\"":null,\""repeatMonth\"":null,\""hourInterval\"":null,\""fieldRevisions\"":\""102:M2M4ODY5NWQtODY3Zi00YmI2LWIxMGYtODcyYjkxMmM3ODUz;102:M2M4ODY5NWQtODY3Zi00YmI2LWIxMGYtODcyYjkxMmM3ODUz;102:M2M4ODY5NWQtODY3Zi00YmI2LWIxMGYtODcyYjkxMmM3ODUz\""}""},{""collection"":""reminder_occurrences"",""recordId"":""occ-735509ad272e07c3360b9b0ee3250a9fb99484e776ce02241ddedff67e99e43c"",""deviceId"":""3c88695d-867f-4bb6-b10f-872b912c7853"",""counter"":103,""schemaVersion"":1,""payload"":""{\""id\"":\""occ-735509ad272e07c3360b9b0ee3250a9fb99484e776ce02241ddedff67e99e43c\"",\""seriesId\"":\""restore-slot-1c70e0f26f68b3a4945ae09f1dcb6b44ee728a467d093cfce575659dcce690c5\"",\""originalSlot\"":\""2026-12-25T06:47:00\"",\""state\"":\""moved\"",\""effectiveLocal\"":\""2026-12-25T06:47:00\""}""}],""seen"":[{""device"":""3c88695d-867f-4bb6-b10f-872b912c7853"",""counter"":103}]}" },
            { @"restore-root", @"ph2-3f4023e36690f81fe3dc8d5f95c38f72a3a6edd145d61cc73df81fb88efe322b-1-5923a3b71c46d166b52cbe13ee38aa210a60d2b7335c5cf98a26227b7dc8aff0.json", @"{""v"":2,""space"":""11111111-1111-4111-8111-111111111111"",""writer"":""433f52fa-4ea6-4ccd-b250-d6d0a6a2990a"",""seq"":1,""records"":[{""collection"":""reminder_occurrences"",""recordId"":""occ-314cd43e03d4b2f1b3c28b22e2fe7771005d839f9655caa86e2aeca9273a2cc7"",""deviceId"":""433f52fa-4ea6-4ccd-b250-d6d0a6a2990a"",""counter"":2,""schemaVersion"":1,""payload"":""{\""id\"":\""occ-314cd43e03d4b2f1b3c28b22e2fe7771005d839f9655caa86e2aeca9273a2cc7\"",\""seriesId\"":\""book\"",\""originalSlot\"":\""2026-12-14T08:00:00\"",\""state\"":\""completed\"",\""effectiveLocal\"":\""2026-12-14T08:05:00\""}""},{""collection"":""reminders"",""recordId"":""book"",""deviceId"":""8499bb14-c0e9-48bf-b9f7-f9f61999aaa1"",""counter"":2,""schemaVersion"":1,""payload"":null},{""collection"":""reminders"",""recordId"":""restore-7c242f5a02aed22ba3a2c8e156e05bc22f87189993accfffc12f648d334babe2"",""deviceId"":""433f52fa-4ea6-4ccd-b250-d6d0a6a2990a"",""counter"":3,""schemaVersion"":1,""payload"":""{\""id\"":\""restore-7c242f5a02aed22ba3a2c8e156e05bc22f87189993accfffc12f648d334babe2\"",\""title\"":\""Книга\"",\""dueLocal\"":\""2026-12-13T08:00:00\"",\""repeat\"":\""daily\"",\""active\"":true,\""repeatDay\"":null,\""repeatMonth\"":null,\""hourInterval\"":null,\""fieldRevisions\"":\""3:NDMzZjUyZmEtNGVhNi00Y2NkLWIyNTAtZDZkMGE2YTI5OTBh;3:NDMzZjUyZmEtNGVhNi00Y2NkLWIyNTAtZDZkMGE2YTI5OTBh;3:NDMzZjUyZmEtNGVhNi00Y2NkLWIyNTAtZDZkMGE2YTI5OTBh\""}""},{""collection"":""reminder_occurrences"",""recordId"":""occ-13808cc1baa16f49370d18659008208dbb9fcfb29995bafca3a2698d81d35151"",""deviceId"":""433f52fa-4ea6-4ccd-b250-d6d0a6a2990a"",""counter"":4,""schemaVersion"":1,""payload"":""{\""id\"":\""occ-13808cc1baa16f49370d18659008208dbb9fcfb29995bafca3a2698d81d35151\"",\""seriesId\"":\""restore-7c242f5a02aed22ba3a2c8e156e05bc22f87189993accfffc12f648d334babe2\"",\""originalSlot\"":\""2026-12-14T08:00:00\"",\""state\"":\""completed\"",\""effectiveLocal\"":\""2026-12-14T08:05:00\""}""}],""seen"":[{""device"":""433f52fa-4ea6-4ccd-b250-d6d0a6a2990a"",""counter"":4},{""device"":""8499bb14-c0e9-48bf-b9f7-f9f61999aaa1"",""counter"":2}]}" },
            { @"windows-compact-detached", @"ph2-5c686e552a26025e22e7ce36c7d5ea8364e3c646f008827b3cef2fc411447197-2-0889016a6e9c9cbe7fd03965e258e6b251daa7979ed2383b5936635c237f050c.json", @"{""records"":[{""collection"":""reminders"",""counter"":1,""deviceId"":""05acbd8e-fab2-4401-8bcd-6f65bfbfcea4"",""payload"":""{\""active\"":true,\""dueLocal\"":\""2035-02-08T10:00:00\"",\""fieldRevisions\"":\""1:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;1:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;1:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0\"",\""hourInterval\"":null,\""id\"":\""item-0\"",\""quietEndHour\"":null,\""quietStartHour\"":null,\""repeat\"":\""daily\"",\""repeatDay\"":null,\""repeatMonth\"":null,\""repeatWeekdays\"":null,\""title\"":\""Test 0\""}"",""recordId"":""item-0"",""schemaVersion"":1},{""collection"":""reminders"",""counter"":2,""deviceId"":""05acbd8e-fab2-4401-8bcd-6f65bfbfcea4"",""payload"":""{\""active\"":true,\""dueLocal\"":\""2035-02-08T10:00:00\"",\""fieldRevisions\"":\""2:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;2:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;2:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0\"",\""hourInterval\"":null,\""id\"":\""item-1\"",\""quietEndHour\"":null,\""quietStartHour\"":null,\""repeat\"":\""daily\"",\""repeatDay\"":null,\""repeatMonth\"":null,\""repeatWeekdays\"":null,\""title\"":\""Test 1\""}"",""recordId"":""item-1"",""schemaVersion"":1},{""collection"":""reminders"",""counter"":3,""deviceId"":""05acbd8e-fab2-4401-8bcd-6f65bfbfcea4"",""payload"":""{\""active\"":true,\""dueLocal\"":\""2035-02-08T10:00:00\"",\""fieldRevisions\"":\""3:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;3:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;3:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0\"",\""hourInterval\"":null,\""id\"":\""item-2\"",\""quietEndHour\"":null,\""quietStartHour\"":null,\""repeat\"":\""daily\"",\""repeatDay\"":null,\""repeatMonth\"":null,\""repeatWeekdays\"":null,\""title\"":\""Test 2\""}"",""recordId"":""item-2"",""schemaVersion"":1},{""collection"":""reminders"",""counter"":4,""deviceId"":""05acbd8e-fab2-4401-8bcd-6f65bfbfcea4"",""payload"":""{\""active\"":true,\""dueLocal\"":\""2035-02-08T10:00:00\"",\""fieldRevisions\"":\""4:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;4:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;4:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0\"",\""hourInterval\"":null,\""id\"":\""item-3\"",\""quietEndHour\"":null,\""quietStartHour\"":null,\""repeat\"":\""daily\"",\""repeatDay\"":null,\""repeatMonth\"":null,\""repeatWeekdays\"":null,\""title\"":\""Test 3\""}"",""recordId"":""item-3"",""schemaVersion"":1},{""collection"":""reminder_occurrences"",""counter"":5,""deviceId"":""05acbd8e-fab2-4401-8bcd-6f65bfbfcea4"",""payload"":""{\""id\"":\""occ-1fe50edc2ef0a56d9ff80765424ff24598405bdd44d07b6a513cfdeeb46c36b8\"",\""seriesId\"":\""item-0\"",\""originalSlot\"":\""2035-02-08T10:00:00\"",\""state\"":\""snoozed\"",\""effectiveLocal\"":\""2035-02-08T10:45:00\"",\""changedLocal\"":\""2026-12-25T07:04:40\""}"",""recordId"":""occ-1fe50edc2ef0a56d9ff80765424ff24598405bdd44d07b6a513cfdeeb46c36b8"",""schemaVersion"":1},{""collection"":""reminders"",""counter"":6,""deviceId"":""48046f58-8a13-4717-ae21-2eea3cc7f64e"",""payload"":""{\""active\"":true,\""dueLocal\"":\""2035-02-11T10:00:00\"",\""fieldRevisions\"":\""1:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0;6:NDgwNDZmNTgtOGExMy00NzE3LWFlMjEtMmVlYTNjYzdmNjRl;1:MDVhY2JkOGUtZmFiMi00NDAxLThiY2QtNmY2NWJmYmZjZWE0\"",\""hourInterval\"":null,\""id\"":\""item-0\"",\""quietEndHour\"":null,\""quietStartHour\"":null,\""repeat\"":\""weekly\"",\""repeatDay\"":null,\""repeatMonth\"":null,\""repeatWeekdays\"":null,\""title\"":\""Test 0\""}"",""recordId"":""item-0"",""schemaVersion"":1},{""collection"":""reminders"",""counter"":7,""deviceId"":""48046f58-8a13-4717-ae21-2eea3cc7f64e"",""payload"":""{\""active\"":true,\""dueLocal\"":\""2035-02-08T10:45:00\"",\""fieldRevisions\"":\""7:NDgwNDZmNTgtOGExMy00NzE3LWFlMjEtMmVlYTNjYzdmNjRl;7:NDgwNDZmNTgtOGExMy00NzE3LWFlMjEtMmVlYTNjYzdmNjRl;7:NDgwNDZmNTgtOGExMy00NzE3LWFlMjEtMmVlYTNjYzdmNjRl\"",\""hourInterval\"":null,\""id\"":\""restore-slot-03a0c1b8fe0a4b320611f54abfe88746282ec24b324cb078a31739505d1a2c45\"",\""quietEndHour\"":null,\""quietStartHour\"":null,\""repeat\"":\""once\"",\""repeatDay\"":null,\""repeatMonth\"":null,\""repeatWeekdays\"":null,\""title\"":\""Test 0\""}"",""recordId"":""restore-slot-03a0c1b8fe0a4b320611f54abfe88746282ec24b324cb078a31739505d1a2c45"",""schemaVersion"":1},{""collection"":""reminder_occurrences"",""counter"":8,""deviceId"":""48046f58-8a13-4717-ae21-2eea3cc7f64e"",""payload"":""{\""id\"":\""occ-5c58cfd22af909189c17784604b3edbf43ec503a651b3121ccef1de8d8499005\"",\""seriesId\"":\""restore-slot-03a0c1b8fe0a4b320611f54abfe88746282ec24b324cb078a31739505d1a2c45\"",\""originalSlot\"":\""2035-02-08T10:45:00\"",\""state\"":\""snoozed\"",\""effectiveLocal\"":\""2035-02-08T10:45:00\"",\""changedLocal\"":\""2026-12-25T07:04:40\""}"",""recordId"":""occ-5c58cfd22af909189c17784604b3edbf43ec503a651b3121ccef1de8d8499005"",""schemaVersion"":1},{""collection"":""reminder_occurrences"",""counter"":9,""deviceId"":""48046f58-8a13-4717-ae21-2eea3cc7f64e"",""payload"":""{\""id\"":\""occ-1fe50edc2ef0a56d9ff80765424ff24598405bdd44d07b6a513cfdeeb46c36b8\"",\""seriesId\"":\""item-0\"",\""originalSlot\"":\""2035-02-08T10:00:00\"",\""state\"":\""skipped\"",\""effectiveLocal\"":null,\""baseCounter\"":\""5\"",\""baseDevice\"":\""05acbd8e-fab2-4401-8bcd-6f65bfbfcea4\"",\""changedLocal\"":\""2026-12-25T07:04:40\""}"",""recordId"":""occ-1fe50edc2ef0a56d9ff80765424ff24598405bdd44d07b6a513cfdeeb46c36b8"",""schemaVersion"":1}],""seen"":[{""counter"":5,""device"":""05acbd8e-fab2-4401-8bcd-6f65bfbfcea4""},{""counter"":9,""device"":""48046f58-8a13-4717-ae21-2eea3cc7f64e""}],""seq"":2,""space"":""9dc4b619-ac74-4321-a9de-8af6938ed216"",""v"":2,""writer"":""48046f58-8a13-4717-ae21-2eea3cc7f64e""}" }
        };
        for(int i=0;i<fixtures.GetLength(0);i++)
        {
            string label=fixtures[i,0],name=fixtures[i,1],raw=fixtures[i,2],space=label.StartsWith("windows-",StringComparison.Ordinal)?"9dc4b619-ac74-4321-a9de-8af6938ed216":"11111111-1111-4111-8111-111111111111";
            var source=ReminderSnapshotV2.Decode(space,name,raw);
            var restored=source.Records.Single(r=>r.Collection=="reminders"&&r.RecordId.StartsWith("restore-",StringComparison.Ordinal));
            var wire=ReminderSyncPayload.DecodeSeries(restored);
            foreach(string variant in label=="restore-root"?new[]{"exact"}:new[]{"exact","missing","wrong"})
            {
                root=new Cloud{Child=new Cloud()};
                root.Files[ReminderSyncSpace.ObjectName]=new ReminderSyncSpace{SpaceId=space}.Encode();
                if(variant!="exact"||label.StartsWith("windows-",StringComparison.Ordinal))
                {
                    var records=source.Records.ToList();
                    if(label.StartsWith("windows-",StringComparison.Ordinal))
                    {
                        var oldTerminal=records.Single(r=>r.Collection=="reminder_occurrences"&&ReminderSlotAction.Decode(r).Series=="item-0"&&ReminderSlotAction.Decode(r).State=="skipped");
                        records.RemoveAll(r=>r.RecordId==oldTerminal.RecordId&&!r.SameEnvelope(oldTerminal));
                    }
                    if(variant=="missing")records.RemoveAll(r=>r.RecordId==restored.RecordId||(r.Collection=="reminder_occurrences"&&ReminderSlotAction.Decode(r).Series==restored.RecordId));
                    if(variant=="wrong")
                    {
                        var successorAction=records.Single(r=>r.Collection=="reminder_occurrences"&&ReminderSlotAction.Decode(r).Series==restored.RecordId);
                        records.Remove(successorAction);
                        records.Add(new ReminderSyncEnvelope{Collection=successorAction.Collection,RecordId=successorAction.RecordId,
                            DeviceId=successorAction.DeviceId,Counter=successorAction.Counter+50,SchemaVersion=successorAction.SchemaVersion,Payload=successorAction.Payload});
                    }
                    var incomplete=ReminderSnapshotV2.Create(space,source.Writer,source.Sequence,records);
                    var body=incomplete.Encode();root.Child.Files[incomplete.Name(body)]=body;
                }
                else root.Child.Files[name]=raw;
                string testId="android-manual-"+label+"-"+variant;
                var db=Join(testId,false);var sync=new ReminderSyncClient(db,root);
                ReminderSyncPassResult pass=null;
                for(int j=0;j<4;j++)pass=sync.Synchronize();
                if(variant!="exact")
                {
                    Check(pass.SkippedOccurrences>0,"missing/non-causal detached choice proof suppressed unmatched historical action");
                    continue;
                }
                Check(pass.PendingCount==0&&pass.ConflictCount==0&&pass.SkippedOccurrences==0,
                    "native Android manual choice not settled "+label+" pending "+pass.PendingCount+" conflicts "+pass.ConflictCount+" skipped "+pass.SkippedOccurrences);
                var doc=Read(db);
                var item=doc.Reminders.Single(r=>r.Id==restored.RecordId);
                Check(item.Title==wire.Title&&doc.Reminders.Count(r=>r.Id==restored.RecordId)==1,"native Android restored root lost or duplicated");
                var oldId=label.StartsWith("windows-",StringComparison.Ordinal)?"item-0":"book";
                var old=ReminderFieldMerge.Latest(source.Records.Where(r=>r.Collection=="reminders"&&r.RecordId==oldId));
                if(old.Payload==null) Check(!doc.Reminders.Any(r=>r.Id==oldId||r.ParentId==oldId),"native Android old deleted root resurrected");
                else
                {
                    Check(doc.Reminders.Count(r=>r.Id==oldId)==1&&!ReminderStore.IsTaskClosed(item)&&item.DueLocal==wire.DueLocal,
                        "native Android detached open task was lost or reclosed");
                    DateTime due;
                    if(ReminderStore.TryParse(item.DueLocal,out due)&&due<=DateTime.Now)
                        Check(!item.PendingAlert&&item.OnceDeliveryConsumed==true,"native Android detached overdue action replayed notification");
                }
                Console.WriteLine("PASS actual native Android explicit choice "+label+" and replay");
            }
        }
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
        HistoricalQueueReconciliation();
        DeletedTerminalQueueReconciliation();
        TerminalHistoryProof();
        TerminalCompactionCoverage();
        TerminalHistorySynchronization();
        MultiRivalTerminalWitness();
        HistoricalCloudClosures();
        ClosedRootReplan();
        RecurringToOnceCloud();
        ExplicitSeriesChoices();
        ExplicitOccurrenceChoices();
        ExplicitCloudDeletionChoices();
        ExplicitQueuedDeletionChoices();
        ExplicitQueuedOccurrenceChoices();
        ExplicitConcurrentSuccessorChoices();
        AndroidManualPeer();
        WeekdayAnchorHistoricalAgreement();
        SingleHistoricalNativePair("confirm-local",Path.Combine(dir,"single-confirmation-output"));
    }
}
