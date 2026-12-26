using System.Diagnostics;
using State = Workspace.Integration.State;

namespace Workspace;

internal sealed partial class Shell
{
    readonly ToolTip tips=new();
    readonly Button[] filters=new Button[3];
    readonly Dictionary<Client,State> sources=[];
    static readonly string[] modes=["全部提醒","仅重要","静音"];
    static readonly Color Amber=Color.FromArgb(153,76,15), Red=Color.FromArgb(176,51,59);
    Button settings=null!,sound=null!,markAll=null!;
    Note? pendingNote,balloonTarget;
    int filter,mode;
    string warning="";
    string ModePath=>Path.Combine(Program.Home,"reminders.txt");

    void SetUpInbox(Label heading,Button read){
        if(!test){
            try{mode=Math.Max(0,Array.IndexOf(modes,File.ReadAllText(ModePath)));}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        markAll=read;
        settings=ActionButton("通知设置",Paper,Teal,Configure,9);
        sound=ActionButton(modes[mode],Paper,Muted,()=>SetMode((mode+1)%3),9);
        tips.SetToolTip(sound,"切换桌面弹窗模式。静音时仍会记录通知。");
        side.Controls.AddRange([heading,read,rows,settings,sound]);
        for(int i=0;i<filters.Length;i++){
            int index=i;
            var button=ActionButton("",Paper,Muted,()=>{filter=index;DrawFeed();},9);
            filters[i]=button;
            side.Controls.Add(button);
        }
        RefreshSources();
    }

    void ArrangeInbox(int height){
        for(int i=0;i<filters.Length;i++)Place(filters[i],14+i*90,62,86,32);
        Place(rows,12,105,279,Math.Max(80,height-263));
        Place(settings,14,height-147,162,36);
        Place(sound,182,height-147,98,36);
    }

    void SetMode(int value){
        if(!test){
            try{Directory.CreateDirectory(Program.Home);File.WriteAllText(ModePath,modes[value]);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){status.Text="无法保存提醒偏好。";return;}
        }
        mode=value;
        sound.Text=modes[mode];
        status.Text=mode switch{1=>"仅弹出授权、输入、异常与客户端关注提醒。",2=>"已暂停桌面弹窗，通知仍保存在工作台。",_=>"已开启全部桌面提醒。"};
    }

    readonly ConversationTitles titles=new();
    bool resolving;
    long nextLookup,nextCodexCheck;
    long codexSince=DateTimeOffset.UtcNow.AddMinutes(-15).ToUnixTimeSeconds();
    async void PollInbox(){
        if(resolving)return;
        var old=Feed.Items.ToHashSet(ReferenceEqualityComparer.Instance);
        Feed.Read();
        if(!test && sources.GetValueOrDefault(Client.All[0])==State.Configured &&
            Environment.TickCount64>=nextCodexCheck){
            resolving=true;
            try{
                nextCodexCheck=Environment.TickCount64+3000;
                long until=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-2;
                var turns=await Task.Run(()=>titles.CodexCompletions(codexSince,until));
                if(IsDisposed || Disposing)return;
                Feed.RecoverCodex(turns);
                if(Feed.Warning=="")codexSince=until-30;
            }finally{resolving=false;}
        }
        var added=Feed.Items.Where(n=>!old.Contains(n)).ToArray();
        if(balloonTarget is Note target)
            balloonTarget=Feed.Items.Find(n=>n.Client==target.Client && n.Key==target.Key);
        bool renamed=false;
        if(!test && (added.Length>0 || Environment.TickCount64>=nextLookup)){
            var keys=Feed.Items.Where(n=>n.Key!="").Select(n=>(n.Client.Id,n.Key)).ToArray();
            if(keys.Length>0){
                resolving=true;
                try{
                    var names=await Task.Run(()=>titles.Lookup(keys));
                    if(IsDisposed || Disposing)return;
                    foreach(var n in Feed.Items){
                        if(names.TryGetValue((n.Client.Id,n.Key),out var title) && title!=n.Conversation){
                            n.Conversation=title;
                            renamed=true;
                        }
                    }
                }finally{resolving=false;}
            }
            nextLookup=Environment.TickCount64+(added.Length>0?6000:45000);
        }
        if(added.Length>0)Notify(added);
        else if(renamed)DrawFeed();
        if(warning!=Feed.Warning){
            warning=Feed.Warning;
            status.Text=warning==""?"通知存储已恢复":warning;
            DrawFeed();
        }
    }

    internal static Note[] ToAlert(IEnumerable<Note> batch,int mode)=>
        batch.Where(n=>n.Unread && n.Popup && mode!=2 && (mode==0 || n.Priority>0))
             .OrderByDescending(n=>n.Priority).ThenByDescending(n=>n.Time).ToArray();

    void Notify(Note[] batch){
        DrawFeed();
        var show=ToAlert(batch,mode);
        if(show.Length==0 || test)return;
        var lead=show[0];
        balloonTarget=show.Length==1?lead:null;
        string title=$"{lead.Client.Name} · {lead.Title}";
        string text=lead.DisplayName+(show.Length==1?"":$"\n另有 {show.Length-1} 条提醒");
        tray.ShowBalloonTip(4500,title,text,lead.Priority>0?ToolTipIcon.Warning:ToolTipIcon.Info);
    }

    void ShowInbox(){
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        filter=0;
        side.Visible=true;Arrange();DrawFeed();Activate();
    }

    internal void OpenNote(Note note){
        Open(note.Client,note);
    }

    internal void DrawFeed(){
        var unread=Feed.Items.Where(n=>n.Unread).ToList();
        int important=unread.Count(n=>n.Priority>0);
        string count=unread.Count>0?"  "+unread.Count:"";
        notifications.Text="通知中心"+count;
        notifications.BackColor=side.Visible?Teal:important>0?Amber:Ink;
        tray.Text=$"AI Workspace · 未读 {unread.Count} · 重要 {important}";
        markAll.Enabled=unread.Count>0;
        var labels=new[]{"全部","未读 "+unread.Count,"重要 "+important};
        for(int i=0;i<3;i++){
            filters[i].Text=labels[i];
            filters[i].BackColor=i==filter?Teal:Paper;
            filters[i].ForeColor=i==filter?Color.White:Muted;
        }
        foreach(var (a,b) in tabs){
            var total=unread.Count(n=>n.Client==a);
            b.Text=(Docks.ContainsKey(a)?"●  ":"")+a.Name+(total==0?"":"  "+total);
            b.BackColor=a==active?Color.White:Ink;
            b.ForeColor=a==active?a.Color:Color.White;
        }
        rows.SuspendLayout();
        while(rows.Controls.Count>0)rows.Controls[0].Dispose();
        if(Feed.Warning!=""){
            var error=LabelOf(Feed.Warning,9,Red);
            error.Size=new Size(S(246),S(42));rows.Controls.Add(error);
        }
        var visible=Feed.Items.Where(n=>filter==0 || n.Unread && (filter==1 || n.Priority>0))
            .OrderByDescending(n=>n.Unread).ThenByDescending(n=>n.Unread?n.Priority:0)
            .ThenByDescending(n=>n.Time).ToArray();
        if(visible.Length==0){
            string message=filter switch{
                1=>"未读消息已处理完",2=>"暂无重要提醒",
                _ when sources.Values.Contains(State.Configured)=>"暂无通知\n\n已配置的客户端触发事件后，\n提醒会出现在这里。",
                _=>"还没有接入通知\n\n点击下方「通知设置」，\n选择要接收提醒的客户端。"
            };
            var blank=LabelOf(message,10,Muted);
            blank.Size=new Size(S(250),S(135));blank.Padding=new Padding(S(8));rows.Controls.Add(blank);
        }
        foreach(var note in visible){
            string when=note.Time.ToString(note.Time.Date==DateTime.Today?"HH:mm:ss":"MM/dd HH:mm");
            Color source=note.Client.Color;
            Color tint=note.Client.Id switch{
                "codex"=>Color.FromArgb(234,243,255),"claude"=>Color.FromArgb(255,241,230),
                _=>Color.FromArgb(243,239,255)};
            var b=ActionButton("",note.Unread?tint:Color.White,Ink,()=>OpenNote(note),10);
            b.AccessibleName=$"{note.Client.Name} · {note.DisplayName} · {note.Title} · {when}";
            const TextFormatFlags wrap=TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl;
            int titleHeight=Math.Clamp(TextRenderer.MeasureText(note.DisplayName,b.Font,new Size(S(222),int.MaxValue),wrap).Height,S(22),S(82));
            b.Size=new Size(S(246),S(61)+titleHeight);
            b.Margin=new Padding(S(2),0,S(2),S(7));
            b.Paint+=(_,e)=>{
                var g=e.Graphics;
                var accent=note.Kind=="error"?Red:note.Priority>0?Amber:Teal;
                using var bar=new SolidBrush(source);
                g.FillRectangle(bar,0,S(4),S(4),b.Height-S(8));
                if(note.Unread)g.FillEllipse(bar,S(14),S(14),S(7),S(7));
                void Line(string text,int x,int y,int w,Color color,Font font,bool right=false){
                    var flags=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|
                        TextFormatFlags.VerticalCenter|(right?TextFormatFlags.Right:TextFormatFlags.Left);
                    TextRenderer.DrawText(g,text,font,new Rectangle(S(x),S(y),S(w),S(21)),color,flags);
                }
                Line(note.Client.Name,note.Unread?25:12,7,111,source,Font);
                Line(when,130,7,104,Muted,Font,true);
                TextRenderer.DrawText(g,note.DisplayName,b.Font,new Rectangle(S(12),S(31),S(222),titleHeight),Ink,
                    wrap|TextFormatFlags.EndEllipsis);
                int labelY=34+(int)Math.Round(titleHeight*96d/DeviceDpi);
                Line(note.Title,12,labelY,93,note.Unread?accent:Muted,Font);
                Line(note.Detail,105,labelY,129,Muted,Font,true);
            };
            tips.SetToolTip(b,b.AccessibleName+"\n"+(note.Project==""?"":note.Project+" · ")+"点击切换到该客户端");
            rows.Controls.Add(b);
        }
        rows.ResumeLayout();
    }

    void RefreshSources(){
        foreach(var app in Client.All){
            if(test){sources[app]=State.NotConfigured;continue;}
            try{sources[app]=Integration.Inspect(Integration.Target(app),Alerts.Template(app,Application.ExecutablePath));}
            catch(ArgumentException){sources[app]=State.Unavailable;}
        }
        settings.Text=$"通知设置   {sources.Values.Count(v=>v==State.Configured)}/{Client.All.Length}";
        tips.SetToolTip(settings,"数字表示配置匹配的客户端数量。点击查看各来源最后收到的事件。");
    }

    void Configure(){
        RefreshSources();
        var menu=new ContextMenuStrip();
        var available=Client.All.Where(app=>sources[app]==State.NotConfigured &&
            !File.Exists(Integration.Backup(Integration.Target(app)))).ToArray();
        if(available.Length>1){
            menu.Items.Add($"启用全部可用来源（{available.Length}）",null,(_,_)=>ChangeSources(available,false));
            menu.Items.Add(new ToolStripSeparator());
        }
        foreach(var app in Client.All){
            string path=Integration.Target(app);
            var state=sources[app];
            string label=state switch{
                State.Configured=>"已配置",State.Partial=>"命令不匹配",State.Disabled=>"钩子已禁用",
                State.Missing=>"配置文件缺失",State.Unavailable=>"配置不可用",_=>"未接入"};
            var last=Feed.Items.FirstOrDefault(n=>n.Client==app && n.Kind!="attention");
            var item=new ToolStripMenuItem($"{app.Name}    {label}");
            item.DropDownItems.Add(last==null?"列表中无事件记录":"最近保留 "+last.Time.ToString("MM/dd HH:mm:ss")).Enabled=false;
            bool backup=File.Exists(Integration.Backup(path));
            if(backup || state==State.NotConfigured)
                item.DropDownItems.Add(backup?"撤销本次接入":"启用提醒",null,(_,_)=>ChangeSources([app],backup));
            if(state==State.Configured && app.Id=="codex")
                item.DropDownItems.Add("如未收到，请在 /hooks 审阅命令").Enabled=false;
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("发送本机测试弹窗",null,(_,_)=>{
            balloonTarget=null;
            tray.ShowBalloonTip(4000,"工作台通知测试","仅测试系统弹窗，未触发客户端任务。",ToolTipIcon.Info);
        });
        menu.Items.Add("清除已读记录",null,(_,_)=>{Feed.ClearRead();DrawFeed();}).Enabled=Feed.Items.Any(n=>!n.Unread);
        menu.Items.Add("导出配置示例与说明",null,(_,_)=>{
            try{Process.Start(new ProcessStartInfo(Export()){UseShellExecute=true});}
            catch(Exception e){status.Text=e.Message;}
        });
        menu.Closed+=(_,_)=>BeginInvoke(()=>menu.Dispose());
        menu.Show(Cursor.Position);
    }

    void ChangeSources(Client[] apps,bool undo){
        string paths=string.Join("\n",apps.Select(app=>app.Name+"   "+Integration.Target(app)));
        string msg=undo?"撤销本次接入并恢复配置备份？如配置已变化则停止恢复。":
            "追加本机通知命令并保存 .AIWorkspace.bak 备份？\n\n原有处理器保留，JSON 格式会重排。同机命令行也可能触发通知。本机记录应用、事件类别、时间、工作目录末级名称和会话短摘要，从本机索引匹配对话名并在通知和弹窗中显示，不代为授权。移动程序前请先撤销。";
        if(MessageBox.Show(this,msg+"\n\n"+paths+"\n\n"+Application.ExecutablePath,"通知接入",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        List<string> results=[];
        foreach(var app in apps){
            try{
                Integration.Change(Integration.Target(app),Alerts.Template(app,Application.ExecutablePath),undo);
                results.Add(app.Name+(undo?" 已恢复":" 已配置"));
            }catch(Exception e){results.Add(app.Name+" 未更改。"+e.Message);}
        }
        RefreshSources();DrawFeed();
        string tip=undo?"":"\n\n请在新会话核对提醒。Codex 可能需要在 /hooks 审阅新命令。";
        MessageBox.Show(this,string.Join("\n",results)+tip,"通知接入");
    }
}
