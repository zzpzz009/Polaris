using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace Workspace;

internal record Client(string Id,string Name,string Letter,Color Color,string? Package,string? AppId)
{
    internal static readonly Client[] All = [
        new("codex","Codex","C",Color.FromArgb(43,108,214),"OpenAI.Codex","OpenAI.Codex_2p2nqsd0c76g0!App"),
        new("claude","Claude","✳",Color.FromArgb(192,91,55),"Claude","Claude_pzs8sxrjxfjjc!Claude"),
        new("antigravity","Antigravity","A",Color.FromArgb(101,79,192),null,null)];
    static string Local(string part)=> Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),part);
    static string Antigravity=>Local(@"Programs\antigravity\Antigravity.exe");
    public bool Matches(string path)
    {
        string file=Path.GetFileName(path).ToLowerInvariant();
        if(Package==null)return path.Equals(Antigravity,StringComparison.OrdinalIgnoreCase);
        var dir=Path.GetDirectoryName(path);
        if(dir==null)return false;
        var pkg=Directory.GetParent(dir);
        return pkg!=null && pkg.Name.StartsWith(Package+"_",StringComparison.OrdinalIgnoreCase)
            && pkg.Name.EndsWith(AppId!.Split('!')[0].Substring(Package.Length),StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(dir).Equals("app",StringComparison.OrdinalIgnoreCase)
            && (Id=="codex"? file is "chatgpt.exe" or "codex.exe":file=="claude.exe");
    }
    public void Launch(){
        if(AppId!=null)Process.Start(new ProcessStartInfo("explorer.exe",@"shell:AppsFolder\"+AppId){UseShellExecute=true});
        else Process.Start(new ProcessStartInfo(Antigravity){UseShellExecute=true});
    }
}
internal static class Windows
{
    internal delegate bool EnumProc(nint hwnd,nint arg);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc fn,nint arg);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("user32")] static extern nint GetWindow(nint hwnd,uint cmd);
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] internal static extern nint GetParent(nint hwnd);
    [DllImport("user32")] internal static extern bool GetClientRect(nint hwnd,out Rectangle rect);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(nint hwnd,StringBuilder cls,int size);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowTextLength(nint hwnd);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] internal static extern bool IsZoomed(nint hwnd);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint hwnd,StringBuilder title,int size);
    internal static string Title(nint hwnd){StringBuilder title=new(256);GetWindowText(hwnd,title,256);return title.ToString();}
    public static List<(nint Win,Client App)> Find(){
        List<(nint Win,Client App)> windows=[];
        EnumWindows((h,_)=>{
            if(!IsWindowVisible(h)||GetWindow(h,4)!=0||GetWindowTextLength(h)==0)return true;
            StringBuilder cls=new(128);
            GetClassName(h,cls,cls.Capacity);
            if(!cls.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal))return true;
            if(!GetClientRect(h,out var size)|| (!IsIconic(h)&&(size.Width<420||size.Height<300)))return true;
            GetWindowThreadProcessId(h,out int pid);
            try{
                using var p=Process.GetProcessById(pid);
                var path=p.MainModule?.FileName;
                if(path!=null&&Client.All.FirstOrDefault(c=>c.Matches(path)) is Client app)windows.Add((h,app));
            }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){}
            return true;
        },0);
        return windows;
    }
}
