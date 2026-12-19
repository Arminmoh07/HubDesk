using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Diagnostics;

record Settings(bool Touch,int Fps,int Width,bool Extend=true,int Height=600,bool Hardware=true);
record InputEvent(string kind,int id,double x,double y);
record ConnectionCheck(bool Connected,string Message);
class Session(string id,Rectangle bounds,Settings opt){
    public readonly string Id=id;
    public readonly Rectangle Bounds=bounds;
    public readonly Settings Opt=opt;
    public volatile int Frames,Events,AckMs,Quality=74;
    public volatile int Played=-1;
    public long Bytes;
    public string Method="Starting";
}

// One session, one receiver. The Windows UI talks to this class directly.
// Only the selected Hub can request the receiver or claim the feed.
sealed class Connection(Hub hub, Settings opt, Action<string> progress) {
    readonly string token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    readonly CancellationTokenSource stop=new();
    readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource firstFrame=new(TaskCreationOptions.RunContinuationsAsynchronously);
    int claimed;
    public volatile Session? Live;
    public void Disconnect()=>stop.Cancel();
    public static IPAddress[] Addresses()=>NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.OperationalStatus==OperationalStatus.Up)
        .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address)
        .Where(a=>a.AddressFamily==AddressFamily.InterNetwork&&Discovery.Private(a)).Distinct().ToArray();

    public static async Task<ConnectionCheck> Check(Hub target,CancellationToken cancel){
        string stage="TCP";
        try{
            using var check=new CastLink(target);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(7000);
            await check.Open(timeout.Token,s=>stage=s);
            stage="Cast response";
            timeout.CancelAfter(5000);
            return (await check.Availability(timeout.Token)) switch {
                "APP_AVAILABLE"=>new(true,"Cast connected. DashCast is available."),
                "APP_UNAVAILABLE"=>new(false,"The display reports that DashCast is unavailable."),
                _=>new(true,"Cast connected. DashCast availability is unknown.")
            };
        }catch(Exception e){return new(false,CastLink.Explain(stage,e));}
    }
    static string Viewer(){
        using var reader=new StreamReader(typeof(Session).Assembly.GetManifestResourceStream("HubDesk.receiver.html")!);
        return reader.ReadToEnd();
    }
    WebApplication Server(int port){
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=AppContext.BaseDirectory,Args=[]});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>{
            k.Limits.MaxRequestBodySize=1024;
            k.Listen(hub.Local,port);
        });
        var app=builder.Build();
        app.UseWebSockets();
        app.Use(async(c,next)=>{
            c.Response.Headers.CacheControl="no-store";
            c.Response.Headers["X-Frame-Options"]="DENY";
            c.Response.Headers["Referrer-Policy"]="no-referrer";
            if(!hub.Address.Equals(c.Connection.RemoteIpAddress)||c.Request.Host.Value!=hub.Local+":"+port){
                c.Response.StatusCode=403;return;
            }
            await next();
        });
        app.MapGet("/receiver",()=>Results.Content(Viewer(),"text/html; charset=utf-8"));
        app.MapGet("/feed",Feed);
        return app;
    }
    async Task Feed(HttpContext c){
        if(!c.WebSockets.IsWebSocketRequest||c.Request.Headers.Origin!="http://"+c.Request.Host.Value){c.Response.StatusCode=403;return;}
        using var ws=await c.WebSockets.AcceptWebSocketAsync();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,c.RequestAborted);
        var ct=timeout.Token;
        var bytes=new byte[1024];
        async Task<string> Read(){
            var r=await ws.ReceiveAsync(new ArraySegment<byte>(bytes),ct);
            if(!r.EndOfMessage||r.MessageType!=WebSocketMessageType.Text)throw new InvalidDataException();
            return Encoding.UTF8.GetString(bytes,0,r.Count);
        }
        timeout.CancelAfter(5000);
        try{if(await Read()!=token||Interlocked.CompareExchange(ref claimed,1,0)!=0)return;}catch{return;}
        Exception? failure=null;
        try{
            timeout.CancelAfter(16000);viewerReady.TrySetResult();
            await sourceReady.Task.WaitAsync(ct);timeout.CancelAfter(6000);
            var s=Live!;
            var fingers=new Fingers(s.Bounds);
            var (width,height)=Video.Size(s);
            var allow=opt.Hardware;
            await ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {touch=s.Opt.Touch,allow,width,height})),WebSocketMessageType.Text,true,ct);
            var hello=await Read();
            bool video=hello=="avc"&&allow;
            if(!video&&hello!="ready")throw new IOException("The display could not start the viewer.");
            timeout.CancelAfter(18000);
            using var pump=new StreamPump(s,ws,timeout,video);
            var writer=Task.Factory.StartNew(pump.Run,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            try{
                while(!ct.IsCancellationRequested){
                    string msg=await Read();
                    ct.ThrowIfCancellationRequested();
                    if(!Screen.AllScreens.Any(d=>d.DeviceName==s.Id&&d.Bounds==s.Bounds))throw new IOException("Windows changed the screen layout.");
                    if(msg=="ack"){
                        pump.Ack();timeout.CancelAfter(6000);fingers.Hold();
                        firstFrame.TrySetResult();
                    }else if(msg.StartsWith("fps:")&&int.TryParse(msg[4..],out var rate)&&rate is >=0 and <=240){
                        s.Played=rate;Console.WriteLine(s.Method+" decoded FPS "+rate);
                    }else if(msg=="unsupported")throw new IOException("Video playback failed. Turn off GPU video and reconnect.");
                    else if(msg=="clear")fingers.Clear();
                    else if(opt.Touch){
                        var e=JsonSerializer.Deserialize<InputEvent>(msg)!;
                        fingers.Apply(e.kind,e.id,e.x,e.y);s.Events++;
                    }else throw new InvalidDataException();
                }
            }finally{
                timeout.Cancel();fingers.Clear();await writer;
            }
        }catch(Exception ex){
            if(!stop.IsCancellationRequested)failure=ex.Message.StartsWith("Video playback")?ex:new IOException(firstFrame.Task.IsCompleted?"The display disconnected.":"The display did not start video. "+ex.Message,ex);
        }finally{
            if(failure==null)finished.TrySetResult();else finished.TrySetException(failure);
        }
    }
    static async Task ObserveCast(CastLink cast,CancellationToken ct){
        // DashCast may release its control channel when navigating. The authenticated
        // socket and frame acknowledgments determine the actual viewer lifetime.
        try{await cast.Maintain(ct);}catch{}
    }
    public async Task Run(){
        var ct=stop.Token;
        bool manage=false;
        WebApplication? app=null;
        CastLink? cast=null;
        Task? maintenance=null;
        try{
            progress("Connecting to "+hub.Name+"…");
            if(opt.Touch)Fingers.Init();
            bool max=opt.Height==800;
            if(opt.Extend){
                var state=DisplayDriver.State();
                if(state=="available"||state=="installed"&&DisplayDriver.NeedsModes()){
                    if(state=="installed"&&Displays.Owned()?.Active!=false)throw new IOException("Disconnect the old virtual display before the one-time mode upgrade.");
                    progress("Approve the one-time Windows display driver installation.");
                    var verified=await Check(hub,ct);
                    ct.ThrowIfCancellationRequested();
                    if(!verified.Connected)throw new IOException(verified.Message);
                    await DisplayDriver.Install(max,state=="installed");
                    manage=true;
                }else if(state!="installed")throw new Exception("A different or incomplete virtual driver is present. Check Windows Display settings or select Mirror.");
            }
            ct.ThrowIfCancellationRequested();

            cast=new CastLink(hub);
            using(var open=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                open.CancelAfter(8000);
                try{await cast.Open(open.Token);}
                catch(Exception e)when(!ct.IsCancellationRequested){throw new IOException(CastLink.Explain(cast.Stage,e));}
            }
            for(int port=49326;port<=49330;port++){
                app=Server(port);
                try{await app.StartAsync(ct);break;}
                catch(IOException)when(port<49330){await app.DisposeAsync();app=null;}
            }
            progress("Opening the viewer…");
            using(var launch=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                launch.CancelAfter(18000);
                try{await cast.Launch(CastLink.DashId,app!.Urls.Single()+"/receiver",token,launch.Token);}
                catch(Exception e)when(!ct.IsCancellationRequested){throw new IOException(CastLink.Explain(cast.Stage,e));}
            }
            maintenance=ObserveCast(cast,ct);
            progress("Waiting for the display…");
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                wait.CancelAfter(25000);
                try{await viewerReady.Task.WaitAsync(wait.Token);}
                catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new IOException("The display could not reach the viewer. Allow HubDesk on private networks in Windows Firewall.");}
            }
            Output source;
            if(opt.Extend){
                progress("Extending your desktop…");
                manage=true;
                source=await Displays.Attach(new Preset("",opt.Width,opt.Height),ct);
            }else source=Displays.List().Single(d=>d.Primary&&d.Active);
            ct.ThrowIfCancellationRequested();
            Live=new Session(source.Name,source.Bounds,opt);
            Console.WriteLine($"Selected {source.Name} {source.Bounds.Width}x{source.Bounds.Height} owned={source.Owned}");
            sourceReady.TrySetResult();
            await Task.WhenAny(firstFrame.Task,finished.Task).WaitAsync(ct);
            if(firstFrame.Task.IsCompleted)progress("Connected");
            await finished.Task.WaitAsync(ct);
        }catch(Exception)when(ct.IsCancellationRequested){}
        finally{
            stop.Cancel();
            progress("Disconnecting…");
            try{
                if(maintenance!=null)await maintenance.WaitAsync(TimeSpan.FromSeconds(1));
                if(cast!=null)await cast.End();
            }catch{}finally{cast?.Dispose();}
            try{
                if(app!=null){
                    using var limit=new CancellationTokenSource(2500);
                    try{await app.StopAsync(limit.Token);}finally{await app.DisposeAsync();}
                }
            }finally{
                Live=null;
                if(manage){
                    progress("Removing the virtual screen…");
                    await Displays.Detach();
                }
            }
        }
    }
    readonly TaskCompletionSource viewerReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource sourceReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
}
