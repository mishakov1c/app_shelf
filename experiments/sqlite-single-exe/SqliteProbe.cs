using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

internal static class SqliteProbe
{
    private const string Library = "winsqlite3.dll";
    private const int Row = 100, Done = 101;
    private static readonly IntPtr Transient = new IntPtr(-1);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr sqlite3_libversion();
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr stmt, IntPtr tail);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_bind_int(IntPtr stmt, int index, int value);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] value, int length, IntPtr destroy);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_reset(IntPtr stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_column_int(IntPtr stmt, int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr stmt, int col);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr sqlite3_backup_init(IntPtr dest, byte[] destName, IntPtr source, byte[] sourceName);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_backup_step(IntPtr backup, int pages);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_backup_finish(IntPtr backup);

    private static byte[] Utf8(string value) { return Encoding.UTF8.GetBytes(value+"\0"); }
    private static string Text(IntPtr value,int length)
    {
        if(value==IntPtr.Zero) return null;
        if(length<0) { length=0; while(Marshal.ReadByte(value,length)!=0) length++; }
        byte[] bytes=new byte[length];
        Marshal.Copy(value,bytes,0,length);
        return Encoding.UTF8.GetString(bytes);
    }
    private static void Assert(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
    private static void Check(IntPtr db,int rc,int expected=0)
    {
        if(rc!=expected) throw new InvalidOperationException("SQLite code "+rc+" expected "+expected+
            (db==IntPtr.Zero?"":": "+Text(sqlite3_errmsg(db),-1)));
    }
    private static IntPtr Open(string path)
    {
        IntPtr db;
        int rc=sqlite3_open_v2(Utf8(path),out db,6,IntPtr.Zero);
        if(rc!=0) { try { Check(db,rc); } finally { if(db!=IntPtr.Zero) sqlite3_close(db); } }
        return db;
    }
    private static void Exec(IntPtr db,string sql) { Check(db,sqlite3_exec(db,Utf8(sql),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)); }
    private static IntPtr Prepare(IntPtr db,string sql)
    {
        IntPtr stmt;
        Check(db,sqlite3_prepare_v2(db,Utf8(sql),-1,out stmt,IntPtr.Zero));
        return stmt;
    }
    private static int Number(IntPtr db,string sql)
    {
        IntPtr stmt=Prepare(db,sql);
        try { Check(db,sqlite3_step(stmt),Row); return sqlite3_column_int(stmt,0); }
        finally { sqlite3_finalize(stmt); }
    }
    private static string StringValue(IntPtr db,string sql,int col=0)
    {
        IntPtr stmt=Prepare(db,sql);
        try { Check(db,sqlite3_step(stmt),Row); IntPtr value=sqlite3_column_text(stmt,col);
            return Text(value,sqlite3_column_bytes(stmt,col)); }
        finally { sqlite3_finalize(stmt); }
    }
    private static void Backup(IntPtr db,string path)
    {
        IntPtr dest=Open(path);
        try
        {
            IntPtr backup=sqlite3_backup_init(dest,Utf8("main"),db,Utf8("main"));
            Assert(backup!=IntPtr.Zero,"Backup init failed: "+Text(sqlite3_errmsg(dest),-1));
            int rc;
            try { rc=sqlite3_backup_step(backup,-1); }
            finally { Check(dest,sqlite3_backup_finish(backup)); }
            Check(dest,rc,Done);
        }
        finally { Check(dest,sqlite3_close(dest)); }
    }
    public static int Main()
    {
        string folder=Path.Combine(Path.GetTempPath(),"AppShelf-SQLite-probe-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"История.sqlite"), backupPath=Path.Combine(folder,"Копия.sqlite");
        IntPtr db=IntPtr.Zero;
        try
        {
            Console.WriteLine("SQLite="+Text(sqlite3_libversion(),-1)+" CLR="+Environment.Version+" bits="+(IntPtr.Size*8));
            bool systemModule=false;
            using(Process process=Process.GetCurrentProcess())
            foreach(ProcessModule module in process.Modules)
            {
                if(!String.Equals(module.ModuleName,Library,StringComparison.OrdinalIgnoreCase)) continue;
                string directory=Path.GetDirectoryName(module.FileName);
                Console.WriteLine("SQLite module="+module.FileName);
                string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                systemModule=String.Equals(directory,Path.Combine(windows,"System32"),StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(directory,Path.Combine(windows,"SysWOW64"),StringComparison.OrdinalIgnoreCase);
            }
            Assert(systemModule,"SQLite was not loaded from the Windows system directory");
            db=Open(path);
            Exec(db,"PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; CREATE TABLE history(id INTEGER PRIMARY KEY, due INTEGER NOT NULL, status INTEGER NOT NULL, title TEXT NOT NULL); CREATE INDEX history_due ON history(due,status);");
            Exec(db,"BEGIN IMMEDIATE");
            IntPtr insert=Prepare(db,"INSERT INTO history VALUES(?1,?2,?3,?4)");
            string title="Проверка: кавычки ' и emoji \u263A";
            byte[] bytes=Encoding.UTF8.GetBytes(title);
            Stopwatch clock=Stopwatch.StartNew();
            try
            {
                for(int i=0;i<100000;i++)
                {
                    Check(db,sqlite3_bind_int(insert,1,i));
                    Check(db,sqlite3_bind_int(insert,2,i/24));
                    Check(db,sqlite3_bind_int(insert,3,i%3));
                    Check(db,sqlite3_bind_text(insert,4,bytes,bytes.Length,Transient));
                    Check(db,sqlite3_step(insert),Done); Check(db,sqlite3_reset(insert));
                }
            }
            finally { sqlite3_finalize(insert); }
            Exec(db,"COMMIT"); clock.Stop();
            Console.WriteLine("BENCHMARK rows=100000 insertTransactionMs="+clock.ElapsedMilliseconds);
            Assert(Number(db,"SELECT count(*) FROM history")==100000,"Inserted count mismatch");
            Assert(StringValue(db,"SELECT title FROM history WHERE id=0")==title,"UTF-8 roundtrip failed");
            string plan=StringValue(db,"EXPLAIN QUERY PLAN SELECT count(*) FROM history WHERE due BETWEEN 100 AND 129 AND status=1",3);
            Assert(plan.IndexOf("history_due",StringComparison.OrdinalIgnoreCase)>=0,"Index not selected: "+plan);
            clock.Restart();
            Assert(Number(db,"SELECT count(*) FROM history WHERE due BETWEEN 100 AND 129 AND status=1")==240,"Range aggregate mismatch");
            clock.Stop(); Console.WriteLine("BENCHMARK monthQueryTicks="+clock.ElapsedTicks+" frequency="+Stopwatch.Frequency+" plan="+plan);
            clock.Restart(); Exec(db,"BEGIN IMMEDIATE; UPDATE history SET status=2 WHERE id=1; COMMIT;"); clock.Stop();
            Console.WriteLine("BENCHMARK singleUpdateTicks="+clock.ElapsedTicks+" frequency="+Stopwatch.Frequency);
            Exec(db,"BEGIN IMMEDIATE; UPDATE history SET status=0 WHERE id=1; ROLLBACK;");
            Assert(Number(db,"SELECT status FROM history WHERE id=1")==2,"Rollback failed");
            IntPtr second=Open(path);
            try
            {
                Exec(db,"BEGIN IMMEDIATE");
                int rc=sqlite3_exec(second,Utf8("BEGIN IMMEDIATE"),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                Assert(rc==5,"Expected SQLITE_BUSY, received "+rc);
                Exec(db,"ROLLBACK");
                Exec(second,"BEGIN IMMEDIATE; ROLLBACK;");
            }
            finally { Check(second,sqlite3_close(second)); }
            Backup(db,backupPath);
            Check(db,sqlite3_close(db)); db=IntPtr.Zero;
            db=Open(path);
            Assert(Number(db,"SELECT count(*) FROM history")==100000&&Number(db,"SELECT status FROM history WHERE id=1")==2,
                "Persistence after reopen failed");
            Assert(StringValue(db,"PRAGMA integrity_check")=="ok","Database integrity check failed");
            Check(db,sqlite3_close(db)); db=IntPtr.Zero;
            db=Open(backupPath);
            Assert(Number(db,"SELECT count(*) FROM history")==100000&&Number(db,"SELECT status FROM history WHERE id=1")==2,
                "Online backup was incomplete");
            Assert(StringValue(db,"PRAGMA integrity_check")=="ok","Backup integrity check failed");
            Check(db,sqlite3_close(db)); db=IntPtr.Zero;
            Console.WriteLine("PASS: 100k rows, Unicode path/data, indexed range, atomic update/rollback, busy lock, reopen and online backup");
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            if(db!=IntPtr.Zero) sqlite3_close(db);
            Directory.Delete(folder,true);
        }
    }
}
