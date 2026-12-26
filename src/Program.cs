using System.Diagnostics;
namespace Workspace;
internal static class Program
{
    internal static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIWorkspace");
    internal static readonly string Inbox=Path.Combine(Home,"inbox");
    [STAThread]
    static int Main(string[] args)
    {
        if(args.FirstOrDefault()=="--notify")return Alerts.Receive(args,Inbox);
        ApplicationConfiguration.Initialize();
        if(args.Length>0)return Check.Run(args);
        using var guard=new Mutex(true,@"Local\AIWorkspace.Desktop.1",out bool first);
        if(!first){MessageBox.Show("工作台已在运行，请从任务栏打开。","AI Workspace");return 0;}
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(_,e)=>MessageBox.Show(e.Exception.Message,"AI Workspace");
        using var form=new Shell(Inbox);
        Application.Run(form);
        return 0;
    }
}

internal sealed record Note(Client Client,string Kind,string Key,DateTime Time)
{
    internal bool Unread=true;
    internal string Title=>Kind switch{
        "done"=>"本轮已结束","input"=>"等待输入","error"=>"执行异常",
        "permission"=>"等待授权",_=>"客户端请求关注"};
}
internal sealed class Feed(string inbox)
{
    internal readonly List<Note> Items=[];
    internal bool Add(Client client,string kind,string key,DateTime time){
        if(Items.Any(x=>x.Client==client && x.Kind==kind && x.Key==key && Math.Abs((time-x.Time).TotalSeconds)<4))return false;
        Items.Insert(0,new Note(client,kind,key,time));
        if(Items.Count>100)Items.RemoveAt(100);
        return true;
    }
    internal int Read(){
        int added=0;
        if(!Directory.Exists(inbox))return 0;
        foreach(var file in Directory.EnumerateFiles(inbox,"*.evt").Take(120).OrderBy(File.GetLastWriteTimeUtc)){
            var info=new FileInfo(file);
            if(!info.Exists||info.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
            var parts=info.Length<=256 ? File.ReadAllText(file).Trim().Split('|') : [];
            if(parts.Length==3 && Client.All.FirstOrDefault(c=>c.Id==parts[0]) is Client app
                && parts[1] is "permission" or "input" or "done" or "error" && parts[2].Length<=64
                && info.LastWriteTime>DateTime.Now.AddDays(-1) && Add(app,parts[1],parts[2],info.LastWriteTime))added++;
            File.Delete(file);
        }
        return added;
    }
}
