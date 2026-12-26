using System.Drawing.Drawing2D;

namespace Workspace;

internal sealed partial class TodayClient
{
    // Load once from the installed launcher so updates can change the icon independently.
    static readonly Lazy<Bitmap?> appIcon=new(()=>{
        try{
            if(InstallDir() is not string dir)return null;
            using var icon=Icon.ExtractIcon(Path.Combine(dir,"TodayCN.exe"),0,96);
            return icon?.ToBitmap();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException
            or System.Runtime.InteropServices.ExternalException){return null;}
    });

    internal override void DrawIcon(Graphics g){
        if(appIcon.Value is {} image){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            g.DrawImage(image,new Rectangle(0,0,32,32));
            return;
        }
        using var shape=Shell.Rounded(new RectangleF(0,0,32,32),9);
        using var green=new LinearGradientBrush(new Point(0,0),new Point(26,32),Color.FromArgb(32,192,145),Color);
        g.FillPath(green,shape);
        using var pen=new Pen(Color.White,2.5f){StartCap=LineCap.Round,EndCap=LineCap.Round};
        g.DrawLine(pen,10,5,10,8);
        g.DrawLine(pen,22,5,22,8);
        g.DrawLine(pen,8,13,24,13);
        g.DrawLine(pen,16,13,16,25);
    }
}
