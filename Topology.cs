using System.Runtime.InteropServices;
using System.ComponentModel;

// Supply all existing active paths intact and append only the HubDesk adapter.
// Windows chooses the output timing for the additional target.
static class Topology {
    [StructLayout(LayoutKind.Explicit,Size=72)]
    struct PathInfo {
        [FieldOffset(0)] public long Adapter;
        [FieldOffset(8)] public uint Source;
        [FieldOffset(12)] public uint SourceMode;
        [FieldOffset(20)] public long TargetAdapter;
        [FieldOffset(28)] public uint Target;
        [FieldOffset(32)] public uint TargetMode;
        [FieldOffset(40)] public uint Rotation;
        [FieldOffset(44)] public uint Scaling;
        [FieldOffset(48)] public uint Numerator;
        [FieldOffset(52)] public uint Denominator;
        [FieldOffset(56)] public uint ScanLine;
        [FieldOffset(60)] public int Available;
        [FieldOffset(68)] public uint Flags;
    }
    [StructLayout(LayoutKind.Explicit,Size=64)]
    struct ModeInfo {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Id;
        [FieldOffset(8)] public long Adapter;
        [FieldOffset(16)] public int Width;
        [FieldOffset(20)] public int Height;
        [FieldOffset(24)] public int Format;
        [FieldOffset(28)] public int X;
        [FieldOffset(32)] public int Y;
    }
    [StructLayout(LayoutKind.Sequential,Pack=4,CharSet=CharSet.Unicode)]
    struct NameInfo {
        public uint Type,Size;
        public long Adapter;
        public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Name;
    }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags,out uint pc,out uint mc);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags,ref uint pc,[Out] PathInfo[] paths,ref uint mc,[Out] ModeInfo[] modes,nint topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref NameInfo name);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint pc,PathInfo[] paths,uint mc,ModeInfo[] modes,uint flags);
    static string Name(PathInfo path,bool adapter){
        var name=new NameInfo{Type=adapter?4u:1u,Size=adapter?276u:84u,Adapter=path.Adapter,Id=adapter?0:path.Source};
        return DisplayConfigGetDeviceInfo(ref name)==0?name.Name:"";
    }
    static void Check(int code){if(code!=0)throw new Win32Exception(code);}
    public static void Extend(Output output,Rectangle rect){
        const uint All=1,Active=1,UseSupplied=0x20,Validate=0x40,Apply=0x80,Save=0x200;
        Check(GetDisplayConfigBufferSizes(All,out uint count,out uint modeCount));
        var paths=new PathInfo[count];
        var modes=new ModeInfo[modeCount+1];
        Check(QueryDisplayConfig(All,ref count,paths,ref modeCount,modes,0));
        var active=paths.Take((int)count).Where(p=>(p.Flags&Active)!=0).ToList();
        var candidates=paths.Take((int)count).Where(p=>p.Available!=0&&(p.Flags&Active)==0)
            .Where(p=>Name(p,true).Contains(@"#HUBDESKDISPLAY#0000#",StringComparison.OrdinalIgnoreCase)||
                Name(p,false).Equals(output.Name,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(candidates.Length!=1||active.Count==0||Displays.Owned()!=output)
            throw new Exception("Windows did not report a unique HubDesk display path.");
        var next=candidates[0];
        next.Flags=Active;
        next.Rotation=1;next.Scaling=128;next.Numerator=0;next.Denominator=0;next.ScanLine=0;
        next.TargetMode=uint.MaxValue;next.SourceMode=modeCount;
        modes[modeCount++]=new(){Type=1,Id=next.Source,Adapter=next.Adapter,Width=rect.Width,Height=rect.Height,Format=4,X=rect.X,Y=rect.Y};
        active.Add(next);
        var attached=active.ToArray();
        Check(SetDisplayConfig((uint)attached.Length,attached,modeCount,modes,UseSupplied|Validate));
        Check(SetDisplayConfig((uint)attached.Length,attached,modeCount,modes,UseSupplied|Apply|Save));
    }
}
