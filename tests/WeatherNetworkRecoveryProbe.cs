// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AppShelf;

internal sealed class WeatherNetworkRecoveryProbe
{
    private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;

    [DataContract]
    private class Payload
    {
        [DataMember(Name = "temperature")] public int Temperature { get; set; }
    }

    private static void Check(bool pass, string message)
    { if (!pass) throw new InvalidOperationException(message); }

    private sealed class Server : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly Thread worker;
        private Exception error;
        internal readonly string Url;

        internal Server(string status, string body)
        {
            listener.Start();
            Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
            worker = new Thread(delegate()
            {
                try
                {
                    using (TcpClient socket = listener.AcceptTcpClient())
                    using (NetworkStream stream = socket.GetStream())
                    {
                        socket.ReceiveTimeout = 4000;
                        string line;
                        using (var input = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
                            do { line = input.ReadLine(); } while (!String.IsNullOrEmpty(line));
                        byte[] bytes = Encoding.UTF8.GetBytes(body);
                        byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\nContent-Length: " +
                            bytes.Length + "\r\nConnection: close\r\n\r\n");
                        stream.Write(header, 0, header.Length);
                        stream.Write(bytes, 0, bytes.Length);
                    }
                }
                catch (Exception failure) { error = failure; }
            }) { IsBackground = true };
            worker.Start();
        }

        public void Dispose()
        {
            bool completed = worker.Join(6000);
            listener.Stop();
            Check(completed && error == null, "Loopback server did not complete: " + error);
        }
    }

    private static Payload Fetch(string url)
    {
        MethodInfo read = typeof(WeatherClient).GetMethod("ReadJsonWorker", Static).MakeGenericMethod(typeof(Payload));
        try { return (Payload)read.Invoke(null, new object[] { url, "test stage", false, CancellationToken.None }); }
        catch (TargetInvocationException e) { throw e.InnerException; }
    }

    private static Exception Capture(Action action)
    { try { action(); } catch (Exception e) { return e; } throw new Exception("Expected an exception."); }

    private static string Text(Exception e)
    { return (string)typeof(MainWindow).GetMethod("WeatherErrorText", Static).Invoke(null, new object[] { e }); }

    private static void AssertDisposed(WebException web)
    {
        var response = web.Response as HttpWebResponse;
        Check(response != null, "Expected real HttpWebResponse in wrapped failure.");
        Check(Capture(delegate { object ignored = response.StatusCode; GC.KeepAlive(ignored); }) is ObjectDisposedException,
            "Fixture must reproduce the original disposed property access.");
    }

    private static WebException RawDisposed429()
    {
        using (var server = new Server("429 Too Many Requests", "{}"))
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(server.Url);
            request.Proxy = null;
            request.Timeout = 5000;
            WebException error = Capture(delegate { using (request.GetResponse()) {} }) as WebException;
            Check(error != null && error.Status == WebExceptionStatus.ProtocolError, "Expected loopback 429.");
            error.Response.Dispose();
            AssertDisposed(error);
            return error;
        }
    }

    private static FieldInfo Field(string name) { return typeof(MainWindow).GetField(name, Instance); }
    private static object Value(MainWindow w, string name) { return Field(name).GetValue(w); }
    private static MethodInfo Method(string name) { return typeof(MainWindow).GetMethod(name, Instance); }

    private static void Refresh(MainWindow window)
    {
        Method("RefreshWeather").Invoke(window, new object[0]);
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
        Check(!(bool)Value(window, "_weatherPending"), "Refresh remained pending after terminating request.");
    }

    [STAThread]
    public static int Main()
    {
        try
        {
            WebRequest.DefaultWebProxy = null;
            using (var server = new Server("200 OK", "{\"temperature\":7}"))
                Check(Fetch(server.Url).Temperature == 7, "Production HTTP worker did not deserialize success.");
            Exception unavailable, throttled;
            using (var server = new Server("503 Service Unavailable", "{}"))
            {
                unavailable = Capture(delegate { Fetch(server.Url); });
                AssertDisposed((WebException)unavailable.InnerException);
                Check(Text(new Exception("outer", unavailable)).Contains("503"), "Did not preserve nested HTTP 503.");
            }
            using (var server = new Server("429 Too Many Requests", "{}"))
            {
                throttled = Capture(delegate { Fetch(server.Url); });
                AssertDisposed((WebException)throttled.InnerException);
                Check(Text(throttled).Contains("429"), "Did not preserve HTTP 429.");
            }
            Check(!String.IsNullOrWhiteSpace(Text(new Exception("outer", RawDisposed429()))),
                "Pre-disposed response without snapshot lost bounded fallback.");
            TestRefresh(unavailable, throttled);
            Console.WriteLine("PASS weather real loopback HTTP, disposed nested errors, forecast recovery, no dispatcher failure or modal.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static void TestRefresh(Exception unavailable, Exception throttled)
    {
        Check(ConfigStore.DirectoryPath == Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_WEATHER_NETWORK_TEST_DATA"), "AppShelf"), "Profile isolation failed.");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Exception dispatcherError = null;
        app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs error) {
            dispatcherError = error.Exception; error.Handled = true;
        };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        ConfigStore.Save(new AppConfig { ShowWeather = false, ShowNetwork = false, MinimizeToTray = false,
            WeatherCity = "Recovery Test", WeatherProvider = "openmeteo" });
        var window = new MainWindow();
        try
        {
            window.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), window,
                Method("OnWindowSourceInitialized"));
            window.ShowInTaskbar = false;
            window.Show();
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
            Check(window.IsLoaded, "Window must be loaded for weather result publication.");
            var config = (AppConfig)Value(window, "_config");
            Field("_weatherForecastFetcher").SetValue(window,
                new Func<string, string, Task<WeatherSnapshot>>((city, provider) => Task.FromException<WeatherSnapshot>(unavailable)));
            config.WeatherCity = "Recovery Test";
            config.WeatherProvider = "openmeteo";
            config.ShowWeather = true;
            Refresh(window);
            Check(Value(window, "_lastWeather") == null && Value(window, "_lastWeatherError") != null,
                "Initial unavailable request must produce an error, not fabricated weather.");
            var good = new WeatherSnapshot { City = "Recovery Test", Source = "Open-Meteo", Temperature = 3, UpdatedAt = DateTime.Now };
            Field("_weatherForecastFetcher").SetValue(window,
                new Func<string, string, Task<WeatherSnapshot>>((city, provider) => Task.FromResult(good)));
            Refresh(window);
            Check(Object.ReferenceEquals(Value(window, "_lastWeather"), good) && Value(window, "_lastWeatherError") == null,
                "First success did not reach the view.");
            foreach (Exception failure in new[] { throttled, new TimeoutException("synthetic timeout"),
                new WebException("synthetic DNS", WebExceptionStatus.NameResolutionFailure),
                new WebException("synthetic TLS", WebExceptionStatus.TrustFailure),
                new WebException("synthetic connect", WebExceptionStatus.ConnectFailure),
                new OperationCanceledException("synthetic cancellation"), new InvalidDataException("synthetic invalid forecast") })
            {
                Field("_weatherForecastFetcher").SetValue(window,
                    new Func<string, string, Task<WeatherSnapshot>>((city, provider) => Task.FromException<WeatherSnapshot>(failure)));
                Refresh(window);
                Check(Object.ReferenceEquals(Value(window, "_lastWeather"), good) && (bool)Value(window, "_lastWeatherIsCached"),
                    "Error discarded or falsely presented last good snapshot: " + failure.GetType().Name);
                var label = (System.Windows.Controls.TextBlock)Value(window, "_weather");
                Check(label.Text.Contains("не обновлено") || label.Text.Contains("not refreshed") ||
                    label.Text.Contains("сохранено") || label.Text.Contains("saved"),
                    "Retained forecast is not visibly identified as stale.");
                Check(dispatcherError == null && app.Windows.Count <= 1, "Weather failure escaped Dispatcher or opened a window.");
            }
            var recovered = new WeatherSnapshot { City = "Recovery Test", Source = "Open-Meteo", Temperature = 9, UpdatedAt = DateTime.Now };
            Field("_weatherForecastFetcher").SetValue(window,
                new Func<string, string, Task<WeatherSnapshot>>((city, provider) => Task.FromResult(recovered)));
            var timer = (DispatcherTimer)Value(window, "_weatherTimer");
            timer.Stop();
            timer.Interval = TimeSpan.FromMilliseconds(5);
            timer.Start();
            var stop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            var frame = new DispatcherFrame();
            stop.Tick += delegate { frame.Continue = false; };
            EventHandler complete = delegate { frame.Continue = false; };
            timer.Tick += complete;
            stop.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { stop.Stop(); timer.Stop(); timer.Tick -= complete; }
            Check(Object.ReferenceEquals(Value(window, "_lastWeather"), recovered) &&
                Value(window, "_lastWeatherError") == null && !(bool)Value(window, "_lastWeatherIsCached"),
                "Automatic retry did not replace stale data with the recovered snapshot.");
            Check(dispatcherError == null && app.Windows.Count <= 1, "Dispatcher or modal regression.");
        }
        finally { window.Close(); app.Shutdown(); }
    }
}
