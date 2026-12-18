using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using System.Diagnostics;
using Microsoft.Win32;
using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using SelectionChangedEventArgs=System.Windows.Controls.SelectionChangedEventArgs;

namespace NativeUI;
public partial class Desk:Window {
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    Connection? connection;
    bool working,closing,stopping;
    int lastFrames;
    long lastBytes;
    readonly Stopwatch interval=new();
    string? lastDevice;
    const string Prefs=@"Software\HubDesk";
    Hub? Selected=>Devices.SelectedItem as Hub;
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd,int attr,ref int value,int size);
    public Desk(){
        InitializeComponent();
        MaxHeight=SystemParameters.WorkArea.Height;
        SourceInitialized+=(_,_)=>{int one=1;DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,20,ref one,4);};
        Closing+=(_,e)=>{
            closing=true;
            if(connection!=null){e.Cancel=true;Stop();}
        };
        Loaded+=async (_,_)=>await Search();
        timer.Tick+=(_,_)=>UpdateStats();
        try{
            using var prefs=Registry.CurrentUser.OpenSubKey(Prefs);
            lastDevice=prefs?.GetValue("Hub") as string;
            Mirror.IsChecked=prefs?.GetValue("Mirror") is 1;
            if(prefs?.GetValue("Rate") is int rate){
                if(rate==15)Low.IsChecked=true;
                if(rate==30)Medium.IsChecked=true;
            }
        }catch{}
        Describe();Controls();
    }
    void Save(Hub hub,Settings opt){
        try{
            using var prefs=Registry.CurrentUser.CreateSubKey(Prefs);
            prefs.SetValue("Rate",opt.Fps);prefs.SetValue("Hub",hub.Key);
            prefs.SetValue("Mirror",opt.Extend?0:1);
        }catch{}
    }
    void Controls(){
        bool idle=!working&&connection==null;
        Scan.IsEnabled=Devices.IsEnabled=SettingsPanel.IsEnabled=idle;
        Test.IsEnabled=idle&&Selected!=null;
        Action.IsEnabled=Test.IsEnabled||connection!=null&&!stopping;
        Action.Content=connection==null?"Connect":stopping?"Disconnecting…":connection.Live?.Frames>0?"Disconnect":"Cancel";
        Action.Background=connection==null?(Brush)Resources["Mint"]:Brushes.LightSalmon;
    }
    void Status(string status,string message,bool error=false){
        State.Text=status;Message.Text=message;
        Message.Foreground=error?Brushes.LightSalmon:Brushes.White;
        Signal.Fill=error?Brushes.LightSalmon:status=="Connected"?(Brush)Resources["Mint"]:Brushes.LightSteelBlue;
        Controls();
    }
    void Describe(){
        bool extend=Extend.IsChecked==true;
        ModeHelp.Text=extend?"Adds a screen for this session and removes it when you disconnect.":"Shows your main Windows display on the Hub without adding a screen.";
        var max=Selected?.Model.Contains("Max",StringComparison.OrdinalIgnoreCase)==true;
        Profile.Text=Selected==null?"Automatic resolution":Selected.Model+"   ·   "+(max?"1280 × 800":"1024 × 600");
    }
    void ModeChanged(object sender,RoutedEventArgs e)=>Describe();
    void SelectedHub(object sender,SelectionChangedEventArgs e){
        Describe();Controls();
        if(!working&&Selected!=null)Status("Ready","Ready to connect to "+Selected.Name+".");
    }
    async Task Search(){
        working=true;
        var key=Selected?.Key??lastDevice;
        Devices.ItemsSource=null;
        Empty.Visibility=Visibility.Visible;Empty.Text="Looking on your network…";
        Status("Scanning","Searching for nearby Nest Hubs…");
        try{
            var hubs=await Task.Run(()=>Discovery.Find(Connection.Addresses(),CancellationToken.None));
            Devices.ItemsSource=hubs;
            if(hubs.Length>0){
                Empty.Visibility=Visibility.Collapsed;
                Devices.SelectedItem=hubs.FirstOrDefault(h=>h.Key==key)??hubs[0];
                Status("Ready",DisplayDriver.State()=="available"&&Extend.IsChecked==true?
                    "Windows will ask once to install the bundled display driver.":"Ready to connect to "+Selected!.Name+".");
            }else{
                Empty.Text="No Nest Hubs found.";
                Status("No devices","Check that both devices are on the same home network and rescan.");
            }
        }catch(Exception e){Empty.Text="Discovery unavailable.";Status("Offline",e.Message,true);}
        finally{working=false;Controls();}
    }
    async void ScanClick(object sender,RoutedEventArgs e)=>await Search();
    async void TestClick(object sender,RoutedEventArgs e){
        if(Selected is not Hub hub)return;
        working=true;Status("Testing","Checking Cast without sharing your screen…");
        try{
            var check=await Connection.Check(hub,CancellationToken.None);
            Status(check.Connected?"Ready":"Check failed",check.Message,!check.Connected);
        }finally{working=false;Controls();}
    }
    void Stop(){
        if(stopping)return;
        stopping=true;Status("Disconnecting","Closing the viewer…");
        connection?.Disconnect();
    }
    async void ActionClick(object sender,RoutedEventArgs e){
        if(connection!=null){Stop();return;}
        if(working||Selected is not Hub hub)return;
        var opt=new Settings(Touch.IsChecked==true,Fast.IsChecked==true?60:Medium.IsChecked==true?30:15,
            hub.Model.Contains("Max",StringComparison.OrdinalIgnoreCase)?1280:1024,Extend.IsChecked==true);
        Save(hub,opt);
        var progress=new Progress<string>(s=>{
            if(connection==null)return;
            if(s=="Connected"&&!stopping){
                Status("Connected",opt.Extend?"Extended desktop active. Move a window with Win + Shift + ← or →.":"Mirroring your main display.");
            }else if(s!="Connected"){
                if(s.StartsWith("Disconnecting")||s.StartsWith("Removing"))stopping=true;
                Status(stopping?"Disconnecting":"Connecting",s);
            }
        });
        connection=new Connection(hub,opt,((IProgress<string>)progress).Report);
        lastFrames=0;lastBytes=0;interval.Restart();timer.Start();
        Status("Connecting","Contacting "+hub.Name+"…");
        try{
            await Task.Run(connection.Run);
            Status("Ready","Disconnected. Ready to connect again.");
        }catch(Exception ex){
            Status("Check connection",ex.GetBaseException() is System.ComponentModel.Win32Exception{NativeErrorCode:1223}?
                "Driver installation canceled. Retry or choose Mirror main.":ex.Message,true);
        }finally{
            timer.Stop();Stats.Text="DashCast  ·  Unencrypted local stream";
            connection=null;stopping=false;Controls();
            if(closing)Close();
        }
    }
    void UpdateStats(){
        if(connection?.Live is not Session session)return;
        var bytes=Interlocked.Read(ref session.Bytes);
        int frames=session.Frames;
        var seconds=Math.Max(.01,interval.Elapsed.TotalSeconds);
        Stats.Text=$"{session.Method}   ·   {session.Bounds.Width} × {session.Bounds.Height}   ·   {(frames-lastFrames)/seconds:F0} FPS   ·   {session.AckMs} ms return   ·   {(bytes-lastBytes)*8e-6/seconds:F1} Mbps   ·   {session.Events} inputs";
        lastFrames=frames;lastBytes=bytes;interval.Restart();
    }
    void About(object sender,RoutedEventArgs e){
        using var input=new StreamReader(typeof(Desk).Assembly.GetManifestResourceStream("HubDesk.vendor.Notices.txt")!);
        var text=new System.Windows.Controls.TextBox{
            Text="HubDesk 4.0 for Windows x64\n\nThe Hub loads a local viewer through DashCast. Use a trusted network. The stream and touch data are unencrypted. Exit HubDesk normally so Windows can detach the virtual screen.\n\n"+input.ReadToEnd(),
            TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=System.Windows.Controls.ScrollBarVisibility.Auto,
            Background=Background,Foreground=Foreground,IsReadOnly=true,Padding=new Thickness(18)};
        new Window{Title="HubDesk  •  About and licenses",Owner=this,Width=620,Height=480,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=text}.ShowDialog();
    }
#if DEBUG
    public void Preview(string file){
        Devices.ItemsSource=new[]{new Hub("preview","Office display","Google Nest Hub",System.Net.IPAddress.Parse("192.0.2.1"),System.Net.IPAddress.Loopback)};
        Empty.Visibility=Visibility.Collapsed;Devices.SelectedIndex=0;
        var root=(FrameworkElement)Content;
        root.Measure(new System.Windows.Size(838,606));root.Arrange(new Rect(0,0,838,606));root.UpdateLayout();
        var img=new RenderTargetBitmap(838,606,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        var bg=new System.Windows.Media.DrawingVisual();
        using(var dv=bg.RenderOpen()){dv.DrawRectangle(Background,null,new Rect(0,0,838,606));}
        img.Render(bg);
        img.Render(root);
        using var stream=File.Create(file);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));png.Save(stream);
    }
#endif
}
