using System.Diagnostics;
using Microsoft.Win32;

namespace Workspace;

internal sealed partial class TodayClient():Client(40,"today","Today",Color.FromArgb(0,125,116))
{
    const string Uninstall=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\23fbbc54-735e-5753-a1fb-1d2e3089594e";
    internal override bool AlignContent=>true;
    internal override string RenderLayerClass=>"Intermediate D3D Window";

    static string? InstallDir(){
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}){
            try{
                using var key=hive.OpenSubKey(Uninstall);
                if(key?.GetValue("InstallLocation") is string dir && Path.IsPathFullyQualified(dir)
                    && File.Exists(Path.Combine(dir,"TodayCN.exe")))return dir;
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        }
        return null;
    }

    // The launcher survives updates. The visible process lives in a version directory.
    internal static bool IsRuntime(string dir,string path){
        if(!Path.GetFileName(path).Equals("TodayCN.runtime.exe",StringComparison.OrdinalIgnoreCase))return false;
        var parts=Path.GetRelativePath(dir,path).Split(Path.DirectorySeparatorChar);
        return parts.Length==1 || (parts.Length==3 && parts[0].Equals("versions",StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(parts[1],"D",out _));
    }
    internal override bool Matches(string path)=>Path.GetFileName(path).Equals("TodayCN.runtime.exe",StringComparison.OrdinalIgnoreCase)
        && InstallDir() is string dir && IsRuntime(dir,path);

    internal override void Launch(){
        var dir=InstallDir()??throw new FileNotFoundException("未找到 Today CN 安装目录，请检查客户端安装。");
        Process.Start(new ProcessStartInfo(Path.Combine(dir,"TodayCN.exe")){WorkingDirectory=dir,UseShellExecute=true});
    }
}
