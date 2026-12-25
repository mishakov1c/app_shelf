using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using AppShelf;
internal static class TerminalWirePairProbe
{
    const string Space="11111111-1111-4111-8111-111111111111";
    const string Gate="22222222-2222-4222-8222-222222222222";
    static readonly DateTime Day=new DateTime(2020,1,4,9,0,0);
    static void Check(bool value,string label) { if(!value) throw new Exception(label); }
    static ReminderSyncEnvelope Slot(string series,DateTime day,string epoch,long counter,string author,
        string state="skipped",string basis="600")
    {
        var action=new ReminderSlotAction {
            Id=ReminderStore.OccurrenceId(new ReminderItem {Id=series,ScheduleEpoch=epoch},day),
            Series=series,Original=ReminderStore.ToValue(day),ScheduleEpoch=epoch,State=state,
            Effective=state=="skipped"?null:ReminderStore.ToValue(day),
            BaseCounter=basis,BaseDevice=basis==null?null:"fixture-base",
            ChangedLocal=ReminderStore.ToValue(day.AddMinutes(counter%40))
        };
        return new ReminderSyncEnvelope {Collection="reminder_occurrences",RecordId=action.Id,Counter=counter,
            DeviceId=author,SchemaVersion=epoch==null?1:2,Payload=action.Encode()};
    }
    static List<ReminderSyncEnvelope> Rows()
    {
        var root=new ReminderSyncSeries {Id="terminal-wire",Title="Synthetic wire",Repeat="daily",Active=true,
            DueLocal=ReminderStore.ToValue(Day.AddDays(-3))};
        string epoch="33333333-3333-4333-8333-333333333333", other="44444444-4444-4444-8444-444444444444";
        return new List<ReminderSyncEnvelope>{
            new ReminderSyncEnvelope {Collection="reminders",RecordId=root.Id,DeviceId="root-author",Counter=1,SchemaVersion=1,Payload=root.Encode()},
            Slot(root.Id,Day.AddDays(-1),null,650,"earlier-author","skipped",null),
            Slot(root.Id,Day,null,659,"old-author"),
            Slot(root.Id,Day,null,663,"win-author"),
            Slot(root.Id,Day,null,663,"tie-author"),
            Slot(root.Id,Day,null,661,"base-author","skipped","601"),
            Slot(root.Id,Day,null,662,"state-author","completed"),
            Slot("schema2-without-active-root",Day,epoch,700,"epoch-old","completed","699"),
            Slot("schema2-without-active-root",Day,epoch,701,"epoch-equal","completed","699"),
            Slot("schema2-without-active-root",Day,other,702,"epoch-other","completed","699")
        };
    }
    static void Write(string folder,string writer,long seq,List<ReminderSyncEnvelope> rows)
    {
        Directory.CreateDirectory(folder);
        var snapshot=ReminderSnapshotV2.Create(Space,writer,seq,rows);
        snapshot.Version=3;
        snapshot.Gate=new ReminderSnapshotV2.InboxGate {Id=Gate,Phase="active",Leader="pc-terminal-pair",Ready=false,Proof=new List<string>()};
        var raw=snapshot.Encode();
        var name=snapshot.Name(raw);
        Check(ReminderSnapshotV2.Decode(Space,name,raw).Records.Count==rows.Count,"self roundtrip");
        File.WriteAllText(Path.Combine(folder,name),raw,new System.Text.UTF8Encoding(false));
    }
    static ReminderSnapshotV2 Read(string folder)
    {
        var path=Directory.GetFiles(folder,"ph2-*.json").Single();
        return ReminderSnapshotV2.Decode(Space,Path.GetFileName(path),File.ReadAllText(path));
    }
    static bool Same(List<ReminderSyncEnvelope> a,List<ReminderSyncEnvelope> b) {
        return a.Count==b.Count&&a.All(x=>b.Any(y=>x.SameEnvelope(y)));
    }
    static void Verify(List<ReminderSyncEnvelope> input,List<ReminderSyncEnvelope> result)
    {
#if BASELINE
        var old=input.Single(x=>x.DeviceId=="old-author");
        var winner=input.Single(x=>x.DeviceId=="win-author");
        Check(!new ReminderSnapshotV2.Coverage(new[]{winner}).Replaces(old,false),
            "baseline unexpectedly covered the equivalent terminal");
        Check(result.Count==5&&result.Any(x=>x.DeviceId=="win-author")&&
            !result.Any(x=>x.DeviceId=="base-author"||x.DeviceId=="state-author"||x.DeviceId=="tie-author"),
            "baseline does not recreate winner-only compaction loss");
        Console.WriteLine("REPRODUCED OLD BUG: acknowledged equivalent cross-author terminal not covered; differing base/state/tie witnesses discarded");
#else
        Check(result.Count==8&&!result.Any(x=>x.DeviceId=="old-author"||x.DeviceId=="earlier-author"),"bounded compaction size");
        var proof=new ReminderSnapshotV2.Coverage(result);
        var old=input.Single(x=>x.DeviceId=="old-author");
        Check(proof.Replaces(old,false)&&!proof.Replaces(old,true)&&!proof.Retired(old),"history proof versus receipt");
        Check(input.All(x=>proof.Replaces(x,false)),"retained witness or retirement missing");
        var epochOld=input.Single(x=>x.DeviceId=="epoch-old");
        Check(new ReminderSnapshotV2.Coverage(new[]{input.Single(x=>x.DeviceId=="epoch-equal")}).EquivalentTerminalHistory(epochOld),
            "schema2 same epoch not covered");
        Check(!new ReminderSnapshotV2.Coverage(new[]{input.Single(x=>x.DeviceId=="epoch-other")}).EquivalentTerminalHistory(epochOld),
            "schema2 other epoch crossed");
#endif
    }
    static int Main(string[] args)
    {
        try {
            var rows=Rows();
            var compact=ReminderSnapshotV2.Compact(rows,new DateTime(2020,2,1),new HashSet<string>());
            Verify(rows,compact);
#if BASELINE
            Check(args[0]=="baseline","baseline mode required");
            return 0;
#else
            if(args[0]=="export") {
                Write(Path.Combine(args[1],"input"),"pc-terminal-pair",1,rows);
                Write(Path.Combine(args[1],"pc-compacted"),"pc-terminal-pair",2,compact);
            } else if(args[0]=="verify") {
                var input=Read(Path.Combine(args[1],"input"));
                var phone=Read(Path.Combine(args[1],"reply"));
                Check(input.Version==3&&phone.Version==3&&phone.Writer=="phone-terminal-pair"&&phone.Gate.Phase=="active","active v3 wire");
                Check(Same(rows,input.Records)&&Same(compact,phone.Records),"native Android compensation bytes differ");
                Verify(input.Records,phone.Records);
            } else throw new ArgumentException("export or verify");
            Console.WriteLine("PASS native Windows terminal wire, active v3 legacy null effective deadline, schema2 same/different epoch, bounded compaction");
            return 0;
#endif
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
