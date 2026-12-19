using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Diagnostics;

record Output(string Name, Rectangle Bounds, bool Primary, bool Active, bool Owned);

static class Displays {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Device {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Key;
    }
    // The fixed part of DEVMODEW. Driver-specific data is never requested.
    [StructLayout(LayoutKind.Explicit, Size=220)]
    struct Mode {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(168)] public int Bits;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(184)] public int Frequency;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string? name,uint index,ref Device dev,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool EnumDisplaySettingsEx(string name,int index,ref Mode mode,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int ChangeDisplaySettingsEx(string name,ref Mode mode,nint win,uint flags,nint param);
    const string Placement=@"Software\HubDesk\Display";
    static string? Key(){
        if(DisplayDriver.State()!="installed")return null;
        using var device=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\"+DisplayDriver.Instance);
        if(device?.GetValue("HardwareID") is not string[] ids || !ids.Contains(@"Root\MttVDD",StringComparer.OrdinalIgnoreCase))return null;
        using var settings=device.OpenSubKey("Device Parameters");
        return Guid.TryParse(settings?.GetValue("VideoID") as string,out var id)
            ? @"\Registry\Machine\System\CurrentControlSet\Control\Video\"+id.ToString("B")+@"\" : null;
    }
    public static Output[] List(){
        var key=Key();
        List<Output> result=[];
        for(uint i=0;i<128;i++){
            var d=new Device{Size=Marshal.SizeOf<Device>()};
            if(!EnumDisplayDevices(null,i,ref d,0))break;
            bool owned=key!=null&&d.Id.Equals(@"Root\MttVDD",StringComparison.OrdinalIgnoreCase)&&d.Key.StartsWith(key,StringComparison.OrdinalIgnoreCase);
            bool active=(d.Flags&1)!=0;
            var m=new Mode{Size=220};
            if(active&&!EnumDisplaySettingsEx(d.Name,-1,ref m,0))continue;
            if(active||owned)result.Add(new(d.Name,new(m.X,m.Y,m.Width,m.Height),(d.Flags&4)!=0,active,owned));
        }
        return result.ToArray();
    }
    public static Output? Owned()=>List().SingleOrDefault(d=>d.Owned);
    static void Guard(Output d){
        if(!d.Owned||d.Primary||!List().Any(p=>p.Active&&p.Primary&&!p.Owned))
            throw new InvalidOperationException("Your main screen is protected. Select a physical monitor as the primary display.");
    }
    static void Apply(Output d,ref Mode mode){
        Guard(d);
        var current=Owned();
        if(current==null||current.Name!=d.Name||current.Primary||current.Active!=d.Active)
            throw new InvalidOperationException("The display layout changed. Please retry.");
        var rc=ChangeDisplaySettingsEx(d.Name,ref mode,0,2,0); // CDS_TEST

        if(rc==0)rc=ChangeDisplaySettingsEx(d.Name,ref mode,0,1,0); // per-user setting
        if(rc!=0)throw new InvalidOperationException($"Windows rejected the display change ({rc}). Check Windows Display settings.");
    }
    static bool Adjacent(Rectangle a,Rectangle b)=>
        ((a.Right==b.Left||a.Left==b.Right) && a.Bottom>b.Top&&a.Top<b.Bottom)||
        ((a.Bottom==b.Top||a.Top==b.Bottom) && a.Right>b.Left&&a.Left<b.Right);
    public static Rectangle Place(Rectangle saved,int w,int h,Rectangle[] connected){
        var r=new Rectangle(saved.X,saved.Y,w,h);
        if(saved.Width>0 && connected.Any(o=>Adjacent(r,o))&&!connected.Any(o=>o.IntersectsWith(r)))return r;
        var right=connected.MaxBy(o=>o.Right);
        return new(right.Right,right.Top,w,h);
    }
    static void Remember(Rectangle bounds){
        try{
            using var key=Registry.CurrentUser.CreateSubKey(Placement);
            key.SetValue("X",bounds.X);key.SetValue("Y",bounds.Y);
            key.SetValue("Width",bounds.Width);key.SetValue("Height",bounds.Height);
        }catch(UnauthorizedAccessException){}
    }
    static Rectangle Recall(){
        using var key=Registry.CurrentUser.OpenSubKey(Placement);
        int N(string field)=>key?.GetValue(field) is int n ? n:0;
        return new(N("X"),N("Y"),N("Width"),N("Height"));
    }
    static void Enable(Output d,Rectangle saved,Preset preset){
        Guard(d);
        var modes=new List<Mode>();
        for(int i=0;i<2048;i++){
            var mode=new Mode{Size=220};
            if(!EnumDisplaySettingsEx(d.Name,i,ref mode,0))break;
            if(mode.Bits==32&&mode.Width>0&&mode.Height>0)modes.Add(mode);
        }
        if(modes.Count==0)throw new Exception("No video modes were reported by the HubDesk driver.");
        var best=modes.Where(m=>m.Width==preset.W&&m.Height==preset.H)
            .OrderBy(m=>Math.Abs(m.Frequency-60)).FirstOrDefault();
        if(best.Width==0)throw new IOException("Requested mode unavailable. Restart Windows after the driver upgrade or try a different preset.");
        var pos=Place(saved,best.Width,best.Height,List().Where(o=>o.Active).Select(o=>o.Bounds).ToArray());
        Topology.Extend(d,pos);
    }
    public static async Task<Output> Attach(Preset preset,CancellationToken ct,Rectangle? restore=null){
        if(Owned() is {Active:true} existing && (existing.Bounds.Width!=preset.W||existing.Bounds.Height!=preset.H))await Detach();
        var watch=Stopwatch.StartNew();
        bool requested=false;
        while(watch.ElapsedMilliseconds<12000){
            ct.ThrowIfCancellationRequested();
            var d=Owned();
            if(d!=null){
                Guard(d);
                if(d.Active&&d.Bounds.Width>0&&Screen.AllScreens.Any(s=>s.DeviceName==d.Name&&s.Bounds==d.Bounds)){
                    if(List().Any(s=>s.Active&&!s.Owned&&s.Bounds.IntersectsWith(d.Bounds)))
                        throw new Exception("The virtual screen is duplicated. Choose Extend in Windows Display settings.");
                    if(d.Bounds.Size!=new Size(preset.W,preset.H))throw new IOException("Windows selected a different resolution. Retry or choose another preset.");
                    return d;
                }
                if(!d.Active&&!requested&&watch.ElapsedMilliseconds>=400){
                    Enable(d,restore??Recall(),preset);
                    requested=true;
                }
            }
            await Task.Delay(160,ct);
        }
        throw new Exception("The HubDesk screen did not appear. No other screen was shared.");
    }
    public static async Task Detach(bool save=true){
        var d=Owned();
        if(d==null||!d.Active)return;
        Guard(d);
        if(save)Remember(d.Bounds);
        var off=new Mode{Size=220,Fields=0x20|0x80000|0x100000};
        Apply(d,ref off);
        for(int i=0;i<35;i++){
            if(Owned()?.Active!=true&&Screen.AllScreens.All(s=>s.DeviceName!=d.Name))return;
            await Task.Delay(140);
        }
        throw new Exception("Windows still shows the virtual screen. Disconnect it in Display settings.");
    }
}
