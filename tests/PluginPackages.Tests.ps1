# Windows PowerShell 5.1 -STA, isolated package storage. No plugin execution.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $source = [IO.File]::ReadAllText((Join-Path $root 'PluginPackages.cs'))
    $harness = @'
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
namespace AppShelf {
public static class PluginPackageTests {
    static int count;
    static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); count++; }
    static void Reject(Action action, string message) {
        try { action(); } catch (InvalidDataException) { count++; return; }
        throw new Exception("Accepted: " + message);
    }
    static string Manifest(string version, string id, int api) {
        return "{\"schemaVersion\":1,\"apiVersion\":" + api + ",\"id\":\"" + id +
            "\",\"name\":\"Hello\",\"version\":\"" + version +
            "\",\"entryPoint\":\"bin/Hello.exe\",\"capabilities\":[\"command\",\"window\"]}";
    }
    static void Add(ZipArchive zip, string name, string value) {
        using (StreamWriter w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false))) w.Write(value);
    }
    static string Package(string root, string manifest, string extra, bool includeExe) {
        string path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".asplugin");
        using (FileStream stream = File.Create(path))
        using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create)) {
            Add(zip, "plugin.json", manifest);
            if (includeExe) Add(zip, "bin/Hello.exe", "test payload; never executed");
            if (extra != null) Add(zip, extra, "test");
        }
        return path;
    }
    static PluginManifest Install(PluginPackageStore store, string package) { return store.Install(package, delegate { return true; }); }
    static void Recovery(string root, string scenario) {
        bool reinstall=scenario.StartsWith("reinstall-",StringComparison.Ordinal);
        string state=reinstall?scenario.Substring("reinstall-".Length):scenario;
        string newVersion=reinstall?"1.0.0":"1.1.0";
        string profile=Path.Combine(root,scenario);
        Directory.CreateDirectory(profile);
        PluginPackageStore store=new PluginPackageStore(profile);
        string id="example.recovery", token=Guid.NewGuid().ToString("N");
        string installed=Path.Combine(profile,"Plugins","Installed");
        string target=Path.Combine(installed,id);
        string previous=Path.Combine(installed,".previous-"+token);
        string stage=Path.Combine(installed,".stage-"+token);
        string journal=Path.Combine(installed,".update-"+id+".json");
        Install(store,Package(root,Manifest("1.0.0",id,1),null,true));
        store.SetEnabled(id,true);
        string data=Path.Combine(store.GetDataDirectory(id),"keep.txt");
        File.WriteAllText(data,"keep");
        // Create valid new package using an independent profile, then stage its code.
        PluginPackageStore other=new PluginPackageStore(Path.Combine(profile,"other"));
        Install(other,Package(root,Manifest(newVersion,id,1),"bin/new-marker.txt",true));
        Directory.Move(Path.Combine(profile,"other","Plugins","Installed",id),stage);
        File.WriteAllText(journal,"{\"id\":\""+id+"\",\"token\":\""+token+
            "\",\"oldVersion\":\"1.0.0\",\"newVersion\":\""+newVersion+"\""+(reinstall?",\"reinstall\":true":"")+"}",new UTF8Encoding(false));
        if(state!="before") Directory.Move(target,previous);
        if(state=="after" || state=="cleanup" || state=="cleaned") Directory.Move(stage,target);
        if(state=="cleanup") File.Delete(Path.Combine(previous,"plugin.json")); // interrupted old tree deletion
        if(state=="cleaned") Directory.Delete(previous,true); // crash after cleanup but before journal deletion
        if(state=="missing") Directory.Delete(previous,true);
        if(state=="badjournal") File.WriteAllText(journal,"{\"id\":\""+id+"\",\"token\":\"../escape\"}");
        var rows=new PluginPackageStore(profile).List();
        Assert(rows.Count==1,"recovery list count "+scenario);
        if(state=="missing" || state=="badjournal") {
            Assert(rows[0].Error!=null && !rows[0].Enabled,"unresolved recovery disabled "+scenario);
            Assert(File.Exists(journal)&&Directory.Exists(stage),"unresolved files preserved "+scenario);
            Reject(delegate { string exe; store.ReadEnabled(id,out exe); },"unresolved cannot execute "+scenario);
            Reject(delegate { store.Remove(id); },"unresolved cannot remove "+scenario);
        } else {
            bool committed=state=="after" || state=="cleanup" || state=="cleaned";
            Assert(rows[0].Error==null && rows[0].Manifest.Version==(committed?newVersion:"1.0.0"),"recovered version "+scenario);
            Assert(File.Exists(Path.Combine(target,"bin","new-marker.txt"))==committed,"correct old/new content "+scenario);
            Assert(rows[0].Enabled==!committed,"recovered enabled state "+scenario);
            Assert(!File.Exists(journal)&&!Directory.Exists(stage)&&!Directory.Exists(previous),"cleaned transaction "+scenario);
            Assert(new PluginPackageStore(profile).List()[0].Manifest.Version==rows[0].Manifest.Version,"idempotent recovery "+scenario);
        }
        Assert(File.ReadAllText(data)=="keep","recovery preserved user data "+scenario);
    }
    static void BackupChecks(string root) {
        string profile=Path.Combine(root,"backup-profile"), safety=Path.Combine(root,"backup-safety");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(safety);
        PluginPackageStore store=new PluginPackageStore(profile);
        string id="example.backup";
        string m=Manifest("1.0.0",id,1).Replace("\"capabilities\"", "\"backupFiles\":[\"settings.json\",\"sub/state.dat\"],\"capabilities\"");
        string package=Package(root,m,null,true);
        Install(store,package);
        string data=store.GetDataDirectory(id);
        string settings=Path.Combine(data,"settings.json"), privateFile=Path.Combine(data,"history.txt");
        File.WriteAllText(settings,"settings-old");
        File.WriteAllText(privateFile,"private-history");
        Directory.CreateDirectory(Path.Combine(data,"sub"));
        File.WriteAllText(Path.Combine(data,"sub","state.dat"),"state-old");
        store.SetEnabled(id,true);
        byte[] first=store.CaptureBackup();
        string inventory=Encoding.UTF8.GetString(first);
        Assert(inventory.Contains(id)&&inventory.Contains("\"dataIncluded\":false"),"inventory without data by default");
        Assert(!inventory.Contains("settings.json")&&!inventory.Contains("history.txt"),"no private file names by default");
        store.SetBackupDataEnabled(id,true);
        Assert(store.BackupDataEnabled(id),"explicit consent");
        byte[] snapshot=store.CaptureBackup();
        string json=Encoding.UTF8.GetString(snapshot);
        Assert(json.Contains("settings.json")&&json.Contains("state.dat")&&!json.Contains("history.txt"),"only allowlisted data");
        Assert(Convert.ToBase64String(snapshot)==Convert.ToBase64String(store.CaptureBackup()),"stable capture");
        using(MemoryStream input=new MemoryStream(snapshot))
            Assert(Convert.ToBase64String(PluginPackageStore.ReadBackupBytes(input))==Convert.ToBase64String(snapshot),"validated backup");
        File.WriteAllBytes(store.RecoveredPath(),snapshot);
        var recovered=store.ReadRecovered();
        Assert(recovered.Count==1&&recovered[0].Files.Count==2&&recovered[0].Enabled,"recovery inventory");
        File.WriteAllText(settings,"settings-current");
        File.WriteAllText(privateFile,"private-current");
        Assert(File.ReadAllText(settings)=="settings-current","import never changes live data");
        Reject(delegate { store.ApplyRecoveredData(id,"2.0.0",safety); },"wrong restore version");
        store.ApplyRecoveredData(id,"1.0.0",safety);
        Assert(File.ReadAllText(settings)=="settings-old","settings restored");
        Assert(File.ReadAllText(privateFile)=="private-current","undeclared private data untouched");
        Assert(!store.List()[0].Enabled,"restore leaves plugin disabled");
        string[] safetyFiles=Directory.GetFiles(safety,"settings.json",SearchOption.AllDirectories);
        Assert(safetyFiles.Length==1&&File.ReadAllText(safetyFiles[0])=="settings-current","previous data preserved");
        string invalid=json.Replace("settings.json","../escape");
        Reject(delegate { using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(invalid))) PluginPackageStore.ReadBackupBytes(stream); },"unsafe backup path");
        string extra=json.Replace("settings.json","history.txt");
        File.WriteAllText(store.RecoveredPath(),extra,new UTF8Encoding(false));
        Reject(delegate { store.ApplyRecoveredData(id,"1.0.0",safety); },"undeclared restoration rejected");
        Assert(File.ReadAllText(privateFile)=="private-current","undeclared restoration preserved data");
        string m2=m.Replace("1.0.0","1.1.0");
        string update=Package(root,m2,null,true);
        Reject(delegate { store.Install(update,delegate {return true;},null,null,null,true); },"update requires backup root");
        Assert(store.ReadInstalled(id).Version=="1.0.0","blocked update preserves version");
        store.Install(update,delegate {return true;},null,null,safety,true);
        string[] oldPackages=Directory.GetFiles(Path.Combine(safety,"BeforePluginUpdate"),"*.asplugin");
        Assert(oldPackages.Length==1,"previous package saved");
        PluginPackageStore previous=new PluginPackageStore(Path.Combine(profile,"previous-test"));
        Assert(previous.Install(oldPackages[0],delegate{return true;}).Version=="1.0.0","previous package reinstallable");
        Assert(!store.BackupDataEnabled(id),"new version needs consent");
        Assert(!Encoding.UTF8.GetString(store.CaptureBackup()).Contains("settings.json"),"new version no data by default");
        store.SetBackupDataEnabled(id,true);
        File.WriteAllBytes(settings,new byte[4*1024*1024+1]);
        Reject(delegate { store.CaptureBackup(); },"data size limit");
        store.SetBackupDataEnabled(id,false);
        Assert(store.CaptureBackup()!=null,"oversized unselected file not read");
        store.SetBackupDataEnabled(id,true);
        store.Remove(id);
        Install(store,Package(root,m2,null,true));
        Assert(!store.BackupDataEnabled(id),"reinstall requires consent");
        string unsafeManifest=Manifest("1.0.0","example.unsafe",1).Replace("\"capabilities\"","\"backupFiles\":[\"../bad\"],\"capabilities\"");
        Reject(delegate { Install(store,Package(root,unsafeManifest,null,true)); },"unsafe manifest backup path");
    }
    static void DisplayNameChecks(string root) {
        var previous = PluginPackageStore.LocalizeText;
        try {
            PluginPackageStore.LocalizeText = delegate(string ru, string en) { return ru; };
            Assert(PluginPackageStore.GetDisplayName("mishakov1c.clipboard", "ClipboardPlugin") == "\u0411\u0443\u0444\u0435\u0440 \u043e\u0431\u043c\u0435\u043d\u0430", "legacy clipboard Russian");
            Assert(PluginPackageStore.GetDisplayName("appshelf.network", "NetworkPlugin") == "\u0421\u0435\u0442\u044c", "legacy network Russian");
            Assert(PluginPackageStore.GetDisplayName("example.other", "OtherPlugin") == "Other", "generic English fallback without technical suffix");
            Assert(PluginPackageStore.GetDisplayName("example.other", "Old", null, "English") == "English", "missing Russian translation falls back to English");
            string id = "example.localized";
            var store = new PluginPackageStore(Path.Combine(root, "localized-profile"));
            var old = Install(store, Package(root, Manifest("1.0.0", id, 1), null, true));
            Assert(old.DisplayName == "Hello" && old.Name == "Hello", "legacy manifest works");
            store.SetEnabled(id, true);
            string data = Path.Combine(store.GetDataDirectory(id), "keep.txt");
            File.WriteAllText(data, "keep");
            string v2 = Manifest("1.1.0", id, 1).Replace("\"capabilities\"", "\"nameRu\":\"Russian name\",\"nameEn\":\"English name\",\"capabilities\"");
            var updated = Install(store, Package(root, v2, null, true));
            Assert(updated.Id == id && updated.Name == "Hello" && updated.DisplayName == "Russian name", "explicit Russian display metadata, identity unchanged");
            Assert(store.List()[0].Enabled && store.List()[0].Manifest.DisplayName == "Russian name", "localized update keeps the user enable state");
            Assert(File.ReadAllText(data) == "keep", "localized package update preserves user data");
            PluginPackageStore.LocalizeText = delegate(string ru, string en) { return en; };
            Assert(store.ReadInstalled(id).DisplayName == "English name", "explicit English display metadata");
            Assert(PluginPackageStore.GetDisplayName("mishakov1c.clipboard", "ClipboardPlugin") == "Clipboard", "legacy clipboard English");
            Assert(PluginPackageStore.GetDisplayName("appshelf.network", "NetworkPlugin") == "Network", "legacy network English");
            Assert(PluginPackageStore.GetDisplayName("example.notes", "NotesPlugin") == "Notes (demo)", "legacy notes English");
            Assert(PluginPackageStore.GetDisplayName("example.stocks", "StocksPlugin") == "Stock quotes (demo)", "legacy stocks English");
            Assert(PluginPackageStore.GetDisplayName("example.other", "Plugin") == "Plugin", "nonempty display fallback");
            string bad = Manifest("1.2.0", id, 1).Replace("\"capabilities\"", "\"nameRu\":\"" + new string('a', 101) + "\",\"capabilities\"");
            Reject(delegate { Install(store, Package(root, bad, null, true)); }, "oversized localized name");
            bad = Manifest("1.2.0", id, 1).Replace("\"capabilities\"", "\"nameEn\":\"  \",\"capabilities\"");
            Reject(delegate { Install(store, Package(root, bad, null, true)); }, "blank localized name");
            Assert(store.ReadInstalled(id).Version == "1.1.0" && File.ReadAllText(data) == "keep", "invalid names do not replace package");
        } finally { PluginPackageStore.LocalizeText = previous; }
    }
    public static void Run() {
        string root = Path.Combine(Path.GetTempPath(), "AppShelf-PluginTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            PluginPackageStore store = new PluginPackageStore(root);
            string v1 = Manifest("1.0.0", "example.hello", 1);
            string v2 = Manifest("1.1.0", "example.hello", 1);
            string initial = Package(root, v1, null, true);
            Assert(Install(store, initial).Id == "example.hello", "install manifest");
            Assert(store.ReadInstalled("example.hello").Version == "1.0.0", "read installed");
            Assert(store.List().Count == 1 && !store.List()[0].Enabled, "default disabled");
            store.SetEnabled("example.hello", true);
            Assert(new PluginPackageStore(root).List()[0].Enabled, "enabled state persisted");
            Assert(store.Install(Package(root, v2, null, true), delegate { return false; }) == null, "cancelled update");
            Assert(store.List()[0].Enabled && store.ReadInstalled("example.hello").Version == "1.0.0", "cancel leaves state");
            Reject(delegate { store.Install(Package(root, v2, null, true), delegate { return true; }, "example.other"); }, "wrong update id");
            store.SetEnabled("example.hello", false);
            Assert(!store.List()[0].Enabled, "disabled state persisted");
            store.SetEnabled("example.hello", true);
            string data = Path.Combine(store.GetDataDirectory("example.hello"), "data.txt");
            File.WriteAllText(data, "keep");
            Reject(delegate { Install(store, initial); }, "same version");
            foreach (string bad in new[] { "../escape.txt", "bin/../escape.txt", "C:/escape.txt",
                "bin/COM1.txt", "bin/evil.txt:stream", "bin/hello.exe", "bin/trailing.",
                "bin\\evil.exe", "data.json", "/bin/evil.exe" }) {
                string invalid = Package(root, v2, bad, true);
                Reject(delegate { Install(store, invalid); }, bad);
            }
            Reject(delegate { Install(store, Package(root, v2, null, false)); }, "missing executable");
            Reject(delegate { Install(store, Package(root, Manifest("1.1.0", "example.hello", 2), null, true)); }, "API");
            Reject(delegate { Install(store, Package(root, Manifest("1.1.0", "../escape", 1), null, true)); }, "id");
            Assert(store.ReadInstalled("example.hello").Version == "1.0.0", "failed update preserved");
            Assert(!File.Exists(Path.Combine(root, "escape.txt")), "no escape");
            string verifiedUpdate = Package(root, v2, null, true);
            bool asked = false;
            Reject(delegate { store.Install(verifiedUpdate, delegate { asked=true; return true; }, "example.hello", null, null, false, new string('0',64)); }, "mismatching release digest");
            Assert(!asked && store.ReadInstalled("example.hello").Version == "1.0.0", "digest failure before trust and replacement");
            string digest;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var stream = File.OpenRead(verifiedUpdate))
                digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            Assert(store.Install(verifiedUpdate, delegate { return true; }, "example.hello", null, null, false, digest).Version == "1.1.0", "verified update");
            Assert(File.ReadAllText(data) == "keep", "update preserved data");
            // 2.33.0: an update preserves the user's enable choice; it no longer disables the plugin.
            Assert(store.IsEnabled("example.hello") && store.List()[0].Enabled, "update keeps the user enable state");
            store.Remove("example.hello");
            Assert(File.ReadAllText(data) == "keep", "remove preserved data");
            Assert(!Directory.Exists(Path.Combine(root, "Plugins", "Installed", "example.hello")), "code removed");
            Assert(Directory.GetDirectories(Path.Combine(root, "Plugins", "Installed")).Length == 0, "no staging leftovers");
            // 2.33.0 auto-restart preparation: the update carries the user's enable choice
            // in both directions, while a first installation still stays disabled.
            var choice = new PluginPackageStore(Path.Combine(root, "choice-profile"));
            string cid = "example.choice";
            Install(choice, Package(root, Manifest("1.0.0", cid, 1), null, true));
            Assert(!choice.IsEnabled(cid) && !choice.List()[0].Enabled, "first install stays disabled");
            choice.SetEnabled(cid, true);
            Install(choice, Package(root, Manifest("1.1.0", cid, 1), null, true));
            Assert(choice.IsEnabled(cid) && choice.List()[0].Enabled && choice.ReadInstalled(cid).Version == "1.1.0", "enabled update carries enable state");
            choice.SetEnabled(cid, false);
            Install(choice, Package(root, Manifest("1.2.0", cid, 1), null, true));
            Assert(!choice.IsEnabled(cid) && !choice.List()[0].Enabled && choice.ReadInstalled(cid).Version == "1.2.0", "disabled update stays disabled");
            foreach(string scenario in new[]{"before","between","after","cleanup","missing","badjournal"}) Recovery(root,scenario);
            foreach(string scenario in new[]{"before","between","after","cleanup","cleaned","missing","badjournal"}) Recovery(root,"reinstall-"+scenario);
            BackupChecks(root);
            DisplayNameChecks(root);
            Reject(delegate { Install(store,Package(root,Manifest("1.1.0-beta.1","example.numeric",1),null,true)); },"plugin manifest versions stay numeric");
            Console.WriteLine("PASS: " + count + " package checks");
        } finally { Directory.Delete(root, true); }
    }
}}
'@
    $parameters = New-Object System.CodeDom.Compiler.CompilerParameters
    $parameters.GenerateInMemory = $true
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.IO.Compression.dll')) {
        [void]$parameters.ReferencedAssemblies.Add($ref)
    }
    $result = $provider.CompileAssemblyFromSource($parameters, [string[]]@($source,$harness))
    if ($result.Errors.HasErrors) { throw ($result.Errors | Out-String) }
    $result.CompiledAssembly.GetType('AppShelf.PluginPackageTests').GetMethod('Run').Invoke($null,@())
} finally { $provider.Dispose() }
