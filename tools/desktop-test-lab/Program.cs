using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;

internal static class Probe
{
    private const int WM_CLIPBOARDUPDATE=0x031D, WM_HOTKEY=0x0312, HotkeyId=123;
    private const uint CF_UNICODETEXT=13, GMEM_MOVEABLE=2, VK_F24=0x87;
    private static readonly List<Result> Results=new();
    private static readonly string Token="AppShelf-Test-"+Guid.NewGuid().ToString("N")+"-Русский";
    private static string output="";
    private static int updates,hotkeys,clicks;
    private static Window window=null!;
    private static Button button=null!;
    private static HwndSource listener=null!;
    private static IntPtr hwnd;
    private static uint ownedSequence;
    private static bool registeredListener, registeredHotkey;
    private sealed record Result(string Id,string Status,string Detail);
    [STAThread]
    private static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows" || args.Length!=1)
        {
            Console.Error.WriteLine("This probe is restricted to ephemeral GitHub-hosted Windows runners.");
            return 2;
        }
        output=Path.GetFullPath(args[0]); Directory.CreateDirectory(output);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try { await Run(); }
            catch(Exception e){Add("unexpected","FAIL",e.GetType().Name);}
            finally{
                Cleanup();
                File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(new {
                    session=Process.GetCurrentProcess().SessionId,interactive=Environment.UserInteractive,
                    results=Results},new JsonSerializerOptions{WriteIndented=true}));
                app.Shutdown();
            }
        };
        app.Run();
        return Results.Exists(r=>r.Id=="unexpected" && r.Status=="FAIL")?1:0;
    }
    private static void Add(string id,string status,string detail)
    {
        Results.Add(new Result(id,status,detail)); Console.WriteLine($"{status} {id}: {detail}");
    }
    private static async Task<bool> Until(Func<bool> condition,int milliseconds=1500)
    {
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<milliseconds)
        {
            if(condition())return true;
            await Task.Delay(25);
        }
        return condition();
    }
    private static IntPtr Hook(IntPtr h,int m,IntPtr w,IntPtr l,ref bool handled)
    {
        if(m==WM_CLIPBOARDUPDATE)updates++;
        if(m==WM_HOTKEY && w.ToInt32()==HotkeyId){hotkeys++;handled=true;}
        return IntPtr.Zero;
    }
    private static async Task Run()
    {
        Add("session","INFO",$"SessionId={Process.GetCurrentProcess().SessionId}; UserInteractive={Environment.UserInteractive}");
        var panel=new Grid{Background=new SolidColorBrush(Color.FromRgb(19,45,75))};
        panel.RowDefinitions.Add(new RowDefinition{Height=new GridLength(100)});
        panel.RowDefinitions.Add(new RowDefinition());
        var marker=new Border{Background=new SolidColorBrush(Color.FromRgb(35,187,119))};
        panel.Children.Add(marker);
        button=new Button{Content="Synthetic test button",Width=220,Height=50};
        AutomationProperties.SetAutomationId(button,"DesktopLabProbeButton");
        button.Click+=(_,_)=>clicks++;
        Grid.SetRow(button,1);panel.Children.Add(button);
        window=new Window{Title="AppShelf desktop lab (synthetic)",Content=panel,Width=480,Height=260,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Topmost=true,ResizeMode=ResizeMode.NoResize,
            ShowInTaskbar=true};
        window.Show();window.Activate();hwnd=new WindowInteropHelper(window).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(Hook);
        await Task.Delay(350);
        Add("wpf_window",hwnd!=IntPtr.Zero&&IsWindowVisible(hwnd)?"PASS":"BLOCKED","Synthetic WPF window creation and visibility");
        try{
            listener=new HwndSource(new HwndSourceParameters("DesktopLab clipboard listener"){ParentWindow=new IntPtr(-3),WindowStyle=0,Width=0,Height=0});
            listener.AddHook(Hook);
            registeredListener=AddClipboardFormatListener(listener.Handle);
            Add("clipboard_listener",registeredListener?"PASS":"BLOCKED","Message-only window listener registration");
        }catch(Exception e){Add("clipboard_listener","BLOCKED",e.GetType().Name);}
        await TestClipboard();
        await TestUiAutomation();
        await TestHotkey();
        TestScreenshots(panel,marker);
    }
    private static async Task TestClipboard()
    {
        bool opened=false;
        int baseline=updates;
        try{
            for(int i=0;i<10&&!opened;i++){opened=OpenClipboard(hwnd);if(!opened)await Task.Delay(50);}
            if(!opened){Add("clipboard_roundtrip","BLOCKED","OpenClipboard failed");return;}
            if(!EmptyClipboard())throw new InvalidOperationException("EmptyClipboard failed");
            // Only generated test content is ever written or read. Never inspect previous clipboard content.
            Put(CF_UNICODETEXT,Encoding.Unicode.GetBytes(Token+"\0"));
            uint privacy=RegisterClipboardFormat("CanIncludeInClipboardHistory");
            uint ignore=RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            if(privacy==0||ignore==0)throw new InvalidOperationException("RegisterClipboardFormat failed");
            Put(privacy,BitConverter.GetBytes(0u));Put(ignore,new byte[]{1});
            CloseClipboard();opened=false;
            if(GetClipboardOwner()!=hwnd){Add("clipboard_roundtrip","BLOCKED","Ownership lost after writing synthetic content");return;}
            ownedSequence=GetClipboardSequenceNumber();
            bool got=registeredListener&&await Until(()=>updates>baseline);
            Add("clipboard_notification",got?"PASS":"BLOCKED","WM_CLIPBOARDUPDATE delivery");
            opened=OpenClipboard(hwnd);
            if(!opened){Add("clipboard_roundtrip","BLOCKED","Reopen failed");return;}
            if(GetClipboardOwner()!=hwnd||GetClipboardSequenceNumber()!=ownedSequence){
                Add("clipboard_roundtrip","BLOCKED","Ownership or sequence changed; refused to read");return;
            }
            byte[] expected=Encoding.Unicode.GetBytes(Token+"\0");
            byte[]? actual=ReadOwned(CF_UNICODETEXT,expected.Length);
            bool ok=actual!=null&&actual.AsSpan().SequenceEqual(expected);
            Add("clipboard_roundtrip",ok?"PASS":"FAIL","Unicode roundtrip with owned synthetic payload");
            var flag=ReadOwned(privacy,4);
            bool marked=flag!=null&&BitConverter.ToUInt32(flag,0)==0&&IsClipboardFormatAvailable(ignore);
            Add("clipboard_privacy_formats",marked?"PASS":"FAIL","Synthetic DWORD and exclusion marker; allocation bytes="+GlobalSize(GetClipboardData(privacy)).ToUInt64());
        }catch(Exception e){Add("clipboard_roundtrip","BLOCKED",e.GetType().Name);}
        finally{if(opened)CloseClipboard();}
    }
    private static void Put(uint format,byte[] data)
    {
        IntPtr h=GlobalAlloc(GMEM_MOVEABLE,(UIntPtr)data.Length);
        if(h==IntPtr.Zero)throw new InvalidOperationException();
        bool transferred=false;
        try{
            IntPtr p=GlobalLock(h);
            if(p==IntPtr.Zero)throw new InvalidOperationException();
            try{Marshal.Copy(data,0,p,data.Length);}finally{GlobalUnlock(h);}
            if(SetClipboardData(format,h)==IntPtr.Zero)throw new InvalidOperationException();
            transferred=true;
        }finally{if(!transferred)GlobalFree(h);}
    }
    private static byte[]? ReadOwned(uint format,int length)
    {
        if(GetClipboardOwner()!=hwnd||GetClipboardSequenceNumber()!=ownedSequence)return null;
        IntPtr h=GetClipboardData(format);
        if(h==IntPtr.Zero||GlobalSize(h).ToUInt64()<(ulong)length)return null;
        IntPtr p=GlobalLock(h);if(p==IntPtr.Zero)return null;
        try{var bytes=new byte[length];Marshal.Copy(p,bytes,0,length);return bytes;}finally{GlobalUnlock(h);}
    }
    private static async Task TestUiAutomation()
    {
        try{
            var work=Task.Run(()=>{
                var root=AutomationElement.FromHandle(hwnd);
                var control=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"DesktopLabProbeButton"));
                if(control==null)return false;
                if(!control.TryGetCurrentPattern(InvokePattern.Pattern,out object pattern))return false;
                ((InvokePattern)pattern).Invoke();return true;
            });
            if(await Task.WhenAny(work,Task.Delay(4000))!=work){Add("uia_invoke","BLOCKED","UIA timed out");return;}
            bool invoked=await work&&await Until(()=>clicks>0);
            Add("uia_invoke",invoked?"PASS":"BLOCKED","UI Automation invoked actual WPF button");
        }catch(Exception e){Add("uia_invoke","BLOCKED",e.GetType().Name);}
    }
    private static async Task TestHotkey()
    {
        try{
            registeredHotkey=RegisterHotKey(hwnd,HotkeyId,0x4000,VK_F24); // F24, MOD_NOREPEAT, ephemeral VM only
            Add("hotkey_register",registeredHotkey?"PASS":"BLOCKED","RegisterHotKey F24");
            if(!registeredHotkey)return;
            window.Activate();SetForegroundWindow(hwnd);
            if(!await Until(()=>GetForegroundWindow()==hwnd,500)){
                Add("hotkey_delivery","BLOCKED","Synthetic window could not become foreground; no keys sent");return;
            }
            // F24 is injected only while the synthetic window is foreground.
            keybd_event((byte)VK_F24,0,0,UIntPtr.Zero);
            keybd_event((byte)VK_F24,0,2,UIntPtr.Zero);
            bool received=await Until(()=>hotkeys>0);
            Add("hotkey_delivery",received?"PASS":"BLOCKED","Injected F24 produced WM_HOTKEY");
        }catch(Exception e){Add("hotkey_delivery","BLOCKED",e.GetType().Name);}
    }
    private static void TestScreenshots(Grid panel,Border marker)
    {
        try{
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth),(int)Math.Ceiling(panel.ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(output,"wpf-render.png"));encoder.Save(stream);
            Add("wpf_render","PASS","Offscreen rendering of synthetic WPF content");
        }catch(Exception e){Add("wpf_render","BLOCKED",e.GetType().Name);}
        try{
            Point a=marker.PointToScreen(new Point(0,0)),b=marker.PointToScreen(new Point(marker.ActualWidth,marker.ActualHeight));
            int width=Math.Max(1,(int)(b.X-a.X)),height=Math.Max(1,(int)(b.Y-a.Y));
            if(width>2000||height>1000||GetForegroundWindow()!=hwnd){Add("screen_capture","BLOCKED","Synthetic window is not foreground or bounds invalid");return;}
            using var image=new Drawing.Bitmap(width,height);
            using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen((int)a.X,(int)a.Y,0,0,new Drawing.Size(width,height));
            // Never save raw desktop images: validate every captured pixel matches our synthetic solid marker.
            int matches=0;
            for(int y=0;y<height;y++)for(int x=0;x<width;x++){
                var p=image.GetPixel(x,y);if(p.R==35&&p.G==187&&p.B==119)matches++;
            }
            bool visible=matches==width*height;
            if(visible)image.Save(Path.Combine(output,"screen-marker.png"),Drawing.Imaging.ImageFormat.Png);
            Add("screen_capture",visible?"PASS":"BLOCKED",$"Actual visible marker verified pixels {matches}/{width*height}; no unverified image saved");
        }catch(Exception e){Add("screen_capture","BLOCKED",e.GetType().Name);}
    }
    private static void Cleanup()
    {
        if(registeredHotkey)UnregisterHotKey(hwnd,HotkeyId);
        if(registeredListener)RemoveClipboardFormatListener(listener.Handle);
        listener?.Dispose();
        if(ownedSequence!=0&&OpenClipboard(hwnd)){
            try{if(GetClipboardOwner()==hwnd&&GetClipboardSequenceNumber()==ownedSequence)EmptyClipboard();}
            finally{CloseClipboard();}
        }
        window?.Close();
    }
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")]static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")]static extern bool RemoveClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")]static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")]static extern bool CloseClipboard();
    [DllImport("user32.dll")]static extern bool EmptyClipboard();
    [DllImport("user32.dll")]static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")]static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]static extern IntPtr SetClipboardData(uint f,IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr GetClipboardData(uint f);
    [DllImport("user32.dll")]static extern bool IsClipboardFormatAvailable(uint f);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern uint RegisterClipboardFormat(string f);
    [DllImport("kernel32.dll")]static extern IntPtr GlobalAlloc(uint f,UIntPtr n);
    [DllImport("kernel32.dll")]static extern IntPtr GlobalFree(IntPtr h);
    [DllImport("kernel32.dll")]static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")]static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")]static extern UIntPtr GlobalSize(IntPtr h);
    [DllImport("user32.dll")]static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint vk);
    [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern void keybd_event(byte vk,byte scan,uint flags,UIntPtr extra);
}
