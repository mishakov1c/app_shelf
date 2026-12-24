using System;
using System.Collections.Generic;
using System.IO;
using AppShelf;

internal static class InboxSqliteMigrationProbe
{
    private static void Check(bool ok,string message) { if(!ok) throw new Exception(message); }
    private static ReminderItem Inbox(string id)
    {
        return new ReminderItem { Id=id,Title="Inbox",Kind="inbox",InboxRank="1024",
            ScheduleEpoch="00000000-0000-4000-8000-000000000011",Repeat="once",DueLocal=null,
            Active=false,ExplicitlyActive=true,TaskCompleted=false };
    }
    private static long Schema(string path)
    {
        using(var db=new ReminderSqlConnection(path,1))
        using(var q=db.Prepare("SELECT schema_version FROM metadata WHERE id=1"))
        { if(!q.Next()) throw new Exception("Missing metadata"); return q.Number(0); }
    }
    private static ReminderDocument Load(SqliteReminderStore store)
    {
        string warning; bool safe;
        var doc=store.Load(out warning,out safe);
        Check(safe,"Load failed: "+warning);
        return doc;
    }
    private static void EqualQueue(IList<ReminderSyncEnvelope> left,IList<ReminderSyncEnvelope> right)
    {
        Check(left.Count==right.Count,"Pending count changed");
        for(int i=0;i<left.Count;i++) Check(left[i].SameEnvelope(right[i]),"Queue bytes/revision changed");
    }
    public static int Main()
    {
        try
        {
            string dir=Path.Combine(Path.GetTempPath(),"InboxMigration-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            ConfigStore.UseDataDirectory(dir);
            Check(ConfigStore.DirectoryPath==dir,"Isolation");
            string path=Path.Combine(dir,"legacy.sqlite"), space=Guid.NewGuid().ToString("D");
            var initial=new ReminderDocument { Version=1 };
            initial.Reminders.Add(new ReminderItem { Id="legacy-root",Title="Scheduled",Repeat="once",
                DueLocal="2035-02-08T10:00:00",Active=true,ExplicitlyActive=true,TaskCompleted=false });
            SqliteReminderStore.Create(path,initial);
            var oldStore=new SqliteReminderStore(path);
            Load(oldStore);
            using(var sql=new ReminderSqlConnection(path,2))
            {
                sql.Exec("BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(sql);
                journal.EnsureClock(); journal.BindSpace(space);
                journal.RecordLocal("reminders","legacy-root",ReminderSyncSeries.Project(initial.Reminders[0]).Encode(),true);
                sql.Exec("COMMIT;");
            }
            oldStore.BeginSnapshots(space,Path.Combine(dir,"before-sync.sqlite"),false);
            var before=oldStore.LoadSnapshots(space);
            var frozen=ReminderSnapshotV2.Create(space,before["writer"],1,new List<ReminderSyncEnvelope>(oldStore.ReadPendingChanges(100)));
            var body=frozen.Encode();
            before["target"]=frozen.Name(body); before["frozen"]=body;
            var receipt=oldStore.ReadPendingChanges(100)[0];
            before["receipts"]=receipt.ObjectName()+" "+receipt.Encode()+"\n";
            oldStore.SaveSnapshots(before,null);
            // Exact v1 physical schema fixture, preserving all journal/queue/binding rows.
            using(var sql=new ReminderSqlConnection(path,2))
            {
                sql.Exec("BEGIN IMMEDIATE; CREATE TABLE reminders_v1(id TEXT PRIMARY KEY NOT NULL,ordinal INTEGER NOT NULL,due TEXT NOT NULL,status INTEGER NOT NULL,series TEXT,payload BLOB NOT NULL);"+
                    "INSERT INTO reminders_v1 SELECT id,ordinal,due,status,series,payload FROM reminders;"+
                    "DROP TABLE reminders; ALTER TABLE reminders_v1 RENAME TO reminders;"+
                    "CREATE INDEX reminders_due ON reminders(due,status); CREATE INDEX reminders_series ON reminders(series,due);"+
                    "UPDATE metadata SET schema_version=1 WHERE id=1; COMMIT;");
            }
            Check(Schema(path)==1,"Legacy fixture");
            var pending=oldStore.ReadPendingChanges(100);
            long legacyRevision=oldStore.ReadRevision();
            var migratedStore=new SqliteReminderStore(path);
            var migrated=Load(migratedStore);
            Check(Schema(path)==2&&migrated.Version==1&&migratedStore.ReadRevision()==legacyRevision,
                "Migration schema/revision");
            Check(migrated.Reminders.Count==1&&migrated.Reminders[0].SameState(initial.Reminders[0]),"Legacy row altered");
            Check(migratedStore.ReadSyncBinding()==space,"Binding changed");
            EqualQueue(pending,migratedStore.ReadPendingChanges(100));
            var after=migratedStore.LoadSnapshots(space);
            Check(before.Count==after.Count,"Frozen state count changed");
            foreach(var pair in before) Check(after[pair.Key]==pair.Value,"Frozen state changed");
            var backups=Directory.GetFiles(dir,"legacy.sqlite.before-inbox-*.sqlite");
            Check(backups.Length==1&&Schema(backups[0])==1,"Verified v1 migration backup missing");
            long recoveredRevision;
            var recovered=SqliteReminderStore.ReadVerifiedDatabase(backups[0],out recoveredRevision);
            Check(recoveredRevision==legacyRevision&&recovered.Reminders[0].SameState(initial.Reminders[0]),"Backup content");
            var recoveryStore=new SqliteReminderStore(backups[0]);
            EqualQueue(pending,recoveryStore.ReadPendingChanges(100));
            Check(recoveryStore.ReadSyncBinding()==space,"Backup binding");
            Check(!migratedStore.CanEditInbox(),"Inbox erroneously enabled before verified gate");
            migrated.Reminders.Add(Inbox("forbidden")); migrated.Version=2;
            bool rejected=false;
            try { migratedStore.Save(migrated); } catch(InvalidOperationException) { rejected=true; }
            Check(rejected,"Direct bound Inbox save bypassed gate");
            Check(Load(migratedStore).Reminders.Count==1,"Rejected edit changed data");
            EqualQueue(pending,migratedStore.ReadPendingChanges(100));

            string unbound=Path.Combine(dir,"unbound.sqlite");
            var draft=new ReminderDocument { Version=2 }; draft.Reminders.Add(Inbox("local"));
            SqliteReminderStore.Create(unbound,draft);
            var local=new SqliteReminderStore(unbound); var loaded=Load(local);
            Check(local.CanEditInbox()&&loaded.Reminders[0].DueLocal==null&&ReminderStore.IsInbox(loaded.Reminders[0]),"Local Inbox not available");
            loaded.Reminders[0].InboxRank="-9223372036854775808"; local.Save(loaded);
            Check(Load(local).Reminders[0].InboxRank=="-9223372036854775808","Rank precision");
            string portable=Path.Combine(dir,"unbound-backup.sqlite"); local.CreateSnapshot(portable);
            var restored=SqliteReminderStore.ReadVerifiedDatabase(portable,out recoveredRevision);
            Check(restored.Version==2&&restored.Reminders[0].DueLocal==null&&restored.Reminders[0].ScheduleEpoch==draft.Reminders[0].ScheduleEpoch,
                "V2 backup lost null deadline/generation");
            Console.WriteLine("PASS Inbox SQLite v1-to-v2 migration, exact frozen journal/binding/backup, bound edit gate, unbound rank/null/epoch.");
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
