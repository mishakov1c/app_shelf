using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;

public static class Probe
{
    private const string Endpoint = "https://fixture.invalid/upSyntheticTopic?up=1";
    private const string Envelope = "ph-sync-v1\n1800000000\n00112233445566778899aabbccddeeff\ne9c8a9029eaa1ab3a145d034b96d3e0c1398d45542c9f8edcf1b50ce8c867bcb";

    private sealed class Sink : HttpMessageHandler
    {
        internal string Output;
        internal int Requests;
        internal HttpStatusCode ResponseStatus = HttpStatusCode.Created;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (request.RequestUri.AbsoluteUri != Endpoint || request.Method != HttpMethod.Post ||
                request.Headers.Authorization == null || request.Headers.Authorization.Scheme != "vapid" || request.Content == null ||
                !request.Content.Headers.ContentEncoding.SequenceEqual(new[] { "aes128gcm" }))
                throw new InvalidDataException("Not an RFC8291 POST to the exact injected URI");
            byte[] body = await request.Content.ReadAsByteArrayAsync();
            if (System.Text.Encoding.ASCII.GetString(body).Contains("ph-sync-v1"))
                throw new InvalidDataException("Plaintext escaped");
            if (ResponseStatus == HttpStatusCode.Created) File.WriteAllBytes(Output, body);
            var response = new HttpResponseMessage(ResponseStatus) {
                RequestMessage = request, Content = new StringContent("")
            };
            if (ResponseStatus != HttpStatusCode.Created) response.Headers.Location = new Uri("https://other.invalid/drop");
            return response;
        }
    }

    public static void Run(string publicKey, string authSecret, string vapidPublic, string vapidPrivate, string output)
    {
        var sub = new PushSubscription { Endpoint = Endpoint,
            Keys = new Dictionary<string, string> { { "p256dh", publicKey }, { "auth", authSecret } } };
        var message = new PushMessage(Envelope) { TimeToLive = 120 };
        var handler = new Sink { Output = output };
        using (var http = new HttpClient(handler))
        using (var vapid = new VapidAuthentication(vapidPublic, vapidPrivate) { Subject = "mailto:fixture@example.invalid" })
        {
            var push = new PushServiceClient(http) { AutoRetryAfter = false, DefaultAuthentication = vapid };
            push.RequestPushMessageDeliveryAsync(sub, message).GetAwaiter().GetResult();
            if (handler.Requests != 1) throw new InvalidDataException("Expected one fake POST");
            handler.ResponseStatus = HttpStatusCode.TemporaryRedirect;
            bool rejected = false;
            try { push.RequestPushMessageDeliveryAsync(sub, message).GetAwaiter().GetResult(); }
            catch (PushServiceClientException) { rejected = true; }
            if (!rejected || handler.Requests != 2) throw new InvalidDataException("Redirect was not rejected");
        }
    }
}
