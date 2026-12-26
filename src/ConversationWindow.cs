using System.Diagnostics;
using System.Windows.Automation;

namespace Workspace;

// All accessibility calls run on a worker, scoped to the attached main window.
internal sealed class ConversationWindow(nint hwnd,CancellationToken cancel)
{
    internal void Check(){
        cancel.ThrowIfCancellationRequested();
        if(!Windows.IsWindowVisible(hwnd))throw new OperationCanceledException();
    }

    internal IEnumerable<AutomationElement> Elements(ControlType type){
        Check();
        var root=AutomationElement.FromHandle(hwnd);
        var matches=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,type));
        foreach(AutomationElement el in matches)yield return el;
    }

    internal static string Url(AutomationElement element)=>
        element.TryGetCurrentPattern(ValuePattern.Pattern,out var pattern)?((ValuePattern)pattern).Current.Value:"";

    internal bool WaitFor(Func<AutomationElement,bool> matches,int attempts=12){
        for(int i=0;i<attempts;i++){
            try{
                if(Elements(ControlType.Document).Any(matches))return true;
            }catch(ElementNotAvailableException){}
            if(cancel.WaitHandle.WaitOne(230))cancel.ThrowIfCancellationRequested();
        }
        return false;
    }
}

internal abstract partial class Client
{
    internal virtual string? ConversationLink(string target)=>null;
    internal virtual bool IsDestination(AutomationElement doc,string target,string title)=>false;

    // null means that the destination was verified, not just that Windows accepted the URI.
    internal virtual string? Navigate(ConversationWindow window,ConversationTitles titles,string key){
        if(titles.Resolve(this,key) is not {} match || ConversationLink(match.Target) is not string link)
            return "未找到对应的本地对话，请核对客户端会话列表。";
        window.Check();
        using var launch=Process.Start(new ProcessStartInfo(link){UseShellExecute=true});
        Thread.Sleep(350);
        return window.WaitFor(doc=>IsDestination(doc,match.Target,match.Title))
            ?null:"已请求打开对话，未能确认目标页面。可再次点击重试。";
    }
}
