using System.Text.Json;
using static Workspace.ConversationTitles;

namespace Workspace;

internal sealed partial class CodexClient
{
    internal override void ReadTitles(ConversationTitles paths,Action<string,string,bool,string> publish){
        string codex=paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".codex");
        void put(string id,string title)=>publish(id,title,true,id);
        ReadPairs(Path.Combine(codex,"state_5.sqlite"),
            "SELECT id,name FROM threads WHERE archived=0 AND length(name)>0",
            put);
        var path=Path.Combine(codex,"session_index.jsonl");
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(file);
        while(reader.ReadLine() is string line){
            try{
                using var doc=JsonDocument.Parse(line);
                put(Field(doc.RootElement,"id")??"",Field(doc.RootElement,"thread_name")??"");
            }catch(Exception e) when(e is JsonException or InvalidOperationException){}
        }
    }

    // Older desktop sessions can finish without sending the newly installed Stop hook.
    // Narrow the history query to recent user threads so it uses the thread_id index.
    internal override Func<long,long,List<(string Key,long Seconds)>> CompletionReader=>Completions;
    List<(string Key,long Seconds)> Completions(long since,long until){
        string codex=Path.GetDirectoryName(HookPath)!;
        List<(string,long)> result=[];
        List<string> ids=[];
        try{
            ReadPairs(Path.Combine(codex,"state_5.sqlite"),
                $"SELECT id,updated_at FROM threads WHERE archived=0 AND thread_source='user' AND originator='Codex Desktop' AND updated_at>={since}",
                (id,_)=>{if(Guid.TryParseExact(id,"D",out var guid))ids.Add($"'{guid:D}'");});
            if(ids.Count==0)return result;
            ReadPairs(Path.Combine(codex,"thread_history_1.sqlite"),
                $"SELECT thread_id,max(completed_at) FROM thread_turns WHERE thread_id IN ({string.Join(",",ids)}) "+
                $"AND status='completed' AND completed_at BETWEEN {since} AND {until} GROUP BY thread_id",
                (id,stamp)=>{
                    if(long.TryParse(stamp,out long seconds) && seconds>=since && seconds<=until)
                        result.Add((Key(Id,id),seconds));
                });
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException){}
        return result;
    }
}
