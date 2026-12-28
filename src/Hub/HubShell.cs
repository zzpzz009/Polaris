namespace Workspace;

internal sealed partial class Shell
{
    readonly CancellationTokenSource hubStop=new();
    readonly HubClient hubClient=new();
    HubSnapshot hubData=new([],[]);
    FluentButton hubTab=null!;
    System.Windows.Forms.Integration.ElementHost? hubHost;
    HubBoard? board;
    DateTime hubDue,hubLast;
    bool readingHub,writingHub,hubOnline;
    int hubEpoch;
    string hubStatus="正在连接中台…";

    static void DrawHubIcon(Graphics g,int x,int y,int size){
        var state=g.Save();
        g.TranslateTransform(x,y);
        g.ScaleTransform(size/20f,size/20f);
        using var fill=new System.Drawing.Drawing2D.LinearGradientBrush(new Point(3,0),new Point(16,12),
            Color.FromArgb(42,185,230),Color.FromArgb(44,91,224));
        g.FillPolygon(fill,new Point[]{new(10,0),new(20,5),new(10,10),new(0,5)});
        using var pen=new Pen(Accent,2.2f){LineJoin=System.Drawing.Drawing2D.LineJoin.Round};
        g.DrawLines(pen,new Point[]{new(1,10),new(10,14),new(19,10)});
        g.DrawLines(pen,new Point[]{new(1,14),new(10,18),new(19,14)});
        g.Restore(state);
    }

    void SetupHub(){
        hubTab=ActionButton("中台",Paper,Muted,()=>ShowHub());
        nav.Controls.Add(hubTab);
        tips.SetToolTip(hubTab,"中台进度与待办");
    }
    void UpdateHubTab(bool selected){
        var total=hubData.Pending.Count();
        hubTab.Text=total==0?"中台":"中台 "+total;
        hubTab.Content=(g,b)=>Tab(g,b,null,total);
        hubTab.BackColor=selected?Tint:Paper;
        hubTab.ForeColor=selected?Accent:Ink;
        hubTab.Border=selected?Mix(Color.White,Accent,40):null;
        hubTab.Invalidate();
    }
    internal void ShowHub(long card=0){
        SelectTab(null);
        side.Visible=false;home.Visible=false;
        if(hubHost==null){
            board=new HubBoard(RefreshHub,AnswerHub);
            hubHost=new(){Child=board.Frame(),Dock=DockStyle.Fill};
            stage.Controls.Add(hubHost);
        }
        hubHost.Visible=true;hubHost.BringToFront();Arrange();
        UpdateHubTab(true);
        status.Text="中台    ·    "+hubStatus;
        board!.Update(hubData,hubOnline,hubStatus);
        if(card>0)board.Locate(card);
        if(!test)RefreshHub();
    }
    async void RefreshHub(){
        if(!readingHub&&!writingHub&&!hubStop.IsCancellationRequested)await LoadHub();
    }
    async Task LoadHub(){
        int epoch=hubEpoch;
        readingHub=true;
        HubSnapshot? snapshot=null;
        try{
            snapshot=await hubClient.Read(hubStop.Token);
        }catch(Exception){snapshot=null;}
        if(hubStop.IsCancellationRequested)return;
        try{await InvokeAsync(()=>ApplySnapshot(epoch,snapshot),hubStop.Token);}
        catch(OperationCanceledException){}
    }
    void ApplySnapshot(int epoch,HubSnapshot? snapshot){
        if(epoch!=hubEpoch||hubStop.IsCancellationRequested)return;
        readingHub=false;
        if(snapshot!=null){
            hubOnline=true;hubLast=DateTime.Now;
            hubStatus="已同步 "+hubLast.ToString("HH:mm:ss")+"   ·   "+snapshot.Pending.Count()+" 张待办";
            hubData=snapshot;
        }else{
            hubOnline=false;
            hubStatus=!File.Exists(HubClient.TargetFile)?"未配置中台连接，请检查 hub-target.txt":
                "中台连接失败，已暂停答复"+(hubLast==default?"":" · 上次同步 "+hubLast.ToString("HH:mm:ss"));
        }
        hubDue=DateTime.UtcNow.AddSeconds(hubHost?.Visible==true?15:45);
        board?.Update(hubData,hubOnline,hubStatus);
        UpdateHubTab(hubHost?.Visible==true);
        if(hubHost?.Visible==true)status.Text="中台    ·    "+hubStatus;
        if(side.Visible)DrawFeed();
    }
    async Task<string> AnswerHub(HubCard card,int? choice,string text){
        if(!hubOnline||writingHub||test)return "rejected";
        hubEpoch++;writingHub=true;
        string result;
        try{result=await hubClient.Answer(card,choice,text,hubStop.Token);}
        catch(Exception){result="uncertain";}
        if(!hubStop.IsCancellationRequested)await LoadHub();
        writingHub=false;
        return result;
    }
    void DrawHubCards(){
        var cards=hubData.Pending.Where(c=>!hiddenHub.Contains(c.Id)).ToArray();
        if(cards.Length==0)return;
        var title=LabelOf("中台待处理  "+cards.Length+(hubOnline?"":"  ·  离线"),10,Amber,true);
        title.Size=new(S(SideWidth-36),S(28));rows.Controls.Add(title);
        foreach(var card in cards){
            var agent=hubData.Runs.FirstOrDefault(x=>x.Id==card.Run)?.Agent??card.Agent;
            string label=card.Kind=="ask"?"等我决定":"待确认";
            var b=ActionButton("中台 · "+card.Title,Color.White,Ink,null,border:true);
            b.Size=new(S(CardWidth),S(82));b.Radius=10;
            void Preview(Graphics g,Size button){
                int w=button.Width-S(28);
                DrawHubIcon(g,S(14),S(8),S(16));
                Write(g,label+"   ·   "+agent,Caption,Amber,new(S(37),S(6),w-S(77),S(20)));
                var time=card.Created.LocalDateTime;
                Write(g,time.ToString(time.Date==DateTime.Today?"HH:mm":"MM/dd"),Caption,Muted,
                    new(button.Width-S(64),S(6),S(50),S(20)),TextFormatFlags.Right);
                Write(g,card.Title,Strong,Ink,new(S(14),S(26),w,S(26)));
                Write(g,card.Body.ReplaceLineEndings(" "),Caption,Muted,new(S(14),S(52),w,S(22)));
            }
            AddInboxCard(b,"hub:"+card.Id,card.Title,card.Kind=="ask"?"\uE897":"\uE9D5",Amber,
                null,false,false,()=>hiddenHub.Add(card.Id),()=>ShowHub(card.Id),
                "中台 · "+agent+" · "+card.Title,Preview);
        }
    }
}
