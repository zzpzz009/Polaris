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

    internal static Guid? ProjectFor(ConversationTitles titles,string key){
        var db=Path.Combine(DesktopData(titles),"conversation_summaries.db");
        HashSet<Guid> projects=[];
        if(!ConversationTitles.ReadPairs(db,"SELECT conversation_id,project_id FROM conversation_summaries WHERE project_id<>''",
            (id,project)=>{
                if(Guid.TryParseExact(id,"D",out var chat) && chat!=Guid.Empty &&
                   ConversationTitles.Key("antigravity",id)==key && Guid.TryParseExact(project,"D",out var guid))
                    projects.Add(guid);
            }))return null;
        return projects.Count==1 && !projects.Contains(Guid.Empty)?projects.Single():null;
    }

    internal static bool MatchesProject(string url,Guid project)=>
        Uri.TryCreate(url,UriKind.Absolute,out var uri) && uri.Scheme=="http" && uri.Host=="127.0.0.1" &&
        uri.UserInfo=="" && uri.AbsolutePath=="/" && uri.Fragment=="" && project!=Guid.Empty &&
        uri.Query.Equals("?project="+project.ToString("D"),StringComparison.OrdinalIgnoreCase);

    static bool ExpandProject(ConversationWindow window,Guid project){
        // The project URL belongs to the new-chat shortcut. Never invoke it.
        var anchors=window.Elements(ControlType.Hyperlink).Where(el=>
            el.Current.ClassName.StartsWith("agy-button ",StringComparison.Ordinal) &&
            MatchesProject(ConversationWindow.Url(el),project)).Take(2).ToArray();
        if(anchors.Length!=1)return false;
        var walker=TreeWalker.RawViewWalker;
        var parent=walker.GetParent(anchors[0]);
        var header=parent==null?null:walker.GetParent(parent);
        if(header==null || !header.Current.ClassName.Split(' ').Contains("group/header"))return false;
        var buttons=header.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button))
            .Cast<AutomationElement>().Where(b=>b.Current.ClassName.Split(' ').Contains("w-full")).Take(2).ToArray();
        if(buttons.Length!=1 || !buttons[0].TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out var pattern) ||
            pattern is not ExpandCollapsePattern toggle || toggle.Current.ExpandCollapseState!=ExpandCollapseState.Collapsed)return false;
        window.Check();
        toggle.Expand();
        return true;
    }

    internal override string? Navigate(ConversationWindow window,ConversationTitles titles,string key){
        // The current page may also carry a project query. Only invoke plain sidebar links.
        bool IsOpen(AutomationElement doc)=>MatchesConversation(ConversationWindow.Url(doc),key,true);
        window.WaitFor(doc=>ConversationWindow.Url(doc).StartsWith("http://127.0.0.1:",StringComparison.Ordinal),8);
        if(window.Elements(ControlType.Document).Any(IsOpen))return null;
        AutomationElement[] FindLinks()=>window.Elements(ControlType.Hyperlink).Where(el=>
            el.Current.ClassName.StartsWith("agy-button ",StringComparison.Ordinal) &&
            MatchesConversation(ConversationWindow.Url(el),key)).Take(2).ToArray();
        var links=FindLinks();
        if(links.Length==0 && ProjectFor(titles,key) is Guid project && ExpandProject(window,project)){
            for(int i=0;i<8 && links.Length==0;i++){
                window.Check();
                Thread.Sleep(120);
                try{links=FindLinks();}catch(ElementNotAvailableException){}
            }
        }
        if(links.Length!=1 || !links[0].TryGetCurrentPattern(InvokePattern.Pattern,out var pattern))
            return "侧栏中未找到唯一匹配的对话。请展开相应项目后重试，或按 Ctrl+K 搜索。";
        window.Check();
        ((InvokePattern)pattern).Invoke();
        return window.WaitFor(IsOpen)?null:"未能确认反重力的目标对话，请展开对应项目后重试。";
    }
}
