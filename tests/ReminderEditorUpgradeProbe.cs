using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using AppShelf;

internal static class ReminderEditorUpgradeProbe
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
    private static string Snapshot(string folder, bool customShortcuts, bool expectExtraSettings)
    {
        var config = ReadSettings();
        Check(config.WeatherCity == "Synthetic reminder editor upgrade" &&
            config.CheckBetaUpdates && !config.ShowWeather && config.RemindersSoundEnabled == false,
            "Existing local settings changed");
        if (expectExtraSettings)
        {
            Check((bool?)typeof(AppConfig).GetField("NotificationsMuted", All).GetValue(config) == true &&
                (string)typeof(AppConfig).GetField("AntiIdleScope", All).GetValue(config) == "both" &&
                (int)typeof(AppConfig).GetField("AntiIdleKey", All).GetValue(config) == 19 &&
                (int)typeof(AppConfig).GetField("AntiIdleSeconds", All).GetValue(config) == 120 && !config.RdpKeepAwake,
                "Existing mute or antiidle settings changed (native input stays disabled)");
        }
        FieldInfo shortcuts = typeof(AppConfig).GetField("ReminderQuickTimes", All);
        if (customShortcuts)
        {
            Check(shortcuts != null, "Beta shortcut field lost");
            var actual = (Array)shortcuts.GetValue(config);
            Check(actual != null && actual.Length == 2, "Custom quick times lost");
            object first = actual.GetValue(0), second = actual.GetValue(1);
            var type = first.GetType();
            Check((string)type.GetField("Kind").GetValue(first) == "after" &&
                (int)type.GetField("Minutes").GetValue(first) == 17 &&
                (string)type.GetField("Kind").GetValue(second) == "tomorrow" &&
                (int)type.GetField("Minutes").GetValue(second) == 485, "Custom quick time order or parameters changed");
        }
        else if (shortcuts != null)
            Check(shortcuts.GetValue(config) == null, "Legacy profile must use the default shortcut set");
        var current = Load();
        Check(current.Reminders.Exists(x => x.Id == "monthly" && x.Title.Length == 230 &&
            x.RepeatDay == 31 && x.Favorite && x.ExcludedSlots != null && x.ExcludedSlots.Contains("2035-03-31T10:30:00")), "Long title, monthly anchor or favorite lost");
        Check(current.Reminders.Exists(x => x.Id == "inactive" && !x.Active), "Inactive reminder lost");
        Check(current.Reminders.Exists(x => x.Id == "moved" && x.MovedByUser && x.Active && x.TaskCompleted == false &&
            x.DueLocal == "2035-04-02T14:00:00" && x.OriginalDueLocal == "2035-04-01T11:00:00"), "Explicit moved occurrence lost");
        Check(current.Reminders.Exists(x => x.Id == "completed" && !x.Active && x.TaskCompleted == true && !x.PendingAlert), "Previously completed occurrence lost");
        Type dbType = Product("SqliteReminderStore");
        object db = New(dbType, Path.Combine(folder, "reminders.sqlite"));
        Check((string)Invoke(dbType, db, "ReadSyncBinding") == Space, "Cloud binding changed");
        Check((bool)Invoke(dbType, db, "SnapshotEnabled"), "v2 mode was lost");
        var queue = (IEnumerable)Invoke(dbType, db, "ReadPendingChanges", 100);
        var changes = new List<string>();
        foreach (object value in queue)
            changes.Add(Serialize(value) + "|" + value.GetType().GetField("UnreviewedDelete", All).GetValue(value));
        int pending = (int)Invoke(dbType, db, "PendingChangeCount");
        Check(pending > 0 && changes.Count == pending, "Offline queue unavailable");
        changes.Sort(StringComparer.Ordinal);
        Type health = Product("ReminderSyncHealth");
        object state = Invoke(health, null, "Read");
        Check((bool)health.GetField("Paused", All).GetValue(state), "Automatic sync unexpectedly resumed");
        Type cloud = Product("ReminderSyncSettings");
        object settings = Invoke(cloud, null, "Load");
        Check(settings != null &&
            (string)cloud.GetField("FolderUrl", All).GetValue(settings) == "https://example.invalid/reminder-fixture" &&
            (string)cloud.GetField("Username", All).GetValue(settings) == "synthetic" &&
            (string)cloud.GetProperty("Password", All).GetValue(settings, null) == "synthetic-only", "Cloud connection settings changed");
        return Serialize(current) + "\n" + String.Join("\n", changes.ToArray()) + "\n" +
            Serialize(settings);
    }
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string phase = args[0], folder = args[1], capture = args[2];
            bool customShortcuts = args[3] == "2.38.0-beta.1" || args[3] == "2.38.0" || args[3] == "2.39.0-beta.1" || args[3] == "2.39.0-beta.2" || args[3] == "2.39.0" || args[3] == "2.40.0-beta.1" || args[3] == "2.40.0" || args[3] == "2.40.1-beta.1" || args[3] == "2.41.0-beta.1" || args[3] == "2.41.0-beta.2" || (args[3] == "2.42.0-beta.1" || args[3] == "2.42.0-beta.2" || args[3] == "2.42.0-beta.3" || args[3] == "2.42.0" || args[3] == "2.43.0-beta.2" || args[3] == "2.43.0-beta.3" || args[3] == "2.43.0" || args[3] == "2.44.0-beta.1" || args[3] == "2.44.0-beta.5" || args[3] == "2.44.0" || args[3] == "2.45.0-beta.1" || args[3] == "2.45.0-beta.2" || args[3] == "2.45.0-beta.3");
            bool expectExtraSettings = args[3] == "2.40.0-beta.1" || args[3] == "2.40.0" || args[3] == "2.40.1-beta.1" || args[3] == "2.41.0-beta.1" || args[3] == "2.41.0-beta.2" || (args[3] == "2.42.0-beta.1" || args[3] == "2.42.0-beta.2" || args[3] == "2.42.0-beta.3" || args[3] == "2.42.0" || args[3] == "2.43.0-beta.2" || args[3] == "2.43.0-beta.3" || args[3] == "2.43.0" || args[3] == "2.44.0-beta.1" || args[3] == "2.44.0-beta.5" || args[3] == "2.44.0" || args[3] == "2.45.0-beta.1" || args[3] == "2.45.0-beta.2" || args[3] == "2.45.0-beta.3");
            Invoke(typeof(ConfigStore), null, "UseDataDirectory", folder);
            if (phase == "portable-export-v2")
            {
                var row = new ReminderItem { Id="synthetic-epoch", Title="Synthetic converted scheduled task",
                    DueLocal="2035-06-15T09:00:00", Repeat="once", Active=true,
                    ExplicitlyActive=true, TaskCompleted=false };
                typeof(ReminderItem).GetField("Kind",All).SetValue(row,"scheduled");
                typeof(ReminderItem).GetField("ScheduleEpoch",All).SetValue(row,"2457da08-1b82-4346-b3f6-a3dc4541c84e");
                var v2=new ReminderDocument { Version=2 }; v2.Reminders.Add(row);
                string file=capture+".inbox-v2.json";
                Invoke(Product("BackupStore"),null,"ExportReminders",file,v2);
                var roundtrip=(ReminderDocument)Invoke(Product("BackupStore"),null,"ImportReminders",file);
                Check(roundtrip.Version==2&&roundtrip.Reminders.Count==1&&
                    (string)typeof(ReminderItem).GetField("ScheduleEpoch",All).GetValue(roundtrip.Reminders[0])=="2457da08-1b82-4346-b3f6-a3dc4541c84e",
                    "V2 portable roundtrip lost converted scheduled generation");
                Console.WriteLine("PASS candidate portable v2 roundtrip"); return 0;
            }
            if (phase == "portable-accept-v2")
            {
                var roundtrip=(ReminderDocument)Invoke(Product("BackupStore"),null,"ImportReminders",capture+".inbox-v2.json");
                Check(roundtrip.Version==2&&roundtrip.Reminders.Count==1&&
                    (string)typeof(ReminderItem).GetField("ScheduleEpoch",All).GetValue(roundtrip.Reminders[0])=="2457da08-1b82-4346-b3f6-a3dc4541c84e",
                    "Previous Inbox beta rejected compatible portable backup");
                Console.WriteLine("PASS previous Inbox beta accepts unchanged portable v2"); return 0;
            }
            if (phase == "portable-reject-v2")
            {
                bool rejected=false;
                try { Invoke(Product("BackupStore"),null,"ImportReminders",capture+".inbox-v2.json"); }
                catch(InvalidOperationException error) {
                    Exception cause=error;
                    while(cause.InnerException!=null)cause=cause.InnerException;
                    rejected=cause is InvalidDataException || cause is System.Runtime.Serialization.SerializationException;
                    if(!rejected)throw;
                }
                Check(rejected,"Old executable silently reinterpreted Inbox-era portable backup");
                Console.WriteLine("PASS old executable rejects converted schedule v2 portable backup"); return 0;
            }
            Type backendType = Product("SqliteProfileReminderStore");
            object backend = Invoke(backendType, null, "ForStartup", folder);
            Invoke(typeof(ReminderStore), null, "SelectBackend", backend);
            if (phase == "seed")
            {
                ConfigStore.Save(new AppConfig {
                    WeatherCity = "Synthetic reminder editor upgrade", CloseToTray = false,
                    ShowWeather = false, ShowNetwork = false, RdpKeepAwake = false,
                    RemindersSoundEnabled = false, AutomaticBackupsEnabled = false,
                    AutoCheckUpdatesAtStartup = false, AutoCheckCoreUpdates = false,
                    AutoCheckPluginUpdates = false, CheckBetaUpdates = true
                });
                if (customShortcuts)
                {
                    var config = ReadSettings();
                    var field = typeof(AppConfig).GetField("ReminderQuickTimes", All);
                    Check(field != null, "Beta shortcut field unavailable");
                    Type itemType = field.FieldType.GetElementType();
                    Array custom = Array.CreateInstance(itemType, 2);
                    object first = Activator.CreateInstance(itemType), second = Activator.CreateInstance(itemType);
                    itemType.GetField("Kind").SetValue(first, "after");
                    itemType.GetField("Minutes").SetValue(first, 17);
                    itemType.GetField("Kind").SetValue(second, "tomorrow");
                    itemType.GetField("Minutes").SetValue(second, 485);
                    custom.SetValue(first, 0);
                    custom.SetValue(second, 1);
                    field.SetValue(config, custom);
                    ConfigStore.Save(config);
                }
                if (expectExtraSettings)
                {
                    var config = ReadSettings();
                    typeof(AppConfig).GetField("NotificationsMuted", All).SetValue(config, (bool?)true);
                    typeof(AppConfig).GetField("AntiIdleScope", All).SetValue(config, "both");
                    typeof(AppConfig).GetField("AntiIdleKey", All).SetValue(config, 19);
                    typeof(AppConfig).GetField("AntiIdleSeconds", All).SetValue(config, 120);
                    ConfigStore.Save(config);
                }
                var doc = Load();
                doc.Reminders.Add(new ReminderItem { Id = "monthly", Title = new string('x', 230),
                    DueLocal = "2035-02-28T10:30:00", Repeat = "monthly", RepeatDay = 31,
                    Active = true, Favorite = true, ExcludedSlots = new[] { "2035-03-31T10:30:00" } });
                doc.Reminders.Add(new ReminderItem { Id = "inactive", Title = "Inactive",
                    DueLocal = "2035-03-01T09:05:00", Repeat = "once", Active = false,
                    ExplicitlyActive = false, OnceDeliveryConsumed = false, TaskCompleted = false });
                doc.Reminders.Add(new ReminderItem { Id = "moved", Title = "Moved occurrence",
                    DueLocal = "2035-04-02T14:00:00", OriginalDueLocal = "2035-04-01T11:00:00",
                    Repeat = "once", Active = true, MovedByUser = true, TaskCompleted = false });
                doc.Reminders.Add(new ReminderItem { Id = "completed", Title = "Completed occurrence",
                    DueLocal = "2035-04-03T10:00:00", Repeat = "once", Active = false,
                    OnceDeliveryConsumed = true, TaskCompleted = true });
                if ((args[3] == "2.42.0-beta.1" || args[3] == "2.42.0-beta.2" || args[3] == "2.42.0-beta.3" || args[3] == "2.42.0" || args[3] == "2.43.0-beta.2" || args[3] == "2.43.0-beta.3" || args[3] == "2.43.0" || args[3] == "2.44.0-beta.1" || args[3] == "2.44.0-beta.5" || args[3] == "2.44.0" || args[3] == "2.45.0-beta.1" || args[3] == "2.45.0-beta.2" || args[3] == "2.45.0-beta.3"))
                {
                    var inbox = new ReminderItem { Id="synthetic-upgrade-inbox",Title="Synthetic Inbox held during binding",
                        DueLocal=null,Repeat="once",Active=false,ExplicitlyActive=true,TaskCompleted=false };
                    typeof(ReminderItem).GetField("Kind",All).SetValue(inbox,"inbox");
                    typeof(ReminderItem).GetField("InboxRank",All).SetValue(inbox,"1024");
                    typeof(ReminderItem).GetField("ScheduleEpoch",All).SetValue(inbox,"3457da08-1b82-4346-b3f6-a3dc4541c84e");
                    doc.Version=2;
                    doc.Reminders.Add(inbox);
                }
                ReminderStore.Save(doc);
                Type dbType = Product("SqliteReminderStore");
                object db = New(dbType, Path.Combine(folder, "reminders.sqlite"));
                object[] read = { 0L };
                var seeded = (ReminderDocument)Invoke(dbType, db, "ReadSnapshot", read);
                Type dictionaryType = typeof(Dictionary<,>).MakeGenericType(typeof(string), Product("ReminderSyncEnvelope"));
                Invoke(dbType, db, "CommitInitialSeries", (long)read[0], seeded, Activator.CreateInstance(dictionaryType),
                    Space, new HashSet<string>(), 0L);
                Invoke(dbType, db, "BeginSnapshots", Space, Path.Combine(folder, "synthetic-v2-backup.sqlite"), false);
                // Keep synchronization explicitly paused; this is not a real cloud endpoint or account.
                Invoke(Product("ReminderSyncHealth"), null, "Pause", true);
                Type cloud = Product("ReminderSyncSettings");
                object settings = New(cloud);
                cloud.GetField("FolderUrl", All).SetValue(settings, "https://example.invalid/reminder-fixture");
                cloud.GetField("Username", All).SetValue(settings, "synthetic");
                cloud.GetField("ProtectedPassword", All).SetValue(settings, Invoke(Product("ReminderSyncSecret"), null, "Protect", "synthetic-only"));
                Invoke(cloud, settings, "Save");
                Snapshot(folder, customShortcuts, expectExtraSettings);
            }
            else if (phase == "capture")
                File.WriteAllText(capture, Snapshot(folder, customShortcuts, expectExtraSettings));
            else if (phase == "verify")
                Check(File.ReadAllText(capture) == Snapshot(folder, customShortcuts, expectExtraSettings), "Upgrade modified reminders, pending immutable records or cloud settings");
            else throw new ArgumentException("Unexpected phase");
            Console.WriteLine("PASS exact reminder editor upgrade " + phase);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
