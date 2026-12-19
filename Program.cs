global using System.IO;
using System.Net;

static class Program {
    [STAThread]
    public static int Main(string[] args){
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        try{
            if(args is ["--verify-encoder"])return BundledEncoder.Check();
            if(args is ["--display", "install" or "max" or "upgrade"])return DisplayDriver.Change(args[1]);
#if DEBUG
            if(args is ["--discover"]){
                foreach(var hub in Discovery.Find(Connection.Addresses(),CancellationToken.None).GetAwaiter().GetResult())Console.WriteLine(hub.Model+" "+Preset.Auto(hub.Model));
                return 0;
            }
            if(args is ["--peer",string mode])return TestConnection(mode).GetAwaiter().GetResult();
            if(args is ["--verify-display"])return TestDisplay().GetAwaiter().GetResult();
            if(args is ["--info"]){foreach(var d in Displays.List())Console.WriteLine(d);return 0;}
#endif
            using var single=new Mutex(true,@"Local\HubDesk.Desktop.v5",out bool created);
            if(!created){MessageBox.Show("HubDesk is already running.","HubDesk");return 0;}
            var app=new System.Windows.Application();
            var desk=new NativeUI.Desk();
#if DEBUG
            if(args is ["--render",string file]){desk.Preview(file);return 0;}
#endif
            return app.Run(desk);
        }catch(Exception e){
            if(args.Length==0)MessageBox.Show(e.Message,"HubDesk");
            Console.WriteLine(e);
            return e is System.ComponentModel.Win32Exception w?w.NativeErrorCode:1;
        }
    }
#if DEBUG
    static async Task<int> TestConnection(string mode){
        if(mode is "extend" or "stop" or "video" &&(DisplayDriver.State()!="installed" || Displays.Owned()?.Active!=false))throw new Exception("Requires a detached HubDesk screen");
        var physical=Displays.List().Where(d=>!d.Owned).ToArray();
        var peer=new Hub("mock","Studio","Google Nest Hub",IPAddress.Loopback,IPAddress.Loopback,48009);
        var conn=new Connection(peer,new Settings(false,60,1920,mode is "extend" or "stop" or "video",1080),Console.WriteLine);
        var task=conn.Run();
        if(mode=="stop"){
            for(int i=0;i<350 && !task.IsCompleted && (conn.Live?.Frames??0)<5;i++)await Task.Delay(50);
            conn.Disconnect();
        }
        if(mode=="cancel"){
            await Task.Delay(1000);
            conn.Disconnect();
        }
        try{await task.WaitAsync(TimeSpan.FromSeconds(50));}
        catch(IOException ex)when(ex.Message.StartsWith("The display disconnected")){Console.WriteLine("Remote disconnect");}
        finally{conn.Disconnect();}
        if(mode is "extend" or "stop" or "video" &&Displays.Owned()?.Active!=false)throw new Exception("Display cleanup failed");
        if(!physical.SequenceEqual(Displays.List().Where(d=>!d.Owned)))throw new Exception("Physical layout changed");
        Console.WriteLine("Session cleanup verified");return 0;
    }
    static async Task<int> TestDisplay(){
        var before=Displays.Owned()??throw new Exception("No HubDesk display");
        Console.WriteLine("Before: "+before);
        var physical=Displays.List().Where(d=>!d.Owned).ToArray();
        try{
            if(before.Active){
                await Displays.Detach();
                Console.WriteLine("Detached: "+Displays.Owned());
            }
            var after=await Displays.Attach(Preset.All[4],CancellationToken.None);
            Console.WriteLine("Reconnected: "+after);
            if(!after.Active||after.Primary||!after.Owned||after.Bounds.Width!=1920)throw new Exception("Unexpected virtual monitor placement");
        }finally{await Displays.Detach();}
        Console.WriteLine("Final: "+Displays.Owned());
        if(!physical.SequenceEqual(Displays.List().Where(d=>!d.Owned)))throw new Exception("Physical layout changed.");
        return 0;
    }
#endif
}
