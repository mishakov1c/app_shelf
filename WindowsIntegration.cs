// HKCU logon registration and unified, application-owned sound notifications.
// No administrator rights, external tools, services or scheduled tasks.
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using Microsoft.Win32;

namespace AppShelf
{
    public static class WindowsStartup
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppValueName = "AppShelf";

        public sealed class State
        {
            public string RawValue;
            public bool Enabled;
            public bool InTray;
            public bool PointsToCurrentExe;
        }

        public static bool IsTrayLaunch()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
                if (String.Equals(args[i], "--tray", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string CurrentExecutable()
        {
            string filename = Process.GetCurrentProcess().MainModule.FileName;
            if (String.IsNullOrWhiteSpace(filename) ||
                filename.IndexOf('"') >= 0 || !Path.IsPathRooted(filename))
                throw new InvalidOperationException(UiLanguage.T("Не удалось определить путь к AppShelf.exe.", "Could not determine the AppShelf.exe path."));
            return Path.GetFullPath(filename);
        }

        private static string Command(bool inTray)
        {
            return "\"" + CurrentExecutable() + "\"" + (inTray ? " --tray" : "");
        }

        public static State Read()
        {
            // A test profile must never reflect or modify the installed profile's
            // Windows autostart value.
            if (AppProfile.IsCustomDataDirectory)
                return new State { RawValue = null, Enabled = false, InTray = false, PointsToCurrentExe = false };
            string value = null;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                if (key != null) value = key.GetValue(AppValueName) as string;
            bool enabled = !String.IsNullOrWhiteSpace(value);
            return new State
            {
                RawValue = value,
                Enabled = enabled,
                InTray = enabled && value.TrimEnd().EndsWith(" --tray", StringComparison.OrdinalIgnoreCase),
                PointsToCurrentExe = enabled &&
                    (String.Equals(value, Command(false), StringComparison.OrdinalIgnoreCase) ||
                     String.Equals(value, Command(true), StringComparison.OrdinalIgnoreCase))
            };
        }

        public static void Apply(bool enabled, bool inTray)
        {
            if (AppProfile.IsCustomDataDirectory) return;
            WriteRaw(enabled ? Command(inTray) : null);
        }

        // Restore an exact previous Run value if saving AppShelf config fails.
        public static void WriteRaw(string command)
        {
            if (AppProfile.IsCustomDataDirectory) return;
            if (String.IsNullOrWhiteSpace(command))
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                    if (key != null) key.DeleteValue(AppValueName, false);
                return;
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (key == null) throw new InvalidOperationException(UiLanguage.T("Нет доступа к автозапуску Windows.", "Windows startup settings are inaccessible."));
                key.SetValue(AppValueName, command, RegistryValueKind.String);
            }
        }
    }

    // Typed delivery boundary. UI routing and suppression will build on this
    // without moving reminder, timer or update state into the transport.
    internal enum NotificationKind
    {
        CoreUpdate, PluginUpdate, MixedUpdates, NewPlugin, Reminder, Countdown, Pomodoro, Plugin, Tabata
    }

    // Navigation is intentionally separated from notification delivery.
    // Only a transport that identifies the activated request may select a
    // specific destination. An unidentified callback always opens the shell.
    internal enum NotificationDestination
    {
        Main, CoreUpdates, PluginUpdates, UpdateCenter, Catalog, Reminders, Countdown, Pomodoro, Plugin, Tabata
    }

    internal static class NotificationNavigation
    {
        internal static NotificationDestination Resolve(NotificationRequest identifiedRequest)
        {
            if (identifiedRequest == null) return NotificationDestination.Main;
            switch (identifiedRequest.Kind)
            {
                case NotificationKind.CoreUpdate: return NotificationDestination.CoreUpdates;
                case NotificationKind.PluginUpdate: return NotificationDestination.PluginUpdates;
                case NotificationKind.MixedUpdates: return NotificationDestination.UpdateCenter;
                case NotificationKind.NewPlugin: return NotificationDestination.Catalog;
                case NotificationKind.Reminder: return NotificationDestination.Reminders;
                case NotificationKind.Countdown: return NotificationDestination.Countdown;
                case NotificationKind.Pomodoro: return NotificationDestination.Pomodoro;
                case NotificationKind.Tabata: return NotificationDestination.Tabata;
                case NotificationKind.Plugin: return NotificationDestination.Plugin;
                default: return NotificationDestination.Main;
            }
        }
    }

    internal sealed class NotificationRequest
    {
        internal NotificationKind Kind { get; private set; }
        internal int TimeoutMilliseconds { get; private set; }
        internal string Title { get; private set; }
        internal string Message { get; private set; }
        internal DateTime CreatedUtc { get; private set; }
        private readonly string[] targets;

        internal NotificationRequest(NotificationKind kind, int timeoutMilliseconds, string title, string message, params string[] targetIds)
        {
            Kind = kind;
            TimeoutMilliseconds = timeoutMilliseconds;
            Title = title;
            Message = message;
            CreatedUtc = DateTime.UtcNow;
            targets = targetIds == null ? new string[0] : (string[])targetIds.Clone();
        }

        internal string[] TargetIds { get { return (string[])targets.Clone(); } }
    }

    // Opaque per-process activation tickets. Windows receives only a random
    // identifier; titles, targets and navigation actions remain in memory.
    // Never infer a request from the last delivered toast or accept stale
    // tickets from a previous process. The callback may arrive on a COM thread.
    internal sealed class NotificationActivationTickets : IDisposable
    {
        internal const int DefaultCapacity = 128;
        internal static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);
        private sealed class Entry
        {
            internal string Token;
            internal NotificationRequest Request;
            internal DateTime ExpiresUtc;
        }

        private readonly object gate = new object();
        private readonly List<Entry> entries = new List<Entry>();
        private readonly int capacity;
        private readonly TimeSpan lifetime;
        private readonly Func<DateTime> utcNow;
        private bool closed;

        internal NotificationActivationTickets()
            : this(DefaultCapacity, DefaultLifetime, delegate { return DateTime.UtcNow; }) { }

        internal NotificationActivationTickets(int capacity, TimeSpan lifetime, Func<DateTime> utcNow)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException("capacity");
            if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException("lifetime");
            if (utcNow == null) throw new ArgumentNullException("utcNow");
            this.capacity = capacity;
            this.lifetime = lifetime;
            this.utcNow = utcNow;
        }

        private void Purge(DateTime now)
        {
            entries.RemoveAll(delegate(Entry item) { return item.ExpiresUtc <= now; });
        }

        internal string Issue(NotificationRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            lock (gate)
            {
                if (closed) throw new ObjectDisposedException("NotificationActivationTickets");
                DateTime now = utcNow();
                Purge(now);
                // Retain the newest bounded set, not an unbounded notification history.
                if (entries.Count >= capacity) entries.RemoveAt(0);
                string token;
                do { token = "as:" + Guid.NewGuid().ToString("N"); }
                while (Find(token) >= 0);
                entries.Add(new Entry { Token = token, Request = request, ExpiresUtc = now.Add(lifetime) });
                return token;
            }
        }

        private int Find(string token)
        {
            return entries.FindIndex(delegate(Entry item) { return String.Equals(item.Token, token, StringComparison.Ordinal); });
        }

        internal bool TryConsume(string token, out NotificationRequest request)
        {
            request = null;
            if (token == null || token.Length != 35 || !token.StartsWith("as:", StringComparison.Ordinal)) return false;
            lock (gate)
            {
                if (closed) return false;
                Purge(utcNow());
                int index = Find(token);
                if (index < 0) return false;
                request = entries[index].Request;
                entries.RemoveAt(index); // atomic one-time consumption
                return true;
            }
        }

        // The transport must discard tickets when a send fails.
        internal void Discard(string token)
        {
            lock (gate)
            {
                int index = Find(token);
                if (index >= 0) entries.RemoveAt(index);
            }
        }

        public void Dispose()
        {
            lock (gate) { closed = true; entries.Clear(); }
        }
    }

    // The sender reports Unavailable only before attempting submission.
    // A blocked Windows notification is handled, never retried via balloons.
    // A thrown submission error is ambiguous and must not produce a second
    // system notification. The caller retains its existing non-toast policy.
    internal enum NativeNotificationDelivery
    {
        Unavailable, Suppressed, Submitted
    }

    internal sealed class NativeNotificationSession : IDisposable
    {
        private readonly NotificationActivationTickets tickets;
        private readonly Func<string, NotificationRequest, NativeNotificationDelivery> send;
        private readonly Action<NotificationRequest> postNavigation;

        internal NativeNotificationSession(NotificationActivationTickets tickets,
            Func<string, NotificationRequest, NativeNotificationDelivery> send,
            Action<NotificationRequest> postNavigation)
        {
            if (tickets == null) throw new ArgumentNullException("tickets");
            if (send == null) throw new ArgumentNullException("send");
            if (postNavigation == null) throw new ArgumentNullException("postNavigation");
            this.tickets = tickets;
            this.send = send;
            this.postNavigation = postNavigation;
        }

        // Returns false only when it is safe for the caller to use the legacy
        // transport. Retain a ticket solely for an accepted native submission.
        internal bool TryDeliver(NotificationRequest request)
        {
            string token = tickets.Issue(request);
            bool retain = false;
            try
            {
                NativeNotificationDelivery result = send(token, request);
                switch (result)
                {
                    case NativeNotificationDelivery.Unavailable: return false;
                    case NativeNotificationDelivery.Suppressed: return true;
                    case NativeNotificationDelivery.Submitted: retain = true; return true;
                    default: throw new InvalidOperationException("Unknown native delivery result.");
                }
            }
            finally
            {
                if (!retain) tickets.Discard(token);
            }
        }

        // Invoke the supplied dispatcher-posting callback, not WPF directly.
        // Production navigation must still check its own shutdown guard.
        internal bool TryActivate(string token)
        {
            NotificationRequest request;
            if (!tickets.TryConsume(token, out request)) return false;
            postNavigation(request);
            return true;
        }

        public void Dispose() { tickets.Dispose(); }
    }

    // Native .NET Framework WinRT projection. The caller must already own
    // a registered application identity and class factory. No registry writes
    // or application identity creation happen here.
    internal sealed class WinRtNotificationSender
    {
        private readonly string appId;
        private readonly Type managerType, notifierType, xmlType, toastType;
        private readonly object notifier;
        private bool initialized;

        internal WinRtNotificationSender(string appId)
        {
            if (String.IsNullOrWhiteSpace(appId)) throw new ArgumentException("Missing app identity.", "appId");
            this.appId = appId;
            managerType = Resolve("Windows.UI.Notifications.ToastNotificationManager", "Windows.UI");
            notifierType = Resolve("Windows.UI.Notifications.ToastNotifier", "Windows.UI");
            xmlType = Resolve("Windows.Data.Xml.Dom.XmlDocument", "Windows.Data");
            toastType = Resolve("Windows.UI.Notifications.ToastNotification", "Windows.UI");
            notifier = managerType.GetMethod("CreateToastNotifier", new Type[] { typeof(string) }).Invoke(null, new object[] { appId });
        }

        internal static Type Resolve(string name, string assembly)
        {
            return Type.GetType(name + ", " + assembly + ", ContentType=WindowsRuntime", true);
        }

        // Limit XML text at the boundary, preserving surrogate pairs and
        // replacing characters not permitted by XML 1.0. Plugin text is data.
        private static string EscapeText(string text, int maxLength)
        {
            if (String.IsNullOrEmpty(text)) return String.Empty;
            StringBuilder result = new StringBuilder(Math.Min(maxLength, text.Length));
            for (int i = 0; i < text.Length && result.Length < maxLength; i++)
            {
                char c = text[i];
                if (Char.IsHighSurrogate(c) && i + 1 < text.Length && Char.IsLowSurrogate(text[i + 1]))
                {
                    if (result.Length + 2 > maxLength) break;
                    result.Append(c); result.Append(text[++i]);
                }
                else if (c == '\t' || c == '\r' || c == '\n' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD))
                    result.Append(c);
                else result.Append('\uFFFD');
            }
            return System.Security.SecurityElement.Escape(result.ToString());
        }

        internal static string BuildXml(string token, NotificationRequest request)
        {
            Guid id;
            if (token == null || token.Length != 35 || !token.StartsWith("as:", StringComparison.Ordinal) ||
                !Guid.TryParseExact(token.Substring(3), "N", out id))
                throw new ArgumentException("Invalid activation ticket.", "token");
            if (request == null) throw new ArgumentNullException("request");
            bool explicitSound = request.Kind == NotificationKind.Countdown ||
                request.Kind == NotificationKind.Pomodoro || request.Kind == NotificationKind.Reminder ||
                request.Kind == NotificationKind.Tabata;
            return "<toast launch=\"" + token + "\"><visual><binding template=\"ToastGeneric\"><text>" +
                EscapeText(request.Title, 256) + "</text><text>" + EscapeText(request.Message, 4096) +
                "</text></binding></visual>" + (explicitSound ? "<audio silent=\"true\"/>" : "") + "</toast>";
        }

        internal static object CreateToast(Type xmlType, Type toastType, string xml)
        {
            object document = Activator.CreateInstance(xmlType);
            xmlType.GetMethod("LoadXml", new Type[] { typeof(string) }).Invoke(document, new object[] { xml });
            return toastType.GetConstructor(new Type[] { xmlType }).Invoke(new object[] { document });
        }

        private void Show(object toast)
        {
            notifierType.GetMethod("Show", new Type[] { toastType }).Invoke(notifier, new object[] { toast });
        }

        private string ReadSetting()
        {
            return notifierType.GetProperty("Setting").GetValue(notifier, null).ToString();
        }

        private void Bootstrap()
        {
            // First-use registration can leave Setting unavailable until Show.
            // Do not clear other AppShelf notifications or override OS settings.
            object toast = CreateToast(xmlType, toastType,
                "<toast><visual><binding template=\"ToastGeneric\"><text>AppShelf</text></binding></visual><audio silent=\"true\"/></toast>");
            string tag = Guid.NewGuid().ToString("N").Substring(0, 16);
            const string group = "as-init";
            toastType.GetProperty("Tag").SetValue(toast, tag, null);
            toastType.GetProperty("Group").SetValue(toast, group, null);
            toastType.GetProperty("SuppressPopup").SetValue(toast, true, null);
            toastType.GetProperty("ExpirationTime").SetValue(toast, DateTimeOffset.Now.AddSeconds(15), null);
            Show(toast);
            object history = managerType.GetProperty("History").GetValue(null, null);
            Type historyType = Resolve("Windows.UI.Notifications.ToastNotificationHistory", "Windows.UI");
            historyType.GetMethod("Remove", new Type[] { typeof(string), typeof(string), typeof(string) })
                .Invoke(history, new object[] { tag, group, appId });
        }

        internal NativeNotificationDelivery Send(string token, NotificationRequest request)
        {
            string setting;
            try { setting = ReadSetting(); }
            catch (TargetInvocationException error)
            {
                if (initialized || error.InnerException == null ||
                    error.InnerException.HResult != unchecked((int)0x80070490)) throw;
                initialized = true; // at most one attempt in this sender
                Bootstrap();
                setting = ReadSetting();
            }
            initialized = true;
            if (!String.Equals(setting, "Enabled", StringComparison.Ordinal)) return NativeNotificationDelivery.Suppressed;
            object toast = CreateToast(xmlType, toastType, BuildXml(token, request));
            toastType.GetProperty("ExpirationTime").SetValue(toast, DateTimeOffset.Now.Add(NotificationActivationTickets.DefaultLifetime), null);
            Show(toast);
            return NativeNotificationDelivery.Submitted;
        }
    }

    // Windows SDK INotificationActivationCallback and IClassFactory ABI.
    // COM-visible public interfaces/classes, internal construction only.
    [ComVisible(true)]
    [Guid("53E31837-6600-4A81-9395-75CFFE746F94")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INativeToastActivationCallback
    {
        [PreserveSig]
        int Activate([MarshalAs(UnmanagedType.LPWStr)] string app,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, IntPtr input, uint count);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class NativeToastActivationCallback : INativeToastActivationCallback
    {
        private readonly string appId;
        private Func<string, bool> activate;
        internal NativeToastActivationCallback(string appId, Func<string, bool> activate)
        {
            if (String.IsNullOrWhiteSpace(appId)) throw new ArgumentException("Missing app identity.", "appId");
            if (activate == null) throw new ArgumentNullException("activate");
            this.appId = appId; this.activate = activate;
        }

        public int Activate(string app, string arguments, IntPtr input, uint count)
        {
            if (!String.Equals(app, appId, StringComparison.Ordinal) || count != 0 || String.IsNullOrEmpty(arguments))
                return unchecked((int)0x80070057);
            Func<string, bool> handler = Interlocked.CompareExchange(ref activate, null, null);
            if (handler == null) return 1;
            try { return handler(arguments) ? 0 : 1; }
            catch (Exception error) { return Marshal.GetHRForException(error); }
        }

        internal void Close() { Interlocked.Exchange(ref activate, null); }
    }

    [ComVisible(true)]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INativeToastClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance);
        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool locked);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class NativeToastClassFactory : INativeToastClassFactory
    {
        private readonly NativeToastActivationCallback callback;
        internal NativeToastClassFactory(NativeToastActivationCallback callback)
        {
            if (callback == null) throw new ArgumentNullException("callback");
            this.callback = callback;
        }

        public int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance)
        {
            instance = IntPtr.Zero;
            if (outer != IntPtr.Zero) return unchecked((int)0x80040110);
            IntPtr unknown = IntPtr.Zero;
            try
            {
                unknown = Marshal.GetIUnknownForObject(callback);
                return Marshal.QueryInterface(unknown, ref iid, out instance);
            }
            catch (Exception error) { return Marshal.GetHRForException(error); }
            finally { if (unknown != IntPtr.Zero) Marshal.Release(unknown); }
        }

        public int LockServer(bool locked) { return 0; }
    }

    // Registers only the running class object, not any persistent HKCU
    // identity. Dispose on the apartment that registered it. The session
    // and WPF navigation guard reject any callback racing with shutdown.
    internal sealed class NativeToastClassRegistration : IDisposable
    {
        [DllImport("ole32.dll")]
        private static extern int CoRegisterClassObject(ref Guid clsid, IntPtr factory, uint context, uint flags, out uint cookie);
        [DllImport("ole32.dll")]
        private static extern int CoRevokeClassObject(uint cookie);

        private readonly int ownerThread;
        private readonly NativeToastActivationCallback callback;
        private readonly NativeToastClassFactory factory;
        private uint cookie;

        internal NativeToastClassRegistration(Guid clsid, NativeToastActivationCallback callback)
        {
            if (clsid == Guid.Empty) throw new ArgumentException("Empty CLSID.", "clsid");
            if (callback == null) throw new ArgumentNullException("callback");
            ownerThread = Thread.CurrentThread.ManagedThreadId;
            this.callback = callback;
            factory = new NativeToastClassFactory(callback);
            IntPtr pointer = Marshal.GetComInterfaceForObject(factory, typeof(INativeToastClassFactory));
            try
            {
                Marshal.ThrowExceptionForHR(CoRegisterClassObject(ref clsid, pointer, 4, 1, out cookie));
            }
            finally { Marshal.Release(pointer); }
        }

        internal bool Registered { get { return cookie != 0; } }

        public void Dispose()
        {
            if (cookie == 0) return;
            if (Thread.CurrentThread.ManagedThreadId != ownerThread)
                throw new InvalidOperationException("Revoke native notification class on its owning apartment.");
            callback.Close();
            Marshal.ThrowExceptionForHR(CoRevokeClassObject(cookie));
            cookie = 0;
            GC.KeepAlive(factory);
        }
    }

    // Fixed product identity, retained across normal exit and EXE moves.
    // Operates on the caller's HKCU Classes root; tests supply a private root.
    internal static class NativeToastIdentity
    {
        internal const string AppId = "AppShelf.Desktop";
        internal static readonly Guid ClassId = new Guid("0b73e04e-8dc6-4c08-a7a4-bc86fbf38d95");
        internal const string OwnerName = "AppShelfNativeOwner";
        internal const string OwnerValue = "AppShelf.NativeToast.v1";
        internal static string AppKey { get { return @"AppUserModelId\" + AppId; } }
        internal static string ClassKey { get { return @"CLSID\" + ClassId.ToString("B"); } }

        private static void CheckOwner(RegistryKey root, string path)
        {
            using (RegistryKey key = root.OpenSubKey(path))
                if (key != null && !String.Equals(key.GetValue(OwnerName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                    OwnerValue, StringComparison.Ordinal))
                    throw new InvalidOperationException("Foreign native notification registration: " + path);
        }

        private static void EnsureKey(RegistryKey root, string path, Stack<Action> undo)
        {
            using (RegistryKey key = root.OpenSubKey(path))
                if (key != null) return;
            using (RegistryKey key = root.CreateSubKey(path))
            {
                if (key == null) throw new IOException("Could not create native notification registration.");
                undo.Push(delegate { root.DeleteSubKeyTree(path, false); });
            }
        }

        private static void SetString(RegistryKey root, string path, string name, string value, Stack<Action> undo)
        {
            using (RegistryKey key = root.OpenSubKey(path, true))
            {
                if (key == null) throw new IOException("Missing native notification registration.");
                object old = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (old != null && key.GetValueKind(name) != RegistryValueKind.String)
                    throw new InvalidOperationException("Unexpected notification registration value type.");
                if (String.Equals(old as string, value, StringComparison.Ordinal)) return;
                undo.Push(delegate
                {
                    using (RegistryKey restore = root.OpenSubKey(path, true))
                    {
                        if (restore == null) throw new IOException("Cannot roll back native notification registration.");
                        if (old == null) restore.DeleteValue(name, false);
                        else restore.SetValue(name, old, RegistryValueKind.String);
                    }
                });
                key.SetValue(name, value, RegistryValueKind.String);
            }
        }

        internal static void Ensure(RegistryKey root, string exe, Action initialize)
        {
            if (root == null) throw new ArgumentNullException("root");
            if (initialize == null) throw new ArgumentNullException("initialize");
            string command = NativeToastTrialHost.LocalServerCommand(exe);
            CheckOwner(root, AppKey);
            CheckOwner(root, ClassKey);
            // Refuse an unexpected activator even on a marked registration.
            using (RegistryKey key = root.OpenSubKey(AppKey))
            {
                object old = key == null ? null : key.GetValue("CustomActivator", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (old != null && !String.Equals(old as string, ClassId.ToString("B"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unexpected native notification activator.");
            }
            Stack<Action> undo = new Stack<Action>();
            try
            {
                EnsureKey(root, ClassKey, undo);
                SetString(root, ClassKey, OwnerName, OwnerValue, undo);
                string server = ClassKey + @"\LocalServer32";
                EnsureKey(root, server, undo);
                SetString(root, server, "", command, undo);
                EnsureKey(root, AppKey, undo);
                SetString(root, AppKey, OwnerName, OwnerValue, undo);
                SetString(root, AppKey, "DisplayName", "AppShelf", undo);
                SetString(root, AppKey, "CustomActivator", ClassId.ToString("B"), undo);
                initialize();
                undo.Clear();
            }
            catch
            {
                while (undo.Count > 0)
                    try { undo.Pop()(); } catch (Exception error) { ConfigStore.Log(error); }
                throw;
            }
        }
    }

    // Default durable identity, or the older opt-in GUID-scoped trial.
    // No cold-start navigation, no modification of Windows sound/notification settings.
    internal sealed class NativeToastTrialHost : IDisposable
    {
        internal const string TrialArgument = "--native-toast-trial";
        internal const string ActivationArgument = "--native-toast-inactive";
        private readonly string appId, appKey, comKey, marker;
        private readonly NativeToastActivationCallback callback;
        private NativeToastClassRegistration registration;
        private bool ownsApp, ownsCom, durableReady;
        private WinRtNotificationSender sender;

        internal static string LocalServerCommand(string exe)
        {
            if (String.IsNullOrWhiteSpace(exe) || !Path.IsPathRooted(exe) || exe.IndexOf('"') >= 0)
                throw new ArgumentException("Invalid executable path.", "exe");
            return "\"" + Path.GetFullPath(exe) + "\" " + ActivationArgument;
        }

        internal static bool IsTrial(string[] args)
        {
            return args != null && args.Length == 2 && args[1] == TrialArgument;
        }

        internal static bool UseNative(string[] args)
        {
            if (args != null)
                for (int i = 1; i < args.Length; i++)
                    if (args[i] == "--legacy-notifications") return false;
            return true;
        }

        internal static bool IsInactiveActivation(string[] args)
        {
            // COM can append -Embedding. Never start AppShelf in this mode.
            return args != null && args.Length >= 2 && args[1] == ActivationArgument;
        }

        internal NativeToastTrialHost(Func<string, bool> activate, bool durable)
        {
            Guid clsid = durable ? NativeToastIdentity.ClassId : Guid.NewGuid();
            marker = clsid.ToString("N");
            appId = durable ? NativeToastIdentity.AppId : "AppShelf.NativeTrial." + marker;
            appKey = @"Software\Classes\AppUserModelId\" + appId;
            comKey = @"Software\Classes\CLSID\" + clsid.ToString("B");
            callback = new NativeToastActivationCallback(appId, activate);
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                if (durable)
                {
                    using (RegistryKey classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", true))
                        NativeToastIdentity.Ensure(classes, exe, delegate
                        {
                            registration = new NativeToastClassRegistration(clsid, callback);
                            sender = new WinRtNotificationSender(appId);
                        });
                    durableReady = true;
                    return;
                }
                string command = LocalServerCommand(exe);
                using (RegistryKey existing = Registry.CurrentUser.OpenSubKey(comKey))
                    if (existing != null) throw new InvalidOperationException("Native trial CLSID collision.");
                using (RegistryKey existing = Registry.CurrentUser.OpenSubKey(appKey))
                    if (existing != null) throw new InvalidOperationException("Native trial AUMID collision.");
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(comKey))
                {
                    if (key == null) throw new IOException("Could not create trial class key.");
                    ownsCom = true;
                    key.SetValue("AppShelfTrialOwner", marker, RegistryValueKind.String);
                    using (RegistryKey local = key.CreateSubKey("LocalServer32"))
                    {
                        if (local == null) throw new IOException("Could not create trial server key.");
                        local.SetValue(null, command, RegistryValueKind.String);
                    }
                }
                registration = new NativeToastClassRegistration(clsid, callback);
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(appKey))
                {
                    if (key == null) throw new IOException("Could not create trial identity.");
                    ownsApp = true;
                    key.SetValue("AppShelfTrialOwner", marker, RegistryValueKind.String);
                    key.SetValue("DisplayName", "AppShelf", RegistryValueKind.String);
                    key.SetValue("CustomActivator", clsid.ToString("B"), RegistryValueKind.String);
                }
                sender = new WinRtNotificationSender(appId);
            }
            catch { Dispose(); throw; }
        }

        internal NativeNotificationDelivery Send(string token, NotificationRequest request)
        {
            if (sender == null) return NativeNotificationDelivery.Unavailable;
            return sender.Send(token, request);
        }

        private void RemoveOwnKey(string path, bool owned)
        {
            if (!owned) return;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path))
                if (key == null || !String.Equals(key.GetValue("AppShelfTrialOwner") as string, marker, StringComparison.Ordinal)) return;
            Registry.CurrentUser.DeleteSubKeyTree(path, false);
        }

        public void Dispose()
        {
            sender = null;
            callback.Close();
            try { if (registration != null) registration.Dispose(); }
            catch (Exception error) { ConfigStore.Log(error); }
            finally
            {
                registration = null;
                try
                {
                    if (ownsApp || durableReady)
                    {
                        Type manager = WinRtNotificationSender.Resolve("Windows.UI.Notifications.ToastNotificationManager", "Windows.UI");
                        object history = manager.GetProperty("History").GetValue(null, null);
                        Type historyType = WinRtNotificationSender.Resolve("Windows.UI.Notifications.ToastNotificationHistory", "Windows.UI");
                        historyType.GetMethod("Clear", new Type[] { typeof(string) }).Invoke(history, new object[] { appId });
                    }
                }
                catch (Exception error) { ConfigStore.Log(error); }
                try { RemoveOwnKey(appKey, ownsApp); } catch (Exception error) { ConfigStore.Log(error); }
                try { RemoveOwnKey(comKey, ownsCom); } catch (Exception error) { ConfigStore.Log(error); }
                ownsApp = ownsCom = durableReady = false;
            }
        }
    }

    internal static class NotificationService
    {
        // True means handed to the transport, not that Windows displayed it.
        // A missing transport is distinct from a delivery exception; existing
        // callers retain their fallback and error-handling policies.
        internal static bool TryDeliver(NotificationRequest request, Func<bool> available, Action<NotificationRequest> deliver)
        {
            if (request == null) throw new ArgumentNullException("request");
            if (available == null) throw new ArgumentNullException("available");
            if (deliver == null) throw new ArgumentNullException("deliver");
            if (!available()) return false;
            deliver(request);
            return true;
        }
    }

    public static class NotificationAudio
    {
        // Original, deterministic PCM cues generated from simple sine waves.
        // No downloaded sound files, dependencies or temporary paths.
        private static readonly object CustomSoundGate = new object();
        private static bool customSoundBusy;
        private static int customSoundGeneration;
        private static int previewGeneration;
        internal static string NormalizeProfile(string profile)
        {
            switch (profile)
            {
                case "none": case "soft": case "melody": case "timer": case "reminder": return profile;
                default: return "system";
            }
        }

        internal static int NormalizeVolume(int? volume)
        {
            return !volume.HasValue || volume.Value < 0 || volume.Value > 100 ? 70 : volume.Value;
        }

        // Mono PCM16 WAV, 22050 Hz. A small attack/release envelope avoids
        // clicks; volume scales samples, never the system mixer.
        internal static byte[] CreateProfileWave(string profile, int volume)
        {
            return CreateCueWave(profile, volume, TabataCue.None);
        }

        internal static byte[] CreateCueWave(string profile, int volume, TabataCue cue)
        {
            const int rate = 22050;
            double[] notes;
            int noteMs, gapMs;
            switch (NormalizeProfile(profile))
            {
                case "soft": notes = new[] { 523.25, 659.25 }; noteMs = 240; gapMs = 45; break;
                case "melody": notes = new[] { 440.0, 554.37, 659.25, 880.0 }; noteMs = 240; gapMs = 35; break;
                case "timer": notes = new[] { 659.25, 880.0, 659.25, 880.0 }; noteMs = 190; gapMs = 90; break;
                case "reminder": notes = new[] { 587.33, 783.99, 587.33, 783.99, 587.33 }; noteMs = 250; gapMs = 100; break;
                default: throw new ArgumentException("Not a custom sound profile.", "profile");
            }
            if (cue != TabataCue.None)
            {
                double low = notes[0], high = notes[1];
                switch (cue)
                {
                    case TabataCue.Work: notes = new[] { high }; break;
                    case TabataCue.Rest: notes = new[] { high, low }; break;
                    case TabataCue.NewCycle: notes = new[] { low, low, high }; break;
                    case TabataCue.Complete: notes = new[] { low, high, low, high }; break;
                }
                noteMs = 120;
                gapMs = 40;
            }
            int samples = rate * noteMs / 1000;
            int gap = rate * gapMs / 1000;
            int total = notes.Length * samples + (notes.Length - 1) * gap;
            double amplitude = 12000.0 * NormalizeVolume(volume) / 100.0;
            int attack = rate / 100, release = rate / 20;
            using (MemoryStream output = new MemoryStream(44 + total * 2))
            using (BinaryWriter writer = new BinaryWriter(output))
            {
                writer.Write(new byte[] { 82, 73, 70, 70 }); writer.Write(36 + total * 2);
                writer.Write(new byte[] { 87, 65, 86, 69, 102, 109, 116, 32 });
                writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
                writer.Write(new byte[] { 100, 97, 116, 97 }); writer.Write(total * 2);
                for (int n = 0; n < notes.Length; n++)
                {
                    for (int i = 0; i < samples; i++)
                    {
                        double envelope = Math.Min(1.0, Math.Min((double)i / attack, (double)(samples - 1 - i) / release));
                        double angle = 2.0 * Math.PI * notes[n] * i / rate;
                        writer.Write((short)(amplitude * envelope * (0.85 * Math.Sin(angle) + 0.15 * Math.Sin(angle * 2))));
                    }
                    if (n < notes.Length - 1)
                        for (int i = 0; i < gap; i++) writer.Write((short)0);
                }
                writer.Flush();
                return output.ToArray();
            }
        }

        internal static void CancelPendingCustomSound()
        {
            lock (CustomSoundGate) { unchecked { customSoundGeneration++; } }
        }

        // Closing settings must cancel only a queued preview, not an
        // unrelated notification that is using the same player.
        internal static void CancelPendingPreview()
        {
            lock (CustomSoundGate) { unchecked { previewGeneration++; } }
        }

        // One short custom cue at a time; no backlog. SoundPlayer.PlaySync
        // runs exclusively on a worker and never blocks the WPF dispatcher.
        // Mute cancels queued work; an already playing cue ends naturally.
        private static void QueueCustomSound(string profile, int? volume, bool preview = false,
            TabataCue cue = TabataCue.None, Func<bool> isCurrent = null)
        {
            int level = NormalizeVolume(volume);
            if (level == 0) return;
            int generation, previewToken;
            lock (CustomSoundGate)
            {
                if (customSoundBusy) return;
                customSoundBusy = true;
                generation = customSoundGeneration;
                previewToken = previewGeneration;
            }
            try
            {
                if (!System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        using (MemoryStream wave = new MemoryStream(CreateCueWave(profile, level, cue), false))
                        using (System.Media.SoundPlayer player = new System.Media.SoundPlayer(wave))
                        {
                            lock (CustomSoundGate)
                                if (generation != customSoundGeneration || (preview && previewToken != previewGeneration)) return;
                            if (isCurrent != null && !isCurrent()) return;
                            player.PlaySync();
                        }
                    }
                    catch (Exception) { } // Audio failure cannot interrupt event processing.
                    finally { lock (CustomSoundGate) { customSoundBusy = false; } }
                }))
                    lock (CustomSoundGate) { customSoundBusy = false; }
            }
            catch (Exception) { lock (CustomSoundGate) { customSoundBusy = false; } }
        }

        private static bool PlayCustomOrSilent(string value, int? volume)
        {
            string profile = NormalizeProfile(value);
            if (profile == "system") return false;
            if (profile != "none") QueueCustomSound(profile, volume);
            return true;
        }

        internal static void PreviewProfile(NotificationKind kind, string profile, int volume)
        {
            // Use the same player and the unsaved selection; never mutate the
            // real configuration or trigger a timer/reminder.
            profile = NormalizeProfile(profile);
            if (kind != NotificationKind.Pomodoro && kind != NotificationKind.Reminder && kind != NotificationKind.Countdown) return;
            if (profile == "none") return;
            if (profile != "system")
            {
                QueueCustomSound(profile, volume, true);
                return;
            }
            AppConfig draft = new AppConfig { SoundsEnabled = true, PomodoroSoundEnabled = true,
                RemindersSoundEnabled = true, CountdownSoundEnabled = true, NotificationSoundVolume = volume,
                PomodoroSoundProfile = profile, ReminderSoundProfile = profile, CountdownSoundProfile = profile };
            switch (kind)
            {
                case NotificationKind.Pomodoro: PlayPomodoro(draft); break;
                case NotificationKind.Reminder: PlayReminder(draft); break;
                case NotificationKind.Countdown: PlayCountdown(draft); break;
            }
        }

        public static bool ShouldPlayPomodoro(AppConfig config)
        {
            return config != null && config.SoundsEnabled != false &&
                config.PomodoroSoundEnabled != false;
        }

        public static bool ShouldPlayReminder(AppConfig config)
        {
            return config != null && config.SoundsEnabled != false &&
                config.RemindersSoundEnabled == true;
        }

        public static bool ShouldPlayCountdown(AppConfig config)
        {
            return config != null && config.SoundsEnabled != false &&
                config.CountdownSoundEnabled != false;
        }

        public static void PlayPomodoro(AppConfig config)
        {
            if (!ShouldPlayPomodoro(config) || PlayCustomOrSilent(config.PomodoroSoundProfile, config.NotificationSoundVolume)) return;
            try { System.Media.SystemSounds.Asterisk.Play(); }
            catch (Exception) { } // No sound should interrupt a timer.
        }

        public static void PlayReminder(AppConfig config)
        {
            if (!ShouldPlayReminder(config) || PlayCustomOrSilent(config.ReminderSoundProfile, config.NotificationSoundVolume)) return;
            try { System.Media.SystemSounds.Exclamation.Play(); }
            catch (Exception) { }
        }

        public static void PlayCountdown(AppConfig config)
        {
            if (!ShouldPlayCountdown(config) || PlayCustomOrSilent(config.CountdownSoundProfile, config.NotificationSoundVolume)) return;
            try { System.Media.SystemSounds.Asterisk.Play(); }
            catch (Exception) { }
        }

        internal static void PlayTabata(AppConfig config, TabataCue cue, Func<bool> isCurrent)
        {
            if (!ShouldPlayCountdown(config)) return;
            string profile = NormalizeProfile(config.CountdownSoundProfile);
            if (profile == "none") return;
            QueueCustomSound(profile == "system" ? "timer" : profile, config.NotificationSoundVolume, false, cue, isCurrent);
        }
    }
}
