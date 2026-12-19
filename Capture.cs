using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

// One capture thread owns every GDI handle. The encoder writes directly into
// a pinned buffer which is reused only after the WebSocket write finishes.
sealed class Capture : IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public int size,width,height;
        public ushort planes,bpp;
        public uint compression,imageSize;
        public int xppm,yppm;
        public uint used,important;
    }
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window,nint dc);
    [DllImport("user32.dll")] static extern bool DrawIconEx(nint dc,int x,int y,nint icon,int w,int h,int frame,nint brush,int flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc,ref Header info,uint colors,out nint bits,nint section,uint offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll",SetLastError=true)] static extern bool StretchBlt(nint dst,int dx,int dy,int dw,int dh,nint src,int x,int y,int w,int h,uint rop);
    [DllImport("turbojpeg.dll")] static extern nint tjInitCompress();
    [DllImport("turbojpeg.dll")] static extern int tjDestroy(nint encoder);
    [DllImport("turbojpeg.dll")] static extern uint tjBufSize(int width,int height,int sub);
    [DllImport("turbojpeg.dll")] static extern int tjCompress2(nint encoder,nint pixels,int width,int pitch,int height,int format,ref nint output,ref uint size,int sub,int quality,int flags);

    DesktopCopy? gpu;
    public string Method=>gpu==null?"GDI":"DXGI";
    readonly nint desktop,dc,dib,old,pixels,jpeg;
    readonly int w,h;
    readonly Rectangle b;
    readonly byte[] data;
    GCHandle pin;
    public Capture(Rectangle bounds,int limit,int height,bool exact=false) {
        b=bounds;
        double scale=Math.Min(1,Math.Min((double)limit/b.Width,(double)height/b.Height));
        w=Math.Max(1,(int)Math.Round(b.Width*scale));
        h=Math.Max(1,(int)Math.Round(b.Height*scale));
        if(exact){w=limit;h=height;}
        try {
            desktop=GetDC(0);
            dc=CreateCompatibleDC(desktop);
            var header=new Header{size=40,width=w,height=-h,planes=1,bpp=32};
            dib=CreateDIBSection(desktop,ref header,0,out pixels,0,0);
            old=SelectObject(dc,dib);
            jpeg=tjInitCompress();
            if(desktop==0||dc==0||dib==0||pixels==0||old==0||jpeg==0)throw new Exception("Capture initialization failed");
            data=new byte[tjBufSize(w,h,2)];
            pin=GCHandle.Alloc(data,GCHandleType.Pinned);
            try{gpu=DesktopCopy.Open(b,w,h);}catch(Exception e){Console.WriteLine("Using GDI. "+e.Message);}
        }catch{Dispose();throw;}
    }
    void Draw(){
        if(gpu!=null){
            try{gpu.Read(pixels);}catch(Exception e){gpu.Dispose();gpu=null;Console.WriteLine("Using GDI. "+e.Message);}
        }
        if(gpu==null && !StretchBlt(dc,0,0,w,h,desktop,b.X,b.Y,b.Width,b.Height,0x00CC0020))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var p=Cursor.Position;
        if(b.Contains(p))DrawIconEx(dc,(p.X-b.X)*w/b.Width,(p.Y-b.Y)*h/b.Height,Cursors.Arrow.Handle,24,24,0,0,3);
        GdiFlush();
    }
    public unsafe void Write(Stream stream){
        Draw();
        stream.Write(new ReadOnlySpan<byte>((void*)pixels,w*h*4));
    }
    public ReadOnlyMemory<byte> Frame(int quality){
        Draw();
        var output=pin.AddrOfPinnedObject();
        uint size=(uint)data.Length;
        // TJPF_BGRX, TJSAMP_420, TJFLAG_NOREALLOC | TJFLAG_FASTDCT
        if(tjCompress2(jpeg,pixels,w,0,h,3,ref output,ref size,2,quality,3072)!=0)
            throw new Exception("JPEG compression failed");
        return data.AsMemory(0,checked((int)size));
    }
    public void Dispose(){
        gpu?.Dispose();
        if(pin.IsAllocated)pin.Free();
        if(jpeg!=0)tjDestroy(jpeg);
        if(old!=0)SelectObject(dc,old);
        if(dib!=0)DeleteObject(dib);
        if(dc!=0)DeleteDC(dc);
        if(desktop!=0)ReleaseDC(0,desktop);
    }
}

sealed class StreamPump(Session s,WebSocket ws,CancellationTokenSource lifetime,bool hardware) : IDisposable {
    readonly SemaphoreSlim slots=new(hardware?6:2,6);
    readonly ConcurrentQueue<long> sent=new();
    readonly Stopwatch time=Stopwatch.StartNew();
    public void Ack(){
        if(!sent.TryDequeue(out var started))throw new InvalidDataException();
        double elapsed=(time.ElapsedTicks-started)*1000d/Stopwatch.Frequency;
        s.Frames++;
        s.AckMs=s.Frames==1?(int)elapsed:(int)Math.Round(.85*s.AckMs+.15*elapsed);
        slots.Release();
    }
    public void Run(){
        var ct=lifetime.Token;
        try{
            if(hardware){
                using var video=Video.Open(s,ct);
                if(video!=null){
                    var frame=video.First;
                    while(!ct.IsCancellationRequested){
                        slots.Wait(ct);
                        sent.Enqueue(time.ElapsedTicks);
                        ws.SendAsync(frame.AsMemory(),WebSocketMessageType.Binary,true,ct).AsTask().GetAwaiter().GetResult();
                        Interlocked.Add(ref s.Bytes,frame.Length);
                        frame=video.Fragment(ct).GetAwaiter().GetResult();
                    }
                    return;
                }
                ws.SendAsync(System.Text.Encoding.UTF8.GetBytes("jpeg").AsMemory(),WebSocketMessageType.Text,true,ct).AsTask().GetAwaiter().GetResult();
            }
            using var timer=new Pacer(s.Opt.Fps);
            using var capture=new Capture(s.Bounds,s.Opt.Width,s.Opt.Height);
            while(!ct.IsCancellationRequested){
                slots.Wait(ct);
                timer.Wait();
                ct.ThrowIfCancellationRequested();
                long now=time.ElapsedTicks;
                if(s.Frames>0 && s.Frames%12==0){
                    if(s.AckMs>Math.Max(35,1800/s.Opt.Fps))s.Quality=Math.Max(46,s.Quality-5);
                    else if(s.AckMs<Math.Max(23,1200/s.Opt.Fps))s.Quality=Math.Min(82,s.Quality+2);
                }
                if(!Screen.AllScreens.Any(d=>d.DeviceName==s.Id && d.Bounds==s.Bounds))break;
                var frame=capture.Frame(s.Quality);
                s.Method=capture.Method+" / JPEG";
                sent.Enqueue(now);
                ws.SendAsync(frame,WebSocketMessageType.Binary,true,ct).AsTask().GetAwaiter().GetResult();
                Interlocked.Add(ref s.Bytes,frame.Length);
            }
        }finally{lifetime.Cancel();}
    }
    public void Dispose()=>slots.Dispose();
}
sealed class Pacer(int fps):IDisposable{
    [DllImport("kernel32.dll")] static extern SafeWaitHandle CreateWaitableTimerExW(nint attrs,nint name,uint flags,uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long due,int period,nint func,nint arg,bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeWaitHandle handle,uint ms);
    readonly SafeWaitHandle timer=CreateWaitableTimerExW(0,0,2,0x1F0003);
    readonly Stopwatch time=Stopwatch.StartNew();
    readonly long period=Stopwatch.Frequency/fps;
    long next;
    public void Wait(){
        long remaining=next-time.ElapsedTicks;
        if(remaining>0){
            long due=-Math.Max(1,remaining*10000000/Stopwatch.Frequency);
            if(!timer.IsInvalid&&SetWaitableTimer(timer,ref due,0,0,0,false))WaitForSingleObject(timer,100);
            else Thread.Sleep(TimeSpan.FromTicks(-due));
        }
        next=Math.Max(next+period,time.ElapsedTicks+period/2);
    }
    public void Dispose()=>timer.Dispose();
}
