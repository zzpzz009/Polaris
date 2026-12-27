using System.Text;
using Workspace;

void Check(bool ok,string name){
    Console.WriteLine((ok?"PASS ":"FAIL ")+name);
    if(!ok)Environment.Exit(1);
}
string B64(string s)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
var root=Directory.CreateDirectory(Path.Combine("runs",Guid.NewGuid().ToString("N"))).FullName;
var now=DateTime.Now.AddDays(-2);
string Emit(string line,int t=0,string? name=null){
    var file=Path.Combine(root,(name ?? Guid.NewGuid().ToString())+".evt");
    File.WriteAllText(file,line);
    File.SetLastWriteTime(file,now.AddSeconds(t));
    return file;
}
var state=Path.Combine(root,"history.json");
var feed=new Feed(root);
var client=Client.All.First();
var other=Client.All.Skip(1).FirstOrDefault()??client;
Check(feed.Read()==0 && Directory.GetFiles(root).Length==0,"empty read does not write");
Emit($"{client.Id}|input|a",1);
Emit($"{client.Id}|input|a",3);
Emit($"{client.Id}|permission|b|"+B64("开发 测试"),4);
Emit($"{other.Id}|input|"+(other==client?"other":"a"),5);
Emit($"{client.Id}|done|a",6);
Emit($"{client.Id}|attention|",7);
Emit($"{client.Id}|permission|a",8);
Check(feed.Read()==6 && feed.Items.Count==4 && feed.Items[0].Time>feed.Items[^1].Time,"two formats, one card per client/session, timestamp order");
Check(feed.Items.Count(x=>x.Key=="a")==(other==client?1:2) && feed.Items[0].Kind=="permission" && feed.Items.Single(x=>x.Key=="b").Project=="开发 测试","same key in another client stays separate");
Check(feed.Items.Select(x=>x.Priority).SequenceEqual(new[]{2,1,2,2}),"priorities");
Check(Directory.GetFiles(root,"*.evt").Length==0 && feed.Read()==0 && File.Exists(state),"consumption");
Check(feed.Add(client,"error","a",now.AddSeconds(10)) && feed.Items[0].Priority==1 && feed.Items.Count==4,"error replaces prior permission");
Check(!feed.Add(client,"error","a",now.AddSeconds(13)) && feed.Add(client,"error","a",now.AddSeconds(14)),"4s boundary");
Check(!feed.Add(client,"error","a|",now) && !feed.Add(client,"done","",now),"reject unsafe Add");
feed=new Feed(root);
Check(feed.Items.Count==4 && feed.Items.All(n=>n.Unread) && feed.Read()==0,"restart retains merged cards");
var selected=feed.Items[0];
feed.MarkRead(selected);
Check(!selected.Unread && new Feed(root).Items.Count(n=>!n.Unread)==1,"single mark durable");
feed.ClearRead();
Check(new Feed(root).Items.Count==3 && feed.Items.All(n=>n.Unread),"clear read only");
feed.MarkAllRead();
Check(new Feed(root).Items.All(n=>!n.Unread),"mark all durable");
feed.ClearRead();
Check(new Feed(root).Items.Count==0,"cleared state durable");
Emit($"{client.Id}|input|replay",1,"abc");
Check(feed.Read()==1,"replay first");
feed.MarkAllRead();
feed.ClearRead();
Emit($"{client.Id}|input|replay",15,"abc");
feed=new Feed(root);
Check(feed.Read()==0 && feed.Items.Count==0,"replay after clearing and restart");
var invalid=new[]{"fake|input|a",$"{client.Id}|unknown|a",$"{client.Id}|done|",$"{other.Id}|permission|a b",$"{client.Id}|input|é",$"{client.Id}|error|"+new string('a',65),$"{client.Id}|error|a|!?",$"{client.Id}|error|a|/w==",$"{client.Id}|input|a|"+B64("../x"),$"{client.Id}|input|a|"+B64(@"C:\root"),$"{client.Id}|input|a|"+B64("a\tb"),$"{client.Id}|input|a|"+B64(new string('x',81)),$"{client.Id}|done|a|"+new string(' ',1024)};
foreach(var line in invalid)Emit(line);
string locked=Emit($"{other.Id}|input|locked");
using(var hold=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None)){
    Emit($"{client.Id}|error|a-b_c012");
    Check(feed.Read()==1 && feed.Items.Single().Key=="a-b_c012","invalid/oversize/locked files do not block valid event");
}
Check(feed.Read()==1 && feed.Items[0].Key=="locked","unlock and retry");
var retry=Emit($"{client.Id}|input|pending");
using(var hold=File.Open(state,FileMode.Open,FileAccess.Read,FileShare.None)){
    Check(feed.Read()==1 && File.Exists(retry) && feed.Warning!="" && feed.Read()==0 && File.Exists(retry),"lock history, retry, keep file on failed atomics");
}
Check(feed.Read()==0 && feed.Warning=="" && !File.Exists(retry) && new Feed(root).Items.Count==3,"recover without duplicate");
File.WriteAllText(state,"{broken");
feed=new Feed(root);
Check(feed.Items.Count==3 && Directory.GetFiles(root,"*.broken").Length==1 && feed.Read()==0,"recover from mirror and preserve corrupt copy");
var stamp=File.GetLastWriteTimeUtc(state);
for(int i=0;i<30;i++)feed.Read();
Check(File.GetLastWriteTimeUtc(state)==stamp,"idle polling does not write");
root=Directory.CreateDirectory(Path.Combine(root,"capacity")).FullName;
feed=new Feed(root);
for(int i=0;i<201;i++)Emit($"{client.Id}|permission|K"+i,i);
Check(feed.Read()==200 && feed.Items.Count==200 && Directory.GetFiles(root,"*.evt").Length==1 && feed.Warning!="","unread overflow deferred on disk");
Check(feed.Read()==0 && new Feed(root).Items.Count==200,"stable overflow");
feed.MarkRead(feed.Items[100]);
Check(feed.Read()==1 && feed.Items.Count==200 && feed.Items.All(n=>n.Unread) && feed.Items[^1].Key=="K0" && feed.Items[0].Key=="K200","evict read item before oldest unread");
Check(!feed.Add(client,"attention","",now.AddHours(1)) && Directory.GetFiles(root,"*.evt").Length==1,"direct attention deferred");
feed.MarkAllRead();
Check(feed.Read()==1 && feed.Items.Count==200 && feed.Items[0].Kind=="attention" && feed.Items.Count(n=>n.Unread)==1,"retry deferred attention");
root=Directory.CreateDirectory(Path.Combine(root,"partial")).FullName;
state=Path.Combine(root,"history.json");
feed=new Feed(root);
feed.Add(client,"input","one",now);
var partial=Emit($"{other.Id}|done|two",1);
using(var lockedBackup=File.Open(state+".bak",FileMode.Open,FileAccess.Read,FileShare.None)){
    Check(feed.Read()==1 && File.Exists(partial) && feed.Warning!="","backup failure retains event");
}
feed=new Feed(root);
Check(feed.Read()==0 && feed.Items.Count==2 && !File.Exists(partial),"restart after partial commit without replay");
Check(File.ReadAllBytes(state).SequenceEqual(File.ReadAllBytes(state+".bak")),"repair stale mirror after restart");
var after=Emit($"{other.Id}|input|later",2);
using(var hold=File.Open(state,FileMode.Open,FileAccess.Read,FileShare.None)){
    feed=new Feed(root);
    Check(feed.Warning!="" && feed.Read()==0 && File.Exists(after),"locked history on startup does not overwrite previous state");
}
Check(feed.Read()==1 && feed.Items.Count==3 && !File.Exists(after),"reload history and new event after unlock");
File.WriteAllText(state,"{broken");
File.WriteAllText(state+".bak","{broken");
Emit($"{client.Id}|input|after-corruption");
feed=new Feed(root);
Check(feed.Read()==1 && feed.Warning!="" && Directory.GetFiles(root,"*.broken").Length==2,"corrupted pair preserved and surfaced, new data still processed");

var seq = new Feed(Path.Combine(root,"sequence"));
Check(seq.Add(client,"permission","ab",now) && seq.Add(client,"done","ab",now.AddSeconds(1)) &&
    seq.Add(client,"permission","ab",now.AddSeconds(2)) && seq.Items[0].Unread,"second permission across turns survives debounce");
Console.WriteLine("All feed tests passed");
var single=Path.Combine(root,"single");
seq=new Feed(single);
Check(seq.Add(client,"done","card",now) && seq.Items.Single().Popup,"first completion alerts");
seq.Items[0].Conversation="原任务";
seq.MarkAllRead();
Check(seq.Add(client,"done","card",now.AddHours(1)) && seq.Items.Count==1 && seq.Items[0].Unread &&
    !seq.Items[0].Popup && seq.Items[0].DisplayName=="原任务","completion updates one card silently and marks it unread");
Check(!File.ReadAllText(Path.Combine(single,"history.json")).Contains("原任务"),"resolved title not copied to history");
seq=new Feed(single);
Check(seq.Add(client,"done","card",now.AddHours(2)) && !seq.Items.Single().Popup && seq.Items.Single().Unread,"restart does not re-alert");
Check(!seq.Add(client,"permission","card",now.AddMinutes(2)) && seq.Items.Single().Kind=="done","ignore stale events");
Check(seq.Add(client,"permission","card",now.AddHours(3)) && seq.Items.Single().Popup && seq.Items.Single().Unread,"fresh permission still alerts");
Check(seq.Add(client,"done","card",now.AddHours(4)) && seq.Items.Single().Priority==0 && !seq.Items.Single().Popup,"completion resolves permission in place");
var legacy=Directory.CreateDirectory(Path.Combine(root,"legacy")).FullName;
var oldRows=new[]{new{Event=$"{client.Id}|done|xx",Time=now,Unread=true},new{Event=$"{client.Id}|done|xx",Time=now.AddDays(1),Unread=false}};
File.WriteAllText(Path.Combine(legacy,"history.json"),System.Text.Json.JsonSerializer.Serialize(new{Items=oldRows,Seen=Array.Empty<string>()}));
var migrated=new Feed(legacy);
Check(migrated.Read()==0 && !migrated.Items.Single().Unread && new Feed(legacy).Items.Single().Time==now.AddDays(1),"merge previous history on startup");
var home=Directory.CreateDirectory(Path.Combine(root,"profile")).FullName;
var idx=Path.Combine(Directory.CreateDirectory(Path.Combine(home,".codex")).FullName,"session_index.jsonl");
File.WriteAllText(idx,"{\"id\":\"q\",\"thread_name\":\"原名\"}\ninvalid\n{\"id\":\"qq\",\"thread_name\":\"同名\"}\n{\"id\":\"q\",\"thread_name\":\"同名\"}\n");
var folder=Directory.CreateDirectory(Path.Combine(home,"Claude-3p","claude-code-sessions","org","team"));
File.WriteAllText(Path.Combine(folder.FullName,"local_x.json"),"""{"sessionId":"local_x","cliSessionId":"cc","title":"桌面任务","postTurnSummary":"not a title"}""");
var titles=new ConversationTitles(home,home,home);
var q=("codex",ConversationTitles.Key("codex","q"));
var qq=("codex",ConversationTitles.Key("codex","qq"));
var cc=("claude",ConversationTitles.Key("claude","cc"));
var xx=("claude",ConversationTitles.Key("claude","local_x"));
var names=titles.Lookup([q,qq,cc,xx]);
bool hasCodex=Client.All.Any(c=>c.Id=="codex"),hasClaude=Client.All.Any(c=>c.Id=="claude");
Check(names.Count==(hasCodex?2:0)+(hasClaude?2:0),"title sources follow installed adapters");
if(hasCodex)Check(names[q]=="同名" && names[qq]=="同名","latest index, identical titles remain distinct");
if(hasClaude)Check(names[cc]=="桌面任务" && names[xx]==names[cc],"desktop and CLI titles match");
File.AppendAllText(idx,"{\"id\":\"q\",\"thread_name\":\"改名\\n测试\"}\n");
if(hasCodex)Check(titles.Lookup([q])[q]=="改名 测试","rename refresh and control normalization");
if(hasCodex)Check(Alerts.Parse("codex","""{"session_id":"q","hook_event_name":"Stop"}""")?.Key==q.Item2,"hook and title lookup keys agree");
var ag=("antigravity",ConversationTitles.Key("antigravity","ag"));
var mixed=await Task.Run(()=>{
    for(int i=0;i<200;i++){
        var result=titles.Lookup([q,qq,cc,ag]);
        if((hasCodex && result[q]!="改名 测试") || (hasClaude && result[cc]!="桌面任务") || result.ContainsKey(ag))return false;
    }
    return true;
});
Check(mixed,"200 background refreshes with three sources, partial index and missing database");
var one=Guid.NewGuid().ToString("D");
var two=Guid.NewGuid().ToString("D");
if(Client.All.SingleOrDefault(c=>c.Id=="codex") is {} codex){
    File.AppendAllText(idx,$"{{\"id\":\"{one}\",\"thread_name\":\"重复标题\"}}\n{{\"id\":\"{two}\",\"thread_name\":\"重复标题\"}}\n");
    var match=titles.Resolve(codex,ConversationTitles.Key(codex.Id,two));
    Check(match?.Target==two && codex.ConversationLink(match.Value.Target)=="codex://threads/"+two,
        "same title routes by exact Codex thread key");
    Check(titles.Resolve(codex,ConversationTitles.Key("claude",two))==null,"no cross-client target");
    Check(codex.ConversationLink("new?prompt=test")==null && codex.ConversationLink(one+"/other")==null,
        "no Codex commands or arbitrary route suffix");
}
if(Client.All.SingleOrDefault(c=>c.Id=="claude") is {} desktop){
    void Host(string id)=>File.WriteAllText(Path.Combine(folder.FullName,"local_"+id+".json"),
        System.Text.Json.JsonSerializer.Serialize(new{sessionId="local_"+id,cliSessionId=one,title="Desktop"}));
    Host(two);
    string cliKey=ConversationTitles.Key(desktop.Id,one);
    var host=titles.Resolve(desktop,cliKey);
    Check(host?.Target=="local_"+two && desktop.ConversationLink(host.Value.Target)=="claude://claude.ai/epitaxy/local_"+two,
        "Claude CLI ID routes to a different verified Desktop ID");
    Check(titles.Resolve(desktop,ConversationTitles.Key(desktop.Id,"local_"+two))==host,"desktop key resolves same host");
    Check(desktop.ConversationLink(one)==null && desktop.ConversationLink("local_"+two+"?prompt=a")==null,
        "reject CLI ID and prompt as host");
    Host(Guid.NewGuid().ToString("D"));
    Check(titles.Resolve(desktop,cliKey)==null,"ambiguous Claude mapping stays unresolved");
}
if(Client.All.SingleOrDefault(c=>c.Id=="antigravity") is {} gravity){
    var check=gravity.GetType().GetMethod("MatchesConversation",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
    bool Matches(string url,bool document=false)=>(bool)check.Invoke(null,[url,ConversationTitles.Key(gravity.Id,one),document])!;
    string prefix="http://127.0.0.1:3167/c/";
    Check(Matches(prefix+one) && Matches(prefix+one+"?project="+two,true),"Antigravity link and active project document");
    Check(!Matches(prefix+two+"?project="+one,true) && !Matches(prefix+one+"?prompt=test") &&
        !Matches("https://example.org/c/"+one) && !Matches(prefix+one+"/other"),"reject wrong thread and unrelated links");
}
var recoveredPath=Path.Combine(root,"recovered");
var recovered=new Feed(recoveredPath);
long stamp0=new DateTimeOffset(now).ToUnixTimeSeconds();
recovered.Recover(client,[new(q.Item2,stamp0)]);
Check(recovered.Items.Single().Unread && recovered.Items[0].Popup,"missing Stop recovered");
recovered.MarkAllRead();
recovered.Recover(client,[new(q.Item2,stamp0)]);
Check(!recovered.Items.Single().Unread,"polling same completion does not mark read card unread");
recovered.Recover(client,[new(q.Item2,stamp0+20)]);
Check(recovered.Items.Single().Unread && !recovered.Items[0].Popup,"next completion updates in place");
recovered.MarkAllRead();
recovered.ClearRead();
recovered=new Feed(recoveredPath);
recovered.Recover(client,[new(q.Item2,stamp0+20)]);
Check(recovered.Items.Count==0,"cleared recovery stays cleared across restart");
recovered.Add(client,"done",q.Item2,now.AddSeconds(50));
recovered.MarkAllRead();
recovered.Recover(client,[new(q.Item2,stamp0+50)]);
Check(!recovered.Items.Single().Unread,"hook and local metadata do not double count");
Check(recovered.Items[0].DisplayName=="暂未获取对话名" && !recovered.Items[0].DisplayName.Contains('#'),"never present folder or identifier as title");
var reduced=Directory.CreateDirectory(Path.Combine(root,"reduced")).FullName;
var history=Path.Combine(reduced,"history.json");
var rows=new[]{new{Event="removed|attention|",Time=now,Unread=true},
    new{Event=client.Id+"|done|xx",Time=now,Unread=true}};
File.WriteAllText(history,System.Text.Json.JsonSerializer.Serialize(new{Items=rows,Seen=Array.Empty<string>()}));
var subset=new Feed(reduced);
Check(subset.Warning=="" && subset.Items.Single().Client==client,"missing adapter does not break other history");
subset.MarkAllRead();
Check(File.ReadAllText(history).Contains("removed|attention|") && !new Feed(reduced).Items.Single().Unread,
    "retain inactive adapter rows after saving active history");
Check(Client.All.Select(c=>c.Id).Distinct().Count()==Client.All.Length,"unique adapter identifiers");
foreach(var app in Client.All.Where(c=>!c.HasHooks)){
    Check(Alerts.Parse(app.Id,"""{"session_id":"x","hook_event_name":"Stop"}""")==null,
        app.Name+" cannot inherit a different adapter's hook");
    try{Integration.Target(app);throw new Exception("unexpected hook path");}
    catch(ArgumentException){Check(true,app.Name+" has no writable hook target");}
}
recovered.Recover(client,[new(q.Item2,stamp0+60,"error")]);
Check(recovered.Items.Single().Kind=="error" && recovered.Items[0].Popup && recovered.Items[0].Unread,"failure recovery uses its own replay key and alerts");
recovered.MarkAllRead();
recovered.Recover(client,[new(q.Item2,stamp0+60,"error")]);
Check(!recovered.Items.Single().Unread,"failure replay keeps read status");
var rapidPath=Path.Combine(root,"rapid");
var rapid=new Feed(rapidPath);
rapid.Add(client,"done","hook",now);
rapid.MarkAllRead();
rapid.ClearRead();
rapid=new Feed(rapidPath);
rapid.Recover(client,[new("hook",stamp0)]);
Check(rapid.Items.Count==0,"clear live card before first metadata poll remains cleared on restart");
rapid.Recover(client,[new("turn",stamp0)]);
rapid.MarkAllRead();
rapid.Recover(client,[new("turn",stamp0+3)]);
Check(rapid.Items.Single().Unread && !rapid.Items.Single().Popup,"distinct confirmed completion inside hook debounce survives");
rapid.MarkAllRead();
rapid.ClearRead();
rapid.Recover(client,[new("turn",stamp0+2)]);
Check(rapid.Items.Count==0,"clear also covers earlier metadata for the same key");
if(Client.All.SingleOrDefault(c=>c.Id=="today") is {} today){
    var windowPath=Path.Combine(root,"window-replies");
    var local=new Feed(windowPath);
    local.Recover(today,[new("main",stamp0,"reply"),new("task",stamp0+1)]);
    var saved=new Feed(windowPath);
    Check(saved.Items.Count==2 && saved.Items.All(n=>n.Unread && n.WindowOnly) &&
        saved.Items[1].Title=="收到回复" && saved.Items[0].Title=="本轮已结束","window-only reply and task are distinct after restart");
    saved.MarkAllRead();
    saved.Recover(today,[new("main",stamp0+3,"reply")]);
    Check(saved.Items.Single(n=>n.Key=="main").Unread,"Today consecutive user replies update within four seconds");
    saved.MarkAllRead();
    saved.ClearRead();
    saved.Recover(today,Enumerable.Range(0,420).Select(i=>new RecoveredEvent("main",stamp0+10+i,"reply")));
    saved.MarkAllRead();saved.ClearRead();
    saved=new Feed(windowPath);
    saved.Recover(today,Enumerable.Range(0,420).Select(i=>new RecoveredEvent("main",stamp0+10+i,"reply")));
    Check(saved.Items.Count==0,"large same-chat burst stays cleared after restart");
}
var livePath=Path.Combine(root,"live");
var liveFeed=new Feed(livePath);
Check(liveFeed.UpdateRunning(client,[new("active",stamp0)]) && !liveFeed.UpdateRunning(client,[new("active",stamp0)]) &&
    liveFeed.Display() is [{Kind:"running",Unread:false,Popup:false}] && liveFeed.Items.Count==0,"running shows immediately with no alert or duplicate");
liveFeed.MarkAllRead();liveFeed.ClearRead();
Check(liveFeed.Display().Count==1 && new Feed(livePath).Display().Count==0,"clear does not stop live display and restart never invents activity");
liveFeed.Add(client,"permission","active",now.AddSeconds(3));
Check(liveFeed.Display() is [{Kind:"permission",Unread:true}],"action needed takes priority over spinner");
liveFeed.MarkAllRead();
Check(liveFeed.Display() is [{Kind:"running"}],"activity resumes after action read");
liveFeed.Recover(client,[new("active",stamp0+20)]);
Check(liveFeed.Display() is [{Kind:"done",Unread:true}],"completion replaces active even before next poll");
liveFeed.UpdateRunning(client,[new("active",stamp0+25)]);
Check(liveFeed.Display() is [{Kind:"running",Unread:false}],"new round supersedes old completion");
liveFeed.UpdateRunning(client,[]);
Check(liveFeed.Running.Count==0 && liveFeed.Display() is [{Kind:"done"}],"ended run removes spinner and preserves history");
liveFeed.Hide(liveFeed.Display().Single());
liveFeed.UpdateRunning(client,[new("active",stamp0+33)]);
liveFeed.Recover(client,[new("active",stamp0+44)]);
liveFeed.MarkAllRead();liveFeed.ClearRead();
Check(liveFeed.Display().Count==0 && liveFeed.Items.Single().Unread,"hidden conversation stays hidden on activity, completion and bulk actions");
var otherClient=Client.All.First(c=>c!=client);
liveFeed.UpdateRunning(otherClient,[new("active",stamp0+33)]);
Check(liveFeed.Display().Single().Client==otherClient,"hiding a conversation is scoped to the client");
Check(new Feed(livePath).Display() is [{Kind:"done",Unread:true}],"restart restores the latest hidden card without marking it read");
CodexTests.Run(root,Check);
ClaudeTests.Run(root,Check);
AntigravityTests.Run(root,Check);
TodayTests.Run(root,Check);
Console.WriteLine("All notification tests passed");
