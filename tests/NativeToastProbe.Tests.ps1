# Windows PowerShell 5.1 / .NET Framework. Default CI is non-interactive and writes no registry keys.
param([switch]$Interactive)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Xml;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;
using System.Security.Principal;

namespace AppShelfNativeToastProbe
{
    [ComVisible(true)]
    [Guid("53E31837-6600-4A81-9395-75CFFE746F94")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INotificationActivationCallback
    {
        [PreserveSig]
        int Activate([MarshalAs(UnmanagedType.LPWStr)] string app,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, IntPtr input, uint count);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Callback : INotificationActivationCallback
    {
        private readonly string app;
        private readonly List<string> accepted = new List<string>();
        public Callback(string appId) { app = appId; }
        public int Activate(string appId, string arguments, IntPtr input, uint count)
        {
            if (appId != app || (arguments != "probe:A" && arguments != "probe:B") || count != 0)
                return unchecked((int)0x80070057);
            lock (accepted)
            {
                if (accepted.Contains(arguments)) return 1;
                accepted.Add(arguments);
                return 0;
            }
        }
        public string[] Snapshot() { lock (accepted) return accepted.ToArray(); }
    }

    [ComVisible(true)]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance);
        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool locked);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class Factory : IClassFactory
    {
        private readonly Callback callback;
        public Factory(Callback value) { callback = value; }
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
            catch (Exception e) { return Marshal.GetHRForException(e); }
            finally { if (unknown != IntPtr.Zero) Marshal.Release(unknown); }
        }
        public int LockServer(bool locked) { return 0; }
    }

    public static class Probe
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int NativeActivate(IntPtr self,
            [MarshalAs(UnmanagedType.LPWStr)] string app,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, IntPtr input, uint count);

        [DllImport("ole32.dll")]
        private static extern int CoRegisterClassObject(ref Guid clsid, IntPtr factory, uint context, uint flags, out uint cookie);
        [DllImport("ole32.dll")]
        private static extern int CoRevokeClassObject(uint cookie);

        public static void TestFactory()
        {
            Callback callback = new Callback("factory-test");
            Factory factory = new Factory(callback);
            IntPtr instance;
            Guid iid = typeof(INotificationActivationCallback).GUID;
            Check(factory.CreateInstance(new IntPtr(1), ref iid, out instance) == unchecked((int)0x80040110) &&
                instance == IntPtr.Zero, "Aggregation accepted");
            Guid foreign = Guid.NewGuid();
            Check(factory.CreateInstance(IntPtr.Zero, ref foreign, out instance) == unchecked((int)0x80004002) &&
                instance == IntPtr.Zero, "Unsupported interface accepted");
            Marshal.ThrowExceptionForHR(factory.CreateInstance(IntPtr.Zero, ref iid, out instance));
            try
            {
                Check(instance != IntPtr.Zero, "Factory did not return callback");
                IntPtr entry = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), 3 * IntPtr.Size);
                NativeActivate activate = (NativeActivate)Marshal.GetDelegateForFunctionPointer(entry, typeof(NativeActivate));
                Check(activate(instance, "factory-test", "probe:B", IntPtr.Zero, 0) == 0, "Factory callback B");
                Check(activate(instance, "factory-test", "probe:A", IntPtr.Zero, 0) == 0, "Factory callback A");
                Check(callback.Snapshot().Length == 2, "Factory lost payload");
            }
            finally { if (instance != IntPtr.Zero) Marshal.Release(instance); GC.KeepAlive(factory); }
        }

        private static void PrintFailure(string stage, Exception error)
        {
            Console.Error.WriteLine("FAIL stage: " + stage);
            for (Exception current = error; current != null; current = current.InnerException)
            {
                Console.Error.WriteLine(current.GetType().FullName + " HRESULT=0x" +
                    unchecked((uint)current.HResult).ToString("X8") + ": " + current.Message);
                if (!string.IsNullOrEmpty(current.StackTrace)) Console.Error.WriteLine(current.StackTrace);
            }
        }

        public static void TestDiagnostics()
        {
            System.IO.TextWriter previous = Console.Error;
            using (System.IO.StringWriter buffer = new System.IO.StringWriter())
            {
                try
                {
                    Console.SetError(buffer);
                    PrintFailure("test-boundary", new InvalidOperationException("outer-test",
                        new COMException("inner-test", unchecked((int)0x800401F0))));
                    string result = buffer.ToString();
                    Check(result.Contains("test-boundary") && result.Contains("outer-test") &&
                        result.Contains("inner-test") && result.Contains("HRESULT=0x800401F0"),
                        "Diagnostics lost nested HRESULT or stage");
                }
                finally { Console.SetError(previous); }
            }
        }

        private static void DeleteOwnKey(string path, bool owned)
        {
            if (!owned) return;
            try { Registry.CurrentUser.DeleteSubKeyTree(path, false); Console.WriteLine("Removed HKCU\\" + path); }
            catch (Exception e) { Console.Error.WriteLine("Cleanup failed; remove HKCU\\" + path + ": " + e.Message); throw; }
        }

        public static void RunInteractive()
        {
            Check(Environment.UserInteractive, "Interactive desktop required");
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                Check(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), "Do not run elevated");
            Check(!Environment.Is64BitOperatingSystem || Environment.Is64BitProcess, "Use 64-bit Windows PowerShell");
            Exception error = null;
            Thread thread = new Thread(delegate()
            {
                try { RunShellProbe(); }
                catch (Exception e) { error = e; PrintFailure("interactive worker", e); }
            });
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
            thread.Join();
            if (error != null) throw new InvalidOperationException("Interactive shell probe failed", error);
        }

        private static object CreateBootstrapToast(Type xmlType, Type toastType)
        {
            object xml = Activator.CreateInstance(xmlType);
            const string payload = "<toast><visual><binding template=\"ToastGeneric\"><text>AppShelf probe initialization</text></binding></visual><audio silent=\"true\"/></toast>";
            xmlType.GetMethod("LoadXml", new Type[] { typeof(string) }).Invoke(xml, new object[] { payload });
            object toast = toastType.GetConstructor(new Type[] { xmlType }).Invoke(new object[] { xml });
            toastType.GetProperty("Tag").SetValue(toast, "bootstrap", null);
            toastType.GetProperty("Group").SetValue(toast, "probe", null);
            toastType.GetProperty("SuppressPopup").SetValue(toast, true, null);
            toastType.GetProperty("ExpirationTime").SetValue(toast, DateTimeOffset.Now.AddSeconds(15), null);
            return toast;
        }

        private static void ClearProbeHistory(Type manager, string app)
        {
            object history = manager.GetProperty("History").GetValue(null, null);
            Type historyType = Type.GetType("Windows.UI.Notifications.ToastNotificationHistory, Windows.UI, ContentType=WindowsRuntime", true);
            historyType.GetMethod("Clear", new Type[] { typeof(string) }).Invoke(history, new object[] { app });
        }

        private static void RunShellProbe()
        {
            Guid clsid = Guid.NewGuid();
            string app = "AppShelf.ToastProbe." + clsid.ToString("N");
            string appKey = @"Software\Classes\AppUserModelId\" + app;
            string comKey = @"Software\Classes\CLSID\" + clsid.ToString("B");
            bool ownsApp = false, ownsCom = false;
            bool attemptedDelivery = false;
            uint cookie = 0;
            IntPtr factoryPointer = IntPtr.Zero;
            Type manager = Type.GetType("Windows.UI.Notifications.ToastNotificationManager, Windows.UI, ContentType=WindowsRuntime", true);
            Callback callback = new Callback(app);
            Factory factory = new Factory(callback);
            Console.WriteLine("Temporary keys (HKCU):\n" + appKey + "\n" + comKey);
            string stage = "check temporary key collisions";
            try
            {
                using (RegistryKey old = Registry.CurrentUser.OpenSubKey(appKey)) Check(old == null, "AUMID collision");
                using (RegistryKey old = Registry.CurrentUser.OpenSubKey(comKey)) Check(old == null, "CLSID collision");
                stage = "create temporary CLSID registration";
                Console.WriteLine("STEP " + stage);
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(comKey))
                {
                    ownsCom = true;
                    using (RegistryKey local = key.CreateSubKey("LocalServer32"))
                    {
                        // Running-process experiment only. If COM attempts cold start, exit harmlessly.
                        string exe = Process.GetCurrentProcess().MainModule.FileName;
                        local.SetValue(null, "\"" + exe + "\" -NoProfile -NonInteractive -Command \"exit 2\"", RegistryValueKind.String);
                    }
                }
                stage = "obtain COM class factory pointer";
                Console.WriteLine("STEP " + stage);
                factoryPointer = Marshal.GetComInterfaceForObject(factory, typeof(IClassFactory));
                stage = "CoRegisterClassObject";
                Console.WriteLine("STEP " + stage);
                Marshal.ThrowExceptionForHR(CoRegisterClassObject(ref clsid, factoryPointer, 4, 1, out cookie));
                stage = "register temporary AUMID";
                Console.WriteLine("STEP " + stage);
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(appKey))
                {
                    ownsApp = true;
                    key.SetValue("DisplayName", "AppShelf isolated toast probe");
                    key.SetValue("CustomActivator", clsid.ToString("B"));
                }
                stage = "CreateToastNotifier";
                Console.WriteLine("STEP " + stage);
                object notifier = manager.GetMethod("CreateToastNotifier", new Type[] { typeof(string) }).Invoke(null, new object[] { app });
                stage = "load WinRT toast types";
                Type notifierType = Type.GetType("Windows.UI.Notifications.ToastNotifier, Windows.UI, ContentType=WindowsRuntime", true);
                Type xmlType = Type.GetType("Windows.Data.Xml.Dom.XmlDocument, Windows.Data, ContentType=WindowsRuntime", true);
                Type toastType = Type.GetType("Windows.UI.Notifications.ToastNotification, Windows.UI, ContentType=WindowsRuntime", true);
                // A fresh unpackaged identity must send its first toast before Setting is available.
                // Only this unique probe identity is affected; Windows still enforces notification settings.
                stage = "construct silent suppressed bootstrap toast";
                Console.WriteLine("STEP " + stage);
                object bootstrap = CreateBootstrapToast(xmlType, toastType);
                stage = "Show bootstrap toast";
                Console.WriteLine("STEP " + stage);
                attemptedDelivery = true;
                notifierType.GetMethod("Show", new Type[] { toastType }).Invoke(notifier, new object[] { bootstrap });
                GC.KeepAlive(bootstrap);
                stage = "remove bootstrap notification";
                Console.WriteLine("STEP " + stage);
                ClearProbeHistory(manager, app);
                stage = "read notification setting after bootstrap";
                Console.WriteLine("STEP " + stage);
                string setting = notifierType.GetProperty("Setting").GetValue(notifier, null).ToString();
                Console.WriteLine("Notification setting: " + setting);
                Check(setting == "Enabled", "Notifications disabled: " + setting);
                foreach (string id in new string[] { "A", "B" })
                {
                    stage = "construct toast " + id;
                    Console.WriteLine("STEP " + stage);
                    object xml = Activator.CreateInstance(xmlType);
                    string payload = "<toast launch=\"probe:" + id + "\"><visual><binding template=\"ToastGeneric\"><text>AppShelf probe " + id + "</text><text>Click B first, then A in Notification Center.</text></binding></visual><audio silent=\"true\"/></toast>";
                    xmlType.GetMethod("LoadXml", new Type[] { typeof(string) }).Invoke(xml, new object[] { payload });
                    object toast = toastType.GetConstructor(new Type[] { xmlType }).Invoke(new object[] { xml });
                    toastType.GetProperty("Tag").SetValue(toast, id, null);
                    toastType.GetProperty("Group").SetValue(toast, "probe", null);
                    stage = "Show toast " + id;
                    Console.WriteLine("STEP " + stage);
                    notifierType.GetMethod("Show", new Type[] { toastType }).Invoke(notifier, new object[] { toast });
                    Console.WriteLine("Show returned: " + id);
                    GC.KeepAlive(toast);
                }
                stage = "wait for real callbacks";
                Console.WriteLine("Click B, then A. Waiting up to 120 seconds.");
                Stopwatch timer = Stopwatch.StartNew();
                while (callback.Snapshot().Length < 2 && timer.ElapsedMilliseconds < 120000) Thread.Sleep(100);
                string[] order = callback.Snapshot();
                Console.WriteLine("Received: " + string.Join(", ", order));
                Check(order.Length == 2 && order[0] == "probe:B" && order[1] == "probe:A", "Real callback missing or wrong order");
            }
            catch (Exception e)
            {
                // Log the original failure before cleanup can throw another exception.
                PrintFailure(stage, e);
                throw;
            }
            finally
            {
                try
                {
                    if (attemptedDelivery)
                    {
                        ClearProbeHistory(manager, app);
                    }
                }
                finally
                {
                    try
                    {
                        if (cookie != 0) Marshal.ThrowExceptionForHR(CoRevokeClassObject(cookie));
                    }
                    finally
                    {
                        if (factoryPointer != IntPtr.Zero) Marshal.Release(factoryPointer);
                        try { DeleteOwnKey(appKey, ownsApp); }
                        finally { DeleteOwnKey(comKey, ownsCom); }
                        GC.KeepAlive(factory);
                    }
                }
            }
            Console.WriteLine("PASS real shell callback, reverse order, temporary registration removed");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        public static void TestCallback()
        {
            string app = "AppShelf.Probe." + Guid.NewGuid().ToString("N");
            Callback callback = new Callback(app);
            IntPtr unknown = Marshal.GetIUnknownForObject(callback);
            IntPtr iface = IntPtr.Zero;
            try
            {
                Guid iid = typeof(INotificationActivationCallback).GUID;
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref iid, out iface));
                Check(iface != IntPtr.Zero, "Missing COM interface");
                IntPtr vtable = Marshal.ReadIntPtr(iface);
                IntPtr entry = Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size);
                NativeActivate activate = (NativeActivate)Marshal.GetDelegateForFunctionPointer(entry, typeof(NativeActivate));
                int invalid = unchecked((int)0x80070057);
                Check(activate(iface, "foreign", "probe:A", IntPtr.Zero, 0) == invalid, "Foreign identity accepted");
                Check(activate(iface, app, null, IntPtr.Zero, 0) == invalid, "Missing payload accepted");
                Check(activate(iface, app, "probe:unknown", IntPtr.Zero, 0) == invalid, "Unknown payload accepted");
                Check(activate(iface, app, "probe:B", IntPtr.Zero, 0) == 0, "B failed");
                Check(activate(iface, app, "probe:B", IntPtr.Zero, 0) == 1, "Duplicate accepted");
                Check(activate(iface, app, "probe:A", IntPtr.Zero, 0) == 0, "A failed");
                string[] order = callback.Snapshot();
                Check(order.Length == 2 && order[0] == "probe:B" && order[1] == "probe:A", "Wrong callback order");
            }
            finally
            {
                if (iface != IntPtr.Zero) Marshal.Release(iface);
                Marshal.Release(unknown);
                GC.KeepAlive(callback);
            }
        }

        public static void TestWinRt()
        {
            Type xmlType = Type.GetType("Windows.Data.Xml.Dom.XmlDocument, Windows.Data, ContentType=WindowsRuntime", true);
            Type toastType = Type.GetType("Windows.UI.Notifications.ToastNotification, Windows.UI, ContentType=WindowsRuntime", true);
            object bootstrap = CreateBootstrapToast(xmlType, toastType);
            Check((bool)toastType.GetProperty("SuppressPopup").GetValue(bootstrap, null), "Bootstrap popup not suppressed");
            Check((string)toastType.GetProperty("Tag").GetValue(bootstrap, null) == "bootstrap" &&
                (string)toastType.GetProperty("Group").GetValue(bootstrap, null) == "probe", "Wrong bootstrap identity");
            object expiry = toastType.GetProperty("ExpirationTime").GetValue(bootstrap, null);
            Check(expiry is DateTimeOffset && (DateTimeOffset)expiry > DateTimeOffset.Now &&
                (DateTimeOffset)expiry <= DateTimeOffset.Now.AddSeconds(16), "Bootstrap expiry not bounded");
            GC.KeepAlive(bootstrap);
            foreach (string id in new string[] { "A", "B" })
            {
                string expected = "probe:" + id;
                object xml = Activator.CreateInstance(xmlType);
                string payload = "<toast launch=\"" + expected + "\"><visual><binding template=\"ToastGeneric\"><text>AppShelf isolated probe</text></binding></visual><audio silent=\"true\"/></toast>";
                xmlType.GetMethod("LoadXml", new Type[] { typeof(string) }).Invoke(xml, new object[] { payload });
                object toast = toastType.GetConstructor(new Type[] { xmlType }).Invoke(new object[] { xml });
                toastType.GetProperty("Tag").SetValue(toast, id, null);
                Check((string)toastType.GetProperty("Tag").GetValue(toast, null) == id, "Wrong WinRT tag");
                object content = toastType.GetProperty("Content").GetValue(toast, null);
                string result = (string)xmlType.GetMethod("GetXml", Type.EmptyTypes).Invoke(content, null);
                XmlDocument parsed = new XmlDocument();
                parsed.XmlResolver = null;
                parsed.LoadXml(result);
                Check(parsed.DocumentElement.GetAttribute("launch") == expected, "Wrong WinRT launch payload");
                GC.KeepAlive(toast);
            }
        }
    }
}
'@ -ReferencedAssemblies @('System.dll','System.Core.dll','System.Xml.dll')
[AppShelfNativeToastProbe.Probe]::TestCallback()
Write-Host 'PASS managed COM callback through IUnknown and native vtable (not shell activation)'
[AppShelfNativeToastProbe.Probe]::TestWinRt()
Write-Host 'PASS .NET Framework WinRT toast creation and separate launch payloads (not delivery)'
[AppShelfNativeToastProbe.Probe]::TestFactory()
Write-Host 'PASS managed class factory and callback, no persistent registration'
[AppShelfNativeToastProbe.Probe]::TestDiagnostics()
Write-Host 'PASS nested exception and HRESULT diagnostics'
if ($Interactive) { [AppShelfNativeToastProbe.Probe]::RunInteractive() }
