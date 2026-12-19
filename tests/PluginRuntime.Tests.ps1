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
                string syncMode=File.Exists(Path.Combine(data,"mode")) ? File.ReadAllText(Path.Combine(data,"mode")) : "";
                if(syncMode=="block-sync-once" && !File.Exists(Path.Combine(data,"sync-blocked"))) {
                    File.WriteAllText(Path.Combine(data,"sync-blocked"),"yes");
                    for(int i=0;i<1500 && !File.Exists(Path.Combine(data,"sync-release"));i++) Thread.Sleep(20);
                }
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
                if(mode=="hang") {
                    File.WriteAllText(Path.Combine(data,"hang-blocked"),"yes");
                    Thread.Sleep(Timeout.Infinite);
                }
                if(mode=="block-ping-once" && !File.Exists(Path.Combine(data,"ping-blocked"))) {
                    File.WriteAllText(Path.Combine(data,"ping-blocked"),"yes");
                    for(int i=0;i<1500 && !File.Exists(Path.Combine(data,"ping-release"));i++) Thread.Sleep(20);
                }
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
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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
    static void InstallTest(PluginPackageStore store,string root,string exe,string id,bool background) {
        Exception last=null;
        for(int attempt=0;attempt<6;attempt++) {
            string package=Package(root,exe,id,"1.0.0",background);
            try {
                store.Install(package,delegate{return true;});
                return;
            } catch(IOException error) { last=error; Thread.Sleep(300); }
            finally { try { File.Delete(package); } catch(IOException) { } }
        }
        throw new Exception("Could not install "+id,last);
    }
    static PluginManifest RetryInstall(PluginPackageStore store,string package,Func<PluginManifest,bool> confirm,
        string expectedId=null,Func<string,IDisposable> beforeCommit=null) {
        Exception last=null;
        for(int attempt=0;attempt<5;attempt++) {
            try { return store.Install(package,confirm,expectedId,beforeCommit); }
            catch(IOException error) { last=error; Thread.Sleep(300); }
        }
        throw new Exception("Could not install package after retries",last);
    }
    static int Pid(string data) { return Int32.Parse(File.ReadAllText(Path.Combine(data,"pid"))); }
    static bool Exited(int pid) {
        try { using(Process p=Process.GetProcessById(pid)) return p.WaitForExit(3000); }
        catch(ArgumentException) { return true; }
    }
    sealed class FakeClock : IPluginTimeSource {
        long working, total;
        public long WorkingMilliseconds { get { return Interlocked.Read(ref working); } }
        public long TotalMilliseconds { get { return Interlocked.Read(ref total); } }
        internal void Advance(long ms) { Interlocked.Add(ref working,ms); Interlocked.Add(ref total,ms); }
        internal void Sleep(long ms) { Interlocked.Add(ref total,ms); }
    }
    static void Delete(string path) { if(File.Exists(path)) File.Delete(path); }
    static string Mode(string data) {
        string path=Path.Combine(data,"mode");
        return File.Exists(path)?File.ReadAllText(path):"";
    }
    static void SetMode(string data,string mode) { File.WriteAllText(Path.Combine(data,"mode"),mode); }
    static void WaitFile(string path,int milliseconds) {
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds) {
            if(File.Exists(path)) return;
            Thread.Sleep(20);
        }
        throw new Exception("Timed out waiting for "+Path.GetFileName(path));
    }
    static void WaitStatus(PluginRuntime runtime,string id,string status,int milliseconds) {
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds) {
            if(runtime.State(id).Status==status) return;
            Thread.Sleep(20);
        }
        throw new Exception("Timed out waiting for "+id+" "+status+"; got "+runtime.State(id).Status+": "+runtime.State(id).Error);
    }
    static void WaitRunningPid(PluginRuntime runtime,string id,int oldPid,int milliseconds) {
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds) {
            PluginRuntimeState state=runtime.State(id);
            if(state.Status=="running" && state.ProcessId>0 && state.ProcessId!=oldPid) return;
            Thread.Sleep(20);
        }
        throw new Exception("Timed out waiting for recovery of "+id);
    }
    static void WaitRecoveryIdle(PluginRuntime runtime,int milliseconds) {
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds) {
            if(!runtime.IsResumeRecoveryPending) return;
            Thread.Sleep(20);
        }
        throw new Exception("Timed out waiting for resume recovery to finish");
    }
    static void WaitErrorContains(PluginRuntime runtime,string id,string text,int milliseconds) {
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds) {
            PluginRuntimeState state=runtime.State(id);
            if(state.Status=="error" && state.Error!=null && state.Error.Contains(text)) return;
            Thread.Sleep(20);
        }
        throw new Exception("Timed out waiting for error text "+text+"; got "+runtime.State(id).Error);
    }
    static void WaitPidChange(string data,int oldPid,int milliseconds) {
        Stopwatch watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<milliseconds) {
            try { if(Pid(data)!=oldPid) return; } catch(IOException) { }
            catch(FormatException) { }
            Thread.Sleep(20);
        }
        throw new Exception("Timed out waiting for a new plugin process");
    }
    static void State(PluginRuntime runtime,string id,string expected) {
        PluginRuntimeState state=runtime.State(id);
        Assert(state.Status==expected,id+" expected "+expected+" got "+state.Status+": "+state.Error);
    }
    public static void Run(string root,string exe) {
        PluginPackageStore.LocalizeText = delegate(string russian,string english) { return english; };
        PluginPackageStore store=new PluginPackageStore(root);
        string bg="test.background", fg="test.foreground";
        string bg1=Package(root,exe,bg,"1.0.0",true), bg2=Package(root,exe,bg,"2.0.0",true);
        string fg1=Package(root,exe,fg,"1.0.0",false);
        RetryInstall(store,bg1,delegate { return true; });
        RetryInstall(store,fg1,delegate { return true; });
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
            string beforeAbortPid=File.ReadAllText(Path.Combine(data,"pid"));
            bool wasRunningForAbort;
            using (runtime.BeforeCatalogDowngrade(bg,"1.0.0",out wasRunningForAbort))
            {
                Assert(wasRunningForAbort && runtime.State(bg).Status=="idle","prior executable was not stopped under the rollback lease");
                runtime.ResumePriorCatalogPluginWithinReservation(bg,"1.0.0");
                State(runtime,bg,"running");
                Assert(File.ReadAllText(Path.Combine(data,"pid"))!=beforeAbortPid,"same-version abort did not launch the prior executable");
            }
            System.Threading.Tasks.Task queuedDisable;
            using (runtime.BeforeCatalogDowngrade(fg))
            {
                var gate=(SemaphoreSlim)typeof(PluginRuntime).GetField("operations",
                    System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(runtime);
                queuedDisable=runtime.SetEnabledAsync(fg,false);
                Assert(gate.CurrentCount==0 && !queuedDisable.IsCompleted && store.IsEnabled(fg) &&
                    !runtime.State(fg).RestartPending,
                    "downgrade reservation did not block concurrent write or scheduled a restart");
            }
            queuedDisable.GetAwaiter().GetResult();
            Assert(!store.IsEnabled(fg) && !File.Exists(Path.Combine(fgData,"pid")),
                "queued management action did not wait for downgrade reservation");
            store.SetEnabled(fg,true);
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
            Assert(RetryInstall(store,bg2,delegate { return false; },bg,runtime.BeforePackageCommit)==null,"cancel update");
            Assert(Pid(data)==second && runtime.State(bg).Status=="running","cancel kept process");
            RetryInstall(store,bg2,delegate { return true; },bg,runtime.BeforePackageCommit);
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
            RetryInstall(store,bg3,delegate { return true; },bg,runtime.BeforePackageCommit);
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
            RetryInstall(store,Package(root,exe,bg,"4.0.0",true),delegate { return true; },bg,runtime.BeforePackageCommit);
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
            RetryInstall(store,fg1,delegate {return true;},null,runtime.BeforePackageCommit);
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
        RetryInstall(store,Package(root,exe,writerId,"1.0.0",false),delegate{return true;});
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
        RetryInstall(store,Package(root,exe,historyId,"1.0.0",false),delegate{return true;});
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

        // ---- sleep/resume, bounded recovery and lifecycle diagnostics ----
        string sleepId="test.sleep", secondId="test.sleep2";
        foreach(string id in new[]{sleepId,secondId}) {
            InstallTest(store,root,exe,id,true);
            store.SetEnabled(id,true);
        }
        string sleepData=store.GetDataDirectory(sleepId);
        string secondData=store.GetDataDirectory(secondId);
        FakeClock sleepClock=new FakeClock();
        var events=new List<PluginDiagnosticEvent>();
        Action<PluginDiagnosticEvent> sink=delegate(PluginDiagnosticEvent item){ lock(events) events.Add(item); };
        var recoveredIds=new List<string>();
        Action<string> recoveredSink=delegate(string id){ lock(recoveredIds) recoveredIds.Add(id); };
        using(PluginRuntime sleepRuntime=new PluginRuntime(store,1000,"ru-RU",
            delegate(int pid,bool windowCommand){ return (Action)null; },sleepClock,sink)) {
            sleepRuntime.AutoRecoveryDelayMilliseconds=300;
            sleepRuntime.ResumeProbeExtraMilliseconds=500;
            sleepRuntime.PluginRecovered=recoveredSink;
            sleepRuntime.StartAsync(sleepId).GetAwaiter().GetResult();
            sleepRuntime.StartAsync(secondId).GetAwaiter().GetResult();
            State(sleepRuntime,sleepId,"running"); State(sleepRuntime,secondId,"running");

            // A request in flight before sleep and a deliberately slow reply after
            // wake must not be killed by the expired relative timer.
            SetMode(sleepData,"block-ping-once");
            Delete(Path.Combine(sleepData,"ping-blocked")); Delete(Path.Combine(sleepData,"ping-release"));
            int slowPid=Pid(sleepData);
            Task<List<PluginDelivery>> slow=sleepRuntime.CheckHealthAsync();
            WaitFile(Path.Combine(sleepData,"ping-blocked"),2000);
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            sleepRuntime.NotifyResume();
            Thread.Sleep(700);
            sleepClock.Advance(4000);
            File.WriteAllText(Path.Combine(sleepData,"ping-release"),"yes");
            slow.GetAwaiter().GetResult();
            State(sleepRuntime,sleepId,"running");
            Assert(Pid(sleepData)==slowPid && !Exited(slowPid),"slow post-wake reply replaced the process");
            lock(events) Assert(events.FindAll(delegate(PluginDiagnosticEvent item){return item.Kind=="fault";}).Count==0,
                "slow post-wake reply was logged as a fault");
            Delete(Path.Combine(sleepData,"mode"));
            Delete(Path.Combine(sleepData,"ping-blocked")); Delete(Path.Combine(sleepData,"ping-release"));

            // Wake detection must not depend on a timely PowerModeChanged(Resume):
            // the first background tick after a long sleep has to detect the
            // monotonic gap, defer the normal ping and run the resume probe.
            SetMode(sleepData,"block-ping-once");
            Delete(Path.Combine(sleepData,"ping-blocked")); Delete(Path.Combine(sleepData,"ping-release"));
            int wakePid=Pid(sleepData);
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            Task<List<PluginDelivery>> withoutResume=sleepRuntime.CheckHealthAsync();
            Thread.Sleep(300);
            Assert(withoutResume.IsCompleted,
                "background tick waited for IPC before wake recovery without a Resume event");
            WaitFile(Path.Combine(sleepData,"ping-blocked"),8000);
            File.WriteAllText(Path.Combine(sleepData,"ping-release"),"yes");
            withoutResume.GetAwaiter().GetResult();
            WaitStatus(sleepRuntime,sleepId,"running",8000);
            Assert(Pid(sleepData)==wakePid && !Exited(wakePid),
                "wake recovery replaced a healthy process");
            WaitRecoveryIdle(sleepRuntime,8000);
            Delete(Path.Combine(sleepData,"mode"));
            Delete(Path.Combine(sleepData,"ping-blocked")); Delete(Path.Combine(sleepData,"ping-release"));

            // A short sleep below the gap threshold still uses the delivered
            // Resume event and does not trigger a second wake cycle.
            int shortPid=Pid(sleepData);
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(1000);
            Assert(sleepRuntime.NotifyResume(),"short-sleep resume was ignored");
            WaitRecoveryIdle(sleepRuntime,8000);
            State(sleepRuntime,sleepId,"running");
            Assert(Pid(sleepData)==shortPid && !sleepRuntime.DetectWake(),
                "short sleep produced a duplicate wake cycle");

            // A late or duplicate Resume after gap detection never starts a second
            // recovery cycle or replaces a healthy process.
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            Assert(sleepRuntime.DetectWake(),"gap detector missed a long sleep");
            WaitRecoveryIdle(sleepRuntime,8000);
            int duplicatePid=Pid(sleepData);
            Assert(!sleepRuntime.NotifyResume(),"duplicate resume started a new cycle");
            WaitRecoveryIdle(sleepRuntime,8000);
            State(sleepRuntime,sleepId,"running");
            Assert(Pid(sleepData)==duplicatePid && !Exited(duplicatePid),
                "duplicate resume replaced a healthy process");
            lock(events) Assert(events.Exists(delegate(PluginDiagnosticEvent item){
                return item.Kind=="power" && item.PowerState=="resume-duplicate"; }),
                "duplicate resume was not logged");

            // A plugin that worked before sleep but failed during the wake window is
            // recovered even when Resume arrives only after the IPC timeout.
            int wakeFaultPid=Pid(sleepData);
            sleepRuntime.NotifySuspend();
            SetMode(sleepData,"hello-hang");
            Task startWakeFault=sleepRuntime.StartAsync(sleepId,true);
            WaitPidChange(sleepData,wakeFaultPid,3000);
            sleepClock.Advance(2000);
            try { startWakeFault.GetAwaiter().GetResult(); throw new Exception("wake-window start fault accepted"); }
            catch(TimeoutException) { }
            WaitStatus(sleepRuntime,sleepId,"error",3000);
            Delete(Path.Combine(sleepData,"mode"));
            Assert(sleepRuntime.NotifyResume(),"resume after a wake fault was ignored");
            WaitRecoveryIdle(sleepRuntime,8000);
            WaitStatus(sleepRuntime,sleepId,"running",8000);
            int wakeRecoveredPid=Pid(sleepData);
            Assert(wakeRecoveredPid!=wakeFaultPid && !Exited(wakeRecoveredPid),
                "wake-window fault was not recovered by the late Resume");
            // After a completed wake recovery, a new request that hangs is still a
            // transient transport fault within the post-wake grace window.
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            sleepRuntime.NotifyResume();
            WaitRecoveryIdle(sleepRuntime,8000);
            SetMode(sleepData,"block-ping-once");
            Delete(Path.Combine(sleepData,"ping-blocked")); Delete(Path.Combine(sleepData,"ping-release"));
            int faultPid=Pid(sleepData);
            Task<List<PluginDelivery>> timed=sleepRuntime.CheckHealthAsync();
            WaitFile(Path.Combine(sleepData,"ping-blocked"),2000);
            sleepClock.Advance(2000);
            timed.GetAwaiter().GetResult();
            WaitStatus(sleepRuntime,sleepId,"error",3000);
            PluginRuntimeState transient=sleepRuntime.State(sleepId);
            Assert(transient.Recoverable && transient.AfterSleep,"sleep timeout not marked recoverable");
            Assert(Exited(faultPid),"timed-out plugin process was not terminated");
            WaitRunningPid(sleepRuntime,sleepId,faultPid,8000);
            int recoveredPid=Pid(sleepData);
            Assert(!Exited(recoveredPid),"automatically recovered process is not running");
            lock(recoveredIds) Assert(recoveredIds.Contains(sleepId),"recovery callback missing");
            lock(events) {
                Assert(events.Exists(delegate(PluginDiagnosticEvent item){
                    return item.Kind=="fault" && item.PluginId==sleepId && item.Method=="ping" &&
                        item.AfterSleep && item.ExceptionType=="PluginRequestTimeoutException" &&
                        item.RecoveryResult=="scheduled"; }),"fault diagnostics missing");
                Assert(events.Exists(delegate(PluginDiagnosticEvent item){
                    return item.Kind=="recovery" && item.PluginId==sleepId && item.RecoveryResult=="success"; }),
                    "successful recovery diagnostics missing");
            }

            // Two running plugins are checked after the next wake without duplicates.
            sleepClock.Advance(6000);
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            Assert(sleepRuntime.DetectWake(),"gap detector missed a new wake cycle");
            WaitRecoveryIdle(sleepRuntime,8000);
            State(sleepRuntime,sleepId,"running"); State(sleepRuntime,secondId,"running");
            Assert(!Exited(Pid(secondData)),"healthy second plugin was disturbed");
            lock(events) Assert(events.FindAll(delegate(PluginDiagnosticEvent item){
                return item.Kind=="recovery-scan" && item.RecoveryResult=="included"; }).Count>=2,
                "multiple running plugins were not included in wake recovery");

            // A failed automatic restart stays an explicit error and is not retried.
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            sleepRuntime.NotifyResume();
            WaitRecoveryIdle(sleepRuntime,8000);
            SetMode(sleepData,"block-ping-once");
            Delete(Path.Combine(sleepData,"ping-blocked")); Delete(Path.Combine(sleepData,"ping-release"));
            int failPid=Pid(sleepData);
            Task<List<PluginDelivery>> failing=sleepRuntime.CheckHealthAsync();
            WaitFile(Path.Combine(sleepData,"ping-blocked"),2000);
            sleepClock.Advance(2000);
            failing.GetAwaiter().GetResult();
            WaitStatus(sleepRuntime,sleepId,"error",3000);
            SetMode(sleepData,"hello-hang");
            WaitPidChange(sleepData,failPid,3000);
            sleepClock.Advance(2000);
            WaitErrorContains(sleepRuntime,sleepId,"Automatic restart failed.",8000);
            Assert(Exited(failPid),"failed recovery left the old process alive");
            int hungRecovery=Pid(sleepData);
            Assert(Exited(hungRecovery),"hung recovery process was not terminated");
            Thread.Sleep(1200);
            Assert(Exited(hungRecovery) && Pid(sleepData)==hungRecovery,"failed recovery retried automatically");
            Delete(Path.Combine(sleepData,"mode"));
            sleepRuntime.RetryAsync(sleepId).GetAwaiter().GetResult();
            State(sleepRuntime,sleepId,"running");
            int manualPid=Pid(sleepData);
            Assert(manualPid!=hungRecovery && !Exited(manualPid),"manual retry did not start a new process");

            // A plugin disabled by the user is never restarted after wake.
            sleepRuntime.AutoRecoveryDelayMilliseconds=2000;
            sleepRuntime.StartAsync(sleepId).GetAwaiter().GetResult();
            State(sleepRuntime,sleepId,"running");
            int recoveredBefore;
            lock(recoveredIds) recoveredBefore=recoveredIds.Count;
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            sleepRuntime.NotifyResume();
            WaitRecoveryIdle(sleepRuntime,8000);
            SetMode(sleepData,"block-ping-once");
            Delete(Path.Combine(sleepData,"ping-blocked")); Delete(Path.Combine(sleepData,"ping-release"));
            int offPid=Pid(sleepData);
            Task<List<PluginDelivery>> offHealth=sleepRuntime.CheckHealthAsync();
            WaitFile(Path.Combine(sleepData,"ping-blocked"),2000);
            sleepClock.Advance(2000);
            offHealth.GetAwaiter().GetResult();
            WaitStatus(sleepRuntime,sleepId,"error",3000);
            sleepRuntime.SetEnabledAsync(sleepId,false).GetAwaiter().GetResult();
            Thread.Sleep(1200);
            State(sleepRuntime,sleepId,"idle");
            Assert(Exited(offPid),"disabled plugin process is still running");
            lock(recoveredIds) Assert(recoveredIds.Count==recoveredBefore,"disabled plugin was recovered");
            sleepRuntime.AutoRecoveryDelayMilliseconds=300;

            // A plugin that was already in error before sleep is not recovered.
            sleepClock.Advance(20000);
            sleepRuntime.SetEnabledAsync(sleepId,true).GetAwaiter().GetResult();
            State(sleepRuntime,sleepId,"running");
            SetMode(sleepData,"hang");
            Delete(Path.Combine(sleepData,"hang-blocked"));
            Task<List<PluginDelivery>> preHealth=sleepRuntime.CheckHealthAsync();
            WaitFile(Path.Combine(sleepData,"hang-blocked"),2000);
            sleepClock.Advance(2000);
            preHealth.GetAwaiter().GetResult();
            WaitStatus(sleepRuntime,sleepId,"error",3000);
            Assert(!sleepRuntime.State(sleepId).Recoverable,"pre-sleep fault marked recoverable");
            int prePid=Pid(sleepData);
            sleepRuntime.NotifySuspend();
            sleepClock.Sleep(8L*60*60*1000);
            sleepRuntime.NotifyResume();
            WaitRecoveryIdle(sleepRuntime,8000);
            PluginResumeReport preReport=sleepRuntime.RecoverAfterResumeAsync().GetAwaiter().GetResult();
            State(sleepRuntime,sleepId,"error");
            Assert(preReport.Recovered==0 && Exited(prePid),"pre-sleep error plugin was recovered");
            Delete(Path.Combine(sleepData,"mode"));
            sleepRuntime.RetryAsync(sleepId).GetAwaiter().GetResult();
            State(sleepRuntime,sleepId,"running");

            // An update reservation keeps the slot out of resume recovery; the
            // normal post-update start then creates exactly one process.
            sleepRuntime.StartAsync(sleepId).GetAwaiter().GetResult();
            int updatePid=Pid(sleepData);
            IDisposable reservation=sleepRuntime.BeforePackageCommit(sleepId);
            sleepClock.Advance(6000);
            sleepRuntime.NotifySuspend();
            sleepRuntime.NotifyResume();
            reservation.Dispose();
            WaitRecoveryIdle(sleepRuntime,8000);
            lock(events) Assert(events.Exists(delegate(PluginDiagnosticEvent item){
                return item.Kind=="recovery-scan" && item.PluginId==sleepId &&
                    item.RecoveryResult=="skipped-update"; }),"update slot entered resume recovery");
            Assert(Exited(updatePid),"update stop was not confirmed");
            Assert(sleepRuntime.State(sleepId).RestartPending,"update restart marker lost");
            Assert(sleepRuntime.StartUpdatedAsync(sleepId).GetAwaiter().GetResult(),"updated plugin not restarted");
            WaitStatus(sleepRuntime,sleepId,"running",3000);
            Assert(!Exited(Pid(sleepData)),"updated plugin process is not running");
        }

        // Reminder snapshots resume on the new session exactly once; same revision
        // is not resent and the completed action is not applied twice.
        string reminderId="test.reminders";
        store.SetEnabled(reminderId,true);
        string reminderData=store.GetDataDirectory(reminderId);
        Delete(Path.Combine(reminderData,"mode"));
        Delete(Path.Combine(reminderData,"ping-blocked")); Delete(Path.Combine(reminderData,"ping-release"));
        Delete(Path.Combine(reminderData,"sync-blocked")); Delete(Path.Combine(reminderData,"sync-release"));
        FakeClock reminderClock=new FakeClock();
        using(PluginRuntime reminderRuntime=new PluginRuntime(store,1000,"ru-RU",
            delegate(int pid,bool windowCommand){ return (Action)null; },reminderClock,null)) {
            reminderRuntime.AutoRecoveryDelayMilliseconds=300;
            reminderRuntime.ResumeProbeExtraMilliseconds=500;
            reminderRuntime.StartAsync(reminderId).GetAwaiter().GetResult();
            reminderRuntime.NotifySuspend();
            reminderClock.Sleep(8L*60*60*1000);
            reminderRuntime.NotifyResume();
            WaitRecoveryIdle(reminderRuntime,8000);
            SetMode(reminderData,"block-ping-once");
            int reminderPid=Pid(reminderData);
            Task<List<PluginDelivery>> reminderHealth=reminderRuntime.CheckHealthAsync();
            WaitFile(Path.Combine(reminderData,"ping-blocked"),2000);
            reminderClock.Advance(2000);
            reminderHealth.GetAwaiter().GetResult();
            WaitStatus(reminderRuntime,reminderId,"error",3000);
            WaitRunningPid(reminderRuntime,reminderId,reminderPid,8000);
            File.Delete(Path.Combine(reminderData,"mode"));
            PluginReminderSnapshot snapshot=new PluginReminderSnapshot { Revision="sleep-rev",Date="2026-12-02",
                Available=true,Rows=new[]{new PluginReminderRow{Id="sleep-row",Title="Sleep task",
                    DueLocal="2026-12-02T12:00:00",Repeat="once",Scheduled=true}} };
            int applied=0;
            Func<PluginReminderAction,CancellationToken,PluginReminderResult> apply=delegate(PluginReminderAction action,CancellationToken cancel){
                applied++;return new PluginReminderResult{Sequence=action.Sequence,Status="ok"};
            };
            reminderRuntime.SyncReminderReadersAsync(snapshot,apply).GetAwaiter().GetResult();
            Assert(applied==1 && File.ReadAllText(Path.Combine(reminderData,"reminder-page"))=="1",
                "reminder snapshot was not restored on the new session");
            reminderRuntime.SyncReminderReadersAsync(snapshot,apply).GetAwaiter().GetResult();
            Assert(applied==1,"reminder action was applied twice after recovery");
        }

        // Bounded diagnostic formatting and rotation; normal requests are not logged.
        PluginDiagnosticEvent sample=new PluginDiagnosticEvent { TimestampUtc=DateTime.UtcNow, Kind="fault",
            PluginId="test",Version="1.0.0",ProcessId=42,Method="ping",TimeoutMilliseconds=1000,
            DurationMilliseconds=1001,SleptMilliseconds=8000,AfterSleep=true,
            ExceptionType="PluginRequestTimeoutException",Message="first\r\nsecond|line",Stderr="TimeoutException" };
        string diagnosticLine=PluginDiagnosticLog.Format(sample);
        Assert(diagnosticLine.IndexOf('\n')<0 && diagnosticLine.IndexOf("plugin=test/1.0.0")>=0 &&
            diagnosticLine.IndexOf("method=ping")>=0 && diagnosticLine.IndexOf("slept=8000")>=0 &&
            diagnosticLine.IndexOf("exception=PluginRequestTimeoutException")>=0,"diagnostic line format");
        string diagnosticPath=Path.Combine(root,"plugin-diagnostics.log");
        for(int i=0;i<3000;i++) PluginDiagnosticLog.Write(diagnosticPath,sample);
        long diagnosticSize=new FileInfo(diagnosticPath).Length;
        Assert(diagnosticSize<=PluginDiagnosticLog.MaxBytes+4096,"diagnostic log is not bounded: "+diagnosticSize);
        Assert(File.Exists(diagnosticPath+".1"),"diagnostic log was not rotated");
        lock(events) Assert(!events.Exists(delegate(PluginDiagnosticEvent item){return item.Kind=="fault" && item.PluginId==secondId;}),
            "normal request polluted the diagnostic log");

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
