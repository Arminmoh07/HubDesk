using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Collections.Concurrent;
using System.Text;
using System.Buffers.Binary;
using System.Security.Cryptography;

record Hub(string Key,string Name,string Model,IPAddress Address,IPAddress Local,int Port=8009){
    public override string ToString()=>Name+" ("+Model+")";
}
static class Discovery {
    public static bool IsDisplay(string model,string flags){
        if(model.Contains("group",StringComparison.OrdinalIgnoreCase))return false;
        if(ulong.TryParse(flags,out var capabilities)&&capabilities!=0)return (capabilities&1)!=0;
        return System.Text.RegularExpressions.Regex.IsMatch(model,@"nest hub|home hub|chromecast(?! audio)|television|\btv\b|projector|smart display|google tv streamer",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
    static readonly IPAddress Group=IPAddress.Parse("224.0.0.251");
    static readonly byte[] Query=[0,0,0,0,0,1,0,0,0,0,0,0,11,.."_googlecast"u8,4,.."_tcp"u8,5,.."local"u8,0,0,12,0,1];
    public static bool Private(IPAddress addr){
        var b=addr.GetAddressBytes();
        return b.Length==4&&(b[0]==10||b[0]==192&&b[1]==168||b[0]==172&&b[1]>=16&&b[1]<=31);
    }
    static string ReadName(byte[] packet, ref int offset){
        int pos=offset,after=-1;
        var names=new List<string>();
        for(int n=0;n<64;n++){
            int length=packet[pos++];
            if(length==0){offset=after<0?pos:after;return string.Join('.',names);}
            if(length>=192){
                int link=((length&63)<<8)|packet[pos++];
                if(link>=pos-2)throw new InvalidDataException();
                if(after<0)after=pos;
                pos=link;
            }else{
                if(length>63)throw new InvalidDataException();
                names.Add(Encoding.UTF8.GetString(packet,pos,length));pos+=length;
            }
        }
        throw new InvalidDataException();
    }
    public static Hub? Parse(byte[] data,IPAddress remote,IPAddress local){
        try{
            int p=0;
            ushort Number(){int i=p;p+=2;return BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i));}
            Number();
            if((Number()&0x800f)!=0x8000)return null;
            Hub? match=null;
            int questions=Number(),records=Number()+Number()+Number();
            if(questions>16||records>256)return null;
            while(questions-->0){ReadName(data,ref p);p+=4;}
            while(records-->0){
                var name=ReadName(data,ref p);
                int type=Number();Number();
                uint ttl=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));p+=4;
                int len=Number(),end=p+len;
                if(end>data.Length)return null;
                if(type==16 && ttl>0 && name.EndsWith("._googlecast._tcp.local",StringComparison.OrdinalIgnoreCase)){
                    var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    while(p<end){
                        int count=data[p++];
                        if(p+count>end)return null;
                        var item=Encoding.UTF8.GetString(data,p,count).Split('=',2);
                        if(item.Length==2)fields[item[0]]=item[1];
                        p+=count;
                    }
                    string model=fields.GetValueOrDefault("md","").Trim();
                    if(!IsDisplay(model,fields.GetValueOrDefault("ca","")))continue;
                    if(model.Length==0)model="Cast display";
                    var label=new string(fields.GetValueOrDefault("fn","").Where(c=>!char.IsControl(c)&&char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(80).ToArray()).Trim();
                    var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fields.GetValueOrDefault("id",name))))[..24];
                    match=new Hub(key,string.IsNullOrEmpty(label)?model:label,model,remote,local);
                }
                p=end;
            }
            return match;
        }catch(Exception ex)when(ex is ArgumentException or IndexOutOfRangeException or InvalidDataException){}
        return null;
    }
    public static async Task<Hub[]> Find(IPAddress[] ips,CancellationToken cancel){
        var found=new ConcurrentDictionary<string,Hub>();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(3400);
        var ct=limit.Token;
        var interfaces=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.SupportsMulticast)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Where(i=>ips.Contains(i.Address)&&Private(i.Address)).ToArray();
        if(interfaces.Length==0)throw new InvalidOperationException("No private IPv4 network found. Connect to your home network and reopen HubDesk.");
        int queries=0;
        async Task Scan(UnicastIPAddressInformation nic,bool multicast){
            try{
                var local=nic.Address;
                using var socket=new UdpClient(AddressFamily.InterNetwork);
                if(multicast){
                    socket.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
                    socket.Client.Bind(new IPEndPoint(IPAddress.Any,5353));
                    socket.JoinMulticastGroup(Group,local);
                }else socket.Client.Bind(new IPEndPoint(local,0));
                socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,local.GetAddressBytes());
                socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,255);
                var target=new IPEndPoint(Group,5353);
                var home=local.GetAddressBytes();
                var mask=nic.IPv4Mask.GetAddressBytes();
                async Task Receive(){
                    while(!ct.IsCancellationRequested){
                        var packet=await socket.ReceiveAsync(ct);
                        var addr=packet.RemoteEndPoint.Address;
                        if(packet.RemoteEndPoint.Port!=5353||!Private(addr)||ips.Contains(addr))continue;
                        var b=addr.GetAddressBytes();
                        if(Enumerable.Range(0,4).Any(i=>(b[i]&mask[i])!=(home[i]&mask[i])))continue;
                        var hub=Parse(packet.Buffer,addr,local);
                        if(hub!=null)found[addr.ToString()]=hub;
                    }
                }
                var read=Receive();
                try{
                    for(int i=0;i<3;i++){
                        await socket.SendAsync(Query,target,ct);
                        Interlocked.Increment(ref queries);
                        await Task.Delay(950,ct);
                    }
                }finally{await read;}
            }catch(Exception e)when(e is OperationCanceledException or SocketException or ObjectDisposedException){}
        }
        await Task.WhenAll(interfaces.SelectMany(n=>new[]{Scan(n,false),Scan(n,true)}));
        if(queries==0)throw new InvalidOperationException("Windows blocked discovery. Allow HubDesk on your private network and try again.");
        return found.Values.OrderBy(h=>h.Name).ToArray();
    }
}
