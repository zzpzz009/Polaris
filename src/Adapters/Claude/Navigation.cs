using System.Windows.Automation;

namespace Workspace;

internal sealed partial class ClaudeClient
{
    // The CLI session ID and its Desktop host ID are different identifiers.
    internal override string? ConversationLink(string target)=>
        target.StartsWith("local_",StringComparison.Ordinal) &&
        Guid.TryParseExact(target.AsSpan(6),"D",out var id) && id!=Guid.Empty
        ?$"claude://claude.ai/epitaxy/local_{id:D}":null;

    internal override bool IsDestination(AutomationElement doc,string target,string title)=>
        ConversationWindow.Url(doc).Equals("app://localhost/epitaxy/"+target,StringComparison.OrdinalIgnoreCase);
}
