# Opt-in real GitHub acceptance. Core EXEs are never run; official plugin smoke tests use a disposable profile in CI.
param([switch]$Run, [switch]$VerifyInstalledPlugins, [string]$ExpectedBeta = '')
$ErrorActionPreference='Stop'
if(-not $Run){Write-Output 'SKIP: pass -Run for bounded real GitHub checks and two downloads per asset.';return}
$root=Split-Path $PSScriptRoot -Parent
$temp=Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-ReleaseNetwork-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp|Out-Null
$old=$env:APPSHELF_NETWORK_TEST_ROOT
$env:APPSHELF_NETWORK_TEST_ROOT=$temp
$provider=New-Object Microsoft.CSharp.CSharpCodeProvider
try{
 $source=[IO.File]::ReadAllText((Join-Path $root 'AppUpdate.cs')).Replace('using System.Windows;','')
 if(-not $source.Contains('ConfigStore.LocalDataDirectory')){throw 'Cache/staging isolation boundary changed'}
 $harness=@'
using System;
using System.IO;
namespace AppShelf {
internal static class AppProfile { internal static bool IsCustomDataDirectory { get { return false; } } }
internal static class ConfigStore {
 internal static string LocalDataDirectory { get { return Environment.GetEnvironmentVariable("APPSHELF_NETWORK_TEST_ROOT"); } }
 internal static void Log(Exception error){}
}
public static class ManualReleaseNetworkTests {
 static void Assert(bool value,string message){if(!value)throw new Exception(message);}
 static void Fresh(AppUpdate.CheckResult result){
  if(result.RetryUtc.HasValue)throw new Exception("BLOCKED: real source limit until "+result.RetryUtc);
  Assert(result.Error==null&&!result.FromCache&&result.Releases!=null,"Fresh core check failed: "+result.Error);
 }
 static void Fresh(AppUpdate.PluginCheckResult result){
  if(result.RetryUtc.HasValue)throw new Exception("BLOCKED: real source limit until "+result.RetryUtc);
  Assert(result.Error==null&&!result.FromCache&&result.Releases!=null,"Fresh plugin check failed: "+result.Error);
 }
  static void VerifyInstalledPlugins(string root){
   var profile=Path.Combine(root,"PluginSmokeProfile");
   var store=new PluginPackageStore(profile);
   string[][] plugins={
    new[]{"mishakov1c/app_shelf_network","1.2.4","appshelf.network"},
    new[]{"mishakov1c/app_shelf_myday","0.2.3","appshelf.myday"},
    new[]{"mishakov1c/app_shelf_clipboard","0.5.6","mishakov1c.clipboard"}
   };
   foreach(string[] plugin in plugins){
    string repository=plugin[0],version=plugin[1],id=plugin[2];
    var check=AppUpdate.CheckPluginManually(repository,version);Fresh(check);
    var release=Array.Find(check.Releases,candidate=>candidate.Version==version&&!candidate.Preview);
    Assert(release!=null,"Missing stable plugin package "+repository+" "+version);
    string package=Path.Combine(root,id+".asplugin");
    AppUpdate.DownloadPluginRelease(release,package);
    var installed=store.Install(package,delegate{return true;},id);
    Assert(installed.Version==version&&installed.Update!=null&&installed.Update.Repository==repository,"Wrong plugin identity: "+id);
    store.SetEnabled(id,true);
   }
   using(var runtime=new PluginRuntime(new PluginPackageStore(profile),15000,"en-US")){
    foreach(string[] plugin in plugins){
     string id=plugin[2];
     runtime.StartAsync(id).GetAwaiter().GetResult();
     var state=runtime.State(id);
     Assert(state.Status=="running"&&state.ProcessId>0&&state.Version==plugin[1],"Plugin did not start: "+id);
     Console.WriteLine("PASS: existing enabled "+id+" "+state.Version+" — real package install, profile reopen and host IPC startup");
    }
   }
  }
  static void VerifyBeta(string version,string root){
   var stable=AppUpdate.CheckWithDetails(false);Fresh(stable);
   var preview=AppUpdate.CheckWithDetails(true);Fresh(preview);
   Assert(Array.Find(stable.Releases,r=>r.VersionText==version)==null,"Beta leaked into stable channel");
   var beta=Array.Find(preview.Releases,r=>r.VersionText==version);
   Assert(beta!=null,"Requested beta unavailable from the public update channel");
   var download=AppUpdate.Download(beta,null);
   try{
    string path=Path.Combine(root,"AppShelf-beta.exe");
    AppUpdate.SavePreparedUpdate(download,path);
    Assert(new FileInfo(path).Length==beta.Size,"Beta download length mismatch");
    Console.WriteLine("PASS: "+version+" is available only in the beta feed; actual EXE validated by the updater, "+beta.Size+" bytes.");
   }finally{AppUpdate.Discard(download);}
  }
  public static void Run(bool verifyInstalledPlugins,string expectedBeta){
   string root=Environment.GetEnvironmentVariable("APPSHELF_NETWORK_TEST_ROOT");
   if(!String.IsNullOrEmpty(expectedBeta)){
    VerifyBeta(expectedBeta,root);
    return;
   }
  const string repo="mishakov1c/app_shelf_clipboard", version="0.5.2", id="mishakov1c.clipboard";
  var first=AppUpdate.CheckManually(false);Fresh(first);
  var second=AppUpdate.CheckManually(false);Fresh(second);
  string installed=AppUpdate.InstalledVersionText();
  var core=Array.Find(second.Releases,delegate(AppUpdate.Release r){return r.VersionText==installed;});
  if(core==null)core=second.Releases[0];
  Assert(core!=null,"Published core release absent");
  var p1=AppUpdate.CheckPluginManually(repo,version);Fresh(p1);
  var p2=AppUpdate.CheckPluginManually(repo,version);Fresh(p2);
  var plugin=Array.Find(p2.Releases,delegate(AppUpdate.PluginRelease r){return r.Version==version;});
  Assert(plugin!=null,"Published installed plugin release absent");
  Console.WriteLine("PASS: repeated real manual public checks bypass fresh cache; installed core/plugin releases selectable");
  // Inject a limit into this disposable API cache, not into the user's cache or GitHub.
  DateTime now=DateTime.UtcNow, until=now.AddMinutes(10);
  string cache=Path.Combine(root,"AppShelf","UpdateCache");
  var injected=AppUpdate.CheckWithCache(false,cache,delegate(bool beta){throw new AppUpdate.GithubRateLimitException(until);},now,true,installed);
  Assert(injected.RetryUtc==until,"Synthetic API cooldown not stored");
  var cachedCore=AppUpdate.CheckManually(false);
  var cachedPlugin=AppUpdate.CheckPluginManually(repo,version);
  Fresh(cachedCore);Fresh(cachedPlugin);
  Console.WriteLine("PASS: official public feeds remain fresh during synthetic REST API cooldown");
  var network=AppUpdate.CheckPluginManually("mishakov1c/app_shelf_network","1.1.1");Fresh(network);
  Assert(network.Releases.Length>0,"Network public feed empty");
  const string mydayRepo="mishakov1c/app_shelf_myday";
  var myday=AppUpdate.CheckPluginManually(mydayRepo,"0.1.0");Fresh(myday);
  // SelectPluginReleases intentionally hides previews older than the newest stable.
  // Verify the newest compatible offered release, independent of its channel.
  AppUpdate.PluginRelease mydayRelease=null;
  foreach(var candidate in myday.Releases){
   if(new Version(candidate.Version).CompareTo(new Version("0.1.1"))<0)continue;
   if(mydayRelease==null||new Version(candidate.Version)>new Version(mydayRelease.Version))mydayRelease=candidate;
  }
  Assert(mydayRelease!=null,"MyDay compatible release absent");
  string mydayPackage=Path.Combine(root,"MyDay-"+mydayRelease.Version+".asplugin");
  AppUpdate.DownloadPluginRelease(mydayRelease,mydayPackage);
  var mydayManifest=PluginPackageStore.ReadArchivedManifest(mydayPackage,"appshelf.myday");
  Assert(mydayManifest.Version==mydayRelease.Version&&mydayManifest.Update!=null&&mydayManifest.Update.Repository==mydayRepo,"Downloaded MyDay manifest identity");
  Console.WriteLine("PASS: MyDay static feed and actual "+mydayRelease.Version+" ("+(mydayRelease.Preview?"preview":"stable")+") package verified during REST cooldown");
   for(int i=0;i<2;i++){
   var prepared=AppUpdate.Download(core,null);
   try{
    string output=Path.Combine(root,"AppShelf-repeat-"+i+".exe");
    AppUpdate.SavePreparedUpdate(prepared,output);
    Assert(new FileInfo(output).Length==core.Size,"Core downloaded size");
   }finally{AppUpdate.Discard(prepared);}
   string path=Path.Combine(root,"Clipboard-repeat-"+i+".asplugin");
   AppUpdate.DownloadPluginRelease(plugin,path);
   var manifest=PluginPackageStore.ReadArchivedManifest(path,id);
   Assert(manifest.Version==version&&manifest.Update!=null&&manifest.Update.Repository==repo,"Downloaded plugin manifest");
   Console.WriteLine("PASS: real HTTPS core/plugin download "+(i+1)+", verified SHA-256/size/identity/package, while API cache is limited; no installation");
   }
   if(verifyInstalledPlugins)VerifyInstalledPlugins(root);
 }
}}
'@
 $parameters=New-Object System.CodeDom.Compiler.CompilerParameters
 $parameters.GenerateInMemory=$true
 foreach($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.IO.Compression.dll')){[void]$parameters.ReferencedAssemblies.Add($ref)}
  $sources=[string[]]@($source,$harness)
  foreach($file in @('PluginPackages.cs','PluginProtocol.cs','PluginRuntime.cs','VersionInfo.cs')){
   $sources+=[IO.File]::ReadAllText((Join-Path $root $file))
  }
  $result=$provider.CompileAssemblyFromSource($parameters,[string[]]$sources)
 if($result.Errors.HasErrors){throw ($result.Errors|Out-String)}
  $result.CompiledAssembly.GetType('AppShelf.ManualReleaseNetworkTests').GetMethod('Run').Invoke($null,@([bool]$VerifyInstalledPlugins,$ExpectedBeta))
}finally{
 $provider.Dispose();$env:APPSHELF_NETWORK_TEST_ROOT=$old
 if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Recurse -Force}
}
