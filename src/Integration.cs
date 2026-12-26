using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workspace;

internal static class Integration
{
    internal static string Target(Client app){
        var user=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Base(string variable,string dir)=>Environment.GetEnvironmentVariable(variable) is string s && Path.IsPathFullyQualified(s)?s:Path.Combine(user,dir);
        return app.Id switch{
            "codex"=>Path.Combine(Base("CODEX_HOME",".codex"),"hooks.json"),
            "claude"=>Path.Combine(Base("CLAUDE_CONFIG_DIR",".claude"),"settings.json"),
            _=>Path.Combine(user,@".gemini\config\hooks.json")
        };
    }
    internal static string Backup(string file)=>file+".AIWorkspace.bak";
    static JsonObject Object(byte[] bytes){
        using var doc=JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)?3:0));
        void Validate(JsonElement el){
            if(el.ValueKind==JsonValueKind.Object){
                HashSet<string> names=new(StringComparer.Ordinal);
                foreach(var field in el.EnumerateObject()){
                    if(!names.Add(field.Name))throw new InvalidDataException("配置包含重复字段，请手动合并。");
                    Validate(field.Value);
                }
            }else if(el.ValueKind==JsonValueKind.Array)foreach(var x in el.EnumerateArray())Validate(x);
        }
        Validate(doc.RootElement);
        return JsonNode.Parse(doc.RootElement.GetRawText()) as JsonObject ?? throw new InvalidDataException("配置需要 JSON 对象。");
    }
    static byte[] Merge(byte[] original,byte[] example){
        var root=Object(original);
        var extra=Object(example);
        if(extra.ContainsKey("AIWorkspace")){
            root.Add("AIWorkspace",extra["AIWorkspace"]!.DeepClone());
        }else{
            if(!root.ContainsKey("hooks"))root.Add("hooks",new JsonObject());
            var hooks=root["hooks"] as JsonObject ?? throw new InvalidDataException("现有 hooks 字段格式不支持自动合并。");
            if(hooks.ToJsonString().Contains("--notify",StringComparison.OrdinalIgnoreCase)
                 && hooks.ToJsonString().Contains("AIWorkspace.exe",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("已存在工作台命令，请检查通知配置。");
            foreach(var (name,items) in extra["hooks"]!.AsObject()){
                if(!hooks.ContainsKey(name))hooks.Add(name,new JsonArray());
                foreach(var item in items!.AsArray())hooks[name]!.AsArray().Add(item!.DeepClone());
            }
        }
        return JsonSerializer.SerializeToUtf8Bytes(root,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
    }
    static byte[] Read(string path){
        var file=new FileInfo(path);
        if(!file.Exists||file.Length>4194304||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("仅支持已存在、4 MB 以内的普通 JSON 文件，请使用手动合并。");
        return File.ReadAllBytes(path);
    }
    internal enum State { NotConfigured, Configured, Partial, Disabled, Missing, Unavailable }
    internal static State Inspect(string path,JsonObject template){
        try{
            if(!File.Exists(path))return State.Missing;
            var root=Object(Read(path));
            if(root["disableAllHooks"]?.ToString()=="true")return State.Disabled;
            if(template.ContainsKey("AIWorkspace")){
                if(!root.ContainsKey("AIWorkspace"))return State.NotConfigured;
                return JsonNode.DeepEquals(root["AIWorkspace"],template["AIWorkspace"])?State.Configured:State.Partial;
            }
            if(root["hooks"] is not JsonObject hooks)return root.ContainsKey("hooks")?State.Unavailable:State.NotConfigured;
            if(!hooks.ToJsonString().Contains("AIWorkspace.exe",StringComparison.OrdinalIgnoreCase))return State.NotConfigured;
            foreach(var (eventName,expected) in template["hooks"]!.AsObject()){
                if(hooks[eventName] is not JsonArray current ||
                    !expected!.AsArray().All(item=>current.Any(entry=>JsonNode.DeepEquals(item,entry))))return State.Partial;
            }
            return State.Configured;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or InvalidDataException){
            return State.Unavailable;
        }
    }

    internal static void Change(string target,JsonObject template,bool undo){
        var backup=Backup(target);
        var current=Read(target);
        var snippet=JsonSerializer.SerializeToUtf8Bytes(template);
        if(undo){
            var original=Read(backup);
            if(!Merge(original,snippet).SequenceEqual(current))
                throw new IOException("启用后配置或程序路径发生了变化。为保留后续修改，请按说明手动移除工作台条目。");
            if(!current.SequenceEqual(Read(target)))throw new IOException("配置正在变化，请重试。");
            File.Replace(backup,target,null);
            return;
        }
        if(File.Exists(backup))throw new IOException("已有备份，请先核对。");
        var tmp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        var merged=Merge(current,snippet);
        if(merged.Length>4194304)throw new IOException("合并后配置超过 4 MB，请手动合并。");
        try{
            File.WriteAllBytes(tmp,merged);
            if(!current.SequenceEqual(Read(target))||File.Exists(backup))throw new IOException("配置正在变化，请重试。");
            File.Replace(tmp,target,backup);
        }finally{File.Delete(tmp);}
    }
}
