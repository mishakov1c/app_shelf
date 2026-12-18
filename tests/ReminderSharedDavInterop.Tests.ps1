# Exchange fixture only: exact v1 bytes over an injected in-process DAV; no external requests.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 -STA.'
}
$root = Split-Path $PSScriptRoot -Parent
$base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { Join-Path $root '.git' }
$temp = Join-Path $base ('reminder-pair-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
$previous = $env:APPSHELF_TEST_DATA
try {
    $env:APPSHELF_TEST_DATA = $temp
    $files = foreach ($f in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $source = [IO.File]::ReadAllText((Join-Path $root $f))
        if ($f -eq 'AppShelf.cs') {
            $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($source.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Test isolation anchor missing.' }
            $source = $source.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
        }
        if ($f -eq 'SqliteReminderStore.cs') {
            $anchor = 'local.WithOrigin(current,ReminderStore.ToValue(DateTime.Now))'
            if ($source.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Fixture clock anchor missing.' }
            $source = $source.Replace($anchor, 'local.WithOrigin(current,ReminderStore.ToValue(ReminderPairTest.AuthorTime))')
            $anchor = 'local.WithOrigin(baseline,ReminderStore.ToValue(DateTime.Now))'
            if ($source.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Fixture reconciliation clock anchor missing.' }
            $source = $source.Replace($anchor, 'local.WithOrigin(baseline,ReminderStore.ToValue(ReminderPairTest.AuthorTime))')
            $anchor = 'deviceId=Guid.NewGuid().ToString("D");'
            if ($source.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Fixture device identity anchor missing.' }
            $source = $source.Replace($anchor, 'deviceId=ReminderPairTest.Device;')
        }
        $source
    }
    $files += @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Text;
using AppShelf;

public static class ReminderPairTest
{
    private const string Space = "12345678-1234-4123-8123-123456789abc";
    private const string Series = "series-7";
    internal const string Device = "windows-fake-pair";
    private const string Prefix = "/isolated/";
    private const string Root = "https://webdav.cloud.mail.ru/isolated/";
    private const string Marker = "ph-space-v1.json";
    private const string MoveTime = "2027-02-28T16:11:00";
    private const string SnoozeTime = "2027-02-28T16:21:00";
    private static readonly DateTime FirstSlot = new DateTime(2027, 2, 27, 8, 0, 0);
    private static readonly DateTime NextSlot = new DateTime(2027, 2, 28, 8, 0, 0);
    internal static readonly DateTime AuthorTime = new DateTime(2027, 2, 28, 16, 11, 0);
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    [DataContract]
    private sealed class FileMap
    {
        [DataMember(Name="schema",Order=0)] public int Schema;
        [DataMember(Name="files",Order=1)] public SortedDictionary<string,string> Files;
    }

    private static DataContractJsonSerializer Serializer()
    {
        return new DataContractJsonSerializer(typeof(FileMap),
            new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
    }

    private static void Check(bool ok, string text)
    {
        if (!ok) throw new InvalidDataException(text);
    }

    private sealed class Dav
    {
        internal readonly Dictionary<string,byte[]> Files = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        internal int Destinations, PermanentWrites;
        private bool stageReady;
        private const string Stage = Prefix + "reminder-stage-v1/";

        internal Dav(FileMap fixture)
        {
            foreach (var e in fixture.Files)
            {
                Check(e.Key == Marker || ReminderSyncWire.IsChangeName(e.Key), "Unexpected fixture leaf.");
                var data = Convert.FromBase64String(e.Value);
                Check(data.Length > 0 && data.Length < 65536, "Invalid fixture object size.");
                Files.Add(Prefix + e.Key, data);
            }
        }

        private static string Reply(string path, bool folder)
        {
            return "<d:response><d:href>" + SecurityElement.Escape(path) +
                "</d:href><d:propstat><d:prop><d:resourcetype>" + (folder ? "<d:collection/>" : "") +
                "</d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>";
        }

        internal MailReminderAuditResponse Send(string method, Uri uri, string auth,
            IDictionary<string,string> headers, byte[] body, int limit)
        {
            Check(uri.Scheme == "https" && uri.Host == "webdav.cloud.mail.ru" && uri.Port == 443 &&
                uri.AbsolutePath.StartsWith(Prefix, StringComparison.Ordinal) &&
                !uri.AbsolutePath.Contains("occurrence-audit-v1"), "Unexpected fake DAV target.");
            Check(auth == "Basic " + Convert.ToBase64String(Utf8.GetBytes("fixture:test-only")),
                "Unexpected fake DAV credentials.");
            string path = uri.AbsolutePath;
            byte[] stored;
            switch (method)
            {
                case "PROPFIND":
                    Check(path == Prefix && headers["Depth"] == "1", "Unexpected inventory.");
                    string xml = Reply(Prefix, true) + (stageReady ? Reply(Stage, true) : "");
                    foreach (string file in Files.Keys.OrderBy(k => k, StringComparer.Ordinal))
                        if (!file.Substring(Prefix.Length).Contains("/")) xml += Reply(file, false);
                    return new MailReminderAuditResponse(207,Utf8.GetBytes("<d:multistatus xmlns:d='DAV:'>" +
                        xml + "</d:multistatus>"));
                case "GET":
                    if (!Files.TryGetValue(path, out stored)) return new MailReminderAuditResponse(404,null);
                    Check(limit > 0 && stored.Length <= limit, "Unbounded fake read.");
                    return new MailReminderAuditResponse(200, stored);
                case "MKCOL":
                    Check(path == Stage, "Unexpected collection creation.");
                    if (stageReady) return new MailReminderAuditResponse(405,null);
                    stageReady = true;
                    return new MailReminderAuditResponse(201,null);
                case "PUT":
                    Check(OwnedStage(path) && headers["If-None-Match"] == "*" && body != null,
                        "Unexpected PUT to authoritative path.");
                    if (Files.ContainsKey(path)) return new MailReminderAuditResponse(412,null);
                    Files[path] = body;
                    return new MailReminderAuditResponse(201,null);
                case "MOVE":
                    Check(OwnedStage(path) && headers["Overwrite"] == "F" && Files.TryGetValue(path,out stored),
                        "Expected a staged create-only MOVE.");
                    Uri destination = new Uri(headers["Destination"]);
                    string leaf = destination.AbsolutePath.Substring(Prefix.Length);
                    Check(destination.Host == uri.Host && destination.Port == uri.Port && destination.Scheme == uri.Scheme &&
                        destination.AbsolutePath.StartsWith(Prefix, StringComparison.Ordinal) &&
                        (leaf == Marker || ReminderSyncWire.IsChangeName(leaf) ||
                         System.Text.RegularExpressions.Regex.IsMatch(leaf, @"\Areminder-probe-[0-9a-f]{32}\.dat\z")),
                         "Unexpected MOVE destination.");
                    Destinations++;
                    if (Files.ContainsKey(destination.AbsolutePath)) return new MailReminderAuditResponse(412,null);
                    Files[destination.AbsolutePath] = Files[path];
                    Files.Remove(path);
                    if (leaf == Marker || ReminderSyncWire.IsChangeName(leaf)) PermanentWrites++;
                    return new MailReminderAuditResponse(201,null);
                default: throw new InvalidDataException("Unexpected fake method: " + method);
            }
        }

        private bool OwnedStage(string path)
        {
            return stageReady && path.StartsWith(Stage, StringComparison.Ordinal) &&
                System.Text.RegularExpressions.Regex.IsMatch(path.Substring(Stage.Length), @"\Astage-[0-9a-f]{32}\.dat\z");
        }

        internal FileMap Export()
        {
            var result = new FileMap { Schema=1, Files=new SortedDictionary<string,string>(StringComparer.Ordinal) };
            foreach (var e in Files)
            {
                string leaf=e.Key.Substring(Prefix.Length);
                if (leaf==Marker || ReminderSyncWire.IsChangeName(leaf))
                    result.Files.Add(leaf,Convert.ToBase64String(e.Value));
            }
            return result;
        }
    }

    private static ReminderSyncEnvelope Decode(KeyValuePair<string,string> entry)
    {
        return ReminderSyncEnvelope.Decode(entry.Key,Utf8.GetString(Convert.FromBase64String(entry.Value)));
    }

    private static ReminderSyncClient Client(SqliteReminderStore store, Dav dav)
    {
        return new ReminderSyncClient(store,new ReminderWebDavObjectStore(Root,"fixture","test-only",()=>1,dav.Send));
    }

    private static void VerifyPlan(ReminderDocument doc, string id, string at)
    {
        var series=doc.Reminders.Single(r=>r.Id==Series);
        var row=doc.Reminders.Single(r=>r.Id==id);
        Check(series.Repeat=="daily" && row.ParentId==Series &&
            row.OriginalDueLocal==ReminderStore.ToValue(FirstSlot) && row.DueLocal==at,
            "Recurrence or exact occurrence identity/clock changed.");
        var plan=MainWindow.BuildReminderPlan(doc,NextSlot.Date,null,NextSlot.Date);
        var tomorrow=plan.Days.Single(d=>d.Date==NextSlot.Date);
        Check(tomorrow.Slots.Count==2 && tomorrow.Slots.Count(r=>r.Due==NextSlot)==1 &&
            tomorrow.Slots.Count(r=>ReminderStore.ToValue(r.Due)==at)==1,
            "The original scheduled next slot and moved occurrence must both appear once.");
    }

    public static void Run()
    {
        string input=Environment.GetEnvironmentVariable("APPSHELF_TEST_PAIR_INPUT");
        string output=Environment.GetEnvironmentVariable("APPSHELF_TEST_PAIR_OUTPUT");
        string home=Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA");
        Check(ConfigStore.DirectoryPath==Path.Combine(home,"AppShelf"),"Unexpected test profile.");
        FileMap fixture;
        using (var raw=File.OpenRead(input)) fixture=(FileMap)Serializer().ReadObject(raw);
        Check(fixture.Schema==1 && fixture.Files!=null && fixture.Files.ContainsKey(Marker),"Invalid pair fixture.");
        Check(ReminderSyncSpace.Decode(Utf8.GetString(Convert.FromBase64String(fixture.Files[Marker]))).SpaceId==Space,
            "Unexpected pair binding.");
        var incoming=fixture.Files.Where(kv=>kv.Key!=Marker).Select(Decode).ToList();
        var moved=incoming.Single(e=>e.Collection=="reminder_occurrences");
        var stable=ReminderStore.OccurrenceId(new ReminderItem { Id=Series },FirstSlot);
        var original=ReminderSlotAction.Decode(moved);
        Check(original!=null && moved.DeviceId!=Device && original.Id==stable && original.Series==Series &&
            original.State=="moved" && original.Effective==MoveTime,"Input is not the independently authored mobile move.");

        string db=Path.Combine(home,"windows.sqlite");
        SqliteReminderStore.Create(db,new ReminderDocument());
        var dav=new Dav(fixture);
        var store=new SqliteReminderStore(db);
        var client=Client(store,dav);
        var preview=client.PrepareFirstSync(Path.Combine(home,"before.sqlite"));
        Check(preview.CanProceed && dav.Destinations==0 && !store.HasSyncBinding(),
            "Preview cannot mutate cloud or local binding.");
        client.ConfirmFirstSync(preview);
        Check(store.ReadSyncBinding()==Space && !store.HasPendingChanges() && dav.PermanentWrites==0,
            "Unexpected first attachment write.");
        // Desktop Confirm installs the initial series only; the ordinary
        // authoritative pass applies the immutable occurrence inventory.
        var download=client.Synchronize();
        Check(download.Uploaded==0 && download.ConflictCount==0 && dav.PermanentWrites==0,
            "Reading the mobile occurrence attempted an upload.");
        string warning;
        bool safeToSave;
        var doc=store.Load(out warning,out safeToSave);
        Check(safeToSave && warning==null,"Isolated SQLite snapshot could not be loaded.");
        VerifyPlan(doc,stable,MoveTime);
        var row=doc.Reminders.Single(r=>r.Id==stable);
        Check(row.MovedByUser && row.TimeChanges==null,"Authoritative v1 import invented provenance.");
        var originalSeries=doc.Reminders.Single(r=>r.Id==Series);
        string originalSchedule=originalSeries.DueLocal;
        row.DueLocal=SnoozeTime; row.Snoozed=true; row.MovedByUser=false;
        row.RecordTimeChange("snoozed",MoveTime,AuthorTime);
        store.Save(doc);
        var pass=client.Synchronize();
        Check(pass.Uploaded==1 && pass.ConflictCount==0 && !store.HasPendingChanges() && dav.PermanentWrites==1,
            "A single v1 response must upload and acknowledge once.");
        long revision;
        var final=store.ReadSnapshot(out revision);
        VerifyPlan(final,stable,SnoozeTime);
        Check(final.Reminders.Single(r=>r.Id==Series).DueLocal==originalSchedule &&
            final.Reminders.Single(r=>r.Id==stable).TimeChanges.Length==1,
            "Snoozing one occurrence changed the parent schedule or lost its local fact.");

        var exported=dav.Export();
        Check(fixture.Files.All(kv=>exported.Files[kv.Key]==kv.Value),"A peer bytes object was overwritten.");
        var replay=Client(new SqliteReminderStore(db),dav).Synchronize();
        Check(replay.Uploaded==0 && replay.ConflictCount==0 && dav.PermanentWrites==1 &&
            exported.Files.Count==fixture.Files.Count+1,"Restart re-emitted the same change.");
        var answer=Decode(exported.Files.Single(kv=>!fixture.Files.ContainsKey(kv.Key)));
        var snooze=ReminderSlotAction.Decode(answer);
        Check(answer.DeviceId==Device && snooze!=null && snooze.Id==stable && snooze.State=="snoozed" &&
            snooze.Effective==SnoozeTime && snooze.BaseDevice==moved.DeviceId &&
            snooze.BaseCounter==moved.Counter.ToString(CultureInfo.InvariantCulture) &&
            snooze.ChangedLocal==ReminderStore.ToValue(AuthorTime),"Invalid causal Windows reply.");
        using (var file=File.Create(output)) Serializer().WriteObject(file,exported);
        byte[] bytes=File.ReadAllBytes(output);
        Console.WriteLine("PASS Android v1 ingest -> Windows SQLite occurrence + next slot -> Windows v1 response + stable replay; no sidecar.");
        Console.WriteLine("APP_SHELF_PAIR_MAP_BASE64:"+Convert.ToBase64String(bytes));
    }
}
'@
    $inputPath = if ($env:APPSHELF_REMINDER_INTEROP_IN) { $env:APPSHELF_REMINDER_INTEROP_IN } else {
        Join-Path $PSScriptRoot 'fixtures/reminder-pair/android-to-windows.json'
    }
    $outputPath = if ($env:APPSHELF_REMINDER_INTEROP_OUT) { $env:APPSHELF_REMINDER_INTEROP_OUT } else {
        Join-Path $temp 'windows-to-android.json'
    }
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory = $true
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $ref))
    }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$files)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $env:APPSHELF_TEST_PAIR_INPUT = $inputPath
    $env:APPSHELF_TEST_PAIR_OUTPUT = $outputPath
    $result.CompiledAssembly.GetType('ReminderPairTest').GetMethod('Run').Invoke($null,@())
} finally {
    $provider.Dispose()
    $env:APPSHELF_TEST_DATA = $previous
}
