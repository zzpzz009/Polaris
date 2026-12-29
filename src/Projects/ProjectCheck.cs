using System.Text.Json;
using W=System.Windows;
using C=System.Windows.Controls;
using M=System.Windows.Media;

namespace Workspace;

internal sealed partial class Shell
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="PostMessageW")]
    static extern bool PostCloseTest(IntPtr handle,uint msg,IntPtr wp,IntPtr lp);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateTestLink(string name,string existing,IntPtr attributes);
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
            var compare=new IssueComparison("清单和模型的标记不同","清单编号","A 版","模型编号","B 版",
                "清单与模型标记不一致。","对照交付清单确认导出版本。","两份文件","清单 A、模型 B","来源是导出记录。");
            ProjectItem Item(string id,string name)=>new(id,name,"核对各版交付物与验收范围","已取得两版成果，签认待核","逐项对照输入和成果",
                now-60,4,126,0,0,1,2,"仅在本机观察",now+1800,
                [new(now,"修改","方案/示例.skp","有内容变化，设计内容待核")],
                [new("example","两份记录的版本不一致","模型标识 A 与清单 B 需核对。","示例版次 A • B",now){Comparison=id=="two"?compare:null}],
                [new("initial",now,"独立预检","留作观察","本机分析员",4,36,812,500,130,
                    "原稿发生变化，待对照。","模拟差异","引文节选")],[new("task_plan.md","目标节选"),new("findings.md","依据节选"),new("progress.md","进度节选")]);
            var sample=new ProjectFeed(1,now-3600,now+3600,now,now+1200,false,
                [Item("one","测试项目一"),Item("two","建筑设计示例")]);
            void Write(ProjectFeed data)=>File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(data,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
            void Assert(bool value,string label){
                if(!value)throw new InvalidOperationException(label);
                log.WriteLine(label+" PASS");
            }
            if(!live){
                string folder=Directory.CreateDirectory(Path.Combine(root,"visuals")).FullName;
                string ImageId(byte value){
                    var png=new M.Imaging.PngBitmapEncoder();
                    var pixels=Enumerable.Repeat(value,64*32).ToArray();
                    png.Frames.Add(M.Imaging.BitmapFrame.Create(M.Imaging.BitmapSource.Create(64,32,96,96,M.PixelFormats.Gray8,null,pixels,64)));
                    using var stream=new MemoryStream();
                    png.Save(stream);
                    byte[] content=stream.ToArray();
                    var id=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
                    File.WriteAllBytes(Path.Combine(folder,id+".png"),content);
                    return id;
                }
                var a=ImageId(90);
                var b=ImageId(190);
                JsonElement Pair(string other,int x=2)=>JsonSerializer.SerializeToElement(new{
                    title="方案对照",left=new{label="甲",sha256=a},right=new{label="乙",sha256=other},
                    focus=new{x,y=1,width=44,height=22}});
                var valid=Pair(b);
                Assert(IssuePictures.Load(folder,valid)!=null,"verified pair");
                Assert(IssuePictures.Load(folder,Pair(a))==null && IssuePictures.Load(folder,Pair("../"+b))==null &&
                    IssuePictures.Load(folder,Pair(b,int.MaxValue))==null && IssuePictures.Load(folder,Pair(b,-1))==null,
                    "reject duplicate, path and out-of-bounds focus");
                var wrong=Path.Combine(folder,new string('0',64)+".png");
                File.Copy(Path.Combine(folder,b+".png"),wrong);
                Assert(IssuePictures.Load(folder,Pair(new string('0',64)))==null,"reject changed image");
                var suggestion=new{title="第二视角",left=new{label="甲",sha256=ImageId(110)},right=new{label="乙",sha256=ImageId(230)}};
                sample.Projects[1]=sample.Projects[1] with {Highlights=[
                    new(now-75,"文件变化","修改早期设计图","仅作记录"){Evidence="早期图.png"},
                    new(now,"文件变化","修改了两版设计图","需要复核两版是否同步。"){Evidence="新增　东侧图.png"}]};
                sample.Projects[1].Issues[0]=sample.Projects[1].Issues[0] with {
                    Visual=valid,VisualOptions=JsonSerializer.SerializeToElement(new[]{suggestion})};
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
            void Refresh(bool force=true){
                var task=view.RefreshAsync(force);
                Wait(()=>task.IsCompleted);task.GetAwaiter().GetResult();
            }
            bool Has(string value)=>Find<C.TextBlock>(view).Any(x=>x.Text.Contains(value));
            void Click(C.Button b){
                b.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
                Wait(()=>true);Wait(()=>!view.Busy);
            }
            C.Button ActionButtonByText(string label)=>Find<C.Button>(view).First(b=>b.IsVisible && b.Content is C.TextBlock t && t.Text.StartsWith(label));
            C.TextBox VisibleComment()=>Find<C.TextBox>(view).Single(t=>t.IsVisible && !t.IsReadOnly);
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
            Assert(list.Length>0 && shell.projectCount==list.Sum(p=>live?p.Issues.Count(i=>
                i.Resolution==null || i.Resolution.State is "ask" or "blocked" or "stale"):p.Issues.Length),"source / badge");
            var item=list.Last();
            foreach(int width in new[]{1320,910}){
                shell.ClientSize=new(shell.S(width),shell.S(736));
                Wait(()=>true);
                view.Navigate(item.Id,0);Wait(()=>true);
                Assert(Has(item.Name) && Has(item.Goal) && Has("采样与来源"),"overview "+width);
                Capture("overview-"+width);
                view.Navigate(item.Id,1);Wait(()=>true);
                foreach(var project in list.Take(8)){
                    view.Navigate(project.Id,1);Wait(()=>true);
                    var entries=project.Highlights??project.Changes;
                    Assert(entries.Length==0?Has(project.Cut==0?"暂无已记录":"已采样时段内暂无可展示"):
                        Has(entries.OrderByDescending(c=>c.Time).First().Title),"changes "+width);
                    if(!live && project.Highlights!=null)Assert(!Has(project.Changes[0].Title),"hide raw file events");
                    if(project.Reviews.FirstOrDefault() is {State:"已生成候选"} current && project.Status.Length>0){
                        Assert(Has(project.Status),"show dated review state on changes");
                        Click(Find<C.Button>(view).Single(b=>Find<C.TextBlock>(b).Any(x=>x.Text=="查看复盘  ›")));
                        Assert(Has(current.Title) && Has("独立分析记录"),"open review from changes");
                        view.Navigate(project.Id,1);Wait(()=>true);
                    }
                    if(entries.Length==0 && project.Issues.Any(i=>i.HasPictures)){
                        var shortcut=Find<C.Button>(view).FirstOrDefault(b=>Find<C.TextBlock>(b).Any(x=>x.Text=="查看对照图  ›"));
                        if(shortcut!=null){
                            Click(shortcut);
                            Assert(Has("查看依据") || Has("收起依据"),"open comparison from quiet project");
                            view.Navigate(project.Id,1);Wait(()=>true);
                        }
                    }
                    Capture("changes-"+Array.IndexOf(list,project)+"-"+width);
                    if(entries.OrderByDescending(c=>c.Time).FirstOrDefault()?.Evidence is {Length:>0} trace){
                        var details=Find<C.Expander>(view).First(x=>Equals(x.Header,"查看变更依据"));
                        Assert(!details.IsExpanded,"evidence initially collapsed");
                        details.IsExpanded=true;Wait(()=>true);
                        Assert(Find<C.TextBox>(details).Single() is {IsReadOnly:true} ev && ev.Text==trace,"change trace "+width);
                    }
                }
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
                    var issue=live?item.Issues.OrderByDescending(i=>i.Resolution==null || i.Resolution.NeedsInput).First():item.Issues[0];
                    bool Visible(string value)=>Find<C.TextBlock>(view).Any(x=>x.IsVisible && x.Text==value);
                    if(issue.Resolution is {} r)
                        Assert(Visible(r.Question) && Visible(r.Status),"readable resolution "+width);
                    else if(issue.Comparison is {} c)
                        Assert(new[]{c.Heading,c.LeftLabel,c.Left,c.RightLabel,c.Right,c.Meaning,c.Action}.All(Visible) &&
                            !Visible(c.Detail),"readable comparison "+width);
                    Assert(!Find<C.TextBox>(view).Any(t=>t.IsVisible && (!live || t.IsReadOnly ||
                        W.Automation.AutomationProperties.GetName(t)!="自定义答案")),"collapsed by default "+width);
                    var illustrated=item.Issues.Where(i=>i.HasPictures).ToArray();
                    log.WriteLine($"illustrated cards {illustrated.Length} at {width}");
                    foreach(var example in illustrated){
                        var host=Find<C.Border>(view).Single(card=>Equals(card.Tag,example.Id));
                        C.Button Control(string title)=>Find<C.Button>(host).Single(b=>b.Content is C.TextBlock t && t.Text==title);
                        if(host.Child is C.Button lazy)Click(lazy);
                        C.Image[] Shown()=>Find<C.Image>(host).Where(i=>i.IsVisible && i.Source!=null).ToArray();
                        Wait(()=>Shown().Length==2 || Find<C.TextBlock>(host).Any(t=>t.Text.Contains("对照图缺失")));
                        var preview=Shown();
                        Assert(preview.Length==2 && preview.All(i=>i.ActualWidth>0 && i.ActualHeight>0) &&
                            (live || preview.All(i=>i.Source is M.Imaging.CroppedBitmap crop && crop.SourceRect==new W.Int32Rect(2,1,44,22))),
                            "paired previews "+width);
                        var actual=IssuePictures.Load(data.Visuals!,example.Visual??example.Suggestions().First().Source)!;
                        var buttons=Find<C.Button>(host).Where(b=>Find<C.TextBlock>(b).Any(t=>t.Text=="查看全图")).ToArray();
                        Assert(buttons.Length==2,"two image actions "+width);
                        static byte Pixel(M.Imaging.BitmapSource bitmap){
                            var pixel=new byte[16];
                            bitmap.CopyPixels(new W.Int32Rect(0,0,1,1),pixel,16,0);
                            return pixel[0];
                        }
                        if(!live)Assert(Pixel((M.Imaging.BitmapSource)preview[0].Source)==90 &&
                            Pixel((M.Imaging.BitmapSource)preview[1].Source)==190,"left / right preview pixels");
                        bool Showing(IssuePicture picture)=>Visible(picture.Label) &&
                            Shown().Single().Source is M.Imaging.BitmapSource bmp && bmp.PixelWidth==picture.Image.PixelWidth &&
                            (live || Pixel(bmp)==(picture==actual.Left?90:190));
                        Click(buttons[0]);
                        Assert(Showing(actual.Left),"left full "+width);
                        Capture("full-"+width);
                        Click(Control("切换图片"));
                        Assert(Showing(actual.Right),"right full "+width);
                        Click(Control("返回对比"));
                        Click(buttons[1]);
                        Assert(Showing(actual.Right),"right direct "+width);
                        Click(Control("返回对比"));
                        Assert(Shown().Length==2 && !Has("对照图缺失"),"back to pair "+width);
                        var choices=example.Suggestions().ToArray();
                        if(choices.Length>0){
                            var selector=Find<C.ComboBox>(host).SingleOrDefault();
                            int first=example.Visual!=null?1:0;
                            Assert((selector?.Items.Count??1)==first+choices.Length,"view options count");
                            for(int n=0;n<choices.Length;n++){
                                if(selector!=null)selector.SelectedIndex=n+first;
                                Wait(()=>Shown().Length==2);
                                Assert(Find<C.TextBlock>(host).Any(x=>x.IsVisible && x.Text.Contains("按文件名和尺寸")) &&
                                    Visible(choices[n].Caption),"candidate clearly marked "+n);
                                if(!live)Assert(Pixel((M.Imaging.BitmapSource)Shown()[0].Source)==110 &&
                                    Pixel((M.Imaging.BitmapSource)Shown()[1].Source)==230,"candidate sides");
                                if(n==0)Capture("suggestion-"+width);
                            }
                            if(selector!=null)selector.SelectedIndex=0;
                            Wait(()=>Shown().Length==2);
                            Assert(Visible(actual.Title),"return to first view");
                        }
                    }
                    Capture("summary-"+width);
                    Click(ActionButtonByText("查看依据"));
                    if(issue.Comparison is {} proof)
                        Assert(Visible(proof.Source) && Visible(proof.Detail) && Visible(proof.Location),"explanation "+width);
                    var e=Find<C.Expander>(view).First(x=>Equals(x.Header,"技术原文与文件路径"));
                    e.IsExpanded=true;Wait(()=>true);
                    Assert(Find<C.TextBox>(e).Any(x=>x.IsVisible && x.IsReadOnly && x.Text==issue.Evidence),"evidence "+width);
                    Click(ActionButtonByText("收起依据"));
                    if(issue.Resolution==null){
                        Click(ActionButtonByText("处理提醒"));
                        Assert(Visible("保留待确认") && Visible("移出待确认") && Visible("还需核实") && Visible("补充遗漏") &&
                            Visible("提醒有误") && Visible("已知，不再提醒") && Visible("已核对，提醒准确"),"choices "+width);
                    }else{
                        Assert(!Find<C.Button>(Find<C.Border>(view).First(x=>x.Tag is ProjectIssue t && t.Id==issue.Id))
                            .Any(b=>b.Content is C.TextBlock t && t.Text is "处理提醒" or "修改反馈"),"resolution replaces feedback "+width);
                    }
                    Capture("feedback-"+width);
                    if(live && item.Issues.Length>1){
                        view.Navigate(item.Id,2,item.Issues[1].Id);Wait(()=>true);
                        if(item.Issues[1].Resolution is {} next)Assert(Visible(next.Question) && Visible(next.Status),"next resolution");
                        else if(item.Issues[1].Comparison is {} other)Assert(Visible(other.Detail) && Visible(other.Action),"next comparison");
                        Capture("next-"+width);
                    }
                    view.Navigate(item.Id,2);Wait(()=>true);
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
                Click(ActionButtonByText("处理提醒"));
                var text=VisibleComment();
                var save=ActionButtonByText("保存反馈");
                Click(ActionButtonByText("补充遗漏"));Click(save);Assert(!File.Exists(store.Feedback),"omission requires comment");
                text.Text="核实版次";Click(ActionButtonByText("提醒有误"));
                var before=File.ReadAllBytes(file);
                shell.FormClosing+=(_,args)=>log.WriteLine($"close reason={args.CloseReason} saving={view.Saving} canceled={args.Cancel}");
                save.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
                Assert(PostCloseTest(shell.Handle,0x10,0,0),"queued WM_CLOSE immediately after click");
                Wait(()=>writing.IsSet);
                log.WriteLine($"immediate close disposed={shell.IsDisposed}, visible={shell.Visible}, status={shell.StatusText}");
                Assert(shell.Visible && !shell.IsDisposed && shell.StatusText.Contains("已取消本次关闭"),"immediate close blocked by write");
                shell.notifications.PerformClick();
                Wait(()=>shell.side.Visible);
                var newInput=VisibleComment();
                bool locked=!ReferenceEquals(text,newInput) && !newInput.IsEnabled &&
                    !ActionButtonByText("提醒有误").IsEnabled && !ActionButtonByText("保存反馈").IsEnabled;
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
                view.Navigate("one",2);Wait(()=>true);Assert(Has("待确认") && !Has("已保存到本机"),"same issue id isolated");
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
                    Assert(shell.projectCount==2 && Has("待确认"),"new issue observation reopens badge");
                }
                var updatedIssue=oldIssue with {Comparison=compare with {Action="改查源图"}};
                Write(sample with {Projects=[first,list[1] with {Issues=[updatedIssue]}]});
                Refresh();
                Assert(shell.projectCount==2 && Has("改查源图"),"comparison revision reopens");
                foreach(var (label,count,index) in new[]{("还需核实",2,4),("补充遗漏",2,3),("提醒有误",1,2),("已知，不再提醒",1,1),("已核对，提醒准确",1,0)}){
                    Click(ActionButtonByText(index==4?"处理提醒":"修改反馈"));
                    Click(ActionButtonByText(label));
                    VisibleComment().Text="测试说明";
                    Click(ActionButtonByText("保存反馈"));
                    Assert(shell.projectCount==count && store.Load()!.History.Last().Choice==ProjectStore.Choices[index],"feedback "+label);
                }
                Write(sample with {Projects=[first,list[1] with {Issues=[updatedIssue with {Comparison=null}]}]});
                Refresh();Assert(Has(oldIssue.Body) && !Has("改查源图") && shell.projectCount==2,"plain fallback");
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
                var original=sample.Projects[1].Issues[0];
                var invalid=JsonSerializer.SerializeToElement(new[]{new{title="BAD_VIEW_TITLE",
                    left=original.Visual!.Value.GetProperty("left"),right=original.Visual.Value.GetProperty("right")}});
                var quiet=sample.Projects[1] with {Highlights=[],Issues=[
                    original with {Id="new-picture",VisualOptions=invalid},
                    original with {Id="bad-only",Title="无有效候选的提醒",Comparison=null,Visual=null,VisualOptions=invalid}]};
                Write(sample with {Projects=[quiet]});
                File.WriteAllText(file,File.ReadAllText(file).Replace("BAD_VIEW_TITLE",@"\uD800"));
                Refresh();view.Navigate("two",1);Wait(()=>true);
                var entry=Find<C.Button>(view).Where(b=>Find<C.TextBlock>(b).Any(x=>x.Text=="查看对照图  ›")).ToArray();
                Assert(entry.Length>=1,"quiet project offers comparison");
                Click(entry[0]);
                Wait(()=>Find<C.Image>(view).Count(x=>x.IsVisible && x.Source!=null)==2);
                Assert(Has(compare.Heading) && Has("无有效候选的提醒") && Has("收起依据") &&
                    Find<C.Border>(view).Any(x=>Equals(x.Tag,"new-picture")),"invalid candidate keeps primary picture and following text");
                Click(ActionButtonByText("处理提醒"));
                Assert(VisibleComment().IsEnabled && entry.Length==1,"one valid shortcut, feedback remains available");
                var side=original.Visual.Value.GetProperty("left");
                var same=JsonSerializer.SerializeToElement(new{title="重复",left=side,right=side});
                var good=original.VisualOptions!.Value[0];
                var alternatives=original with {Id="alternate",Visual=null,VisualOptions=JsonSerializer.SerializeToElement(new[]{same,same,same,good})};
                var noPair=alternatives with {VisualOptions=JsonSerializer.SerializeToElement(new[]{same})};
                var cases=quiet with {Reviews=[quiet.Reviews[0] with {State="已生成候选"}],Issues=[
                    noPair with {Id="bad1"},noPair with {Id="bad2"},noPair with {Id="bad3"},alternatives]};
                Write(sample with {Projects=[cases]});
                Refresh();view.Navigate("two",1);Wait(()=>true);
                Assert(Has(cases.Status) && Has("查看复盘  ›"),"latest review shown");
                Click(Find<C.Button>(view).Single(b=>Find<C.TextBlock>(b).Any(x=>x.Text=="查看复盘  ›")));
                Assert(Has("独立分析记录"),"latest review destination");
                view.Navigate("two",1);Wait(()=>true);
                Click(Find<C.Button>(view).Single(b=>Find<C.TextBlock>(b).Any(x=>x.Text=="查看对照图  ›")));
                Wait(()=>Find<C.Image>(view).Count(x=>x.IsVisible && x.Source!=null)==2);
                Assert(Has("第二视角") && Has("按文件名和尺寸") && !Has("对照图缺失"),
                    "candidate only, same image pairs excluded before shortcut limit");
                Write(sample);Refresh();view.Navigate("two",2);Wait(()=>true);
                var otherFeed=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"other")).FullName,"view.json");
                File.Copy(file,otherFeed);
                File.WriteAllText(store.Source,otherFeed);
                Refresh(false);view.Navigate("two",2);
                Wait(()=>Has("对照图缺失"));
                Assert(Has("已反馈") && Has(compare.Heading) && shell.projectCount==1,"same feed in different folder / missing pair");
                File.WriteAllText(store.Source,file);
                Refresh(false);
                string path=Path.Combine(root,"visuals",original.Visual!.Value.GetProperty("right").GetProperty("sha256").GetString()+".png");
                using(var held=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)){
                    Refresh();
                    Wait(()=>Has("对照图缺失"));
                    Assert(Has("已反馈") && Has(compare.Heading) && shell.projectCount==1,"locked right member keeps text and feedback");
                }
                Write(sample with {Projects=[sample.Projects[1] with {Issues=[
                    original with {Id="first"},original with {Id="second"},original with {Id="third"}]}]});
                Refresh();view.Navigate("two",2);
                int Previews()=>Find<C.Image>(view).Count(x=>x.IsVisible && x.Source!=null);
                Wait(()=>Previews()==4);
                Click(ActionButtonByText("查看对照图"));
                Wait(()=>Previews()==6);
                Assert(Previews()==6,"additional pictures on demand");
                sample.Projects[1].Issues[0]=original with {Visual=JsonSerializer.SerializeToElement(new{title=4})};
                Write(sample);Refresh();view.Navigate("two",2);
                Wait(()=>Has("对照图缺失"));
                Assert(Has("已反馈") && Has(compare.Heading) && shell.projectCount==1,"broken image keeps text and feedback");
                sample.Projects[1].Issues[0]=original with {Visual=null,VisualOptions=null};
                Write(sample);Refresh();Assert(Has("已反馈") && !Has("对照图缺失"),"no image keeps earlier feedback");

                var previousFeedback=File.ReadAllBytes(store.Feedback);
                var ask=new Resolution(new('a',64),new('b',64),"decision","ask","按哪版清单核对？",
                    ["按清单甲核对","按清单乙核对"],"","影响交付范围，确认后由智能体核对。","","","");
                ProjectIssue Card(Resolution r)=>original with {Id="decision",Body="隐藏的技术原文",Resolution=r};
                ProjectFeed Feed(Resolution r)=>sample with {Projects=[
                    first with {Issues=[Card(ask)]},sample.Projects[1] with {Issues=[Card(r),sample.Projects[1].Issues[0]]}]};
                void Display(Resolution r){
                    Write(Feed(r));Refresh();
                }
                C.Border DecisionCard()=>Find<C.Border>(view).Single(b=>b.Tag is ProjectIssue {Resolution:not null});
                C.TextBox Answer()=>Find<C.TextBox>(DecisionCard()).Single(t=>t.IsVisible && !t.IsReadOnly);
                bool Offers(string label)=>Find<C.Button>(DecisionCard()).Any(b=>b.IsVisible && b.Content is C.TextBlock t && t.Text==label);
                ProjectDecision[] Log()=>new ProjectStore(root).Load()!.Decisions;
                Display(ask);view.Navigate("two",0);Wait(()=>true);
                Click(Find<C.Button>(view).Single(b=>Find<C.TextBlock>(b).Any(x=>x.Text==ask.Question)));
                Assert(Has(ask.Question) && Has("需你决定") && Has(ask.Detail) && !Has("隐藏的技术原文") &&
                    !Offers("处理提醒") && !Offers("修改反馈") && shell.projectCount==2,"decision title and badge replace feedback");
                Wait(()=>Find<C.Image>(DecisionCard()).Count(x=>x.IsVisible && x.Source!=null)==2);
                Capture("decision");
                var confirmAnswer=ActionButtonByText("确认并执行");
                Answer().Text="   ";Click(confirmAnswer);
                Assert(!confirmAnswer.IsEnabled && !File.Exists(store.Decisions),"blank decision rejected");
                Click(ActionButtonByText("修改反馈"));
                C.TextBox Legacy()=>Find<C.TextBox>(view).Single(t=>t.IsVisible && !t.IsReadOnly &&
                    W.Automation.AutomationProperties.GetName(t)=="补充说明");
                Legacy().Text="保留旧反馈草稿";
                Answer().Text="保留原方案";
                view.Navigate("one",2);Wait(()=>true);
                Assert(Answer().Text=="","same case in another project isolated");
                view.Navigate("two",2);Refresh();
                Assert(Answer().Text=="保留原方案" && Legacy().Text=="保留旧反馈草稿","both drafts survive refresh");
                var newer=ask with {Revision=new('c',64),State="stale"};
                Write(Feed(newer));
                Click(ActionButtonByText("确认并执行"));
                log.WriteLine($"stale check file={File.Exists(store.Decisions)} draft={Answer().Text} footer={Find<C.TextBlock>(view).Last().Text}");
                Assert(!File.Exists(store.Decisions) && Answer().Text=="保留原方案" && Has("请刷新后核对"),"changed evidence blocks old submit");
                Refresh();Assert(Has("依据有变化") && Answer().Text=="","revised evidence needs fresh answer");
                Display(ask);
                Click(ActionButtonByText("B　"));
                Assert(Answer().Text==ask.Options[1],"choice uses full answer");
                confirmAnswer=ActionButtonByText("确认并执行");
                using(var held=File.Open(store.Decisions+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None)){
                    Click(confirmAnswer);
                    Assert(!File.Exists(store.Decisions) && Answer().Text==ask.Options[1] && Has("未能提交"),"exclusive decision lock and retry");
                }
                Click(confirmAnswer);
                Assert(Has("已提交，等待接收"),"immediate decision confirmation");
                Click(confirmAnswer);Refresh();
                var request=Log().Single();
                var json=JsonDocument.Parse(File.ReadAllBytes(store.Decisions)).RootElement[0];
                Assert(json.EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{
                    "action","answer","caseId","id","project","revision","time","trial"}.Order()) &&
                    request is {Action:"decide",Project:"two"} && request.Trial==sample.Start &&
                    request.CaseId==ask.CaseId && request.Revision==ask.Revision && request.Answer==ask.Options[1] &&
                    request.Id==Guid.ParseExact(request.Id,"N").ToString("N") && request.Time>=now,"decision schema and selected answer");
                Assert(Has("已提交，等待接收") && !Offers("确认并执行") && !Offers("请智能体调查") &&
                    shell.projectCount==1 && Legacy().Text=="保留旧反馈草稿" &&
                    previousFeedback.SequenceEqual(File.ReadAllBytes(store.Feedback)),"pending request and legacy feedback independent");
                view.Navigate("one",2);Wait(()=>true);
                Assert(Offers("确认并执行") && !Has("已提交，等待接收"),"no cross project pending");
                view.Navigate("two",2);Wait(()=>true);
                var accepted=ask with {LastId=request.Id,Answer=request.Answer};
                foreach(var (state,label) in new[]{("queued","排队中"),("investigating","自行调查中"),("verifying","复核中")}){
                    Display(accepted with {State=state});
                    Assert(Has(label) && !Offers("请智能体调查") && !Offers("确认并执行") && shell.projectCount==1,"running state "+state);
                }
                var resolved=accepted with {State="resolved",Result="已复核清单乙",History="曾选乙版"};
                Display(resolved);
                var history=Find<C.Expander>(DecisionCard()).Single(x=>Equals(x.Header,"查看历史"));
                history.IsExpanded=true;Wait(()=>true);
                Assert(Has("已解决") && Has(resolved.Result) && Has(request.Answer) && shell.projectCount==1 &&
                    Find<C.TextBox>(history).Single().Text==resolved.History,"resolved result and history reloaded");
                Capture("resolved");
                Click(ActionButtonByText("重新打开"));
                Assert(Log().Length==2 && Log()[1] is {Action:"withdraw",Answer:""},"reopen resolved decision");
                Display(ask with {LastId=Log().Last().Id,Kind="investigation",Options=[]});
                Click(ActionButtonByText("请智能体调查"));
                Assert(Log().Length==3 && Log()[2] is {Action:"investigate",Answer:""},"investigate without typing");
                Display(ask with {LastId=Log().Last().Id,State="blocked",Result="缺少核查记录"});
                Assert(Has("待补证") && shell.projectCount==2,"blocked needs input");
                Click(ActionButtonByText("重试调查"));
                Assert(Log().Length==4 && Log().Last().Action=="investigate","retry investigation");
                var retriedAsk=ask with {LastId=Log().Last().Id};
                Display(retriedAsk);
                Answer().Text="按双方另行签认的版本";
                Click(ActionButtonByText("确认并执行"));
                Assert(Log().Length==5 && Log().Last().Answer=="按双方另行签认的版本","custom answer");
                var active=Feed(ask with {LastId=Log().Last().Id});
                foreach(var invalidFeed in new[]{active with {Stopped=true},active with {End=now-1},active with {Generated=now-3600},
                    active with {Projects=[first,active.Projects[1] with {Cut=now-3600}]}}){
                    Write(invalidFeed);Refresh();
                    Assert(!Offers("确认并执行") && !Offers("请智能体调查") && Log().Length==5,"stop or expiry prevents submission");
                }
                var safe=File.ReadAllBytes(store.Decisions);
                Write(active);Refresh();
                File.WriteAllText(store.Decisions,"[{}]");
                Click(ActionButtonByText("请智能体调查"));Refresh();
                Assert(!Offers("请智能体调查") && Has("无法核对本机决策记录") && File.ReadAllText(store.Decisions)=="[{}]" &&
                    Legacy().Text=="保留旧反馈草稿","damaged queue kept intact");
                File.WriteAllBytes(store.Decisions,safe);
                Refresh();
                Assert(Answer().Text=="","successful decision clears its draft");
                Answer().Text="先调查，再决定";
                Assert(Has("调查不会附带草稿"),"investigation draft notice");
                Click(ActionButtonByText("请智能体调查"));
                Assert(Log().Length==6 && Log().Last() is {Action:"investigate",Answer:""},"investigation excludes draft");
                Display(ask with {LastId=Log().Last().Id,State="blocked",Result="还需要资料"});
                Assert(Answer().Text=="先调查，再决定","investigation preserves draft");
                Assert(Has("调查不会附带草稿"),"retry draft notice");
                Answer().Text="再调查一次，暂不确认";
                Click(ActionButtonByText("重试调查"));
                Assert(Log().Length==7 && Log().Last() is {Action:"investigate",Answer:""},"retry excludes draft");
                Display(newer);
                Assert(Answer().Text=="","retry draft stays with its revision");
                Display(resolved with {LastId=Log().Last().Id});
                Assert(Answer().Text=="再调查一次，暂不确认","retry restores same revision draft");
                Click(ActionButtonByText("重新打开"));
                Assert(Log().Length==8 && Log().Last() is {Action:"withdraw",Answer:""},"reopen excludes draft");
                Display(ask with {LastId=Log().Last().Id});
                Assert(Answer().Text=="再调查一次，暂不确认","reopen preserves draft");
                Click(ActionButtonByText("确认并执行"));
                Assert(Log().Length==9 && Log().Last() is {Action:"decide",Answer:"再调查一次，暂不确认"},"submit restored draft");
                Display(resolved with {LastId=Log().Last().Id,Answer=Log().Last().Answer});
                Assert(!Offers("确认并执行") && Offers("更改决定"),"resolved hides submitted draft");
                Click(ActionButtonByText("更改决定"));
                Assert(Answer().Text=="","edit resolved starts with no draft");
                Answer().Text="改用补发的清单";
                Click(ActionButtonByText("确认并执行"));
                Assert(Log().Length==10 && Log().Last() is {Action:"decide",Answer:"改用补发的清单"},"change resolved answer");

                var twin=new ProjectStore(root);
                var waiting=twin.Load()!;
                bool TrySend(ProjectStore writer,ProjectSnapshot seen){
                    try{
                        writer.Decide(seen,"two",seen.Feed.Projects[1].Issues[0].Resolution!,"investigate","");
                        return true;
                    }catch(Exception e) when(e is IOException or InvalidOperationException){return false;}
                }
                Assert(!TrySend(twin,waiting) && Log().Length==10,"fresh instance cannot resend pending request");
                Display(ask with {LastId=Log().Last().Id});
                var beforeRace=store.Load()!;
                var peer=twin.Load()!;
                var sends=Task.WhenAll(Task.Run(()=>TrySend(store,beforeRace)),Task.Run(()=>TrySend(twin,peer))).GetAwaiter().GetResult();
                Assert(sends.Count(x=>x)==1 && !TrySend(twin,peer) && Log().Length==11,"two writers append once and reject stale view");
                Refresh(false);
                Assert(Has("已提交，等待接收") && !Offers("请智能体调查"),"poll detects other instance while feed unchanged");
                using(var copy=new Shell(Path.Combine(root,"inbox"),true)){
                    var page=copy.projectPage=new(copy.UpdateProjectBadge,root);
                    copy.Show();Wait(()=>copy.Visible);
                    copy.projectTab.PerformClick();Wait(()=>page.IsLoaded);
                    var reload=page.RefreshAsync(true);
                    Wait(()=>reload.IsCompleted);reload.GetAwaiter().GetResult();
                    page.Navigate("two",2);Wait(()=>true);
                    Assert(Find<C.TextBlock>(page).Any(x=>x.IsVisible && x.Text=="已提交，等待接收") &&
                        !Find<C.Button>(page).Any(x=>x.IsVisible && x.Content is C.TextBlock t && t.Text is "确认并执行" or "请智能体调查") &&
                        copy.projectCount==1,"reopen while waiting shows pending without submit actions");
                    copy.Close();
                }
                var links=new ProjectStore(Directory.CreateDirectory(Path.Combine(root,"links")).FullName);
                string linkedSource=Path.Combine(root,"linked-view.json");
                Assert(CreateTestLink(linkedSource,file,IntPtr.Zero) && CreateTestLink(links.Feedback,store.Feedback,IntPtr.Zero) &&
                    CreateTestLink(links.Decisions,store.Decisions,IntPtr.Zero),"test links created");
                File.WriteAllText(links.Source,linkedSource);
                var linked=links.Load()!;
                Assert(linked.History.SequenceEqual(store.Load()!.History) && linked.Feed.Start==sample.Start &&
                    linked.DecisionStamp==null && linked.Decisions.Length==0,"legacy linked source and feedback readable, linked queue rejected");
                links.Save(linked,linked.History.Last());
                Assert(links.Load()!.History.Length==linked.History.Length+1 &&
                    previousFeedback.SequenceEqual(File.ReadAllBytes(store.Feedback)),"legacy linked feedback replaced independently");
                File.Delete(links.Decisions);
                File.Delete(linkedSource);
                Assert(Log().Length==11,"original queue preserved after link check");

                var proofIssue=Card(ask with {CaseId=new('e',64),Kind="investigation",State="blocked",Options=[],Question="能否核实图中标记？"});
                var policy=Card(ask with {CaseId=new('d',64)}) with {Id="policy",Comparison=null,Visual=null,VisualOptions=null};
                Write(sample with {Projects=[sample.Projects[1] with {Issues=[proofIssue,policy]}]});
                Refresh();view.Navigate("two",2);Wait(()=>true);
                Assert(Has("待补证") && Has("需你决定") && Has(proofIssue.Resolution!.Question) && Has(ask.Question) &&
                    shell.projectCount==2 && !Has("处理提醒"),"two resolution cards with investigation and decision");
                Wait(()=>Find<C.Image>(view).Count(x=>x.IsVisible && x.Source!=null)==2);
                Click(ActionButtonByText("查看依据"));
                var proofText=Find<C.Expander>(view).First(x=>Equals(x.Header,"技术原文与文件路径"));
                proofText.IsExpanded=true;Wait(()=>true);
                Assert(Find<C.TextBox>(proofText).Single().Text==proofIssue.Evidence,"first resolution card keeps picture and evidence");
                view.Navigate("two",2,policy.Id);Wait(()=>true);
                Assert(Find<C.Border>(view).First(b=>b.Tag is ProjectIssue).Tag is ProjectIssue {Id:"policy"} &&
                    OffersDecisionChoice(),"second resolution card opens first with choices");
                bool OffersDecisionChoice()=>Find<C.Button>(view).Any(x=>x.IsVisible && x.Content is C.TextBlock t && t.Text=="A　"+ask.Options[0]);
                Write(sample);Refresh();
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
                Assert(secondShell.projectCount==1 && Find<C.TextBlock>(secondShell.projectPage).Any(x=>x.IsVisible && x.Text=="已反馈") &&
                    new ProjectStore(root).Load()!.History.Count(x=>x.Project=="two" && x.Note=="核实版次")==1,"close after save, reopen app and reread once");
                secondShell.Close();
            }
            log.WriteLine("PASS");return 0;
        }catch(Exception e){log.WriteLine(e);return 1;}
        finally{sandbox.Delete(true);}
    }
}
