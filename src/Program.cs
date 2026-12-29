using System.Diagnostics;
namespace Workspace;
internal static class Program
{
    internal static string Home=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIWorkspace");
    internal static string Inbox=>Path.Combine(Home,"inbox");
    [STAThread]
    static int Main(string[] args)
    {
        if(args is ["--space-preview"])return SpacePreview.Run();
        if(args is ["--space-test"])return SpaceCheck.Run();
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
