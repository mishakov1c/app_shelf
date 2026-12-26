using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace AppShelf
{
    public static class MediaPcRemoteProbe
    {
        private static void Check(bool value,string label){if(!value)throw new Exception("PW010 "+label);}
        private sealed class Registration : IDisposable { public void Dispose(){} }
        private sealed class Fake : IMusicManager,IMusicSession
        {
            internal Action Changed,TrackChanged,PlaybackChanged;
            internal int Sends;
            internal bool Playing,Direct=true,Next=true,Previous=true,Refuse;
            internal TaskCompletionSource<bool> Hold;
            internal string Title="Synthetic track";
            public IDisposable Watch(Action changed){Changed=changed;return new Registration();}
            public IMusicSession Current(){return this;}
            public IDisposable Watch(Action playbackChanged,Action mediaChanged){PlaybackChanged=playbackChanged;TrackChanged=mediaChanged;return new Registration();}
            public MusicPlayback Playback(){return new MusicPlayback{Playing=Playing,PlayPause=true,Toggle=!Direct,Next=Next,Previous=Previous};}
            public Task<MusicTrack> TrackAsync(CancellationToken t){return Task.FromResult(new MusicTrack{Title=Title,Artist="Synthetic artist"});}
            public Task<bool> SendAsync(MusicCommand command,MusicPlayback p,CancellationToken token)
            {
                token.ThrowIfCancellationRequested(); Sends++;
                if(Refuse)return Task.FromResult(false);
                if(command==MusicCommand.PlayPause) { Playing=!p.Playing; if(PlaybackChanged!=null)PlaybackChanged(); }
                return Hold==null?Task.FromResult(true):Hold.Task;
            }
        }
        private static T Wait<T>(Task<T> task)
        {
            var watch=Stopwatch.StartNew();
            while(!task.IsCompleted)
            {
                if(watch.ElapsedMilliseconds>15000)throw new TimeoutException("PW010 CI operation timed out");
                var frame=new DispatcherFrame();
                var tick=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(20)};
                tick.Tick+=delegate{tick.Stop();frame.Continue=false;};tick.Start();Dispatcher.PushFrame(frame);
            }
            return task.GetAwaiter().GetResult();
        }
        private sealed class Response {internal int Code;internal string Body;}
        private static Response Request(int port,string pin,string method,string route,string id,string secret,string json)
        { return Wait(RequestAsync(port,pin,method,route,id,secret,json)); }
        private static Task<Response> RequestAsync(int port,string pin,string method,string route,string id,string secret,string json)
        {
            return Task.Run(delegate{
                using(var client=new TcpClient())
                {
                    client.ReceiveTimeout=10000;client.SendTimeout=10000;
                    client.Connect(IPAddress.Loopback,port);
                    using(var tls=new SslStream(client.GetStream(),false,
                        delegate(object sender,X509Certificate remote,X509Chain chain,SslPolicyErrors errors){
                            return remote!=null && MediaPcWire.EqualHash(pin,MediaPcWire.Hex(MediaPcWire.Sha(remote.GetRawCertData())));
                        }))
                    {
                        tls.AuthenticateAsClient("localhost",null,SslProtocols.Tls12,false);
                        byte[] body=MediaPcWire.Utf8.GetBytes(json??"");
                        string header=method+" "+MediaPcWire.Prefix+route+" HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n"+
                            (id==null?"":MediaPcWire.ClientHeader+": "+id+"\r\n")+(secret==null?"":"Authorization: Bearer "+secret+"\r\n")+
                            (json==null?"":"Content-Type: application/json; charset=UTF-8\r\nContent-Length: "+body.Length+"\r\n")+"\r\n";
                        var bytes=MediaPcWire.Utf8.GetBytes(header);tls.Write(bytes,0,bytes.Length); if(body.Length>0) tls.Write(body,0,body.Length);
                        tls.Flush();
                        var headerBytes=new List<byte>();
                        while(headerBytes.Count<8192)
                        {
                            int value=tls.ReadByte();if(value<0)throw new Exception("PW010 incomplete HTTP header");
                            headerBytes.Add((byte)value);int n=headerBytes.Count;
                            if(n>=4&&headerBytes[n-4]==13&&headerBytes[n-3]==10&&headerBytes[n-2]==13&&headerBytes[n-1]==10)break;
                        }
                        string raw=MediaPcWire.Utf8.GetString(headerBytes.ToArray());int length=-1;
                        foreach(string line in raw.Split(new[]{"\r\n"},StringSplitOptions.None))
                            if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=Int32.Parse(line.Substring(15).Trim());
                        Check(length>=0&&length<=8192,"HTTP response content-length");
                        byte[] data=new byte[length];int got=0;
                        while(got<length){int n=tls.Read(data,got,length-got);Check(n>0,"HTTP response body");got+=n;}
                        return new Response{Code=Int32.Parse(raw.Substring(9,3)),Body=MediaPcWire.Utf8.GetString(data)};
                    }
                }
            });
        }
        private static string PairJson(string proof,string id,string token)
        {return "{\"proof\":\""+proof+"\",\"clientId\":\""+id+"\",\"clientName\":\"Synthetic phone\",\"credential\":\""+token+"\"}";}
        private static MediaPcState State(Response r)
        {Check(r.Code==200,"HTTP state");return MediaPcWire.Decode<MediaPcState>(MediaPcWire.Utf8.GetBytes(r.Body));}
        private static string Command(MediaPcState s,string id,string action,bool? playing)
        {return "{\"requestId\":\""+id+"\",\"pcId\":\""+s.PcId+"\",\"instanceId\":\""+s.InstanceId+
            "\",\"sessionId\":\""+s.SessionId+"\",\"revision\":\""+s.Revision+"\",\"stateToken\":\""+s.StateToken+
            "\",\"action\":\""+action+"\""+(playing.HasValue?",\"playing\":"+(playing.Value?"true":"false"):"")+"}";}
        private static MediaPcCommandResult Result(Response r)
        {Check(r.Code==200,"HTTP result");return MediaPcWire.Decode<MediaPcCommandResult>(MediaPcWire.Utf8.GetBytes(r.Body));}
        private static void Pump(){Wait(Task.Delay(80).ContinueWith(t=>true));}
        public static void Run(string path,string syntheticUri)
        {
            var dispatcher=Dispatcher.CurrentDispatcher;
            var prior=SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            string pin,pc,id=MediaPcWire.Uuid(),secret=MediaPcWire.RandomToken(), secondId=MediaPcWire.Uuid(),second=MediaPcWire.RandomToken();
            try
            {
                var fake=new Fake();
                using(var music=new MusicController(dispatcher,delegate{Check(dispatcher.CheckAccess(),"music change always on Dispatcher");}))
                using(var store=new MediaPcStore(path))
                {
                    music.Start(t=>Task.FromResult<IMusicManager>(fake));Pump();
                    pin=store.Pin;pc=store.Identity.PcId;
                    var protocol=new MediaPcProtocol(store,dispatcher,()=>music,delegate{});
                    bool privateNetwork=true;
                    using(var server=new MediaPcServer(IPAddress.Loopback,0,store.Certificate,protocol,()=>privateNetwork,p=>IPAddress.IsLoopback(p),stage=>Console.WriteLine("PW010 synthetic phase: "+stage)))
                    {
                        int port=server.Port;
                        Console.WriteLine("PW010 synthetic wrong pin then valid pin");
                        bool wrongPin=false;
                        try { Request(port,new string('0',64),"GET","/state",id,secret,null); }
                        catch (AuthenticationException) {wrongPin=true;} catch(IOException){wrongPin=true;}
                        Check(wrongPin,"wrong certificate refused");
                        Check(Request(port,pin,"GET","/state",id,secret,null).Code==401,"unpaired state refused");
                        Console.WriteLine("PW010 synthetic pair and Windows user approval");
                        string proof=protocol.BeginPair();
                        var pair=Request(port,pin,"POST","/pair/start",null,null,PairJson(proof,id,secret));
                        Check(pair.Code==200 && pair.Body.Contains("pending"),"pair pending");
                        Check(Request(port,pin,"GET","/state",id,secret,null).Code==401,"pending cannot see metadata");
                        Check(protocol.PendingName=="Synthetic phone" && protocol.Approve(true),"explicit approve");
                        Check(Request(port,pin,"GET","/pair/status",id,secret,null).Body.Contains("accepted"),"pair status actual");
                        Check(Request(port,pin,"POST","/pair/start",null,null,PairJson(proof,secondId,second)).Code==401,"proof single use");
                        proof=protocol.BeginPair();Check(Request(port,pin,"POST","/pair/start",null,null,PairJson(proof,secondId,second)).Body.Contains("pending"),"second pair");
                        Check(protocol.Approve(true),"second explicit approve");
                        Console.WriteLine("PW010 synthetic authorized state and commands");
                        var first=State(Request(port,pin,"GET","/state",id,secret,null));var other=State(Request(port,pin,"GET","/state",secondId,second,null));
                        Check(first.Available && first.Status=="ready" && first.Title=="Synthetic track" && first.Revision==other.Revision && first.StateToken!=other.StateToken,"actual stable state + independent token");
                        var foreign=Result(Request(port,pin,"POST","/command",secondId,second,Command(first,MediaPcWire.Uuid(),"next",null)));
                        Check(foreign.Result=="stale" && fake.Sends==0,"lease cannot cross client IDs");
                        string req=MediaPcWire.Uuid(),body=Command(first,req,"setPlaying",true);
                        var result=Result(Request(port,pin,"POST","/command",id,secret,body));
                        Check(result.Result=="accepted" && result.State.Playing && fake.Sends==1,"actual explicit play");
                        var replay=Result(Request(port,pin,"POST","/command",id,secret,body));
                        Check(replay.Result=="accepted"&&fake.Sends==1,"duplicate not executed");
                        var stale=Result(Request(port,pin,"POST","/command",secondId,second,Command(other,MediaPcWire.Uuid(),"next",null)));
                        Check(stale.Result=="stale"&&fake.Sends==1,"other prior revision stale after playback");
                        var live=State(Request(port,pin,"GET","/state",id,secret,null));
                        var already=Result(Request(port,pin,"POST","/command",id,secret,Command(live,MediaPcWire.Uuid(),"setPlaying",true)));
                        Check(already.Result=="already"&&fake.Sends==1,"idempotent explicit state");
                        live=State(Request(port,pin,"GET","/state",id,secret,null));
                        Check(Result(Request(port,pin,"POST","/command",id,secret,Command(live,MediaPcWire.Uuid(),"next",null))).Result=="accepted"&&fake.Sends==2,"skip accepted");
                        live=State(Request(port,pin,"GET","/state",id,secret,null));fake.Title="Another synthetic source track";fake.TrackChanged();Pump();
                        Check(Result(Request(port,pin,"POST","/command",id,secret,Command(live,MediaPcWire.Uuid(),"previous",null))).Result=="stale"&&fake.Sends==2,"track change rejects obsolete command");
                        fake.Direct=false;var toggle=State(Request(port,pin,"GET","/state",id,secret,null));
                        Check(!toggle.Capabilities.PlayPause,"unsafe toggle-only capability hidden");
                        Check(Result(Request(port,pin,"POST","/command",id,secret,Command(toggle,MediaPcWire.Uuid(),"setPlaying",false))).Result=="unavailable"&&fake.Sends==2,"no global toggle on remote");
                        fake.Direct=true;fake.Refuse=true;live=State(Request(port,pin,"GET","/state",id,secret,null));
                        Check(Result(Request(port,pin,"POST","/command",id,secret,Command(live,MediaPcWire.Uuid(),"previous",null))).Result=="failed","provider rejection returned");
                        fake.Refuse=false;live=State(Request(port,pin,"GET","/state",id,secret,null));fake.Changed();Pump();
                        Check(Result(Request(port,pin,"POST","/command",id,secret,Command(live,MediaPcWire.Uuid(),"previous",null))).Result=="stale","source instance guard");
                        Check(Request(port,pin,"GET","/state",secondId,secret,null).Code==401,"credential can't switch IDs");
                        Check(Request(port,pin,"POST","/command",id,secret,"{\"requestId\":\"x\",\"requestId\":\"y\"}").Code==400,"duplicate keys rejected");
                        Check(Request(port,pin,"POST","/command",id,secret,new string('x',4097)).Code==400,"body bound");
                        live=State(Request(port,pin,"GET","/state",id,secret,null));
                        fake.Hold=new TaskCompletionSource<bool>();
                        int before=fake.Sends;
                        string concurrent=Command(live,MediaPcWire.Uuid(),"next",null);
                        var inflight=RequestAsync(port,pin,"POST","/command",id,secret,concurrent);
                        for(int i=0;i<30&&fake.Sends==before;i++)Pump();
                        Check(fake.Sends==before+1,"first command entered provider");
                        var duplicate=Result(Request(port,pin,"POST","/command",id,secret,concurrent));
                        Check(duplicate.Result=="busy" && fake.Sends==before+1,"concurrent duplicate not executed");
                        fake.Hold.SetResult(true);fake.Hold=null;
                        Check(Result(Wait(inflight)).Result=="accepted","original command result retained");
                        Check(Result(Request(port,pin,"POST","/command",id,secret,concurrent)).Result=="accepted"&&fake.Sends==before+1,"completed duplicate preserves original result");
                        live=State(Request(port,pin,"GET","/state",id,secret,null));Thread.Sleep(5300);
                        Check(Result(Request(port,pin,"POST","/command",id,secret,Command(live,MediaPcWire.Uuid(),"previous",null))).Result=="stale","lease TTL");
                        Check(protocol.Revoke(secondId) && Request(port,pin,"GET","/state",secondId,second,null).Code==401,"revocation");
                        string replacement=MediaPcWire.RandomToken();
                        proof=protocol.BeginPair();
                        Check(Request(port,pin,"POST","/pair/start",null,null,PairJson(proof,id,replacement)).Body.Contains("pending"),"same client re-pair pending");
                        Check(Request(port,pin,"GET","/state",id,replacement,null).Code==401 && protocol.Approve(true),"replacement requires explicit approval");
                        Check(Request(port,pin,"GET","/state",id,secret,null).Code==401 && Request(port,pin,"GET","/state",id,replacement,null).Code==200,"old credential revoked by re-pair");
                        secret=replacement;
                        privateNetwork=false; Thread.Sleep(1500);Check(!server.Running,"network profile loss closes listener");
                    }
                    // Local desktop controls must behave normally without
                    // a captured SynchronizationContext.
                    var savedContext=SynchronizationContext.Current;
                    try
                    {
                        SynchronizationContext.SetSynchronizationContext(null);
                        fake.Hold=new TaskCompletionSource<bool>();
                        int sent=fake.Sends;music.Send(MusicCommand.Next);
                        Check(music.Busy&&fake.Sends==sent+1,"local Send starts without context");
                        var hold=fake.Hold;Task.Run(delegate{hold.SetResult(true);}).Wait();
                        for(int i=0;i<30&&music.Busy;i++)Pump();
                        fake.Hold=null;
                        Check(!music.Busy&&!music.Failed,"local completion dispatched without context");
                    }
                    finally {SynchronizationContext.SetSynchronizationContext(savedContext);}
                    string encrypted=File.ReadAllText(path,MediaPcWire.Utf8);
                    Check(!encrypted.Contains(secret)&&!encrypted.Contains(second)&&!encrypted.Contains("Synthetic phone"),"DPAPI opaque storage");
                }
                using(var reopened=new MediaPcStore(path))
                    Check(reopened.Pin==pin&&reopened.Identity.PcId==pc&&reopened.Identity.Phones.Count==1&&reopened.Identity.Phones[0].CredentialHash==MediaPcWire.TokenHash(secret),"local identity persistence");
                Check(MediaPcWire.SameSubnet(IPAddress.Parse("192.168.1.10"),IPAddress.Parse("192.168.1.199"),IPAddress.Parse("255.255.255.0")),"private same subnet");
                Check(!MediaPcWire.SameSubnet(IPAddress.Parse("192.168.1.10"),IPAddress.Parse("192.168.2.1"),IPAddress.Parse("255.255.255.0")),"different subnet rejected");
                var privateInterfaces=MediaPcInterface.PrivateInterfaces();
                Check(privateInterfaces.TrueForAll(n=>MediaPcWire.IsPrivate(n.Address)&&MediaPcWire.SameSubnet(n.Address,n.Address,n.Mask)),"native NLM private addresses only");
                Check(MediaPcWire.Label(" A\u202e\tB\u2066 ",64)=="A B","format/whitespace normalized");
                foreach(byte[] malformed in new[]{new byte[]{0xff,0xfe,0x7b,0x00,0x7d,0x00},new byte[]{0xef,0xbb,0xbf,0x7b,0x7d},new byte[]{0x7b,0xff,0x7d}}) {
                    bool rejected=false; try { MediaPcWire.Object(malformed,new string[0],new string[0]); } catch(InvalidDataException){rejected=true;} catch(System.Text.DecoderFallbackException){rejected=true;}
                    Check(rejected,"strict UTF8 only");
                }
                Check(!MediaPcWire.IsUuid("00000000-0000-0000-0000-000000000000"),"nil UUID denied");
                Check(!MediaPcWire.IsPrivate(IPAddress.Parse("8.8.8.8"))&&!MediaPcWire.IsPrivate(IPAddress.Loopback),"external/loopback production denied");
                using(var qr=MediaPcQr.Bitmap(syntheticUri))
                    qr.Save(Path.Combine(Path.GetDirectoryName(path),"synthetic-qr.png"),System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine("PASS PW010: actual TLS loopback, pinned leaf, encrypted local identity, approval/revoke, leases, replay, stale source and capability checks; synthetic players only.");
            }
            finally { SynchronizationContext.SetSynchronizationContext(prior); }
        }
    }
}
