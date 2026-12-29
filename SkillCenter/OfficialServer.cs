using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace SkillCenter;

internal sealed class OfficialServer(string executable) : IDisposable
{
    const string Busy = "本机端口 19427 已被占用，请关闭占用该端口的程序后重试。";
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    Process? child;
    bool started, ready, disposed;

    public Uri Origin { get; } = new("http://127.0.0.1:19427/");
    public event Action? Exited;

    public bool IsRunning
    {
        get { lock (gate) return ready && child is { HasExited: false }; }
    }

    public Task StartAsync(CancellationToken token)
    {
        lock (gate)
        {
            if (started || disposed)
                throw new InvalidOperationException("请重新打开技能管理中心。");
            started = true;
        }
        return Task.Run(() => StartCoreAsync(token));
    }

    async Task StartCoreAsync(CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        budget.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = budget.Token;
        string failure = "请选择本机官方 skillshare.exe 的绝对路径，不能使用链接、脚本或附加参数。";
        try
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
                !char.IsAsciiLetter(executable[0]) || executable[1] != ':' || executable.AsSpan(2).Contains(':') ||
                executable.Any(char.IsControl) ||
                !Path.GetFileName(executable).Equals("skillshare.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();

            var path = Path.GetFullPath(executable);
            LocalStorage.Check(Path.GetDirectoryName(path)!);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();

            failure = "无法核实本机端口归属，请检查系统网络状态后重试。";
            // Windows can briefly retain the previous listener after process exit.
            for (int retry = 0; ListenerPid() != 0; retry++)
            {
                if (retry >= 4) throw new InvalidOperationException(Busy);
                await Task.Delay(100, ct);
            }
            failure = "无法启动 Skillshare，请检查程序是否完整、可运行。";
            var info = new ProcessStartInfo(path)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(path)!,
                ArgumentList = { "ui", "--no-open", "--host", "127.0.0.1", "--port", "19427", "-g" }
            };
            // Only the child uses the fixed root and default same-origin policy.
            info.Environment.Remove("SKILLSHARE_UI_BASE_PATH");
            info.Environment.Remove("SKILLSHARE_UI_TRUSTED_ORIGINS");
            Process process;
            lock (gate)
            {
                ct.ThrowIfCancellationRequested();
                child = process = Process.Start(info) ?? throw new IOException();
                process.Exited += OnExit;
                process.EnableRaisingEvents = true;
            }

            failure = "Skillshare 未能启动，请检查全局配置是否已初始化，以及界面资源能否下载。";
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (process.HasExited) throw new IOException();
                int pid = ListenerPid();
                if (pid != 0 && pid != process.Id) throw new InvalidOperationException(Busy);
                if (pid == process.Id)
                {
                    using var response = await http.GetAsync(new Uri(Origin, "api/health"),
                        HttpCompletionOption.ResponseHeadersRead, ct);
                    if (response.StatusCode != HttpStatusCode.OK || ListenerPid() != process.Id)
                        throw new IOException();
                    lock (gate)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (process.HasExited) throw new IOException();
                        ready = true;
                    }
                    return;
                }
                await Task.Delay(100, ct);
            }
        }
        catch (Exception ex)
        {
            bool cancelled = token.IsCancellationRequested || stop.IsCancellationRequested;
            bool timedOut = ct.IsCancellationRequested;
            Dispose();
            if (cancelled) throw new OperationCanceledException(token);
            if (timedOut) throw new TimeoutException("启动超时，请检查网络和界面资源后重试。");
            if (ex is InvalidOperationException { Message: Busy }) throw;
            throw new InvalidOperationException(failure);
        }
    }

    internal async Task<SyncSnapshot> ReadSyncAsync(CancellationToken token)
    {
        var (overview, targets, diff, _, _) = await ReadStateAsync(false, token).ConfigureAwait(false);
        return SyncSnapshot.Parse(overview, targets, diff);
    }

    internal async Task<CatalogData> ReadCatalogAsync(List<Root> defaults, CancellationToken token, string? providerHome = null)
    {
        var (overview, targets, diff, resources, bundles) = await ReadStateAsync(true, token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var roots = Catalog.Roots(overview, targets, defaults);
            var inventory = InventoryScanner.Scan(roots, token);
            var providers = providerHome == null ? null : ProviderScan.Find(providerHome, token);
            return Catalog.Build(overview, targets, diff, resources, inventory, roots, providers, bundles);
        }, token).ConfigureAwait(false);
    }

    async Task<(string, string, string, string, string?)> ReadStateAsync(bool includeLibrary, CancellationToken token)
    {
        int pid;
        lock (gate)
        {
            if (!IsRunning) throw new IOException();
            pid = child!.Id;
        }
        // Only query the service started by this window, with the same checks as startup.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = Origin, MaxResponseContentBufferSize = 8 * 1024 * 1024 };
        async Task<string> Read(string path)
        {
            if (!IsRunning || ListenerPid() != pid) throw new IOException();
            var json = await http.GetStringAsync(path, limit.Token).ConfigureAwait(false);
            if (!IsRunning || ListenerPid() != pid) throw new IOException();
            return json;
        }
        var overview = await Read("api/overview").ConfigureAwait(false);
        var targets = await Read("api/targets?scope=all").ConfigureAwait(false);
        var diff = await Read("api/diff").ConfigureAwait(false);
        var resources = includeLibrary ? await Read("api/resources?kind=skill").ConfigureAwait(false) : "";
        string? bundles = null;
        if (includeLibrary && resources.Contains("\"bundle\"", StringComparison.Ordinal))
        {
            bundles = await OptionalBundles(() => Read("api/bundles"), token, stop.Token).ConfigureAwait(false);
            if (!IsRunning || ListenerPid() != pid) throw new IOException();
        }
        return (overview, targets, diff, resources, bundles);
    }

    // A package remains read-only even when its optional version request times out.
    internal static async Task<string?> OptionalBundles(Func<Task<string>> read,
        CancellationToken request, CancellationToken shutdown)
    {
        try { return await read().ConfigureAwait(false); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            request.ThrowIfCancellationRequested();
            shutdown.ThrowIfCancellationRequested();
            return null;
        }
    }

    void OnExit(object? sender, EventArgs e)
    {
        lock (gate)
        {
            if (!ready || disposed) return;
            ready = false;
        }
        Exited?.Invoke();
    }

    public void Dispose()
    {
        Process? process;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            ready = false;
            stop.Cancel();
            process = child;
            child = null;
        }
        if (process == null) return;
        process.Exited -= OnExit;
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }

    // AF_INET, TCP_TABLE_OWNER_PID_LISTENER. Rows contain six DWORDs after the count.
    [DllImport("iphlpapi.dll")]
    static extern int GetExtendedTcpTable([Out] int[] table, ref int size, bool sorted,
        int family, int tableClass, int reserved);

    static int ListenerPid()
    {
        int size = 4096;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var table = new int[size / sizeof(int)];
            int status = GetExtendedTcpTable(table, ref size, false, 2, 3, 0);
            if (status == 122) continue; // ERROR_INSUFFICIENT_BUFFER
            if (status != 0) break;
            int owner = 0;
            for (int i = 1; i < 1 + table[0] * 6; i += 6)
            {
                if (table[i + 1] is not (0 or 0x0100007f) ||
                    (ushort)table[i + 2] != (ushort)IPAddress.HostToNetworkOrder((short)19427)) continue;
                if (table[i + 1] == 0 || owner != 0 || table[i + 5] <= 0) return -1;
                owner = table[i + 5];
            }
            return owner;
        }
        throw new IOException();
    }
}
