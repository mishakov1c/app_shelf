// Trusted plugin process ownership and lifecycle. Windows only; not a sandbox.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace AppShelf
{
    internal sealed class PluginJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessTime, PerJobTime;
            public uint Flags;
            public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
        }
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int kind,
            ref ExtendedLimits limits, uint length);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
        private SafeFileHandle handle;

        internal PluginJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error(); Dispose(); throw new Win32Exception(error);
            }
            ExtendedLimits limits = new ExtendedLimits();
            limits.Basic.Flags = 0x00002000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimits))))
            {
                int error = Marshal.GetLastWin32Error(); Dispose(); throw new Win32Exception(error);
            }
        }

        internal void Attach(SafeFileHandle process)
        {
            if (!AssignProcessToJobObject(handle, process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose()
        {
            SafeFileHandle previous = Interlocked.Exchange(ref handle, null);
            if (previous != null) previous.Dispose();
        }
    }

    // Raw Win32 pipes avoid the .NET Framework Process.StandardInput StreamWriter
    // preamble. The suspended process joins the kill-on-close job before it can run.
    internal sealed class NativePluginProcess : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr Descriptor;
            [MarshalAs(UnmanagedType.Bool)] public bool Inherit;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public uint X, Y, XSize, YSize, XCount, YCount, FillAttribute, Flags;
            public ushort ShowWindow, ReservedLength;
            public IntPtr ReservedBytes, StdInput, StdOutput, StdError;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx
        {
            public StartupInfo Startup;
            public IntPtr Attributes;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public uint ProcessId, ThreadId;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write,
            ref SecurityAttributes attributes, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref UIntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute,
            IntPtr value, UIntPtr size, IntPtr previous, IntPtr returnSize);
        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcess(string application, StringBuilder commandLine,
            IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags,
            IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(SafeFileHandle thread);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(SafeFileHandle process, uint code);

        private SafeFileHandle handle;
        internal Stream Input { get; private set; }
        internal Stream Output { get; private set; }
        internal Stream Error { get; private set; }
        internal int Id { get; private set; }

        private static void Require(bool result)
        {
            if (!result) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private static void Release(SafeFileHandle handle)
        {
            if (handle != null) handle.Dispose();
        }

        internal NativePluginProcess(string executable, PluginJob job)
        {
            SafeFileHandle childIn = null, childOut = null, childErr = null;
            SafeFileHandle parentIn = null, parentOut = null, parentErr = null, thread = null;
            IntPtr attributes = IntPtr.Zero, inherited = IntPtr.Zero;
            bool attributesReady = false;
            try
            {
                SecurityAttributes sa = new SecurityAttributes
                { Length = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = true };
                Require(CreatePipe(out childIn, out parentIn, ref sa, 0));
                Require(CreatePipe(out parentOut, out childOut, ref sa, 0));
                Require(CreatePipe(out parentErr, out childErr, ref sa, 0));
                Require(SetHandleInformation(parentIn, 1, 0));
                Require(SetHandleInformation(parentOut, 1, 0));
                Require(SetHandleInformation(parentErr, 1, 0));

                // Pass only the three child pipe handles. No unrelated inheritable
                // handles (in particular no job handles) may leak into the plugin.
                UIntPtr size = UIntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                if (size == UIntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                attributes = Marshal.AllocHGlobal(checked((int)size.ToUInt64()));
                Require(InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
                attributesReady = true;
                inherited = Marshal.AllocHGlobal(IntPtr.Size * 3);
                Marshal.WriteIntPtr(inherited, 0, childIn.DangerousGetHandle());
                Marshal.WriteIntPtr(inherited, IntPtr.Size, childOut.DangerousGetHandle());
                Marshal.WriteIntPtr(inherited, IntPtr.Size * 2, childErr.DangerousGetHandle());
                Require(UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x00020002),
                    inherited, new UIntPtr((uint)(IntPtr.Size * 3)), IntPtr.Zero, IntPtr.Zero));

                StartupInfoEx startup = new StartupInfoEx();
                startup.Startup.Size = Marshal.SizeOf(typeof(StartupInfoEx));
                startup.Startup.Flags = 0x100; // STARTF_USESTDHANDLES
                startup.Startup.StdInput = childIn.DangerousGetHandle();
                startup.Startup.StdOutput = childOut.DangerousGetHandle();
                startup.Startup.StdError = childErr.DangerousGetHandle();
                startup.Attributes = attributes;
                ProcessInfo info;
                // CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT | CREATE_SUSPENDED
                Require(CreateProcess(executable, new StringBuilder("\"" + executable + "\""),
                    IntPtr.Zero, IntPtr.Zero, true, 0x08080004, IntPtr.Zero,
                    Path.GetDirectoryName(executable), ref startup, out info));
                handle = new SafeFileHandle(info.Process, true);
                thread = new SafeFileHandle(info.Thread, true);
                Id = checked((int)info.ProcessId);
                job.Attach(handle);
                Release(childIn); childIn = null;
                Release(childOut); childOut = null;
                Release(childErr); childErr = null;
                Input = new FileStream(parentIn, FileAccess.Write, 4096, false); parentIn = null;
                Output = new FileStream(parentOut, FileAccess.Read, 4096, false); parentOut = null;
                Error = new FileStream(parentErr, FileAccess.Read, 4096, false); parentErr = null;
                if (ResumeThread(thread) == UInt32.MaxValue)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            catch
            {
                Kill();
                Dispose();
                throw;
            }
            finally
            {
                Release(thread);
                Release(childIn); Release(childOut); Release(childErr);
                Release(parentIn); Release(parentOut); Release(parentErr);
                if (attributesReady) DeleteProcThreadAttributeList(attributes);
                if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
                if (inherited != IntPtr.Zero) Marshal.FreeHGlobal(inherited);
            }
        }

        internal bool HasExited { get { return WaitForExit(0); } }

        internal bool WaitForExit(int milliseconds)
        {
            SafeFileHandle owned = handle;
            if (owned == null || owned.IsClosed) return true;
            uint result;
            try { result = WaitForSingleObject(owned, (uint)milliseconds); }
            catch (ObjectDisposedException) { return true; }
            if (result == 0) return true;
            if (result == 258) return false;
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        internal void Kill()
        {
            SafeFileHandle owned = handle;
            if (owned == null || owned.IsClosed) return;
            try { TerminateProcess(owned, 1); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            try { if (Input != null) Input.Dispose(); } catch (Exception) { }
            try { if (Output != null) Output.Dispose(); } catch (Exception) { }
            try { if (Error != null) Error.Dispose(); } catch (Exception) { }
            Release(Interlocked.Exchange(ref handle, null));
        }
    }

    // Keeps only a bounded tail of plugin stderr and exposes exception-like tokens.
    // Raw plugin text is never written to logs, so user data cannot leak there.
    internal sealed class PluginStderrSummary
    {
        private const int MaxCharacters = 4096;
        private readonly object gate = new object();
        private readonly StringBuilder tail = new StringBuilder();

        internal void Append(byte[] buffer, int count)
        {
            if (buffer == null || count <= 0) return;
            string text = Encoding.UTF8.GetString(buffer, 0, count);
            lock (gate)
            {
                tail.Append(text);
                if (tail.Length > MaxCharacters) tail.Remove(0, tail.Length - MaxCharacters);
            }
        }

        internal string Tokens
        {
            get
            {
                string text;
                lock (gate) text = tail.ToString();
                MatchCollection matches = Regex.Matches(text,
                    @"\b[A-Za-z_][A-Za-z0-9_.]{0,60}(?:Exception|Error)\b");
                List<string> result = new List<string>();
                foreach (Match match in matches)
                {
                    if (result.Count == 3) break;
                    if (!result.Contains(match.Value)) result.Add(match.Value);
                }
                return result.Count == 0 ? null : String.Join(", ", result.ToArray());
            }
        }
    }

    internal sealed class PluginChild
    {
        private readonly NativePluginProcess process;
        private readonly PluginJob job;
        private readonly PluginProtocolSession session;
        private readonly PluginStderrSummary stderr = new PluginStderrSummary();
        private readonly int timeout;
        private readonly object stopGate = new object();
        private bool stopped;
        private volatile bool ready;
        private string reminderRevision;
        private int reminderOffset;
        private PluginReminderResult lastReminderResult;
        internal PluginCommand[] Commands { get; private set; }
        internal int ProcessId { get; private set; }
        internal PluginManifest Manifest { get; private set; }
        internal string StderrSummary { get { return stderr.Tokens; } }

        internal PluginChild(PluginManifest manifest, string executable, int timeoutMs)
            : this(manifest, executable, timeoutMs, SystemPluginTimeSource.Instance) { }

        internal PluginChild(PluginManifest manifest, string executable, int timeoutMs,
            IPluginTimeSource timeSource)
        {
            timeout = timeoutMs;
            Manifest = manifest;
            job = new PluginJob();
            try
            {
                process = new NativePluginProcess(executable, job);
                ProcessId = process.Id;
                session = new PluginProtocolSession(process.Input, process.Output,
                    ForceTerminate, manifest.Id, manifest.Version, manifest.Capabilities, timeSource);
                DrainErrors(process.Error, stderr);
            }
            catch
            {
                job.Dispose();
                if (process != null) { process.Kill(); process.Dispose(); }
                throw;
            }
        }

        private static async void DrainErrors(Stream stream, PluginStderrSummary summary)
        {
            // Bound memory and never copy plugin-controlled diagnostic text to host logs.
            byte[] buffer = new byte[4096];
            try
            {
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read == 0) break;
                    summary.Append(buffer, read);
                }
            }
            catch (Exception) { }
        }

        internal bool HasExited
        {
            get { try { return process.HasExited; } catch (InvalidOperationException) { return true; } }
        }

        internal void Initialize(PluginManifest manifest, string data, CancellationToken cancel, string locale = "ru-RU",
            int extraTimeoutMs = 0)
        {
            int startupTimeout = ExtendedTimeout(extraTimeoutMs);
            PluginResponse hello = session.HelloAsync(
                locale,
                data, startupTimeout, cancel).GetAwaiter().GetResult();
            Commands = hello.Commands ?? new PluginCommand[0];
            if (Array.IndexOf(manifest.Capabilities, "background") >= 0)
                session.StartBackgroundAsync(startupTimeout, cancel).GetAwaiter().GetResult();
            ready = true;
        }

        private int ExtendedTimeout(int extraTimeoutMs)
        {
            if (extraTimeoutMs <= 0) return timeout;
            long total = (long)timeout + extraTimeoutMs;
            return total > 60000 ? 60000 : (int)total;
        }

        internal void Ping(CancellationToken cancel)
        {
            Ping(cancel, 0);
        }

        internal void Ping(CancellationToken cancel, int extraTimeoutMs)
        {
            session.PingAsync(ExtendedTimeout(extraTimeoutMs), cancel).GetAwaiter().GetResult();
        }

        internal void Invoke(string id, CancellationToken cancel)
        {
            session.InvokeAsync(id, timeout, cancel).GetAwaiter().GetResult();
        }

        internal void OpenSettings(CancellationToken cancel)
        {
            session.SettingsAsync(timeout, cancel).GetAwaiter().GetResult();
        }

        internal PluginWidget[] GetWidgets(CancellationToken cancel)
        {
            return session.GetWidgetsAsync(timeout, cancel).GetAwaiter().GetResult().Widgets;
        }

        internal bool SyncReminderSnapshot(PluginReminderSnapshot snapshot, CancellationToken cancel)
        {
            if (reminderRevision != snapshot.Revision)
            {
                reminderRevision = snapshot.Revision;
                reminderOffset = 0;
            }
            if (reminderOffset < 0) return true;
            PluginReminderPage page = snapshot.Page(reminderOffset);
            session.SyncRemindersAsync(page, timeout, cancel).GetAwaiter().GetResult();
            reminderOffset += page.Rows.Length;
            if (reminderOffset == page.Total) reminderOffset = -1;
            return reminderOffset < 0;
        }

        internal void ProcessReminderAction(PluginReminderSnapshot snapshot,
            Func<PluginReminderAction, CancellationToken, PluginReminderResult> apply, CancellationToken cancel)
        {
            if (Array.IndexOf(Manifest.Capabilities, "reminders.write") < 0 || apply == null) return;
            PluginReminderAction request = session.PollReminderActionsAsync(snapshot.Revision, lastReminderResult, timeout, cancel)
                .GetAwaiter().GetResult().ReminderAction;
            if (request == null) return;
            int previous = lastReminderResult == null ? 0 : lastReminderResult.Sequence;
            // At most one action per poll; repeat of the last sequence gets the
            // same result, never another mutation. Reject gaps and older replay.
            if (previous != 0 && request.Sequence == previous) return;
            if (previous == Int32.MaxValue || request.Sequence != previous + 1)
                throw new InvalidDataException("Invalid reminder action sequence.");
            cancel.ThrowIfCancellationRequested();
            PluginReminderResult result;
            if (!snapshot.Available) result = new PluginReminderResult { Sequence = request.Sequence, Status = "unavailable" };
            else if (request.Revision != snapshot.Revision)
                result = new PluginReminderResult { Sequence = request.Sequence, Status = "stale" };
            else result = apply(request, cancel);
            if (result == null || result.Sequence != request.Sequence)
                throw new InvalidOperationException("Invalid host reminder action result.");
            lastReminderResult = result;
        }

        internal void ProcessReminderHistory(Func<PluginHistoryQuery,CancellationToken,PluginHistoryResult> query,CancellationToken cancel)
        {
            if (query==null || Array.IndexOf(Manifest.Capabilities,"reminders.history")<0) return;
            PluginHistoryQuery request=session.PollReminderHistoryAsync(timeout,cancel).GetAwaiter().GetResult().HistoryQuery;
            if(request==null) return;
            cancel.ThrowIfCancellationRequested();
            PluginHistoryResult result=query(request,cancel);
            if(result==null || result.Sequence!=request.Sequence)
                throw new InvalidOperationException("Invalid host history result.");
            session.DeliverReminderHistoryAsync(result,timeout,cancel).GetAwaiter().GetResult();
        }

        internal PluginNotice[] Poll(CancellationToken cancel)
        {
            return session.PollAsync(timeout, cancel).GetAwaiter().GetResult().Notifications ?? new PluginNotice[0];
        }

        internal bool Failed { get { return session.Failed; } }

        internal void ForceTerminate()
        {
            job.Dispose();
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }

        // One owner performs cooperative shutdown; any concurrent host shutdown may
        // still force the job closed if the bounded grace period expires.
        internal void Stop()
        {
            lock (stopGate)
            {
                if (stopped) return;
                try
                {
                    if (ready && !session.Failed && !HasExited)
                    {
                        try
                        {
                            session.ShutdownAsync(Math.Min(timeout, 1000), CancellationToken.None).GetAwaiter().GetResult();
                            process.WaitForExit(500);
                        }
                        catch (Exception) { }
                    }
                }
                finally { ForceTerminate(); }
                // Do not let an update/remove proceed if the owned process is still alive.
                if (!process.WaitForExit(1000))
                    throw new IOException(PluginPackageStore.LocalizeText("Не удалось подтвердить остановку процесса плагина.", "Could not confirm that the plugin process stopped."));
                process.Dispose();
                stopped = true;
            }
        }
    }

    internal sealed class PluginWidgetSnapshot
    {
        internal int ProcessId { get; set; }
        internal string Version { get; set; }
        internal PluginWidget[] Widgets { get; set; }
    }

    internal sealed class PluginResumeReport
    {
        internal int Checked;
        internal int Recovered;
        internal int Failed;
        internal int SkippedDisabled;
        internal int SkippedNotRunning;
        internal int SkippedUpdate;
        internal bool AlreadyRunning;
    }

    // One bounded line per lifecycle event. Normal successful requests are never logged.
    internal sealed class PluginDiagnosticEvent
    {
        internal DateTime TimestampUtc;
        internal string Kind;
        internal string PluginId;
        internal string Version;
        internal int ProcessId;
        internal string Method;
        internal string ExceptionType;
        internal string Message;
        internal string Detail;
        internal int TimeoutMilliseconds;
        internal long DurationMilliseconds;
        internal long SleptMilliseconds;
        internal bool AfterSleep;
        internal bool Suspended;
        internal string RecoveryResult;
        internal string Stderr;
        internal string PowerState;
        internal string Source;
        internal int RequestId;
        internal DateTime? RequestStartedUtc;
        internal DateTime? RequestFinishedUtc;
        internal string SlotBefore;
        internal string SlotAfter;
    }

    internal static class PluginDiagnosticLog
    {
        internal const string FileName = "plugin-diagnostics.log";
        internal const int MaxBytes = 256 * 1024;
        private static readonly object gate = new object();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private static string Clean(string value, int max)
        {
            if (String.IsNullOrEmpty(value)) return "-";
            StringBuilder text = new StringBuilder(Math.Min(value.Length, max));
            foreach (char c in value)
            {
                if (text.Length >= max) break;
                if (c == '\r' || c == '\n' || c == '\t' || c == '|') text.Append(' ');
                else if (!Char.IsControl(c)) text.Append(c);
            }
            return text.Length == 0 ? "-" : text.ToString();
        }

        internal static string Format(PluginDiagnosticEvent item)
        {
            if (item == null) return null;
            DateTime moment = item.TimestampUtc == default(DateTime) ? DateTime.UtcNow : item.TimestampUtc;
            StringBuilder line = new StringBuilder();
            line.Append('[').Append(moment.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")).Append("] ");
            line.Append(Clean(item.Kind, 32));
            line.Append(" | plugin=").Append(Clean(item.PluginId, 80));
            line.Append('/').Append(Clean(item.Version, 40));
            if (item.ProcessId > 0) line.Append(" pid=").Append(item.ProcessId);
            if (!String.IsNullOrEmpty(item.Method)) line.Append(" | method=").Append(Clean(item.Method, 40));
            if (item.TimeoutMilliseconds > 0) line.Append(" | timeout=").Append(item.TimeoutMilliseconds).Append("ms");
            if (item.DurationMilliseconds > 0) line.Append(" | duration=").Append(item.DurationMilliseconds).Append("ms");
            if (item.SleptMilliseconds > 0) line.Append(" | slept=").Append(item.SleptMilliseconds).Append("ms");
            line.Append(" | afterSleep=").Append(item.AfterSleep ? "yes" : "no");
            line.Append(" | suspended=").Append(item.Suspended ? "yes" : "no");
            if (!String.IsNullOrEmpty(item.PowerState)) line.Append(" | power=").Append(Clean(item.PowerState, 20));
            if (!String.IsNullOrEmpty(item.Source)) line.Append(" | source=").Append(Clean(item.Source, 20));
            if (item.RequestId > 0) line.Append(" | request=").Append(item.RequestId);
            if (item.RequestStartedUtc.HasValue) line.Append(" | requestStart=").Append(item.RequestStartedUtc.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
            if (item.RequestFinishedUtc.HasValue) line.Append(" | requestFinish=").Append(item.RequestFinishedUtc.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
            if (!String.IsNullOrEmpty(item.SlotBefore) || !String.IsNullOrEmpty(item.SlotAfter))
                line.Append(" | slot=").Append(Clean(item.SlotBefore, 20)).Append("->").Append(Clean(item.SlotAfter, 20));
            if (!String.IsNullOrEmpty(item.ExceptionType)) line.Append(" | exception=").Append(Clean(item.ExceptionType, 80));
            if (!String.IsNullOrEmpty(item.Detail)) line.Append(" | detail=").Append(Clean(item.Detail, 300));
            if (!String.IsNullOrEmpty(item.RecoveryResult)) line.Append(" | recovery=").Append(Clean(item.RecoveryResult, 40));
            if (!String.IsNullOrEmpty(item.Stderr)) line.Append(" | stderr=").Append(Clean(item.Stderr, 240));
            if (!String.IsNullOrEmpty(item.Message)) line.Append(" | message=").Append(Clean(item.Message, 300));
            return line.ToString();
        }

        internal static void Write(string path, PluginDiagnosticEvent item)
        {
            string line = Format(item);
            if (String.IsNullOrEmpty(path) || String.IsNullOrEmpty(line)) return;
            lock (gate)
            {
                string directory = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                byte[] bytes = Utf8.GetBytes(line + Environment.NewLine);
                bool mayAppend = true;
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > MaxBytes)
                    {
                        bool rotated = false;
                        try
                        {
                            File.Copy(path, path + ".1", true);
                            File.WriteAllText(path, String.Empty, Utf8);
                            rotated = true;
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        if (!rotated)
                        {
                            // A locked previous file must not turn the log into an
                            // unbounded append. Truncate or drop this event instead.
                            try { File.WriteAllText(path, String.Empty, Utf8); }
                            catch (IOException) { mayAppend = false; }
                            catch (UnauthorizedAccessException) { mayAppend = false; }
                        }
                    }
                }
                catch (IOException) { mayAppend = false; }
                catch (UnauthorizedAccessException) { mayAppend = false; }
                if (!mayAppend) return;
                try { File.AppendAllText(path, line + Environment.NewLine, Utf8); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal sealed class PluginRuntimeState
    {
        internal string Status { get; set; }
        internal string Error { get; set; }
        internal string Version { get; set; }
        internal int ProcessId { get; set; }
        internal PluginCommand[] Commands { get; set; }
        // An update stopped the process and the enabled plugin is expected to restart.
        internal bool RestartPending { get; set; }
        internal bool Recoverable { get; set; }
        internal bool AfterSleep { get; set; }
        internal string FaultMethod { get; set; }
        internal DateTime? FaultAtUtc { get; set; }
    }

    internal sealed class PluginDelivery
    {
        internal string Id { get; set; }
        internal string Version { get; set; }
        internal string Name { get; set; }
        internal int ProcessId { get; set; }
        internal PluginNotice Notice { get; set; }
    }

    // Foreground permission is a best-effort handoff, not an unconditional focus grab.
    // Windows revokes the grant on subsequent user input directed elsewhere.
    internal static class PluginForeground
    {
        private delegate bool EnumWindowCallback(IntPtr hwnd, IntPtr state);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(uint processId);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr state);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        private static uint OwnerProcess(IntPtr hwnd)
        {
            uint owner;
            return hwnd != IntPtr.Zero && GetWindowThreadProcessId(hwnd, out owner) != 0 ? owner : 0;
        }

        private static List<IntPtr> VisibleWindows(uint pid)
        {
            List<IntPtr> result = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr ignored)
            {
                const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
                if (OwnerProcess(hwnd) == pid && IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) &&
                    !IsIconic(hwnd) && GetWindowTextLength(hwnd) > 0 &&
                    (GetWindowLong(hwnd, GWL_EXSTYLE) & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) == 0)
                    result.Add(hwnd);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        // Prefer one newly visible window. If there are several candidates,
        // guessing could activate settings instead of the requested report.
        internal static IntPtr SelectTarget(IList<IntPtr> before, IList<IntPtr> after)
        {
            IntPtr found = IntPtr.Zero;
            foreach (IntPtr hwnd in after)
            {
                if (before.Contains(hwnd)) continue;
                if (found != IntPtr.Zero) return IntPtr.Zero;
                found = hwnd;
            }
            return found != IntPtr.Zero ? found : after.Count == 1 ? after[0] : IntPtr.Zero;
        }

        internal static Action Begin(int childProcessId, bool windowCommand)
        {
            if (childProcessId <= 0) return null;
            uint pid = (uint)childProcessId;
            IntPtr active = GetForegroundWindow();
            uint host = GetCurrentProcessId();
            if (OwnerProcess(active) != host) return null;
            // Only this process receives permission, never ASFW_ANY.
            AllowSetForegroundWindow(pid);
            if (!windowCommand) return null;
            List<IntPtr> before = VisibleWindows(pid);
            return delegate
            {
                // Do not interfere if the plugin already activated itself or the
                // user has switched to another window during the IPC roundtrip.
                if (GetForegroundWindow() != active || OwnerProcess(active) != host) return;
                IntPtr target = SelectTarget(before, VisibleWindows(pid));
                if (target != IntPtr.Zero && OwnerProcess(target) == pid &&
                    IsWindowVisible(target) && IsWindowEnabled(target) &&
                    GetForegroundWindow() == active)
                    SetForegroundWindow(target);
                // No global Topmost changes, input injection, or retry loop.
            };
        }
    }

    internal sealed class PluginRuntime : IDisposable
    {
        private sealed class Slot
        {
            internal string Id;
            internal PluginChild Child;
            internal string Status = "idle";
            internal string Error;
            internal DateTime LastNoticeUtc;
            internal bool RestartPending;
            internal bool RunningBeforeSuspend;
            internal bool TransientRecovery;
            internal bool RecoveryAttempted;
            internal bool RecoveryScheduled;
            internal long RecoveryEpoch;
            internal string FaultMethod;
            internal string FaultExceptionType;
            internal bool FaultAfterSleep;
            internal DateTime? FaultAtUtc;
            internal int FaultProcessId;
            internal string FaultVersion;
            internal string FaultStderr;
        }

        private sealed class Reservation : IDisposable
        {
            private SemaphoreSlim gate;
            internal Reservation(SemaphoreSlim gate) { this.gate = gate; }
            public void Dispose()
            {
                SemaphoreSlim previous = Interlocked.Exchange(ref gate, null);
                if (previous != null) previous.Release();
            }
        }

        private readonly PluginPackageStore store;
        private readonly int timeout;
        private readonly string locale;
        private readonly Func<int, bool, Action> prepareForeground;
        private readonly IPluginTimeSource timeSource;
        private readonly Action<PluginDiagnosticEvent> diagnostics;
        private readonly object sync = new object();
        private readonly SemaphoreSlim operations = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, Slot> slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool closing;
        private bool suspended;
        private long suspendTotal = Int64.MinValue;
        private DateTime? suspendStartedUtc;
        private long resumeGeneration;
        private long lastResumeWorking = Int64.MinValue;
        private long lastResumeTotal = Int64.MinValue;
        private long lastSleepGap = Int64.MinValue;
        private int recoveryRunning;
        private bool recoveryScheduled;
        internal const long ResumeGraceWindowMilliseconds = 15000;
        internal const long WakeGapThresholdMilliseconds = 2000;
        internal int ResumeProbeExtraMilliseconds = 10000;
        internal int AutoRecoveryDelayMilliseconds = 1000;
        // Invoked after a successful automatic recovery, on a worker thread.
        internal Action<string> PluginRecovered;

        internal PluginRuntime(PluginPackageStore store, int timeoutMs = 5000)
            : this(store, timeoutMs, "ru-RU") { }

        internal PluginRuntime(PluginPackageStore store, int timeoutMs, string locale)
            : this(store, timeoutMs, locale, PluginForeground.Begin) { }

        internal PluginRuntime(PluginPackageStore store, int timeoutMs, string locale, Func<int, bool, Action> prepareForeground)
            : this(store, timeoutMs, locale, prepareForeground, SystemPluginTimeSource.Instance, null) { }

        internal PluginRuntime(PluginPackageStore store, int timeoutMs, string locale,
            Func<int, bool, Action> prepareForeground, IPluginTimeSource timeSource,
            Action<PluginDiagnosticEvent> diagnostics)
        {
            if (timeoutMs < 100 || timeoutMs > 60000) throw new ArgumentOutOfRangeException("timeoutMs");
            if (prepareForeground == null) throw new ArgumentNullException("prepareForeground");
            if (timeSource == null) throw new ArgumentNullException("timeSource");
            this.store = store; timeout = timeoutMs;
            this.locale = String.Equals(locale, "en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : "ru-RU";
            this.prepareForeground = prepareForeground;
            this.timeSource = timeSource;
            this.diagnostics = diagnostics;
            lastSleepGap = SampleGap();
        }

        private long SampleGap()
        {
            long gap = timeSource.TotalMilliseconds - timeSource.WorkingMilliseconds;
            return gap < 0 ? 0 : gap;
        }

        internal bool IsSuspended
        {
            get { lock (sync) return suspended; }
        }

        internal bool IsResumeRecoveryPending
        {
            get { lock (sync) return recoveryScheduled || recoveryRunning != 0; }
        }

        // Sleep advances total time but not working time. A growing difference is
        // an actual wake even when PowerModeChanged(Resume) is late or missing.
        // Returns true when this call observed a new wake and scheduled recovery.
        internal bool DetectWake()
        {
            bool woke = false;
            int running = 0;
            long observedGap = 0;
            lock (sync)
            {
                if (closing) return false;
                long gap = SampleGap();
                long total = timeSource.TotalMilliseconds;
                // A delivered Suspend without any Resume is also an actual wake once
                // total time advanced; this path still runs the full resume flow.
                bool suspendElapsed = suspended && suspendTotal != Int64.MinValue &&
                    total - suspendTotal >= WakeGapThresholdMilliseconds;
                if (!suspendElapsed && lastSleepGap != Int64.MinValue &&
                    gap - lastSleepGap < WakeGapThresholdMilliseconds)
                    return false;
                // Without a delivered Suspend event the currently running slots are
                // the pre-sleep candidates; capture them before any wake traffic.
                running = SnapshotRunningBeforeSuspendLocked();
                observedGap = gap;
                woke = ResumeCoreLocked("gap", gap, true);
            }
            if (woke)
            {
                LogDiagnostic(new PluginDiagnosticEvent
                {
                    TimestampUtc = DateTime.UtcNow, Kind = "power", PowerState = "wake-detected", Source = "gap",
                    Message = "running=" + running.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                        " gap=" + observedGap.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    RecoveryResult = "not-attempted"
                });
                ScheduleResumeRecovery();
            }
            return woke;
        }

        internal bool IsResumeGraceActive
        {
            get
            {
                lock (sync)
                {
                    if (lastResumeWorking == Int64.MinValue) return false;
                    long elapsed = timeSource.WorkingMilliseconds - lastResumeWorking;
                    return elapsed >= 0 && elapsed <= ResumeGraceWindowMilliseconds;
                }
            }
        }

        private Action PrepareInteractiveWindow(PluginChild child, PluginManifest manifest, bool settings, string command)
        {
            if (settings || Array.IndexOf(manifest.Capabilities, "window") >= 0)
                return prepareForeground(child.ProcessId, settings || String.Equals(command, "open", StringComparison.Ordinal));
            return null;
        }

        private Slot GetSlot(string id)
        {
            lock (sync)
            {
                Slot slot;
                if (!slots.TryGetValue(id, out slot)) { slot = new Slot { Id = id }; slots.Add(id, slot); }
                return slot;
            }
        }

        internal PluginRuntimeState State(string id)
        {
            lock (sync)
            {
                Slot slot;
                if (!slots.TryGetValue(id, out slot)) return new PluginRuntimeState { Status = "idle" };
                if (slot.Status == "running" && slot.Child != null && slot.Child.HasExited)
                    return new PluginRuntimeState { Status = "error", Error = PluginPackageStore.LocalizeText("Процесс плагина завершился.", "Plugin process exited."),
                        Version = slot.Child.Manifest.Version, ProcessId = slot.Child.ProcessId,
                        Recoverable = slot.TransientRecovery, AfterSleep = slot.FaultAfterSleep,
                        FaultMethod = slot.FaultMethod, FaultAtUtc = slot.FaultAtUtc };
                return new PluginRuntimeState { Status = slot.Status, Error = slot.Error, RestartPending = slot.RestartPending,
                    Recoverable = slot.TransientRecovery, AfterSleep = slot.FaultAfterSleep,
                    FaultMethod = slot.FaultMethod, FaultAtUtc = slot.FaultAtUtc,
                    Version = slot.Child == null ? null : slot.Child.Manifest.Version,
                    ProcessId = slot.Child == null ? 0 : slot.Child.ProcessId,
                    Commands = slot.Status == "running" && slot.Child != null ?
                        CopyCommands(slot.Child.Commands) : new PluginCommand[0] };
            }
        }

        private static PluginCommand[] CopyCommands(PluginCommand[] source)
        {
            if (source == null) return new PluginCommand[0];
            PluginCommand[] copy = new PluginCommand[source.Length];
            for (int i = 0; i < source.Length; i++)
                copy[i] = new PluginCommand { Id = source[i].Id, Label = source[i].Label };
            return copy;
        }

        private void SetState(Slot slot, string state, string error = null)
        {
            lock (sync)
            {
                slot.Status = state; slot.Error = error;
                // Any terminal start outcome closes the expected restart window;
                // an error or a running process must not stay marked as starting.
                if (state == "running" || state == "error") slot.RestartPending = false;
                if (state == "running") slot.TransientRecovery = false;
            }
        }

        private void CheckOpen()
        {
            lock (sync) { if (closing) throw new OperationCanceledException(PluginPackageStore.LocalizeText("AppShelf завершает работу.", "AppShelf is closing.")); }
        }

        private void StopSlot(Slot slot)
        {
            PluginChild child;
            lock (sync) { child = slot.Child; }
            if (child != null)
            {
                SetState(slot, "stopping");
                try { child.Stop(); }
                catch (Exception error) { SetState(slot, "error", error.Message); throw; }
                lock (sync) { if (slot.Child == child) slot.Child = null; }
            }
            SetState(slot, "idle");
        }

        private void FailSlot(Slot slot, Exception error)
        {
            PluginChild child;
            string status, id, version, stderr;
            int pid;
            lock (sync)
            {
                child = slot.Child;
                status = slot.Status;
                id = slot.Id;
                version = child == null ? slot.FaultVersion : child.Manifest.Version;
                pid = child == null ? slot.FaultProcessId : child.ProcessId;
                stderr = child == null ? slot.FaultStderr : child.StderrSummary;
            }
            PluginRequestTimeoutException timeout = error as PluginRequestTimeoutException;
            bool crossedSleep = timeout != null && timeout.CrossedSleep;
            bool resumeGrace = IsResumeGraceActive;
            bool relatedToWake = crossedSleep || resumeGrace;
            bool wasRunning = status == "running" && child != null;
            bool enabled = false;
            try { enabled = store.IsEnabled(id); }
            catch (Exception) { }
            bool transient = wasRunning && enabled && !(error is PluginRemoteException) &&
                !(error is InvalidDataException) && !(error is InvalidOperationException) &&
                !(error is ArgumentException) && relatedToWake;
            lock (sync)
            {
                slot.TransientRecovery = transient;
                if (timeout != null) slot.FaultMethod = timeout.Method;
                slot.FaultExceptionType = error.GetType().Name;
                slot.FaultAfterSleep = relatedToWake;
                slot.FaultAtUtc = DateTime.UtcNow;
                slot.FaultProcessId = pid;
                slot.FaultVersion = version;
                slot.FaultStderr = stderr;
            }
            string message = LocalizeFault(error, relatedToWake, status == "starting");
            try { StopSlot(slot); }
            finally
            {
                SetState(slot, "error", message);
                LogDiagnostic(new PluginDiagnosticEvent
                {
                    TimestampUtc = DateTime.UtcNow,
                    Kind = "fault",
                    PluginId = id,
                    Version = version,
                    ProcessId = pid,
                    Method = timeout == null ? null : timeout.Method,
                    RequestId = timeout == null ? 0 : timeout.RequestId,
                    RequestStartedUtc = timeout == null ? (DateTime?)null : timeout.StartedUtc,
                    RequestFinishedUtc = timeout == null ? (DateTime?)null : timeout.FinishedUtc,
                    SlotBefore = status,
                    SlotAfter = "error",
                    ExceptionType = error.GetType().Name,
                    Message = message,
                    Detail = error is PluginRemoteException ? null : error.Message,
                    TimeoutMilliseconds = timeout == null ? 0 : timeout.TimeoutMilliseconds,
                    DurationMilliseconds = timeout == null ? 0 : timeout.WorkingMilliseconds,
                    SleptMilliseconds = timeout == null ? 0 : timeout.SleptMilliseconds,
                    AfterSleep = relatedToWake,
                    PowerState = relatedToWake ? (crossedSleep ? "slept" : "resume-grace") : null,
                    RecoveryResult = transient ? "scheduled" : "not-attempted",
                    Stderr = stderr
                });
                if (transient) ScheduleTransientRecovery(slot);
            }
        }

        private void SafeFailSlot(Slot slot, Exception error)
        {
            try { FailSlot(slot, error); }
            catch (Exception stopError)
            {
                LogDiagnostic(new PluginDiagnosticEvent
                {
                    TimestampUtc = DateTime.UtcNow, Kind = "fault", PluginId = slot.Id,
                    ExceptionType = stopError.GetType().Name,
                    Message = "stop failed after " + error.GetType().Name,
                    RecoveryResult = "not-attempted"
                });
            }
        }

        private static bool IsRecoverableIpcError(Exception error)
        {
            if (error == null || error is PluginRemoteException || error is InvalidDataException ||
                error is InvalidOperationException && !(error is ObjectDisposedException) ||
                error is ArgumentException) return false;
            return error is PluginRequestTimeoutException || error is EndOfStreamException ||
                error is IOException || error is ObjectDisposedException;
        }

        private static string LocalizeFault(Exception error, bool afterSleep, bool starting)
        {
            PluginRequestTimeoutException timeout = error as PluginRequestTimeoutException;
            if (timeout != null)
            {
                if (starting) return PluginPackageStore.LocalizeText(
                    "Плагин не ответил при запуске.", "The plugin did not respond during startup.");
                if (afterSleep) return PluginPackageStore.LocalizeText(
                    "Плагин не ответил после пробуждения.", "The plugin did not respond after wake.");
                return PluginPackageStore.LocalizeText(
                    "Плагин не ответил вовремя.", "The plugin did not respond in time.");
            }
            if (error is PluginRemoteException) return PluginPackageStore.LocalizeText(
                "Плагин отклонил операцию.", "The plugin rejected the operation.");
            if (error is EndOfStreamException) return PluginPackageStore.LocalizeText(
                "Соединение с плагином потеряно.", "The plugin connection was lost.");
            if (error is IOException) return starting
                ? PluginPackageStore.LocalizeText("Соединение с плагином потеряно при запуске.", "The plugin connection was lost during startup.")
                : PluginPackageStore.LocalizeText("Соединение с плагином потеряно.", "The plugin connection was lost.");
            if (error is InvalidDataException) return PluginPackageStore.LocalizeText(
                "Плагин нарушил протокол.", "The plugin violated the protocol.");
            if (error is UnauthorizedAccessException) return PluginPackageStore.LocalizeText(
                "Нет доступа к файлам или процессу плагина.", "Access to the plugin files or process was denied.");
            if (error is OperationCanceledException) return PluginPackageStore.LocalizeText(
                "Запуск или запрос плагина отменён.", "The plugin start or request was cancelled.");
            return PluginPackageStore.LocalizeText(
                "Плагин остановлен из-за ошибки.", "The plugin was stopped because of an error.");
        }

        private void LogDiagnostic(PluginDiagnosticEvent item)
        {
            Action<PluginDiagnosticEvent> sink = diagnostics;
            if (sink == null || item == null) return;
            try
            {
                if (item.TimestampUtc == default(DateTime)) item.TimestampUtc = DateTime.UtcNow;
                item.Suspended = IsSuspended;
                sink(item);
            }
            catch (Exception) { }
        }

        private void StartCore(string id, bool restart, bool backgroundOnly, int startupGraceMs = 0)
        {
            CheckOpen();
            Slot slot = GetSlot(id);
            string executable;
            PluginManifest manifest = store.ReadEnabled(id, out executable);
            if (backgroundOnly && Array.IndexOf(manifest.Capabilities, "background") < 0) return;
            if (slot.Child != null)
            {
                if (!restart && slot.Status == "running" && !slot.Child.HasExited &&
                    slot.Child.Manifest.Version == manifest.Version) return;
                StopSlot(slot);
            }
            // Startup/enable scanning must never retry a failed plugin automatically.
            if (backgroundOnly && slot.Status == "error") return;
            SetState(slot, "starting");
            try
            {
                string data = store.GetDataDirectory(id);
                PluginChild child;
                lock (sync)
                {
                    if (closing) throw new OperationCanceledException();
                    child = new PluginChild(manifest, executable, timeout, timeSource);
                    slot.Child = child; // track before any handshake or wait
                }
                child.Initialize(manifest, data, lifetime.Token, locale, startupGraceMs);
                CheckOpen();
                if (child.HasExited) throw new IOException(PluginPackageStore.LocalizeText("Процесс плагина завершился при запуске.", "Plugin process exited during startup."));
                SetState(slot, "running");
            }
            catch (Exception error) { FailSlot(slot, error); throw; }
        }

        private void NotifyRecovered(string id)
        {
            Action<string> handler = PluginRecovered;
            if (handler == null) return;
            lock (sync) { if (closing) return; }
            try { handler(id); }
            catch (Exception) { }
        }

        internal void NotifySuspend()
        {
            int running = 0;
            lock (sync)
            {
                if (closing) return;
                suspended = true;
                suspendTotal = timeSource.TotalMilliseconds;
                suspendStartedUtc = DateTime.UtcNow;
                lastSleepGap = SampleGap();
                running = SnapshotRunningBeforeSuspendLocked();
            }
            LogDiagnostic(new PluginDiagnosticEvent
            {
                TimestampUtc = DateTime.UtcNow, Kind = "power", PowerState = "suspend", Source = "systemevents",
                Message = "running=" + running.ToString(System.Globalization.CultureInfo.InvariantCulture),
                RecoveryResult = "not-attempted"
            });
        }

        private int SnapshotRunningBeforeSuspendLocked()
        {
            int running = 0;
            foreach (Slot slot in slots.Values)
            {
                slot.RunningBeforeSuspend = slot.Status == "running" && slot.Child != null && !slot.Child.HasExited;
                slot.RecoveryAttempted = false;
                // An error that already existed before this sleep is not a
                // post-wake recovery candidate.
                if (!slot.RunningBeforeSuspend) slot.TransientRecovery = false;
                if (slot.RunningBeforeSuspend) running++;
            }
            return running;
        }

        // Both the SystemEvents resume and the monotonic gap detector funnel into
        // this single transition. Duplicate broadcasts never start a second cycle.
        private bool ResumeCoreLocked(string source, long gap, bool force)
        {
            if (!force && !suspended && lastResumeTotal != Int64.MinValue) return false;
            suspended = false;
            suspendTotal = Int64.MinValue;
            resumeGeneration++;
            lastResumeWorking = timeSource.WorkingMilliseconds;
            lastResumeTotal = timeSource.TotalMilliseconds;
            lastSleepGap = gap != Int64.MinValue ? gap : SampleGap();
            foreach (Slot slot in slots.Values)
            {
                slot.RecoveryAttempted = false;
                slot.RecoveryScheduled = false;
                slot.RecoveryEpoch = resumeGeneration;
            }
            return true;
        }

        internal bool NotifyResume()
        {
            bool resumed;
            lock (sync)
            {
                if (closing) return false;
                resumed = ResumeCoreLocked("systemevents", Int64.MinValue, false);
            }
            int running;
            lock (sync)
            {
                running = 0;
                foreach (Slot slot in slots.Values)
                    if (slot.Status == "running" && slot.Child != null && !slot.Child.HasExited) running++;
            }
            if (resumed)
            {
                LogDiagnostic(new PluginDiagnosticEvent
                {
                    TimestampUtc = DateTime.UtcNow, Kind = "power", PowerState = "resume", Source = "systemevents",
                    Message = "running=" + running.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    RecoveryResult = "not-attempted"
                });
                ScheduleResumeRecovery();
            }
            else
            {
                LogDiagnostic(new PluginDiagnosticEvent
                {
                    TimestampUtc = DateTime.UtcNow, Kind = "power", PowerState = "resume-duplicate", Source = "systemevents",
                    Message = "running=" + running.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    RecoveryResult = "not-attempted"
                });
            }
            return resumed;
        }

        // One bounded post-wake recovery attempt for a transient transport fault.
        private void ScheduleTransientRecovery(Slot slot)
        {
            long epoch;
            lock (sync)
            {
                if (closing || slot.RecoveryAttempted || slot.RecoveryScheduled || !slot.TransientRecovery) return;
                slot.RecoveryScheduled = true;
                slot.RecoveryEpoch = resumeGeneration;
                epoch = slot.RecoveryEpoch;
            }
            Task.Run(async delegate
            {
                try
                {
                    await Task.Delay(Math.Max(0, AutoRecoveryDelayMilliseconds), lifetime.Token).ConfigureAwait(false);
                    bool recovered = RecoverSlotAsync(slot, epoch).GetAwaiter().GetResult();
                    if (recovered) NotifyRecovered(slot.Id);
                }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    lock (sync) { slot.Error = LocalizeFault(error, false, false); }
                    LogDiagnostic(new PluginDiagnosticEvent
                    {
                        TimestampUtc = DateTime.UtcNow, Kind = "recovery", PluginId = slot.Id,
                        ExceptionType = error.GetType().Name, Message = LocalizeFault(error, false, false),
                        RecoveryResult = "failed"
                    });
                }
                finally { lock (sync) { if (slot.RecoveryEpoch == epoch) slot.RecoveryScheduled = false; } }
            });
        }

        // Unified post-wake recovery entry: SystemEvents, the gap detector and the
        // UI funnel here. One run at a time; duplicates return immediately.
        private void ScheduleResumeRecovery()
        {
            lock (sync)
            {
                if (closing || recoveryScheduled) return;
                recoveryScheduled = true;
            }
            Task.Run(async delegate
            {
                try { await RecoverAfterResumeAsync().ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    LogDiagnostic(new PluginDiagnosticEvent
                    {
                        TimestampUtc = DateTime.UtcNow, Kind = "recovery",
                        ExceptionType = error.GetType().Name, Message = LocalizeFault(error, false, false),
                        RecoveryResult = "failed"
                    });
                }
                finally { lock (sync) recoveryScheduled = false; }
            });
        }

        // Called by the UI after SystemEvents.PowerModeChanged(Resume), by the gap
        // detector and by tests. Idempotent across concurrent callers.
        internal Task<PluginResumeReport> RecoverAfterResumeAsync()
        {
            if (Interlocked.CompareExchange(ref recoveryRunning, 1, 0) != 0)
                return Task.FromResult(new PluginResumeReport { AlreadyRunning = true });
            return Task.Run(delegate
            {
                PluginResumeReport report = new PluginResumeReport();
                List<string> recoveredIds = new List<string>();
                try
                {
                    operations.Wait(lifetime.Token);
                    try
                    {
                        CheckOpen();
                        List<Slot> candidates;
                        lock (sync)
                        {
                            candidates = new List<Slot>();
                            foreach (Slot slot in slots.Values)
                            {
                                if (slot.RecoveryAttempted) continue;
                                if (slot.RestartPending || slot.Status == "starting" || slot.Status == "stopping")
                                {
                                    report.SkippedUpdate++;
                                    LogRecoveryScan(slot, "skipped-update");
                                    continue;
                                }
                                bool running = slot.Status == "running" && slot.Child != null && !slot.Child.HasExited;
                                bool faultDuringWakeWindow = slot.FaultAtUtc.HasValue && suspendStartedUtc.HasValue &&
                                    slot.FaultAtUtc > suspendStartedUtc;
                                bool eligible = running ||
                                    (slot.RunningBeforeSuspend && (slot.TransientRecovery || faultDuringWakeWindow));
                                if (!eligible)
                                {
                                    report.SkippedNotRunning++;
                                    LogRecoveryScan(slot, "skipped-not-running");
                                    continue;
                                }
                                slot.RecoveryAttempted = true;
                                slot.RecoveryEpoch = resumeGeneration;
                                candidates.Add(slot);
                                LogRecoveryScan(slot, "included");
                            }
                        }
                        foreach (Slot slot in candidates)
                        {
                            if (lifecycleCancelled()) break;
                            if (RecoverSlotUnderGate(slot, report)) recoveredIds.Add(slot.Id);
                        }
                    }
                    finally { operations.Release(); }
                }
                finally { Interlocked.Exchange(ref recoveryRunning, 0); }
                foreach (string id in recoveredIds) NotifyRecovered(id);
                LogDiagnostic(new PluginDiagnosticEvent
                {
                    TimestampUtc = DateTime.UtcNow, Kind = "resume",
                    Message = "checked=" + report.Checked + " recovered=" + report.Recovered +
                        " failed=" + report.Failed + " disabled=" + report.SkippedDisabled +
                        " update=" + report.SkippedUpdate,
                    RecoveryResult = report.Failed == 0 ? "complete" : "partial"
                });
                return report;
            });
        }

        private void LogRecoveryScan(Slot slot, string result)
        {
            string version = null;
            int pid = 0;
            string status = null;
            lock (sync)
            {
                status = slot.Status;
                version = slot.Child == null ? slot.FaultVersion : slot.Child.Manifest.Version;
                pid = slot.Child == null ? slot.FaultProcessId : slot.Child.ProcessId;
            }
            LogDiagnostic(new PluginDiagnosticEvent
            {
                TimestampUtc = DateTime.UtcNow, Kind = "recovery-scan", PluginId = slot.Id, Version = version,
                ProcessId = pid, SlotBefore = status, RecoveryResult = result
            });
        }

        private bool lifecycleCancelled()
        {
            lock (sync) return closing;
        }

        private Task<bool> RecoverSlotAsync(Slot slot, long epoch)
        {
            return Task.Run(delegate
            {
                operations.Wait(lifetime.Token);
                try
                {
                    CheckOpen();
                    lock (sync)
                    {
                        if (slot.RecoveryEpoch != epoch || slot.RecoveryAttempted || !slot.TransientRecovery) return false;
                        slot.RecoveryAttempted = true;
                    }
                    PluginResumeReport report = new PluginResumeReport();
                    return RecoverSlotUnderGate(slot, report);
                }
                finally { operations.Release(); }
            });
        }

        // Runs under the operations gate. Never invokes the UI callback here.
        private bool RecoverSlotUnderGate(Slot slot, PluginResumeReport report)
        {
            string id;
            PluginChild child;
            bool running;
            lock (sync)
            {
                id = slot.Id;
                child = slot.Child;
                running = slot.Status == "running" && child != null && !child.HasExited;
            }
            if (running)
            {
                try
                {
                    child.Ping(lifetime.Token, ResumeProbeExtraMilliseconds);
                    report.Checked++;
                    // A healthy probe closes this wake cycle; a later fault inside
                    // the grace window still gets its one bounded restart.
                    lock (sync) { slot.TransientRecovery = false; slot.RecoveryAttempted = false; }
                    return false;
                }
                catch (PluginRemoteException error)
                {
                    SafeFailSlot(slot, error);
                    report.Failed++;
                    LogRecovery(id, error, "failed");
                    return false;
                }
                catch (Exception error)
                {
                    SafeFailSlot(slot, error);
                    if (!IsRecoverableIpcError(error)) { report.Failed++; LogRecovery(id, error, "failed"); return false; }
                }
            }
            if (lifecycleCancelled()) { report.SkippedNotRunning++; return false; }
            bool enabled = false;
            try { enabled = store.IsEnabled(id); }
            catch (Exception) { }
            if (!enabled)
            {
                report.SkippedDisabled++;
                lock (sync) { slot.TransientRecovery = false; }
                if (slot.Child == null && slot.Status == "error") SetState(slot, "idle");
                return false;
            }
            lock (sync)
            {
                if (slot.RestartPending)
                {
                    report.SkippedUpdate++;
                    return false;
                }
            }
            try
            {
                // A new IPC session is created by the regular start path. The old
                // transport was already destroyed; no request is replayed.
                StartCore(id, true, false, ResumeProbeExtraMilliseconds);
                report.Recovered++;
                lock (sync) slot.TransientRecovery = false;
                LogRecovery(id, null, "success");
                return true;
            }
            catch (Exception error)
            {
                report.Failed++;
                string message = LocalizeFault(error, false, false) + " " +
                    PluginPackageStore.LocalizeText("Автоматический перезапуск не удался.", "Automatic restart failed.");
                lock (sync) slot.Error = message;
                LogRecovery(id, error, "failed");
                return false;
            }
        }

        private void LogRecovery(string id, Exception error, string result)
        {
            string version = null;
            int pid = 0;
            lock (sync)
            {
                Slot slot;
                if (slots.TryGetValue(id, out slot))
                {
                    version = slot.Child == null ? slot.FaultVersion : slot.Child.Manifest.Version;
                    pid = slot.Child == null ? slot.FaultProcessId : slot.Child.ProcessId;
                }
            }
            LogDiagnostic(new PluginDiagnosticEvent
            {
                TimestampUtc = DateTime.UtcNow, Kind = "recovery", PluginId = id, Version = version,
                ProcessId = pid, ExceptionType = error == null ? null : error.GetType().Name,
                Message = error == null ? null : LocalizeFault(error, false, false),
                Detail = error == null || error is PluginRemoteException ? null : error.Message,
                RecoveryResult = result
            });
        }

        // Explicit user retry from an error indicator. Serialized with updates and
        // idempotent: a second click cannot create a second process.
        internal Task RetryAsync(string id)
        {
            return Run(delegate
            {
                Slot slot = GetSlot(id);
                string executable;
                PluginManifest manifest = store.ReadEnabled(id, out executable);
                if (slot.Status == "starting" || slot.Status == "stopping") return;
                if (slot.Status == "running" && slot.Child != null && !slot.Child.HasExited &&
                    slot.Child.Manifest.Version == manifest.Version) return;
                lock (sync)
                {
                    slot.TransientRecovery = false;
                    slot.RecoveryAttempted = false;
                }
                StartCore(id, true, false);
            });
        }

        private Task Run(Action action)
        {
            return Task.Run(delegate
            {
                // Any operation, including an explicit user action immediately after
                // wake, must see the wake grace even when the request starts after
                // the actual resume and never crosses the sleep itself.
                DetectWake();
                operations.Wait(lifetime.Token);
                try { CheckOpen(); action(); }
                finally { operations.Release(); }
            });
        }

        internal Task StartAsync(string id, bool restart = false)
        {
            return Run(delegate { StartCore(id, restart, false); });
        }

        // A click from a stale menu must not execute a different version of a plugin.
        private PluginManifest CheckActionVersion(string id, string version)
        {
            string executable;
            PluginManifest manifest = store.ReadEnabled(id, out executable);
            if (manifest.Version != version)
                throw new InvalidOperationException(PluginPackageStore.LocalizeText("Версия плагина изменилась. Откройте меню заново.", "Plugin version changed. Reopen the menu."));
            return manifest;
        }

        internal async Task<PluginCommand[]> GetCommandsAsync(string id, string version)
        {
            PluginCommand[] result = null;
            await Run(delegate
            {
                PluginManifest manifest = CheckActionVersion(id, version);
                if (Array.IndexOf(manifest.Capabilities, "command") < 0 &&
                    Array.IndexOf(manifest.Capabilities, "window") < 0)
                    throw new InvalidOperationException(PluginPackageStore.LocalizeText("Плагин не объявляет команды.", "Plugin declares no commands."));
                StartCore(id, false, false);
                result = CopyCommands(GetSlot(id).Child.Commands);
            }).ConfigureAwait(false);
            return result;
        }

        private void ExecuteAction(string id, string version, string command, bool settings)
        {
            PluginManifest manifest = CheckActionVersion(id, version);
            if (settings && Array.IndexOf(manifest.Capabilities, "settings") < 0)
                throw new InvalidOperationException(PluginPackageStore.LocalizeText("Плагин не предоставляет настройки.", "Plugin provides no settings."));
            if (!settings && (String.IsNullOrEmpty(command) ||
                (Array.IndexOf(manifest.Capabilities, "command") < 0 &&
                 Array.IndexOf(manifest.Capabilities, "window") < 0)))
                throw new InvalidOperationException(PluginPackageStore.LocalizeText("Плагин не объявляет команды.", "Plugin declares no commands."));
            StartCore(id, false, false);
            Slot slot = GetSlot(id);
            PluginChild child = slot.Child;
            if (!settings && !Array.Exists(child.Commands, delegate(PluginCommand item) { return item.Id == command; }))
                throw new InvalidOperationException(PluginPackageStore.LocalizeText("Команда недоступна. Откройте меню заново.", "Command unavailable. Reopen the menu."));
            try
            {
                Action complete = PrepareInteractiveWindow(child, manifest, settings, command);
                if (settings) child.OpenSettings(lifetime.Token);
                else child.Invoke(command, lifetime.Token);
                if (complete != null && !child.HasExited) complete();
            }
            catch (Exception error)
            {
                if (child.Failed || child.HasExited) FailSlot(slot, error);
                throw;
            }
        }

        // A snapshot and its process identity are captured under the same runtime gate.
        internal async Task<PluginWidgetSnapshot> ReadWidgetSnapshotAsync(string id, string version, bool activate, bool automatic = false)
        {
            PluginWidgetSnapshot result = null;
            await Run(delegate
            {
                string executable;
                // Only an explicit activation may select the current installed version.
                PluginManifest manifest = activate && version == null
                    ? store.ReadEnabled(id, out executable) : CheckActionVersion(id, version);
                if (Array.IndexOf(manifest.Capabilities, "widget") < 0)
                    throw new InvalidOperationException(PluginPackageStore.LocalizeText("Плагин не предоставляет виджеты.", "Plugin provides no widgets."));
                Slot slot = GetSlot(id);
                if (activate && automatic && (slot.Status == "error" || slot.Status == "stopping" ||
                    (slot.Child != null && slot.Child.HasExited)))
                    throw new InvalidOperationException(PluginPackageStore.LocalizeText("Плагин требует ручного перезапуска.", "Plugin requires a manual restart."));
                if (activate) StartCore(id, false, false);
                PluginChild child = slot.Child;
                if (slot.Status != "running" || child == null || child.HasExited ||
                    child.Manifest.Version != manifest.Version)
                    throw new InvalidOperationException(PluginPackageStore.LocalizeText("Плагин виджетов не запущен.", "Widget plugin is not running."));
                try
                {
                    result = new PluginWidgetSnapshot { ProcessId = child.ProcessId, Version = manifest.Version,
                        Widgets = child.GetWidgets(lifetime.Token) };
                }
                catch (Exception error)
                {
                    if (child.Failed || child.HasExited) FailSlot(slot, error);
                    throw;
                }
            }).ConfigureAwait(false);
            return result;
        }

        internal async Task<PluginWidget[]> GetWidgetsAsync(string id, string version)
        {
            return (await ReadWidgetSnapshotAsync(id, version, false).ConfigureAwait(false)).Widgets;
        }

        // A stale widget must never start a child or invoke a replacement process.
        internal Task InvokeWidgetAsync(string id, string version, int processId, string command)
        {
            return Run(delegate
            {
                PluginManifest manifest = CheckActionVersion(id, version);
                Slot slot = GetSlot(id);
                PluginChild child = slot.Child;
                if (Array.IndexOf(manifest.Capabilities, "widget") < 0 ||
                    slot.Status != "running" || child == null || child.HasExited ||
                    child.ProcessId != processId || child.Manifest.Version != version ||
                    !Array.Exists(child.Commands, delegate(PluginCommand item) { return item.Id == command; }))
                    throw new InvalidOperationException(PluginPackageStore.LocalizeText("Виджет устарел. Обновите его.", "Widget is stale. Refresh it."));
                try
                {
                    Action complete = PrepareInteractiveWindow(child, manifest, false, command);
                    child.Invoke(command, lifetime.Token);
                    if (complete != null && !child.HasExited) complete();
                }
                catch (Exception error)
                {
                    if (child.Failed || child.HasExited) FailSlot(slot, error);
                    throw;
                }
            });
        }

        internal Task InvokeAsync(string id, string version, string command)
        {
            return Run(delegate { ExecuteAction(id, version, command, false); });
        }

        internal Task OpenSettingsAsync(string id, string version)
        {
            return Run(delegate { ExecuteAction(id, version, null, true); });
        }

        internal Task SetEnabledAsync(string id, bool enabled)
        {
            return Run(delegate
            {
                Slot slot = GetSlot(id);
                if (!enabled)
                {
                    // A user-initiated disable ends any expected post-update restart.
                    lock (sync)
                    {
                        slot.RestartPending = false;
                        slot.TransientRecovery = false;
                        slot.RecoveryAttempted = true;
                    }
                    StopSlot(slot);
                }
                store.SetEnabled(id, enabled);
                if (enabled)
                {
                    SetState(slot, "idle");
                    StartCore(id, false, true);
                }
            });
        }

        internal Task RestoreDataAsync(string id, string version, string backupRoot)
        {
            return Run(delegate
            {
                StopSlot(GetSlot(id));
                store.ApplyRecoveredData(id, version, backupRoot);
            });
        }

        internal Task RemoveAsync(string id)
        {
            return Run(delegate
            {
                Slot slot = GetSlot(id);
                lock (sync) { slot.TransientRecovery = false; slot.RecoveryAttempted = true; }
                StopSlot(slot);
                store.Remove(id);
            });
        }

        // Called on the installer worker AFTER trust confirmation, before package swap.
        // Hold the operation gate until the swap is done so no process can reopen old code.
        internal IDisposable BeforePackageCommit(string id)
        {
            operations.Wait(lifetime.Token);
            Reservation reservation = new Reservation(operations);
            try
            {
                CheckOpen();
                Slot slot = GetSlot(id);
                StopSlot(slot);
                // The stop is temporary for an update: an enabled plugin is expected
                // to restart, so the compact footer may show a starting state.
                lock (sync) slot.RestartPending = true;
                return reservation;
            }
            catch { reservation.Dispose(); throw; }
        }

        // An explicit downgrade never requests automatic start of the old binary.
        internal IDisposable BeforeCatalogDowngrade(string id)
        {
            bool ignored;
            return BeforeCatalogDowngrade(id, out ignored);
        }

        internal IDisposable BeforeCatalogDowngrade(string id, out bool wasRunning)
        {
            return BeforeCatalogDowngrade(id, null, out wasRunning);
        }

        internal IDisposable BeforeCatalogDowngrade(string id, string expectedVersion, out bool wasRunning)
        {
            wasRunning = false;
            operations.Wait(lifetime.Token);
            Reservation reservation = new Reservation(operations);
            try
            {
                CheckOpen();
                Slot slot = GetSlot(id);
                lock (sync) wasRunning = slot.Status == "running" && slot.Child != null && !slot.Child.HasExited &&
                    (expectedVersion == null || slot.Child.Manifest.Version == expectedVersion);
                StopSlot(slot);
                lock (sync) slot.RestartPending = false;
                return reservation;
            }
            catch { reservation.Dispose(); throw; }
        }

        // Called by the verified store failure path while the operation reservation is still held.
        internal void ResumePriorCatalogPluginWithinReservation(string id, string version)
        {
            CheckActionVersion(id, version);
            StartCore(id, false, false);
        }

        // After a successful update, restore the user's pre-update enable state.
        // Mirrors startup scanning: only background-capable plugins are started
        // automatically, a failed start is reported once and is never retried
        // automatically, and a disabled plugin stays disabled.
        internal async Task<bool> StartUpdatedAsync(string id)
        {
            Slot slot = GetSlot(id);
            if (!store.IsEnabled(id))
            {
                lock (sync) slot.RestartPending = false;
                return false;
            }
            try { await Run(delegate { StartCore(id, false, true); }).ConfigureAwait(false); }
            finally { lock (sync) slot.RestartPending = false; }
            return true;
        }

        internal async Task StartBackgroundsAsync()
        {
            if (!store.HasInstalledDirectory) return;
            List<InstalledPlugin> installed = await Task.Run(delegate { return store.List(); }).ConfigureAwait(false);
            foreach (InstalledPlugin plugin in installed)
            {
                if (!plugin.Enabled || plugin.Error != null ||
                    Array.IndexOf(plugin.Manifest.Capabilities, "background") < 0) continue;
                try { await Run(delegate { StartCore(plugin.Id, false, true); }).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (Exception) { /* Per-plugin error, not a host startup failure. */ }
            }
        }

        internal bool HasReminderReaders()
        {
            lock (sync)
            {
                if (closing) return false;
                foreach (Slot slot in slots.Values)
                    if (slot.Status == "running" && slot.Child != null &&
                        Array.IndexOf(slot.Child.Manifest.Capabilities, "reminders.read") >= 0) return true;
                return false;
            }
        }

        internal Task SyncReminderReadersAsync(PluginReminderSnapshot snapshot,
            Func<PluginReminderAction, CancellationToken, PluginReminderResult> apply = null,
            Func<PluginHistoryQuery,CancellationToken,PluginHistoryResult> history = null)
        {
            if (DetectWake()) return Task.FromResult(true);
            if (IsSuspended || IsResumeRecoveryPending) return Task.FromResult(true);
            return Task.Run(delegate
            {
                if (!operations.Wait(0)) return;
                try
                {
                    CheckOpen();
                    List<Slot> running;
                    lock (sync) running = new List<Slot>(slots.Values);
                    foreach (Slot slot in running)
                    {
                        PluginChild child = slot.Child;
                        if (child == null || slot.Status != "running" ||
                            Array.IndexOf(child.Manifest.Capabilities, "reminders.read") < 0) continue;
                        try
                        {
                            if (child.HasExited) throw new IOException("Plugin process exited.");
                            string executable;
                            PluginManifest current = store.ReadEnabled(child.Manifest.Id, out executable);
                            if (current.Version != child.Manifest.Version ||
                                Array.IndexOf(current.Capabilities, "reminders.read") < 0)
                                throw new InvalidOperationException("Reminder read access changed.");
                            bool synchronized = child.SyncReminderSnapshot(snapshot, lifetime.Token);
                            if (synchronized && Array.IndexOf(current.Capabilities,"reminders.history")>=0)
                                child.ProcessReminderHistory(history,lifetime.Token);
                            if (synchronized && Array.IndexOf(current.Capabilities, "reminders.write") >= 0)
                                child.ProcessReminderAction(snapshot, apply, lifetime.Token);
                        }
                        catch (Exception error) { FailSlot(slot, error); }
                    }
                }
                catch (OperationCanceledException) { }
                finally { operations.Release(); }
            });
        }

        internal Task<List<PluginDelivery>> CheckHealthAsync()
        {
            return Task.Run(delegate
            {
                List<PluginDelivery> deliveries = new List<PluginDelivery>();
                if (DetectWake()) return deliveries;
                if (IsSuspended || IsResumeRecoveryPending) return deliveries;
                if (!operations.Wait(0)) return deliveries; // no accumulated timer work
                try
                {
                    CheckOpen();
                    List<Slot> running;
                    lock (sync) running = new List<Slot>(slots.Values);
                    foreach (Slot slot in running)
                    {
                        PluginChild child = slot.Child;
                        if (child == null || slot.Status != "running") continue;
                        try
                        {
                            if (child.HasExited) throw new IOException(PluginPackageStore.LocalizeText("Процесс плагина завершился.", "Plugin process exited."));
                            child.Ping(lifetime.Token);
                            if (Array.IndexOf(child.Manifest.Capabilities, "notification") >= 0)
                            {
                                // Poll drains the plugin's batch. A malicious or noisy trusted
                                // plugin must not flood the desktop or an unbounded queue.
                                PluginNotice[] notices;
                                try { notices = child.Poll(lifetime.Token); }
                                catch (PluginRemoteException) { continue; }
                                DateTime now = DateTime.UtcNow;
                                if (notices.Length > 0 && deliveries.Count < 8 &&
                                    now - slot.LastNoticeUtc >= TimeSpan.FromSeconds(15))
                                {
                                    slot.LastNoticeUtc = now;
                                    deliveries.Add(new PluginDelivery { Id = child.Manifest.Id,
                                        Version = child.Manifest.Version, Name = child.Manifest.DisplayName, ProcessId = child.ProcessId, Notice = notices[0] });
                                }
                            }
                        }
                        catch (Exception error) { FailSlot(slot, error); }
                    }
                }
                catch (OperationCanceledException) { }
                finally { operations.Release(); }
                return deliveries;
            });
        }

        public void Dispose()
        {
            List<PluginChild> children = new List<PluginChild>();
            lock (sync)
            {
                if (closing) return;
                closing = true;
                PluginRecovered = null;
                foreach (Slot slot in slots.Values)
                    if (slot.Child != null) children.Add(slot.Child);
            }
            lifetime.Cancel();
            // Do not wait for the package/operation gate or UI callbacks on host exit.
            // Stop independent children in parallel, then force any remaining jobs closed.
            List<Task> shutdowns = new List<Task>();
            foreach (PluginChild child in children)
            {
                PluginChild owned = child;
                shutdowns.Add(Task.Run(delegate { owned.Stop(); }));
            }
            try { Task.WaitAll(shutdowns.ToArray(), 2500); } catch (AggregateException) { }
            finally { foreach (PluginChild child in children) child.ForceTerminate(); }
        }
    }
}
