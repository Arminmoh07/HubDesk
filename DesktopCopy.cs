using Vortice.DXGI;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

sealed class DesktopCopy : IDisposable {
    readonly ID3D11Device device;
    readonly ID3D11DeviceContext context;
    readonly IDXGIOutputDuplication duplicate;
    readonly ID3D11Texture2D staging;
    readonly int[] columns,rows;
    bool initialized;

    public static DesktopCopy? Open(Rectangle b,int w,int h){
        using var factory=CreateDXGIFactory1<IDXGIFactory1>();
        var screen=Screen.AllScreens.First(x=>x.Bounds==b);
        for(uint a=0;factory.EnumAdapters1(a,out var adapter).Success;a++)
        using(adapter)
            for(uint i=0;adapter.EnumOutputs(i,out var output).Success;i++)
            using(output){
                if(output.Description.DeviceName!=screen.DeviceName)continue;
                using var source=output.QueryInterface<IDXGIOutput1>();
                return new DesktopCopy(adapter,source,b,w,h);
            }
        return null;
    }
    DesktopCopy(IDXGIAdapter1 adapter,IDXGIOutput1 source,Rectangle b,int w,int h){
        columns=Enumerable.Range(0,w).Select(x=>x*b.Width/w).ToArray();
        rows=Enumerable.Range(0,h).Select(y=>y*b.Height/h).ToArray();
        try{
            D3D11CreateDevice(adapter,DriverType.Unknown,DeviceCreationFlags.BgraSupport,new[]{FeatureLevel.Level_11_0,FeatureLevel.Level_10_1,FeatureLevel.Level_10_0},out device,out context).CheckError();
            duplicate=source.DuplicateOutput(device);
            staging=device.CreateTexture2D(new Texture2DDescription{
                Width=(uint)b.Width,Height=(uint)b.Height,ArraySize=1,MipLevels=1,Format=Format.B8G8R8A8_UNorm,
                SampleDescription=new SampleDescription(1,0),Usage=ResourceUsage.Staging,CPUAccessFlags=CpuAccessFlags.Read});
        }catch{Dispose();throw;}
    }
    public unsafe void Read(nint dest){
        var result=duplicate.AcquireNextFrame(initialized?0u:250u,out _,out var texture);
        if(result.Success){
            try{
                using(texture)
                using(var src=texture.QueryInterface<ID3D11Texture2D>()){
                    var desc=src.Description;
                    if(desc.Width!=staging.Description.Width || desc.Height!=staging.Description.Height)throw new NotSupportedException("Rotated desktop");
                    context.CopyResource(staging,src);
                    initialized=true;
                }
            }finally{duplicate.ReleaseFrame();}
        }else if(!initialized || result.Code!=unchecked((int)0x887A0027))result.CheckError();
        context.Map(staging,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None,out var map).CheckError();
        try{
            var dst=(uint*)dest;
            foreach(int y in rows){
                var line=(uint*)((byte*)map.DataPointer+y*map.RowPitch);
                foreach(int x in columns)*dst++=line[x];
            }
        }finally{context.Unmap(staging,0);}
    }
    public void Dispose(){staging?.Dispose();duplicate?.Dispose();context?.Dispose();device?.Dispose();}
}

