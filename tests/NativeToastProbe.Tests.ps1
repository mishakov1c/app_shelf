# Windows PowerShell 5.1 / .NET Framework. No shell notifications, registry or shortcuts.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Xml;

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

    public static class Probe
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int NativeActivate(IntPtr self,
            [MarshalAs(UnmanagedType.LPWStr)] string app,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, IntPtr input, uint count);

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
