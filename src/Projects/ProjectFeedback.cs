using C=System.Windows.Controls;
using W=System.Windows;
using static Workspace.BoardStyle;

namespace Workspace;

internal sealed partial class ProjectBoard
{
    readonly Dictionary<(long,string,string),(int Choice,string Note)> drafts=[];
    ProjectFeedback? confirmation;
    internal bool Saving=>saving;
    void Feedback(C.Panel card,string subject,string title,bool guided=false){
        var source=snapshot!;
        var p=Current;
        var last=Last(p,subject);
        if(last!=null && last==confirmation)message="已保存到本机  ·  "+title+"  ·  "+last.Choice;
        var key=(source.Feed.Start,p.Id,subject);
        var (choice,note)=drafts.TryGetValue(key,out var draft)?draft:
            guided && last!=null?(Array.IndexOf(ProjectStore.Choices,last.Choice),last.Note):(-1,"");
        var comment=new C.TextBox{Text=note,MaxLength=500,Padding=new(8),FontSize=13,
            VerticalContentAlignment=W.VerticalAlignment.Center,BorderBrush=Line,ToolTip="补充说明，最多 500 字"};
        W.Automation.AutomationProperties.SetName(comment,"补充说明");
        var hint=Text("只记录判断，不会修改原稿或自动派工。选“遗漏重要事项”时请补充说明。",12,Muted,false,true);
        if(drafts.ContainsKey(key)){
            hint.Text="反馈尚未保存，请核对后重新保存。"+hint.Text;
            hint.Foreground=Amber;
        }
        void Keep(){
            drafts[key]=(choice,comment.Text);
            UpdateNotice("反馈尚未保存");
        }
        comment.TextChanged+=(_,_)=>Keep();
        var save=Button(Text("保存反馈",13,White,true),async ()=>{
            if(reading||saving){
                hint.Text="正在同步，请稍后重新保存。草稿已保留。";
                hint.Foreground=Amber;
                UpdateNotice(hint.Text);
                return;
            }
            if(choice<0){hint.Text="请先选择反馈类型";hint.Foreground=Amber;return;}
            if(choice==3 && string.IsNullOrWhiteSpace(comment.Text)){
                hint.Text="请说明遗漏了什么";hint.Foreground=Amber;return;
            }
            var value=new ProjectFeedback(key.Start,p.Id,subject,title,ProjectStore.Choices[choice],comment.Text.Trim(),Now);
            UpdateNotice("正在保存反馈…");
            saving=true;
            // Keep navigation and rebuilt editors locked until the saved version is reloaded.
            IsEnabled=false;
            await Dispatcher.InvokeAsync(async ()=>{
                try{
                    await Task.Run(()=>persist(source,value));
                    drafts.Remove(key);
                    await ReadAsync(true,value);
                }catch(InvalidOperationException){
                    hint.Text="底稿或反馈已变，请刷新后核对再保存。已保留草稿。";hint.Foreground=Amber;UpdateNotice(hint.Text);return;
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or ArgumentException or NotSupportedException){
                    hint.Text="未能保存反馈，请检查本机数据文件和权限。已保留草稿。";hint.Foreground=Red;UpdateNotice(hint.Text);return;
                }finally{saving=false;IsEnabled=true;}
            }).Task.Unwrap();
        },Blue);
        if(guided){
            var controls=new C.StackPanel{Margin=new(0,10,0,0)};
            Push(controls,Text("这条提醒要怎么处理？",15,Ink,true),10);
            var labelsForChoice=new[]{"已核对，提醒准确","已知，不再提醒","提醒有误","补充遗漏","还需核实"};
            var options=new List<C.Button>();
            var noteLabel=Text("",13,Muted);
            void Highlight(){
                int selected=choice;
                noteLabel.Text=selected==3?"遗漏内容（必填）":"补充说明（选填）";
                for(int i=0;i<options.Count;i++){
                    var b=options[i];
                    b.Background=i==selected?Tint:White;
                    b.BorderThickness=new(1);
                    b.BorderBrush=i==selected?Blue:Line;
                    ((C.TextBlock)b.Content).Foreground=i==selected?Blue:Ink;
                }
                hint.Foreground=Muted;
                hint.Text=selected switch{
                    3=>"请说明还漏了什么。保存后仍可在待确认中看到这条提醒。",
                    4=>"这条提醒将保留在待确认中，不会自动发起调查。",
                    >=0=>"这条提醒会从待确认数量中扣除，历史记录仍保留。反馈不代表项目验收。",
                    _=>"只处理这条提醒。不会修改原文件，也不代表项目验收。"};
            }
            for(int i=0;i<labelsForChoice.Length;i++){
                int k=i;
                var b=Button(Text(labelsForChoice[i],13,Ink),()=>{choice=k;Keep();Highlight();});
                b.Margin=new(0,0,7,5);b.Padding=new(12,7,12,7);
                options.Add(b);
            }
            void Group(string name,params int[] indices){
                var row=Grid(97,-1);
                var choices=new C.WrapPanel();
                foreach(int i in indices)choices.Children.Add(options[i]);
                var heading=Text(name,13,Muted,true);
                heading.Margin=new(0,0,0,5);
                Add(row,heading,0);Add(row,choices,1);Push(controls,row,3);
            }
            Group("保留待确认",4,3);
            Group("移出待确认",0,1,2);
            Highlight();
            if(drafts.ContainsKey(key))hint.Text="反馈尚未保存，请核对后重新保存。"+hint.Text;

            Push(controls,hint,10);
            Push(controls,noteLabel,5);
            var input=Grid(-1,10,0);
            Add(input,comment,0);Add(input,save,2);
            controls.Children.Add(input);card.Children.Add(controls);
            return;
        }
        var chooser=new C.ComboBox{ItemsSource=ProjectStore.Choices,SelectedIndex=choice,
            FontSize=13,MinWidth=155,Padding=new(6,5,6,5),VerticalContentAlignment=W.VerticalAlignment.Center};
        W.Automation.AutomationProperties.SetName(chooser,"反馈类型");
        chooser.SelectionChanged+=(_,_)=>{choice=chooser.SelectedIndex;Keep();};
        var row=Grid(0,8,-1,8,0);
        Add(row,chooser,0);Add(row,comment,2);Add(row,save,4);
        var form=new C.StackPanel{Margin=new(0,9,0,0)};
        var labels=Grid(163,-1);
        Add(labels,Text("反馈类型",12,Muted),0);Add(labels,Text("补充说明",12,Muted),1);
        Push(form,labels,5);
        Push(form,row,7);form.Children.Add(hint);
        var label=last==null?"添加反馈":$"已反馈　{last.Choice}  ·  {When(last.Time)}　修改";
        var section=new C.Expander{Header=label,Content=form,Foreground=Blue,FontSize=13,IsExpanded=drafts.ContainsKey(key)};
        card.Children.Add(section);
    }
}
