record Preset(string Title,int W,int H){
    public override string ToString()=>Title;
    public static readonly Preset[] All=[
        new("Automatic",0,0),new("Nest Hub  ·  1024 × 600",1024,600),new("Nest Hub Max  ·  1280 × 800",1280,800),
        new("HD  ·  1280 × 720",1280,720),new("Full HD  ·  1920 × 1080",1920,1080),
        new("1440p  ·  Experimental",2560,1440),new("4K  ·  Experimental",3840,2160)];
    public static Preset Auto(string model){
        var m=model.ToLowerInvariant();
        return m.Contains("nest hub")||m.Contains("home hub")?All[m.Contains("max")?2:1]:All[4];
    }
}
