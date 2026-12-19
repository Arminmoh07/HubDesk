using System.Diagnostics;
using System.Security.Cryptography;

static class BundledEncoder {
    const string Digest="CCD1C79386CA4A9EDC71571EE52769B3AAE66618E8E284AE8FF74DBBB8BBD9EE";
    static FileStream? Verified(string path){
        FileStream file;
        try{file=File.OpenRead(path);}
        catch(FileNotFoundException){return null;}
        try{
            if(Convert.ToHexString(SHA256.HashData(file))==Digest)return file;
        }catch{file.Dispose();throw;}
        file.Dispose();
        return null;
    }

    // Keep the verified file open read-only until Windows has started the process.
    public static FileStream Open(){
        var root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrEmpty(root))throw new IOException("Local app data is unavailable.");
        var dir=Path.Combine(root,"HubDesk","Encoders",Digest[..16]);
        Directory.CreateDirectory(dir);
        var path=Path.Combine(dir,"ffmpeg.exe");
        var cached=Verified(path);
        if(cached!=null)return cached;
        var temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        using var source=typeof(BundledEncoder).Assembly.GetManifestResourceStream("HubDesk.vendor.ffmpeg.exe")
            ?? throw new InvalidDataException("Missing embedded FFmpeg.");
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                source.CopyTo(output);
            using(Verified(temp)??throw new InvalidDataException("Invalid embedded FFmpeg.")){}
            File.Move(temp,path,true);
        }finally{File.Delete(temp);}
        return Verified(path)??throw new InvalidDataException("FFmpeg cache verification failed.");
    }

    public static int Check(){
        using var file=Open();
        using var process=Process.Start(new ProcessStartInfo(file.Name,"-version"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
        })??throw new IOException("Could not start FFmpeg.");
        Console.WriteLine(process.StandardOutput.ReadToEnd().Split('\n')[0]);
        process.WaitForExit();
        return process.ExitCode;
    }
}
