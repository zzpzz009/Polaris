using C=System.Windows.Controls;
using W=System.Windows;
using static Workspace.BoardStyle;

namespace Workspace;

internal sealed partial class ProjectBoard
{
    readonly Dictionary<(long,string,string),(int Choice,string Note)> drafts=[];
    ProjectFeedback? confirmation;
    internal bool Saving=>saving;
    void Feedback(C.Panel card,string subject,string title){
        var source=snapshot!;
        var p=Current;
        var last=Last(p,subject);
        if(last!=null && last==confirmation)message="已保存到本机  ·  "+title+"  ·  "+last.Choice;
        var key=(source.Feed.Start,p.Id,subject);
        var draft=drafts.GetValueOrDefault(key,(-1,""));
        var chooser=new C.ComboBox{ItemsSource=ProjectStore.Choices,SelectedIndex=draft.Item1,
            FontSize=13,MinWidth=155,Padding=new(6,5,6,5),VerticalContentAlignment=W.VerticalAlignment.Center};
        W.Automation.AutomationProperties.SetName(chooser,"反馈类型");
        var comment=new C.TextBox{Text=draft.Item2,MaxLength=500,Padding=new(8),FontSize=13,
            VerticalContentAlignment=W.VerticalAlignment.Center,BorderBrush=Line,ToolTip="补充说明，最多 500 字"};
        W.Automation.AutomationProperties.SetName(comment,"补充说明");
        var hint=Text("只记录判断，不会修改原稿或自动派工。选“遗漏重要事项”时请补充说明。",12,Muted,false,true);
        if(drafts.ContainsKey(key)){
            hint.Text="反馈尚未保存，请核对后重新保存。"+hint.Text;
            hint.Foreground=Amber;
        }
        void Keep(){
            drafts[key]=(chooser.SelectedIndex,comment.Text);
            UpdateNotice("反馈尚未保存");
        }
        chooser.SelectionChanged+=(_,_)=>Keep();
        comment.TextChanged+=(_,_)=>Keep();
        var save=Button(Text("保存反馈",13,White,true),async ()=>{
            if(reading||saving){
                hint.Text="正在同步，请稍后重新保存。草稿已保留。";
                hint.Foreground=Amber;
                UpdateNotice(hint.Text);
                return;
            }
            if(chooser.SelectedIndex<0){hint.Text="请先选择反馈类型";hint.Foreground=Amber;return;}
            if(chooser.SelectedIndex==3 && string.IsNullOrWhiteSpace(comment.Text)){
                hint.Text="请说明遗漏了什么";hint.Foreground=Amber;return;
            }
            var value=new ProjectFeedback(key.Start,p.Id,subject,title,(string)chooser.SelectedItem,comment.Text.Trim(),Now);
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
