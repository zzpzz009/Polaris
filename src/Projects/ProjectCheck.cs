using System.Text.Json;
using W=System.Windows;
using C=System.Windows.Controls;
using M=System.Windows.Media;

namespace Workspace;

internal sealed partial class Shell
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="PostMessageW")]
    static extern bool PostCloseTest(IntPtr handle,uint msg,IntPtr wp,IntPtr lp);
    internal static int CheckProjects(bool live){
        string dir=Path.Combine(AppContext.BaseDirectory,"checks",live?"project-live":"project-test");
        Directory.CreateDirectory(dir);
        using var log=new StreamWriter(Path.Combine(dir,"result.log")){AutoFlush=true};
        var sandbox=Directory.CreateTempSubdirectory("workspace-project-");
        try{
            string root=sandbox.FullName;
            var store=new ProjectStore(root);
            string file=Path.Combine(root,"view.json");
            var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            ProjectItem Item(string id,string name)=>new(id,name,"核对各版交付物与验收范围","已取得两版成果，签认待核","逐项对照输入和成果",
                now-60,4,126,0,0,1,2,"仅在本机观察",now+1800,
                [new(now,"修改","方案/示例.skp","有内容变化，设计内容待核")],
                [new("example","两份记录的版本不一致","模型标识 A 与清单 B 需核对。","示例版次 A • B",now)],
                [new("initial",now,"独立预检","留作观察","本机分析员",4,36,812,500,130,
                    "原稿发生变化，待对照。","模拟差异","引文节选")],[new("task_plan.md","目标节选"),new("findings.md","依据节选"),new("progress.md","进度节选")]);
            var sample=new ProjectFeed(1,now-3600,now+3600,now,now+1200,false,
                [Item("one","测试项目一"),Item("two","建筑设计示例")]);
            void Write(ProjectFeed data)=>File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(data,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
            void Assert(bool value,string label){
                if(!value)throw new InvalidOperationException(label);
                log.WriteLine(label+" PASS");
            }
            static void Wait(Func<bool> done){
                var until=Environment.TickCount64+10000;
                do{
                    Application.DoEvents();Thread.Sleep(10);
                    if(Environment.TickCount64>until)throw new TimeoutException();
                }while(!done());
                for(int i=0;i<6;i++){Application.DoEvents();Thread.Sleep(15);}
            }
            static IEnumerable<T> Find<T>(W.DependencyObject v) where T:W.DependencyObject{
                for(int i=0;i<M.VisualTreeHelper.GetChildrenCount(v);i++){
                    var child=M.VisualTreeHelper.GetChild(v,i);
                    if(child is T found)yield return found;
                    foreach(var nested in Find<T>(child))yield return nested;
                }
            }
            using var shell=new Shell(Path.Combine(root,"inbox"),true);
            using var loading=new ManualResetEventSlim();
            using var finishRead=new ManualResetEventSlim(true);
            using var writing=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            shell.projectPage=new(shell.UpdateProjectBadge,root,(source,value)=>{
                writing.Set();
                if(!release.Wait(8000))throw new IOException("test barrier timeout");
                store.Save(source,value);
            },()=>{
                if(!finishRead.IsSet){
                    loading.Set();
                    if(!finishRead.Wait(8000))throw new IOException("read test barrier timeout");
                }
                return store.Load();
            });
            var view=shell.projectPage;
            void Refresh(){
                var task=view.RefreshAsync(true);
                Wait(()=>task.IsCompleted);task.GetAwaiter().GetResult();
            }
            bool Has(string value)=>Find<C.TextBlock>(view).Any(x=>x.Text.Contains(value));
            void Click(C.Button b){
                b.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
                Wait(()=>true);Wait(()=>!view.Busy);
            }
            void Capture(string name){
                var frame=(C.Border)shell.projectHost!.Child;
                frame.UpdateLayout();
                var bmp=new M.Imaging.RenderTargetBitmap((int)frame.ActualWidth,(int)frame.ActualHeight,96,96,M.PixelFormats.Pbgra32);
                bmp.Render(frame);
                var encoder=new M.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(M.Imaging.BitmapFrame.Create(bmp));
                using var output=File.Create(Path.Combine(dir,name+".png"));
                encoder.Save(output);
            }
            shell.Show();Wait(()=>shell.Visible);
            shell.projectTab.PerformClick();Wait(()=>view.IsLoaded);
            Refresh();Assert(Has("尚未连接"),"unconfigured");
            if(live){
                File.Copy(new ProjectStore(Program.Home).Source,store.Source);
            }else{
                File.WriteAllText(store.Source,file);
                Write(sample);
            }
            Refresh();
            var data=store.Load()!;
            var list=data.Feed.Projects;
            Assert(list.Length>0 && shell.projectCount==list.Sum(p=>p.Issues.Length),"source / badge");
            var item=list.Last();
            foreach(int width in new[]{1320,910}){
                shell.ClientSize=new(shell.S(width),shell.S(736));
                Wait(()=>true);
                view.Navigate(item.Id,0);Wait(()=>true);
                Assert(Has(item.Name) && Has(item.Goal) && Has("采样与来源"),"overview "+width);
                Capture("overview-"+width);
                view.Navigate(item.Id,1);Wait(()=>true);
                Assert(item.Changes.Length==0?Has("暂无已记录"):Has(item.Changes.OrderByDescending(c=>c.Time).First().Title),"changes "+width);
                view.Navigate(item.Id,3);Wait(()=>true);
                Assert(item.Reviews.Length==0?Has("等待首份报告"):Has("Tokens"),"review / usage "+width);
                if(!live)Assert(Has("本机分析员") && Has("查档 4 次") && Has("输入 812") && Has("缓存 500") && Has("输出 130"),"usage values");
                if(!live){
                    var quote=Find<C.Expander>(view).Single(x=>Equals(x.Header,"查看引用原文"));
                    quote.IsExpanded=true;Wait(()=>true);
                    Assert(Has("用时 36 秒") && Find<C.TextBox>(quote).Single() is {IsReadOnly:true} readQuote && readQuote.Text==item.Reviews[0].Evidence,"read-only review quotation and duration "+width);
                }
                view.Navigate(item.Id,4);Wait(()=>true);
                Assert(Has("项目记录快照") && Has("本机反馈记录"),"records "+width);
                if(!live){
                    foreach(var expected in item.Records.Append(new ProjectRecord("独立预检 · 留作观察","模拟差异"))){
                        var e=Find<C.Expander>(view).Single(x=>Equals(x.Header,expected.Title));
                        e.IsExpanded=true;Wait(()=>true);
                        Assert(Find<C.TextBox>(e).Single() is {IsReadOnly:true} read && read.Text==expected.Body,"snapshot "+expected.Title);
                    }
                }
                view.Navigate(item.Id,2);Wait(()=>true);
                if(item.Issues.Length>0){
                    var e=Find<C.Expander>(view).First(x=>Equals(x.Header,"查看原文与出处"));
                    e.IsExpanded=true;Wait(()=>true);
                    Assert(Find<C.TextBox>(e).Any(x=>x.IsReadOnly && x.Text==item.Issues[0].Evidence),"evidence "+width);
                }
                Capture("issues-"+width);
            }
            shell.notifications.PerformClick();Wait(()=>true);
            Assert(shell.side.Visible && shell.projectHost!.Visible && Find<C.ComboBox>(view).Any(b=>b.IsVisible),"narrow inbox");
            if(shell.projectCount>0){
                var btn=shell.rows.Controls.OfType<Button>().First(b=>b.Text.StartsWith("项目中心 · "));
                btn.PerformClick();Wait(()=>true);
                Assert(shell.projectHost!.Visible && !shell.side.Visible,"notification route");
            }
            if(!live){
                var form=Find<C.Expander>(view).First(x=>Equals(x.Header,"添加反馈"));
                form.IsExpanded=true;Wait(()=>true);
                var choice=Find<C.ComboBox>(form).Single();
                var text=Find<C.TextBox>(form).Single();
                var save=Find<C.Button>(form).Single();
                choice.SelectedIndex=3;Click(save);Assert(!File.Exists(store.Feedback),"omission requires comment");
                text.Text="核实版次";choice.SelectedIndex=2;
                var before=File.ReadAllBytes(file);
                shell.FormClosing+=(_,args)=>log.WriteLine($"close reason={args.CloseReason} saving={view.Saving} canceled={args.Cancel}");
                save.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
                Assert(PostCloseTest(shell.Handle,0x10,0,0),"queued WM_CLOSE immediately after click");
                Wait(()=>writing.IsSet);
                log.WriteLine($"immediate close disposed={shell.IsDisposed}, visible={shell.Visible}, status={shell.StatusText}");
                Assert(shell.Visible && !shell.IsDisposed && shell.StatusText.Contains("已取消本次关闭"),"immediate close blocked by write");
                shell.notifications.PerformClick();
                Wait(()=>shell.side.Visible);
                var edited=Find<C.Expander>(view).First(x=>Equals(x.Header,"添加反馈"));
                var newInput=Find<C.TextBox>(edited).Single();
                bool locked=!ReferenceEquals(form,edited) && !newInput.IsEnabled &&
                    !Find<C.ComboBox>(edited).Single().IsEnabled && !Find<C.Button>(edited).Single().IsEnabled;
                if(!locked)newInput.Text="第二份草稿";
                view.Navigate("one",0);
                Assert(!view.IsEnabled && view.Current.Id=="two","save locks project switch");
                shell.Close();
                Assert(!shell.IsDisposed && shell.Visible && shell.StatusText.Contains("已取消本次关闭"),"close held during write");
                release.Set();
                Wait(()=>!view.Busy);
                log.WriteLine($"released={view.IsEnabled} feedback={store.Load()!.History.Length} footer={Find<C.TextBlock>(view).Last().Text}");
                Assert(!shell.StatusText.Contains("正在保存") && view.IsEnabled && Has("已保存到本机"),"confirmation on saving project");
                var retained=locked||Find<C.TextBox>(view).Any(x=>x.Text=="第二份草稿");
                Assert(locked,"save across resize disables all rebuilt inputs");
                log.WriteLine("save across resize protected="+retained+" locked="+locked);
                shell.notifications.PerformClick();Wait(()=>!shell.side.Visible);
                var restart=new ProjectStore(root).Load()!;
                Assert(restart.History.Single() is {Project:"two",Choice:"判断错误",Note:"核实版次"} &&
                    shell.projectCount==1 && File.ReadAllBytes(file).SequenceEqual(before),"feedback / restart / scope / read only");
                view.Navigate("one",2);Wait(()=>true);Assert(Has("待核对") && !Has("已保存到本机"),"same issue id isolated");
                var revision=list[0].Reviews[0];
                Assert(ProjectBoard.ReviewKey(revision)!=ProjectBoard.ReviewKey(revision with {Diff="新版"}),"review revision isolation");
                view.Navigate("one",3);Wait(()=>true);
                var editor=Find<C.Expander>(view).Single(x=>Equals(x.Header,"添加反馈"));
                editor.IsExpanded=true;Wait(()=>true);
                Find<C.ComboBox>(editor).Single().SelectedIndex=0;
                Find<C.TextBox>(editor).Single().Text="首次判断";
                Click(Find<C.Button>(editor).Single());
                Wait(()=>Find<C.Expander>(view).Any(x=>x.Header.ToString()!.Contains("已反馈")));
                var previous=store.Load()!;
                Assert(previous.History.Length==2 && previous.History.Last().Choice=="判断正确","valid review feedback persisted");
                var revised=Find<C.Expander>(view).Single(x=>x.Header.ToString()!.Contains("已反馈"));
                revised.IsExpanded=true;Wait(()=>true);
                Find<C.ComboBox>(revised).Single().SelectedIndex=0;
                var edit=Find<C.TextBox>(revised).Single();
                edit.Text="修订后的判断";
                bool cleared=!Has("已保存到本机");
                var submit=Find<C.Button>(revised).Single();
                finishRead.Reset();
                shell.RefreshProjects(false);
                Wait(()=>loading.IsSet);
                submit.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
                Wait(()=>true);
                bool retry=Has("请稍后重新保存") && !Has("已保存到本机");
                Write(sample with {Projects=[list[0] with {Rounds=6},list[1]]});
                finishRead.Set();
                Wait(()=>!view.Busy);
                var during=new ProjectStore(root).Load()!;
                log.WriteLine($"poll overlap cleared={cleared} retry={retry} disk={during.History.Last().Note}");
                var rebuilt=Find<C.Expander>(view).Single(x=>x.Header.ToString()!.Contains("已反馈"));
                log.WriteLine("post-rebuild retry notice="+Has("重新保存")+" close status="+shell.StatusText);
                Assert(cleared && retry && !ReferenceEquals(revised,rebuilt) && rebuilt.IsExpanded &&
                    Find<C.TextBox>(rebuilt).Single().Text=="修订后的判断" && Has("重新保存") && during.History.Last().Note=="首次判断","refresh collision visible, draft kept");
                Click(Find<C.Button>(rebuilt).Single());Wait(()=>!view.Busy);
                Assert(store.Load()!.History.Length==3,"exactly one retry after changing sample");
                Write(sample);Refresh();
                Assert(new ProjectStore(root).Load()!.History.Last().Note=="修订后的判断","retry persists after reload");
                void VerifyStale(ProjectSnapshot earlier,string label){
                    try{store.Save(earlier,earlier.History.Last());throw new Exception("stale accepted");}
                    catch(InvalidOperationException){log.WriteLine(label+" PASS");}
                }
                VerifyStale(previous,"feedback alone changed");
                var unchangedHistory=store.Load()!;
                Write(sample with {Generated=now+1});
                VerifyStale(unchangedHistory,"source alone changed");
                foreach(var changed in new[]{revision with {Diff="新版差异"},revision with {Time=now+1},revision with {Title="重出报告"},revision with {Model="另一分析员"},
                    revision with {Summary="新摘要"},revision with {Evidence="新引文"},revision with {State="已生成候选"},revision with {State="回执或引文校验未通过，待复核"}}){
                    Write(sample with {Projects=[list[0] with {Reviews=[changed]},list[1]]});
                    Refresh();Wait(()=>true);
                    bool inherited=Find<C.Expander>(view).Any(x=>x.Header.ToString()!.Contains("已反馈"));
                    bool editable=Find<C.Expander>(view).Any(x=>Equals(x.Header,"添加反馈"));
                    log.WriteLine($"review {changed.State} inherited={inherited} editable={editable}");
                    if(changed.State is "留作观察" or "已生成候选")Assert(!inherited && editable,"revision reload");
                    else Assert(!inherited && !editable,"invalid report still has body");
                }
                Assert(retained,"save across resize");
                foreach(var blank in new[]{revision with {Summary=""},revision with {Diff=""},revision with {Diff="  "},revision with {Summary="  "}}){
                    Write(sample with {Projects=[list[0] with {Reviews=[blank]},list[1]]});
                    Refresh();Wait(()=>true);
                    Assert(!Find<C.Expander>(view).Any(x=>x.Header.ToString()!.Contains("反馈")),"valid state without content");
                }
                Write(sample);Refresh();view.Navigate("one",0);Wait(()=>true);
                C.Expander OpenOverall(){
                    var area=Find<C.Expander>(view).Single();
                    area.IsExpanded=true;Wait(()=>true);return area;
                }
                var overview=OpenOverall();
                Find<C.ComboBox>(overview).Single().SelectedIndex=0;
                Find<C.TextBox>(overview).Single().Text="核对原目标";
                Click(Find<C.Button>(overview).Single());
                Assert(Has("已保存到本机"),"overall feedback saved");
                var older=OpenOverall();
                Find<C.TextBox>(older).Single().Text="旧版草稿";
                var first=list[0];
                Write(sample with {Projects=[first with {Cut=now,Files=156,Rounds=5},list[1]]});
                Refresh();
                var stable=OpenOverall();
                Assert(stable.Header.ToString()!.Contains("已反馈") && Find<C.TextBox>(stable).Single().Text=="旧版草稿","sampling preserves same goal");
                foreach(var changed in new[]{first with {Goal="新目标"},first with {Status="新阶段"},first with {NextStep="新行动"},first with {Name="改名"}}){
                    Write(sample with {Projects=[changed,list[1]]});Refresh();
                    var fresh=OpenOverall();
                    Assert(Equals(fresh.Header,"添加反馈") && Find<C.TextBox>(fresh).Single().Text=="" &&
                        Find<C.ComboBox>(fresh).Single().SelectedIndex==-1 && !Has("反馈尚未保存") &&
                        store.Load()!.History.Last().Note=="核对原目标","new project revision clears previous feedback and draft");
                }
                var oldIssue=list[1].Issues[0];
                foreach(var changed in new[]{oldIssue with {Time=now+1}, oldIssue with {Title="新标题"}, oldIssue with {Body="新正文"},oldIssue with {Evidence="新出处"}}){
                    Write(sample with {Projects=[first,list[1] with {Issues=[changed]}]});
                    Refresh();view.Navigate("two",2);Wait(()=>true);
                    Assert(shell.projectCount==2 && Has("待核对"),"new issue observation reopens badge");
                }
                view.Navigate("one",3);Wait(()=>true);
                var failed=revision with {Summary="",Diff="",State="回执或引文校验未通过，待复核"};
                foreach(var error in new[]{list[0] with {Missing=1},list[0] with {Note="项目索引缺失或与末轮不同步"},
                    list[0] with {Reviews=[failed]}}){
                    Write(sample with {Projects=[error,list[1]]});
                    Refresh();Assert(Has("需检查") && shell.projectNotice.Contains("异常"),"missing / snapshot / review failure");
                }
                view.Navigate("one",3);Wait(()=>true);
                Assert(!Find<C.Expander>(view).Any(x=>Equals(x.Header,"添加反馈")),"no empty review feedback");
                var second=list[0].Issues[0] with {Id="second",Title="另一项",Evidence="另一项引文"};
                Write(sample with {Projects=[list[0] with {Issues=[list[0].Issues[0],second]},list[1]]});
                Refresh();view.Navigate("one",0);Wait(()=>true);
                Click(Find<C.Button>(view).Single(b=>Find<C.TextBlock>(b).Any(x=>x.Text==second.Title)));
                Assert(Find<C.TextBox>(view).Any(x=>x.IsVisible && x.Text==second.Evidence),"targeted evidence");
                Write(sample with {End=now-1});
                try{store.Save(restart,restart.History.Single());throw new Exception("stale accepted");}
                catch(InvalidOperationException){log.WriteLine("stale rejection PASS");}
                Refresh();Assert(Has("已停止"),"deadline");
                Write(sample with {Projects=[list[0] with {Cut=now-3400},list[1]]});
                Refresh();Assert(Has("数据过期") && shell.projectNotice.Contains("异常"),"stale badge");
                shell.notifications.PerformClick();Wait(()=>shell.side.Visible);
                Assert(Find<C.TextBlock>(view).Any(x=>x.IsVisible && x.Text.Contains("数据过期") && x.ActualWidth>0),"visible compact health");
                shell.notifications.PerformClick();Wait(()=>!shell.side.Visible);
                Write(sample with {Projects=[list[0],list[0]]});
                Refresh();Assert(Has("读取失败"),"duplicate project rejected");
                Write(sample with {Projects=[]});
                Refresh();Assert(Has("读取失败"),"no projects rejected");
                File.WriteAllText(file,"{");
                Refresh();Assert(Has("读取失败") && shell.projectCount==0,"corrupt data");
                Write(sample);Refresh();Assert(shell.projectCount==1,"recovery");
            }
            shell.SelectTab(null);
            Assert(!shell.projectHost!.Visible && shell.home.Visible,"exit");
            shell.Close();Wait(()=>shell.IsDisposed);
            if(!live){
                using var secondShell=new Shell(Path.Combine(root,"inbox"),true);
                secondShell.projectPage=new(secondShell.UpdateProjectBadge,root);
                secondShell.Show();Wait(()=>secondShell.Visible);
                secondShell.projectTab.PerformClick();Wait(()=>secondShell.projectPage.IsLoaded);
                var reopened=secondShell.projectPage.RefreshAsync(true);
                Wait(()=>reopened.IsCompleted);reopened.GetAwaiter().GetResult();
                secondShell.projectPage.Navigate("two",2);Wait(()=>true);
                Assert(secondShell.projectCount==1 && Find<C.Expander>(secondShell.projectPage).Any(x=>x.Header.ToString()!.Contains("已反馈")) &&
                    new ProjectStore(root).Load()!.History.Count(x=>x.Project=="two" && x.Note=="核实版次")==1,"close after save, reopen app and reread once");
                secondShell.Close();
            }
            log.WriteLine("PASS");return 0;
        }catch(Exception e){log.WriteLine(e);return 1;}
        finally{sandbox.Delete(true);}
    }
}
