using static Workspace.ConversationTitles;

namespace Workspace;

internal sealed partial class AntigravityClient
{
    internal override void ReadTitles(ConversationTitles paths,Action<string,string,bool,string> put){
        string profile=paths.Home??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach(var dir in new[]{"antigravity","antigravity-ide","antigravity-cli"}){
            var file=Path.Combine(profile,".gemini",dir,"conversation_summaries.db");
            ReadPairs(file,"SELECT conversation_id,title FROM conversation_summaries WHERE length(title)>0",
                (id,title)=>put(id,title,false,id));
        }
    }
}
