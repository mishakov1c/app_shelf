using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AppShelf;

public static class ReminderHttpsDavLab
{
    private const string Space = "12345678-1234-4123-8123-123456789abc";
    private const string Marker = "ph-space-v1.json";
    private const string Series = "series-7";
    private const string Move = "2027-02-28T16:11:00";
    private const string Snooze = "2027-02-28T16:21:00";
    private static readonly DateTime Slot = new DateTime(2027, 2, 27, 8, 0, 0);
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    [DataContract]
    private sealed class Map
    {
        [DataMember(Name="schema")] public int Schema { get; set; }
        [DataMember(Name="files")] public Dictionary<string,string> Files { get; set; }
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidDataException(label);
    }

    // Controlled synthetic service outage. The same HTTPS instance, memory,
    // certificate and binding remain in place through all three phases.
    private static ReminderSyncEnvelope ExerciseFixtureOutage(string path,string flag,string space,
        ReminderSyncClient client,ReminderWebDavObjectStore dav,string occurrence,string markerBytes)
    {
        string ownership=Guid.NewGuid().ToString("N");
        byte[] state=null;
        using(var file=new FileStream(flag,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
        {
            Action<string> flip=mode=>{
                state=Encoding.ASCII.GetBytes(mode+":"+ownership);
                file.Position=0; file.SetLength(0);
                file.Write(state,0,state.Length); file.Flush(true);
            };
            try
            {
                // The v1 Windows writer persists the local row immediately but
                // does not construct an occurrence envelope without inventory.
                flip("all");
                ExpectNoInventory(client);
                long revision;
                var isolated=new SqliteReminderStore(path);
                var detached=isolated.ReadSnapshot(out revision).Reminders.Single(x=>x.Id==occurrence);
                Check(isolated.ReadSyncBinding()==space&&detached.DueLocal==Snooze&&detached.Snoozed&&
                    isolated.ReadPendingChanges(2).Count==0,
                    "Full outage did not preserve the exact local occurrence before reconciliation.");

                // Let production read the validated cloud inventory. Fail the
                // write itself after reconciliation, before it can acknowledge.
                flip("write");
                bool refused=false;
                try { new ReminderSyncClient(isolated,dav).Synchronize(); }
                catch(Exception error)
                {
                    // The production create-only adapter disposes its response
                    // before wrapping WebException; don't inspect it again.
                    var web=error as WebException??error.InnerException as WebException;
                    if(web==null||web.Status!=WebExceptionStatus.ProtocolError) throw;
                    refused=true;
                }
                VerifyWriteGateStatus(markerBytes);
                var before=isolated.ReadPendingChanges(2);
                Check(refused&&before.Count==1&&before[0].Collection=="reminder_occurrences"&&
                    before[0].RecordId==occurrence,"Write outage did not keep exactly one unacknowledged occurrence.");

                flip("all");
                var restarted=new SqliteReminderStore(path);
                ExpectNoInventory(new ReminderSyncClient(restarted,dav));
                var queued=restarted.ReadPendingChanges(2);
                Check(queued.Count==1&&before[0].SameEnvelope(queued[0])&&before[0].Encode()==queued[0].Encode(),
                    "Server outage discarded or changed the exact durable pending bytes.");
                Console.WriteLine("PASS fixture read/write outage: local occurrence durable, rejected write leaves one exact pending envelope after reopen.");
                return queued[0];
            }
            finally
            {
                file.Dispose();
                var entry=new FileInfo(flag);
                if (state==null||!entry.Exists||(entry.Attributes&FileAttributes.ReparsePoint)!=0||
                    entry.Length!=state.Length||!File.ReadAllBytes(flag).SequenceEqual(state))
                    throw new InvalidDataException("Fixture outage marker lost its ownership.");
                File.Delete(flag);
            }
        }
    }

    private static void VerifyWriteGateStatus(string markerBytes)
    {
        // Probe only the already-confirmed fixture marker, with exact same
        // bytes and a create-only header. Never replace even if the gate is off.
        var request=(HttpWebRequest)WebRequest.Create("https://127.0.0.1:8443/sync-lab/ph-space-v1.json");
        request.Method="PUT";
        request.AllowAutoRedirect=false;
        request.Timeout=5000;
        request.ReadWriteTimeout=5000;
        request.Headers.Add("Authorization","Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes("sync-lab:synthetic-fixture-only")));
        request.Headers.Add("If-None-Match","*");
        request.ContentType="application/json";
        byte[] data=Utf8.GetBytes(markerBytes);
        request.ContentLength=data.Length;
        try
        {
            using(var stream=request.GetRequestStream()) stream.Write(data,0,data.Length);
            using(var response=request.GetResponse()) { }
        }
        catch(WebException error)
        {
            using(var response=error.Response as HttpWebResponse)
                if(response!=null&&response.StatusCode==HttpStatusCode.ServiceUnavailable) return;
            throw;
        }
        throw new InvalidDataException("Fixture write gate did not return 503.");
    }

    private static void ExpectNoInventory(ReminderSyncClient client)
    {
        try { client.Synchronize(); }
        catch(IOException e)
        {
            if (String.Equals(e.Message,"WebDAV HTTP 503.",StringComparison.Ordinal)) return;
            throw;
        }
        throw new InvalidDataException("Server outage was not observed.");
    }

    public static void Run(string testHome, string input, string certFile, string digest, bool paired,bool outage)
    {
        Check(ConfigStore.DirectoryPath == Path.Combine(testHome, "AppShelf"), "Unexpected data root.");
        const string endpoint = "https://127.0.0.1:8443/sync-lab/";
        var uri = new Uri(endpoint);
        var pin = File.ReadAllBytes(certFile);
        using (var sha = SHA256.Create())
            Check(String.Equals(BitConverter.ToString(sha.ComputeHash(pin)).Replace("-", ""), digest,
                StringComparison.OrdinalIgnoreCase), "Expected freshly minted lab certificate mismatch");
        var previous = ServicePointManager.ServerCertificateValidationCallback;
        var previousProxy = WebRequest.DefaultWebProxy;
        Check(previous == null, "Test must run in a fresh process.");
        int pinnedRequests = 0;
        try
        {
            WebRequest.DefaultWebProxy = null;
            ServicePointManager.ServerCertificateValidationCallback = (sender, cert, chain, errors) =>
            {
                var req = sender as HttpWebRequest;
                if (req == null || req.RequestUri.Scheme != uri.Scheme || req.RequestUri.Host != uri.Host ||
                    req.RequestUri.Port != uri.Port || !req.RequestUri.AbsolutePath.StartsWith(uri.AbsolutePath, StringComparison.Ordinal) ||
                    req.AllowAutoRedirect || cert == null || chain == null ||
                    (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None ||
                    !cert.GetRawCertData().SequenceEqual(pin)) return false;
                DateTime utc = DateTime.UtcNow;
                using (var x = new X509Certificate2(cert))
                    if (x.NotBefore.ToUniversalTime() > utc || x.NotAfter.ToUniversalTime() <= utc ||
                        x.NotAfter.ToUniversalTime() - x.NotBefore.ToUniversalTime() > TimeSpan.FromDays(2)) return false;
                foreach (var status in chain.ChainStatus)
                    if ((status.Status & ~(X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) !=
                        X509ChainStatusFlags.NoError) return false;
                System.Threading.Interlocked.Increment(ref pinnedRequests);
                return true;
            };
            var dav = new ReminderWebDavObjectStore(endpoint, "sync-lab", "synthetic-fixture-only");
            Map map;
            if (paired)
            {
                var seeded = dav.ListNames();
                Check(seeded.Count == 3 && seeded.Contains(Marker) &&
                    seeded.All(n => n == Marker || ReminderSyncWire.IsChangeName(n)),
                    "The live Android phase must leave exactly its marker, series and occurrence.");
                map = new Map { Schema = 1, Files = new Dictionary<string,string>(StringComparer.Ordinal) };
                foreach (var name in seeded) map.Files.Add(name, Convert.ToBase64String(Utf8.GetBytes(dav.Read(name))));
            }
            else
            {
                Check(dav.ListNames().Count == 0, "Fixture is not empty");
                using (var f=File.OpenRead(input))
                    map=(Map)new DataContractJsonSerializer(typeof(Map),
                        new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(f);
                Check(map != null && map.Files != null, "Unreadable Android fixture map");
                foreach (var kv in map.Files)
                {
                    Check(kv.Key == Marker || ReminderSyncWire.IsChangeName(kv.Key), "Unexpected fixture leaf");
                    string payload = Utf8.GetString(Convert.FromBase64String(kv.Value));
                    dav.CreateIfAbsent(kv.Key, payload);
                    Check(dav.Read(kv.Key) == payload, "Fixture seed readback changed");
                }
            }
            Check(map.Schema == 1 && map.Files.Count == 3 && map.Files.ContainsKey(Marker), "Wrong synthetic map.");
            string boundSpace = ReminderSyncSpace.Decode(Utf8.GetString(Convert.FromBase64String(map.Files[Marker]))).SpaceId;
            Check(paired || boundSpace == Space, "Unexpected static fixture binding");
            var inbound = map.Files.Where(x=>x.Key!=Marker).Select(x=>
                ReminderSyncEnvelope.Decode(x.Key,Utf8.GetString(Convert.FromBase64String(x.Value)))).ToArray();
            var seriesEnvelope = inbound.Single(x=>x.Collection=="reminders");
            var movedEnvelope = inbound.Single(x=>x.Collection=="reminder_occurrences");
            var moved = ReminderSlotAction.Decode(movedEnvelope);
            var expectedId = ReminderStore.OccurrenceId(new ReminderItem { Id = Series }, Slot);
            Check(seriesEnvelope.RecordId == Series && ReminderSyncPayload.DecodeSeries(seriesEnvelope).Repeat == "daily" &&
                moved != null && moved.Id == expectedId && moved.Series == Series &&
                moved.Original == ReminderStore.ToValue(Slot) && moved.State == "moved" && moved.Effective == Move &&
                movedEnvelope.DeviceId == seriesEnvelope.DeviceId && movedEnvelope.Counter > seriesEnvelope.Counter,
                "Unexpected live synthetic series or Android move");
            string db = Path.Combine(testHome, "windows.sqlite");
            SqliteReminderStore.Create(db, new ReminderDocument());
            var store = new SqliteReminderStore(db);
            var client = new ReminderSyncClient(store, dav);
            var preview = client.PrepareFirstSync(Path.Combine(testHome, "before.sqlite"));
            Check(preview.CanProceed && !store.HasSyncBinding() && dav.ListNames().Count == 3, "Preview changed binding or cloud");
            client.ConfirmFirstSync(preview);
            Check(store.ReadSyncBinding() == boundSpace, "Unexpected binding");
            var pass = client.Synchronize();
            Check(pass.Uploaded == 0 && pass.ConflictCount == 0, "Unexpected read-side write");
            long revision;
            var doc = store.ReadSnapshot(out revision);
            var id = ReminderStore.OccurrenceId(new ReminderItem { Id = Series }, Slot);
            var row = doc.Reminders.Single(r => r.Id == id);
            var parent = doc.Reminders.Single(r => r.Id == Series);
            string schedule = parent.DueLocal;
            Check(parent.Repeat == "daily" && row.ParentId == Series &&
                row.OriginalDueLocal == ReminderStore.ToValue(Slot) && row.DueLocal == Move,
                "Did not import the exact independently authored Android occurrence");
            row.DueLocal = Snooze;
            row.Snoozed = true;
            row.MovedByUser = false;
            row.RecordTimeChange("snoozed", Move, new DateTime(2027, 2, 28, 16, 11, 0));
            store.Save(doc);
            ReminderSyncEnvelope pending=null;
            if(outage)
            {
                string flag=Path.Combine(Path.GetDirectoryName(certFile),"fixture-offline.flag");
                pending=ExerciseFixtureOutage(db,flag,boundSpace,client,dav,id,Utf8.GetString(Convert.FromBase64String(map.Files[Marker])));
                Check(dav.ListNames().Count==3&&map.Files.All(x=>dav.Read(x.Key)==Utf8.GetString(Convert.FromBase64String(x.Value))),
                    "Unavailable server changed immutable inputs before reconnect.");
                store=new SqliteReminderStore(db);
                client=new ReminderSyncClient(store,dav);
            }
            var upload = client.Synchronize();
            Check(upload.Uploaded == 1 && upload.ConflictCount == 0 && !store.HasPendingChanges(), "Expected exactly one acknowledged upload");
            var names = dav.ListNames();
            Check(names.Count == 4 && map.Files.All(x => dav.Read(x.Key) == Utf8.GetString(Convert.FromBase64String(x.Value))),
                "Existing objects changed");
            var answerName = names.Single(n => !map.Files.ContainsKey(n));
            string answerBytes=dav.Read(answerName);
            var uploaded=ReminderSyncEnvelope.Decode(answerName,answerBytes);
            Check(!outage||(answerName==pending.ObjectName()&&pending.SameEnvelope(uploaded)&&pending.Encode()==answerBytes),
                "Reconnect did not publish the exact durable pending bytes.");
            var answer = ReminderSlotAction.Decode(uploaded);
            Check(answer != null && answer.Id == id && answer.State == "snoozed" && answer.Effective == Snooze &&
                answer.BaseDevice == movedEnvelope.DeviceId && answer.BaseCounter == movedEnvelope.Counter.ToString(CultureInfo.InvariantCulture),
                "Wrong actual causal reply");
            var reopened = new SqliteReminderStore(db);
            var replay = new ReminderSyncClient(reopened, dav).Synchronize();
            var final = reopened.ReadSnapshot(out revision);
            Check(replay.Uploaded == 0 && replay.ConflictCount == 0 && dav.ListNames().SequenceEqual(names) &&
                final.Reminders.Single(x => x.Id == Series).DueLocal == schedule, "Restart duplicated work or changed schedule");
            Check(pinnedRequests > 0, "No fixture TLS pin was exercised");
            Console.WriteLine("PASS actual Windows generic WebDAV HTTPS and SQLite: Android seed, causal snooze, exact readback and replay.");
        }
        finally
        {
            ServicePointManager.ServerCertificateValidationCallback = previous;
            WebRequest.DefaultWebProxy = previousProxy;
        }
    }
}
