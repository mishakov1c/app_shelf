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
    public static int Main(string[] args) {
        if(args.Length<2)throw new ArgumentException("fixtures, isolated output, optional --simulation");
        ConfigStore.UseDataDirectory(Path.Combine(args[1],"golden-profile"));
        Golden(args[0]);if(args.Length>2&&args[2]=="--simulation")Simulation(args[1]);return 0;
    }
}
