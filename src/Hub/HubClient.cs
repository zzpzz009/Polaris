using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Workspace;

internal record HubEvent(string Title,DateTimeOffset Time);
internal record HubRun(long Id,string Rule,string Title,string State,string Agent,string AgentId,string Tool,string Worker,
    int Attempts,bool Stopping,DateTimeOffset Created,DateTimeOffset? Claimed,DateTimeOffset? Ended,
    DateTimeOffset? Retry,string Summary,string Error,HubEvent[] Events,DateTimeOffset? Seen=null);
internal record HubCard(long Id,long Run,int Version,string Kind,string State,string Rule,string Title,string Body,
    string Agent,string AgentId,string Tool,string Worker,string[] Options,int? Recommend,int? Choice,string Answer,
    string Result,DateTimeOffset Created,DateTimeOffset? Decided,DateTimeOffset? Closed,long[] Follow)
{
    internal string Response=>Choice is int i && i>=0 && i<Options.Length?Options[i]+" "+Answer:Answer;
}
internal record HubSnapshot(HubRun[] Runs,HubCard[] Cards)
{
    internal IEnumerable<HubCard> Pending=>Cards.Where(c=>c.State=="open");
    internal IEnumerable<HubItem> Items(){
        var byRun=Cards.ToLookup(c=>c.Run);
        foreach(var run in Runs)yield return new(run,byRun[run.Id].ToArray());
        foreach(var card in byRun[0])yield return new(null,[card]);
    }
}
internal record HubItem(HubRun? Run,HubCard[] Cards)
{
    internal HubCard? Pending=>Cards.FirstOrDefault(c=>c.State=="open");
    internal HubCard? Lead=>Pending??Cards.FirstOrDefault(c=>c.State=="decided")??Cards.FirstOrDefault();
    internal string Key=>Run is null?"c"+Lead!.Id:"r"+Run.Id;
    internal string Title=>Lead?.Title??Run!.Title;
    internal string Agent=>Run?.Agent??Lead!.Agent;
    internal string Engine=>Run?.Tool??Lead!.Tool;
    internal string Node=>Run?.Worker??Lead!.Worker;
    internal string Source=>string.Join(" · ",new[]{Engine switch{"command"=>"脚本","claude"=>"Claude Code","codex"=>"Codex",_=>Engine},Node}.Where(s=>s!=""));
    internal DateTimeOffset Time=>Cards.Select(c=>c.Closed??c.Decided??c.Created).Append(Run?.Ended??Run?.Claimed??Run?.Created??DateTimeOffset.MinValue).Max();
    internal string State=>Pending!=null?"mine":Lead?.State=="decided"?"answered":Run?.State??"closed";
    internal string Label=>State switch{
        "mine"=>Pending!.Kind=="ask"?"等我决定":"待确认","answered"=>"已答复",
        "claimed"=>Run!.Stopping?"停止中":"执行中","queued"=>Run!.Attempts>0?"等重试":"排队中",
        "unknown"=>"待核查","done"=>"已完成","nothing"=>"无事可做","cancelled"=>"已停止","closed"=>"已结案",_=>State};
    internal static string When(DateTimeOffset t)=>t.LocalDateTime.ToString("MM-dd HH:mm");
    internal string Brief=>State switch{
        "mine"=>Pending!.Body,"answered"=>"答复已收到，等待后续结果",
        "claimed"=>Run!.Stopping?"等待停止回执":"已领取 "+(Run.Claimed is {} t?When(t):"")+" · 等待本轮回执",
        "queued"=>Run!.Retry is {} n && n>DateTimeOffset.Now?"最早 "+When(n)+" 可调度":"等待智能体领取",
        "unknown"=>"执行结果未知，请核对后再决定是否重试",
        _=>new[]{Run?.Error,Run?.Summary,Lead?.Result,Lead?.Body,Label}.First(s=>!string.IsNullOrWhiteSpace(s))!};
    internal bool Matches(string query)=>string.Join(" ",Title,Agent,Source,Run?.Rule,Run?.AgentId,Run?.Id,Run?.Title,
        string.Join(" ",Cards.Select(c=>c.Title))).Contains(query,StringComparison.OrdinalIgnoreCase);
}

// Keep deployment-specific names and credentials out of the executable.
internal sealed class HubClient
{
    internal static string TargetFile=>Path.Combine(Program.Home,"hub-target.txt");
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static string ReadSource(){
        using var reader=new StreamReader(typeof(HubClient).Assembly.GetManifestResourceStream("HubProjection")!);
        return reader.ReadToEnd();
    }
    static readonly string Source=ReadSource();
    string previous="";
    HubSnapshot? cached;
    internal async Task<HubSnapshot> Read(CancellationToken ct){
        var json=await Invoke(null,ct);
        lock(this){
            if(previous==json && cached!=null)return cached;
            cached=JsonSerializer.Deserialize<HubSnapshot>(json,Json)??throw new InvalidDataException();
            previous=json;
            return cached;
        }
    }

    internal async Task<string> Answer(HubCard card,int? choice,string text,CancellationToken ct){
        if(card.State!="open" || choice is int i && (i<0||i>=card.Options.Length)
            || card.Kind=="ask" && choice==null && string.IsNullOrWhiteSpace(text))return "invalid";
        var config=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".agent-autoloop","config.json");
        using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(config,ct));
        var root=doc.RootElement;
        var host=new Uri(root.GetProperty("url").GetString()!).Host;
        var token=root.GetProperty("channels").GetProperty("desktop").GetProperty("key").GetString();
        if(string.IsNullOrWhiteSpace(token))return "rejected";
        var request=new Dictionary<string,object>{{"host",host},{"token",token},{"id",card.Id},{"version",card.Version}};
        if(choice.HasValue)request["choice"]=choice.Value;
        else request["text"]=text.Trim();
        return JsonSerializer.Deserialize<string>(await Invoke(request,ct))??"uncertain";
    }
    static async Task<string> Invoke(Dictionary<string,object>? request,CancellationToken ct){
        var target=(await File.ReadAllTextAsync(TargetFile,ct)).Trim();
        if(!System.Text.RegularExpressions.Regex.IsMatch(target,@"^[a-zA-Z0-9_][a-zA-Z0-9_.-]*@[a-zA-Z0-9][a-zA-Z0-9.-]*$"))
            throw new InvalidDataException();
        if(request!=null && target.Split('@')[1]!=(string)request["host"])throw new InvalidDataException();
        var ssh=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        foreach(var part in new[]{"-T","-o","StrictHostKeyChecking=yes","-o","BatchMode=yes","-o","ConnectTimeout=5",
            "-o","ForwardAgent=no","-o","ClearAllForwardings=yes",target,"python3 -"})ssh.ArgumentList.Add(part);
        using var process=Process.Start(ssh)??throw new IOException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var stop=limit.Token.Register(()=>{try{process.Kill();}catch{}});
        var result=process.StandardOutput.ReadToEndAsync();
        var error=process.StandardError.ReadToEndAsync();
        // Supply all data as JSON over stdin. Never put credentials on the command line.
        var data=JsonSerializer.Serialize(JsonSerializer.Serialize(request));
        await process.StandardInput.WriteLineAsync(Source+"\nmain(json.loads("+data+"))");
        process.StandardInput.Close();
        await process.WaitForExitAsync(limit.Token);
        await error;
        if(process.ExitCode!=0)throw new IOException();
        return await result;
    }
}
