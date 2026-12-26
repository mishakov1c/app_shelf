using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Text;
using AppShelf;
internal static class InboxGoldenProbe
{
    private sealed class Cloud : IReminderSnapshotFolder, IReminderInventoryStore
    {
        internal readonly Dictionary<string,string> Files = new Dictionary<string,string>(StringComparer.Ordinal);
        internal readonly List<string> Creates = new List<string>(), Retired = new List<string>();
        internal Cloud Child;
        internal bool BlockCreate, DelayListAfterCreate;
        internal IList<string> DelayedNames;
        private readonly string scope=Guid.NewGuid().ToString("D");
        public string CacheScope {get{return scope;}}
        public string Validator(string name){return null;}
        public string ReadHistory(string name){return Read(name);}
        public IList<string> ListNames(){return DelayedNames??Files.Keys.ToList();}
        public IList<string> ListIfPresent(){return ListNames();}
        public IReminderSnapshotFolder SnapshotFolder(){return Child;}
        public void EnsureFolder(){}
        public string Read(string name){string x;if(!Files.TryGetValue(name,out x))throw new IOException("missing");return x;}
        public void CreateIfAbsent(string name,string body){
            Creates.Add(name); if(BlockCreate)throw new IOException("synthetic interruption");
            string previous;if(Files.TryGetValue(name,out previous)&&previous!=body)throw new IOException("collision");
            if(DelayListAfterCreate&&!Files.ContainsKey(name)){DelayedNames=Files.Keys.ToList();DelayListAfterCreate=false;}
            Files[name]=body;
        }
        public void Retire(string name){Retired.Add(name);Files.Remove(name);}
    }
    private static readonly JavaScriptSerializer JSON=new JavaScriptSerializer{MaxJsonLength=16*1024*1024};
    private static Dictionary<string,object> Obj(object v){return (Dictionary<string,object>)v;}
    private static string S(Dictionary<string,object> x,string k){return (string)x[k];}
    private static void Check(bool v,string why){if(!v)throw new Exception(why);}
    private static ReminderSyncEnvelope Envelope(object value) {
        var e=Obj(value);
        return new ReminderSyncEnvelope{Collection=S(e,"collection"),RecordId=S(e,"recordId"),DeviceId=S(e,"deviceId"),
            Counter=Convert.ToInt64(e["counter"]),SchemaVersion=Convert.ToInt32(e["schemaVersion"]),Payload=S(e,"payload")};
    }
    private static bool Rejected(Action x) {
        try{x();return false;}
        catch(InvalidDataException){return true;}
        catch(IOException){return true;}
        catch(ArgumentException){return true;}
        catch(InvalidOperationException){return true;}
        catch(System.Runtime.Serialization.SerializationException){return true;}
        catch(TargetInvocationException e){
            return e.InnerException is InvalidDataException || e.InnerException is IOException || e.InnerException is ArgumentException || e.InnerException is InvalidOperationException;
        }
    }
    private static void Golden(string directory) {
        var manifest=Obj(JSON.DeserializeObject(File.ReadAllText(Path.Combine(directory,"manifest.json"),new UTF8Encoding(false,true))));
        string space=S(manifest,"space");
        var snapshots=Obj(manifest["snapshots"]);
        int count=0;
        foreach(var kv in snapshots) {
            var name=(string)kv.Value; var raw=File.ReadAllText(Path.Combine(directory,name),new UTF8Encoding(false,true));
            var snap=ReminderSnapshotV2.Decode(space,name,raw); Check(snap!=null && snap.Name(raw)==name,"decode "+kv.Key);
            var reencoded=ReminderSnapshotV2.Decode(space,snap.Name(snap.Encode()),snap.Encode());
            Check(snap.Records.Count==reencoded.Records.Count &&
                snap.Records.Zip(reencoded.Records,(a,b)=>a.SameEnvelope(b)).All(v=>v),"raw immutable payload relay "+kv.Key);
            count++;
        }
        Check(count==9,"golden count"); Console.WriteLine("PASS modern decoder 9 mixed v2/v3, exact envelope payload preserved on relay");
        int invalid=0;
        foreach(var kv in Obj(manifest["invalid"])) {
            var bad=Envelope(kv.Value);
            Check(Rejected(()=>ReminderSyncPayload.DecodeSeries(bad)),"accepted invalid "+kv.Key);invalid++;
        }
        Check(invalid==14,"invalid count"); Console.WriteLine("PASS 14 invalid schema2 reject");
        var records=Obj(manifest["records"]);
        bool derived;
        var rename=ReminderFieldMerge.Merge(new[]{Envelope(records["rename"]),Envelope(records["rank"])},out derived);
        var merged=ReminderSyncPayload.DecodeSeries(rename);
        Check(merged.Title=="Позвонить в сервис"&&merged.InboxRank=="-1024"&&derived,"independent title/rank");
        var reordered=ReminderFieldMerge.Merge(new[]{Envelope(records["returned"]),Envelope(records["staleRank"])},out derived);
        var chosen=ReminderSyncPayload.DecodeSeries(reordered);
        Check(chosen.InboxRank=="2048"&&chosen.ScheduleEpoch=="00000000-0000-4000-8000-000000000013","stale rank epoch");
        var final=ReminderFieldMerge.Merge(new[]{Envelope(records["deleted"]),Envelope(records["staleLive"])},out derived);
        Check(final.Payload==null,"tombstone dominates live later counter");
        var v2Delete=Envelope(records["deleted"]); v2Delete.SchemaVersion=2;
        var tombstoneSnapshot=ReminderSnapshotV2.Create(space,v2Delete.DeviceId,1,new List<ReminderSyncEnvelope>{v2Delete});
        Check(Rejected(()=>tombstoneSnapshot.Encode()),"legacy v2 snapshot accepted extended tombstone");
        tombstoneSnapshot.Version=3;
        tombstoneSnapshot.Gate=new ReminderSnapshotV2.InboxGate { Id="00000000-0000-4000-8000-000000000019",
            Phase="active",Leader=v2Delete.DeviceId,Ready=false,Proof=new List<string>() };
        string extendedBody=tombstoneSnapshot.Encode();
        var extendedRead=ReminderSnapshotV2.Decode(space,tombstoneSnapshot.Name(extendedBody),extendedBody);
        Check(extendedRead.Records.Count==1&&extendedRead.Records[0].SchemaVersion==2&&
            extendedRead.Records[0].Payload==null,"active v3 snapshot lost extended tombstone");
        Console.WriteLine("PASS schema2 tombstones only accepted by active v3 snapshot, legacy v2 rejects");
        var oldOcc=ReminderSlotAction.Decode(Envelope(records["oldOccurrence"]));
        Check(oldOcc!=null,"old occurrence decode");
        var exp=Obj(Obj(manifest["mergeExpectations"])["sameSlotNewEpoch"]);
        string slot=S(exp,"originalSlot");
        DateTime at;Check(ReminderStore.TryParse(slot,out at),"slot date");
        var oldRec=ReminderSyncPayload.DecodeSeries(Envelope(records["planned"]));
        var newRec=ReminderSyncPayload.DecodeSeries(Envelope(records["replanned"]));
        Check(ReminderStore.OccurrenceId(new ReminderItem{Id=oldRec.Id,ScheduleEpoch=oldRec.ScheduleEpoch},at)==S(exp,"oldId"),"old epoch hash");
        Check(ReminderStore.OccurrenceId(new ReminderItem{Id=newRec.Id,ScheduleEpoch=newRec.ScheduleEpoch},at)==S(exp,"newId"),"new epoch hash");
        Console.WriteLine("PASS rank/title merge, stale epoch rank, deletion precedence, exact occurrence IDs");
        MethodInfo select=typeof(ReminderSyncClient).GetMethod("SelectHeads",BindingFlags.NonPublic|BindingFlags.Static);
        MethodInfo validate=typeof(ReminderSyncClient).GetMethod("ValidateInboxGate",BindingFlags.NonPublic|BindingFlags.Static);
        Check(select!=null&&validate!=null,"gate API changed");
        int inventory=0;
        foreach(var x in (object[])manifest["inventories"]) {
            var item=Obj(x);string label=S(item,"name"),expected=S(item,"expected");
            var cloud=new Cloud();
            foreach(string name in ((object[])item["files"]).Cast<string>()) cloud.Files[name]=File.ReadAllText(Path.Combine(directory,name),new UTF8Encoding(false,true));
            var names=cloud.ListNames(); var heads=(Dictionary<string,string>)select.Invoke(null,new object[]{names,null});
            ReminderSnapshotV2 gate=null;
            bool blocked=Rejected(()=>{gate=(ReminderSnapshotV2)validate.Invoke(null,new object[]{cloud,space,names,heads,null,true});});
            Check(blocked==expected.StartsWith("block",StringComparison.Ordinal),"inventory "+label+" expected "+expected);
            if(!blocked) Check(expected=="normal-v2"?gate==null:gate!=null&&gate.Gate.Phase==(expected.StartsWith("prepared")?"prepared":"active"),"phase "+label);
            inventory++;
        }
        Check(inventory==10,"inventory count");Console.WriteLine("PASS 10 gate inventory fixtures");
    }
    private static SqliteReminderStore Join(string dir,string label,Cloud root,bool seed) {
        var doc=new ReminderDocument();
        if(seed)doc.Reminders.Add(new ReminderItem{Id="scheduled-existing",Title="Previous",Repeat="once",Active=true,DueLocal="2035-02-08T10:00:00"});
        string path=Path.Combine(dir,label+".sqlite");SqliteReminderStore.Create(path,doc);var db=new SqliteReminderStore(path);
        var sync=new ReminderSyncClient(db,root);
        sync.ConfirmFirstSync(sync.PrepareFirstSync(path+".backup"));sync.Synchronize();return db;
    }
    private static ReminderDocument Read(SqliteReminderStore db){long ignored;return db.ReadSnapshot(out ignored);}
    private static ReminderItem SyntheticSeries(string id,string title,DateTime anchor,string epoch) {
        return new ReminderItem {Id=id,Title=title,Repeat="daily",DueLocal=ReminderStore.ToValue(anchor),
            SyncAnchorLocal=ReminderStore.ToValue(anchor),Kind="scheduled",ScheduleEpoch=epoch,
            Active=true,ExplicitlyActive=true,TaskCompleted=false};
    }
    private static void GuardAmbiguousSeries(string databasePath,SqliteReminderStore local,string id) {
        using(var db=new ReminderSqlConnection(databasePath,1)) {
            db.Exec("BEGIN;");
            var journal=new ReminderSqlSyncJournal(db);
            var previous=journal.Current("reminders",id);
            var old=ReminderSyncPayload.DecodeSeries(previous);
            var candidate=ReminderSyncSeries.Project(new ReminderItem{Id=id,Title=old.Title,Kind="inbox",Repeat="once",
                ScheduleEpoch="00000000-0000-4000-8000-000000000032",InboxRank="2048",Active=false,ExplicitlyActive=true,TaskCompleted=false});
            var next=new ReminderSyncEnvelope{Collection="reminders",RecordId=id,DeviceId=previous.DeviceId,
                Counter=previous.Counter+1,SchemaVersion=2,Payload=candidate.Encode()};
            next.Payload=ReminderFieldMerge.Stamp(next,previous,true);
            var views=new ReminderFieldMerge.Views {VerifiedActiveInboxInventory=true};
            var method=typeof(SqliteReminderStore).GetMethod("CanAdoptExplicitSeriesInbox",BindingFlags.NonPublic|BindingFlags.Static);
            Check(method!=null,"receiver proof missing");
            Func<ReminderDocument,List<ReminderSyncEnvelope>,bool> accepts=(doc,queue)=>(bool)method.Invoke(null,new object[]{doc,journal,previous,next,views,queue});
            var empty=new List<ReminderSyncEnvelope>();
            var clean=Read(local);
            Check(accepts(clean,empty),"confirmed causal exact prior schedule not accepted in predicate fixture");
            var finalRule=ReminderSyncSeries.Project(new ReminderItem{Id=id,Title=old.Title,Kind="scheduled",Repeat="once",
                DueLocal="2035-02-12T09:00:00",ScheduleEpoch="00000000-0000-4000-8000-000000000033",Active=true,ExplicitlyActive=true,TaskCompleted=false});
            var final=new ReminderSyncEnvelope{Collection="reminders",RecordId=id,DeviceId=previous.DeviceId,
                Counter=previous.Counter+2,SchemaVersion=2,Payload=finalRule.Encode()};
            final.Payload=ReminderFieldMerge.Stamp(final,previous,true);
            Check((bool)method.Invoke(null,new object[]{clean,journal,previous,final,views,empty}),
                "causally confirmed fresh one-off after missed intermediate not accepted");
            finalRule.ScheduleEpoch=old.ScheduleEpoch;finalRule.FieldRevisions=null;
            final.Payload=finalRule.Encode();final.Payload=ReminderFieldMerge.Stamp(final,previous,true);
            Check(!(bool)method.Invoke(null,new object[]{clean,journal,previous,final,views,empty}),
                "ordinary same-epoch change accepted by cancellation guard");
            views.VerifiedActiveInboxInventory=false;
            Check(!accepts(clean,empty),"unverified active gate accepted");views.VerifiedActiveInboxInventory=true;
            foreach(string variation in new[]{"root-local","root-restore","child-local","child-restore","child-other-epoch"}) {
                var copy=clean.Stage();int index=copy.Reminders.FindIndex(r=>variation.StartsWith("root")?r.Id==id:r.ParentId==id);
                var row=copy.Reminders[index].Copy();copy.Reminders[index]=row;
                if(variation.EndsWith("-local"))row.SyncLocalOnly=true;
                else if(variation.EndsWith("-restore"))row.AwaitingRestoreCheck=true;
                else row.ScheduleEpoch="00000000-0000-4000-8000-000000000049";
                Check(!accepts(copy,empty),"ambiguity accepted: "+variation);
            }
            Check(!accepts(clean,new List<ReminderSyncEnvelope>{previous}),"pending root edit bypassed verified cancellation protection");
            Console.WriteLine("PASS exact receiver fail-closed local-only/restore, mismatched child epoch, pending root and unverified active gate");
            db.Exec("ROLLBACK;");
        }
    }
    private static void CapturePair(Cloud cloud,string stage) {
        string root=Environment.GetEnvironmentVariable("SERIES_INBOX_PAIR");
        if(String.IsNullOrEmpty(root)||cloud==null) return;
        string folder=Path.Combine(root,stage);Directory.CreateDirectory(folder);
        foreach(var kv in cloud.Files.Concat(cloud.Child.Files)) {
            Check(Path.GetFileName(kv.Key)==kv.Key,"invalid file name");
            File.WriteAllText(Path.Combine(folder,kv.Key),kv.Value,new UTF8Encoding(false));
        }
        Check(File.Exists(Path.Combine(folder,ReminderSyncSpace.ObjectName))&&Directory.GetFiles(folder,"ph2-*.json").Length>0,"pair stage lacks native marker/heads");
        string space=ReminderSyncSpace.Decode(cloud.Files[ReminderSyncSpace.ObjectName]).SpaceId;
        var roots=new HashSet<string>(cloud.Child.Files.Where(kv=>kv.Key.StartsWith("ph2-",StringComparison.Ordinal)).
            SelectMany(kv=>ReminderSnapshotV2.Decode(space,kv.Key,kv.Value).Records).
            Where(row=>row.Collection=="reminders"&&row.Payload!=null).Select(row=>row.RecordId),StringComparer.Ordinal);
        Check(roots.SetEquals(new[]{"series-inbox-pair","series-inbox-control"}),"pair fixture must have exactly two synthetic roots: "+String.Join(",",roots));
        Console.WriteLine("PASS native SQLite snapshot stage "+stage);
    }
    private static void SeriesInboxSimulation(SqliteReminderStore a,SqliteReminderStore b,ReminderSyncClient x,ReminderSyncClient y,string dir,Cloud root) {
        const string id="series-inbox-pair",controlId="series-inbox-control",title="Зарядка";
        const string oldEpoch="00000000-0000-4000-8000-000000000031",
            inboxEpoch="00000000-0000-4000-8000-000000000032",onceEpoch="00000000-0000-4000-8000-000000000033";
        var day=new DateTime(2035,2,8);
        var series=SyntheticSeries(id,title,day.AddHours(10),oldEpoch);
        ReminderItem next;
        var snoozed=MainWindow.DetachFutureSlot(series,day.AddHours(10),"reschedule",day.AddHours(10).AddMinutes(30),out next);
        Check(snoozed!=null&&next!=null,"synthetic inbox series snoozed setup");
        series=next;
        var moved=MainWindow.DetachFutureSlot(series,day.AddDays(1).AddHours(10),"reschedule",day.AddDays(1).AddHours(14),out next);
        Check(moved!=null&&next!=null,"synthetic inbox series moved setup");
        moved.Snoozed=true;moved.MovedByUser=true;series=next;
        Check(ReminderSlotAction.Project(moved,series,day.AddDays(1).AddHours(10)).State=="moved"&&
            ReminderSlotAction.Project(snoozed,series,day.AddHours(10)).State=="snoozed","actual distinct native slot-state fixture");
        var doc=Read(a);doc.Version=2;doc.Reminders.AddRange(new[]{series,snoozed,moved,
            new ReminderItem{Id=controlId,Title=title,Repeat="once",Active=true,ExplicitlyActive=true,
            DueLocal=ReminderStore.ToValue(day.AddDays(20).AddHours(9))}});
        a.Save(doc);x.Synchronize();y.Synchronize();
        var peerBefore=Read(b);Check(peerBefore.Reminders.Count(r=>r.ParentId==id)==2&&
            peerBefore.Reminders.Single(r=>r.Id==moved.Id).MovedByUser&&!peerBefore.Reminders.Single(r=>r.Id==snoozed.Id).MovedByUser,
            "peer did not materialize distinct old moved/snoozed children");
        GuardAmbiguousSeries(Path.Combine(dir,"b.sqlite"),b,id);
        CapturePair(root,"scheduled");
        // B edits an old moved occurrence offline. A sees only its prior
        // confirmed series and replaces the root with fresh Inbox epoch.
        var edited=peerBefore.Reminders.Single(r=>r.Id==moved.Id);
        edited.DueLocal=ReminderStore.ToValue(day.AddDays(1).AddHours(15));
        b.Save(peerBefore);
        Check(b.ReadPendingChanges(Int32.MaxValue).Any(r=>r.Collection=="reminder_occurrences"&&r.RecordId==moved.Id),
            "offline old occurrence action not journalled");
        doc=Read(a);var before=doc.Reminders.Single(r=>r.Id==id);
        doc.Reminders[doc.Reminders.IndexOf(before)]=new ReminderItem{Id=id,Title=title,Kind="inbox",
            ScheduleEpoch=inboxEpoch,InboxRank="2048",Repeat="once",Active=false,ExplicitlyActive=true,TaskCompleted=false};
        doc.Reminders.RemoveAll(r=>r.ParentId==id);
        a.Save(doc);
        Check(a.ReadPendingChanges(Int32.MaxValue).Any(r=>r.Collection=="reminders"&&r.RecordId==id&&r.Payload!=null),
            "root conversion missing from atomic outbox");
        x.Synchronize();y.Synchronize();x.Synchronize();y.Synchronize();
        foreach(var store in new[]{a,b}) {
            var current=Read(store);var inbox=current.Reminders.Single(r=>r.Id==id);
            Console.WriteLine("Series Inbox peer kind={0} repeat={1} epoch={2}; children={3} queued={4} conflicts={5}",inbox.Kind,inbox.Repeat,inbox.ScheduleEpoch,
                current.Reminders.Count(r=>r.ParentId==id),store.ReadPendingChanges(Int32.MaxValue).Count,
                String.Join(",",store.ReadSyncConflicts().Select(r=>r.Kind+":"+r.SeriesId)));
            Check(ReminderStore.IsInbox(inbox)&&inbox.Title==title&&inbox.Repeat=="once"&&inbox.DueLocal==null&&
                !inbox.Active&&!inbox.PendingAlert&&inbox.ScheduleEpoch==inboxEpoch&&!current.Reminders.Any(r=>r.ParentId==id)&&
                current.Reminders.Single(r=>r.Id==controlId).Title==title&&store.ReadPendingChanges(Int32.MaxValue).Count==0,
                "series conversion failed to converge, old child resurrected or same-title control lost");
        }
        CapturePair(root,"converted");
        doc=Read(a);var item=doc.Reminders.Single(r=>r.Id==id);
        var due=ReminderStore.ToValue(day.AddDays(4).AddHours(9));
        doc.Reminders[doc.Reminders.IndexOf(item)]=new ReminderItem{Id=id,Title=title,Kind="scheduled",
            Repeat="once",ScheduleEpoch=onceEpoch,DueLocal=due,SyncAnchorLocal=due,OriginalDueLocal=due,
            Active=true,ExplicitlyActive=true,TaskCompleted=false,OnceDeliveryConsumed=false};
        a.Save(doc);x.Synchronize();y.Synchronize();x.Synchronize();y.Synchronize();
        foreach(var store in new[]{a,b}) {
            var current=Read(store);var once=current.Reminders.Single(r=>r.Id==id);
            Check(!ReminderStore.IsInbox(once)&&once.Repeat=="once"&&once.DueLocal==due&&
                once.ScheduleEpoch==onceEpoch&&!once.PendingAlert&&!current.Reminders.Any(r=>r.ParentId==id)&&
                current.Reminders.Single(r=>r.Id==controlId).Title==title&&store.ReadPendingChanges(Int32.MaxValue).Count==0,
                "schedule back reanimated old epoch or failed to converge");
        }
        CapturePair(root,"rescheduled");
        Console.WriteLine("PASS active-v3 recurring series to Inbox: atomically retired moved/snoozed children, offline old occurrence queue replay, same-title control, schedule back one-off and repeat sync");
    }

    private static void SeriesInboxCausalityProof() {
        string oldEpoch="00000000-0000-4000-8000-000000000031",nextEpoch="00000000-0000-4000-8000-000000000032";
        var oldRule=ReminderSyncSeries.Project(SyntheticSeries("causal-root","Synthetic",new DateTime(2035,2,8,10,0,0),oldEpoch));
        var target=ReminderSyncSeries.Project(new ReminderItem{Id=oldRule.Id,Title=oldRule.Title,Kind="inbox",ScheduleEpoch=nextEpoch,
            InboxRank="1024",Repeat="once",Active=false,ExplicitlyActive=true,TaskCompleted=false});
        var prior=new ReminderSyncEnvelope{Collection="reminders",RecordId=oldRule.Id,DeviceId="old-author",Counter=10,SchemaVersion=2};
        var oldStamp=ReminderFieldMerge.Revision(prior);
        oldRule.FieldRevisions=oldStamp+";"+oldStamp+";"+oldStamp;
        prior.Payload=oldRule.Encode();
        Func<string,long,ReminderSyncEnvelope> make=delegate(string author,long counter) {
            var row=new ReminderSyncEnvelope{Collection="reminders",RecordId=oldRule.Id,DeviceId=author,Counter=counter,SchemaVersion=2};
            var stamp=ReminderFieldMerge.Revision(row);target.RankRevision=stamp;target.FieldRevisions=stamp+";"+stamp+";"+stamp;
            row.Payload=target.Encode();return row;
        };
        var incoming=make("new-author",11);
        var views=new ReminderFieldMerge.Views();
        Check(!views.CausallyReplacesSchedule(prior,incoming),"unobserved cross-author schedule transition accepted");
        views.Observe("new-author",new ReminderSyncEnvelope{Collection="reminders",RecordId="unrelated",DeviceId="old-author",Counter=99,SchemaVersion=2,Payload=prior.Payload});
        Check(!views.CausallyReplacesSchedule(prior,incoming),"unrelated Lamport observation accepted as causal proof");
        views.Observe("new-author",prior);
        views.Observe("z-author",prior);
        Check(!views.CausallyReplacesSchedule(prior,make("z-author",10)),
            "observed equal numeric Lamport counter tie incorrectly accepted");
        Check(views.CausallyReplacesSchedule(prior,incoming)&&
            views.CausallyReplacesSchedule(prior,make("old-author",11))&&
            !views.CausallyReplacesSchedule(prior,make("old-author",9)),"exact same-series schedule proof failed");
        Console.WriteLine("PASS Inbox schedule cancellation requires strictly newer causal same-series schedule stamp");
    }

    private static void MissedIntermediateSimulation(string basePath,bool ordinarySameEpoch,bool legacy=false) {
        string dir=Path.Combine(basePath,"missed-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);ConfigStore.UseDataDirectory(dir);
        var root=new Cloud{Child=new Cloud()};var a=Join(dir,"a",root,false);var b=Join(dir,"b",root,false);
        var x=new ReminderSyncClient(a,root);var y=new ReminderSyncClient(b,root);
        x.Synchronize();y.Synchronize();x.PrepareInboxActivation();y.Synchronize();x.MarkInboxReady();y.MarkInboxReady();
        x.ActivateInbox();y.Synchronize();x.Synchronize();
        const string id="missed-series",inboxEpoch="00000000-0000-4000-8000-000000000052",newEpoch="00000000-0000-4000-8000-000000000053";
        string oldEpoch=legacy?null:"00000000-0000-4000-8000-000000000051";
        var day=new DateTime(2035,2,8);var recurring=SyntheticSeries(id,"Missed Inbox",day.AddHours(10),oldEpoch);
        ReminderItem next;
        var child=MainWindow.DetachFutureSlot(recurring,day.AddDays(1).AddHours(10),"reschedule",day.AddDays(1).AddHours(14),out next);
        Check(child!=null&&next!=null,"missed intermediate test child fixture");
        child.Snoozed=true;child.MovedByUser=true;
        Check(ReminderSlotAction.Project(child,next,day.AddDays(1).AddHours(10)).State=="moved","missed intermediate actual moved state");
        var doc=Read(a);doc.Version=2;doc.Reminders.AddRange(new[]{next,child});a.Save(doc);x.Synchronize();y.Synchronize();
        doc=Read(b);doc.Reminders.Single(r=>r.Id==child.Id).DueLocal=ReminderStore.ToValue(day.AddDays(1).AddHours(15));b.Save(doc);
        Check(b.ReadPendingChanges(Int32.MaxValue).Any(r=>r.RecordId==child.Id),"missed stage old occurrence queued");
        doc=Read(a);var old=doc.Reminders.Single(r=>r.Id==id);
        if(ordinarySameEpoch)
        {
            // Ordinary recurrence edits retain the same generation. They
            // cannot use the explicit Inbox cancellation exemption.
            var ordinary=old.Copy();ordinary.Repeat="once";ordinary.ExcludedSlots=null;
            ordinary.DueLocal=ReminderStore.ToValue(day.AddDays(4).AddHours(9));ordinary.SyncAnchorLocal=ordinary.DueLocal;ordinary.OriginalDueLocal=ordinary.DueLocal;
            doc.Reminders[doc.Reminders.IndexOf(old)]=ordinary;doc.Reminders.RemoveAll(r=>r.ParentId==id);
            a.Save(doc);x.Synchronize();var conflict=y.Synchronize();
            Check(conflict.ConflictCount>0&&b.ReadSyncConflicts().Any(r=>r.SeriesId==id)&&
                Read(b).Reminders.Single(r=>r.Id==id).Repeat=="daily"&&b.ReadPendingChanges(Int32.MaxValue).Any(r=>r.RecordId==child.Id),
                "ordinary same-epoch schedule edit silently retired open old occurrence");
            Console.WriteLine("PASS ordinary same-epoch recurrence edit retains old occurrence conflict protection");
            return;
        }
        doc.Reminders[doc.Reminders.IndexOf(old)]=new ReminderItem{Id=id,Title=old.Title,Kind="inbox",
            ScheduleEpoch=inboxEpoch,InboxRank="1024",Repeat="once",Active=false,ExplicitlyActive=true,TaskCompleted=false};
        doc.Reminders.RemoveAll(r=>r.ParentId==id);a.Save(doc);x.Synchronize();
        var after=Read(a);var inbox=after.Reminders.Single(r=>r.Id==id);string due=ReminderStore.ToValue(day.AddDays(4).AddHours(9));
        after.Reminders[after.Reminders.IndexOf(inbox)]=new ReminderItem{Id=id,Title=inbox.Title,Kind="scheduled",ScheduleEpoch=newEpoch,
            Repeat="once",Active=true,ExplicitlyActive=true,TaskCompleted=false,DueLocal=due,OriginalDueLocal=due,SyncAnchorLocal=due};
        a.Save(after);x.Synchronize();x.Synchronize();
        y.Synchronize();x.Synchronize();y.Synchronize();
        var checkedPeer=Read(b);var once=checkedPeer.Reminders.Single(r=>r.Id==id);
        Console.WriteLine("Missed intermediate peer repeat={0} epoch={1} children={2} queued={3} conflicts={4}",once.Repeat,once.ScheduleEpoch,
            checkedPeer.Reminders.Count(r=>r.ParentId==id),b.ReadPendingChanges(Int32.MaxValue).Count,
            String.Join(",",b.ReadSyncConflicts().Select(r=>r.Kind+":"+r.SeriesId)));
        Check(once.Repeat=="once"&&once.ScheduleEpoch==newEpoch&&once.DueLocal==due&&!once.PendingAlert&&
            !checkedPeer.Reminders.Any(r=>r.ParentId==id)&&b.ReadPendingChanges(Int32.MaxValue).Count==0,
            "missed intermediate Inbox peer did not converge to fresh once");
        Console.WriteLine("PASS peer offline across both type transitions (never saw Inbox head) converged to fresh same-ID one-off; stale old occurrence cancelled; legacy old generation="+legacy);
    }

    private static void CompetingInboxConversion(string basePath) {
        string dir=Path.Combine(basePath,"competing-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);ConfigStore.UseDataDirectory(dir);
        var root=new Cloud{Child=new Cloud()};var a=Join(dir,"a",root,false);var b=Join(dir,"b",root,false);
        var x=new ReminderSyncClient(a,root);var y=new ReminderSyncClient(b,root);
        x.Synchronize();y.Synchronize();x.PrepareInboxActivation();y.Synchronize();x.MarkInboxReady();y.MarkInboxReady();
        x.ActivateInbox();y.Synchronize();x.Synchronize();
        string id="competing-series",oldEpoch="00000000-0000-4000-8000-000000000041",
            newEpoch="00000000-0000-4000-8000-000000000042";
        var doc=Read(a);doc.Version=2;doc.Reminders.Add(SyntheticSeries(id,"Competing",new DateTime(2035,2,8,10,0,0),oldEpoch));
        a.Save(doc);x.Synchronize();y.Synchronize();
        doc=Read(b);var peer=doc.Reminders.Single(r=>r.Id==id);peer.Repeat="weekly";
        b.Save(doc);
        doc=Read(a);var original=doc.Reminders.Single(r=>r.Id==id);
        doc.Reminders[doc.Reminders.IndexOf(original)]=new ReminderItem{Id=id,Title=original.Title,Kind="inbox",ScheduleEpoch=newEpoch,
            InboxRank="1024",Repeat="once",ExplicitlyActive=true,Active=false,TaskCompleted=false};
        a.Save(doc);x.Synchronize();var refused=y.Synchronize();
        Check(refused.ConflictCount>0&&b.ReadSyncConflicts().Any(r=>r.SeriesId==id)&&
            Read(b).Reminders.Single(r=>r.Id==id).Repeat=="weekly"&&b.ReadPendingChanges(Int32.MaxValue).Any(r=>r.RecordId==id),
            "genuine competing root schedule was silently discarded on Inbox conversion");
        Console.WriteLine("PASS genuine competing root schedule vs Inbox is retained as explicit conflict");
    }

    private static void Simulation(string basePath) {
        string dir=Path.Combine(basePath,"sim-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);ConfigStore.UseDataDirectory(dir);
        var root=new Cloud{Child=new Cloud()};
        var a=Join(dir,"a",root,true);var b=Join(dir,"b",root,false);
        var x=new ReminderSyncClient(a,root);var y=new ReminderSyncClient(b,root);
        x.Synchronize(); y.Synchronize();
        Check(!a.CanEditInbox()&&!b.CanEditInbox(),"bound inbox forbidden preactivation");
        x.PrepareInboxActivation();y.Synchronize();
        Check(!a.CanEditInbox()&&!b.CanEditInbox(),"prepared inbox forbidden");
        x.MarkInboxReady();y.MarkInboxReady();x.ActivateInbox();y.Synchronize();x.Synchronize();
        Check(a.CanEditInbox()&&b.CanEditInbox(),"active inbox available");
        string rid="00000000-0000-4000-8000-000000000001", epoch="00000000-0000-4000-8000-000000000011";
        var doc=Read(a);doc.Version=2;doc.Reminders.Add(new ReminderItem{Id=rid,Title="Inbox synthetic",Kind="inbox",DueLocal=null,
            Repeat="once",Active=false,ExplicitlyActive=true,TaskCompleted=false,InboxRank="1024",ScheduleEpoch=epoch});
        a.Save(doc);x.Synchronize();y.Synchronize();
        var remote=Read(b).Reminders.Single(r=>r.Id==rid);
        Check(remote.Kind=="inbox"&&remote.DueLocal==null&&remote.InboxRank=="1024"&&remote.ScheduleEpoch==epoch,"remote inbox data");
        var pending=Read(a);pending.Reminders.Single(r=>r.Id==rid).Title="Stale active listing";a.Save(pending);
        int heldBefore=a.ReadPendingChanges(Int32.MaxValue).Count;
        Check(heldBefore>0,"pending before stale active listing");
        root.Child.Retired.Clear();root.Child.DelayListAfterCreate=true;
        Check(Rejected(()=>x.Synchronize()),"gated exact PUT+GET with stale inventory acknowledged");
        Check(a.ReadPendingChanges(Int32.MaxValue).Count==heldBefore&&root.Child.Retired.Count==0&&
            a.LoadSnapshots(a.ReadSyncBinding()).ContainsKey("target"),"gated stale listing consumed receipt/frozen plan or retired predecessor");
        root.Child.DelayedNames=null;
        x.Synchronize();y.Synchronize();
        Check(a.ReadPendingChanges(Int32.MaxValue).Count==0&&
            Read(b).Reminders.Single(r=>r.Id==rid).Title=="Stale active listing","fresh gated retry did not converge");
        Console.WriteLine("PASS active gated stale listing holds queue and frozen bytes until verified inventory");
        SeriesInboxSimulation(a,b,x,y,dir,null);
        foreach(var label in new[]{"a","b"}) {
            var reopened=new SqliteReminderStore(Path.Combine(dir,label+".sqlite"));
            var rows=Read(reopened).Reminders;
            Check(rows.Single(row=>row.Id=="series-inbox-pair").Repeat=="once"&&!rows.Any(row=>row.ParentId=="series-inbox-pair"),"restart resurrected old series");
        }
        Console.WriteLine("PASS reopened native SQLite peers after conversion and schedule back");
        pending=Read(a);pending.Reminders.Single(r=>r.Id==rid).Title="Queued local rename";a.Save(pending);
        int pendingBefore=a.ReadPendingChanges(Int32.MaxValue).Count;Check(pendingBefore>0,"pending before stale v2");
        string space=ReminderSyncSpace.Decode(root.Files[ReminderSyncSpace.ObjectName]).SpaceId;
        string staleWriter="late-old-device";
        var marker=ReminderSnapshotV2.Create(space,staleWriter,1,new List<ReminderSyncEnvelope>());string raw=marker.Encode();string stale=marker.Name(raw);
        root.Child.Files.Add(stale,raw);root.Child.Creates.Clear();root.Child.Retired.Clear();
        Check(Rejected(()=>x.Synchronize()),"must block on late old client");
        Check(root.Child.Creates.Count==0&&root.Child.Retired.Count==0,"late v2 caused mutation");
        Check(a.ReadPendingChanges(Int32.MaxValue).Count==pendingBefore,"late v2 acked queue");
        Check(Read(a).Reminders.Single(r=>r.Id==rid).Title=="Queued local rename","late v2 changed local state");
        Check(!a.CanEditInbox(),"late v2 must persist blocker");
        Console.WriteLine("PASS actual two-peer gate -> Inbox exchange -> stale v2 blocks before mutation/ack, local queue intact");
    }
    private static void DedicatedPairSimulation(string basePath) {
        string dir=Path.Combine(basePath,"dedicated-pair-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);ConfigStore.UseDataDirectory(dir);
        var root=new Cloud{Child=new Cloud()};var a=Join(dir,"a",root,false);var b=Join(dir,"b",root,false);
        var x=new ReminderSyncClient(a,root);var y=new ReminderSyncClient(b,root);
        x.Synchronize();y.Synchronize();x.PrepareInboxActivation();y.Synchronize();x.MarkInboxReady();y.MarkInboxReady();
        x.ActivateInbox();y.Synchronize();x.Synchronize();
        Check(Read(a).Reminders.Count==0&&Read(b).Reminders.Count==0,"dedicated pair should start empty");
        SeriesInboxSimulation(a,b,x,y,dir,root);
        Check(Read(a).Reminders.Count==2&&Read(b).Reminders.Count==2,"dedicated pair count mismatch");
    }
    private static Cloud LoadStage(string stage) {
        string path=Environment.GetEnvironmentVariable("SERIES_INBOX_PAIR");
        Check(!String.IsNullOrEmpty(path),"pair path required");
        var result=new Cloud{Child=new Cloud()};
        foreach(string file in Directory.GetFiles(Path.Combine(path,stage))) {
            string name=Path.GetFileName(file);
            if(name.StartsWith("ph2-",StringComparison.Ordinal))result.Child.Files[name]=File.ReadAllText(file);
            else if(name==ReminderSyncSpace.ObjectName)result.Files[name]=File.ReadAllText(file);
        }
        Check(result.Files.ContainsKey(ReminderSyncSpace.ObjectName)&&result.Child.Files.Count>0,"native marker/heads absent: "+stage);
        return result;
    }
    private static void ReplaceStage(Cloud cloud,SqliteReminderStore receiver,string stage) {
        var incoming=LoadStage(stage);
        Check(ReminderSyncSpace.Decode(incoming.Files[ReminderSyncSpace.ObjectName]).SpaceId==
            ReminderSyncSpace.Decode(cloud.Files[ReminderSyncSpace.ObjectName]).SpaceId,"Android reply space changed");
        string own;
        var state=receiver.LoadSnapshots(receiver.ReadSyncBinding());
        string ownBody=null;
        if(state.TryGetValue("own",out own)) Check(cloud.Child.Files.TryGetValue(own,out ownBody),"receiver own head absent");
        cloud.Child.Files.Clear();
        foreach(var kv in incoming.Child.Files) cloud.Child.Files[kv.Key]=kv.Value;
        if(ownBody!=null)cloud.Child.Files[own]=ownBody;
    }
    private static void VerifyAndroidReply(string outDir) {
        string lastEpoch=null;
        foreach(bool missed in new[]{false,true}) {
            string dir=Path.Combine(outDir,"android-reply-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);ConfigStore.UseDataDirectory(dir);
            var cloud=LoadStage("scheduled");
            var store=Join(dir,"receiver",cloud,false);
            var client=new ReminderSyncClient(store,cloud);client.Synchronize();
            var before=Read(store);var old=before.Reminders.Single(r=>r.Id=="series-inbox-pair");
            Check(old.Repeat=="daily"&&old.ScheduleEpoch=="00000000-0000-4000-8000-000000000031"&&
                before.Reminders.Count(r=>r.ParentId==old.Id)==2,"Windows actual receiver did not establish old native series");
            string inboxEpoch=null;
            if(!missed) {
                ReplaceStage(cloud,store,"reply-inbox");
                client.Synchronize();client.Synchronize();
                var current=Read(store);var inbox=current.Reminders.Single(r=>r.Id==old.Id);
                Check(ReminderStore.IsInbox(inbox)&&inbox.Repeat=="once"&&inbox.DueLocal==null&&!inbox.PendingAlert&&
                    inbox.ScheduleEpoch!=old.ScheduleEpoch&&!current.Reminders.Any(r=>r.ParentId==old.Id)&&
                    current.Reminders.Single(r=>r.Id=="series-inbox-control").Title==inbox.Title,
                    "Windows actual SQLite receiver did not apply Android Inbox stage");
                inboxEpoch=inbox.ScheduleEpoch;
            } else {
                // Same peer remained offline across both Android transitions
                // and queued a later edit of the old moved projection.
                var doc=Read(store);var moved=doc.Reminders.Single(r=>r.ParentId==old.Id&&r.MovedByUser);
                moved.DueLocal="2035-02-09T15:00:00";store.Save(doc);
                Check(store.ReadPendingChanges(Int32.MaxValue).Any(r=>r.RecordId==moved.Id),"Windows offline old action not queued");
            }
            ReplaceStage(cloud,store,"reply");
            client.Synchronize();client.Synchronize();
            var rows=Read(store).Reminders;
            var once=rows.Single(r=>r.Id==old.Id);
            Check(!ReminderStore.IsInbox(once)&&once.Repeat=="once"&&once.DueLocal=="2035-02-12T09:00:00"&&
                !String.IsNullOrEmpty(once.ScheduleEpoch)&&once.ScheduleEpoch!=old.ScheduleEpoch&&once.ScheduleEpoch!=inboxEpoch&&
                once.Title=="Зарядка"&&!once.PendingAlert&&!rows.Any(r=>r.ParentId==once.Id)&&
                rows.Single(r=>r.Id=="series-inbox-control").Title==once.Title&&store.ReadPendingChanges(Int32.MaxValue).Count==0,
                "Android actual conversion/schedule back did not project in Windows");
            if(missed)Check(once.ScheduleEpoch==lastEpoch,"received Android epoch differs between observed and missed stage");
            else lastEpoch=once.ScheduleEpoch;
            var reopened=new SqliteReminderStore(Path.Combine(dir,"receiver.sqlite"));
            var after=Read(reopened).Reminders;
            Check(after.Single(r=>r.Id==once.Id).SameState(once)&&!after.Any(r=>r.ParentId==once.Id),"reopen resurrected Android epoch");
            Console.WriteLine("PASS Windows native SQLite consumed exact Android series conversion/schedule-back reply, same-ID one-off and same-title control; missed intermediate="+missed);
        }
    }
    public static int Main(string[] args) {
        if(args.Length<2)throw new ArgumentException("fixtures, isolated output, optional --simulation");
        ConfigStore.UseDataDirectory(Path.Combine(args[1],"golden-profile"));
        Golden(args[0]);SeriesInboxCausalityProof();
        if(args.Length>2&&args[2]=="--simulation"){Simulation(args[1]);CompetingInboxConversion(args[1]);MissedIntermediateSimulation(args[1],false);MissedIntermediateSimulation(args[1],true);MissedIntermediateSimulation(args[1],false,true);DedicatedPairSimulation(args[1]);}
        if(args.Length>2&&args[2]=="--verify-pair")VerifyAndroidReply(args[1]);return 0;
    }
}

