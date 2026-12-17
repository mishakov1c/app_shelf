// Independent diagnostic reference, not application code and never a visual pass.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static partial class FloatingBackdropCapture
{
    private static string RecordNative(string folder, bool light)
    {
        string name = "backdrop-native-" + (light ? "light" : "dark");
        Rectangle work = Screen.PrimaryScreen.WorkingArea;
        const int width = 280, height = 350;
        if (work.Width < width + 32 || work.Height < height + 32)
            return name + ": BLOCKED no space for isolated native control";
        var bounds = new Rectangle(work.Left + (work.Width - width) / 2,
            work.Top + (work.Height - height) / 2, width, height);
        int pid;
        using (var process = Process.GetCurrentProcess()) pid = process.Id;
        using (var native = new NativeBackdropWindow(bounds))
        {
            IntPtr hwnd = native.Handle;
            if (!native.ShowAndActivate()) return name + ": BLOCKED no foreground native HWND";
            if (Bounds(hwnd) != bounds || !native.HasFullClient(bounds))
                return name + ": BLOCKED native client does not match its requested bounds";

            Rectangle area = Rectangle.Inflate(bounds, 16, 16);
            using (var board = new Fixture { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual, Bounds = area })
            {
                board.Show();
                if (!SetWindowPos(board.Handle, hwnd, area.X, area.Y, area.Width, area.Height, 0x10))
                    return name + ": BLOCKED cannot position native synthetic backdrop";
                board.Refresh(); Application.DoEvents();
                if (!Isolated(hwnd, board.Handle, area, pid) || !TryForeground(hwnd))
                    return name + ": BLOCKED native isolation or foreground";
                if (!native.ApplyMaterial(1, light))
                    return name + ": BLOCKED cannot configure native solid baseline";
                string solid = TakePicture(folder, name + "-solid", hwnd, board.Handle, area, pid, 1, hwnd);
                if (!solid.StartsWith(name + "-solid: CAPTURED", StringComparison.Ordinal)) return solid;
                if (!native.ApplyMaterial(3, light))
                    return solid + Environment.NewLine + name + ": BLOCKED DWM refused native transient backdrop";
                string first = TakePicture(folder, name + "-requested-a", hwnd, board.Handle, area, pid, 3, hwnd);
                board.SwapSides = true;
                board.Refresh(); Application.DoEvents();
                string second = TakePicture(folder, name + "-requested-b", hwnd, board.Handle, area, pid, 3, hwnd);
                board.SwapSides = false;
                board.Refresh(); Application.DoEvents();
                string repeat = TakePicture(folder, name + "-requested-a-repeat", hwnd, board.Handle, area, pid, 3, hwnd);
                return String.Join(Environment.NewLine, solid, first, second, repeat);
            }
        }
    }

    // A plain Win32 window: no WPF/HwndSource, layered style, XAML background, or tint brush.
    // The stock black class brush exposes the extended frame (zero-alpha underlying pixels):
    // https://learn.microsoft.com/en-us/windows/win32/dwm/customframe#extending-the-client-frame
    private sealed class NativeBackdropWindow : IDisposable
    {
        private const int WsOverlappedWindow = 0x00CF0000, SwShowNormal = 1;
        private const uint SwpFrameChanged = 0x20, SwpNoActivate = 0x10, SwpNoZOrder = 0x04,
            SwpNoMove = 0x02, SwpNoSize = 0x01, WmNcCalcSize = 0x0083;
        private const int BlackBrush = 4, ImmersiveDarkMode = 20, CornerPreference = 33, SystemBackdropType = 38;
        private static readonly NativeWndProc WindowProcedure = ProcessWindowMessage;
        private readonly string className = "AppShelf.Test.NativeBackdrop." + Guid.NewGuid().ToString("N");
        private readonly IntPtr module;
        private readonly bool registered;

        internal IntPtr Handle { get; private set; }

        internal NativeBackdropWindow(Rectangle bounds)
        {
            module = GetModuleHandleW(null);
            IntPtr background = GetStockObject(BlackBrush);
            if (module == IntPtr.Zero || background == IntPtr.Zero) return;
            var windowClass = new NativeWindowClass
            {
                Instance = module, Background = background, ClassName = className,
                Procedure = Marshal.GetFunctionPointerForDelegate(WindowProcedure)
            };
            registered = RegisterClassW(ref windowClass) != 0;
            if (registered)
                Handle = CreateWindowExW(0, className, "Native backdrop fixture", WsOverlappedWindow,
                    bounds.Left, bounds.Top, bounds.Width, bounds.Height, IntPtr.Zero, IntPtr.Zero,
                    module, IntPtr.Zero);
        }

        internal bool ShowAndActivate()
        {
            if (Handle == IntPtr.Zero ||
                !SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpFrameChanged | SwpNoActivate | SwpNoZOrder | SwpNoMove | SwpNoSize)) return false;
            ShowWindow(Handle, SwShowNormal);
            return TryForeground(Handle);
        }

        internal bool HasFullClient(Rectangle bounds)
        {
            var origin = new NativePoint();
            NativeRect client;
            return GetClientRect(Handle, out client) && ClientToScreen(Handle, ref origin) &&
                origin.X == bounds.Left && origin.Y == bounds.Top &&
                client.Right - client.Left == bounds.Width && client.Bottom - client.Top == bounds.Height;
        }

        internal bool ApplyMaterial(int kind, bool light)
        {
            // Call after the window is verified foreground, as in the documented frame extension pattern.
            if (GetForegroundWindow() != Handle) return false;
            int square = 1, dark = light ? 0 : 1;
            if (DwmSetWindowAttribute(Handle, CornerPreference, ref square, sizeof(int)) < 0 ||
                DwmSetWindowAttribute(Handle, ImmersiveDarkMode, ref dark, sizeof(int)) < 0 ||
                DwmSetWindowAttribute(Handle, SystemBackdropType, ref kind, sizeof(int)) < 0) return false;
            int margin = kind == 3 ? -1 : 0;
            var margins = new NativeMargins { Left = margin, Right = margin, Top = margin, Bottom = margin };
            if (DwmExtendFrameIntoClientArea(Handle, ref margins) < 0 ||
                !InvalidateRect(Handle, IntPtr.Zero, true)) return false;
            UpdateWindow(Handle);
            return true;
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) { DestroyWindow(Handle); Handle = IntPtr.Zero; }
            if (registered) UnregisterClassW(className, module);
        }

        private static IntPtr ProcessWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
        {
            // By returning 0 on WM_NCCALCSIZE with wParam=TRUE, the full HWND area is client.
            if (message == WmNcCalcSize && wParam != IntPtr.Zero) return IntPtr.Zero;
            return DefWindowProcW(hwnd, message, wParam, lParam);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr NativeWndProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NativeWindowClass
        {
            public uint Style;
            public IntPtr Procedure;
            public int ClassExtra, WindowExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string MenuName, ClassName;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMargins { public int Left, Right, Top, Bottom; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr GetModuleHandleW(string module);
        [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern ushort RegisterClassW(ref NativeWindowClass windowClass);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool UnregisterClassW(string name, IntPtr module);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CreateWindowExW(int exStyle, string windowClass, string title, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr module, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
        [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr window, IntPtr rect, bool erase);
        [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr window);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attr,
            ref int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr window,
            ref NativeMargins margins);
    }
}
