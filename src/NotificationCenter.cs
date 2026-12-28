using System.Diagnostics;
using State = Workspace.Integration.State;

namespace Workspace;

internal sealed partial class Shell
{
    readonly ToolTip tips=new();
    readonly FluentButton[] filters=new FluentButton[3];
    readonly Dictionary<Client,State> sources=[];
    static readonly string[] modes=["全部提醒","仅重要","静音"];
    static readonly Color Amber=Color.FromArgb(153,76,15), Red=Color.FromArgb(176,51,59);
    FluentButton settings=null!,sound=null!,markAll=null!;
    Note? pendingNote,balloonTarget;
    CancellationTokenSource? navigation;
    int filter,mode;
    string warning="";
    string ModePath=>Path.Combine(Program.Home,"reminders.txt");

    readonly System.Windows.Forms.Timer spinTimer=new(){Interval=65};
    readonly List<FluentButton> spinners=[];
    readonly HashSet<long> hiddenHub=[];
    readonly ToolTip previews=new(){OwnerDraw=true,ShowAlways=true,InitialDelay=250,ReshowDelay=100,AutoPopDelay=30000};
    readonly Dictionary<Control,(Size Size,Action<Graphics,Size> Draw)> previewCards=[];
    const int CardWidth=SideWidth-36,CompactHeight=36,StatusLeft=CardWidth-52;
    void SetUpInbox(Label heading,FluentButton read){
        spinTimer.Tick+=(_,_)=>{
            if(!rows.Visible || WindowState==FormWindowState.Minimized)return;
            foreach(var b in spinners)if(b.Visible)b.Invalidate(new Rectangle(S(StatusLeft),S(6),S(24),S(24)));
        };
        previews.Popup+=(_,e)=>{
            if(e.AssociatedControl is {} row && previewCards.TryGetValue(row,out var preview))
                e.ToolTipSize=preview.Size;
            else e.Cancel=true;
        };
        previews.Draw+=(_,e)=>{
            if(e.AssociatedControl is {} row && previewCards.TryGetValue(row,out var preview)){
                e.Graphics.Clear(Color.White);
                e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                preview.Draw(e.Graphics,preview.Size);
                ControlPaint.DrawBorder(e.Graphics,e.Bounds,Line,ButtonBorderStyle.Solid);
            }
        };
        Disposed+=(_,_)=>{spinTimer.Dispose();previews.Dispose();};
        if(!test){
            try{mode=Math.Max(0,Array.IndexOf(modes,File.ReadAllText(ModePath)));}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        markAll=read;
        settings=ActionButton("通知设置",Color.White,Ink,Configure,"\uE713",true);
        sound=ActionButton(modes[mode],Color.White,Ink,()=>SetMode((mode+1)%3),"\uEA8F",true);
        if(mode==2)sound.Symbol="\uE74F";
        tips.SetToolTip(sound,"切换桌面弹窗模式。静音时仍会记录通知。");
        side.Controls.AddRange([heading,read,rows,settings,sound]);
        for(int i=0;i<filters.Length;i++){
            int index=i;
            var button=ActionButton("",Paper,Muted,()=>{filter=index;DrawFeed();});
            filters[i]=button;
            side.Controls.Add(button);
        }
        RefreshSources();
    }

    void ArrangeInbox(int height){
        int step=(SideWidth-30)/3;
        for(int i=0;i<filters.Length;i++)Place(filters[i],17+i*step,59,step-4,32);
        int footer=height-HeaderHeight-38-2-53;
        Place(rows,15,104,SideWidth-15,Math.Max(80,footer-114));
        Place(settings,15,footer,158,38);
        Place(sound,181,footer,SideWidth-196,38);
    }

    void SetMode(int value){
        if(!test){
            try{Directory.CreateDirectory(Program.Home);File.WriteAllText(ModePath,modes[value]);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){status.Text="无法保存提醒偏好。";return;}
        }
        mode=value;
        sound.Text=modes[mode];
        sound.Symbol=mode==2?"\uE74F":"\uEA8F";
        status.Text=mode switch{1=>"仅弹出授权、输入、异常与客户端关注提醒。",2=>"已暂停桌面弹窗，通知仍保存在工作台。",_=>"已开启全部桌面提醒。"};
    }

    readonly ConversationTitles titles=new();
    bool resolving;
    long nextLookup,nextCompletionCheck;
    readonly Dictionary<Client,long> completionSince=[];
    readonly Dictionary<Client,long> lastLiveRead=[];
    async void PollInbox(){
        if(resolving)return;
        var old=Feed.Items.ToHashSet(ReferenceEqualityComparer.Instance);
        bool activityChanged=false;
        Feed.Read();
        if(!test && Environment.TickCount64>=nextCompletionCheck){
            resolving=true;
            try{
                nextCompletionCheck=Environment.TickCount64+3000;
                long until=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-2;
                foreach(var app in Client.All){
                    if(!CanRecover(app)){
                        activityChanged|=Feed.UpdateRunning(app,[]);
                        continue;
                    }
                    long since=completionSince.GetValueOrDefault(app,until-86400);
                    List<RecoveredEvent>? turns=null;
                    List<RunningChat>? live=null;
                    try{
                        (turns,live)=await Task.Run(()=>(app.CompletionReader?.Invoke(titles,since,until),app.Running(titles,until+2)));
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or DllNotFoundException or
                         EntryPointNotFoundException or System.Text.Json.JsonException or InvalidDataException){}
                    if(IsDisposed || Disposing)return;
                    if(!CanRecover(app))continue;
                    if(live!=null)lastLiveRead[app]=until;
                    if(live!=null || until-lastLiveRead.GetValueOrDefault(app)>30)
                        activityChanged|=Feed.UpdateRunning(app,live??[]);
                    if(turns==null)continue;
                    Feed.Recover(app,turns);
                    if(Feed.Warning=="")completionSince[app]=until-900;
                }
            }finally{resolving=false;}
        }
        var added=Feed.Items.Where(n=>!old.Contains(n)).ToArray();
        if(balloonTarget is Note target)
            balloonTarget=Feed.Items.Find(n=>n.Client==target.Client && n.Key==target.Key);
        bool renamed=false;
        if(!test && (activityChanged || added.Length>0 || Environment.TickCount64>=nextLookup)){
            var keys=Feed.Items.Concat(Feed.Running).Where(n=>!n.WindowOnly).Select(n=>(n.Client.Id,n.Key)).Distinct().ToArray();
            if(keys.Length>0){
                resolving=true;
                try{
                    var names=await Task.Run(()=>titles.Lookup(keys));
                    if(IsDisposed || Disposing)return;
                    foreach(var n in Feed.Items.Concat(Feed.Running)){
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
        else if(renamed || activityChanged)DrawFeed();
        if(warning!=Feed.Warning){
            warning=Feed.Warning;
            status.Text=warning==""?"通知存储已恢复":warning;
            DrawFeed();
        }
    }

    bool CanRecover(Client app)=>app.HasHooks?sources.GetValueOrDefault(app)==State.Configured:Docks.ContainsKey(app);

    internal static Note[] ToAlert(IEnumerable<Note> batch,int mode)=>
        batch.Where(n=>n.Unread && n.Popup && mode!=2 && (mode==0 || n.Priority>0))
             .OrderByDescending(n=>n.Priority).ThenByDescending(n=>n.Time).ToArray();

    void Notify(Note[] batch){
        DrawFeed();
        var show=ToAlert(batch.Where(Feed.Visible),mode);
        if(show.Length==0 || test)return;
        var lead=show[0];
        balloonTarget=show.Length==1?lead:null;
        string title=$"{lead.Client.Name} · {lead.Title}";
        string text=(lead.Kind=="update"?"点击打开 "+lead.Client.Name:lead.DisplayName)+(show.Length==1?"":$"\n另有 {show.Length-1} 条提醒");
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

    // Both attached windows and clients started on demand arrive here after selection.
    async void FollowNote(Note note){
        if(note.WindowOnly){
            Feed.MarkRead(note);DrawFeed();return;
        }
        var app=note.Client;
        var dock=Docks[app];
        using var request=new CancellationTokenSource(TimeSpan.FromSeconds(9));
        navigation=request;
        status.Text=app.Name+"    ·    正在定位原对话…";
        string? failure;
        try{
            var token=request.Token;
            // Fixture windows must never launch a real client's URI.
            failure=test?TestNavigation?.Invoke(note):
                await Task.Run(()=>app.Navigate(new ConversationWindow(dock.Window,token),titles,note.Key),token)
                    .WaitAsync(token);
        }catch(OperationCanceledException){
            failure="定位已取消或超时，请重试。";
        }catch(Exception){
            failure="无法打开原对话，请检查桌面客户端和系统链接设置。";
        }
        if(navigation!=request)return;
        navigation=null;
        if(IsDisposed || Disposing || active!=app || Docks.GetValueOrDefault(app)!=dock || !dock.Alive)return;
        if(failure==null){
            // A newer event for the same thread may have arrived while navigating.
            Feed.MarkRead(note);DrawFeed();
            status.Text=app.Name+"    ·    已定位原对话";
        }else status.Text=app.Name+"    ·    "+failure;
    }

    internal Func<Note,string?>? TestNavigation;

    void CancelNavigation(){
        navigation?.Cancel();
        navigation=null;
    }

    void AddInboxCard(FluentButton b,string key,string title,string symbol,Color color,
        Client? client,bool unread,bool running,Action remove,Action open,string hint,Action<Graphics,Size> preview){
        previewCards[b]=(b.Size,preview);
        previews.SetToolTip(b,hint);
        b.Tag=key;
        b.Margin=new Padding(0,0,0,S(4));
        b.Size=new Size(S(CardWidth),S(CompactHeight));
        b.Radius=7;
        b.Content=(g,card)=>{
            if(client==null)DrawHubIcon(g,S(9),S(10),S(16));
            else Mark(g,client,S(9),S(10),S(16));
            if(unread){
                using var dot=new SolidBrush(client?.Color??Accent);
                g.FillEllipse(dot,S(22),S(7),S(5),S(5));
            }
            Write(g,title.ReplaceLineEndings(" "),unread||running?Strong:Body,Ink,new(S(33),0,S(StatusLeft-33-4),card.Height));
            if(running)Spin(g,color,new(S(StatusLeft+5),S(12),S(12),S(12)));
            else Write(g,symbol,Symbols,color,new(S(StatusLeft),0,S(22),card.Height),TextFormatFlags.HorizontalCenter);
        };
        var close=ActionButton("本次移除，重启工作台后恢复",b.BackColor,Muted,()=>{
            previews.Hide(b);
            remove();
            DrawFeed();
        });
        close.Visible=false;
        close.SetBounds(S(CardWidth-26),S(5),S(24),S(25));
        close.Content=(g,t)=>Write(g,"\uE711",Symbols,Muted,t.ClientRectangle,TextFormatFlags.HorizontalCenter);
        tips.SetToolTip(close,close.Text);
        b.Controls.Add(close);
        void LeaveRow(object? sender,EventArgs e){
            if(!b.ClientRectangle.Contains(b.PointToClient(Cursor.Position)))close.Visible=false;
        }
        b.MouseEnter+=(_,_)=>close.Visible=true;
        b.MouseLeave+=LeaveRow;
        close.MouseLeave+=LeaveRow;
        b.Click+=(_,_)=>{previews.Hide(b);open();};
        rows.Controls.Add(b);
    }

    void Spin(Graphics g,Color color,Rectangle circle){
        using var track=new Pen(Mix(Color.White,color,30),S(2));
        using var arc=new Pen(color,S(2)){StartCap=System.Drawing.Drawing2D.LineCap.Round,EndCap=System.Drawing.Drawing2D.LineCap.Round};
        g.DrawEllipse(track,circle);
        g.DrawArc(arc,circle,(int)(Environment.TickCount64%1000)*0.36f,105);
    }

    internal void DrawFeed(){
        var cards=Feed.Display();
        var unread=cards.Where(n=>n.Unread).ToList();
        int important=unread.Count(n=>n.Priority>0);
        string count=unread.Count>0?"  "+unread.Count:"";
        notifications.Text="通知中心"+count;
        SetSegment(notifications,side.Visible);
        int unreadCount=unread.Count;
        notifications.Content=(g,b)=>DrawSegment(g,b,unreadCount);
        tray.Text=$"Polaris {VersionLabel} · 未读 {unread.Count} · 重要 {important}";
        markAll.Enabled=unread.Count>0;
        var labels=new[]{"全部","未读 "+unread.Count,"重要 "+important};
        for(int i=0;i<3;i++){
            filters[i].Text=labels[i];
            filters[i].BackColor=i==filter?Accent:Paper;
            filters[i].ForeColor=i==filter?Color.White:Muted;
        }
        foreach(var (a,b) in tabs){
            var total=unread.Count(n=>n.Client==a);
            b.Text=(Docks.ContainsKey(a)?"●  ":"")+a.Name+(total==0?"":"  "+total);
            b.BackColor=a==active?Color.White:Paper;
            b.Border=a==active?Mix(Color.White,a.Color,50):null;
            b.ForeColor=a==active?Ink:Muted;
            b.Content=(g,button)=>Tab(g,button,a,total);
            b.Invalidate();
        }
        spinners.Clear();
        spinTimer.Stop();
        int scroll=-rows.AutoScrollPosition.Y;
        rows.SuspendLayout();
        rows.BackColor=Paper;
        previews.RemoveAll();
        previewCards.Clear();
        while(rows.Controls.Count>0)rows.Controls[0].Dispose();
        if(projectNotice!="")DrawProjectNotice();
        DrawHubCards();
        if(Feed.Warning!=""){
            var error=LabelOf(Feed.Warning,9,Red);
            error.Size=new Size(S(286),S(42));rows.Controls.Add(error);
        }
        var visible=cards.Where(n=>filter==0 || n.Unread && (filter==1 || n.Priority>0))
            .OrderByDescending(n=>n.Unread && n.Priority>0).ThenByDescending(n=>n.Kind=="running")
            .ThenByDescending(n=>n.Unread).ThenByDescending(n=>n.Unread?n.Priority:0)
            .ThenByDescending(n=>n.Time).ToArray();
        if(visible.Length==0 && projectNotice=="" && !hubData.Pending.Any(c=>!hiddenHub.Contains(c.Id))){
            string message=filter switch{
                1=>"未读消息已处理完",2=>"暂无重要提醒",
                _ when sources.Values.Contains(State.Configured)=>"暂无通知\n\n已配置的客户端触发事件后，\n提醒会出现在这里。",
                _=>"还没有接入通知\n\n点击下方「通知设置」，\n选择要接收提醒的客户端。"
            };
            var blank=LabelOf(message,10,Muted);
            blank.Size=new Size(S(SideWidth-36),S(94));
            blank.TextAlign=ContentAlignment.TopCenter;
            var bell=LabelOf("\uEA8F",10,Accent);
            bell.Font=BigSymbols;
            bell.TextAlign=ContentAlignment.MiddleCenter;
            bell.Size=new Size(blank.Width,S(55));
            bell.Margin=new Padding(0,S(60),0,0);
            rows.Controls.AddRange([bell,blank]);
        }
        foreach(var note in visible){
            string when=note.Time.ToString(note.Time.Date==DateTime.Today?"HH:mm:ss":"MM/dd HH:mm");
            Color source=note.Client.Color;
            bool running=note.Kind=="running";
            bool highlighted=note.Unread || running;
            var b=ActionButton("",highlighted?Mix(Color.White,source,9):Color.White,Ink,null,border:true);
            b.HoverAccent=source;
            if(running)spinners.Add(b);
            b.Radius=10;
            b.Border=Mix(Color.White,source,highlighted?42:18);
            b.AccessibleName=$"{note.Client.Name} · {note.DisplayName} · {note.Title} · {when}";
            const int width=CardWidth;
            var titleFont=note.Unread || running?Strong:Body;
            int titleHeight=Math.Clamp(TextRenderer.MeasureText(note.DisplayName,titleFont,new Size(S(width-28),int.MaxValue),Wrap).Height,S(21),S(85));
            b.Size=new Size(S(width),S(80)+titleHeight);
            var color=running?source:note.Kind=="error"?Red:note.Priority>0?Amber:Color.FromArgb(21,113,83);
            string symbol=note.Kind switch{
                "permission"=>"\uE72E","input"=>"\uE70F","error"=>"\uE783","done"=>"\uE73E",
                "reply"=>"\uE8BD","update"=>"\uE715",_=>"\uEA8F"};
            void Preview(Graphics g,Size card){
                int w=card.Width;
                Mark(g,note.Client,S(14),S(12),S(18));
                Write(g,note.Client.Name,ClientFont,source,new Rectangle(S(40),S(9),S(86),S(23)));
                int end=w-S(note.Unread?30:14);
                Write(g,when,Caption,Muted,new Rectangle(end-S(94),S(9),S(94),S(23)),TextFormatFlags.Right);
                if(note.Unread){
                    using var dot=new SolidBrush(source);
                    g.FillEllipse(dot,w-S(21),S(17),S(7),S(7));
                }
                TextRenderer.DrawText(g,note.DisplayName,titleFont,new Rectangle(S(11),S(38),S(width-28),titleHeight),Ink,
                    Wrap|TextFormatFlags.EndEllipsis);
                int y=card.Height-S(32);
                if(running)Spin(g,color,new(S(16),y+S(4),S(13),S(13)));
                else Write(g,symbol,Symbols,color,new Rectangle(S(14),y,S(19),S(22)));
                Write(g,note.Title,Caption,color,new Rectangle(S(36),y,S(106),S(22)));
                Write(g,note.Detail,Caption,Muted,new Rectangle(S(143),y,w-S(157),S(22)),TextFormatFlags.Right);
            }
            AddInboxCard(b,note.Client.Id+":"+note.Key,note.DisplayName,symbol,color,note.Client,note.Unread,
                running,()=>Feed.Hide(note),()=>OpenNote(note),b.AccessibleName+(note.Detail==""?"":" · "+note.Detail),Preview);
        }
        if(spinners.Count>0)spinTimer.Start();
        rows.ResumeLayout();
        if(scroll>0)rows.AutoScrollPosition=new Point(0,scroll);
    }

    void RefreshSources(){
        foreach(var app in Client.All){
            if(!app.HasHooks)continue;
            if(test){sources[app]=State.NotConfigured;continue;}
            try{sources[app]=Integration.Inspect(Integration.Target(app),Alerts.Template(app,Application.ExecutablePath));}
            catch(ArgumentException){sources[app]=State.Unavailable;}
        }
        settings.Text=sources.Count==0?"通知设置":$"通知设置   {sources.Values.Count(v=>v==State.Configured)}/{sources.Count}";
        tips.SetToolTip(settings,"数字仅统计支持会话钩子的客户端。点击查看各来源最后收到的事件。");
    }

    void Configure(){
        var menu=NotificationMenu(false);
        menu.Closed+=(_,e)=>BeginInvoke(()=>{
            menu.Dispose();
            if(e.CloseReason==ToolStripDropDownCloseReason.Keyboard)ReturnClientFocus(settings);
        });
        ShowSettingsMenu(menu);
    }

    internal void ShowSettingsMenu(ContextMenuStrip menu)=>
        menu.Show(settings,new Point(0,-S(6)),ToolStripDropDownDirection.AboveRight);

    void PopulateSettings(ContextMenuStrip menu){
        var available=sources.Keys.Where(app=>sources[app]==State.NotConfigured &&
            !File.Exists(Integration.Backup(Integration.Target(app)))).ToArray();
        if(available.Length>1){
            MenuItem(menu,$"启用全部可用来源（{available.Length}）","\uE8FB",()=>ChangeSources(available,false));
            menu.Items.Add(new ToolStripSeparator());
        }
        foreach(var app in Client.All){
            var state=sources.GetValueOrDefault(app);
            bool ready=CanRecover(app);
            string label=!app.HasHooks?(ready?"已接入":"未接入"):state switch{
                State.Configured=>"已配置",State.Partial=>"命令不匹配",State.Disabled=>"钩子已禁用",
                State.Missing=>"配置文件缺失",State.Unavailable=>"配置不可用",_=>"未接入"};
            var item=MenuItem(menu,app.Name,client:app,badge:label,ready:ready);
            var sub=PopupMenu();
            item.DropDown=sub;
            item.Disposed+=(_,_)=>sub.Dispose();
            var last=Feed.Items.FirstOrDefault(n=>n.Client==app && !n.Background && n.Kind!="attention");
            MenuItem(sub,last==null?"列表中无事件记录":"最近保留 "+last.Time.ToString("MM/dd HH:mm:ss"),"\uE823");
            if(!app.HasHooks){
                MenuItem(sub,app.CompletionReader==null?"仅窗口请求关注":
                    ready?"消息更新、任务结束、回复和窗口关注":"接入窗口后接收提醒","\uE946");
                continue;
            }
            bool backup=File.Exists(Integration.Backup(Integration.Target(app)));
            if(backup || state==State.NotConfigured)
                MenuItem(sub,backup?"撤销本次接入":"启用提醒",backup?"\uE7A7":"\uEA8F",()=>ChangeSources([app],backup));
            if(state==State.Configured && app.ReviewHint!="")
                MenuItem(sub,app.ReviewHint,"\uE946");
        }
        menu.Items.Add(new ToolStripSeparator());
        MenuItem(menu,"发送本机测试弹窗","\uE7ED",()=>{
            balloonTarget=null;
            tray.ShowBalloonTip(4000,"工作台通知测试","仅测试系统弹窗，未触发客户端任务。",ToolTipIcon.Info);
        });
        MenuItem(menu,"清除已读记录","\uE74D",()=>{Feed.ClearRead();DrawFeed();}).Enabled=Feed.Items.Any(n=>!n.Unread && Feed.Visible(n));
        MenuItem(menu,"导出配置示例与说明","\uE74E",()=>{
            try{Process.Start(new ProcessStartInfo(Export()){UseShellExecute=true});}
            catch(Exception e){status.Text=e.Message;}
        });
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
        string tip=undo?"":"\n\n请在新会话核对提醒。请在通知设置中查看客户端提示。";
        MessageBox.Show(this,string.Join("\n",results)+tip,"通知接入");
    }
}
