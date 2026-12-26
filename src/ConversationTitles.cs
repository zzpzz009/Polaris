using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Workspace;

// Resolve the same short identifiers used in the inbox. Titles stay in memory.
internal sealed class ConversationTitles
{
    readonly string profile,local,roaming,codex,claude;
    readonly Dictionary<string,(DateTime Stamp,string Id,string Desktop,string Title)> claudeFiles=new();
    internal ConversationTitles(string? home=null,string? localData=null,string? roamingData=null){
        profile=home??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        local=localData??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        roaming=roamingData??Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        codex=home==null?Path.GetDirectoryName(Integration.Target(Client.All[0]))!:Path.Combine(home,".codex");
        claude=home==null?Path.GetDirectoryName(Integration.Target(Client.All[1]))!:Path.Combine(home,".claude");
    }

    internal static string Key(string app,string id)=>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(app+"|"+id)).AsSpan(0,8));

    static string Field(JsonElement obj,string key)=>
        obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String
            ?v.GetString()??"":"";

    static string Clean(string value){
        var s=new StringBuilder();
        foreach(var c in value){
            if(s.Length>=256)break;
            if(char.IsControl(c)){s.Append(' ');continue;}
            if(c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069')continue;
            s.Append(c);
        }
        if(s.Length>0 && char.IsHighSurrogate(s[^1]))s.Length--;
        return s.ToString().Trim();
    }

    internal Dictionary<(string App,string Key),string> Lookup((string App,string Key)[] keys){
        var wanted=keys.ToHashSet();
        Dictionary<(string,string),string> found=new();
        void Put(string app,string id,string title,bool replace=false){
            if(id.Length is 0 or >256 || title.Length==0)return;
            var key=(app,Key(app,id));
            if(!wanted.Contains(key) || (!replace && found.ContainsKey(key)))return;
            var name=Clean(title);
            if(name!="")found[key]=name;
        }
        foreach(string app in keys.Select(k=>k.App).Distinct()){
            try{
                if(app=="codex"){
                    var path=Path.Combine(codex,"session_index.jsonl");
                    using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    using var reader=new StreamReader(file);
                    while(reader.ReadLine() is string line){
                        try{
                            using var doc=JsonDocument.Parse(line);
                            Put(app,Field(doc.RootElement,"id"),Field(doc.RootElement,"thread_name"),true);
                        }catch(Exception e) when(e is JsonException or InvalidOperationException){}
                    }
                }else if(app=="claude"){
                    var dirs=from root in new[]{local,roaming}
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
                                    row=(file.LastWriteTimeUtc,Field(obj,desktop?"cliSessionId":"sessionId"),
                                        Field(obj,desktop?"sessionId":"hostSessionId"),Field(obj,desktop?"title":"name"));
                                    claudeFiles[file.FullName]=row;
                                }
                                Put(app,row.Id,row.Title);
                                Put(app,row.Desktop,row.Title);
                            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){}
                        }
                    }
                }else if(app=="antigravity"){
                    foreach(var dir in new[]{"antigravity","antigravity-ide","antigravity-cli"}){
                        var file=Path.Combine(profile,".gemini",dir,"conversation_summaries.db");
                        if(File.Exists(file))ReadGoogle(file,(id,title)=>Put(app,id,title));
                    }
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException){}
        }
        return found;
    }

    // Windows includes SQLite. Read only the identifier and title, never preview or message data.
    static void ReadGoogle(string path,Action<string,string> put){
        const string query="SELECT conversation_id,title FROM conversation_summaries WHERE length(title)>0";
        nint db=0,stmt=0;
        try{
            if(sqlite3_open_v2(path,out db,1,0)!=0 || sqlite3_prepare_v2(db,query,-1,out stmt,0)!=0)return;
            while(sqlite3_step(stmt)==100)
                put(Marshal.PtrToStringUTF8(sqlite3_column_text(stmt,0))??"",Marshal.PtrToStringUTF8(sqlite3_column_text(stmt,1))??"");
        }finally{
            if(stmt!=0)sqlite3_finalize(stmt);
            if(db!=0)sqlite3_close(db);
        }
    }
    const string Sqlite="winsqlite3.dll";
    [DllImport(Sqlite)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string path,out nint db,int flags,nint vfs);
    [DllImport(Sqlite)] static extern int sqlite3_prepare_v2(nint db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out nint stmt,nint tail);
    [DllImport(Sqlite)] static extern int sqlite3_step(nint stmt);
    [DllImport(Sqlite)] static extern nint sqlite3_column_text(nint stmt,int i);
    [DllImport(Sqlite)] static extern int sqlite3_finalize(nint stmt);
    [DllImport(Sqlite)] static extern int sqlite3_close(nint db);
}
