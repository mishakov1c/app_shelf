// Windows CI only. The shipped program does not include this executable.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static class VerifyEmbedded
{
    private const string Target = "https://ntfy.sh/upSynthetic001?up=1";
    private const string Envelope = "ph-sync-v1\n1800000000\n00112233445566778899aabbccddeeff\ne9c8a9029eaa1ab3a145d034b96d3e0c1398d45542c9f8edcf1b50ce8c867bcb";
    private const BindingFlags Private = BindingFlags.Static | BindingFlags.NonPublic;

    private sealed class Sink : HttpMessageHandler
    {
        private readonly string output;
        private readonly HttpStatusCode status;
        internal int Calls;
        internal Sink(string path, HttpStatusCode response) { output = path; status = response; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert(request.Method == HttpMethod.Post && request.RequestUri.AbsoluteUri == Target &&
                request.Headers.Authorization == null && request.Headers.GetValues("X-UnifiedPush").Single() == "1" &&
                request.Headers.GetValues("X-Cache").Single() == "no" &&
                request.Content.Headers.ContentType.MediaType == "application/octet-stream" &&
                request.Content.Headers.ContentEncoding.SequenceEqual(new[] { "aes128gcm" }));
            byte[] cipher = await request.Content.ReadAsByteArrayAsync();
            Assert(!System.Text.Encoding.ASCII.GetString(cipher).Contains("ph-sync-v1"));
            if (status == HttpStatusCode.OK) File.WriteAllBytes(output, cipher);
            var response = new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent("Synthetic") };
            if (status == HttpStatusCode.TemporaryRedirect) response.Headers.Location = new Uri("https://other.invalid/never");
            return response;
        }
    }

    private static void Assert(bool pass) { if (!pass) throw new InvalidDataException("Wake packaging fixture failed"); }

    public static void Main(string[] args)
    {
        Assert(args.Length == 4);
        var app = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var host = app.GetType("AppShelf.ReminderWakeTransport", true);
        Assert(host.GetMethod("Find", Private).Invoke(null, null) != null);
        MethodInfo open = host.GetMethod("Open", Private);
        // Test uses the same packaged stream loader, replacing only the actual
        // network sink. This handler runs solely in the CI test process.
        ResolveEventHandler resolve = delegate(object origin, ResolveEventArgs request)
        {
            string name = new AssemblyName(request.Name).Name;
            if (app.GetManifestResourceInfo("AppShelf.ReminderWake." + name + ".dll") == null) return null;
            return (Assembly)open.Invoke(null, new object[] { name });
        };
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try
        {
            var runtime = (Assembly)open.Invoke(null, new object[] { "AppShelf.WebPushRuntime" });
            var type = runtime.GetType("AppShelf.WebPushRuntime.Transport", true);
            using (var wire = (HttpClientHandler)type.GetMethod("CreateWire", Private).Invoke(null, null))
                Assert(!wire.AllowAutoRedirect && !wire.UseCookies && !wire.UseProxy && !wire.UseDefaultCredentials);
            var send = type.GetMethod("SendThrough", Private);
            var sink = new Sink(args[3], HttpStatusCode.OK);
            send.Invoke(null, new object[] { Target, args[1], args[2], Envelope, sink });
            Assert(sink.Calls == 1);
            sink = new Sink(args[3], HttpStatusCode.TemporaryRedirect);
            bool rejected = false;
            try { send.Invoke(null, new object[] { Target, args[1], args[2], Envelope, sink }); }
            catch (TargetInvocationException e) { rejected = e.InnerException.GetType().Name == "PushServiceClientException"; }
            Assert(rejected && sink.Calls == 1);
            Console.WriteLine("PASS: exact AppShelf EXE runtime rejects redirect and emits only one verified RFC8291 POST to synthetic sink.");
        }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= resolve; }
    }
}
