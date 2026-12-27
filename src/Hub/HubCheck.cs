using C=System.Windows.Controls;
using W=System.Windows;

namespace Workspace;

internal sealed partial class Shell
{
    internal void CheckHover(Button row,string? path=null){
        var close=row.Controls.OfType<Button>().Single(b=>b.Text.StartsWith("本次移除"));
        if(close.Visible && !row.ClientRectangle.Contains(row.PointToClient(Cursor.Position)))
            throw new Exception("dismiss visible before hover");
        typeof(Control).GetMethod("OnMouseEnter",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .Invoke(row,[EventArgs.Empty]);
        if(!close.Visible || !previewCards.TryGetValue(row,out var preview) || preview.Size.Height<=row.Height*2 ||
            previews.GetToolTip(row)=="")throw new Exception("missing hover controls");
        using var bitmap=new Bitmap(preview.Size.Width,preview.Size.Height);
        using(var g=Graphics.FromImage(bitmap)){g.Clear(Color.White);preview.Draw(g,preview.Size);}
        if(path!=null)bitmap.Save(path);
    }

    internal static int CheckHub(bool live){
        string dir=Path.Combine(AppContext.BaseDirectory,"checks",live?"hub-live":"hub-test");
        Directory.CreateDirectory(dir);
        using var log=new StreamWriter(Path.Combine(dir,"result.log")){AutoFlush=true};
        try{
            using var shell=new Shell(Path.Combine(dir,"inbox"),true);
            shell.Show();
            Pump(); // Shown selects the home tab. Open the board only after that handler runs.
            shell.ShowHub();
            var board=shell.board!;
            void Pump(){
                for(int i=0;i<15;i++){Application.DoEvents();Thread.Sleep(16);}
            }
            static IEnumerable<T> Find<T>(W.DependencyObject parent) where T:W.DependencyObject{
                for(int i=0;i<W.Media.VisualTreeHelper.GetChildrenCount(parent);i++){
                    var child=W.Media.VisualTreeHelper.GetChild(parent,i);
                    if(child is T found)yield return found;
                    foreach(var nested in Find<T>(child))yield return nested;
                }
            }
            static void Assert(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
            void CheckInsets(){
                var frame=(C.Border)shell.hubHost!.Child;
                frame.UpdateLayout();
                var offset=board.TranslatePoint(new W.Point(0,0),frame);
                double right=frame.ActualWidth-board.ActualWidth-offset.X;
                log.WriteLine($"window {shell.ClientSize.Width} slot {shell.stage.Width} host {shell.hubHost.Width} page {frame.ActualWidth:F0} content {board.ActualWidth:F0} gutters {offset.X:F1}/{right:F1}");
                Assert(shell.hubHost.Visible && shell.hubHost.Width==shell.stage.Width &&
                    Math.Abs(shell.S((int)Math.Round(frame.ActualWidth))-shell.hubHost.Width)<=2,"embedded viewport");
                Assert(offset.X>=13 && Math.Abs(offset.X-right)<=1.5 && board.ActualWidth<=1665,"page insets");
            }
            Pump();
            CheckInsets();
            if(live){
                var load=shell.LoadHub();
                while(!load.IsCompleted)Pump();
                load.GetAwaiter().GetResult();
                Assert(shell.hubOnline,"read failed");
                var d=shell.hubData;
                log.WriteLine($"runs={d.Runs.Length} cards={d.Cards.Length} pending={d.Pending.Count()} agent={d.Runs.Count(r=>r.Agent.Length>0)}");
                if(d.Pending.FirstOrDefault() is {} c){
                    shell.ShowInbox();Pump();
                    var button=shell.rows.Controls.OfType<Button>().First(b=>b.Text.StartsWith("中台 · "));
                    button.PerformClick();Pump();
                    Assert(shell.hubHost!.Visible && Find<C.TextBlock>(board).Any(t=>t.Text.Contains("#"+c.Id)),"card navigation");
                    log.WriteLine("open delivered card without submitting PASS");
                }
            }else{
                var now=DateTimeOffset.Now;
                HubRun run=new(10,"项目维护","版本核对","done","复核助手","verify","codex","NUC",1,false,
                    now.AddMinutes(-14),now.AddMinutes(-13),now.AddMinutes(-3),null,"核对完成","",[new("更新清单",now.AddMinutes(-15))]);
                HubCard card=new(20,10,1,"ask","open",run.Rule,"是否继续核对第二批？","已完成第一批检查，请选择下一步。",
                    run.Agent,run.AgentId,run.Tool,run.Worker,["继续检查","暂缓"],0,null,"","",now.AddMinutes(-3),null,null,[]);
                HubSnapshot fixture=new([run,run with{Id=11,Title="索引更新",Agent="资料助手",State="claimed",Ended=null,Tool="claude"},
                    run with{Id=12,Title="模型检查",Agent="模型助手",State="queued",Ended=null,Retry=now.AddMinutes(2)},
                    run with{Id=13,Title="交付清单整理",State="unknown"},run with{Id=14,Title="数据归档",State="done"}],[card]);
                shell.hubData=fixture;
                shell.ShowInbox();Pump();
                Button Row()=>shell.rows.Controls.OfType<Button>().Single(b=>Equals(b.Tag,"hub:20"));
                Assert(Row().Height==shell.S(CompactHeight),"compact pending card");
                shell.CheckHover(Row());
                Row().PerformClick();Pump();
                Assert(shell.hubHost!.Visible && !shell.side.Visible,"single click pending card");
                shell.ShowInbox();Pump();
                shell.CheckHover(Row());
                Row().Controls.OfType<Button>().Single(b=>b.Text.StartsWith("本次移除")).PerformClick();
                shell.DrawFeed();Pump();
                Assert(!shell.rows.Controls.OfType<Button>().Any(b=>Equals(b.Tag,"hub:20")) &&
                    shell.hubData.Pending.Count()==1,"hide without resolving");
                shell.ShowHub();Pump();
                log.WriteLine("compact hub card, hover, navigate and hide without answering PASS");
                var sent=new List<(int? Choice,string Text)>();
                board=new HubBoard(()=>{},(_,option,text)=>{sent.Add((option,text));return Task.FromResult("accepted");});
                shell.hubHost!.Child=board.Frame();
                board.Update(fixture,true,"隔离演示");Pump();
                C.Button Submit()=>Find<C.Button>(board).Single(b=>b.Content is C.TextBlock t && t.Text=="提交答复");
                void Click(C.Button b)=>b.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
                Assert(!Submit().IsEnabled,"initial choice");
                var frame=(C.Border)shell.hubHost.Child;
                var render=new W.Media.Imaging.RenderTargetBitmap((int)frame.ActualWidth,(int)frame.ActualHeight,96,96,W.Media.PixelFormats.Pbgra32);
                render.Render(frame);
                var png=new W.Media.Imaging.PngBitmapEncoder();png.Frames.Add(W.Media.Imaging.BitmapFrame.Create(render));
                using(var file=File.Create(Path.Combine(dir,"board.png")))png.Save(file);
                Find<C.RadioButton>(board).First().IsChecked=true;
                Assert(Submit().IsEnabled,"choice");Click(Submit());Pump();
                var input=Find<C.TextBox>(board).Single(t=>t.AcceptsReturn);
                input.Text="先给我看清单";
                board.Update(fixture with{Runs=[..fixture.Runs,run with{Id=17}]},true,"自动刷新");
                Pump();
                Assert(Find<C.TextBox>(board).Single(t=>t.AcceptsReturn)==input && input.Text=="先给我看清单","draft on refresh");
                Click(Submit());Pump();
                Assert(sent.Count==2 && sent[0].Choice==0 && sent[1]==(null,"先给我看清单"),"answer choices");
                board.Update(fixture,false,"断开");Pump();Assert(!Submit().IsEnabled,"offline");
                board.Update(fixture with{Cards=[card with{State="decided",Answer="通过",Version=2}]},true,"已同步");Pump();
                Assert(!Find<C.RadioButton>(board).Any(),"answered elsewhere");
                log.WriteLine("choice / text / offline / remote answer PASS");
            }
            if(!live){
                shell.ClientSize=new Size(shell.S(1871),shell.S(890));Pump();CheckInsets();
            }
            shell.Size=shell.MinimumSize;Pump();CheckInsets();
            Assert(board.ActualWidth>0 && board.ActualHeight>0,"layout");
            shell.SelectTab(null);Pump();Assert(!shell.hubHost!.Visible,"leave board");
            shell.Close();log.WriteLine("PASS");return 0;
        }catch(Exception e){log.WriteLine(e.GetType()+" "+e.Message+" "+e.StackTrace);return 1;}
    }
}
