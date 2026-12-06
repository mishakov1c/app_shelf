# Actual candidate archive and installer, disposable synthetic data. Never execute a plugin.
param([string]$Package)
$ErrorActionPreference='Stop'
if(-not $Package){Write-Output 'SKIP: actual package integration is run by ClipboardPlugin CI with -Package.';return}
$root=Split-Path $PSScriptRoot -Parent
$packagePath=(Resolve-Path -LiteralPath $Package).Path
$provider=New-Object Microsoft.CSharp.CSharpCodeProvider
try{
 $source=[IO.File]::ReadAllText((Join-Path $root 'PluginPackages.cs'))
 $harness=@'
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Security.Cryptography;
namespace AppShelf {
public static class ClipboardPackageUpgradeTests {
 static void Assert(bool value,string message){if(!value)throw new Exception(message);}
 static string Hash(string path){using(var sha=SHA256.Create())using(var stream=File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(stream));}
 public static void Run(string package){
  string root=Path.Combine(Path.GetTempPath(),"opencode","ClipboardPackageUpgrade-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(root);
  try{
   const string id="mishakov1c.clipboard";
   string old=Path.Combine(root,"synthetic-previous.asplugin");
   using(var input=ZipFile.OpenRead(package))
   using(var output=ZipFile.Open(old,ZipArchiveMode.Create)){
    foreach(var entry in input.Entries){
     using(var src=entry.Open())using(var dest=output.CreateEntry(entry.FullName).Open()){
      if(entry.FullName=="plugin.json"){
       string manifest;using(var reader=new StreamReader(src))manifest=reader.ReadToEnd();
        Assert(manifest.Contains("\"version\": \"0.5.3\""),"candidate version");
        byte[] bytes=Encoding.UTF8.GetBytes(manifest.Replace("\"version\": \"0.5.3\"","\"version\": \"0.5.2\""));
       dest.Write(bytes,0,bytes.Length);
      }else src.CopyTo(dest);
     }
    }
   }
   var store=new PluginPackageStore(Path.Combine(root,"profile"));
   Assert(store.Install(old,delegate{return true;}).Version=="0.5.2","synthetic old manifest install");
   string data=store.GetDataDirectory(id),backup=Path.Combine(root,"backup");
   Directory.CreateDirectory(backup);
   string[] names={"history.sqlite","privacy.json","settings.json","manager.json","recording.json","hotkey.json","history-hotkey.json"};
   string[] hashes=new string[names.Length];
   for(int i=0;i<names.Length;i++){
    string path=Path.Combine(data,names[i]);File.WriteAllText(path,"synthetic-sentinel-"+names[i],new UTF8Encoding(false));hashes[i]=Hash(path);
   }
   // Sentinels prove installer opacity/byte preservation, not SQLite migration or old executable behavior.
   store.SetEnabled(id,true);
    Assert(store.Install(package,delegate{return true;},id,null,backup,true).Version=="0.5.3","actual candidate upgrade");
   // 2.33.0: the upgrade preserves the explicit enable state; the host restarts the plugin automatically.
   Assert(store.List()[0].Enabled,"upgrade keeps the explicit user enable state");
   for(int i=0;i<names.Length;i++)Assert(Hash(Path.Combine(data,names[i]))==hashes[i],"upgrade changed "+names[i]);
   string[] previous=Directory.GetFiles(Path.Combine(backup,"BeforePluginUpdate"),"*.asplugin");
   Assert(previous.Length==1,"previous package backup");
   Assert(PluginPackageStore.ReadArchivedManifest(previous[0],id).Version=="0.5.2","old package backup validated");
   string before=Hash(previous[0]);
   bool equalRejected=false;
   try{store.Install(package,delegate{return true;},id,null,backup,true);}catch(InvalidDataException){equalRejected=true;}
   Assert(equalRejected,"same version requires explicit reinstall permission");
   Assert(store.Install(package,delegate{return false;},id,null,backup,true,null,true)==null,"reinstall cancellation");
   for(int i=0;i<names.Length;i++)Assert(Hash(Path.Combine(data,names[i]))==hashes[i],"cancellation changed "+names[i]);
    Assert(store.Install(package,delegate{return true;},id,null,backup,true,null,true).Version=="0.5.3","explicit repeat install");
   Assert(Hash(previous[0])==before,"repeat install changed existing backup");
   for(int i=0;i<names.Length;i++)Assert(Hash(Path.Combine(data,names[i]))==hashes[i],"repeat changed "+names[i]);
   bool rejected=false;
   try{store.Install(package,delegate{return true;},id,null,backup,true,new string('0',64));}catch(InvalidDataException){rejected=true;}
    Assert(rejected&&store.ReadInstalled(id).Version=="0.5.3","bad hash did not preserve installed version");
   for(int i=0;i<names.Length;i++)Assert(Hash(Path.Combine(data,names[i]))==hashes[i],"failed install changed "+names[i]);
   string inventory=Encoding.UTF8.GetString(store.CaptureBackup());
   Assert(!inventory.Contains("synthetic-sentinel")&&!inventory.Contains("history.sqlite"),"history leaked into backup");
    Console.WriteLine("PASS: actual Clipboard beta archive, synthetic 0.5.2 manifest upgrade/reinstall/hash refusal; seven data sentinels and prior backup unchanged; no private data in backup");
  }finally{Directory.Delete(root,true);}
 }
}}
'@
 $parameters=New-Object System.CodeDom.Compiler.CompilerParameters
 $parameters.GenerateInMemory=$true
 foreach($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.IO.Compression.dll','System.IO.Compression.FileSystem.dll')){[void]$parameters.ReferencedAssemblies.Add($ref)}
 $result=$provider.CompileAssemblyFromSource($parameters,[string[]]@($source,$harness))
 if($result.Errors.HasErrors){throw ($result.Errors|Out-String)}
 $result.CompiledAssembly.GetType('AppShelf.ClipboardPackageUpgradeTests').GetMethod('Run').Invoke($null,@($packagePath))
}finally{$provider.Dispose()}
