using System.Windows.Automation;

namespace Workspace;

internal sealed partial class CodexClient
{
    internal override string? ConversationLink(string target)=>
        Guid.TryParseExact(target,"D",out var id) && id!=Guid.Empty?$"codex://threads/{id:D}":null;

    // The local desktop webview URL stays constant across threads.
    internal override bool IsDestination(AutomationElement doc,string target,string title)=>
        title.Length>0 && ConversationWindow.Url(doc)=="app://-/index.html" && doc.Current.Name==title;
}
