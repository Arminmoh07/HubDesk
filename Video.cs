using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text;

// The only input to the encoder is the selected screen. No HTTP, config file
// or receiver-supplied text is accepted as an encoder argument.
sealed class Video : IDisposable {
    readonly Process proc;
    readonly NamedPipeServerStream input;
    readonly CancellationTokenSource done;
    readonly Task feeder;
    readonly string codec;
    readonly CancellationTokenRegistration registration;
    public readonly string Label;
    static FileStream? Prepare(){
        try{return BundledEncoder.Open();}
        catch(Exception e){Console.WriteLine("FFmpeg unavailable: "+e.Message);return null;}
    }
    static string[] Encoders()=>["nvenc","qsv","amf"];
    public static Video? Open(Session s,CancellationToken ct){
        using var binary=Prepare();
        if(binary==null)return null;
        foreach(var name in Encoders()){
            if(ct.IsCancellationRequested)break;
            Video? candidate=null;
            try{
                candidate=new Video(s,name,binary.Name,ct);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(3800);
                candidate.First=candidate.Fragment(limit.Token).GetAwaiter().GetResult();
                return candidate;
            }catch(Exception e){Console.WriteLine(name+": "+e.Message);candidate?.Dispose();}
        }
        return null;
    }
    public byte[] First=[];
    public static (int w,int h) Size(Session s){
        double scale=Math.Min(1,Math.Min((double)s.Opt.Width/s.Bounds.Width,(double)s.Opt.Height/s.Bounds.Height));
        return (Math.Max(2,(int)Math.Round(s.Bounds.Width*scale/2)*2),Math.Max(2,(int)Math.Round(s.Bounds.Height*scale/2)*2));
    }
    Video(Session s,string encoder,string executable,CancellationToken ct){
        codec=encoder;
        Label=encoder.ToUpperInvariant();
        var (w,h)=Size(s);
        int fps=s.Opt.Fps,rate=w>2560?36000:w>1920?20000:w>1280?11000:5500;
        var name="HubDesk-"+Guid.NewGuid().ToString("N");
        string options=encoder switch {
            "nvenc"=>"-preset p2 -tune ull -zerolatency 1 -rc cbr",
            "qsv"=>"-preset veryfast -async_depth 1 -look_ahead 0",
            _=>"-usage ultralowlatency -quality speed"
        };
        var command=$@"-nostdin -loglevel error -f rawvideo -pixel_format bgra -video_size {w}x{h} -framerate {fps} -probesize 32 -analyzeduration 0 -i \\.\pipe\{name} -an -vf format=nv12 -c:v h264_{encoder} {options} -profile:v high -bf 0 -g {fps/2} -b:v {rate}k -maxrate {rate}k -bufsize {rate/3}k -movflags +empty_moov+default_base_moof+frag_every_frame -flush_packets 1 -f mp4 pipe:1";
        input=new NamedPipeServerStream(name,PipeDirection.Out,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,0,w*h*4);
        done=CancellationTokenSource.CreateLinkedTokenSource(ct);
        proc=new Process{StartInfo=new ProcessStartInfo(executable,command){CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true}};
        try{proc.Start();}catch{input.Dispose();done.Dispose();proc.Dispose();throw;}
        proc.ErrorDataReceived+=(_,e)=>{if(e.Data!=null)Console.WriteLine(e.Data);};
        proc.BeginErrorReadLine();
        registration=done.Token.Register(()=>{try{if(!proc.HasExited)proc.Kill();}catch{}});
        feeder=Task.Factory.StartNew(()=>Feed(s,w,h,fps),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }
    void Feed(Session s,int w,int h,int fps){
        var ct=done.Token;
        try{
            input.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
            using var capture=new Capture(s.Bounds,w,h,true);
            using var clock=new Pacer(fps);
            while(!ct.IsCancellationRequested){
                clock.Wait();
                if(!Screen.AllScreens.Any(d=>d.DeviceName==s.Id&&d.Bounds==s.Bounds))break;
                capture.Write(input);
                s.Method=capture.Method+" / "+Label;
            }
        }catch(Exception e){if(!ct.IsCancellationRequested)Console.WriteLine(e.Message);}
        finally{done.Cancel();}
    }
    public async Task<byte[]> Fragment(CancellationToken ct){
        var src=proc.StandardOutput.BaseStream;
        using var buffer=new MemoryStream();
        byte[] header=new byte[8];
        while(true){
            await src.ReadExactlyAsync(header,ct);
            int size=BinaryPrimitives.ReadInt32BigEndian(header);
            if(size<8||buffer.Length+size>16777216)throw new InvalidDataException("Invalid MP4 fragment");
            buffer.Write(header);
            var offset=(int)buffer.Length;
            buffer.SetLength(offset+size-8);
            await src.ReadExactlyAsync(buffer.GetBuffer().AsMemory(offset,size-8),ct);
            buffer.Position=buffer.Length;
            if(Encoding.ASCII.GetString(header,4,4)=="mdat")return buffer.ToArray();
        }
    }
    public void Dispose(){
        done.Cancel();
        try{feeder.Wait(1800);}catch{}
        input.Dispose();registration.Dispose();proc.Dispose();done.Dispose();
    }
}
