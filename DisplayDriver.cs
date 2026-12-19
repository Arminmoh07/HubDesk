using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

static class DisplayDriver {
    internal const string Instance=@"ROOT\HUBDESKDISPLAY\0000",Hardware=@"Root\MttVDD";
    const string Options=@"SOFTWARE\MikeTheTech\VirtualDisplayDriver";
    const string Root=@"SYSTEM\CurrentControlSet\Enum\";
    const string Marker="HubDeskOwnedPath";
    const string Digest="9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066";
    static readonly Guid Display=new("4D36E968-E325-11CE-BFC1-08002BE10318");
    static string Parent=>Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static string Prefix=>Path.Combine(Parent,"HubDesk-VDD-");
    [StructLayout(LayoutKind.Sequential)]
    struct Device {
        public int size;
        public Guid guid;
        public uint instance;
        public nint reserved;
    }
    [DllImport("setupapi.dll",SetLastError=true)] static extern nint SetupDiCreateDeviceInfoList(in Guid guid,nint window);
    [DllImport("setupapi.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool SetupDiCreateDeviceInfoW(nint list,string name,in Guid guid,string desc,nint window,uint flags,ref Device device);
    [DllImport("setupapi.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfoW(nint list,string id,nint window,uint flags,ref Device device);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiSetDeviceRegistryPropertyW(nint list,ref Device device,uint prop,byte[] bytes,int length);
    [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiCallClassInstaller(uint function,nint list,ref Device device);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(nint list);
    [DllImport("newdev.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool UpdateDriverForPlugAndPlayDevicesW(nint window,string hardware,string inf,uint flags,out bool reboot);


    static bool Exists(string name){
        using var k=Registry.LocalMachine.OpenSubKey(name);
        return k!=null;
    }
    static bool Owned(string? path)=>path!=null && path.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(path.Substring(Prefix.Length),"N",out _);
    static bool ExternalAdapter(){
        using var root=Registry.LocalMachine.OpenSubKey(Root+"ROOT");
        if(root==null)return false;
        foreach(var type in new[]{"DISPLAY","MTTVDD","UNKNOWN","SYSTEM"}){
            using var group=root.OpenSubKey(type);
            if(group==null)continue;
            foreach(var name in group.GetSubKeyNames()){
                using var node=group.OpenSubKey(name);
                if(node?.GetValue("HardwareID") is string[] ids && ids.Any(i=>i.Equals(Hardware,StringComparison.OrdinalIgnoreCase)||i.Equals("MttVDD",StringComparison.OrdinalIgnoreCase)))return true;
            }
        }
        return false;
    }
    public static string State(){
        try{
            using var cfg=Registry.LocalMachine.OpenSubKey(Options);
            var path=cfg?.GetValue(Marker) as string;
            if(Owned(path)&&Equals(cfg?.GetValue("VDDPATH"),path))return Exists(Root+Instance)?"installed":"partial";
            if(cfg!=null||Exists(Root+Instance)||Directory.Exists(@"C:\VirtualDisplayDriver")||ExternalAdapter())return "external";
            return "available";
        }catch{return "unknown";}
    }
    public static void Stage(string path,bool max){
        using var source=typeof(DisplayDriver).Assembly.GetManifestResourceStream("HubDesk.vendor.driver.zip")!;
        if(Convert.ToHexString(SHA256.HashData(source))!=Digest)throw new InvalidDataException("Driver checksum mismatch");
        source.Position=0;
        using var archive=new ZipArchive(source);
        foreach(string name in new[]{"MttVDD.dll","MttVDD.inf","MttVDD.cat"})
            archive.GetEntry(name)!.ExtractToFile(Path.Combine(path,name));
        using var xml=archive.GetEntry("vdd_settings.xml")!.Open();
        var doc=XDocument.Load(xml);
        var root=doc.Root!;
        root.Element("global")!.Remove();
        root.Descendants("fallback_width").Single().Value=max?"1280":"1024";
        root.Descendants("fallback_height").Single().Value=max?"800":"600";
        AddModes(root);
        using var file=File.Open(Path.Combine(path,"vdd_settings.xml"),FileMode.CreateNew,FileAccess.Write);
        doc.Save(file);
    }
    static void AddModes(XElement root){
        var modes=root.Element("resolutions")!;
        foreach(var p in Preset.All.Skip(1)){
            if(!modes.Elements("resolution").Any(r=>(int?)r.Element("width")==p.W&&(int?)r.Element("height")==p.H))
                modes.Add(new XElement("resolution",new XElement("width",p.W),new XElement("height",p.H),new XElement("refresh_rate",60)));
        }
    }
    static string Config(){
        using var cfg=Registry.LocalMachine.OpenSubKey(Options);
        var dir=cfg?.GetValue(Marker) as string;
        if(!Owned(dir)||State()!="installed"||File.GetAttributes(dir!).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Unknown adapter configuration.");
        return Path.Combine(dir!,"vdd_settings.xml");
    }
    public static bool NeedsModes(){
        var root=XDocument.Load(Config()).Root!;
        var count=root.Descendants("resolution").Count();
        AddModes(root);
        return count!=root.Descendants("resolution").Count();
    }
    static void Restart(){
        using var proc=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe"),"/restart-device "+Instance){UseShellExecute=false,CreateNoWindow=true})!;
        proc.WaitForExit();
        if(proc.ExitCode!=0)throw new IOException("Windows could not restart the virtual adapter.");
    }
    static int Upgrade(){
        if(!NeedsModes())return 0;
        if(Displays.Owned()?.Active!=false)throw new IOException("Disconnect the virtual screen before upgrading.");
        var file=Config();
        var doc=XDocument.Load(file);
        AddModes(doc.Root!);
        var suffix=Guid.NewGuid().ToString("N");
        string tmp=file+"."+suffix,backup=tmp+".bak";
        doc.Save(tmp);
        File.Replace(tmp,file,backup);
        try{Restart();}
        catch{File.Replace(backup,file,null);Restart();throw;}
        return 0;
    }
    static void ClearSettings(string path){
        if(!Owned(path))return;
        using(var cfg=Registry.LocalMachine.OpenSubKey(Options,true)){
            if(cfg==null||!Equals(cfg.GetValue(Marker),path)||!Equals(cfg.GetValue("VDDPATH"),path))return;
            cfg.DeleteValue("VDDPATH");
            cfg.DeleteValue(Marker);
            if(cfg.ValueCount==0 && cfg.SubKeyCount==0)Registry.LocalMachine.DeleteSubKey(Options,false);
        }
        if(!Directory.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return;
        foreach(var f in new[]{"MttVDD.dll","MttVDD.inf","MttVDD.cat","vdd_settings.xml"})File.Delete(Path.Combine(path,f));
        if(!Directory.EnumerateFileSystemEntries(path).Any())Directory.Delete(path);
    }
    static void Check(bool success){
        if(!success)throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public static int Change(string op){
        if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))return 5;
        if(op=="upgrade")return Upgrade();
        var dev=new Device{size=Marshal.SizeOf<Device>()};
        var list=SetupDiCreateDeviceInfoList(in Display,0);
        Check(list!=-1);
        try{
            var state=State();
            if(op=="remove"){
                if(state!="installed"&&state!="partial")return 13;
                if(state=="installed"){
                    Check(SetupDiOpenDeviceInfoW(list,Instance,0,0,ref dev));
                    Check(SetupDiCallClassInstaller(5,list,ref dev)); // DIF_REMOVE
                }
                using var cfg=Registry.LocalMachine.OpenSubKey(Options);
                var path=(string)cfg!.GetValue(Marker)!;
                cfg.Close();
                ClearSettings(path);
                return 0;
            }
            if(state!="available" || op is not ("install" or "max"))return 183;
            var dir=Prefix+Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(dir);
            bool registered=false;
            try{
                Stage(dir,op=="max");
                using(var cfg=Registry.LocalMachine.CreateSubKey(Options)){
                    if(cfg.ValueCount!=0)throw new InvalidOperationException("Driver configuration already exists.");
                    cfg.SetValue(Marker,dir);
                    cfg.SetValue("VDDPATH",dir);
                }
                Check(SetupDiCreateDeviceInfoW(list,Instance,in Display,"HubDesk virtual display",0,0,ref dev));
                var bytes=Encoding.Unicode.GetBytes(Hardware+"\0\0");
                Check(SetupDiSetDeviceRegistryPropertyW(list,ref dev,1,bytes,bytes.Length));
                Check(SetupDiCallClassInstaller(0x19,list,ref dev)); // DIF_REGISTERDEVICE
                registered=true;
                Check(UpdateDriverForPlugAndPlayDevicesW(0,Hardware,Path.Combine(dir,"MttVDD.inf"),0,out var reboot));
                return reboot?3010:0;
            }catch{
                if(!registered || SetupDiCallClassInstaller(5,list,ref dev))ClearSettings(dir);
                throw;
            }
        }finally{SetupDiDestroyDeviceInfoList(list);}
    }

    public static async Task Install(bool max,bool upgrade=false){
        using var process=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,upgrade?"--display upgrade":max?"--display max":"--display install"){
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory,WindowStyle=ProcessWindowStyle.Hidden
        })!;
        await process.WaitForExitAsync();
        if(process.ExitCode==3010)throw new Exception("Restart Windows to finish driver installation.");
        if(process.ExitCode!=0)throw new Exception($"Display setup failed (0x{process.ExitCode:X8}). "+new Win32Exception(process.ExitCode).Message);
    }
}
