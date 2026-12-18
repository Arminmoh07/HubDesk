using System.Runtime.InteropServices;

sealed class Fingers(Rectangle bounds, bool simulate = false) {
    [StructLayout(LayoutKind.Sequential)]
    struct Pointer {
        public uint type,id,frame,flags;
        public IntPtr source,window;
        public Point pixel,himetric,raw,rawMetric;
        public uint time,history;
        public int data;
        public uint keys;
        public ulong perf;
        public uint button;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Contact {
        public Pointer pointer;
        public uint flags,mask;
        public int left,top,right,bottom,rl,rt,rr,rb;
        public uint orientation,pressure;
    }
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool InitializeTouchInjection(uint count,uint feedback);
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool InjectTouchInput(uint count, [In] Contact[] contacts);
    static bool initialized;
    public static void Init() {
        if (!initialized && !(initialized=InitializeTouchInjection(10,1)))
            throw new Exception("Windows touch unavailable. Error "+Marshal.GetLastWin32Error());
    }
    readonly Dictionary<int, Point> active = new();
    public void Hold()=>Send(0,0);
    public Point Map(double x,double y) {
        if (!(x>=0 && x<=1 && y>=0 && y<=1)) throw new InvalidDataException();
        return new(bounds.Left+(int)Math.Round(x*(bounds.Width-1)),bounds.Top+(int)Math.Round(y*(bounds.Height-1)));
    }
    void Send(int changed,uint flag) {
        var contacts=active.Select(k=>{
            var p=k.Value;
            return new Contact {pointer=new Pointer {type=2,id=(uint)k.Key,flags=k.Key==changed?flag:0x20006,pixel=p},
                mask=7,left=p.X-2,top=p.Y-2,right=p.X+2,bottom=p.Y+2,orientation=90,pressure=512};
        }).ToArray();
        if(simulate || contacts.Length==0)return;
        for(int i=0;i<5;i++){
            if(InjectTouchInput((uint)contacts.Length,contacts))return;
            int error=Marshal.GetLastWin32Error();
            if(error!=21)throw new Exception("Touch injection error "+error);
            Thread.Sleep(2);
        }
        throw new Exception("Windows touch busy");
    }
    public void Apply(string kind,int id,double x,double y) {
        if(id<1 || id>10)throw new InvalidDataException();
        var p=Map(x,y);
        if(kind=="down" && active.TryAdd(id,p)){Send(id,0x10006);return;}
        if(!active.ContainsKey(id))throw new InvalidDataException();
        if(kind=="cancel"){Send(id,0x48000);active.Remove(id);return;}
        if(kind!="move" && kind!="up")throw new InvalidDataException();
        active[id]=p;
        Send(id,0x20006);
        if(kind=="up"){Send(id,0x40000);active.Remove(id);}
    }
    public void Clear(){
        foreach(var id in active.Keys.ToArray()){
            try{Send(id,0x48000);}catch{ }
            active.Remove(id);
        }
    }
}
