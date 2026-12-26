using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Xml;

namespace AppShelf
{
    // PW-010 only: small authenticated protocol, no generic RPC or cloud sync.
    internal static class MediaPcWire
    {
        internal const int Port = 47610, MaxRequestBody = 4096, MaxResponseBody = 8192, MaxHeader = 8192;
        internal const string Prefix = "/pw010/v1", ClientHeader = "X-PW010-Client-Id";
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal static long Now { get { return Stopwatch.GetTimestamp(); } }
        internal static long After(int seconds) { return Now + seconds * Stopwatch.Frequency; }
        internal static string Uuid() { return Guid.NewGuid().ToString("D"); }
        internal static bool IsUuid(string s) { Guid g; return Guid.TryParseExact(s, "D", out g) && g != Guid.Empty && g.ToString("D") == s; }
        internal static string RandomToken()
        {
            var b = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            try { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
            finally { Array.Clear(b, 0, b.Length); }
        }
        internal static bool IsToken(string s)
        {
            if (s == null || s.Length != 43) return false;
            try
            {
                byte[] b = Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/') + "=");
                return b.Length == 32 && Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_') == s;
            }
            catch { return false; }
        }
        internal static byte[] Sha(byte[] b) { using (var h = SHA256.Create()) return h.ComputeHash(b); }
        internal static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
        internal static string TokenHash(string s) { return Hex(Sha(Utf8.GetBytes(s))); }
        internal static bool EqualHash(string a, string b)
        {
            if (a == null || b == null || a.Length != 64 || b.Length != 64) return false;
            int diff = 0; for (int i = 0; i < 64; i++) diff |= a[i] ^ b[i]; return diff == 0;
        }
        internal static string Label(string value, int max)
        {
            if (value == null) return "";
            var b = new StringBuilder();
            for (int i = 0; i < value.Length && b.Length < max; i++) {
                char c = value[i];
                bool pair=Char.IsHighSurrogate(c) && i+1<value.Length && Char.IsLowSurrogate(value[i+1]);
                if (Char.IsSurrogate(c) && !pair) continue;
                if (CharUnicodeInfo.GetUnicodeCategory(value,i)==UnicodeCategory.Format)
                { if(pair)i++; continue; }
                if (pair) { if (b.Length+2<=max) b.Append(c).Append(value[i+1]); i++; }
                else b.Append(Char.IsControl(c) || Char.IsWhiteSpace(c) ? ' ' : c);
            }
            return b.ToString().Trim();
        }
        internal static byte[] Encode<T>(T value)
        {
            using (var s = new MemoryStream()) { new DataContractJsonSerializer(typeof(T)).WriteObject(s, value); return s.ToArray(); }
        }
        internal static T Decode<T>(byte[] bytes)
        {
            using (var s = new MemoryStream(bytes, false)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(s);
        }
        // Reject duplicate/unknown keys or nested values. Only JSON scalars in command/pair objects.
        internal static Dictionary<string, string> Object(byte[] bytes, string[] strings, string[] bools)
        {
            string utf8 = Utf8.GetString(bytes);
            if (utf8.IndexOf('\0')>=0 || utf8.IndexOf('\ufeff')>=0) throw new InvalidDataException();
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var q = new XmlDictionaryReaderQuotas { MaxDepth = 4, MaxStringContentLength = MaxRequestBody, MaxArrayLength = MaxRequestBody, MaxBytesPerRead = MaxRequestBody, MaxNameTableCharCount = 1024 };
            using (var r = JsonReaderWriterFactory.CreateJsonReader(bytes, q))
            {
                r.MoveToContent();
                if (r.LocalName != "root" || r.GetAttribute("type") != "object") throw new InvalidDataException();
                bool empty = r.IsEmptyElement;
                r.ReadStartElement();
                if (!empty) {
                    while (r.MoveToContent() == XmlNodeType.Element)
                    {
                        string n = r.LocalName, type = r.GetAttribute("type");
                        if (result.ContainsKey(n) || (type != "string" || !strings.Contains(n)) && (type != "boolean" || !bools.Contains(n))) throw new InvalidDataException();
                        string value = r.ReadElementContentAsString();
                        if (type == "boolean" && value != "true" && value != "false") throw new InvalidDataException();
                        result.Add(n, value);
                    }
                    r.ReadEndElement();
                }
                if (r.MoveToContent() != XmlNodeType.None) throw new InvalidDataException();
            }
            return result;
        }
        internal static string Value(Dictionary<string,string> obj, string key)
        { string value; if (!obj.TryGetValue(key, out value)) throw new InvalidDataException(); return value; }

        internal static bool IsPrivate(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 || b[0] == 192 && b[1] == 168;
        }
        internal static bool SameSubnet(IPAddress a, IPAddress b, IPAddress mask)
        {
            if (!IsPrivate(a) || !IsPrivate(b) || mask == null || mask.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] x=a.GetAddressBytes(), y=b.GetAddressBytes(), m=mask.GetAddressBytes();
            // No /0 or non-contiguous/invalid mask.
            uint bitmask = ((uint)m[0] << 24) | ((uint)m[1] << 16) | ((uint)m[2] << 8) | m[3];
            uint inverse = ~bitmask; if (bitmask == 0 || (inverse & (inverse+1)) != 0) return false;
            for (int i=0; i<4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
            return true;
        }
    }

    [DataContract] internal sealed class MediaPcCapabilities
    {
        [DataMember(Name="playPause")] public bool PlayPause;
        [DataMember(Name="previous")] public bool Previous;
        [DataMember(Name="next")] public bool Next;
    }
    [DataContract] internal sealed class MediaPcState
    {
        [DataMember(Name="pcId")] public string PcId = "";
        [DataMember(Name="pcName")] public string PcName = "";
        [DataMember(Name="instanceId")] public string InstanceId = "";
        [DataMember(Name="available")] public bool Available;
        [DataMember(Name="sessionId")] public string SessionId = "";
        [DataMember(Name="revision")] public string Revision = "";
        [DataMember(Name="stateToken")] public string StateToken = "";
        [DataMember(Name="playing")] public bool Playing;
        [DataMember(Name="title")] public string Title = "";
        [DataMember(Name="artist")] public string Artist = "";
        [DataMember(Name="source")] public string Source = "";
        [DataMember(Name="capabilities")] public MediaPcCapabilities Capabilities = new MediaPcCapabilities();
        [DataMember(Name="status")] public string Status = "unavailable";
    }
    [DataContract] internal sealed class MediaPcCommandResult
    {
        [DataMember(Name="result")] public string Result;
        [DataMember(Name="state")] public MediaPcState State;
    }
    [DataContract] internal sealed class MediaPcPairStatus
    {
        [DataMember(Name="status")] public string Status;
        [DataMember(Name="pcId")] public string PcId;
        [DataMember(Name="pcName")] public string PcName;
    }
    [DataContract] internal sealed class MediaPcError
    {
        [DataMember(Name="error")] public string Error;
    }
    [DataContract] internal sealed class MediaPcDevice
    {
        [DataMember] public string Id;
        [DataMember] public string Name { get; set; }
        [DataMember] public string CredentialHash;
    }
    [DataContract] internal sealed class MediaPcIdentity
    {
        [DataMember] public string PcId;
        [DataMember] public string Pfx;
        [DataMember] public string PfxPassword;
        [DataMember] public List<MediaPcDevice> Phones = new List<MediaPcDevice>();
        [DataMember] public string Address;
        [DataMember] public string Adapter;
        [DataMember] public string Network;
        [DataMember] public bool Enabled;
    }
    internal sealed class MediaPcStore : IDisposable
    {
        private readonly string path;
        internal MediaPcIdentity Identity { get; private set; }
        internal X509Certificate2 Certificate { get; private set; }
        internal string Pin { get { return MediaPcWire.Hex(MediaPcWire.Sha(Certificate.RawData)); } }
        internal MediaPcStore(string file)
        {
            path = file;
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                if (info.Length < 20 || info.Length > 262144) throw new InvalidDataException("Media identity unavailable");
                string encrypted = File.ReadAllText(path, MediaPcWire.Utf8);
                Identity = MediaPcWire.Decode<MediaPcIdentity>(Convert.FromBase64String(ReminderSyncSecret.Unprotect(encrypted)));
                if (Identity == null || !MediaPcWire.IsUuid(Identity.PcId) || Identity.Phones == null || Identity.Phones.Count > 8 ||
                    Identity.Phones.Any(p => p == null || !MediaPcWire.IsUuid(p.Id) || p.CredentialHash == null || p.CredentialHash.Length != 64))
                    throw new InvalidDataException("Media identity unavailable");
            }
            else
            {
                Identity = new MediaPcIdentity { PcId = MediaPcWire.Uuid(), PfxPassword = MediaPcWire.RandomToken() };
                using (var rsa = RSA.Create())
                {
                    rsa.KeySize = 2048;
                    var req = new CertificateRequest("CN=AppShelf Media PC", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                    req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                    var eku = new OidCollection(); eku.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                    req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));
                    using (var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(3)))
                        Identity.Pfx = Convert.ToBase64String(cert.Export(X509ContentType.Pfx, Identity.PfxPassword));
                }
                Save();
            }
            Certificate = new X509Certificate2(Convert.FromBase64String(Identity.Pfx), Identity.PfxPassword, X509KeyStorageFlags.UserKeySet);
            if (!Certificate.HasPrivateKey || DateTime.UtcNow < Certificate.NotBefore.ToUniversalTime() || DateTime.UtcNow >= Certificate.NotAfter.ToUniversalTime())
            { Certificate.Dispose(); Certificate=null; throw new InvalidDataException("Media certificate unavailable"); }
        }
        internal void Save()
        {
            string encoded = ReminderSyncSecret.Protect(Convert.ToBase64String(MediaPcWire.Encode(Identity)));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + "." + MediaPcWire.Uuid() + ".tmp";
            try
            {
                File.WriteAllText(tmp, encoded, MediaPcWire.Utf8);
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        public void Dispose() { if (Certificate != null) { Certificate.Dispose(); Certificate = null; } }
    }

    internal sealed class MediaPcInterface
    {
        internal string Adapter, Network, Name;
        internal IPAddress Address, Mask;
        public override string ToString() { return Name + " · " + Address; }

        // These read-only COM projections use the public Windows SDK
        // netlistmgr.h interface IDs and exact vtable order up to the last
        // method used. No SetCategory or simulated profile methods exposed.
        [ComImport,Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INlmManager { INlmNetworks GetNetworks(int flags); }
        [ComImport,Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INlmNetworks
        {
            [return:MarshalAs(UnmanagedType.IUnknown)] object GetEnum();
            [PreserveSig] int Next(uint count,[MarshalAs(UnmanagedType.Interface)] out INlmNetwork network,out uint fetched);
        }
        [ComImport,Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INlmNetwork
        {
            [return:MarshalAs(UnmanagedType.BStr)] string GetName();
            void SetName([MarshalAs(UnmanagedType.BStr)]string value);
            [return:MarshalAs(UnmanagedType.BStr)] string GetDescription();
            void SetDescription([MarshalAs(UnmanagedType.BStr)]string value);
            Guid GetNetworkId();
            int GetDomainType();
            INlmConnections GetNetworkConnections();
            void GetTimeCreatedAndConnected(out uint a,out uint b,out uint c,out uint d);
            [return:MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
            [return:MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
            int GetConnectivity();
            int GetCategory();
        }
        [ComImport,Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INlmConnections
        {
            [return:MarshalAs(UnmanagedType.IUnknown)] object GetEnum();
            [PreserveSig] int Next(uint count,[MarshalAs(UnmanagedType.Interface)] out INlmConnection connection,out uint fetched);
        }
        [ComImport,Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INlmConnection
        {
            INlmNetwork GetNetwork();
            [return:MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
            [return:MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
            int GetConnectivity();
            Guid GetConnectionId();
            Guid GetAdapterId();
        }
        private static readonly object nlmGate=new object();
        private static void ReleaseCom(object value)
        { if(value!=null && Marshal.IsComObject(value)) try{Marshal.ReleaseComObject(value);}catch{} }
        internal static List<MediaPcInterface> PrivateInterfaces()
        {
            var result=new List<MediaPcInterface>();
            lock(nlmGate)
            {
                INlmManager manager=null; INlmNetworks networks=null;
                try
                {
                    manager=(INlmManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")));
                    networks=manager.GetNetworks(1);
                    var adapters=NetworkInterface.GetAllNetworkInterfaces();
                    INlmNetwork network; uint fetched;
                    int hr;
                    while ((hr=networks.Next(1,out network,out fetched))==0 && fetched==1)
                    {
                        try
                        {
                            if(network.GetCategory()!=1)continue;
                            string networkId=network.GetNetworkId().ToString("D");
                            INlmConnections connections=null;
                            try
                            {
                                connections=network.GetNetworkConnections();
                                INlmConnection connection;
                                int ch;
                                while((ch=connections.Next(1,out connection,out fetched))==0 && fetched==1)
                                {
                                    try
                                    {
                                        Guid adapterId=connection.GetAdapterId();
                                        foreach(var nic in adapters)
                                        {
                                            Guid g;
                                            if(!Guid.TryParse(nic.Id,out g)||g!=adapterId||nic.OperationalStatus!=OperationalStatus.Up||
                                                (nic.NetworkInterfaceType!=NetworkInterfaceType.Ethernet&&nic.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211))continue;
                                            foreach(var a in nic.GetIPProperties().UnicastAddresses)
                                            {
                                                if(!MediaPcWire.IsPrivate(a.Address)||!MediaPcWire.SameSubnet(a.Address,a.Address,a.IPv4Mask))continue;
                                                result.Add(new MediaPcInterface{Adapter=adapterId.ToString("D"),Network=networkId,Address=a.Address,Mask=a.IPv4Mask,Name=MediaPcWire.Label(nic.Name,64)});
                                            }
                                        }
                                    }
                                    finally{ReleaseCom(connection);}
                                }
                                if(ch<0)Marshal.ThrowExceptionForHR(ch);
                            }
                            finally{ReleaseCom(connections);}
                        }
                        finally{ReleaseCom(network);}
                    }
                    if(hr<0)Marshal.ThrowExceptionForHR(hr);
                }
                catch{result.Clear();}
                finally{ReleaseCom(networks);ReleaseCom(manager);}
            }
            return result.GroupBy(x=>x.Adapter+"/"+x.Network+"/"+x.Address).Select(x=>x.First()).ToList();
        }
        internal bool StillPrivate()
        {
            return PrivateInterfaces().Any(x => x.Adapter == Adapter && x.Network == Network && x.Address.Equals(Address) && x.Mask.Equals(Mask));
        }
    }
    internal sealed class MediaPcProtocol
    {
        private readonly MediaPcStore store;
        private readonly Dispatcher dispatcher;
        private readonly Func<MusicController> current;
        private readonly Action changed;
        private readonly object gate = new object();
        private readonly Dictionary<string, List<Lease>> leases = new Dictionary<string, List<Lease>>(StringComparer.Ordinal);
        private readonly Dictionary<string, Reply> replies = new Dictionary<string, Reply>(StringComparer.Ordinal);
        private string proofHash;
        private long proofUntil;
        private Pending pending;
        private bool stopped;
        internal readonly string InstanceId = MediaPcWire.Uuid();
        internal readonly string PcName = PcLabel();
        private static string PcLabel() { string name=MediaPcWire.Label(Environment.MachineName,64); return name.Length==0?"PC":name; }
        private sealed class Pending { internal string Id, Name, Hash, Status; internal long Until; }
        private sealed class Lease { internal string Token, Session, Revision; internal long Until; }
        private sealed class Reply { internal string Result; internal long Until; }
        internal MediaPcProtocol(MediaPcStore store, Dispatcher dispatcher, Func<MusicController> current, Action changed)
        { this.store=store; this.dispatcher=dispatcher; this.current=current; this.changed=changed; }
        internal string PcId { get { return store.Identity.PcId; } }
        internal string BeginPair()
        {
            lock(gate)
            {
                if (stopped) throw new InvalidOperationException();
                pending = null;
                string proof = MediaPcWire.RandomToken();
                proofHash = MediaPcWire.TokenHash(proof);
                proofUntil = MediaPcWire.After(120);
                return proof;
            }
        }
        internal void CancelPair()
        {
            lock(gate)
            {
                proofHash=null; proofUntil=0;
                if (pending != null && pending.Status=="pending") pending.Status="denied";
            }
            Notify();
        }
        private void Expire()
        {
            long now=MediaPcWire.Now;
            if (proofUntil<=now) proofHash=null;
            if (pending != null && pending.Until<=now && pending.Status=="pending") pending.Status="expired";
            foreach (var id in replies.Where(x => x.Value.Until<=now).Select(x=>x.Key).ToList()) replies.Remove(id);
            foreach (var list in leases.Values) list.RemoveAll(x=>x.Until<=now);
        }
        internal string PendingName
        { get { lock(gate) { Expire(); return pending!=null && pending.Status=="pending" ? pending.Name : null; } } }
        internal List<MediaPcDevice> Phones
        { get { lock(gate) return store.Identity.Phones.Select(x=>new MediaPcDevice { Id=x.Id, Name=x.Name }).ToList(); } }
        internal bool Approve(bool approve)
        {
            lock(gate)
            {
                Expire();
                if (stopped || pending==null || pending.Status!="pending") return false;
                if (!approve) { pending.Status="denied"; return true; }
                var old=store.Identity.Phones.FirstOrDefault(x=>x.Id==pending.Id);
                if (store.Identity.Phones.Count>=8 && old==null) { pending.Status="denied"; return false; }
                var p = new MediaPcDevice { Id=pending.Id, Name=pending.Name, CredentialHash=pending.Hash };
                if(old!=null)store.Identity.Phones.Remove(old);
                store.Identity.Phones.Add(p);
                try { store.Save(); ForgetClient(p.Id); pending.Status="accepted"; return true; }
                catch { store.Identity.Phones.Remove(p); if(old!=null)store.Identity.Phones.Add(old); pending.Status="denied"; return false; }
            }
        }
        internal bool Revoke(string id)
        {
            lock(gate)
            {
                var phone = store.Identity.Phones.FirstOrDefault(p=>p.Id==id);
                if (phone==null) return false;
                store.Identity.Phones.Remove(phone);
                try { store.Save(); ForgetClient(id); return true; }
                catch { store.Identity.Phones.Add(phone); return false; }
            }
        }
        private void ForgetClient(string id)
        {
            leases.Remove(id);
            foreach(var key in replies.Keys.Where(x=>x.StartsWith(id+"/",StringComparison.Ordinal)).ToList()) replies.Remove(key);
        }
        private bool IsAuth(string id, string hash)
        {
            // Full fixed-length digest comparison, including on absent client.
            var p = store.Identity.Phones.FirstOrDefault(x=>x.Id==id);
            bool same=MediaPcWire.EqualHash(p==null ? new string('0',64) : p.CredentialHash, hash);
            return !stopped && p!=null && same;
        }
        internal void Stop() { lock(gate) { stopped=true; proofHash=null; pending=null; leases.Clear(); replies.Clear(); } }
        private void Notify()
        { if (changed!=null && !dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(changed); }
        private MediaPcPairStatus Pair(string status)
        { return new MediaPcPairStatus { Status=status, PcId=PcId, PcName=PcName }; }
        private MediaPcState Empty(string status)
        { return new MediaPcState { PcId=PcId, PcName=PcName, InstanceId=InstanceId, Status=status }; }

        private async Task<T> OnUi<T>(Func<Task<T>> call, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var operation=dispatcher.InvokeAsync(call, DispatcherPriority.Normal, token);
            return await (await operation.Task.ConfigureAwait(false)).ConfigureAwait(false);
        }
        private MediaPcState Snapshot()
        {
            var music=current();
            var state=music==null ? Empty("disabled") : music.MediaPcSnapshot();
            state.PcId=PcId; state.PcName=PcName; state.InstanceId=InstanceId;
            return state;
        }
        private MediaPcState Grant(string id, string hash, MediaPcState state)
        {
            lock(gate)
            {
                if (!IsAuth(id, hash)) return Empty("unavailable");
                Expire();
                if (!state.Available || state.Status!="ready" || state.SessionId.Length==0) return state;
                List<Lease> list;
                if (!leases.TryGetValue(id,out list)) leases.Add(id,list=new List<Lease>());
                // At most 32 leases/client, multiple state reads do not invalidate a recent token.
                if (list.Count>=32) return Empty("busy");
                var lease=new Lease { Token=MediaPcWire.RandomToken(), Session=state.SessionId, Revision=state.Revision, Until=MediaPcWire.After(5) };
                list.Add(lease); state.StateToken=lease.Token;
                return state;
            }
        }
        internal sealed class HttpResult
        {
            internal int Code;
            internal byte[] Body;
        }
        private static HttpResult Json<T>(int status,T body) { return new HttpResult {Code=status,Body=MediaPcWire.Encode(body)}; }
        internal static HttpResult Error(int status,string reason) { return Json(status,new MediaPcError {Error=reason}); }

        internal async Task<HttpResult> Route(string method,string path,string clientId,string credential,byte[] body,CancellationToken token)
        {
            try
            {
                if (path==MediaPcWire.Prefix+"/pair/start" && method=="POST")
                {
                    var j=MediaPcWire.Object(body,new[]{"proof","clientId","clientName","credential"},new string[0]);
                    string proof=MediaPcWire.Value(j,"proof"), id=MediaPcWire.Value(j,"clientId"), label=MediaPcWire.Value(j,"clientName"), secret=MediaPcWire.Value(j,"credential");
                    if (!MediaPcWire.IsUuid(id) || !MediaPcWire.IsToken(proof) || !MediaPcWire.IsToken(secret) ||
                        label.Length<1 || label.Length>64 || MediaPcWire.Label(label,64)!=label) return Error(400,"invalid");
                    lock(gate)
                    {
                        Expire();
                        if (stopped || !MediaPcWire.EqualHash(proofHash,MediaPcWire.TokenHash(proof))) return Error(401,"unauthorized");
                        if (pending!=null && pending.Status=="pending") return Error(429,"busy");
                        long decisionUntil=proofUntil; proofHash=null; proofUntil=0;
                        if (store.Identity.Phones.Count>=8 && !store.Identity.Phones.Any(x=>x.Id==id)) return Json(200,Pair("denied"));
                        pending=new Pending { Id=id, Name=label, Hash=MediaPcWire.TokenHash(secret), Status="pending", Until=decisionUntil };
                    }
                    Notify(); return Json(200,Pair("pending"));
                }
                if (!MediaPcWire.IsUuid(clientId) || !MediaPcWire.IsToken(credential)) return Error(401,"unauthorized");
                string hash=MediaPcWire.TokenHash(credential);
                lock(gate)
                {
                    Expire();
                    if (path==MediaPcWire.Prefix+"/pair/status" && method=="GET")
                    {
                        if (IsAuth(clientId,hash)) return Json(200,Pair("accepted"));
                        if (pending!=null && pending.Id==clientId && MediaPcWire.EqualHash(pending.Hash,hash)) return Json(200,Pair(pending.Status));
                        return Error(401,"unauthorized");
                    }
                    if (!IsAuth(clientId,hash)) return Error(401,"unauthorized");
                }
                if (path==MediaPcWire.Prefix+"/state" && method=="GET")
                {
                    var state=await OnUi(()=>Task.FromResult(Snapshot()),token).ConfigureAwait(false);
                    return Json(200,Grant(clientId,hash,state));
                }
                if (path!=MediaPcWire.Prefix+"/command" || method!="POST") return Error(404,"unavailable");
                var obj=MediaPcWire.Object(body,new[]{"requestId","pcId","instanceId","sessionId","revision","stateToken","action"},new[]{"playing"});
                string rid=MediaPcWire.Value(obj,"requestId"), pc=MediaPcWire.Value(obj,"pcId"), instance=MediaPcWire.Value(obj,"instanceId"),
                    session=MediaPcWire.Value(obj,"sessionId"), revision=MediaPcWire.Value(obj,"revision"), leaseToken=MediaPcWire.Value(obj,"stateToken"), action=MediaPcWire.Value(obj,"action");
                long value;
                bool playing=obj.ContainsKey("playing") && obj["playing"]=="true";
                if (!MediaPcWire.IsUuid(rid)||!MediaPcWire.IsUuid(pc)||!MediaPcWire.IsUuid(instance)||!MediaPcWire.IsUuid(session)||
                    !MediaPcWire.IsToken(leaseToken)||!Int64.TryParse(revision,NumberStyles.None,CultureInfo.InvariantCulture,out value)||value<1||
                    value.ToString(CultureInfo.InvariantCulture)!=revision||
                    (action!="setPlaying"&&action!="previous"&&action!="next")||obj.ContainsKey("playing")!=(action=="setPlaying"))
                    return Error(400,"invalid");
                string key=clientId+"/"+rid;
                string result=null;
                bool ownsReply=false;
                Lease selected=null;
                lock(gate)
                {
                    Expire();
                    if (!IsAuth(clientId,hash)) return Error(401,"unauthorized");
                    Reply old;
                    if (replies.TryGetValue(key,out old)) result=old.Result ?? "busy";
                    else
                    {
                        if (replies.Count>=256) return Error(429,"busy");
                        replies.Add(key,new Reply {Until=MediaPcWire.After(15)}); ownsReply=true;
                        List<Lease> list;
                        if (pc==PcId && instance==InstanceId && leases.TryGetValue(clientId,out list))
                            selected=list.FirstOrDefault(l=>l.Token==leaseToken&&l.Session==session&&l.Revision==revision);
                        if (selected==null) result="stale";
                        else listRemove(clientId,selected);
                    }
                }
                if (result==null)
                {
                    try {
                        result=await OnUi(async delegate
                        {
                            bool allowed;
                            lock(gate) allowed=IsAuth(clientId,hash) && selected.Until>MediaPcWire.Now;
                            if (!allowed || token.IsCancellationRequested) return "stale";
                            var music=current(); if (music==null) return "unavailable";
                            return await music.MediaPcCommand(session,revision,action,playing,token);
                        },token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { result="failed"; }
                    catch { result="failed"; }
                }
                if (ownsReply) lock(gate) { Reply row; if (replies.TryGetValue(key,out row) && row.Result==null) row.Result=result; }
                token.ThrowIfCancellationRequested();
                var after=await OnUi(()=>Task.FromResult(Snapshot()),token).ConfigureAwait(false);
                return Json(200,new MediaPcCommandResult {Result=result,State=Grant(clientId,hash,after)});
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidDataException) { return Error(400,"invalid"); }
            catch (SerializationException) { return Error(400,"invalid"); }
            catch (XmlException) { return Error(400,"invalid"); }
            catch (DecoderFallbackException) { return Error(400,"invalid"); }
            catch (FormatException) { return Error(400,"invalid"); }
        }
        private void listRemove(string id,Lease lease)
        { List<Lease> list; if (leases.TryGetValue(id,out list)) list.Remove(lease); }
    }

    internal sealed class MediaPcServer : IDisposable
    {
        private readonly TcpListener listener;
        private readonly MediaPcProtocol protocol;
        private readonly X509Certificate2 cert;
        private readonly Func<bool> stillPrivate;
        private readonly Func<IPAddress,bool> localPeer;
        private readonly Action<string> testDiagnostic;
        private readonly CancellationTokenSource life=new CancellationTokenSource();
        private readonly SemaphoreSlim slots=new SemaphoreSlim(4);
        private readonly object gate=new object();
        private readonly List<TcpClient> active=new List<TcpClient>();
        private readonly System.Threading.Timer networkMonitor;
        private int disposed, checkingNetwork;
        private sealed class Request
        {
            internal string Method,Path,Client,Credential;
            internal byte[] Body;
        }
        // The internal overload is also used by disposable CI loopback tests:
        // production never supplies a loopback/address override or an allow-all callback.
        internal MediaPcServer(IPAddress address,int port,X509Certificate2 cert,MediaPcProtocol protocol,Func<bool> stillPrivate,Func<IPAddress,bool> localPeer,Action<string> testDiagnostic=null)
        {
            this.cert=cert; this.protocol=protocol; this.stillPrivate=stillPrivate; this.localPeer=localPeer; this.testDiagnostic=testDiagnostic;
            if (!stillPrivate()) throw new InvalidOperationException("Private network unavailable");
            listener=new TcpListener(address,port);
            listener.Server.ExclusiveAddressUse=true;
            listener.Start(4);
            networkMonitor=new System.Threading.Timer(delegate { CheckNetwork(); },null,1000,1000);
            Task.Run((Func<Task>)Accept);
        }
        private void CheckNetwork()
        {
            if (!Running || Interlocked.CompareExchange(ref checkingNetwork,1,0)!=0) return;
            try { if (!stillPrivate()) Dispose(); }
            catch { Dispose(); }
            finally { Interlocked.Exchange(ref checkingNetwork,0); }
        }
        internal bool Running { get { return Volatile.Read(ref disposed)==0; } }
        internal int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
        private async Task Accept()
        {
            while (Running)
            {
                TcpClient socket;
                try { socket=await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { if (Running) Dispose(); return; }
                if (!slots.Wait(0)) { socket.Close(); continue; }
                lock(gate)
                {
                    if (!Running) { socket.Close(); slots.Release(); return; }
                    active.Add(socket);
                }
                var client=socket;
                var worker = Task.Run(async delegate {
                    try { await Serve(client).ConfigureAwait(false); }
                    catch(Exception error) { Mark("closed "+error.GetType().Name+" 0x"+error.HResult.ToString("x8")); /* no remote payload, key or exception message */ }
                    finally { lock(gate) active.Remove(client); client.Close(); slots.Release(); }
                });
                GC.KeepAlive(worker);
            }
        }
        private void Mark(string stage) { if(testDiagnostic!=null) testDiagnostic(stage); }
        private async Task Serve(TcpClient socket)
        {
            if (!Running || DateTime.UtcNow>=cert.NotAfter.ToUniversalTime() || !stillPrivate() || !localPeer(((IPEndPoint)socket.Client.RemoteEndPoint).Address)) return;
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(life.Token))
            {
                deadline.CancelAfter(5000);
                using(deadline.Token.Register(delegate { try { socket.Close(); } catch {} }))
                using(var ssl=new SslStream(socket.GetStream(),false))
                {
                    Mark("TLS start");
                    await ssl.AuthenticateAsServerAsync(cert,false,SslProtocols.Tls12,false).ConfigureAwait(false);
                    Mark("TLS authenticated");
                    Request r=null;
                    try { r=await ReadRequest(ssl,deadline.Token).ConfigureAwait(false); }
                    catch(InvalidDataException) { }
                    if (r==null) { Mark("invalid HTTP"); await Respond(ssl,MediaPcProtocol.Error(400,"invalid"),deadline.Token).ConfigureAwait(false); return; }
                    if (!Running || !stillPrivate()) return;
                    Mark("HTTP parsed");
                    var response=await protocol.Route(r.Method,r.Path,r.Client,r.Credential,r.Body,deadline.Token).ConfigureAwait(false);
                    await Respond(ssl,response,deadline.Token).ConfigureAwait(false);
                    Mark("HTTP response sent "+response.Code);
                }
            }
        }
        private static async Task<Request> ReadRequest(Stream stream,CancellationToken token)
        {
            var header=new List<byte>(); var one=new byte[1];
            while(header.Count<MediaPcWire.MaxHeader)
            {
                if(await stream.ReadAsync(one,0,1,token).ConfigureAwait(false)!=1) throw new InvalidDataException();
                byte b=one[0]; if (b>127 || b<32 && b!=13 && b!=10 && b!=9) throw new InvalidDataException();
                header.Add(b); int n=header.Count;
                if(n>=4 && header[n-4]==13 && header[n-3]==10 && header[n-2]==13 && header[n-1]==10) break;
            }
            if(header.Count==MediaPcWire.MaxHeader) throw new InvalidDataException();
            string[] lines=Encoding.ASCII.GetString(header.ToArray()).Split(new[]{"\r\n"},StringSplitOptions.None);
            string[] first=lines[0].Split(' ');
            if(first.Length!=3 || first[2]!="HTTP/1.1" || (first[0]!="GET"&&first[0]!="POST") ||
                first[1].Length>64 || !first[1].StartsWith(MediaPcWire.Prefix+"/",StringComparison.Ordinal) ||
                first[1].Contains("?") || first[1].Contains("#") || first[1].Contains("%") || first[1].Contains("..")) throw new InvalidDataException();
            var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            for(int i=1;i<lines.Length-2;i++)
            {
                string line=lines[i]; int at=line.IndexOf(':');
                if(at<=0 || line[0]==' '||line[0]=='\t') throw new InvalidDataException();
                string key=line.Substring(0,at), value=line.Substring(at+1).Trim();
                if(key.Any(c=>!Char.IsLetterOrDigit(c)&&c!='-') || fields.ContainsKey(key)) throw new InvalidDataException();
                fields.Add(key,value);
            }
            if(!fields.ContainsKey("Host") || fields.ContainsKey("Transfer-Encoding") || fields.ContainsKey("Expect") || fields.ContainsKey("Upgrade")) throw new InvalidDataException();
            string length, type;
            int count=0; bool hasLength=fields.TryGetValue("Content-Length",out length);
            if(hasLength && (!Int32.TryParse(length,NumberStyles.None,CultureInfo.InvariantCulture,out count)||count<0||count>MediaPcWire.MaxRequestBody)) throw new InvalidDataException();
            if(first[0]=="GET"&&count!=0 || first[0]=="POST"&&(!hasLength||count==0||!fields.TryGetValue("Content-Type",out type)||
                (!String.Equals(type,"application/json",StringComparison.OrdinalIgnoreCase) && !String.Equals(type,"application/json; charset=utf-8",StringComparison.OrdinalIgnoreCase) && !String.Equals(type,"application/json;charset=utf-8",StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException();
            byte[] body=new byte[count]; int read=0;
            while(read<count)
            {
                int n=await stream.ReadAsync(body,read,count-read,token).ConfigureAwait(false);
                if(n==0) throw new InvalidDataException(); read+=n;
            }
            string auth,id; fields.TryGetValue("Authorization",out auth); fields.TryGetValue(MediaPcWire.ClientHeader,out id);
            string secret=auth!=null&&auth.StartsWith("Bearer ",StringComparison.Ordinal)?auth.Substring(7):null;
            return new Request { Method=first[0],Path=first[1],Client=id,Credential=secret,Body=body };
        }
        private static async Task Respond(Stream s,MediaPcProtocol.HttpResult response,CancellationToken token)
        {
            if(response.Body==null || response.Body.Length>MediaPcWire.MaxResponseBody) throw new InvalidDataException();
            string reason=response.Code==200?"OK":response.Code==400?"Bad Request":response.Code==401?"Unauthorized":response.Code==404?"Not Found":response.Code==429?"Too Many Requests":"Error";
            byte[] header=Encoding.ASCII.GetBytes("HTTP/1.1 "+response.Code+" "+reason+"\r\nContent-Type: application/json; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: "+response.Body.Length+"\r\n\r\n");
            await s.WriteAsync(header,0,header.Length,token).ConfigureAwait(false);
            await s.WriteAsync(response.Body,0,response.Body.Length,token).ConfigureAwait(false);
            await s.FlushAsync(token).ConfigureAwait(false);
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0) return;
            protocol.Stop(); life.Cancel();
            if(networkMonitor!=null) networkMonitor.Dispose();
            try { listener.Stop(); } catch {}
            lock(gate) foreach(var s in active) try { s.Close(); } catch {}
        }
    }

}
