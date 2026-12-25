using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using AppShelf;

internal static class ActiveInboxUpgradeProbe
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const string Space = "12345678-1234-4234-8234-123456789abc";
    private static Type Product(string name) { return typeof(AppConfig).Assembly.GetType("AppShelf." + name, true); }
    private static object Invoke(Type type, object target, string name, params object[] args)
    {
        var flags = BindingFlags.Public | BindingFlags.NonPublic |
            (target == null ? BindingFlags.Static : BindingFlags.Instance);
        var methods = type.GetMethods(flags).Where(m => m.Name == name && m.GetParameters().Length == args.Length).ToArray();
        if (methods.Length != 1)
            throw new MissingMethodException(type.FullName + "." + name + " (" + args.Length +
                " parameters): expected one method, found " + methods.Length);
        try { return methods[0].Invoke(target, args); }
        catch (Exception error) { throw new InvalidOperationException("Upgrade probe call failed: " + methods[0], error); }
    }
    private static object New(Type type, params object[] args)
    {
        // Select only the exact instance constructor; a zero-argument type
        // initializer must not compete with the default instance constructor.
        // The probe calls this with (), or (string path), on both versions.
        var signature = args.Select(arg => arg.GetType()).ToArray();
        var ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, signature, null);
        if (ctor == null)
            throw new MissingMethodException(type.FullName + "(" +
                String.Join(", ", signature.Select(t => t.FullName).ToArray()) + ")");
        try { return ctor.Invoke(args); }
        catch (Exception error) { throw new InvalidOperationException("Upgrade probe constructor failed: " + type.FullName, error); }
    }
    private static void Check(bool value, string reason) { if (!value) throw new InvalidDataException(reason); }
    private static string Serialize(object value)
    {
        using (var stream = new MemoryStream())
        {
            new DataContractJsonSerializer(value.GetType()).WriteObject(stream, value);
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }
    private static ReminderDocument Load()
    {
        string warning; bool safe;
        var document = ReminderStore.Load(out warning, out safe);
        Check(safe && warning == null, "Reminder profile failed to load");
        return document;
    }
    private static AppConfig ReadSettings()
    {
        string warning; bool safe;
        var config = ConfigStore.Load(out warning, out safe);
        Check(safe && warning == null, "Profile settings failed to load");
        return config;
    }
    private static string ActiveSnapshot(string folder)
    {
        var config=ReadSettings();
        Check(!config.CloseToTrayEnabled,"isolated startup configuration changed to close-to-tray");
        Console.WriteLine("Synthetic config CloseToTray="+config.CloseToTray+", auto-backups="+config.AutomaticBackupsEnabled+", auto-update="+config.AutoCheckUpdatesAtStartup);
        var t=Product("SqliteReminderStore"); var db=New(t,Path.Combine(folder,"reminders.sqlite"));
        string binding=(string)Invoke(t,db,"ReadSyncBinding");
        Check(!String.IsNullOrEmpty(binding)&&(bool)Invoke(t,db,"SnapshotEnabled")&&
            (bool)Invoke(t,db,"CanEditInbox")&&(bool)Invoke(t,db,"CanEditReminder"),"active v3 bound gate lost");
        object[] revision={0L}; var doc=(ReminderDocument)Invoke(t,db,"ReadSnapshot",revision);
        var inbox=doc.Reminders.Single(r=>r.Id=="00000000-0000-4000-8000-000000000001");
        Check(inbox.Title=="Queued active Inbox edit"&&inbox.DueLocal==null&&inbox.TaskCompleted==false&&
            (string)typeof(ReminderItem).GetField("Kind",All).GetValue(inbox)=="inbox"&&
            (string)typeof(ReminderItem).GetField("InboxRank",All).GetValue(inbox)=="1024"&&
            (string)typeof(ReminderItem).GetField("ScheduleEpoch",All).GetValue(inbox)=="00000000-0000-4000-8000-000000000011",
            "active Inbox payload or order lost");
        Check(doc.Reminders.Count==2&&doc.Reminders.Any(r=>r.Id=="scheduled-existing"),"scheduled or Inbox records lost/duplicated");
        var pending=(IEnumerable)Invoke(t,db,"ReadPendingChanges",Int32.MaxValue);
        var q=new List<string>();
        foreach(var row in pending)q.Add(Serialize(row)+"|"+row.GetType().GetField("UnreviewedDelete",All).GetValue(row));
        q.Sort(StringComparer.Ordinal);
        Check(q.Count>0&&q.Count==(int)Invoke(t,db,"PendingChangeCount"),"active pending queue lost");
        var meta=(Dictionary<string,string>)Invoke(t,db,"LoadSnapshots",binding);
        Check(meta.ContainsKey("inbox.active")&&meta["inbox.activeVerified"]=="true"&&meta.ContainsKey("own"),"verified active metadata lost");
        var health=Product("ReminderSyncHealth");var state=Invoke(health,null,"Read");
        Check((bool)health.GetField("Paused",All).GetValue(state),"real sync unexpectedly resumed");
        var cloud=Product("ReminderSyncSettings");var settings=Invoke(cloud,null,"Load");
        Check(settings!=null&&(string)cloud.GetField("FolderUrl",All).GetValue(settings)=="https://example.invalid/reminder-fixture",
            "isolated cloud settings changed");
        return binding+"\n"+revision[0]+"\n"+Serialize(doc)+"\n"+String.Join("\n",q)+"\n"+
            String.Join("\n",meta.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>Serialize(p.Key)+":"+Serialize(p.Value)))+"\n"+Serialize(settings);
    }
    [STAThread]
    private static int Main(string[] args)
    {
        try {
            Invoke(typeof(ConfigStore),null,"UseDataDirectory",args[1]);
            string current=ActiveSnapshot(args[1]);
            if(args[0]=="capture")File.WriteAllText(args[2],current);
            else if(args[0]=="verify")Check(File.ReadAllText(args[2])==current,
                "active upgrade changed document, revision, exact queue, binding or verified snapshot cache");
            else throw new ArgumentException("phase");
            Console.WriteLine("PASS exact executable active v3 "+args[0]+"; Inbox rank/epoch, queue, active gate and cached heads preserved");
            return 0;
        }catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
