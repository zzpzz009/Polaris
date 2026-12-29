using System.Text.Json;
using C=System.Windows.Controls;
using W=System.Windows;
using M=System.Windows.Media;

namespace Workspace;

internal sealed partial class ProjectStore
{
    // Validate parents before creating any directory and the open handle before truncation.
    internal static FileStream OpenSpaceCheckOutput(string name){
        string folder=AppContext.BaseDirectory;
        foreach(string child in new[]{"checks","space-test"}){
            folder=Path.Combine(folder,child);
            if(!Regular(folder))Directory.CreateDirectory(folder);
        }
        string path=Path.Combine(folder,name);
        Regular(path);
        var stream=new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        try{
            CheckFile(stream);
            stream.SetLength(0);
            return stream;
        }catch{stream.Dispose();throw;}
    }
}

internal static class SpaceCheck
{
    static IEnumerable<T> Find<T>(W.DependencyObject root) where T:W.DependencyObject{
        for(int i=0;i<M.VisualTreeHelper.GetChildrenCount(root);i++){
            var child=M.VisualTreeHelper.GetChild(root,i);
            if(child is T match)yield return match;
            foreach(var next in Find<T>(child))yield return next;
        }
    }
    internal static int Run(){
        try{return Test();}
        catch(Exception e) when(SpaceStore.ReadError(e)){return 1;}
    }
    static int Test(){
        using var log=new StreamWriter(ProjectStore.OpenSpaceCheckOutput("result.log")){AutoFlush=true};
        var sandbox=Directory.CreateTempSubdirectory("workspace-space-");
        try{
            string root=sandbox.FullName;
            string file=Path.Combine(root,"space.json"),marks=Path.Combine(root,"space-preview-marks.json");
            var store=new SpaceStore(root,root,true);
            void Assert(bool ok,string name){
                if(!ok)throw new InvalidOperationException(name);
                log.WriteLine(name+" PASS");
            }
            var first=new SpaceBatch("group",new string('a',64),"设计与媒体","图纸副本","整理候选",2,8192,
                "内容相同","签认原稿","引用关系","版本可追溯",["样本甲.png","样本乙.png"]);
            var second=first with {Id="other",Category="Git 资产",Title="仓库记录",Status="保护",Samples=[]};
            var p=new SpaceProject("alpha","示例甲","主机甲","进行中","部分目录未读",5,8192,2048,[first,second]);
            var q=p with {Id="beta",Name="示例乙",Host="主机乙",Bytes=4096,Duplicates=1024,Batches=[first]};
            var data=new SpaceSnapshot(1,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),[p,q]);
            void Write(SpaceSnapshot input)=>File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(input,
                new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
            var board=SpacePreview.Board(root);
            var frame=board.Frame();
            int width=1240;
            void Layout(){
                frame.Measure(new(width,840));
                frame.Arrange(new W.Rect(0,0,width,840));
                frame.UpdateLayout();
            }
            void Capture(string prefix="space"){
                var bmp=new M.Imaging.RenderTargetBitmap(width,840,96,96,M.PixelFormats.Pbgra32);
                bmp.Render(frame);
                var png=new M.Imaging.PngBitmapEncoder();
                png.Frames.Add(M.Imaging.BitmapFrame.Create(bmp));
                using var stream=ProjectStore.OpenSpaceCheckOutput($"{prefix}-{width}.png");
                png.Save(stream);
            }
            bool Has(string value)=>Find<C.TextBlock>(frame).Any(t=>t.Text.Contains(value));
            C.Button Action(string label)=>Find<C.Button>(frame).First(b=>b.Content is C.TextBlock t && t.Text==label);
            void Click(C.Button button){
                if(!button.IsEnabled)throw new InvalidOperationException("disabled "+button.Content);
                button.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
                Layout();
            }
            void Tap(string label)=>Click(Action(label));
            void Refresh()=>Tap("↻  刷新");
            Layout();
            Assert(Has("尚无空间盘点数据") && !File.Exists(file) && !File.Exists(marks),"preview opens empty without creating source or marks");
            File.WriteAllText(file,"{");Refresh();
            Assert(Has("无法读取空间盘点"),"broken JSON");
            Write(data with {Projects=[p with {Files=-1}]});Refresh();
            Assert(Has("无法读取空间盘点"),"invalid count");
            Write(data with {Projects=[]});Refresh();
            Assert(Has("没有项目"),"empty snapshot");
            var offline=q with {Files=0,Bytes=0,Duplicates=0,Batches=[],Coverage="未覆盖"};
            Write(data with {Projects=[offline]});Refresh();
            Assert(Has("已覆盖 0 / 1 个项目") && Has("占用未知") && !Has("0 个文件"),"all offline size unknown");
            Write(data with {Projects=[p,offline]});Refresh();
            Assert(Has("已覆盖 1 / 2 个项目") && Has("8 KiB") && Find<C.Button>(frame)
                .Any(b=>b.ToolTip is string tip && tip.Contains("占已覆盖项目")),"partial coverage uses measured scope");
            Write(data);Refresh();
            Click(Find<C.Button>(frame).Single(b=>W.Automation.AutomationProperties.GetName(b)==p.Name));
            var normal=new SpaceStore(root,root);
            Parallel.Invoke(()=>normal.Save(p.Id,first,"排除",null),()=>normal.Save(q.Id,first,"保留",null));
            Assert(normal.Marks().Length==2 && store.Marks().Length==0,"concurrent normal marks preserved and isolated from preview");
            byte[] baseline=File.ReadAllBytes(file);
            Assert(Has("12 KiB") && Has("3 KiB") && Has("预计可释放") && Has("待核") &&
                Has("源盘实际释放  0 B") && Has("全局净节省  0 B") && Has("不能相加"),"project totals independent of overlapping batches");
            Assert(Has("部分目录未读") && Has("内容相同") && Has("签认原稿") && Has("引用关系") &&
                Has("版本可追溯") && Has("样本乙.png"),"coverage and evidence on first page");
            Capture();
            Tap("设计与媒体");
            Assert(Has("图纸副本") && !Has("仓库记录"),"category filter");
            Tap("保护");Assert(Has("没有符合条件"),"combined filters");
            Tap("整理候选");Tap("排除");Refresh();
            Assert(Has("本机已标记为“排除”") && store.Marks().Single().Project==p.Id,"exclude survives reload");
            Click(Find<C.Button>(frame).Single(b=>W.Automation.AutomationProperties.GetName(b)==q.Name));
            Assert(Has("主机乙  ·") && !Has("本机已标记"),"same batch and stamp isolated by project");
            Tap("标为待核");Refresh();Tap("待我核对");
            Assert(store.Marks().Single(m=>m.Project==q.Id).Choice=="待核" && Has("本机已标记为“待核”")
                && Has("整理候选"),"manual recheck independent of system classification");
            Tap("保留");Assert(Has("没有符合条件"),"note filter reapplied after edit");
            Tap("已保留");
            Assert(store.Marks().Length==2 && Has("本机已标记为“保留”"),"keep");
            Tap("撤销");Assert(Has("没有符合条件"),"undo removes retained item from filter");
            Tap("未标记");
            Assert(store.Marks().Single().Project==p.Id && baseline.SequenceEqual(File.ReadAllBytes(file)),"undo preserves other project and source");
            width=520;Layout();
            var picker=Find<C.ComboBox>(frame).Single();
            picker.SelectedIndex=0;Layout();
            Assert(picker.Visibility==W.Visibility.Visible && Has("主机甲  ·") && Has("本机已标记为“排除”") &&
                Action("空间与归档").ActualWidth>=70 && Find<C.ScrollViewer>(frame).All(s=>s.ScrollableWidth==0),"narrow picker and fit");
            Capture();
            Tap("设计与媒体");
            Assert(Has("图纸副本") && !Has("仓库记录"),"select unchanged batch id before evidence revision");
            var changed=first with {Stamp=new string('b',64),Title="新版图纸"};
            Write(data with {Projects=[p with {Batches=[changed]}]});
            Tap("保留");Assert(Has("请刷新后重新核对") && store.Marks().Single().Choice=="排除","stale write refused");
            Refresh();Assert(Has("原标记已失效") && Action("撤销").IsEnabled,"changed stamp invalidates mark");
            var oldFrame=frame;
            var otherFrame=SpacePreview.Board(root).Frame();
            frame=otherFrame;Layout();Tap("保留");
            frame=oldFrame;Layout();Tap("撤销");
            Assert(Has("请刷新后重新核对") && store.Marks().SingleOrDefault()==new SpaceMark(p.Id,changed.Id,changed.Stamp,"保留"),
                "second window protects new mark from stale undo");
            Refresh();
            frame=otherFrame;Layout();Tap("标为待核");
            frame=oldFrame;Layout();Tap("排除");
            Assert(Has("请刷新后重新核对") && store.Marks().Single().Choice=="待核",
                "second window protects changed choice from stale save");
            Write(data with {Projects=[p with {Batches=[first]}]});Refresh();
            Assert(Has("原标记已失效"),"refresh before removing obsolete mark");
            Tap("撤销");Assert(store.Marks().Length==0 && normal.Marks().Length==2,"stale mark can be removed in isolation");
            Write(data);
            CheckMarkLimit();
            void CheckMarkLimit(){
                const int limit=12*1024*1024;
                var options=new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
                var initial=new SpaceMark(p.Id,first.Id,first.Stamp,"保留");
                int stride=JsonSerializer.SerializeToUtf8Bytes(initial,options).Length+1;
                int count=(limit-1)/stride;
                var history=Enumerable.Range(0,count).Select(i=>initial with {Batch=i.ToString("D5")}).ToArray();
                history[0]=initial;
                // Include one comma per item and one extra byte for the two brackets.
                history[1]=initial with {Batch=history[1].Batch+new string('x',limit-1-count*stride)};
                File.WriteAllBytes(marks,JsonSerializer.SerializeToUtf8Bytes(history,options));
                store.Save(p.Id,first,"排除",initial);
                var prior=File.ReadAllBytes(marks);
                Assert(prior.Length==limit && store.Marks().Last()==initial with {Choice="排除"},"mark update at size limit");
                bool refused=false;
                try{store.Save(p.Id,second,"待核",null);}
                catch(InvalidDataException){refused=true;}
                Assert(refused && File.ReadAllBytes(marks).SequenceEqual(prior) && store.Marks().Length==count &&
                    !Directory.EnumerateFiles(root,"*.tmp").Any(),"oversized mark update refused without replacing history");
            }
            Write(data with {Generated=0});Refresh();
            Assert(Has("无法读取空间盘点"),"reject zero timestamp");
            Write(data);
            File.WriteAllText(marks,"[");Refresh();
            Assert(Has("本机标记无法读取") && !Action("排除").IsEnabled && File.ReadAllText(marks)=="[","broken marks preserved");
            Write(data with {Projects=[q with {Batches=[]}]});
            board=new ProjectBoard((_,_)=>{},root,marksDirectory:root);
            frame=board.Frame();width=1100;Layout();
            var read=board.RefreshAsync(true);
            while(!read.IsCompleted){Application.DoEvents();Thread.Sleep(5);}
            read.GetAwaiter().GetResult();Layout();
            Assert(Has("尚未连接项目观察"),"normal board without observation source");
            Tap("空间与归档");
            Assert(Has("本项目暂无批次") && Has("主机乙  ·"),"normal board uses supplied home");
            Write(data with {Generated=data.Generated-40*3600,Projects=[p with {Coverage="定时盘点已送达"}]});
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddMinutes(-2));
            read=board.RefreshAsync(false);
            while(!read.IsCompleted){Application.DoEvents();Thread.Sleep(5);}
            read.GetAwaiter().GetResult();Layout();
            Assert(Has("定时盘点已送达") && Has("盘点时间过期") && Has("不能作为处置依据") && Has("仍可添加本机标记"),
                "background refresh without observation and stale warning");
            Tap("标为待核");
            Assert(normal.Marks().Any(m=>m.Project==p.Id && m.Choice=="待核") && File.ReadAllText(marks)=="[",
                "normal data folder and preview marks remain isolated");
            string actual=Path.Combine(AppContext.BaseDirectory,"space.json");
            if(File.Exists(actual)){
                var input=File.ReadAllBytes(actual);
                var live=new SpaceStore(AppContext.BaseDirectory,AppContext.BaseDirectory,true).Load()!;
                board=SpacePreview.Board(AppContext.BaseDirectory);
                frame=board.Frame();width=1240;Layout();
                Assert(live.Projects.Length>0 && Has("预计可释放"),"packaged snapshot");
                Capture("pilot");
                foreach(var project in live.Projects){
                    Click(Find<C.Button>(frame).Single(b=>W.Automation.AutomationProperties.GetName(b)==project.Name));
                    Assert(Has(project.Host+"  ·") && Has(project.Coverage),"project "+project.Id);
                }
                Assert(File.ReadAllBytes(actual).SequenceEqual(input),"packaged input unchanged");
            }
            log.WriteLine("PASS");return 0;
        }catch(Exception e){log.WriteLine(e);return 1;}
        finally{sandbox.Delete(true);}
    }
}
