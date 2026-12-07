# Windows PowerShell 5.1 -STA. Protocol codec/session; no external processes or network.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $source = [IO.File]::ReadAllText((Join-Path $root 'PluginProtocol.cs'))
    $harness = @'
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace AppShelf {
public static class PluginProtocolTests {
    static int count;
    static void Assert(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
    static void Reject<T>(Action action, string name) where T : Exception {
        try { action(); } catch (T) { count++; return; }
        throw new Exception("Accepted: " + name);
    }
    static PluginResponse Hello(int id = 1) {
        return new PluginResponse { ApiVersion=1, Id=id, Ok=true, PluginId="example.hello",
            PluginVersion="1.0.0", Commands=new[] { new PluginCommand { Id="open", Label="Открыть" } } };
    }
    static PluginResponse Ok(int id) { return new PluginResponse { ApiVersion=1, Id=id, Ok=true }; }
    static MemoryStream Frames(params PluginResponse[] responses) {
        MemoryStream s = new MemoryStream();
        foreach (PluginResponse reply in responses) PluginFrame.Write(s, reply);
        s.Position=0; return s;
    }
    static PluginProtocolSession Session(Stream send, Stream receive, Action abort, params string[] caps) {
        return new PluginProtocolSession(send, receive, abort, "example.hello", "1.0.0", caps);
    }
    static PluginProtocolSession Session(Stream send, Stream receive, Action abort, IPluginTimeSource clock, params string[] caps) {
        return new PluginProtocolSession(send, receive, abort, "example.hello", "1.0.0", caps, clock);
    }
    sealed class FakeClock : IPluginTimeSource {
        long working, total;
        public long WorkingMilliseconds { get { return Interlocked.Read(ref working); } }
        public long TotalMilliseconds { get { return Interlocked.Read(ref total); } }
        internal void AdvanceWorking(long ms) { Interlocked.Add(ref working, ms); }
        internal void Sleep(long ms) { Interlocked.Add(ref total, ms); }
    }
    static byte[] Raw(byte[] bytes) {
        byte[] result = new byte[bytes.Length+4];
        int n=bytes.Length; result[0]=(byte)n; result[1]=(byte)(n>>8);
        result[2]=(byte)(n>>16); result[3]=(byte)(n>>24);
        Array.Copy(bytes,0,result,4,n); return result;
    }
    sealed class BlockingRead : MemoryStream {
        internal readonly ManualResetEvent Released = new ManualResetEvent(false);
        internal readonly ManualResetEvent Entered = new ManualResetEvent(false);
        public override int Read(byte[] buffer, int offset, int count) {
            Entered.Set(); Released.WaitOne(5000); return 0;
        }
    }
    sealed class DelayedFrames : MemoryStream {
        internal readonly ManualResetEvent Released = new ManualResetEvent(false);
        internal readonly ManualResetEvent Entered = new ManualResetEvent(false);
        internal DelayedFrames(byte[] bytes) : base(bytes) { }
        public override int Read(byte[] buffer, int offset, int count) {
            Entered.Set(); Released.WaitOne(5000); return base.Read(buffer, offset, count);
        }
    }
    static PluginWidget[] Widgets() {
        return new[] { new PluginWidget { Id="quotes", Title="Курсы акций", Kind="card",
            Elements=new[] {
                new PluginWidgetElement { Type="text", Label="Демонстрационные данные" },
                new PluginWidgetElement { Type="metric", Label="AAPL", Value="$200.00" },
                new PluginWidgetElement { Type="progress", Label="CPU", Percent=42 },
                new PluginWidgetElement { Type="action", Label="Открыть", CommandId="open" }
            } } };
    }
    static void WidgetChecks() {
        CancellationToken none=CancellationToken.None;
        PluginResponse snapshot=Ok(2); snapshot.Widgets=Widgets();
        using (MemoryStream send=new MemoryStream()) {
            PluginProtocolSession p=Session(send,Frames(Hello(),snapshot,Ok(3)),delegate {}, "window","widget");
            p.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
            PluginWidget[] widgets=p.GetWidgetsAsync(1000,none).GetAwaiter().GetResult().Widgets;
            Assert(widgets.Length==1 && widgets[0].Elements[1].Value=="$200.00" &&
                widgets[0].Elements[2].Percent==42 && widgets[0].Elements[3].CommandId=="open","widget snapshot roundtrip");
            p.InvokeAsync(widgets[0].Elements[3].CommandId,1000,none).GetAwaiter().GetResult();
            send.Position=0; PluginFrame.Read<PluginRequest>(send);
            Assert(PluginFrame.Read<PluginRequest>(send).Method=="getWidgets","widget request");
            Assert(PluginFrame.Read<PluginRequest>(send).CommandId=="open","widget action uses invoke");
        }
        PluginResponse sized=Ok(2); sized.Widgets=Widgets();
        PluginWidget sizedWidget=sized.Widgets[0];
        sizedWidget.DefaultSize="half-horizontal";
        sizedWidget.Layouts=new[] {
            new PluginWidgetLayout { Size="half-horizontal", Elements=sizedWidget.Elements },
            new PluginWidgetLayout { Size="quarter", Elements=new[] {
                new PluginWidgetElement { Type="metric", Label="AAPL", Value="compact" } } }
        };
        PluginProtocolSession sizedSession=Session(new MemoryStream(),Frames(Hello(),sized),delegate {},"window","widget");
        sizedSession.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        PluginWidget parsed=sizedSession.GetWidgetsAsync(1000,none).GetAwaiter().GetResult().Widgets[0];
        Assert(parsed.PreferredSize=="half-horizontal" && parsed.SupportsSize("quarter") &&
            !parsed.SupportsSize("full") && parsed.ForSize("quarter").Elements[0].Value=="compact",
            "per-size widget layouts roundtrip");
        Assert(Widgets()[0].PreferredSize=="full" && Widgets()[0].SupportsSize("quarter"),
            "legacy card supports default group sizes");
        PluginProtocolSession old=Session(new MemoryStream(),Frames(Hello(),Ok(2)),delegate {}, "window");
        old.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Reject<InvalidOperationException>(delegate { old.GetWidgetsAsync(1000,none).GetAwaiter().GetResult(); },"undeclared widgets");
        old.PingAsync(1000,none).GetAwaiter().GetResult();
        Assert(!old.Failed,"old session unaffected");
        foreach (string reason in new[] {"missing","duplicate","kind","type","label","percent","action","fields","count","indicator","unexpected","error","size","size-duplicate","size-default","size-empty","size-action","indicator-layout"}) {
            PluginResponse bad=Ok(2); bad.Widgets=Widgets();
            if(reason=="missing") bad.Widgets=null;
            if(reason=="duplicate") bad.Widgets=new[]{bad.Widgets[0],bad.Widgets[0]};
            if(reason=="kind") bad.Widgets[0].Kind="native";
            if(reason=="type") bad.Widgets[0].Elements[0].Type="html";
            if(reason=="label") bad.Widgets[0].Elements[0].Label=new string('x',241);
            if(reason=="percent") bad.Widgets[0].Elements[2].Percent=101;
            if(reason=="action") bad.Widgets[0].Elements[3].CommandId="unknown";
            if(reason=="fields") bad.Widgets[0].Elements[0].Value="unexpected";
            if(reason=="count") bad.Widgets[0].Elements=new PluginWidgetElement[13];
            if(reason=="indicator") bad.Widgets[0].Kind="indicator";
            if(reason=="error") { bad.Ok=false; bad.Error="declined"; }
            if(reason.StartsWith("size") || reason=="indicator-layout") {
                PluginWidget w=bad.Widgets[0];
                w.DefaultSize="quarter";
                w.Layouts=new[] { new PluginWidgetLayout { Size="quarter", Elements=w.Elements } };
                if(reason=="size") w.Layouts[0].Size="unknown";
                if(reason=="size-duplicate") w.Layouts=new[]{w.Layouts[0],w.Layouts[0]};
                if(reason=="size-default") w.DefaultSize="full";
                if(reason=="size-empty") w.Layouts[0].Elements=new PluginWidgetElement[0];
                if(reason=="size-action") w.Layouts[0].Elements=new[]{
                    new PluginWidgetElement { Type="action", Label="Bad", CommandId="unknown" } };
                if(reason=="indicator-layout") { w.Kind="indicator"; w.Elements=new[]{w.Elements[0]}; }
            }
            int abort=0;
            PluginProtocolSession p=Session(new MemoryStream(),Frames(Hello(),bad),delegate { abort++; },"window","widget");
            p.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
            Reject<InvalidDataException>(delegate {
                if(reason=="unexpected") p.PingAsync(1000,none).GetAwaiter().GetResult();
                else p.GetWidgetsAsync(1000,none).GetAwaiter().GetResult();
            },"widget "+reason);
            Assert(p.Failed && abort==1,"invalid widget abort "+reason);
        }
        PluginResponse empty=Ok(2); empty.Widgets=new PluginWidget[0];
        PluginProtocolSession noneAvailable=Session(new MemoryStream(),Frames(Hello(),empty),delegate {},"window","widget");
        noneAvailable.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Assert(noneAvailable.GetWidgetsAsync(1000,none).GetAwaiter().GetResult().Widgets.Length==0,"empty snapshot");
    }
    static void ReminderChecks() {
        CancellationToken none = CancellationToken.None;
        PluginReminderSnapshot source = new PluginReminderSnapshot { Revision="2026-12-02:test",
            Date="2026-12-02", Available=true, Rows=new PluginReminderRow[17] };
        for(int i=0;i<source.Rows.Length;i++) source.Rows[i]=new PluginReminderRow { Id="row"+i,
            Title="Дело", DueLocal="2026-12-02T12:00:00", Repeat="once", Scheduled=true };
        PluginResponse first=Ok(2); first.ReminderRevision=source.Revision;
        PluginResponse last=Ok(3); last.ReminderRevision=source.Revision;
        MemoryStream send=new MemoryStream();
        PluginProtocolSession session=Session(send,Frames(Hello(),first,last),delegate {},"window","reminders.read");
        session.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        session.SyncRemindersAsync(source.Page(0),1000,none).GetAwaiter().GetResult();
        session.SyncRemindersAsync(source.Page(16),1000,none).GetAwaiter().GetResult();
        send.Position=0; PluginFrame.Read<PluginRequest>(send);
        PluginRequest page=PluginFrame.Read<PluginRequest>(send);
        Assert(page.Method=="syncReminders" && page.ReminderPage.Rows.Length==16 &&
            page.ReminderPage.Rows[0].Title=="Дело" && page.ReminderPage.Total==17,"reminder first page");
        Assert(PluginFrame.Read<PluginRequest>(send).ReminderPage.Rows.Length==1,"reminder final page");
        PluginProtocolSession old=Session(new MemoryStream(),Frames(Hello(),Ok(2)),delegate {},"window");
        old.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Reject<InvalidOperationException>(delegate { old.SyncRemindersAsync(source.Page(0),1000,none).GetAwaiter().GetResult(); },"undeclared reminder read");
        old.PingAsync(1000,none).GetAwaiter().GetResult();
        Assert(!old.Failed,"old plugin unchanged");
        foreach(string reason in new[]{"missing","wrong","unexpected","error"}) {
            PluginResponse bad=Ok(2);
            if(reason!="missing") bad.ReminderRevision="wrong";
            if(reason=="error") { bad.Ok=false; bad.Error="no"; }
            int abort=0;
            PluginProtocolSession invalid=Session(new MemoryStream(),Frames(Hello(),bad),delegate { abort++; },"window","reminders.read");
            invalid.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
            Reject<InvalidDataException>(delegate {
                if(reason=="unexpected") invalid.PingAsync(1000,none).GetAwaiter().GetResult();
                else invalid.SyncRemindersAsync(source.Page(0),1000,none).GetAwaiter().GetResult();
            },"reminder "+reason);
            Assert(invalid.Failed && abort==1,"reminder invalid abort "+reason);
        }
        PluginProtocolSession bounded=Session(new MemoryStream(),Frames(Hello(),Ok(2)),delegate {},"window","reminders.read");
        bounded.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        source.Rows[0].Projected=true;
        Reject<InvalidOperationException>(delegate { bounded.SyncRemindersAsync(source.Page(0),1000,none).GetAwaiter().GetResult(); },"invalid projection");
        source.Rows[0].Projected=false;
        source.Rows[0].Title=new string('x',201);
        Reject<InvalidOperationException>(delegate { bounded.SyncRemindersAsync(source.Page(0),1000,none).GetAwaiter().GetResult(); },"oversized row");
        bounded.PingAsync(1000,none).GetAwaiter().GetResult();
        Assert(!bounded.Failed,"local page rejection not fatal");
    }
    static void ReminderWriteChecks() {
        CancellationToken none=CancellationToken.None;
        PluginResponse reply=Ok(2);
        reply.ReminderAction=new PluginReminderAction { Sequence=1, Revision="rev", Action="complete", Ids=new[]{"a"} };
        MemoryStream send=new MemoryStream();
        PluginProtocolSession writer=Session(send,Frames(Hello(),reply,Ok(3)),delegate {},"window","reminders.read","reminders.write");
        writer.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Assert(writer.PollReminderActionsAsync("rev",null,1000,none).GetAwaiter().GetResult().ReminderAction.Ids[0]=="a","action response");
        writer.PollReminderActionsAsync("rev2",new PluginReminderResult{Sequence=1,Status="ok"},1000,none).GetAwaiter().GetResult();
        send.Position=0; PluginFrame.Read<PluginRequest>(send); PluginFrame.Read<PluginRequest>(send);
        Assert(PluginFrame.Read<PluginRequest>(send).ReminderResult.Status=="ok","action result");
        PluginProtocolSession reader=Session(new MemoryStream(),Frames(Hello(),Ok(2)),delegate {},"window","reminders.read");
        reader.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Reject<InvalidOperationException>(delegate{reader.PollReminderActionsAsync("rev",null,1000,none).GetAwaiter().GetResult();},"read-only mutation");
        reader.PingAsync(1000,none).GetAwaiter().GetResult();
        foreach(string reason in new[]{"duplicate","unknown","count","title","sequence","unexpected","date"}) {
            PluginResponse bad=Ok(2);
            PluginReminderAction action=new PluginReminderAction{Sequence=1,Revision="rev",Action="complete",Ids=new[]{"a"}};
            bad.ReminderAction=action;
            if(reason=="duplicate") action.Ids=new[]{"a","a"};
            if(reason=="unknown") action.Action="delete";
            if(reason=="count") action.Ids=new string[17];
            if(reason=="title") action.Title="unexpected";
            if(reason=="sequence") action.Sequence=0;
            if(reason=="date"){action.Action="reschedule";action.DueLocal="bad";}
            int abort=0;
            PluginProtocolSession invalid=Session(new MemoryStream(),Frames(Hello(),bad),delegate{abort++;},"window","reminders.read","reminders.write");
            invalid.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
            Reject<InvalidDataException>(delegate{
                if(reason=="unexpected") invalid.PingAsync(1000,none).GetAwaiter().GetResult();
                else invalid.PollReminderActionsAsync("rev",null,1000,none).GetAwaiter().GetResult();
            },"invalid reminder write "+reason);
            Assert(invalid.Failed && abort==1,"invalid write abort "+reason);
        }
    }
    static void ReminderScheduleChecks() {
        PluginReminderAction create=new PluginReminderAction {Sequence=1,Revision="rev",Action="create",
            Title="Repeat",DueLocal="2026-12-02T12:00:00"};
        Assert(PluginProtocolSession.IsValidReminderAction(create),"legacy once create");
        foreach(string mode in new[]{"once","daily","weekly","monthly","yearly","weekdays","weekends","custom_weekdays","hourly"}) {
            create.Schedule=new PluginReminderSchedule {Repeat=mode,
                RepeatWeekdays=mode=="custom_weekdays"?(int?)5:null,
                RepeatHours=mode=="hourly"?(int?)3:null,
                QuietStartHour=mode=="hourly"?(int?)22:null, QuietEndHour=mode=="hourly"?(int?)7:null};
            Assert(PluginProtocolSession.IsValidReminderAction(create),"valid schedule "+mode);
        }
        create.Schedule.RepeatHours=25;
        Assert(!PluginProtocolSession.IsValidReminderAction(create),"invalid hourly period");
        create.Schedule.RepeatHours=3;create.Schedule.QuietEndHour=22;
        Assert(!PluginProtocolSession.IsValidReminderAction(create),"invalid quiet span");
        create.Schedule.QuietEndHour=7;
        create.Action="editSchedule";create.Ids=new[]{"series"};
        Assert(PluginProtocolSession.IsValidReminderAction(create),"explicit schedule edit");
        create.Schedule=null;
        Assert(!PluginProtocolSession.IsValidReminderAction(create),"missing edit schedule");
        create.Schedule=new PluginReminderSchedule{Repeat="daily"};
        create.Ids=new[]{"a","b"};
        Assert(!PluginProtocolSession.IsValidReminderAction(create),"multi-series edit rejected");
        create.Action="reschedule";create.Ids=new[]{"a"};create.Title=null;
        Assert(!PluginProtocolSession.IsValidReminderAction(create),"unexpected series mutation");
    }
    static void HistoryChecks() {
        var query=new PluginHistoryQuery {Sequence=1,From="2026-01-01",Until="2027-01-01"};
        Assert(PluginProtocolSession.IsValidHistoryQuery(query),"valid history year");
        query.RowOffset=8;
        Assert(!PluginProtocolSession.IsValidHistoryQuery(query),"history continuation needs revision");
        query.Revision="123";
        Assert(PluginProtocolSession.IsValidHistoryQuery(query),"valid continuation");
        query.Until="2027-01-03";
        Assert(!PluginProtocolSession.IsValidHistoryQuery(query),"history period limit");
        query.Until="2027-01-01";
        var answer=Ok(2); answer.HistoryQuery=query;
        var none=CancellationToken.None;
        using(var send=new MemoryStream()) {
            var session=Session(send,Frames(Hello(),answer,Ok(3)),delegate{},"window","reminders.read","reminders.history");
            session.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
            Assert(session.PollReminderHistoryAsync(1000,none).GetAwaiter().GetResult().HistoryQuery.RowOffset==8,"history query IPC");
            session.DeliverReminderHistoryAsync(new PluginHistoryResult {Sequence=1,Status="stale"},1000,none).GetAwaiter().GetResult();
            send.Position=0;PluginFrame.Read<PluginRequest>(send);
            Assert(PluginFrame.Read<PluginRequest>(send).Method=="pollReminderHistory","history poll");
            Assert(PluginFrame.Read<PluginRequest>(send).HistoryResult.Status=="stale","history result");
        }
        var reader=Session(new MemoryStream(),Frames(Hello()),delegate{},"window","reminders.read");
        reader.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Reject<InvalidOperationException>(delegate{reader.PollReminderHistoryAsync(1000,none).GetAwaiter().GetResult();},"old reader history denied");
        Reject<InvalidOperationException>(delegate{reader.DeliverReminderHistoryAsync(new PluginHistoryResult {Sequence=1,Status="ok"},1000,none).GetAwaiter().GetResult();},"old reader history delivery denied");
        var bad=Session(new MemoryStream(),Frames(Hello(),answer),delegate{},"window","reminders.read");
        bad.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Reject<InvalidDataException>(delegate{bad.PingAsync(1000,none).GetAwaiter().GetResult();},"unsolicited history query");
    }
    public static void Run() {
        WidgetChecks();
        ReminderChecks();
        ReminderWriteChecks();
        HistoryChecks();
        ReminderScheduleChecks();
        CancellationToken none=CancellationToken.None;
        using (MemoryStream s=Frames(Hello())) {
            Assert(s.ReadByte()>0 && s.Length<65540,"little endian header");
            s.Position=0; PluginResponse hello=PluginFrame.Read<PluginResponse>(s);
            Assert(hello.Commands[0].Label=="Открыть","UTF8 command");
        }
        Reject<InvalidDataException>(delegate { PluginFrame.Read<PluginResponse>(new MemoryStream(new byte[]{0,0,0,0})); },"zero length");
        Reject<InvalidDataException>(delegate { PluginFrame.Read<PluginResponse>(new MemoryStream(new byte[]{1,0,1,0})); },"oversized frame");
        Reject<EndOfStreamException>(delegate { PluginFrame.Read<PluginResponse>(new MemoryStream(new byte[]{1,0})); },"short header");
        Reject<EndOfStreamException>(delegate { PluginFrame.Read<PluginResponse>(new MemoryStream(new byte[]{10,0,0,0,123})); },"short payload");
        Reject<InvalidDataException>(delegate { PluginFrame.Read<PluginResponse>(new MemoryStream(Raw(new byte[]{123,255,125}))); },"invalid UTF8");
        Reject<InvalidDataException>(delegate { PluginFrame.Read<PluginResponse>(new MemoryStream(Raw(Encoding.UTF8.GetBytes("[]")))); },"not object");
        Reject<InvalidDataException>(delegate { PluginFrame.Read<PluginResponse>(new MemoryStream(Raw(Encoding.UTF8.GetBytes("{\"id\":1}")))); },"required members");
        Reject<InvalidDataException>(delegate { PluginFrame.Write(new MemoryStream(), new PluginResponse { Error=new string('a',65536) }); },"outgoing limit");

        int aborts=0;
        PluginResponse notices=Ok(5); notices.Notifications=new[] { new PluginNotice { Title="Title", Message="Message" } };
        using (MemoryStream send=new MemoryStream())
        using (MemoryStream receive=Frames(Hello(),Ok(2),Ok(3),Ok(4),notices,Ok(6))) {
            PluginProtocolSession p=Session(send,receive,delegate { aborts++; },"window","settings","background","notification");
            Reject<InvalidOperationException>(delegate { p.InvokeAsync("open",1000,none).GetAwaiter().GetResult(); },"no hello");
            Assert(p.HelloAsync("ru-RU",@"C:\PluginData",1000,none).GetAwaiter().GetResult().Commands.Length==1,"hello");
            Reject<InvalidOperationException>(delegate { p.InvokeAsync("unknown",1000,none).GetAwaiter().GetResult(); },"unknown command");
            p.InvokeAsync("open",1000,none).GetAwaiter().GetResult();
            p.SettingsAsync(1000,none).GetAwaiter().GetResult();
            p.StartBackgroundAsync(1000,none).GetAwaiter().GetResult();
            Reject<InvalidOperationException>(delegate { p.StartBackgroundAsync(1000,none).GetAwaiter().GetResult(); },"duplicate background");
            Assert(p.PollAsync(1000,none).GetAwaiter().GetResult().Notifications.Length==1,"poll");
            p.ShutdownAsync(1000,none).GetAwaiter().GetResult();
            Reject<InvalidOperationException>(delegate { p.PollAsync(1000,none).GetAwaiter().GetResult(); },"closed");
            Assert(!p.Failed && aborts==0,"normal shutdown");
            send.Position=0;
            PluginRequest first=PluginFrame.Read<PluginRequest>(send);
            Assert(first.Method=="hello" && first.Id==1 && first.Locale=="ru-RU" && first.DataDirectory==@"C:\PluginData","hello request");
            PluginRequest second=PluginFrame.Read<PluginRequest>(send);
            Assert(second.Method=="invoke" && second.CommandId=="open" && second.Id==2,"invoke request");
        }
        foreach (string reason in new[] {"id","api","identity","duplicate","undeclared"}) {
            PluginResponse bad=Hello();
            if(reason=="id") bad.Id=2;
            if(reason=="api") bad.ApiVersion=2;
            if(reason=="identity") bad.PluginId="other.id";
            if(reason=="duplicate") bad.Commands=new[]{bad.Commands[0],bad.Commands[0]};
            int calls=0;
            PluginProtocolSession p=Session(new MemoryStream(),Frames(bad),delegate { calls++; },
                reason=="undeclared" ? "settings" : "window");
            Reject<InvalidDataException>(delegate { p.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult(); },reason);
            Assert(p.Failed && calls==1,"abort "+reason);
            Reject<InvalidOperationException>(delegate { p.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult(); },"no reuse "+reason);
        }
        PluginResponse err=new PluginResponse { ApiVersion=1,Id=2,Ok=false,Error="declined" };
        PluginProtocolSession remote=Session(new MemoryStream(),Frames(Hello(),err,Ok(3)),delegate { aborts++; },"window");
        remote.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult();
        Reject<PluginRemoteException>(delegate { remote.InvokeAsync("open",1000,none).GetAwaiter().GetResult(); },"remote error");
        Assert(!remote.Failed && remote.InvokeAsync("open",1000,none).GetAwaiter().GetResult().Ok,"remote recovery");
        Reject<InvalidOperationException>(delegate { remote.SettingsAsync(1000,none).GetAwaiter().GetResult(); },"undeclared settings");
        BlockingRead block=new BlockingRead();
        int killed=0;
        PluginProtocolSession timeout=Session(new MemoryStream(),block,delegate { Interlocked.Increment(ref killed); block.Released.Set(); },"window");
        Task<PluginResponse> pending=timeout.HelloAsync("ru-RU","data",2000,none);
        Assert(block.Entered.WaitOne(1000),"worker entered");
        Reject<InvalidOperationException>(delegate { timeout.HelloAsync("ru-RU","data",1000,none).GetAwaiter().GetResult(); },"concurrent");
        Reject<TimeoutException>(delegate { pending.GetAwaiter().GetResult(); },"timeout");
        Assert(timeout.Failed && killed==1,"timeout abort");
        BlockingRead block2=new BlockingRead();
        using (CancellationTokenSource cancel=new CancellationTokenSource()) {
            PluginProtocolSession canceled=Session(new MemoryStream(),block2,delegate { block2.Released.Set(); },"window");
            Task<PluginResponse> op=canceled.HelloAsync("ru-RU","data",5000,cancel.Token);
            Assert(block2.Entered.WaitOne(1000),"cancel worker entered");
            cancel.Cancel();
            Reject<OperationCanceledException>(delegate { op.GetAwaiter().GetResult(); },"canceled");
            Assert(canceled.Failed,"cancel abort");
        }

        // A relative timer that would have expired during OS sleep fires immediately
        // on wake. Working time must keep the request alive and release the reply.
        FakeClock sleepClock=new FakeClock();
        int sleepAborts=0;
        DelayedFrames delayedFrames=new DelayedFrames(Frames(Hello()).ToArray());
        PluginProtocolSession sleepSession=Session(new MemoryStream(),delayedFrames,
            delegate { Interlocked.Increment(ref sleepAborts); }, sleepClock, "window");
        Task<PluginResponse> sleeping=sleepSession.HelloAsync("ru-RU","data",1000,none);
        Assert(delayedFrames.Entered.WaitOne(1000),"sleep request entered");
        sleepClock.Sleep(8L*60*60*1000);
        Thread.Sleep(700);
        Assert(!sleeping.IsCompleted,"cross-sleep request timed out early");
        delayedFrames.Released.Set();
        Assert(sleeping.GetAwaiter().GetResult().Ok && !sleepSession.Failed && sleepAborts==0,
            "cross-sleep request completed");

        // After a detected sleep one bounded post-wake grace is allowed; a real hang
        // beyond it still terminates the process.
        FakeClock graceClock=new FakeClock();
        int graceAborts=0;
        BlockingRead graceBlock=new BlockingRead();
        PluginProtocolSession graceSession=Session(new MemoryStream(),graceBlock,
            delegate { Interlocked.Increment(ref graceAborts); graceBlock.Released.Set(); }, graceClock, "window");
        Task<PluginResponse> gracePending=graceSession.HelloAsync("ru-RU","data",1000,none);
        Assert(graceBlock.Entered.WaitOne(1000),"grace request entered");
        graceClock.Sleep(8L*60*60*1000);
        Thread.Sleep(700);
        graceClock.AdvanceWorking(20000);
        try { gracePending.GetAwaiter().GetResult(); throw new Exception("grace timeout accepted"); }
        catch(PluginRequestTimeoutException error) {
            Assert(error.CrossedSleep && error.ResumeGraceApplied && error.Method=="hello" &&
                error.SleptMilliseconds>=8L*60*60*1000-30000,"timeout carries sleep diagnostics");
            count++;
        }
        Assert(graceSession.Failed && graceAborts==1,"grace timeout aborted");

        FakeClock hangClock=new FakeClock();
        int hangAborts=0;
        BlockingRead hangBlock=new BlockingRead();
        PluginProtocolSession hangSession=Session(new MemoryStream(),hangBlock,
            delegate { Interlocked.Increment(ref hangAborts); hangBlock.Released.Set(); }, hangClock, "window");
        Task<PluginResponse> hangPending=hangSession.HelloAsync("ru-RU","data",1000,none);
        Assert(hangBlock.Entered.WaitOne(1000),"working-time hang entered");
        hangClock.AdvanceWorking(1500);
        Thread.Sleep(700);
        try { hangPending.GetAwaiter().GetResult(); throw new Exception("real hang accepted"); }
        catch(PluginRequestTimeoutException error) {
            Assert(!error.CrossedSleep && !error.ResumeGraceApplied,"real hang must not use sleep grace");
            count++;
        }
        Assert(hangSession.Failed && hangAborts==1,"real hang remains bounded");
        Console.WriteLine("PASS: " + count + " plugin protocol checks");
    }
}}
'@
    $parameters = New-Object System.CodeDom.Compiler.CompilerParameters
    $parameters.GenerateInMemory = $true
    $parameters.TreatWarningsAsErrors = $true
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll')) {
        [void]$parameters.ReferencedAssemblies.Add($ref)
    }
    $result = $provider.CompileAssemblyFromSource($parameters, [string[]]@($source,$harness))
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $result.CompiledAssembly.GetType('AppShelf.PluginProtocolTests').GetMethod('Run').Invoke($null,@())
} finally { $provider.Dispose() }
