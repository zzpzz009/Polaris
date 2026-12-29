using C=System.Windows.Controls;
using W=System.Windows;
using static Workspace.BoardStyle;

namespace Workspace;

internal sealed partial class ProjectBoard
{
    static C.Border Reading(string label,string value){
        var pair=new C.StackPanel();
        Push(pair,Text(label,13,Muted,false,true),3);
        pair.Children.Add(Text(value,19,Ink,true,true));
        return new C.Border {Padding=new(16,10,14,11),Child=pair};
    }
    void IssueCard(ProjectItem project,ProjectIssue issue,bool preload){
        var c=issue.Comparison;
        var panel=new C.StackPanel();
        Push(body,Box(panel,pad:19),14);
        var head=Grid(-1,12,0);
        Add(head,Text(c?.Heading??issue.Title,18,Ink,true,true),0);
        bool pending=Pending(project,issue);
        Add(head,Pill(pending?"待确认":"已反馈",pending?Amber:Green,pending?Warm:Paint("EAF8F1")),2);
        Push(panel,head,12);
        if(c==null){
            Push(panel,Text(issue.Body,14,Ink,false,true),7);
        }else{
            var pair=Grid(-1,1,-1);
            Add(pair,Reading(c.LeftLabel,c.Left),0);
            Add(pair,new C.Border{Background=Paint("D7E1EE"),Margin=new(0,12,0,12)},1);
            Add(pair,Reading(c.RightLabel,c.Right),2);
            Push(panel,new C.Border{Background=Paper,CornerRadius=new(8),Child=pair},12);
            void Row(string label,string message){
                var row=Grid(77,-1);
                var key=Text(label,14,Ink,true);
                key.VerticalAlignment=W.VerticalAlignment.Top;
                Add(row,key,0);
                Add(row,Text(message,14,Ink,false,true),1);
                Push(panel,row,7);
            }
            Row("资料显示",c.Meaning);
            Row("怎么核对",c.Action);
        }
        if(issue.Visual is {} visual && snapshot?.Visuals is {} folder)
            Push(panel,Illustration(issue.Id,folder,visual,preload),3);
        panel.Children.Add(new C.Border{Height=1,Background=Line,Margin=new(0,7,0,9)});
        var tools=Grid(0,14,-1,8,0);
        bool focused=issue.Id==focusedIssue;
        var sources=new C.StackPanel{Visibility=focused?W.Visibility.Visible:W.Visibility.Collapsed,Margin=new(0,12,0,0)};
        var editor=new C.StackPanel{Visibility=W.Visibility.Collapsed};
        var sourceText=Text(focused?"收起依据  ︿":"查看依据  ﹀",13,Blue,true);
        var key=Key(issue);
        var last=Last(project,key);
        string actionLabel=last==null?"处理提醒":"修改反馈";
        var actionText=Text(actionLabel,13,Blue,true);
        string meta=last==null?"发现时间  "+When(issue.Time):"上次记录  "+last.Choice;
        Add(tools,Button(sourceText,()=>{
            bool show=sources.Visibility!=W.Visibility.Visible;
            sources.Visibility=show?W.Visibility.Visible:W.Visibility.Collapsed;
            sourceText.Text=show?"收起依据  ︿":"查看依据  ﹀";
        }),0);
        Add(tools,Text(meta,12,Muted,false,true),2);
        Add(tools,Button(actionText,()=>{
            bool show=editor.Visibility!=W.Visibility.Visible;
            editor.Visibility=show?W.Visibility.Visible:W.Visibility.Collapsed;
            actionText.Text=show?"收起判断":actionLabel;
        },Tint),4);
        panel.Children.Add(tools);
        if(c!=null){
            Push(sources,Text(c.Source,14,Ink,true,true),7);
            Push(sources,Text(c.Detail,14,Ink,false,true),6);
            Push(sources,Text(c.Location,13,Muted,false,true),9);
        }
        Expand(sources,"技术原文与文件路径",issue.Evidence,c==null);
        panel.Children.Add(sources);
        Feedback(editor,key,c?.Heading??issue.Title,true);
        if(drafts.ContainsKey((snapshot!.Feed.Start,project.Id,key))){
            editor.Visibility=W.Visibility.Visible;
            actionText.Text="收起判断";
        }
        panel.Children.Add(editor);
    }
}
