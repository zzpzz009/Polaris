using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using C=System.Windows.Controls;
using W=System.Windows;
using M=System.Windows.Media;
using I=System.Windows.Media.Imaging;
using static Workspace.BoardStyle;

namespace Workspace;

internal record IssuePicture(string Label,I.BitmapSource Image);
internal record IssuePictures(string Title,IssuePicture Left,IssuePicture Right,W.Int32Rect Focus)
{
    static string Caption(JsonElement node,string field){
        var value=node.GetProperty(field).GetString()?.Trim();
        if(string.IsNullOrEmpty(value) || value.Length>120 || value.Any(char.IsControl))throw new InvalidDataException();
        return value;
    }
    // Images live next to the locally configured snapshot. The feed can only name a digest.
    static IssuePicture Read(string folder,JsonElement node){
        string id=Caption(node,"sha256");
        if(id.Length!=64 || !id.All(char.IsAsciiHexDigitLower))throw new InvalidDataException();
        string file=Path.Combine(folder,id+".png");
        var chain=new Stack<string>();
        for(string? p=file;p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
        // Check the parent chain first. A junction must not redirect even the first file lookup.
        foreach(var p in chain)
            if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var input=File.OpenRead(file);
        if(input.Length is <33 or >4*1024*1024)throw new InvalidDataException();
        var data=new byte[input.Length];
        input.ReadExactly(data);
        if(Convert.ToHexStringLower(SHA256.HashData(data))!=id ||
            !data.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ||
            !data.AsSpan(12,4).SequenceEqual("IHDR"u8))throw new InvalidDataException();
        int width=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
        int height=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
        if(width is <1 or >4096 || height is <1 or >4096 || width*height>8_000_000)throw new InvalidDataException();
        using var stream=new MemoryStream(data);
        var frame=new I.PngBitmapDecoder(stream,I.BitmapCreateOptions.IgnoreColorProfile,I.BitmapCacheOption.OnLoad).Frames[0];
        frame.Freeze();
        return new(Caption(node,"label"),frame);
    }
    internal static IssuePictures? Load(string folder,JsonElement node){
        try{
            var title=Caption(node,"title");
            var a=node.GetProperty("left");
            var b=node.GetProperty("right");
            if(Caption(a,"sha256")==Caption(b,"sha256"))return null;
            var left=Read(folder,a);
            var right=Read(folder,b);
            var r=W.Int32Rect.Empty;
            if(node.TryGetProperty("focus",out var area)){
                int Field(string key)=>area.GetProperty(key).GetInt32();
                int x=Field("x"),y=Field("y"),w=Field("width"),h=Field("height");
                if(left.Image.PixelWidth!=right.Image.PixelWidth || left.Image.PixelHeight!=right.Image.PixelHeight ||
                    x<0 || y<0 || w<1 || h<1 || x>left.Image.PixelWidth-w || y>left.Image.PixelHeight-h)return null;
                r=new(x,y,w,h);
            }
            return new(title,left,right,r);
        }catch(Exception){return null;} // Damaged optional evidence must not hide a reminder or its feedback.
    }
}

internal sealed partial class ProjectBoard
{
    static C.Border Illustration(ProjectIssue issue,string folder,bool preload){
        var host=new C.Border{Tag=issue.Id};
        var views=new List<(string Caption,JsonElement Source,bool Suggested)>();
        if(issue.Visual is {} primary)views.Add(("原对照",primary,false));
        foreach(var view in issue.Suggestions())views.Add((view.Caption,view.Source,true));
        if(views.Count==0)return host;
        var panel=new C.StackPanel();
        var picture=new C.Border();
        var warning=Text("按文件名和尺寸配对，机位与画面内容待核对。",12,Amber,false,true);
        var picker=new C.ComboBox{ItemsSource=views.Select(x=>x.Caption).ToArray(),SelectedIndex=0,
            FontSize=13,Padding=new(8,5,8,5),MinHeight=28};
        if(views.Count>1){
            var row=Grid(0,12,-1);
            Add(row,Text("切换视角",13,Ink,true),0);
            W.Automation.AutomationProperties.SetName(picker,"切换视角");
            Add(row,picker,2);Push(panel,row,7);
        }
        Push(panel,warning,6);
        panel.Children.Add(picture);
        int revision=0;
        async void Load(){
            int index=picker.SelectedIndex;
            if(index<0)return;
            int requested=++revision;
            var view=views[index];
            host.Child=panel;
            warning.Visibility=view.Suggested?W.Visibility.Visible:W.Visibility.Collapsed;
            picture.Child=Text("正在核对图片…",12,Muted);
            picker.IsEnabled=false;
            var pair=await Task.Run(()=>IssuePictures.Load(folder,view.Source)).ConfigureAwait(false);
            _=host.Dispatcher.BeginInvoke(new Action(()=>{
                if(revision!=requested)return;
                picker.IsEnabled=true;
                picture.Child=pair==null?Text("对照图缺失或校验未通过，请查看文字依据。",13,Muted,false,true):Pictures(pair);
            }));
        }
        picker.SelectionChanged+=(_,_)=>Load();
        if(preload)Load();
        else host.Child=Button(Text("查看对照图",13,Blue,true),Load,Tint);
        return host;
    }
    static C.StackPanel Pictures(IssuePictures pair){
        var panel=new C.StackPanel();
        var title=Grid(-1,0);
        Add(title,Text(pair.Title,14,Ink,true,true),0);
        var hint=Text(pair.Focus.IsEmpty?"并排对比":"局部对比",12,Muted);
        Add(title,hint,1);
        Push(panel,title,7);
        var both=Grid(-1,12,-1);
        var full=new C.StackPanel{Visibility=W.Visibility.Collapsed};
        var large=new C.Image{Stretch=M.Stretch.Uniform,MaxHeight=620};
        var label=Text("",14,Ink,true,true);
        bool showLeft=false;
        void Show(bool left){
            showLeft=left;
            var photo=left?pair.Left:pair.Right;
            label.Text=photo.Label;
            hint.Text="全图";
            large.Source=photo.Image;
            both.Visibility=W.Visibility.Collapsed;full.Visibility=W.Visibility.Visible;
        }
        C.Button Preview(IssuePicture picture,bool left){
            var box=new C.StackPanel();
            var img=new C.Image{Source=pair.Focus.IsEmpty?picture.Image:new I.CroppedBitmap(picture.Image,pair.Focus),
                Stretch=M.Stretch.Uniform,MaxHeight=218};
            M.RenderOptions.SetBitmapScalingMode(img,M.BitmapScalingMode.HighQuality);
            box.Children.Add(img);
            var caption=Grid(-1,8,0);
            Add(caption,Text(picture.Label,13,Ink,true,true),0);
            Add(caption,Text("查看全图",12,Blue,true),2);
            caption.Margin=new(9,7,9,7);
            box.Children.Add(caption);
            var button=Button(box,()=>Show(left),Paper);
            button.Padding=new(1);
            W.Automation.AutomationProperties.SetName(button,picture.Label+"，查看全图");
            return button;
        }
        Add(both,Preview(pair.Left,true),0);
        Add(both,Preview(pair.Right,false),2);
        panel.Children.Add(both);
        var actions=Grid(-1,0,6,0);
        Add(actions,label,0);
        Add(actions,Button(Text("切换图片",13,Blue),()=>Show(!showLeft)),1);
        Add(actions,Button(Text("返回对比",13,Blue,true),()=>{
            large.Source=null;
            full.Visibility=W.Visibility.Collapsed;both.Visibility=W.Visibility.Visible;
            hint.Text=pair.Focus.IsEmpty?"并排对比":"局部对比";
        },Tint),3);
        Push(full,actions,6);
        full.Children.Add(large);
        panel.Children.Add(full);
        return panel;
    }
}
