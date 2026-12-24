// Windows idle prevention and read-only legacy network settings validation.
using System;
using System.Drawing;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Runtime.InteropServices;

namespace AppShelf
{
    // A user-selected keep-awake feature, not a policy override. Native input
    // is allowed only for an active, unlocked default interactive desktop.
    internal static class RdpKeepAwake
    {
        internal const int DefaultKey = 15;
        internal const int DefaultSeconds = 50;
        internal static readonly int[] AllowedSeconds = { 15, 30, 50, 60, 120, 300, 600 };
        private const int WtsConnectState = 8, WtsClientProtocolType = 16;
        private const int WtsCurrentSession = -1;
        private const int WtsActive = 0;
        private const ushort LocalProtocol = 0, RdpProtocol = 2;
        private const uint DesktopReadObjects = 1, KeyEventFKeyUp = 2;
        private const int UoiName = 2;

        internal static string NormalizeScope(string scope)
        {
            // Old profiles have only rdpKeepAwake. Never expand their scope.
            return scope == "local" || scope == "both" ? scope : "rdp";
        }

        internal static int NormalizeKey(int key)
        {
            return key >= 13 && key <= 24 ? key : DefaultKey;
        }

        internal static int NormalizeSeconds(int seconds)
        {
            return Array.IndexOf(AllowedSeconds, seconds) >= 0 ? seconds : DefaultSeconds;
        }

        internal static bool ScopeAllows(string scope, bool remote)
        {
            scope = NormalizeScope(scope);
            return scope == "both" || (remote ? scope == "rdp" : scope == "local");
        }

        // Pure and injectable so tests never send system-wide input. Reset on
        // configuration changes, and throttle attempts even if Windows ignores
        // the synthetic key and GetLastInputInfo does not advance.
        internal sealed class Gate
        {
            private uint lastAttempt;
            internal Gate(uint now) { Reset(now); }
            internal void Reset(uint now) { lastAttempt = now; }

            internal bool TryPulse(bool enabled, string scope, int key, int seconds,
                bool remote, bool permitted, uint lastInput, uint now, Action<byte> send)
            {
                uint interval = (uint)(NormalizeSeconds(seconds) * 1000);
                if (!enabled || !permitted || !ScopeAllows(scope, remote) || send == null ||
                    unchecked(now - lastInput) < interval || unchecked(now - lastAttempt) < interval)
                    return false;
                lastAttempt = now;
                send((byte)(0x70 + NormalizeKey(key) - 1));
                return true;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint CbSize, DwTime;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLastInputInfo(ref LastInputInfo input);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint desiredAccess);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index,
            System.Text.StringBuilder info, uint length, out uint needed);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte virtualKey, byte scan, uint flags, UIntPtr extra);
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass,
            out IntPtr buffer, out uint bytes);
        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr buffer);

        private static bool TryReadSessionValue(int infoClass, int length, out int value)
        {
            value = 0;
            IntPtr buffer = IntPtr.Zero;
            uint bytes;
            try
            {
                if (!WTSQuerySessionInformation(IntPtr.Zero, WtsCurrentSession, infoClass, out buffer, out bytes)
                    || buffer == IntPtr.Zero || bytes < length) return false;
                value = length == 2 ? (ushort)Marshal.ReadInt16(buffer) : Marshal.ReadInt32(buffer);
                return true;
            }
            finally { if (buffer != IntPtr.Zero) WTSFreeMemory(buffer); }
        }

        internal static bool TryGetSession(out bool remote)
        {
            remote = false;
            int state, protocol;
            if (!Environment.UserInteractive ||
                !TryReadSessionValue(WtsConnectState, 4, out state) || state != WtsActive ||
                !TryReadSessionValue(WtsClientProtocolType, 2, out protocol) ||
                (protocol != LocalProtocol && protocol != RdpProtocol)) return false;
            remote = protocol == RdpProtocol;
            return true;
        }

        private static bool IsDefaultInputDesktop()
        {
            IntPtr desktop = OpenInputDesktop(0, false, DesktopReadObjects);
            if (desktop == IntPtr.Zero) return false;
            try
            {
                System.Text.StringBuilder name = new System.Text.StringBuilder(128);
                uint needed;
                return GetUserObjectInformation(desktop, UoiName, name, (uint)(name.Capacity * 2), out needed)
                    && String.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(desktop); }
        }

        private static bool PositivePolicyValue(string path, string name)
        {
            object value = Microsoft.Win32.Registry.GetValue(path, name, null);
            if (value == null) return false;
            long numeric;
            return !Int64.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out numeric)
                || numeric > 0;
        }

        private static bool HasEnforcedIdlePolicy(bool remote)
        {
            // Do not use generated input to defeat an administrator's
            // explicit inactivity lock/disconnect settings. Read only.
            const string machine = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
            const string rdpMachine = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
            const string rdpUser = @"HKEY_CURRENT_USER\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
            const string saver = @"HKEY_CURRENT_USER\SOFTWARE\Policies\Microsoft\Windows\Control Panel\Desktop";
            return PositivePolicyValue(machine, "InactivityTimeoutSecs") ||
                (remote && (PositivePolicyValue(rdpMachine, "MaxIdleTime") || PositivePolicyValue(rdpUser, "MaxIdleTime"))) ||
                (PositivePolicyValue(saver, "ScreenSaveActive") &&
                 PositivePolicyValue(saver, "ScreenSaverIsSecure") &&
                 PositivePolicyValue(saver, "ScreenSaveTimeOut"));
        }

        internal static bool IsEligibleDesktop(bool remote)
        {
            return !HasEnforcedIdlePolicy(remote) && IsDefaultInputDesktop();
        }

        private static bool CanSendKey(bool remote, int key)
        {
            bool currentRemote;
            if (!TryGetSession(out currentRemote) || currentRemote != remote ||
                !IsEligibleDesktop(remote) || GetForegroundWindow() == IntPtr.Zero)
                return false;
            int virtualKey = 0x70 + NormalizeKey(key) - 1;
            foreach (int held in new int[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, virtualKey })
                if ((GetAsyncKeyState(held) & 0x8000) != 0) return false;
            return true;
        }

        internal static void KeepSessionActiveIfIdle(AppConfig config, Gate gate)
        {
            if (!config.RdpKeepAwake || gate == null) return;
            LastInputInfo input = new LastInputInfo();
            input.CbSize = (uint)Marshal.SizeOf(typeof(LastInputInfo));
            if (!GetLastInputInfo(ref input)) return;
            uint now = unchecked((uint)Environment.TickCount);
            if (unchecked(now - input.DwTime) < (uint)(NormalizeSeconds(config.AntiIdleSeconds) * 1000)) return;
            bool remote;
            if (!TryGetSession(out remote) || !ScopeAllows(config.AntiIdleScope, remote) ||
                !CanSendKey(remote, config.AntiIdleKey)) return;
            gate.TryPulse(true, config.AntiIdleScope, config.AntiIdleKey, config.AntiIdleSeconds,
                remote, true, input.DwTime, now, delegate(byte virtualKey)
                {
                    // Recheck immediately before touching input; no focus
                    // changes, keyboard shortcuts or system settings edits.
                    if (!CanSendKey(remote, config.AntiIdleKey)) return;
                    if (!GetLastInputInfo(ref input) || unchecked((uint)Environment.TickCount - input.DwTime) <
                        (uint)(NormalizeSeconds(config.AntiIdleSeconds) * 1000)) return;
                    keybd_event(virtualKey, 0, 0, UIntPtr.Zero);
                    keybd_event(virtualKey, 0, KeyEventFKeyUp, UIntPtr.Zero);
                });
        }
    }
    // Pure validation for the one-time transfer of historical apps.json fields.
    internal static class LegacyNetworkTargets
    {
        internal sealed class Target
        {
            public string Mode;
            public string Value;
            public string Host;
            public int Port;
            public string Error;
        }

        public static string DefaultHost(int index)
        {
            return index == 1 ? "1.1.1.1" : "ya.ru";
        }

        internal static bool TryParse(string mode, string value, int index,
            out Target target, out string error)
        {
            target = null;
            error = null;
            if (index != 1 && index != 2)
            {
                error = UiLanguage.T("Недопустимый номер проверки.", "Invalid check number.");
                return false;
            }
            mode = String.IsNullOrWhiteSpace(mode) ? "default" : mode.Trim().ToLowerInvariant();
            value = (value ?? "").Trim();
            if (mode == "default")
            {
                target = new Target { Mode = "default", Value = DefaultHost(index),
                    Host = DefaultHost(index), Port = 443 };
                return true;
            }
            if (mode != "icmp" && mode != "https" && mode != "tcp")
            {
                error = UiLanguage.T("Неизвестный тип проверки.", "Unknown check type.");
                return false;
            }
            if (value.Length == 0 || value.Length > 512 ||
                value.IndexOfAny(new char[] { '\r', '\n', '\t', ' ' }) >= 0)
            {
                error = UiLanguage.T("Укажи один адрес без пробелов (не более 512 символов).", "Enter one address without spaces (up to 512 characters).");
                return false;
            }
            string host = value;
            int port = 443;
            if (mode == "https")
            {
                Uri uri;
                if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                    uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 ||
                    uri.Fragment.Length != 0 ||
                    uri.Host.Length == 0 || Uri.CheckHostName(uri.Host) == UriHostNameType.Unknown)
                {
                    error = UiLanguage.T("Для HTTPS укажи полный адрес https://site.example/path без логина и фрагмента.", "For HTTPS, enter a full address such as https://site.example/path without credentials or a fragment.");
                    return false;
                }
                host = uri.Host;
                port = uri.Port;
            }
            else if (mode == "tcp")
            {
                // Support host:port, IPv4:port and [IPv6]:port; never guess the port.
                int separator = value.LastIndexOf(':');
                if (separator <= 0 || separator == value.Length - 1 ||
                    !Int32.TryParse(value.Substring(separator + 1), out port) ||
                    port < 1 || port > 65535)
                {
                    error = UiLanguage.T("Для TCP укажи host:port, например server.company.local:443.", "For TCP, enter host:port, e.g. server.company.local:443.");
                    return false;
                }
                host = value.Substring(0, separator);
                if (host.StartsWith("[", StringComparison.Ordinal) &&
                    host.EndsWith("]", StringComparison.Ordinal))
                    host = host.Substring(1, host.Length - 2);
            }
            if (mode != "https" &&
                (host.Length == 0 || host.IndexOfAny(new char[] {
                    '/', '\\', '@', '?', '#', '%', '[', ']', ' ' }) >= 0 ||
                 Uri.CheckHostName(host) == UriHostNameType.Unknown))
            {
                error = UiLanguage.T("Некорректный адрес узла. Укажи домен или IP без протокола.", "Invalid host address. Enter a domain or IP without a protocol.");
                return false;
            }
            target = new Target { Mode = mode, Value = value, Host = host, Port = port };
            return true;
        }

        internal static Target Resolve(AppConfig config, int index)
        {
            string mode = index == 1 ? config.NetworkCheck1Mode : config.NetworkCheck2Mode;
            string value = index == 1 ? config.NetworkCheck1Target : config.NetworkCheck2Target;
            Target target; string error;
            if (TryParse(mode, value, index, out target, out error)) return target;
            return new Target { Mode = mode, Value = value, Error = error };
        }

        internal static string Label(Target target, int index)
        {
            return target.Mode == "default" ? DefaultHost(index) : target.Value ?? (UiLanguage.T("Проверка ", "Check ") + index);
        }

    }

    // Window selection belongs to this machine, not the portable app/reminder data.
    // Version 2 stores one current mode; version 1 stored independent visibility flags.
    [DataContract]
    internal sealed class ShelfDisplayPreferences
    {
        internal const string MainMode = "main";
        internal const string CompactMode = "compact";
        internal const string MiniMode = "mini";
        internal const int CurrentVersion = 2;

        [DataMember(Name = "version", IsRequired = true)] internal int Version = CurrentVersion;
        [DataMember(Name = "mode", EmitDefaultValue = false)] internal string Mode = MainMode;
        [DataMember(Name = "hidden", EmitDefaultValue = false)] internal bool Hidden;
        // Legacy version 1 fields are read only for migration and are not written back.
        [DataMember(Name = "mini", EmitDefaultValue = false)] internal bool LegacyMini;
        [DataMember(Name = "desktop", EmitDefaultValue = false)] internal bool LegacyDesktop;
        private bool mayWrite = true;
        private bool migrated;

        internal bool Migrated { get { return migrated; } }

        private static string FileName
        { get { return Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json"); } }

        internal static bool IsValidMode(string mode)
        {
            return mode == MainMode || mode == CompactMode || mode == MiniMode;
        }

        internal static string NormalizeMode(string mode)
        {
            return IsValidMode(mode) ? mode : MainMode;
        }

        private void MigrateVersion1()
        {
            // Old main window was visible when neither mini nor hidden was set.
            // The former separate widget could also be open independently, so older
            // profiles can contain more than one visible view.
            bool mainVisible = !LegacyMini && !Hidden;
            bool miniVisible = LegacyMini && !Hidden;
            bool desktopVisible = LegacyDesktop;
            if (desktopVisible && mainVisible)
            {
                // Explicit migration rule: main + desktop opens the main mode first.
                Mode = MainMode;
                Hidden = false;
            }
            else if (desktopVisible && miniVisible)
            {
                // The last selected primary view was the Mini mode; the former
                // separate window becomes an inactive Compact-mode preference.
                Mode = MiniMode;
                Hidden = false;
            }
            else if (desktopVisible)
            {
                // Only the former separate widget was visible.
                Mode = CompactMode;
                Hidden = false;
            }
            else if (miniVisible)
            {
                Mode = MiniMode;
                Hidden = false;
            }
            else if (mainVisible)
            {
                Mode = MainMode;
                Hidden = false;
            }
            else
            {
                // Everything was hidden in the tray; remember that state and mode.
                Mode = LegacyMini ? MiniMode : MainMode;
                Hidden = true;
            }
            LegacyMini = false;
            LegacyDesktop = false;
            Version = CurrentVersion;
            migrated = true;
        }

        internal static ShelfDisplayPreferences Read()
        {
            try
            {
                if (!File.Exists(FileName)) return new ShelfDisplayPreferences();
                using (var input = new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (input.Length > 4096) throw new InvalidDataException();
                    var value = (ShelfDisplayPreferences)new DataContractJsonSerializer(typeof(ShelfDisplayPreferences)).ReadObject(input);
                    if (value == null) throw new InvalidDataException();
                    if (value.Version == 1) value.MigrateVersion1();
                    else if (value.Version != CurrentVersion) throw new InvalidDataException();
                    else
                    {
                        // Be tolerant of compact files that omit the default mode.
                        if (String.IsNullOrEmpty(value.Mode)) value.Mode = MainMode;
                        if (!IsValidMode(value.Mode)) throw new InvalidDataException();
                        value.LegacyMini = false;
                        value.LegacyDesktop = false;
                    }
                    value.Mode = NormalizeMode(value.Mode);
                    value.mayWrite = true;
                    return value;
                }
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                // Don't replace a damaged/newer preference with our defaults.
                return new ShelfDisplayPreferences { mayWrite = false };
            }
        }

        internal void Save()
        {
            if (!mayWrite) return;
            string file = FileName;
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    new DataContractJsonSerializer(typeof(ShelfDisplayPreferences)).WriteObject(output, this);
                    output.Flush(true);
                }
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
                migrated = false;
            }
            catch (Exception error) { ConfigStore.Log(error); }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception error) { ConfigStore.Log(error); }
            }
        }
    }

    // Coordinates go from Win32 monitor bounds straight to the same HWND, not
    // through the primary display or through another monitor's WPF DIP scale.
    internal static class ShelfDisplayNative
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PixelRect
        {
            public int Left, Top, Right, Bottom;
            internal Rectangle Value { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public uint Size;
            public PixelRect Monitor, Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out PixelRect rect);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        internal static IntPtr MonitorFor(IntPtr window) { return MonitorFromWindow(window, 2); }

        internal static bool GetBounds(IntPtr monitor, out Rectangle screen, out Rectangle work)
        {
            var data = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
            bool ok = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref data);
            screen = ok ? data.Monitor.Value : Rectangle.Empty;
            work = ok ? data.Work.Value : Rectangle.Empty;
            return ok && !screen.IsEmpty && !work.IsEmpty;
        }

        internal static Rectangle WindowBounds(IntPtr window)
        {
            PixelRect rect;
            return GetWindowRect(window, out rect) ? rect.Value : Rectangle.Empty;
        }

        internal static bool Place(IntPtr window, Rectangle bounds)
        {
            const uint flags = 0x0004 | 0x0010 | 0x0020 | 0x0200; // NOZORDER, NOACTIVATE, FRAMECHANGED, NOOWNERZORDER
            return SetWindowPos(window, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
        }

        internal static Rectangle RestoreBounds(Rectangle previous, Rectangle work, bool sameDisplay)
        {
            Rectangle visible = Rectangle.Intersect(previous, work);
            if (sameDisplay && visible.Width >= 100 && visible.Height >= 75) return previous;
            int width = Math.Min(Math.Max(1, previous.Width), work.Width);
            int height = Math.Min(Math.Max(1, previous.Height), work.Height);
            return new Rectangle(work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2, width, height);
        }

        // ITaskbarList2 is optional (headless/non-Explorer sessions still get a
        // correctly sized window). Never hide/move the system taskbar globally.
        [ComImport, Guid("602D4995-B13A-429B-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList2
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr window);
            [PreserveSig] int DeleteTab(IntPtr window);
            [PreserveSig] int ActivateTab(IntPtr window);
            [PreserveSig] int SetActiveAlt(IntPtr window);
            [PreserveSig] int MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        }

        internal static void MarkFullscreen(IntPtr window, bool fullscreen)
        {
            if (window == IntPtr.Zero) return;
            object instance = null;
            try
            {
                Type cls = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
                instance = Activator.CreateInstance(cls);
                var taskbar = (ITaskbarList2)instance;
                if (taskbar.HrInit() >= 0) taskbar.MarkFullscreenWindow(window, fullscreen);
            }
            catch (Exception) { /* The shell can still recognise an ordinary borderless window. */ }
            finally { if (instance != null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance); }
        }
    }
}
