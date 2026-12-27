using System.Drawing.Drawing2D;

namespace Workspace;

internal sealed partial class CodexClient
{
    // Codex's own in-app mark. The Windows package launcher can use ChatGPT branding.
    static readonly Lazy<Bitmap> logo=new(()=>{
        using var stream=typeof(CodexClient).Assembly.GetManifestResourceStream("CodexLogo")!;
        using var image=new Bitmap(stream);
        return new Bitmap(image);
    });

    internal override void DrawIcon(Graphics g){
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        g.DrawImage(logo.Value,new Rectangle(0,0,32,32));
    }
}
