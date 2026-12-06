# Windows PowerShell 5.1 -STA. Real trusted test EXE, isolated profile, no network.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path $env:LOCALAPPDATA ('Temp\AppShelf-Runtime-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $protocol = [IO.File]::ReadAllText((Join-Path $root 'PluginProtocol.cs'))
    $helper = @'
using System;
using System.IO;
using System.Threading;
using AppShelf;
public static class FakePlugin {
    public static void Main() {
        try { Run(); }
        catch(Exception error) {
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fake-error.txt"),error.ToString());
            Environment.Exit(14);
        }
    }
    static void Run() {
        Stream input=Console.OpenStandardInput(), output=Console.OpenStandardOutput();
        string data=null;
        while (true) {
            PluginRequest request=PluginFrame.Read<PluginRequest>(input);
            PluginResponse reply=new PluginResponse { ApiVersion=1,Id=request.Id,Ok=true };
            string method=request.Method;
            if (method=="hello") {
                data=request.DataDirectory;
                File.WriteAllText(Path.Combine(data,"pid"),System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
                File.WriteAllText(Path.Combine(data,"hello"),"yes");
                File.WriteAllText(Path.Combine(data,"locale"),request.Locale ?? "");
                // More than a pipe buffer: host must drain stderr independently.
                Console.Error.Write(new string('x',65536)); Console.Error.Flush();
                reply.PluginId=request.PluginId; reply.PluginVersion=request.PluginVersion;
                if(request.PluginId=="test.foreground") reply.Commands=new[]{new PluginCommand{Id="open",Label="Open"},new PluginCommand{Id="decline",Label="Decline"}};
                if (File.Exists(Path.Combine(data,"mode")) && File.ReadAllText(Path.Combine(data,"mode"))=="hello-hang")
                    Thread.Sleep(Timeout.Infinite);
            } else if(method=="invoke") {
                if(request.CommandId=="decline") { reply.Ok=false; reply.Error="declined"; }
                else File.WriteAllText(Path.Combine(data,"invoked"),request.CommandId);
            } else if(method=="syncReminders") {
                File.WriteAllText(Path.Combine(data,"reminder-page"),request.ReminderPage.Total.ToString());
                reply.ReminderRevision=request.ReminderPage.Revision;
            } else if(method=="pollReminderActions") {
                if(request.ReminderResult!=null)
                    File.WriteAllText(Path.Combine(data,"reminder-result"),request.ReminderResult.Status);
                reply.ReminderAction=new PluginReminderAction {Sequence=1,Revision=request.ReminderRevision,
                    Action="complete",Ids=new[]{"test-row"}};
            } else if(method=="pollReminderHistory") {
                reply.HistoryQuery=new PluginHistoryQuery {Sequence=1,From="2026-12-01",Until="2026-12-03"};
            } else if(method=="deliverReminderHistory") {
                File.WriteAllText(Path.Combine(data,"history-result"),request.HistoryResult.Status);
            } else if(method=="getWidgets") {
                string mode=File.Exists(Path.Combine(data,"mode")) ? File.ReadAllText(Path.Combine(data,"mode")) : "";
                reply.Widgets=new[] { new PluginWidget { Id="quotes", Title="Stocks", Kind="card",
                    Elements=new[] { new PluginWidgetElement { Type="metric", Label="AAPL", Value="200.00" },
                        new PluginWidgetElement { Type="action", Label="Open", CommandId=mode=="invalid-widget" ? "unknown" : "open" } } } };
            } else if(method=="settings") {
                File.WriteAllText(Path.Combine(data,"settings"),"opened");
            } else if(method=="poll") {
                reply.Notifications=new[]{new PluginNotice{Title="Notice",Message="First"},
                    new PluginNotice{Title="Excess",Message="Second"}};
            } else if (method=="startBackground") {
                File.WriteAllText(Path.Combine(data,"started"),"yes");
            } else if (method=="ping") {
                string mode=File.Exists(Path.Combine(data,"mode")) ? File.ReadAllText(Path.Combine(data,"mode")) : "";
                if(mode=="crash") Environment.Exit(13);
                if(mode=="hang") Thread.Sleep(Timeout.Infinite);
            } else if (method=="shutdown") {
                File.WriteAllText(Path.Combine(data,"shutdown"),"yes");
                PluginFrame.Write(output,reply); return;
            }
            PluginFrame.Write(output,reply);
        }
    }
}
'@
    $refs = @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.IO.Compression.dll')
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateExecutable = $true
    $options.OutputAssembly = Join-Path $temp 'FakePlugin.exe'
    $options.CompilerOptions = '/main:FakePlugin'
    $options.TreatWarningsAsErrors = $true
    foreach ($ref in $refs) { [void]$options.ReferencedAssemblies.Add($ref) }
    $result = $provider.CompileAssemblyFromSource($options,[string[]]@($protocol,$helper))
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $harness = @'
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;
using AppShelf;
public static class PluginRuntimeTests {
    static int count;
    static void Assert(bool ok,string name) { if(!ok) throw new Exception(name); count++; }
    static string Package(string root,string exe,string id,string version,bool background) {
        string filename=Path.Combine(root,Guid.NewGuid().ToString("N")+".asplugin");
        using(FileStream s=File.Create(filename))
        using(ZipArchive zip=new ZipArchive(s,ZipArchiveMode.Create)) {
            using(StreamWriter w=new StreamWriter(zip.CreateEntry("plugin.json").Open()))
                w.Write("{\"schemaVersion\":1,\"apiVersion\":1,\"id\":\""+id+"\",\"name\":\"Test\",\"version\":\""+version+
                    "\",\"entryPoint\":\"bin/FakePlugin.exe\",\"capabilities\":["+((id=="test.reminders"||id=="test.history")?"\"window\",\"reminders.read\",\"reminders.write\""+(id=="test.history"?",\"reminders.history\"":""):background?"\"background\",\"notification\"":"\"window\",\"settings\",\"widget\"")+"]}");
            using(Stream target=zip.CreateEntry("bin/FakePlugin.exe").Open())
            using(FileStream source=File.OpenRead(exe)) source.CopyTo(target);
        }
        return filename;
    }
    static int Pid(string data) { return Int32.Parse(File.ReadAllText(Path.Combine(data,"pid"))); }
    static bool Exited(int pid) {
        try { using(Process p=Process.GetProcessById(pid)) return p.WaitForExit(3000); }
        catch(ArgumentException) { return true; }
    }
    static void State(PluginRuntime runtime,string id,string expected) {
        PluginRuntimeState state=runtime.State(id);
        Assert(state.Status==expected,id+" expected "+expected+" got "+state.Status+": "+state.Error);
    }
    public static void Run(string root,string exe) {
        PluginPackageStore store=new PluginPackageStore(root);
        string bg="test.background", fg="test.foreground";
        string bg1=Package(root,exe,bg,"1.0.0",true), bg2=Package(root,exe,bg,"2.0.0",true);
        string fg1=Package(root,exe,fg,"1.0.0",false);
        store.Install(bg1,delegate { return true; });
        store.Install(fg1,delegate { return true; });
        string data=store.GetDataDirectory(bg), fgData=store.GetDataDirectory(fg);
        store.SetEnabled(bg,true); store.SetEnabled(fg,true);
        int last=0, foreground=0;
        var grants=new System.Collections.Generic.List<int>();
        var completions=new System.Collections.Generic.List<int>();
        IntPtr a=new IntPtr(1), b=new IntPtr(2), c=new IntPtr(3);
        Assert(PluginForeground.SelectTarget(new[]{a},new[]{a,b})==b,"new visible window preferred");
        Assert(PluginForeground.SelectTarget(new[]{a,b},new[]{a,b})==IntPtr.Zero,"ambiguous existing windows ignored");
        Assert(PluginForeground.SelectTarget(new[]{a},new[]{a,b,c})==IntPtr.Zero,"ambiguous new windows ignored");
        Assert(PluginForeground.SelectTarget(new[]{a},new[]{a})==a,"single existing window selected");
        Assert(PluginForeground.SelectTarget(new[]{a},new IntPtr[0])==IntPtr.Zero,"no visible window");
        using(PluginRuntime runtime=new PluginRuntime(store,1500,"ru-RU",delegate(int pid,bool windowCommand){
            grants.Add(pid);
            return windowCommand ? (Action)delegate {completions.Add(pid);} : null;
        })) {
            runtime.StartBackgroundsAsync().GetAwaiter().GetResult();
            if(runtime.State(bg).Status!="running") {
                string diag=Path.Combine(root,"Plugins","Installed",bg,"bin","fake-error.txt");
                if(File.Exists(diag)) Console.WriteLine(File.ReadAllText(diag));
            }
            State(runtime,bg,"running"); State(runtime,fg,"idle");
            Assert(File.Exists(Path.Combine(data,"started")),"background starts");
            Assert(File.ReadAllText(Path.Combine(data,"locale"))=="ru-RU","default handshake locale");
            Assert(!File.Exists(Path.Combine(fgData,"pid")),"foreground remains idle");
            try { runtime.GetWidgetsAsync(fg,"1.0.0").GetAwaiter().GetResult(); throw new Exception("idle widget read accepted"); }
            catch(InvalidOperationException) { count++; }
            Assert(!File.Exists(Path.Combine(fgData,"pid")),"widget refresh did not start foreground");
            try { runtime.GetWidgetsAsync(bg,"1.0.0").GetAwaiter().GetResult(); throw new Exception("legacy plugin widgets accepted"); }
            catch(InvalidOperationException) { count++; }
            int first=Pid(data);
            runtime.StartAsync(bg).GetAwaiter().GetResult();
            Assert(Pid(data)==first,"idempotent start");
            var notices=runtime.CheckHealthAsync().GetAwaiter().GetResult(); State(runtime,bg,"running");
            Assert(notices.Count==1 && notices[0].Id==bg && notices[0].Notice.Message=="First","notification accepted and excess bounded");
            Assert(runtime.CheckHealthAsync().GetAwaiter().GetResult().Count==0,"notification rate limited");
            runtime.StartAsync(bg,true).GetAwaiter().GetResult();
            int second=Pid(data);
            Assert(first!=second && Exited(first),"restart replaced process");
            Assert(File.Exists(Path.Combine(data,"shutdown")),"graceful shutdown");
            Assert(store.Install(bg2,delegate { return false; },bg,runtime.BeforePackageCommit)==null,"cancel update");
            Assert(Pid(data)==second && runtime.State(bg).Status=="running","cancel kept process");
            store.Install(bg2,delegate { return true; },bg,runtime.BeforePackageCommit);
            Assert(Exited(second),"update stopped old process");
            State(runtime,bg,"idle");
            // 2.33.0: an update preserves the user enable state; the runtime restarts the plugin.
            Assert(runtime.State(bg).RestartPending,"update restart expected");
            Assert(store.ReadInstalled(bg).Version=="2.0.0","new version");
            Assert(store.IsEnabled(bg) && store.List().Find(delegate(InstalledPlugin p){return p.Id==bg;}).Enabled,"update keeps enable state");
            Assert(File.Exists(Path.Combine(data,"started")),"update kept data");
            Assert(runtime.StartUpdatedAsync(bg).GetAwaiter().GetResult(),"automatic restart attempted");
            State(runtime,bg,"running");
            int third=Pid(data);
            Assert(third!=second && !runtime.State(bg).RestartPending,"automatic restart replaced the process");
            // A failed automatic restart is reported once and never retried automatically.
            string bg3=Package(root,exe,bg,"3.0.0",true);
            File.WriteAllText(Path.Combine(data,"mode"),"hello-hang");
            store.Install(bg3,delegate { return true; },bg,runtime.BeforePackageCommit);
            State(runtime,bg,"idle");
            Assert(runtime.State(bg).RestartPending,"second update restart expected");
            try { runtime.StartUpdatedAsync(bg).GetAwaiter().GetResult(); throw new Exception("failed automatic restart accepted"); }
            catch(TimeoutException) { count++; }
            State(runtime,bg,"error");
            Assert(!runtime.State(bg).RestartPending,"failed restart clears the expectation");
            runtime.StartBackgroundsAsync().GetAwaiter().GetResult();
            State(runtime,bg,"error");
            File.Delete(Path.Combine(data,"mode"));
            runtime.StartAsync(bg,true).GetAwaiter().GetResult(); State(runtime,bg,"running");
            int recovered=Pid(data);
            File.WriteAllText(Path.Combine(data,"mode"),"crash");
            runtime.CheckHealthAsync().GetAwaiter().GetResult(); State(runtime,bg,"error");
            Assert(Exited(recovered),"crash process exited");
            runtime.StartBackgroundsAsync().GetAwaiter().GetResult();
            Assert(Pid(data)==recovered,"no automatic retry");
            File.Delete(Path.Combine(data,"mode"));
            runtime.StartAsync(bg,true).GetAwaiter().GetResult(); State(runtime,bg,"running");
            int fourth=Pid(data);
            File.WriteAllText(Path.Combine(data,"mode"),"hang");
            Stopwatch clock=Stopwatch.StartNew();
            runtime.CheckHealthAsync().GetAwaiter().GetResult();
            State(runtime,bg,"error"); Assert(Exited(fourth),"hung process terminated");
            Assert(clock.ElapsedMilliseconds<6500,"bounded ping");
            File.Delete(Path.Combine(data,"mode"));
            runtime.StartAsync(bg,true).GetAwaiter().GetResult();
            int fifth=Pid(data);
            runtime.SetEnabledAsync(bg,false).GetAwaiter().GetResult();
            Assert(Exited(fifth),"disable stopped process"); State(runtime,bg,"idle");
            // A disabled plugin stays disabled through an update; nothing is started.
            store.Install(Package(root,exe,bg,"4.0.0",true),delegate { return true; },bg,runtime.BeforePackageCommit);
            Assert(store.ReadInstalled(bg).Version=="4.0.0","disabled update installed");
            Assert(!runtime.StartUpdatedAsync(bg).GetAwaiter().GetResult(),"disabled update not restarted");
            State(runtime,bg,"idle");
            Assert(Exited(Pid(data)),"disabled update started no process");
            File.WriteAllText(Path.Combine(data,"mode"),"hello-hang");
            try { runtime.SetEnabledAsync(bg,true).GetAwaiter().GetResult(); throw new Exception("hung hello accepted"); }
            catch(TimeoutException) { count++; }
            State(runtime,bg,"error"); Assert(Exited(Pid(data)),"hung hello terminated");
            File.Delete(Path.Combine(data,"mode"));
            runtime.StartAsync(bg,true).GetAwaiter().GetResult(); last=Pid(data);
            try { runtime.InvokeAsync(fg,"9.0.0","open").GetAwaiter().GetResult(); throw new Exception("stale version accepted"); }
            catch(InvalidOperationException) { count++; }
            Assert(!File.Exists(Path.Combine(fgData,"pid")),"stale action did not launch");
            PluginCommand[] commands=runtime.GetCommandsAsync(fg,"1.0.0").GetAwaiter().GetResult();
            Assert(commands.Length==2 && commands[0].Id=="open","commands discovered on demand");
            State(runtime,fg,"running");
            PluginWidgetSnapshot live=runtime.ReadWidgetSnapshotAsync(fg,"1.0.0",false).GetAwaiter().GetResult();
            PluginWidget[] widgets=live.Widgets;
            Assert(live.ProcessId==Pid(fgData),"snapshot bound to real child");
            try { runtime.InvokeWidgetAsync(fg,"1.0.0",live.ProcessId+1,"open").GetAwaiter().GetResult(); throw new Exception("stale widget process accepted"); }
            catch(InvalidOperationException) { count++; }
            Assert(!File.Exists(Path.Combine(fgData,"invoked")),"stale widget executed command");
            Assert(grants.Count==0&&completions.Count==0,"background starts, health, discovery, widget polling and stale commands must not grant foreground");
            Assert(widgets.Length==1 && widgets[0].Id=="quotes" && widgets[0].Elements[0].Value=="200.00","real widget snapshot");
            try { runtime.GetWidgetsAsync(fg,"9.0.0").GetAwaiter().GetResult(); throw new Exception("stale widget version accepted"); }
            catch(InvalidOperationException) { count++; }
            runtime.InvokeWidgetAsync(fg,"1.0.0",live.ProcessId,widgets[0].Elements[1].CommandId).GetAwaiter().GetResult();
            Assert(File.ReadAllText(Path.Combine(fgData,"invoked"))=="open","command invoked");
            Assert(grants.Count==1 && grants[0]==live.ProcessId&&completions.Count==1&&completions[0]==live.ProcessId,"widget action grants and completes only current child");
            runtime.OpenSettingsAsync(fg,"1.0.0").GetAwaiter().GetResult();
            Assert(File.ReadAllText(Path.Combine(fgData,"settings"))=="opened","settings invoked");
            Assert(grants.Count==2 && grants[1]==live.ProcessId&&completions.Count==2&&completions[1]==live.ProcessId,"settings grant and complete only current child");
            runtime.InvokeAsync(fg,"1.0.0","open").GetAwaiter().GetResult();
            Assert(grants.Count==3 && grants[2]==live.ProcessId&&completions.Count==3&&completions[2]==live.ProcessId,"direct window command grants and completes current child");
            try { runtime.InvokeAsync(fg,"1.0.0","decline").GetAwaiter().GetResult(); throw new Exception("remote error accepted"); }
            catch(PluginRemoteException) { count++; }
            State(runtime,fg,"running");
            try { runtime.InvokeAsync(fg,"1.0.0","unknown").GetAwaiter().GetResult(); throw new Exception("unknown command accepted"); }
            catch(InvalidOperationException) { count++; }
            Assert(File.ReadAllText(Path.Combine(fgData,"invoked"))=="open","unknown command not invoked");
            Assert(grants.Count==4 && grants[3]==live.ProcessId&&completions.Count==3,"unknown command must not grant; failed command must not complete foreground");
            Console.WriteLine("PASS: interactive foreground handoff only for validated live plugin actions");
            foreground=Pid(fgData);
            File.WriteAllText(Path.Combine(fgData,"mode"),"invalid-widget");
            try { runtime.GetWidgetsAsync(fg,"1.0.0").GetAwaiter().GetResult(); throw new Exception("invalid widget accepted"); }
            catch(InvalidDataException) { count++; }
            State(runtime,fg,"error"); Assert(Exited(foreground),"invalid widget stopped child");
            try { runtime.GetWidgetsAsync(fg,"1.0.0").GetAwaiter().GetResult(); throw new Exception("failed widget restarted"); }
            catch(InvalidOperationException) { count++; }
            Assert(Pid(fgData)==foreground,"widget refresh did not restart failed child");
            try { runtime.ReadWidgetSnapshotAsync(fg,null,true,true).GetAwaiter().GetResult(); throw new Exception("automatic activation restarted a failed plugin"); }
            catch(InvalidOperationException) { count++; }
            Assert(Pid(fgData)==foreground,"automatic activation restarted failed child");
            File.Delete(Path.Combine(fgData,"mode"));
            runtime.StartAsync(fg,true).GetAwaiter().GetResult(); foreground=Pid(fgData);
            runtime.RemoveAsync(fg).GetAwaiter().GetResult();
            Assert(Exited(foreground) && File.Exists(Path.Combine(fgData,"hello")),"remove stopped process and kept data");
            store.Install(fg1,delegate {return true;},null,runtime.BeforePackageCommit);
            runtime.SetEnabledAsync(fg,true).GetAwaiter().GetResult(); State(runtime,fg,"idle");
            PluginWidgetSnapshot activated=runtime.ReadWidgetSnapshotAsync(fg,"1.0.0",true).GetAwaiter().GetResult(); foreground=Pid(fgData);
            Assert(activated.ProcessId==foreground && activated.Widgets.Length==1,"explicit widget selection activates idle plugin");
        }
        Assert(Exited(last) && Exited(foreground),"host shutdown closed both processes");
        using(PluginRuntime english=new PluginRuntime(store,1500,"en-US")) {
            english.StartAsync(fg).GetAwaiter().GetResult();
            State(english,fg,"running");
            Assert(File.ReadAllText(Path.Combine(fgData,"locale"))=="en-US","selected handshake locale");
        }
        string writerId="test.reminders";
        store.Install(Package(root,exe,writerId,"1.0.0",false),delegate{return true;});
        store.SetEnabled(writerId,true);
        using(PluginRuntime writer=new PluginRuntime(store,1500)) {
            writer.StartAsync(writerId).GetAwaiter().GetResult();
            string writerData=store.GetDataDirectory(writerId);
            PluginReminderSnapshot snap=new PluginReminderSnapshot { Revision="rev1",Date="2026-12-02",Available=true,
                Rows=new[]{new PluginReminderRow{Id="test-row",Title="Task",DueLocal="2026-12-02T12:00:00",Repeat="once",Scheduled=true}} };
            int applied=0;
            Func<PluginReminderAction,CancellationToken,PluginReminderResult> apply=delegate(PluginReminderAction action,CancellationToken cancel){
                applied++;return new PluginReminderResult{Sequence=action.Sequence,Status="ok"};
            };
            writer.SyncReminderReadersAsync(snap,apply).GetAwaiter().GetResult();
            Assert(applied==1 && File.ReadAllText(Path.Combine(writerData,"reminder-page"))=="1","real IPC read/write");
            writer.SyncReminderReadersAsync(snap,apply).GetAwaiter().GetResult();
            Assert(applied==1 && File.ReadAllText(Path.Combine(writerData,"reminder-result"))=="ok","real IPC result and replay suppression");
            writer.SetEnabledAsync(writerId,false).GetAwaiter().GetResult();
            writer.SyncReminderReadersAsync(snap,apply).GetAwaiter().GetResult();
            Assert(applied==1 && !writer.HasReminderReaders(),"disabled writer not polled");
        }
        string historyId="test.history";
        store.Install(Package(root,exe,historyId,"1.0.0",false),delegate{return true;});
        store.SetEnabled(historyId,true);
        using(var runtime=new PluginRuntime(store,1500)) {
            runtime.StartAsync(historyId).GetAwaiter().GetResult();
            var snap=new PluginReminderSnapshot {Revision="history",Date="2026-12-02",Available=true,Rows=new PluginReminderRow[0]};
            int queries=0;
            Func<PluginHistoryQuery,CancellationToken,PluginHistoryResult> history=delegate(PluginHistoryQuery q,CancellationToken cancel) {
                queries++; Assert(q.From=="2026-12-01","history request period");
                return new PluginHistoryResult {Sequence=q.Sequence,Status="ok"};
            };
            runtime.SyncReminderReadersAsync(snap,null,history).GetAwaiter().GetResult();
            Assert(queries==1 && File.ReadAllText(Path.Combine(store.GetDataDirectory(historyId),"history-result"))=="ok","real history IPC");
            runtime.SetEnabledAsync(historyId,false).GetAwaiter().GetResult();
            runtime.SyncReminderReadersAsync(snap,null,history).GetAwaiter().GetResult();
            Assert(queries==1,"disabled history reader not polled");
        }
        Console.WriteLine("PASS: "+count+" real plugin lifecycle checks");
    }
}
'@
    $sources = @($protocol,
        [IO.File]::ReadAllText((Join-Path $root 'PluginPackages.cs')),
        [IO.File]::ReadAllText((Join-Path $root 'PluginRuntime.cs')),
        $harness)
    $parameters = New-Object CodeDom.Compiler.CompilerParameters
    $parameters.GenerateInMemory = $true
    $parameters.TreatWarningsAsErrors = $true
    foreach ($ref in $refs) { [void]$parameters.ReferencedAssemblies.Add($ref) }
    $result = $provider.CompileAssemblyFromSource($parameters,[string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $result.CompiledAssembly.GetType('PluginRuntimeTests').GetMethod('Run').Invoke($null,[object[]]@([string]$temp,[string]$options.OutputAssembly))
} finally {
    $provider.Dispose()
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
