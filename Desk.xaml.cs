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
        Resolution.ItemsSource=Preset.All; Resolution.SelectedIndex=0;
        Describe();Controls();
    }
    void Save(Hub hub,Settings opt){
        try{
            using var prefs=Registry.CurrentUser.CreateSubKey(Prefs);
            prefs.SetValue("Hub",hub.Key);
            using var device=prefs.CreateSubKey(hub.Key);
            device.SetValue("Rate",opt.Fps);
            device.SetValue("Preset",Resolution.SelectedIndex);
            device.SetValue("Hardware",opt.Hardware?1:0);
            device.SetValue("Mirror",opt.Extend?0:1);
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
        ModeHelp.Text=extend?"Adds a desktop for this session only.":"Fits your main screen inside the selected resolution.";
        var preset=Current();
        Profile.Text=$"{preset.W} × {preset.H}"+(preset.W>1920?"  ·  Experimental":"");
    }
    Preset Current()=>Resolution.SelectedItem is Preset p&&p.W>0?p:Preset.Auto(Selected?.Model??"");
    void ResolutionChanged(object sender,SelectionChangedEventArgs e){Describe();}
    void ModeChanged(object sender,RoutedEventArgs e)=>Describe();
    void SelectedHub(object sender,SelectionChangedEventArgs e){
        if(Selected is Hub hub){
            Touch.IsChecked=false;
            using var device=Registry.CurrentUser.OpenSubKey(Prefs+@"\"+hub.Key);
            Resolution.SelectedIndex=device?.GetValue("Preset") is int i&&i>=0&&i<Preset.All.Length?i:0;
            Hardware.IsChecked=device?.GetValue("Hardware") is not 0;
            if(device?.GetValue("Mirror") is 1)Mirror.IsChecked=true;else Extend.IsChecked=true;
            if(device?.GetValue("Rate") is 15)Low.IsChecked=true;
            else if(device?.GetValue("Rate") is 30)Medium.IsChecked=true;
            else Fast.IsChecked=true;
        }
        Describe();Controls();
        if(!working&&Selected!=null)Status("Ready","Ready to connect to "+Selected.Name+".");
    }
    async Task Search(){
        working=true;
        var key=Selected?.Key??lastDevice;
        Devices.ItemsSource=null;
        Empty.Visibility=Visibility.Visible;Empty.Text="Looking on your network…";
        Status("Scanning","Searching for nearby Cast displays…");
        try{
            var hubs=await Task.Run(()=>Discovery.Find(Connection.Addresses(),CancellationToken.None));
            Devices.ItemsSource=hubs;
            if(hubs.Length>0){
                Empty.Visibility=Visibility.Collapsed;
                Devices.SelectedItem=hubs.FirstOrDefault(h=>h.Key==key)??hubs[0];
                Status("Ready",DisplayDriver.State()=="available"&&Extend.IsChecked==true?
                    "Windows will ask once to install the bundled display driver.":"Ready to connect to "+Selected!.Name+".");
            }else{
                Empty.Text="No Cast displays found.";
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
            Current().W,Extend.IsChecked==true,Current().H,Hardware.IsChecked==true);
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
            if(ex.Message.StartsWith("Video playback"))Hardware.IsChecked=false;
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
        var (w,h)=Video.Size(session);
        var rate=session.Played>=0?session.Played+" decoded":$"{(frames-lastFrames)/seconds:F0} ack";
        Stats.Text=$"{session.Method}   ·   {w} × {h}   ·   {rate} FPS   ·   {session.AckMs} ms return   ·   {(bytes-lastBytes)*8e-6/seconds:F1} Mbps   ·   {session.Events} inputs";
        lastFrames=frames;lastBytes=bytes;interval.Restart();
    }
    void About(object sender,RoutedEventArgs e){
        using var input=new StreamReader(typeof(Desk).Assembly.GetManifestResourceStream("HubDesk.vendor.Notices.txt")!);
        var text=new System.Windows.Controls.TextBox{
            Text="HubDesk 5.1 for Windows x64\n\nThe display loads a local viewer through DashCast. Use a trusted network. The stream and touch data are unencrypted. Exit HubDesk normally so Windows can detach the virtual screen.\n\n"+input.ReadToEnd(),
            TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=System.Windows.Controls.ScrollBarVisibility.Auto,
            Background=Background,Foreground=Foreground,IsReadOnly=true,Padding=new Thickness(18)};
        new Window{Title="HubDesk  •  About and licenses",Owner=this,Width=620,Height=480,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=text}.ShowDialog();
    }
#if DEBUG
    public void Preview(string file){
        Devices.ItemsSource=new[]{new Hub("preview","Living room TV","Chromecast",System.Net.IPAddress.Parse("192.0.2.1"),System.Net.IPAddress.Loopback),new Hub("preview2","Kitchen display","Google Nest Hub",System.Net.IPAddress.Parse("192.0.2.2"),System.Net.IPAddress.Loopback)};
        Empty.Visibility=Visibility.Collapsed;Devices.SelectedIndex=0;
        var root=(FrameworkElement)Content;
        root.Measure(new System.Windows.Size(874,681));root.Arrange(new Rect(0,0,874,681));root.UpdateLayout();
        var img=new RenderTargetBitmap(874,681,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        var bg=new System.Windows.Media.DrawingVisual();
        using(var dv=bg.RenderOpen()){dv.DrawRectangle(Background,null,new Rect(0,0,874,681));}
        img.Render(bg);
        img.Render(root);
        using var stream=File.Create(file);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));png.Save(stream);
    }
#endif
}
