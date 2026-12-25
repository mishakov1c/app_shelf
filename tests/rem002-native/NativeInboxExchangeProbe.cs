using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Web.Script.Serialization;
using AppShelf;
internal static class NativeInboxExchangeProbe
{
    static readonly JavaScriptSerializer JSON=new JavaScriptSerializer{MaxJsonLength=16*1024*1024};
    static string fixtures,output,peer,space;
    static Dictionary<string,object> manifest,records,snapshots;
    static Dictionary<string,object> Obj(object x){return (Dictionary<string,object>)x;}
    static string S(Dictionary<string,object> x,string key){return (string)x[key];}
    static ReminderSyncEnvelope Record(string key){
        var e=Obj(records[key]);
        return new ReminderSyncEnvelope{Collection=S(e,"collection"),RecordId=S(e,"recordId"),DeviceId=S(e,"deviceId"),Counter=Convert.ToInt64(e["counter"]),
            SchemaVersion=Convert.ToInt32(e["schemaVersion"]),Payload=S(e,"payload")};
    }
    static ReminderSnapshotV2 Read(string file){
        return ReminderSnapshotV2.Decode(space,Path.GetFileName(file),File.ReadAllText(file,new UTF8Encoding(false,true)));
    }
    static ReminderSnapshotV2 Golden(string key){return Read(Path.Combine(fixtures,S(snapshots,key)));}
    static void Check(bool b,string text){if(!b)throw new Exception(text);}
    static ReminderSyncEnvelope Edit(string prior,string title,long counter){
        var old=Record(prior);var local=ReminderSyncPayload.DecodeSeries(old);
        local.Title=title; local.FieldRevisions=null;
        var change=new ReminderSyncEnvelope{Collection=old.Collection,RecordId=old.RecordId,DeviceId="device-A",Counter=counter,SchemaVersion=2,Payload=local.Encode()};
        change.Payload=ReminderFieldMerge.Stamp(change,old);
        return change;
    }
    static void Emit(string scenario,IEnumerable<ReminderSyncEnvelope> changes) {
        var template=Golden("activeA");
        var snap=ReminderSnapshotV2.Create(space,"device-A",4,changes.ToList());
        snap.Version=3;snap.Gate=template.Gate;
        string raw=snap.Encode(),name=snap.Name(raw);
        string dir=Path.Combine(output,scenario);Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,name),raw,new UTF8Encoding(false));
        Console.WriteLine("NATIVE|"+scenario+"|"+name+"|"+raw);
    }
    static ReminderSnapshotV2 Native(string baseDir,string scenario) {
        return Read(Directory.GetFiles(Path.Combine(baseDir,scenario),"ph2-*.json").Single());
    }
    private sealed class ReadOnlyCloud : IReminderSnapshotFolder {
        internal readonly Dictionary<string,string> Files=new Dictionary<string,string>(StringComparer.Ordinal);
        public IList<string> ListNames(){return Files.Keys.ToList();}
        public IList<string> ListIfPresent(){return ListNames();}
        public IReminderSnapshotFolder SnapshotFolder(){return this;}
        public void EnsureFolder(){throw new InvalidOperationException();}
        public string Read(string name){return Files[name];}
        public void CreateIfAbsent(string name,string body){throw new InvalidOperationException();}
        public void Retire(string name){throw new InvalidOperationException();}
    }
    static void Inventory(string scenario){
        var cloud=new ReadOnlyCloud();
        foreach(string k in new[]{"prepare","active"}) {string n=S(snapshots,k);cloud.Files[n]=File.ReadAllText(Path.Combine(fixtures,n));}
        foreach(string root in new[]{output,peer}) {string f=Directory.GetFiles(Path.Combine(root,scenario),"ph2-*.json").Single();cloud.Files[Path.GetFileName(f)]=File.ReadAllText(f);}
        var select=typeof(ReminderSyncClient).GetMethod("SelectHeads",BindingFlags.NonPublic|BindingFlags.Static);
        var validate=typeof(ReminderSyncClient).GetMethod("ValidateInboxGate",BindingFlags.NonPublic|BindingFlags.Static);
        Func<ReminderSnapshotV2> scan=()=>{var names=cloud.ListNames();var heads=(Dictionary<string,string>)select.Invoke(null,new object[]{names,null});return (ReminderSnapshotV2)validate.Invoke(null,validate.GetParameters().Length==6?new object[]{cloud,space,names,heads,null,true}:new object[]{cloud,space,names,heads,null});};
        Check(scan().Gate.Phase=="active","native active inventory");
        if(scenario=="rank") {string n=S(snapshots,"staleV2C");cloud.Files[n]=File.ReadAllText(Path.Combine(fixtures,n));bool blocked=false;try{scan();}catch(TargetInvocationException ex){blocked=ex.InnerException is InvalidDataException||ex.InnerException is IOException||ex.InnerException is InvalidOperationException;}Check(blocked,"native late v2 inventory blocked");}
    }
    static ReminderSyncEnvelope Merge(string scenario){
        Inventory(scenario);
        var mine=Native(output,scenario);var theirs=Native(peer,scenario);
        var proof=Golden("active").Gate.Proof;
        Check(theirs.Writer=="device-B"&&theirs.Sequence==4&&theirs.Gate.Id==mine.Gate.Id&&theirs.Gate.Phase=="active"&&!theirs.Gate.Ready,"peer native active");
        Check(proof.Any(n=>n.StartsWith("ph2-"+ReminderSnapshotV2.Hash(theirs.Writer)+"-2-")),"peer proof owner");
        var byRevision=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
        foreach(var r in mine.Records.Concat(theirs.Records)) {
            ReminderSyncEnvelope old;Check(!byRevision.TryGetValue(r.ObjectName(),out old)||old.SameEnvelope(r),"immutable same revision changed");
            byRevision[r.ObjectName()]=r;
        }
        bool derived;return ReminderFieldMerge.Merge(byRevision.Values.Where(x=>x.Collection=="reminders").ToList(),out derived);
    }
    public static int Main(string[] args){
        Console.OutputEncoding=new UTF8Encoding(false);fixtures=args[0];output=args[1];peer=args.Length>2?args[2]:null;
        ConfigStore.UseDataDirectory(Path.Combine(output,"isolated-profile"));
        manifest=Obj(JSON.DeserializeObject(File.ReadAllText(Path.Combine(fixtures,"manifest.json"),new UTF8Encoding(false,true))));
        space=S(manifest,"space");records=Obj(manifest["records"]);snapshots=Obj(manifest["snapshots"]);
        var title=Edit("inbox","Позвонить с ПК",20);
        Emit("rank",new[]{Record("inbox"),title});
        var returned=Edit("returned","Новый цикл ПК",24);
        Emit("epoch",new[]{Record("returned"),returned});
        var tomb=new ReminderSyncEnvelope{Collection="reminders",RecordId=Record("inbox").RecordId,DeviceId="device-A",Counter=30,SchemaVersion=1,Payload=null};
        Emit("delete",new[]{tomb});
        Emit("replan",new[]{Record("replanned"),Record("oldOccurrence"),Record("oldOccurrenceTombstone")});
        Console.WriteLine("PASS Windows native emit 4 scenarios");
        if(peer!=null&&Directory.Exists(peer)){
            var rank=ReminderSyncPayload.DecodeSeries(Merge("rank"));
            Check(rank.Title=="Позвонить с ПК"&&rank.InboxRank=="-2048"&&rank.ScheduleEpoch=="00000000-0000-4000-8000-000000000011","native rank/title merge");
            var epoch=ReminderSyncPayload.DecodeSeries(Merge("epoch"));
            Check(epoch.InboxRank=="2048"&&epoch.ScheduleEpoch=="00000000-0000-4000-8000-000000000013","native stale rank epoch");
            Check(Merge("delete").Payload==null,"native tombstone precedence");
            var plan=ReminderSyncPayload.DecodeSeries(Merge("replan"));
            Check(plan.Id==Record("inbox").RecordId&&plan.ScheduleEpoch=="00000000-0000-4000-8000-000000000014","native current plan epoch");
            var exp=Obj(Obj(manifest["mergeExpectations"])["sameSlotNewEpoch"]);DateTime slot;Check(ReminderStore.TryParse(S(exp,"originalSlot"),out slot),"native epoch slot");Check(ReminderStore.OccurrenceId(new ReminderItem{Id=plan.Id,ScheduleEpoch=plan.ScheduleEpoch},slot)==S(exp,"newId"),"exact replan epoch hash");
            Console.WriteLine("PASS Windows consumed exact Android-native snapshots: active proof identity, immutable revision bytes, rank/title, stale epoch, tombstone, same root replan");
        }
        return 0;
    }
}
