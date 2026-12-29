using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;

namespace SkillCenter;

public partial class CenterWindow : Window
{
    readonly string executable, data;
    readonly CancellationTokenSource closed = new();
    OfficialServer? server;
    WebView2? browser;
    MainWindow? inventory;
    bool confirmClose;

    internal CenterWindow(string executable, string data)
    {
        InitializeComponent();
        this.executable = executable;
        this.data = data;
        Loaded += async (_, _) => await Connect();
        Closing += (_, e) => {
            if (confirmClose && server?.IsRunning == true &&
                MessageBox.Show(this, "关闭窗口会停止本次启动的 Skillshare 服务。请确认安装、收集、更新和同步均已完成。\n\n确认已完成并退出？",
                    "关闭前核对", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel)
                != MessageBoxResult.OK) { e.Cancel = true; return; }
            if (inventory == null) return;
            inventory.Close();
            if (inventory != null) e.Cancel = true;
        };
        Closed += (_, _) => { closed.Cancel(); Disconnect(); };
    }

    void Inspect_Click(object sender, RoutedEventArgs args)
    {
        if (inventory == null)
        {
            inventory = new MainWindow(InventoryScanner.Defaults(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), data,
                token => server?.ReadSyncAsync(token) ?? Task.FromException<SyncSnapshot>(new IOException()));
            inventory.Closed += (_, _) => inventory = null;
            inventory.Show();
        }
        else
        {
            if (inventory.WindowState == WindowState.Minimized) inventory.WindowState = WindowState.Normal;
            inventory.Activate();
        }
    }

    void Help_Click(object sender, RoutedEventArgs args) =>
        MessageBox.Show(this, "查看本机已装技能\n点「本机盘点与跨端对比」搜索名称。「同步影响」列出各端普通同步的预期结果，点「对比文件」可查看脚本差异。这里不会修改技能，也不会阻止官方操作。\n\n"+
        "把技能加入 Skillshare\n在「目标」中选一个客户端，再选择要收集的技能。技能库只显示已托管项。收集时可能默认全选，请先取消全选，再逐项核对，避免覆盖同名版本。\n\n"+
        "更新和分发\n来源更新时，链接到来源的入口会直接跟着变。先核对本地差异和备份，再决定是否更新或同步。收集、安装、更新或同步会写入真实文件，请先核对范围。操作完成前请勿关闭窗口。\n\n"+
        "外观与升级\n在「设置 → 外观」更换主题。退出本窗口后，可从原安装渠道独立升级 Skillshare。",
        "使用说明", MessageBoxButton.OK, MessageBoxImage.Information);

    async void Retry_Click(object sender, RoutedEventArgs args) => await Connect();

    void DropView()
    {
        Host.Children.Clear();
        browser?.Dispose();
        browser = null;
    }

    void Disconnect()
    {
        var old = server;
        server = null;
        DropView();
        old?.Dispose();
    }

    void Fail(OfficialServer source, string reason)
    {
        if (server != source || closed.IsCancellationRequested) return;
        // A renderer failure must not interrupt a server-side write. Retry just the view.
        if (source.IsRunning && browser != null) { confirmClose = true; DropView(); }
        else if (!source.IsRunning) Disconnect();
        inventory?.InvalidateSync();
        Heading.Text = "未连接到 Skillshare";
        Message.Text = reason + "\n仍可使用右上角的本机盘点与跨端对比。";
        Notice.Visibility = Retry.Visibility = Visibility.Visible;
    }

    // Only seed preferences in a new, dedicated WebView profile. Respect later choices.
    internal static string Preferences(Uri origin)
    {
        using var input = typeof(CenterWindow).Assembly.GetManifestResourceStream("PolarisTheme")!;
        using var json = JsonDocument.Parse(input);
        var theme = JsonSerializer.Serialize(json.RootElement.GetRawText());
        return $$"""
        (() => {
          if (window !== window.top || location.origin !== {{JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority))}}) return;
          const s = localStorage;
          if (!s.getItem('skillshare:locale')) s.setItem('skillshare:locale', 'zh-CN');
          if (s.getItem('skillshare-style') || s.getItem('skillshare-custom-theme')) return;
          s.setItem('skillshare-custom-theme', {{theme}});
          s.setItem('skillshare-style', 'custom');
        })();
        """;
    }

    internal static bool LocalPage(Uri origin, string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == origin.Scheme &&
        u.Host == origin.Host && u.Port == origin.Port && u.UserInfo.Length == 0;

    static void External(string? link)
    {
        if (Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0)
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
            catch (Exception) { MessageBox.Show("无法打开外部链接，请检查系统浏览器。", "技能管理中心"); }
    }

    async Task Connect()
    {
        if (closed.IsCancellationRequested || browser != null) return;
        var active = server ??= new OfficialServer(executable);
        Retry.Visibility = Visibility.Collapsed;
        Heading.Text = "正在打开 Skillshare";
        Message.Text = "首次启动可能需要下载官方界面资源。";
        try
        {
            if (!File.Exists(executable))
            {
                Fail(active, "未找到官方程序。请将 Windows 独立版安装到\n" + executable);
                return;
            }
            string profile = Path.Combine(data, "WebView");
            LocalStorage.Check(profile);
            if (!active.IsRunning)
            {
                active.Exited += () => Dispatcher.BeginInvoke(() => Fail(active, "官方服务已退出，请重新连接。"));
                await active.StartAsync(closed.Token);
            }
            if (server != active) return;
            var env = await CoreWebView2Environment.CreateAsync(null, profile);
            if (server != active) return;
            var view = browser = new WebView2();
            Host.Children.Add(view);
            await view.EnsureCoreWebView2Async(env);
            if (server != active) return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.AddWebResourceRequestedFilter(active.Origin.AbsoluteUri + "*",
                CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) => {
                if (e.Request.Method is not ("GET" or "HEAD" or "OPTIONS"))
                {
                    confirmClose = true;
                    inventory?.InvalidateSync();
                }
            };
            core.NewWindowRequested += (_, e) => {
                e.Handled = true;
                if (e.IsUserInitiated && active.IsRunning) External(e.Uri);
            };
            core.NavigationStarting += (_, e) => {
                if (active.IsRunning && LocalPage(active.Origin, e.Uri)) return;
                e.Cancel = true;
                if (e.IsUserInitiated && !e.IsRedirected && active.IsRunning) External(e.Uri);
            };
            core.NavigationCompleted += (_, e) => {
                if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Dispatcher.BeginInvoke(() => { if (browser == view) Fail(active, "官方页面加载失败，请检查本机服务。"); });
            };
            core.ProcessFailed += (_, e) => {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Dispatcher.BeginInvoke(() => { if (browser == view) Fail(active, "WebView2 已退出，请重新连接。"); });
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Preferences(active.Origin));
            if (server != active || !active.IsRunning) return;
            Notice.Visibility = Visibility.Collapsed;
            core.Navigate(new Uri(active.Origin, "sync").AbsoluteUri);
        }
        catch (Exception ex)
        {
            Fail(active, ex is InvalidOperationException or TimeoutException ? ex.Message : "请检查官方程序、用户目录和 Microsoft Edge WebView2 运行时。");
        }
    }
}
