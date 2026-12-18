global using System.IO;
using System.Net;

static class Program {
    [STAThread]
    public static int Main(string[] args){
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        try{
            if(args is ["--display", "install" or "max"])return DisplayDriver.Change(args[1]);
#if DEBUG
            if(args is ["--peer",string mode])return TestConnection(mode).GetAwaiter().GetResult();
            if(args is ["--verify-display"])return TestDisplay().GetAwaiter().GetResult();
            if(args is ["--info"]){foreach(var d in Displays.List())Console.WriteLine(d);return 0;}
#endif
            using var single=new Mutex(true,@"Local\HubDesk.Desktop.v4",out bool created);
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
        if(mode is "extend" or "stop" &&(DisplayDriver.State()!="installed" || Displays.Owned()?.Active!=false))throw new Exception("Requires a detached HubDesk screen");
        var physical=Displays.List().Where(d=>!d.Owned).ToArray();
        var peer=new Hub("mock","Studio","Google Nest Hub",IPAddress.Loopback,IPAddress.Loopback,48009);
        var conn=new Connection(peer,new Settings(false,60,1024,mode is "extend" or "stop"),Console.WriteLine);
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
        catch(IOException ex)when(ex.Message.StartsWith("The Hub disconnected")){Console.WriteLine("Remote disconnect");}
        finally{conn.Disconnect();}
        if(mode is "extend" or "stop" &&Displays.Owned()?.Active!=false)throw new Exception("Display cleanup failed");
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
            var after=await Displays.Attach(false,CancellationToken.None);
            Console.WriteLine("Reconnected: "+after);
            if(!after.Active||after.Primary||!after.Owned||before.Active&&after.Bounds!=before.Bounds)throw new Exception("Unexpected virtual monitor placement");
        }finally{await Displays.Detach();}
        Console.WriteLine("Final: "+Displays.Owned());
        if(!physical.SequenceEqual(Displays.List().Where(d=>!d.Owned)))throw new Exception("Physical layout changed.");
        return 0;
    }
#endif
}

