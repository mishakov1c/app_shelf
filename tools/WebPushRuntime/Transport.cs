// This assembly is an opt-in adapter, not a second executable or service.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Lib.Net.Http.WebPush;

namespace AppShelf.WebPushRuntime
{
    public static class Transport
    {
        private static bool Valid(string endpoint)
        {
            return endpoint != null && Regex.IsMatch(endpoint,
                @"\Ahttps://ntfy\.sh/up[A-Za-z0-9]{12}\?up=1\z", RegexOptions.CultureInvariant);
        }

        internal static HttpClientHandler CreateWire()
        {
            return new HttpClientHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
                UseDefaultCredentials = false, AutomaticDecompression = DecompressionMethods.None,
                SslProtocols = SslProtocols.Tls12, MaxResponseHeadersLength = 16
            };
        }

        public static void Send(string endpoint, string p256dh, string auth, string body)
        {
            using (var wire = CreateWire()) SendThrough(endpoint, p256dh, auth, body, wire);
        }

        // Trusted test harness may supply a non-network sink; production uses
        // only Send, whose redirect/proxy/TLS settings cannot be overridden.
        internal static void SendThrough(string endpoint, string p256dh, string auth, string body, HttpMessageHandler wire)
        {
            if (!Valid(endpoint) || body == null || body.Length > 160 ||
                !Regex.IsMatch(body, @"\Aph-sync-v1\n[0-9]{1,12}\n[a-f0-9]{32}\n[a-f0-9]{64}\z"))
                throw new InvalidDataException("Invalid encrypted wake target or envelope.");
            using (var guard = new Guard(endpoint, wire))
            using (var client = new HttpClient(guard) { Timeout = TimeSpan.FromSeconds(8) })
            {
                var subscription = new PushSubscription { Endpoint = endpoint,
                    Keys = new Dictionary<string, string> { { "p256dh", p256dh }, { "auth", auth } } };
                var push = new PushServiceClient(client) { AutoRetryAfter = false };
                push.RequestPushMessageDeliveryAsync(subscription, new PushMessage(body) { TimeToLive = 120 })
                    .GetAwaiter().GetResult();
            }
        }

        private sealed class Guard : DelegatingHandler
        {
            private readonly string endpoint;
            internal Guard(string expected, HttpMessageHandler inner) : base(inner) { endpoint = expected; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                if (request.Method != HttpMethod.Post || request.RequestUri == null ||
                    !String.Equals(request.RequestUri.AbsoluteUri, endpoint, StringComparison.Ordinal) ||
                    request.Headers.Authorization != null || request.Content == null ||
                    !request.Content.Headers.ContentEncoding.SequenceEqual(new[] { "aes128gcm" }))
                    throw new InvalidDataException("Rejected non-exact or unencrypted wake.");
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                request.Headers.Add("X-UnifiedPush", "1");
                request.Headers.Add("X-Cache", "no");
                var response = await base.SendAsync(request, token).ConfigureAwait(false);
                // Dispose without reading the service's body or forwarding its
                // Location, diagnostic text, or headers into AppShelf.
                using (response)
                    return new HttpResponseMessage(response.StatusCode) { RequestMessage = request, Content = new StringContent("") };
            }
        }
    }
}
