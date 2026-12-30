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

    internal CenterWindow(string executable, string data, List<Root>? roots = null)
    {
        InitializeComponent();
        this.executable = executable;
        this.data = data;
        providerHome = roots == null ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : null;
        this.roots = roots ?? InventoryScanner.Defaults(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        decisions = new Decisions(data);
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
            inventory = new MainWindow(roots, data,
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
        MessageBox.Show(this, "查看本机已装技能\n点击「详细诊断」并搜索名称。「同步影响」列出各端普通同步的预期结果，点「对比文件」可查看脚本差异。这里不会修改技能，也不会阻止官方操作。\n\n"+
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
        DropLibrary();
        old?.Dispose();
    }

    void Fail(OfficialServer source, string reason)
    {
        if (server != source || closed.IsCancellationRequested) return;
        // A renderer failure must not interrupt a server-side write. Retry just the view.
        if (source.IsRunning && browser != null && advanced) { confirmClose = true; DropView(); }
        else if (!source.IsRunning) Disconnect();
        inventory?.InvalidateSync();
        CancelScan();
        Host.Visibility = LibraryHost.Visibility = Visibility.Collapsed;
        OfficialBar.Visibility = Visibility.Visible;
        ContextHint.Text = "Skillshare";
        Heading.Text = "未连接到 Skillshare";
        Message.Text = reason + "\n仍可使用右上角的详细诊断。";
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

    readonly List<Root> roots;
    readonly string? providerHome;
    readonly Decisions decisions;
    WebView2? library;
    CatalogData? model;
    bool connecting, startingOfficial, verifyAfterWrite;
    CancellationTokenSource? scanning;
    bool advanced => Host.Visibility == Visibility.Visible;

    async Task Connect()
    {
        if (closed.IsCancellationRequested || connecting) return;
        connecting = true;
        var active = server ??= new OfficialServer(executable);
        Retry.Visibility = Visibility.Collapsed;
        Heading.Text = "正在打开技能管理中心";
        Message.Text = "正在连接本机 Skillshare，首次启动可能需要下载官方界面资源。";
        try
        {
            if (!File.Exists(executable))
            {
                Fail(active, "未找到官方程序。请将 Windows 独立版安装到\n" + executable);
                return;
            }
            if (!active.IsRunning)
            {
                active.Exited += () => Dispatcher.BeginInvoke(() => Fail(active, "官方服务已退出，请重新连接。"));
                await active.StartAsync(closed.Token);
            }
            if (server != active) return;
            if (library == null)
            {
                try { await CreateLibrary(active); }
                catch
                {
                    if (server != active) return;
                    DropLibrary();
                    await ShowOfficial("/", "技能库加载失败，仍可使用官方页面。");
                    return;
                }
            }
            if (server == active) await ReturnToLibrary();
        }
        catch (Exception ex)
        {
            Fail(active, ex is InvalidOperationException or TimeoutException ? ex.Message : "请检查官方程序、用户目录和 Microsoft Edge WebView2 运行时。");
        }
        finally { connecting = false; }
    }

    async Task CreateLibrary(OfficialServer active)
    {
        var path = Path.Combine(data, "LibraryView");
        LocalStorage.Check(path);
        var env = await CoreWebView2Environment.CreateAsync(null, path);
        if (server != active) return;
        var view = library = new WebView2();
        LibraryHost.Children.Add(view);
        await view.EnsureCoreWebView2Async(env);
        if (library != view) return;
        var core = view.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // NavigateToString reports the embedded document as a data URI on some runtimes.
        var page = Library.Page();
        string embedded = "data:text/html;charset=utf-8;base64," +
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(page));
        bool OwnDocument(string url) => url == "about:blank" || url == embedded;
        core.NavigationStarting += (_, e) => e.Cancel = ready.Task.IsCompleted || !OwnDocument(e.Uri);
        core.NavigationCompleted += (_, e) => ready.TrySetResult(e.IsSuccess);
        core.ProcessFailed += (_, e) => {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                Dispatcher.BeginInvoke(() => {
                    if (library != view) return;
                    DropLibrary();
                    if (!advanced) Fail(active, "技能库页面已退出，请重新加载。");
                });
        };
        core.WebMessageReceived += async (_, e) => {
            if (library != view || advanced || !OwnDocument(e.Source) || closed.IsCancellationRequested) return;
            try
            {
                using var msg = JsonDocument.Parse(e.WebMessageAsJson);
                var command = msg.RootElement;
                if (command.ValueKind != JsonValueKind.Object || !command.TryGetProperty("action", out var action) ||
                    action.ValueKind != JsonValueKind.String) return;
                string id = command.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()! : "";
                string? rowId = command.TryGetProperty("row", out var row) && row.ValueKind == JsonValueKind.String
                    ? row.GetString() : null;
                await Handle(action.GetString()!, id, rowId);
            }
            catch (JsonException) { }
            catch (Exception) { Fail(active, "操作未完成，请重新打开技能库。"); }
        };
        core.NavigateToString(page);
        if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), closed.Token) ||
            await view.ExecuteScriptAsync("typeof window.receive === 'function'") != "true")
            throw new InvalidDataException();
    }

    async Task Handle(string action, string id, string? rowId)
    {
        if (action == "diagnostics") { Inspect_Click(Inspect, new RoutedEventArgs()); return; }
        if (action == "confirmed" && verifyAfterWrite)
        {
            verifyAfterWrite = false;
            await Refresh();
            return;
        }
        if (action == "refresh") { await Refresh(); return; }
        if (action == "self-version")
        {
            var row = model?.Rows.Find(r => r.Managed && r.Id == id && r.CanSelfVersion);
            if (row != null && MessageBox.Show(this,
                $"将 {row.Name} 的版本 {row.Version} 写进中央 SKILL.md？以后刷新时，内容变化会自动升补丁号。链接入口将一起生效。请确认该技能由你维护。",
                "设为自维护", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await Refresh(row);
            return;
        }
        if (action is "ignore" or "independent" or "restore")
        {
            if (model == null) return;
            try { model = decisions.Decide(model, action, id); }
            catch (Exception)
            {
                MessageBox.Show(this, "本机处理记录未能保存，请检查数据目录或刷新后重试。技能文件没有修改。",
                    "处理记录", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            await Send("ready");
            return;
        }
        var route = Library.Route(action, id, model);
        if (route == null) return;
        var hint = action switch
        {
            "target" => Library.TargetHint(model!, id, rowId),
            "sync" => "请核对整批变更，页面筛选不限制执行范围。注意备份独立副本。",
            "updates" or "skill" => "更新前请核对来源与本地修改。链接到中央版本的入口可能立即生效。",
            _ => "Skillshare  ·  高级管理"
        };
        await ShowOfficial(route, hint);
    }

    async Task Send(string state, string message = "")
    {
        if (library?.CoreWebView2 == null || advanced || closed.IsCancellationRequested) return;
        var payload = JsonSerializer.Serialize(new { state, message, data = model }, JsonSerializerOptions.Web);
        await library.ExecuteScriptAsync($"window.receive({payload})");
    }

    async Task Refresh(CatalogRow? claim = null)
    {
        var active = server;
        if (active == null || !active.IsRunning || advanced || closed.IsCancellationRequested) return;
        if (verifyAfterWrite)
        {
            await Send("pending");
            return;
        }
        scanning?.Cancel();
        using var request = scanning = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        request.CancelAfter(TimeSpan.FromSeconds(45));
        model = null;
        try
        {
            await Send("loading", "正在核对中央技能库与各端文件…");
            var snapshot = await active.ReadCatalogAsync(roots, request.Token, providerHome);
            if (server != active || scanning != request || advanced) return;
            var versions = new VersionBook(data);
            snapshot = versions.Apply(snapshot, out var written, claim);
            if (written)
            {
                var reread = await active.ReadCatalogAsync(roots, request.Token, providerHome);
                if (server != active || scanning != request || advanced) return;
                var verified = versions.Apply(reread, out _);
                snapshot = verified with
                {
                    Warnings = verified.Warnings.Union(snapshot.Warnings).ToList()
                };
            }
            var display = await Task.Run(() => new SkillDisplay(data).Apply(snapshot, providerHome), request.Token);
            if (server != active || scanning != request || advanced) return;
            model = decisions.Apply(display);
            await Send("ready");
        }
        catch (Exception)
        {
            if (server != active || scanning != request || advanced) return;
            model = null;
            await Send("error", "本次未能核实技能库。请刷新重试，或在高级管理中检查 Skillshare 的配置与版本。");
        }
        finally { if (scanning == request) scanning = null; }
    }

    void CancelScan()
    {
        scanning?.Cancel();
        scanning = null;
        model = null;
    }

    void DropLibrary()
    {
        CancelScan();
        LibraryHost.Children.Clear();
        library?.Dispose();
        library = null;
    }

    async Task ReturnToLibrary()
    {
        Host.Visibility = OfficialBar.Visibility = Notice.Visibility = Visibility.Collapsed;
        LibraryHost.Visibility = Visibility.Visible;
        library?.Focus();
        await Refresh();
    }

    async void Back_Click(object sender, RoutedEventArgs e)
    {
        if (startingOfficial) return;
        if (library == null || server?.IsRunning != true) { await Connect(); return; }
        try { await ReturnToLibrary(); }
        catch { if (server != null) Fail(server, "请重新打开技能库。"); }
    }

    async Task ShowOfficial(string route, string hint)
    {
        var active = server;
        if (startingOfficial || active?.IsRunning != true || closed.IsCancellationRequested) return;
        CancelScan();
        LibraryHost.Visibility = Visibility.Collapsed;
        Host.Visibility = OfficialBar.Visibility = Visibility.Visible;
        ContextHint.Text = hint;
        Notice.Visibility = Visibility.Collapsed;
        if (browser?.CoreWebView2 != null)
        {
            if (route != "/") browser.CoreWebView2.Navigate(new Uri(active.Origin, route).AbsoluteUri);
            browser.Focus();
            return;
        }
        startingOfficial = true;
        try
        {
            string profile = Path.Combine(data, "WebView");
            LocalStorage.Check(profile);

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
                if (browser == view && e.Request.Method is not ("GET" or "HEAD" or "OPTIONS"))
                {
                    confirmClose = verifyAfterWrite = true;
                    inventory?.InvalidateSync();
                    if (!advanced) InvalidateLibrary(active);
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
                    Dispatcher.BeginInvoke(() => { if (browser == view && advanced) Fail(active, "官方页面加载失败，请检查本机服务。"); });
            };
            core.ProcessFailed += (_, e) => {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Dispatcher.BeginInvoke(() => {
                        if (browser != view) return;
                        if (advanced) Fail(active, "WebView2 已退出，请重新连接。");
                        else DropView();
                    });
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Preferences(active.Origin));
            if (server != active || !active.IsRunning) return;
            Notice.Visibility = Visibility.Collapsed;
            core.Navigate(new Uri(active.Origin, route).AbsoluteUri);
        }
        catch (Exception ex)
        {
            Fail(active, ex is InvalidOperationException or TimeoutException ? ex.Message : "请检查官方程序、用户目录和 Microsoft Edge WebView2 运行时。");
        }
        finally { startingOfficial = false; }
    }

    async void InvalidateLibrary(OfficialServer active)
    {
        CancelScan();
        try { await Send("pending"); }
        catch { Fail(active, "请重新连接技能库。"); }
    }
}
