using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Text;
using System.Text.Json;

// Minimal Cast v2 sender. The destination is always a local mDNS result.
// Cast devices present local certificates, not web PKI identities.
sealed class CastLink(Hub hub) : IDisposable {
    const string Receiver="urn:x-cast:com.google.cast.receiver", Connection="urn:x-cast:com.google.cast.tp.connection",
        Heartbeat="urn:x-cast:com.google.cast.tp.heartbeat", Dash="urn:x-cast:com.madmod.dashcast",
        Custom="urn:x-cast:com.hubdesk.stream", Root="receiver-0";
    public const string DashId="84912283";
    readonly TcpClient client=new(new IPEndPoint(hub.Local,0)){NoDelay=true};
    readonly string sender="sender-"+Guid.NewGuid().ToString("N")[..12];
    SslStream? tls;
    int sequence;
    string? session;
    static void Varint(Stream s,int i){
        while(i>=128){s.WriteByte((byte)((i&127)|128));i>>=7;}
        s.WriteByte((byte)i);
    }
    static int ReadInt(byte[] bytes,ref int p){
        int result=0;
        for(int shift=0;shift<=28 && p<bytes.Length;shift+=7){
            int b=bytes[p++];
            if(shift==28&&b>7)break;
            result|=(b&127)<<shift;
            if(b<128)return result;
        }
        throw new InvalidDataException("Malformed Cast message");
    }
    async Task Send(string dest,string ns,object obj,CancellationToken ct){
        using var buf=new MemoryStream();
        void Text(int tag,string value){
            var bytes=Encoding.UTF8.GetBytes(value);
            Varint(buf,(tag<<3)|2);Varint(buf,bytes.Length);buf.Write(bytes);
        }
        buf.Write(new byte[]{0,0,0,0,8,0});
        Text(2,sender);Text(3,dest);Text(4,ns);
        buf.WriteByte(40);buf.WriteByte(0);
        Text(6,JsonSerializer.Serialize(obj));
        var packet=buf.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(packet,packet.Length-4);
        await tls!.WriteAsync(packet,ct);
    }
    async Task<(string ns,JsonElement json)> Read(CancellationToken ct){
        var header=new byte[4];
        await tls!.ReadExactlyAsync(header,ct);
        int length=BinaryPrimitives.ReadInt32BigEndian(header);
        if(length<1||length>262144)throw new InvalidDataException("Invalid Cast frame size");
        var bytes=new byte[length];
        await tls.ReadExactlyAsync(bytes,ct);
        string ns="",text="";
        for(int p=0;p<length;){
            int tag=ReadInt(bytes,ref p);
            if((tag&7)==0){ReadInt(bytes,ref p);continue;}
            if((tag&7)!=2)throw new InvalidDataException("Unsupported Cast message");
            int count=ReadInt(bytes,ref p);
            if(count>length-p)throw new InvalidDataException("Invalid Cast payload size");
            if(tag==34)ns=Encoding.UTF8.GetString(bytes,p,count);
            if(tag==50)text=Encoding.UTF8.GetString(bytes,p,count);
            p+=count;
        }
        return (ns,JsonSerializer.Deserialize<JsonElement>(text.Length==0?"{}":text));
    }
    Task Join(string dest,CancellationToken ct)=>Send(dest,Connection,new {type="CONNECT",origin=new {},userAgent="HubDesk/5.1"},ct);
    public string Stage {get; private set;}="TCP";
    public static string Explain(string stage,Exception e){
        if(stage=="TCP"){
            return e switch {
                OperationCanceledException or SocketException{SocketErrorCode:SocketError.TimedOut} => "TCP 8009 timed out. Restart the display and retry. If another device also hangs, check your home network.",
                SocketException{SocketErrorCode:SocketError.ConnectionRefused} => "The display refused TCP 8009. Wait for Cast to finish starting, then retry.",
                SocketException{SocketErrorCode:SocketError.AccessDenied} => "Windows denied the connection. Check app permissions on the private network.",
                _ => "TCP connection failed. "+e.Message
            };
        }
        return stage+" failed. "+(e is OperationCanceledException?"The display timed out.":e.Message);
    }
    public async Task Open(CancellationToken ct,Action<string>? progress=null){
        await client.ConnectAsync(hub.Address,hub.Port,ct);
        Stage="TLS handshake";progress?.Invoke(Stage);
        tls=new SslStream(client.GetStream(),false,(_,cert,_,_)=>cert!=null);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=hub.Address.ToString()},ct);
        Stage="Cast connection";progress?.Invoke(Stage);
        await Join(Root,ct);
        Stage="Cast response";
    }
    static string? Field(JsonElement obj,string field)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(field,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    async Task<JsonElement> Receive(CancellationToken ct){
        while(true){
            var (ns,msg)=await Read(ct);
            string? type=Field(msg,"type");
            if(ns==Heartbeat&&type=="PING")await Send(Root,Heartbeat,new{type="PONG"},ct);
            if(ns==Connection&&type=="CLOSE"&&session==null)throw new IOException("The display closed its Cast connection.");
            if(ns==Receiver)return msg;
        }
    }
    public async Task<string> Availability(CancellationToken ct){
        await Send(Root,Receiver,new{type="GET_APP_AVAILABILITY",appId=new[]{DashId},requestId=++sequence},ct);
        while(true){
            var msg=await Receive(ct);
            if(msg.TryGetProperty("availability",out var list))return Field(list,DashId)??"Unknown";
            if(Field(msg,"type")=="INVALID_REQUEST")return "Unknown";
        }
    }
    public async Task Launch(string id,string url,string token,CancellationToken ct){
        Stage="Receiver launch";
        await Send(Root,Receiver,new{type="LAUNCH",appId=id,requestId=++sequence},ct);
        while(true){
            var msg=await Receive(ct);
            var kind=Field(msg,"type");
            if(kind is "LAUNCH_ERROR" or "INVALID_REQUEST")throw new IOException("The display declined to launch the receiver. Check its internet connection and retry.");
            if(kind!="RECEIVER_STATUS"||!msg.TryGetProperty("status",out var status)||!status.TryGetProperty("applications",out var apps))continue;
            foreach(var app in apps.EnumerateArray()){
                if(Field(app,"appId")!=id||Field(app,"transportId") is not string dest||Field(app,"sessionId") is not string sid)continue;
                session=sid;Stage="Viewer handoff";
                await Join(dest,ct);
                if(id==DashId)
                    await Send(dest,Dash,new{url=url+"#"+token,force=true,reload=false,reload_time=0,sessionId=sid,requestId=++sequence},ct);
                else await Send(dest,Custom,new{key=token,sessionId=sid,requestId=++sequence},ct);
                return;
            }
        }
    }
    public async Task Maintain(CancellationToken ct){
        var read=Receive(CancellationToken.None);
        try{
            while(!ct.IsCancellationRequested){
                var tick=Task.Delay(5000,ct);
                while(await Task.WhenAny(tick,read)==read){
                    var msg=await read;
                    if(Field(msg,"type")=="RECEIVER_STATUS"&&msg.TryGetProperty("status",out var status)&&status.TryGetProperty("applications",out var apps)&&!apps.EnumerateArray().Any(a=>Field(a,"sessionId")==session)){
                        session=null;return;
                    }
                    read=Receive(CancellationToken.None);
                }
                ct.ThrowIfCancellationRequested();
                await Send(Root,Heartbeat,new{type="PING"},ct);
            }
        }finally{_ = read.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);}
    }
    public async Task End(){
        if(session==null)return;
        using var timeout=new CancellationTokenSource(1000);
        try{await Send(Root,Receiver,new{type="STOP",sessionId=session,requestId=++sequence},timeout.Token);}catch{}
    }
    public void Dispose(){tls?.Dispose();client.Dispose();}
}
