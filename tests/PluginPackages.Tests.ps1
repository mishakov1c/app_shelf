# Windows PowerShell 5.1 -STA, isolated package storage. No plugin execution.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $source = [IO.File]::ReadAllText((Join-Path $root 'PluginPackages.cs'))
    $preJournal = 'WriteApproval(stage, older.Version); // Never inherit the enable flag for older code.'
    if ($source.Split(@($preJournal), [StringSplitOptions]::None).Length -ne 2) { throw 'Rollback pre-journal test boundary missing.' }
    $source = $source.Replace($preJournal, 'PluginPackageTests.BeforeCatalogJournal(); ' + $preJournal)
    $harness = @'
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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
    // The UpdateJournal DTO and ReadJournal below are verbatim from beta.21,
    // eee8090e4b9ad5c45d9dae74b0e3c3b70506ad0d PluginPackages.cs.
    sealed class LegacyBeta21
    {
        readonly string root;
        internal LegacyBeta21(string folder) { root=folder; }
        static readonly Regex VersionPattern = new Regex(@"\A(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z", RegexOptions.CultureInvariant);
        static void Reject(string reason) { throw new InvalidDataException(reason); }
        static string LocalizeText(string ru, string en) { return en; }
        string JournalPath(string id) { return Path.Combine(root, ".update-" + id + ".json"); }
        internal void Read(string id) { ReadJournal(id); }
        [DataContract]
        private sealed class UpdateJournal
        {
            [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
            [DataMember(Name = "token", IsRequired = true)] public string Token { get; set; }
            [DataMember(Name = "oldVersion", IsRequired = true)] public string OldVersion { get; set; }
            [DataMember(Name = "newVersion", IsRequired = true)] public string NewVersion { get; set; }
            [DataMember(Name = "reinstall", EmitDefaultValue = false)] public bool Reinstall { get; set; }
        }

        private UpdateJournal ReadJournal(string id)
        {
            string path = JournalPath(id);
            FileInfo file = new FileInfo(path);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length < 1 || file.Length > 4096)
                Reject(LocalizeText("Некорректный журнал обновления плагина.", "Invalid plugin update journal."));
            UpdateJournal journal;
            using (FileStream input = File.OpenRead(path))
                journal = (UpdateJournal)new DataContractJsonSerializer(typeof(UpdateJournal)).ReadObject(input);
            if (journal == null || journal.Id != id || journal.Token == null ||
                !Regex.IsMatch(journal.Token, @"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant) ||
                journal.OldVersion == null || journal.NewVersion == null ||
                !VersionPattern.IsMatch(journal.OldVersion) || !VersionPattern.IsMatch(journal.NewVersion) ||
                new Version(journal.NewVersion).CompareTo(new Version(journal.OldVersion)) < 0 ||
                (new Version(journal.NewVersion).CompareTo(new Version(journal.OldVersion)) == 0) != journal.Reinstall)
                Reject(LocalizeText("Некорректный журнал обновления плагина.", "Invalid plugin update journal."));
            return journal;
        }

    }
    const string CatalogRepository = "example/rollback";
    static bool failBeforeCatalogJournal;
    public static void BeforeCatalogJournal() {
        if(failBeforeCatalogJournal) throw new IOException("synthetic pre-journal failure");
    }
    static string ReleaseManifest(string version, string id) {
        return Manifest(version,id,1).Replace("\"capabilities\"", "\"update\":{\"provider\":\"github\",\"repository\":\""+CatalogRepository+"\"},\"capabilities\"");
    }
    static string HashFile(string file) {
        using(var sha=SHA256.Create())
        using(var input=File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
    }
    sealed class CatalogLease : IDisposable
    {
        readonly Action done;
        internal CatalogLease(Action done) {this.done=done;}
        public void Dispose() {if(done!=null)done();}
    }
    static object StoreCall(string name, params object[] args) {
        return typeof(PluginPackageStore).GetMethod(name, BindingFlags.Static|BindingFlags.NonPublic,
            null,new Type[] {typeof(string)},null).Invoke(null,args);
    }
    static void CatalogDowngradeChecks(string root) {
        string profile=Path.Combine(root,"catalog-pair"), id="example.downgrade";
        var store=new PluginPackageStore(profile);
        string one=Package(root,ReleaseManifest("1.0.0",id),"bin/one.txt",true);
        string two=Package(root,ReleaseManifest("2.0.0",id),"bin/two.txt",true);
        string three=Package(root,ReleaseManifest("3.0.0",id),"bin/three.txt",true);
        Install(store,one);
        string data=store.GetDataDirectory(id);
        File.WriteAllText(Path.Combine(data,"history.txt"),"older private fixture");
        Directory.CreateDirectory(Path.Combine(data,"sub"));
        File.WriteAllText(Path.Combine(data,"sub","unlisted.txt"),"older nested fixture");
        int reservations=0, releases=0, confirmations=0;
        Func<string,IDisposable> reserve=delegate(string chosen) {
            Assert(chosen==id && reservations==releases,"catalog operation used wrong or overlapping lease");
            reservations++;
            return new CatalogLease(delegate { releases++; });
        };
        store.CreateCatalogRollbackPoint(id,"1.0.0",reserve);
        Assert(reservations==1 && releases==1 && File.ReadAllText(Path.Combine(data,"history.txt"))=="older private fixture",
            "explicit checkpoint neither mutates data nor leaves lease held");
        string home=Path.Combine(profile,"Plugins","CatalogRollback-v2",id);
        string[] points=Directory.GetDirectories(home,"point-*");
        Assert(points.Length==1 && File.Exists(Path.Combine(points[0],"package.asplugin")) &&
            File.ReadAllText(Path.Combine(points[0],"data","sub","unlisted.txt"))=="older nested fixture","complete actual pair");
        Install(store,two);
        store.SetEnabled(id,true);
        File.WriteAllText(Path.Combine(data,"history.txt"),"newer private fixture");
        Reject(delegate { Install(store,one); },"ordinary install still rejects downgrade");
        Reject(delegate { store.InstallOlderCatalog(one,id,"1.0.0","other/wrong","2.0.0",HashFile(one),
            delegate { confirmations++; return true; },reserve); },"foreign repository");
        Reject(delegate { store.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"2.0.0",new string('0',64),
            delegate { confirmations++; return true; },reserve); },"wrong artifact digest");
        string altered=Package(root,ReleaseManifest("1.0.0",id),"bin/alternate.txt",true);
        Reject(delegate { store.InstallOlderCatalog(altered,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(altered),
            delegate { confirmations++; return true; },reserve); },"same version but different bytes");
        string checkpointData=Path.Combine(points[0],"data","history.txt");
        File.WriteAllText(checkpointData,"synthetic tampering");
        Reject(delegate { store.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(one),
            delegate { confirmations++; return true; },reserve); },"corrupt paired data");
        File.WriteAllText(checkpointData,"older private fixture");
        bool locked=false;
        using (var userLock=new FileStream(Path.Combine(data,"history.txt"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            try { store.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(one),
                delegate { confirmations++; return true; },reserve); }
            catch (IOException error) { locked=error.Message.Contains("locked") || error.Message.Contains("\u0437\u0430\u043d\u044f\u0442"); }
        }
        Assert(locked && File.ReadAllText(Path.Combine(data,"history.txt"))=="newer private fixture",
            "externally open data must block without modification");
        Assert(confirmations==0 && reservations==1 && store.IsEnabled(id),"invalid candidates changed confirmation/enable");
        Assert(store.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(one),
            delegate { confirmations++; return false; },reserve)==null && reservations==1 && store.IsEnabled(id),
            "decline did not stop or change active plugin");
        bool stagingFailure=false;
        failBeforeCatalogJournal=true;
        try {
            bool resumed = false;
            try {
                store.InstallOlderCatalogWithRecovery(one,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(one),
                    delegate { return true; },reserve, delegate(string resumedId) {
                        resumed=resumedId==id && store.IsEnabled(id) && store.ReadInstalled(id).Version=="2.0.0";
                    });
            } finally { Assert(resumed,"verified previous package was not offered for runtime restart"); }
        } catch(IOException error) { stagingFailure=error.Message=="synthetic pre-journal failure"; }
        finally { failBeforeCatalogJournal=false; }
        Assert(stagingFailure && Directory.GetDirectories(home,"retained-*").Length==0 &&
            store.IsEnabled(id) && store.ReadInstalled(id).Version=="2.0.0" &&
            File.ReadAllText(Path.Combine(data,"history.txt"))=="newer private fixture" &&
            File.ReadAllText(checkpointData)=="older private fixture","pre-journal failure leaked staging or changed active/backup data");
        Assert(store.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(one),
            delegate { confirmations++; Assert(store.ReadInstalled(id).Version=="2.0.0","confirmation before swap"); return true; },reserve).Version=="1.0.0",
            "matching package plus data point is actionable");
        Assert(reservations==releases && !store.IsEnabled(id),"older package auto-started or leaked reservation");
        Assert(File.ReadAllText(Path.Combine(data,"history.txt"))=="older private fixture" &&
            File.ReadAllText(Path.Combine(data,"sub","unlisted.txt"))=="older nested fixture",
            "matched private data did not restore byte-for-byte");
        string retained=Directory.GetDirectories(home,"retained-*")[0];
        Assert(File.Exists(Path.Combine(retained,"point.json")) &&
            File.Exists(Path.Combine(retained,"package","bin","two.txt")) &&
            File.ReadAllText(Path.Combine(retained,"data","history.txt"))=="newer private fixture" &&
            File.ReadAllText(Path.Combine(points[0],"data","history.txt"))=="older private fixture","both coherent pairs retained");

        Install(store,three); // Normal newer-version treatment stays in place.
        File.WriteAllText(Path.Combine(data,"history.txt"),"third private fixture");
        Assert(store.InstallOlderCatalog(two,id,"2.0.0",CatalogRepository,"3.0.0",HashFile(two),
            delegate { return true; },reserve).Version=="2.0.0" &&
            File.ReadAllText(Path.Combine(data,"history.txt"))=="newer private fixture",
            "verified retained pair must be usable on a later, separate downgrade");
        Assert(File.ReadAllText(Path.Combine(retained,"data","history.txt"))=="newer private fixture" &&
            File.Exists(Path.Combine(retained,"package","bin","two.txt")) && reservations==releases,
            "reuse must not consume the previous coherent pair");

        var other=new PluginPackageStore(Path.Combine(root,"catalog-empty"));
        Install(other,two);
        Assert(other.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(one),
            delegate { return true; },reserve)!=null && !other.IsEnabled(id),"empty/absent data allows verified downgrade");
        var stale=new PluginPackageStore(Path.Combine(root,"catalog-stale"));
        Install(stale,two);
        Reject(delegate { stale.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(one),
            delegate { Install(stale,three); return true; },reserve); },"installed version changed after explicit approval");
        Assert(stale.ReadInstalled(id).Version=="3.0.0" && reservations==releases,"stale offer overwrote current package");
        string staleData=stale.GetDataDirectory(id);
        File.WriteAllText(Path.Combine(staleData,"keep.txt"),"preserve unpaired");
        int before=confirmations;
        Reject(delegate { stale.InstallOlderCatalog(one,id,"1.0.0",CatalogRepository,"3.0.0",HashFile(one),
            delegate { confirmations++; return true; },reserve); },"nonempty without verified pair");
        Assert(confirmations==before && File.ReadAllText(Path.Combine(staleData,"keep.txt"))=="preserve unpaired" &&
            stale.ReadInstalled(id).Version=="3.0.0","unpaired case modified data or called confirmation");
        for(int step=0;step<=4;step++) CatalogInterrupted(root,step);
        CatalogInterrupted(root,3,true);
    }

    public static void ReparseCheck(string root) {
        string profile=Path.Combine(root,"profile"), id="example.reparse";
        var store=new PluginPackageStore(profile);
        Install(store,Package(root,ReleaseManifest("2.0.0",id),"bin/two.txt",true));
        string older=Package(root,ReleaseManifest("1.0.0",id),"bin/one.txt",true);
        bool confirmed=false, reserved=false;
        Reject(delegate {
            store.InstallOlderCatalog(older,id,"1.0.0",CatalogRepository,"2.0.0",HashFile(older),
                delegate { confirmed=true; return true; },
                delegate { reserved=true; return new CatalogLease(null); });
        },"linked plugin data");
        Assert(!confirmed && !reserved && store.ReadInstalled(id).Version=="2.0.0" &&
            File.ReadAllText(Path.Combine(root,"other","keep.txt"))=="outside fixture",
            "linked data was touched or allowed process shutdown");
    }

    static void CatalogInterrupted(string root,int step,bool corrupt=false) {
        string id="example.weartest", token=Guid.NewGuid().ToString("N");
        string profile=Path.Combine(root,"catalog-interrupted-"+step+(corrupt?"-corrupt":""));
        var store=new PluginPackageStore(profile);
        var other=new PluginPackageStore(Path.Combine(profile,"fixture"));
        Install(store,Package(root,ReleaseManifest("2.0.0",id),"bin/two.txt",true));
        store.SetEnabled(id,true);
        Install(other,Package(root,ReleaseManifest("1.0.0",id),"bin/one.txt",true));
        string plugins=Path.Combine(profile,"Plugins"), installed=Path.Combine(plugins,"Installed");
        string target=Path.Combine(installed,id), stage=Path.Combine(installed,".stage-"+token);
        Directory.Move(Path.Combine(profile,"fixture","Plugins","Installed",id),stage);
        string activeData=store.GetDataDirectory(id);
        File.WriteAllText(Path.Combine(activeData,"history.txt"),"before-"+step);
        string tx=Path.Combine(plugins,"CatalogRollback-v2",id,"retained-"+token);
        string retainedPackage=Path.Combine(tx,"package"), retainedData=Path.Combine(tx,"data");
        string candidateData=Path.Combine(tx,"candidate-data");
        Directory.CreateDirectory(candidateData);
        File.WriteAllText(Path.Combine(candidateData,"history.txt"),"candidate-"+step);
        string oldCode=(string)StoreCall("CodeFingerprint",target), newCode=(string)StoreCall("CodeFingerprint",stage);
        string oldData=(string)StoreCall("DataFingerprint",activeData), newData=(string)StoreCall("DataFingerprint",candidateData);
        string marker=Path.Combine(installed,".update-"+id+".json");
        File.WriteAllText(marker,"{\"id\":\""+id+"\",\"token\":\""+token+
            "\",\"oldVersion\":\"2.0.0\",\"newVersion\":\"1.0.0\",\"format\":2,"+
            "\"oldCode\":\""+oldCode+"\",\"newCode\":\""+newCode+"\",\"oldData\":\""+oldData+
            "\",\"newData\":\""+newData+"\"}");
        if(step>=1)Directory.Move(target,retainedPackage);
        if(step>=2)Directory.Move(activeData,retainedData);
        if(step>=3)Directory.Move(candidateData,activeData);
        if(step>=4)Directory.Move(stage,target);
        Reject(delegate { new LegacyBeta21(installed).Read(id); },"exact beta21 reader must reject pending format 2 at "+step);
        Assert(File.Exists(marker),"legacy reader touched pending update");
        if(corrupt) File.WriteAllText(Path.Combine(activeData,"history.txt"), "unrecognized current data");
        var recovered=new PluginPackageStore(profile);
        var row=recovered.List()[0];
        if(corrupt) {
            Assert(row.Error!=null && !row.Enabled && File.Exists(marker) &&
                File.Exists(Path.Combine(retainedPackage,"bin","two.txt")) &&
                File.ReadAllText(Path.Combine(retainedData,"history.txt"))=="before-"+step &&
                File.ReadAllText(Path.Combine(activeData,"history.txt"))=="unrecognized current data",
                "ambiguous recovery must preserve all files and remain unavailable");
            Reject(delegate { string executable; recovered.ReadEnabled(id,out executable); },"unknown crash state executable");
            return;
        }
        Assert(row.Error==null && row.Enabled==(step<4) && row.Manifest.Version==(step<4?"2.0.0":"1.0.0"),
            "recovery selected wrong package at "+step);
        Assert(File.ReadAllText(Path.Combine(activeData,"history.txt"))==(step<4?"before-":"candidate-")+step,
            "recovery paired wrong version with data at "+step);
        if(step==4) Assert(File.Exists(Path.Combine(retainedPackage,"bin","two.txt")) &&
            File.ReadAllText(Path.Combine(retainedData,"history.txt"))=="before-"+step,"commit must retain old coherent pair");
        else Assert(!Directory.Exists(tx),"aborted replay leaked a verified candidate-only transaction");
        Assert(!File.Exists(marker)&&recovered.List()[0].Manifest.Version==row.Manifest.Version,"idempotent recovery at "+step);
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
            CatalogDowngradeChecks(root);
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
    $type = $result.CompiledAssembly.GetType('AppShelf.PluginPackageTests')
    $type.GetMethod('Run').Invoke($null,@())
    $tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    $fixture = Join-Path $tempBase ('AppShelf-RollbackReparse-' + [Guid]::NewGuid().ToString('N'))
    $resolved = [IO.Path]::GetFullPath($fixture)
    if (!$resolved.StartsWith($tempBase, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolved) -notmatch '^AppShelf-RollbackReparse-[a-f0-9]{32}$') {
        throw 'Refuse to create rollback junction outside isolated test directory.'
    }
    $other = Join-Path $resolved 'other'
    $data = Join-Path $resolved 'profile\Plugins\Data'
    $link = Join-Path $data 'example.reparse'
    try {
        [void][IO.Directory]::CreateDirectory($other)
        [IO.File]::WriteAllText((Join-Path $other 'keep.txt'), 'outside fixture')
        [void][IO.Directory]::CreateDirectory($data)
        $null = New-Item -ItemType Junction -Path $link -Target $other -ErrorAction Stop
        if (([IO.File]::GetAttributes($link) -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
            throw 'Rollback junction fixture is not a reparse point.'
        }
        $type.GetMethod('ReparseCheck').Invoke($null,@($resolved))
    } finally {
        # Unlink the checked isolated junction without traversing it.
        if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link, $false) }
        if ([IO.Directory]::Exists($resolved)) { [IO.Directory]::Delete($resolved, $true) }
    }
} finally { $provider.Dispose() }
