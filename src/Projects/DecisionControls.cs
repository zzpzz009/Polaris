using C=System.Windows.Controls;
using W=System.Windows;
using static Workspace.BoardStyle;

namespace Workspace;

internal sealed partial class ProjectBoard
{
    readonly Dictionary<(long,string,string,string),string> answers=[];

    void DecisionControls(C.Panel panel,ProjectItem p,Resolution r,bool waiting){
        var source=snapshot!;
        var key=(source.Feed.Start,p.Id,r.CaseId,r.Revision);
        bool closed=r.State=="resolved";
        if(r.History!="" || closed)Expand(panel,"查看历史",r.History);
        if(source.DecisionStamp==null){
            Push(panel,Text("无法核对本机决策记录。请检查文件后刷新，暂不能提交。",13,Red,false,true));
            return;
        }
        if(waiting || r.Running)return;
        if(Resolution.Expired(source.Feed,p,Now)){
            Push(panel,Text("观察已停止或数据过期，请在新的采样到达后再处理。",13,Amber,false,true));
            return;
        }
        if(r.State=="stale")Push(panel,Text("依据已经变化，请核对新资料后重新决定。",13,Amber,true,true),5);
        var hint=Text("只更新 Polaris 项目记录并调查，不改业务原件。",12,Muted,false,true);
        void Warn(string message){
            hint.Foreground=Amber;
            hint.Text=message;
            UpdateNotice(message);
        }
        async Task Submit(string action,string answer=""){
            if(saving)return;
            if(reading || !ReferenceEquals(snapshot,source) || p.Id!=selected || tab!=2 ||
                Resolution.Expired(source.Feed,p,Now)){
                Warn("数据正在同步或已过期，请刷新后再试。");return;
            }
            if(action=="decide" && (string.IsNullOrWhiteSpace(answer) || answer.Length>500)){
                Warn("请选择一项，或填写不超过 500 字的结论。");return;
            }
            saving=true;IsEnabled=false;
            UpdateNotice("正在保存请求…");
            await Dispatcher.InvokeAsync(async ()=>{
                try{
                    await Task.Run(()=>store.Decide(source,p.Id,r,action,answer));
                    if(action=="decide")answers.Remove(key);
                    await ReadAsync(true,afterDecision:true);
                }catch(InvalidOperationException){
                    Warn("项目资料或处理进度已更新，请刷新后核对。草稿已保留。");
                }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException
                    or System.Text.Json.JsonException or ArgumentException or NotSupportedException){
                    Warn("未能提交，请检查本机记录和权限后重试。草稿已保留。");
                }finally{saving=false;IsEnabled=true;}
            }).Task.Unwrap();
        }

        bool editing=answers.TryGetValue(key,out var draft);
        var editor=new C.StackPanel{Visibility=editing || r.NeedsInput?W.Visibility.Visible:W.Visibility.Collapsed};
        var input=new C.TextBox{Text=draft??"",MaxLength=500,Padding=new(9,6,9,6),FontSize=14,
            TextWrapping=W.TextWrapping.Wrap,BorderBrush=Line,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,MaxHeight=120};
        W.Automation.AutomationProperties.SetName(input,"自定义答案");
        var options=new List<C.Button>();
        void Mark(){
            for(int i=0;i<options.Count;i++){
                bool selected=input.Text==r.Options[i];
                options[i].BorderBrush=selected?Blue:Line;
                options[i].Background=selected?Tint:White;
            }
        }
        for(int i=0;i<r.Options.Length;i++){
            string option=r.Options[i];
            var choice=Button(Text($"{(char)('A'+i)}　{option}",14,Ink,true,true),()=>input.Text=option);
            options.Add(choice);
            Push(editor,choice,5);
        }
        Mark();
        Push(editor,Text(r.Options.Length==0?"补充你的结论（选填，最多 500 字）":"选中后可修改，也可自定义答案（最多 500 字）",12,Muted,false,true),5);
        Push(editor,input,8);
        var execute=Button(Text("确认并执行",13,White,true),async ()=>await Submit("decide",input.Text),Blue);
        execute.IsEnabled=!string.IsNullOrWhiteSpace(input.Text);
        input.TextChanged+=(_,_)=>{
            answers[key]=input.Text;
            execute.IsEnabled=!string.IsNullOrWhiteSpace(input.Text);
            Mark();
            UpdateNotice("答案尚未提交");
        };
        execute.HorizontalAlignment=W.HorizontalAlignment.Left;
        Push(editor,execute,6);
        panel.Children.Add(editor);
        var actions=new C.WrapPanel();
        void AddAction(string label,Action click){
            var action=Button(Text(label,13,Blue,true),click,Tint);
            action.Margin=new(0,0,8,4);
            actions.Children.Add(action);
        }
        if(closed){
            AddAction("更改决定",()=>{editor.Visibility=W.Visibility.Visible;input.Focus();});
            AddAction("重新打开",async ()=>await Submit("withdraw"));
        }else{
            AddAction(r.State=="blocked"?"重试调查":"请智能体调查",async ()=>await Submit("investigate"));
            Push(panel,Text("调查不会附带草稿。返回同一版资料时，仍可继续编辑。",12,Muted,false,true),5);
        }
        if(r.Answer!="" && !closed)AddAction("撤回决定",async ()=>await Submit("withdraw"));
        Push(panel,actions,3);
        Push(panel,hint,6);
    }
}
