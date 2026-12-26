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
var client=Client.All[0];
Check(feed.Read()==0 && Directory.GetFiles(root).Length==0,"empty read does not write");
Emit("codex|input|a",1);
Emit("codex|input|a",3);
Emit("codex|permission|b|"+B64("开发 测试"),4);
Emit("claude|input|a",5);
Emit("codex|done|a",6);
Emit("antigravity|attention|",7);
Emit("codex|permission|a",8);
Check(feed.Read()==6 && feed.Items.Count==6 && feed.Items[0].Time>feed.Items[^1].Time,"two formats, same-session dedup, timestamp order");
Check(feed.Items.Count(x=>!x.Unread)==1 && !feed.Items[^1].Unread && feed.Items.Single(x=>x.Key=="b").Project=="开发 测试","done resolves only previous same client/key, all other sessions preserved");
Check(feed.Items.Select(x=>x.Priority).SequenceEqual(new[]{2,1,0,2,2,2}),"priorities");
Check(Directory.GetFiles(root,"*.evt").Length==0 && feed.Read()==0 && File.Exists(state),"consumption");
Check(feed.Add(client,"error","a",now.AddSeconds(10)) && feed.Items[0].Priority==1 && !feed.Items[1].Unread,"error resolves prior permission");
Check(!feed.Add(client,"error","a",now.AddSeconds(13)) && feed.Add(client,"error","a",now.AddSeconds(14)),"4s boundary");
Check(!feed.Add(client,"error","a|",now) && !feed.Add(client,"done","",now),"reject unsafe Add");
feed=new Feed(root);
Check(feed.Items.Count==8 && feed.Items.Count(n=>!n.Unread)==2 && feed.Read()==0,"restart retains read and unread");
var selected=feed.Items[0];
feed.MarkRead(selected);
Check(!selected.Unread && new Feed(root).Items.Count(n=>!n.Unread)==3,"single mark durable");
feed.ClearRead();
Check(new Feed(root).Items.Count==5 && feed.Items.All(n=>n.Unread),"clear read only");
feed.MarkAllRead();
Check(new Feed(root).Items.All(n=>!n.Unread),"mark all durable");
feed.ClearRead();
Check(new Feed(root).Items.Count==0,"cleared state durable");
Emit("codex|input|replay",1,"abc");
Check(feed.Read()==1,"replay first");
feed.MarkAllRead();
feed.ClearRead();
Emit("codex|input|replay",15,"abc");
feed=new Feed(root);
Check(feed.Read()==0 && feed.Items.Count==0,"replay after clearing and restart");
var invalid=new[]{"fake|input|a","codex|unknown|a","codex|done|","claude|permission|a b","codex|input|é","codex|error|"+new string('a',65),"codex|error|a|!?","codex|error|a|/w==","codex|input|a|"+B64("../x"),"codex|input|a|"+B64(@"C:\root"),"codex|input|a|"+B64("a\tb"),"codex|input|a|"+B64(new string('x',81)),"codex|done|a|"+new string(' ',1024)};
foreach(var line in invalid)Emit(line);
string locked=Emit("claude|input|locked");
using(var hold=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None)){
    Emit("codex|error|a-b_c012");
    Check(feed.Read()==1 && feed.Items.Single().Key=="a-b_c012","invalid/oversize/locked files do not block valid event");
}
Check(feed.Read()==1 && feed.Items[0].Key=="locked","unlock and retry");
var retry=Emit("codex|input|pending");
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
for(int i=0;i<201;i++)Emit("codex|permission|K"+i,i);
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
var partial=Emit("claude|done|two",1);
using(var lockedBackup=File.Open(state+".bak",FileMode.Open,FileAccess.Read,FileShare.None)){
    Check(feed.Read()==1 && File.Exists(partial) && feed.Warning!="","backup failure retains event");
}
feed=new Feed(root);
Check(feed.Read()==0 && feed.Items.Count==2 && !File.Exists(partial),"restart after partial commit without replay");
Check(File.ReadAllBytes(state).SequenceEqual(File.ReadAllBytes(state+".bak")),"repair stale mirror after restart");
var after=Emit("claude|input|later",2);
using(var hold=File.Open(state,FileMode.Open,FileAccess.Read,FileShare.None)){
    feed=new Feed(root);
    Check(feed.Warning!="" && feed.Read()==0 && File.Exists(after),"locked history on startup does not overwrite previous state");
}
Check(feed.Read()==1 && feed.Items.Count==3 && !File.Exists(after),"reload history and new event after unlock");
File.WriteAllText(state,"{broken");
File.WriteAllText(state+".bak","{broken");
Emit("codex|input|after-corruption");
feed=new Feed(root);
Check(feed.Read()==1 && feed.Warning!="" && Directory.GetFiles(root,"*.broken").Length==2,"corrupted pair preserved and surfaced, new data still processed");

var seq = new Feed(Path.Combine(root,"sequence"));
Check(seq.Add(client,"permission","ab",now) && seq.Add(client,"done","ab",now.AddSeconds(1)) &&
    seq.Add(client,"permission","ab",now.AddSeconds(2)) && seq.Items[0].Unread,"second permission across turns survives debounce");
Console.WriteLine("All feed tests passed");
