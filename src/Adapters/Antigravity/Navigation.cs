using System.Windows.Automation;

namespace Workspace;

internal sealed partial class AntigravityClient
{
    // Use the app's own navigation controls. Never launch loopback URLs in a browser.
    internal static bool MatchesConversation(string url,string key,bool document=false){
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="http" || uri.Host!="127.0.0.1" ||
            uri.UserInfo!="" || (!document && uri.Query!="") || uri.Fragment!="" || !uri.AbsolutePath.StartsWith("/c/",StringComparison.Ordinal))
            return false;
        var id=uri.AbsolutePath[3..];
        return Guid.TryParseExact(id,"D",out var guid) && guid!=Guid.Empty && ConversationTitles.Key("antigravity",id)==key;
    }

    internal override string? Navigate(ConversationWindow window,ConversationTitles titles,string key){
        // The current page may also carry a project query. Only invoke plain sidebar links.
        bool IsOpen(AutomationElement doc)=>MatchesConversation(ConversationWindow.Url(doc),key,true);
        window.WaitFor(doc=>ConversationWindow.Url(doc).StartsWith("http://127.0.0.1:",StringComparison.Ordinal),8);
        if(window.Elements(ControlType.Document).Any(IsOpen))return null;
        var links=window.Elements(ControlType.Hyperlink).Where(el=>
            el.Current.ClassName.StartsWith("agy-button ",StringComparison.Ordinal) &&
            MatchesConversation(ConversationWindow.Url(el),key)).Take(2).ToArray();
        if(links.Length!=1 || !links[0].TryGetCurrentPattern(InvokePattern.Pattern,out var pattern))
            return "侧栏中未找到唯一匹配的对话。请展开相应项目后重试，或按 Ctrl+K 搜索。";
        window.Check();
        ((InvokePattern)pattern).Invoke();
        return window.WaitFor(IsOpen)?null:"未能确认反重力的目标对话，请展开对应项目后重试。";
    }
}
