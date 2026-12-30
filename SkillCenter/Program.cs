using System.Runtime.InteropServices;
using System.Windows;

namespace SkillCenter;

internal static class Program
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern nint FindWindow(string? className,string name);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(nint hwnd,int show);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [STAThread]
    static void Main()
    {
        using var guard=new Mutex(true,@"Local\Polaris.SkillCenter.1",out var first);
        if(!first){
            var hwnd=FindWindow(null,"技能管理中心");
            if(hwnd!=0){
                ShowWindowAsync(hwnd,9);
                SetForegroundWindow(hwnd);
            }
            return;
        }
        SetCurrentProcessExplicitAppUserModelID("Polaris.SkillCenter");
        var app=new Application();
        var data=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        app.Run(new CenterWindow(Path.Combine(data,"Programs","skillshare","skillshare.exe"),
            Path.Combine(data,"PolarisSkillCenter")));
    }
}
