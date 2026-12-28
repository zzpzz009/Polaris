using W=System.Windows;
using C=System.Windows.Controls;
using M=System.Windows.Media;
using static System.Windows.GridUnitType;
namespace Workspace;

internal static class BoardStyle
{
    internal static M.Brush Paint(string hex){
        var b=new M.SolidColorBrush((M.Color)M.ColorConverter.ConvertFromString("#"+hex));
        b.Freeze();return b;
    }
    internal static readonly M.Brush Ink=Paint("192940"),Muted=Paint("60718A"),Blue=Paint("215DCA"),Tint=Paint("EBF3FF"),
        Line=Paint("E0E7F1"),White=M.Brushes.White,Amber=Paint("A35D07"),Red=Paint("B73736"),Green=Paint("147960");
    internal static readonly C.ControlTemplate ButtonStyle=(C.ControlTemplate)W.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
          <Border CornerRadius="7" Background="{TemplateBinding Background}" Padding="{TemplateBinding Padding}"
                  BorderThickness="1" BorderBrush="{TemplateBinding BorderBrush}" x:Name="box" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <ContentPresenter VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="#8DB7FA"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="#215DCA"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="box" Property="Opacity" Value="0.5"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    internal static C.TextBlock Text(string value,double size=13,M.Brush? ink=null,bool bold=false,bool wrap=false)=>new(){
        Text=value,FontSize=size,Foreground=ink??Ink,FontWeight=bold?W.FontWeights.SemiBold:W.FontWeights.Normal,
        TextTrimming=wrap?W.TextTrimming.None:W.TextTrimming.CharacterEllipsis,
        TextWrapping=wrap?W.TextWrapping.Wrap:W.TextWrapping.NoWrap,VerticalAlignment=W.VerticalAlignment.Center};
    internal static C.Grid Grid(params double[] sizes){
        var grid=new C.Grid();
        foreach(var n in sizes)grid.ColumnDefinitions.Add(new(){Width=n==0?W.GridLength.Auto:n<0?new(-n,Star):new(n)});
        return grid;
    }
    internal static void Add(C.Grid grid,W.UIElement view,int col,int row=0){
        C.Grid.SetColumn(view,col);C.Grid.SetRow(view,row);grid.Children.Add(view);
    }
    internal static C.Border Box(W.UIElement child,M.Brush? color=null,int pad=0)=>new(){
        Child=child,CornerRadius=new(11),Background=color??White,Padding=new(pad),BorderThickness=new(1),BorderBrush=Line};
    internal static C.Button Button(object content,Action click,M.Brush? fill=null){
        var button=new C.Button{Template=ButtonStyle,Content=content,Background=fill??White,BorderBrush=M.Brushes.Transparent,
            Cursor=System.Windows.Input.Cursors.Hand,Padding=new(10,7,10,7)};
        button.Click+=(_,_)=>click();
        return button;
    }
    internal static C.ScrollViewer Scroll(C.StackPanel content)=>new(){Content=content,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled};
}
