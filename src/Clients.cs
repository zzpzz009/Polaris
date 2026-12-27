using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workspace;

internal readonly record struct RunningChat(string Key,long Started,int Milliseconds=0);
internal readonly record struct RecoveredEvent(string Key,long Seconds,string Kind="done");

internal abstract partial class Client(int order,string id,string name,Color color)
{
    // Discover only adapters compiled into this assembly. No external DLLs.
    internal static readonly Client[] All=typeof(Client).Assembly.GetTypes()
        .Where(t=>!t.IsAbstract && t.IsSubclassOf(typeof(Client)))
        .Select(t=>(Client)Activator.CreateInstance(t,nonPublic:true)!)
        .OrderBy(c=>c.Order).ToArray();
    int Order=>order;
    internal string Id=>id;
    internal string Name=>name;
    internal Color Color=>color;
    internal virtual bool NativeSurface=>false;
    internal virtual bool AlignContent=>false;
    internal virtual string? RenderLayerClass=>null;
    internal abstract bool Matches(string path);
    internal abstract void Launch();

    protected static bool InPackage(string path,string appId){
        var dir=Path.GetDirectoryName(path);
        if(dir==null || !Path.GetFileName(dir).Equals("app",StringComparison.OrdinalIgnoreCase))return false;
        string? pkg=Directory.GetParent(dir)?.Name;
        var family=appId.Split('!')[0];
        int split=family.LastIndexOf('_');
        return pkg!=null && pkg.StartsWith(family[..(split+1)],StringComparison.OrdinalIgnoreCase)
            && pkg.EndsWith(family[split..],StringComparison.OrdinalIgnoreCase);
    }
    protected static void LaunchPackage(string appId)=>
        Process.Start(new ProcessStartInfo("explorer.exe",@"shell:AppsFolder\"+appId){UseShellExecute=true});

    internal virtual string? HookPath=>null;
    internal bool HasHooks=>HookPath!=null;
    internal virtual string HookHelp=>"";
    internal virtual string ReviewHint=>"";
    internal virtual JsonObject HookTemplate(string exe)=>throw new ArgumentException("此客户端没有会话钩子");
    internal virtual (string Id,string Kind,string? Cwd)? ParseHook(JsonElement root)=>null;
    protected static string ConfigDir(string variable,string dir)=>
        Environment.GetEnvironmentVariable(variable) is string s && Path.IsPathFullyQualified(s)
        ?s:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),dir);
    protected static string? Field(JsonElement obj,string key)=>
        obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String
            ?v.GetString():null;

    internal virtual void ClassifyCompletions(ConversationTitles paths,IEnumerable<Note> notes){}
    internal virtual void ReadTitles(ConversationTitles paths,Action<string,string,bool,string> put){}
    internal virtual List<RunningChat>? Running(ConversationTitles paths,long now)=>[];
    // Null result means that the source was busy. Do not advance its time window.
    internal virtual Func<ConversationTitles,long,long,List<RecoveredEvent>?>? CompletionReader=>null;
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
