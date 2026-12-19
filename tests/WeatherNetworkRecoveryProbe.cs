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

        internal Server(string status, string body, string method = "GET")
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
                        using (var input = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
                        {
                            Check(input.ReadLine().StartsWith(method + " "), "Wrong HTTP method.");
                            string line;
                            int length = 0;
                            bool conditional = false;
                            while (!String.IsNullOrEmpty(line = input.ReadLine()))
                            {
                                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                    length = Int32.Parse(line.Substring(15));
                                if (line.Equals("If-None-Match: *", StringComparison.OrdinalIgnoreCase)) conditional = true;
                                if (line.Equals("Expect: 100-continue", StringComparison.OrdinalIgnoreCase))
                                {
                                    byte[] ready = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                                    stream.Write(ready, 0, ready.Length);
                                }
                            }
                            if (method == "PUT") Check(conditional && length > 0, "Expected conditional PUT.");
                            for (int i = 0; i < length; ++i) Check(input.Read() != -1, "Incomplete request.");
                        }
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

    // Remap just the synthetic HTTPS origin inside this disposable probe.
    // Production URL validation and HTTP handling stay in place.
    private sealed class Routes : IWebRequestCreate
    {
        internal readonly System.Collections.Generic.Queue<string> Targets =
            new System.Collections.Generic.Queue<string>();

        public WebRequest Create(Uri uri)
        {
            return WebRequest.Create(Targets.Dequeue());
        }
    }

    private static void TestWebDav()
    {
        const string root = "https://fixture.invalid/reminders/";
        var routes = new Routes();
        Check(WebRequest.RegisterPrefix(root, routes), "Could not isolate the DAV fixture.");
        var store = new ReminderWebDavObjectStore(root, "test-login", "test-only");
        var transport = new ReminderImmutableSyncTransport(store);
        var entry = new ReminderSyncEnvelope { Collection = "reminders", RecordId = "sample",
            DeviceId = "test", Counter = 1, SchemaVersion = 1, Payload = null };
        string name = entry.ObjectName();
        string inventory = "<d:multistatus xmlns:d=\"DAV:\"><d:response><d:href>/reminders/</d:href>" +
            "<d:status>HTTP/1.1 200 OK</d:status><d:propstat><d:prop><d:resourcetype><d:collection/>" +
            "</d:resourcetype></d:prop></d:propstat></d:response></d:multistatus>";
        using (var list = new Server("207 Multi-Status", inventory, "PROPFIND"))
        {
            routes.Targets.Enqueue(list.Url);
            Check(store.ListNames().Count == 0, "WebDAV inventory failed.");
        }
        using (var read = new Server("200 OK", entry.Encode()))
        {
            routes.Targets.Enqueue(read.Url);
            Check(store.Read(name) == entry.Encode(), "GET should be allowed.");
        }
        foreach (int code in new[] { 401, 403, 503 })
        using (var put = new Server(code + " Denied", "private-response", "PUT"))
        {
            routes.Targets.Enqueue(put.Url);
            var error = Capture(delegate { transport.PutImmutable(entry); }) as ReminderWebDavException;
            Check(error != null && error.Status == code && error.InnerException == null, "PUT status was lost.");
            string text = MainWindow.SafeReminderSyncError(error);
            Check(text.Contains("HTTP " + code) && !text.Contains("private-response") &&
                !text.Contains("fixture.invalid") && !text.Contains("test-only"), "Incorrect or unsafe user message.");
            Check(MainWindow.ShouldRetryReminderSync(error) == (code == 503), "Wrong quick retry decision.");
        }
        Check(MainWindow.ShouldRetryReminderSync(new IOException("offline")), "Lost transient network retry.");
        foreach (string scenario in new[] { "created", "same", "conflict" })
        {
            bool conflict = scenario == "conflict";
            int code = scenario == "created" ? 201 : 412;
            using (var put = new Server(code + " Result", "", "PUT"))
            using (var read = new Server("200 OK", conflict ? "different" : entry.Encode()))
            {
                routes.Targets.Enqueue(put.Url);
                routes.Targets.Enqueue(read.Url);
                if (conflict)
                    Check(Capture(delegate { transport.PutImmutable(entry); }) is InvalidDataException,
                        "Conflicting immutable object accepted.");
                else transport.PutImmutable(entry);
                Check(routes.Targets.Count == 0, "Missing read-back.");
            }
        }
        Console.WriteLine("PASS WebDAV loopback GET/PROPFIND, PUT 401/403/503, 201/412 exact read-back.");
    }

    private static WeatherSnapshot TestMetCache()
    {
        const string url = "https://api.met.no/weatherapi/locationforecast/2.0/compact?lat=55.3333&lon=86.0833";
        DateTime now = DateTime.UtcNow;
        DateTime saved = now.AddHours(-3).AddMinutes(-1);
        var entry = new MetHttpCacheEntry {
            Url = url, SavedUtcTicks = saved.Ticks, ExpiresUtcTicks = saved.AddHours(6).Ticks,
            Body = Encoding.UTF8.GetBytes("{\"properties\":{\"timeseries\":[{\"time\":\"" +
                now.AddHours(1).ToString("o") + "\",\"data\":{\"instant\":{\"details\":{\"air_temperature\":7}}}}]}}")
        };
        Action seed = delegate {
            var doc = new MetHttpCacheDocument { Version = 1,
                Entries = new System.Collections.Generic.List<MetHttpCacheEntry> { entry } };
            using (var stream = File.Create(MetHttpResponseCache.FilePath))
                new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(MetHttpCacheDocument))
                    .WriteObject(stream, doc);
        };
        Directory.CreateDirectory(ConfigStore.DirectoryPath);
        Func<WeatherSnapshot> read = delegate {
            return WeatherClient.GetForecast("Kemerovo", "metno").GetAwaiter().GetResult();
        };
        // Block external requests even if the cache lookup regresses.
        WebRequest.DefaultWebProxy = new WebProxy("http://127.0.0.1:1");
        try
        {
            seed();
            WeatherSnapshot hit = read();
            Check(hit.CacheSavedUtc == saved && hit.UpdatedAt.ToUniversalTime() == saved &&
                hit.Temperature == 7, "Local MET read reset the observation time.");
            Check(MetHttpResponseCache.Get(url).SavedUtcTicks == saved.Ticks, "Reading refreshed HTTP metadata.");
            entry.SavedUtcTicks = now.AddHours(-25).Ticks;
            seed();
            Check(Capture(delegate { read(); }) is WeatherCacheExpiredException,
                "Long Expires allowed a stale MET body.");
            Check(MetHttpResponseCache.Get(url).ExpiresUtcTicks == entry.ExpiresUtcTicks,
                "Expiry shortened the provider request interval.");
            // Same metadata update used after a validated 304 with an existing body.
            MetHttpResponseCache.Save(url, entry.Body, null, null, entry);
            Check(read().CacheSavedUtc >= now, "Revalidation did not renew the cached response.");
            return hit;
        }
        finally { WebRequest.DefaultWebProxy = null; }
    }

    private static void TestMetView(MainWindow window, AppConfig config, WeatherSnapshot hit)
    {
        config.WeatherCity = "Kemerovo";
        config.WeatherProvider = "metno";
        Field("_weatherForecastFetcher").SetValue(window,
            new Func<string, string, Task<WeatherSnapshot>>((city, provider) => Task.FromResult(hit)));
        Refresh(window);
        DateTime saved = hit.CacheSavedUtc.Value;
        Check((bool)Value(window, "_lastWeatherIsCached") && (DateTime)Value(window, "_lastWeatherSavedUtc") == saved &&
            (DateTime)Value(window, "_lastWeatherSuccessUtc") == saved, "Cached forecast marked fresh in UI.");
        WeatherSnapshot loaded;
        DateTime stamp;
        DateTime limit = saved.AddHours(24);
        Check(WeatherDiskCache.TryLoad("Kemerovo", "metno", limit.AddSeconds(-1), out loaded, out stamp) &&
            stamp == saved && loaded.Temperature == 7, "Lost the original age on disk.");
        foreach (DateTime time in new[] { limit, limit.AddSeconds(1) })
            Check(!WeatherDiskCache.TryLoadWithLastSuccess("Kemerovo", "metno", time, out loaded, out stamp) &&
                loaded == null && stamp == saved, "Forecast survived 24-hour cutoff.");
        Console.WriteLine("PASS MET HTTP cache age, long Expires, revalidation metadata, UI and 24-hour cutoff.");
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
            Check(ConfigStore.DirectoryPath == Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_WEATHER_NETWORK_TEST_DATA"), "AppShelf"), "Profile isolation failed.");
            TestWebDav();
            TestRefresh(unavailable, throttled, TestMetCache());
            Console.WriteLine("PASS weather real loopback HTTP, disposed nested errors, forecast recovery, no dispatcher failure or modal.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static void TestRefresh(Exception unavailable, Exception throttled, WeatherSnapshot hit)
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
            TestMetView(window, config, hit);
            Check(dispatcherError == null && app.Windows.Count <= 1, "Dispatcher or modal regression.");
        }
        finally { window.Close(); app.Shutdown(); }
    }
}
