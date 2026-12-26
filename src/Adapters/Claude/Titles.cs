using System.Text.Json;

namespace Workspace;

internal sealed partial class ClaudeClient
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,(DateTime Stamp,string Id,string Desktop,string Title)> claudeFiles=new();
    internal override void ReadTitles(ConversationTitles paths,Action<string,string,bool,string> put){
        string claude=paths.Home==null?Path.GetDirectoryName(HookPath)!:Path.Combine(paths.Home,".claude");
        var dirs=from root in new[]{paths.Local,paths.Roaming}
                 from client in new[]{"Claude-3p","Claude"}
                 select Path.Combine(root,client,"claude-code-sessions");
        foreach(string dir in dirs.Append(Path.Combine(claude,"sessions"))){
            bool desktop=dir.EndsWith("claude-code-sessions",StringComparison.Ordinal);
            var options=new EnumerationOptions{RecurseSubdirectories=desktop,MaxRecursionDepth=2,
                IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
            if(!Directory.Exists(dir))continue;
            foreach(var file in new DirectoryInfo(dir).EnumerateFiles(desktop?"local_*.json":"*.json",options)){
                try{
                    if(file.Length>2_097_152)continue;
                    if(!claudeFiles.TryGetValue(file.FullName,out var row)||row.Stamp!=file.LastWriteTimeUtc){
                        using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                        using var doc=JsonDocument.Parse(stream);
                        var obj=doc.RootElement;
                        row=(file.LastWriteTimeUtc,Field(obj,desktop?"cliSessionId":"sessionId")??"",
                            Field(obj,desktop?"sessionId":"hostSessionId")??"",Field(obj,desktop?"title":"name")??"");
                        claudeFiles[file.FullName]=row;
                    }
                    put(row.Id,row.Title,false,row.Desktop);
                    put(row.Desktop,row.Title,false,row.Desktop);
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){}
            }
        }
    }
}
