namespace Workspace;

internal sealed partial class CodexClient():Client(10,"codex","Codex",Color.FromArgb(43,108,214))
{
    const string AppId="OpenAI.Codex_2p2nqsd0c76g0!App";
    internal override bool NativeSurface=>true;
    internal override bool Matches(string path)=>(Path.GetFileName(path).ToLowerInvariant() is "chatgpt.exe" or "codex.exe")
        && InPackage(path,AppId);
    internal override void Launch()=>LaunchPackage(AppId);
}
