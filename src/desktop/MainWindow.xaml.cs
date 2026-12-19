using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using CidDock.Core;
using Microsoft.Web.WebView2.Core;

namespace CidDock;

public partial class MainWindow : Window
{
    private static readonly string AppVersion = DownloadEngine.AppVersionString;
    private const string VirtualOrigin = "https://app.ciddock.local";
    private const string WebViewCsp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; font-src 'self'; connect-src 'none'; object-src 'none'; " +
        "base-uri 'none'; form-action 'none';";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SecretStore _store;
    private readonly AppLogger _logger;
    private readonly DownloadEngine _engine;
    private string? _webView2Version;
    private volatile bool _isClosed;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayIconHandle;
    private System.Windows.Forms.ToolStripMenuItem? _trayShowItem;
    private System.Windows.Forms.ToolStripMenuItem? _trayExitItem;
    private bool _forceExit;
    private bool _inTray;
    private bool _trayHintShown;

    private bool IsEnglish()
    {
        var lang = _store.GetSafeConfig().Language;
        if (string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(lang, "zh", StringComparison.OrdinalIgnoreCase)) return false;
        return !string.Equals(
            System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
            "zh",
            StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshTrayLanguage()
    {
        var en = IsEnglish();
        if (_trayShowItem is not null) _trayShowItem.Text = en ? "Show CidDock" : "显示主窗口";
        if (_trayExitItem is not null) _trayExitItem.Text = en ? "Exit CidDock" : "退出 CidDock";
        if (_inTray) UpdateTrayTooltip(_engine.GetActiveTaskCount());
    }

    public MainWindow() : this(new SecretStore(), null)
    {
    }

    public MainWindow(SecretStore store, AppLogger? logger)
    {
        InitializeComponent();
        _store = store;
        _logger = logger ?? new AppLogger(s => _store.Scrub(s));
        _engine = new DownloadEngine(_store, OnTaskUpdated, logger: _logger);

        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            _isClosed = true;
            DisposeTrayIcon();
            _engine.Dispose();
        };
        StateChanged += (_, _) =>
        {
            SyncWindowFrameForState();
            PushEvent("windowState", new { maximized = WindowState == WindowState.Maximized });
        };
        SyncWindowFrameForState();
        InitializeTrayIcon();

        // Scan resumable .part.json files off the UI thread so window startup never stalls.
        _ = Task.Run(() =>
        {
            try
            {
                var loaded = _engine.LoadResumableTasks();
                if (loaded > 0 && !_isClosed)
                {
                    var snapshots = _engine.GetAllTasks();
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed) return;
                        foreach (var snap in snapshots)
                            PushEvent("taskUpdate", snap);
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("Resume", $"后台扫描可续传任务失败：{ex.Message}");
            }
        });
    }

    private const string WebView2DownloadUrl = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download-section";

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string? runtimeVersion = null;
            try
            {
                runtimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
            }
            catch (WebView2RuntimeNotFoundException)
            {
                runtimeVersion = null;
            }

            if (string.IsNullOrWhiteSpace(runtimeVersion))
            {
                _logger.Error("WebView2", "未检测到 Microsoft Edge WebView2 Runtime");
                var choice = System.Windows.MessageBox.Show(
                    "未检测到 Microsoft Edge WebView2 Runtime，CidDock 界面无法加载。\n\n" +
                    "是否立即打开微软官方下载页面安装 Evergreen WebView2 Runtime？\n" +
                    WebView2DownloadUrl,
                    "CidDock — 缺少 WebView2 Runtime",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (choice == MessageBoxResult.Yes)
                {
                    OpenExternal(WebView2DownloadUrl);
                }
                Close();
                return;
            }

            _webView2Version = runtimeVersion;
            _logger.Info("WebView2", $"检测到 WebView2 Runtime 版本：{runtimeVersion}");

            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CidDock", "WebView2Cache");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await WebView.EnsureCoreWebView2Async(env);

            var core = WebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            core.AddWebResourceRequestedFilter($"{VirtualOrigin}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.WebMessageReceived += OnWebMessageReceived;

            // 安全加固：WebView 只允许停留在内置界面；任何外部导航/弹窗都改由系统浏览器打开，
            // 防止外部页面获得 chrome.webview 桥接能力（可读剪贴板、调用下载与网关接口等）。
            core.NavigationStarting += (_, args) =>
            {
                if (!IsTrustedUri(args.Uri))
                {
                    args.Cancel = true;
                    OpenExternal(args.Uri);
                }
            };
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                OpenExternal(args.Uri);
            };

            core.Navigate($"{VirtualOrigin}/index.html");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"初始化 WebView2 界面失败：{ex.Message}\n请确认系统已安装 Microsoft Edge WebView2 Runtime。",
                "CidDock", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = new Uri(e.Request.Uri);
        var path = uri.AbsolutePath.TrimStart('/');
        if (string.IsNullOrEmpty(path)) path = "index.html";

        var resourceName = "CidDock.wwwroot." + path.Replace('/', '.');
        var asm = Assembly.GetExecutingAssembly();
        var stream = asm.GetManifestResourceStream(resourceName);

        if (stream is null)
        {
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
                Stream.Null, 404, "Not Found", "Content-Type: text/plain");
            return;
        }

        var mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".json" => "application/json; charset=utf-8",
            _ => "application/octet-stream"
        };

        var headers = $"Content-Type: {mime}\r\nCache-Control: no-cache\r\nX-Content-Type-Options: nosniff";
        if (Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase))
        {
            headers += $"\r\nContent-Security-Policy: {WebViewCsp}";
        }

        e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
            stream, 200, "OK", headers);
    }

    private void SyncWindowFrameForState()
    {
        // 无边框窗口最大化时 Windows 会向外扩展约 7px 不可见边框，用 Padding 补偿避免贴边内容被裁切；
        // 正常态铺满无白边，由前端 8 向缩放感应条配合 Win32 WM_SYSCOMMAND(SC_SIZE) 驱动原生缩放。
        RootBorder.Padding = WindowState == WindowState.Maximized
            ? new Thickness(7)
            : new Thickness(0);
    }

    public void BringToFront()
    {
        _inTray = false;
        if (_trayIcon is not null) _trayIcon.Visible = false;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        var prevTopmost = Topmost;
        Topmost = true;
        Topmost = prevTopmost;
        Focus();
    }

    private void InitializeTrayIcon()
    {
        try
        {
            try
            {
                var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
                if (res?.Stream is not null)
                {
                    using var stream = res.Stream;
                    _trayIconHandle = new System.Drawing.Icon(stream);
                }
            }
            catch { }

            var menu = new System.Windows.Forms.ContextMenuStrip();
            _trayShowItem = new System.Windows.Forms.ToolStripMenuItem(IsEnglish() ? "Show CidDock" : "显示主窗口");
            _trayShowItem.Click += (_, _) => _ = Dispatcher.BeginInvoke(BringToFront);
            _trayExitItem = new System.Windows.Forms.ToolStripMenuItem(IsEnglish() ? "Exit CidDock" : "退出 CidDock");
            _trayExitItem.Click += (_, _) => _ = Dispatcher.BeginInvoke(ConfirmAndExitFromTray);
            menu.Items.Add(_trayShowItem);
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add(_trayExitItem);

            _trayIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon = _trayIconHandle ?? System.Drawing.SystemIcons.Application,
                Text = "CidDock",
                Visible = false,
                ContextMenuStrip = menu
            };
            _trayIcon.DoubleClick += (_, _) => _ = Dispatcher.BeginInvoke(BringToFront);
            _trayIcon.MouseClick += (_, args) =>
            {
                if (args.Button == System.Windows.Forms.MouseButtons.Left)
                    _ = Dispatcher.BeginInvoke(BringToFront);
            };
            _trayIcon.BalloonTipClicked += (_, _) => _ = Dispatcher.BeginInvoke(BringToFront);
        }
        catch (Exception ex)
        {
            _logger.Warn("Tray", $"初始化系统托盘图标失败：{ex.Message}");
        }
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon is not null)
        {
            try
            {
                _trayIcon.Visible = false;
                _trayIcon.ContextMenuStrip?.Dispose();
                _trayIcon.Dispose();
            }
            catch { }
            _trayIcon = null;
        }
        if (_trayIconHandle is not null)
        {
            try { _trayIconHandle.Dispose(); } catch { }
            _trayIconHandle = null;
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_forceExit) return;

        var active = _engine.GetActiveTaskCount();
        if (active > 0 && _trayIcon is not null)
        {
            e.Cancel = true;
            _inTray = true;
            Hide();
            UpdateTrayTooltip(active);
            _trayIcon.Visible = true;
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                try
                {
                    var en = IsEnglish();
                    _trayIcon.ShowBalloonTip(
                        3000,
                        en ? "CidDock is downloading in the background" : "CidDock 已转入后台下载",
                        en
                            ? $"{active} active download(s). Click the tray icon anytime to restore the window."
                            : $"当前有 {active} 个任务正在下载，点击右下角托盘图标可随时恢复窗口。",
                        System.Windows.Forms.ToolTipIcon.Info);
                }
                catch { }
            }
            _logger.Info("Tray", $"检测到 {active} 个活动下载任务，窗口已最小化至系统托盘");
        }
    }

    private void ConfirmAndExitFromTray()
    {
        var active = _engine.GetActiveTaskCount();
        if (active > 0)
        {
            var en = IsEnglish();
            var choice = System.Windows.MessageBox.Show(
                en
                    ? $"{active} download(s) are still running in the background.\n\nAre you sure you want to exit CidDock? (Partial .part progress is saved automatically and can be resumed later.)"
                    : $"当前仍有 {active} 个任务正在后台下载。\n\n确定要退出 CidDock 吗？（已下载的断点数据会自动保留，下次启动可继续）",
                en ? "CidDock — Confirm Exit" : "CidDock — 退出确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (choice != MessageBoxResult.Yes)
                return;
        }
        _forceExit = true;
        Close();
    }

    private void UpdateTrayTooltip(int activeCount)
    {
        if (_trayIcon is null) return;
        var en = IsEnglish();
        // WinForms NotifyIcon.Text 限制最大 63 字符
        var tip = activeCount > 0
            ? (en ? $"CidDock — Downloading ({activeCount} active)" : $"CidDock — 后台下载中（{activeCount} 个任务）")
            : (en ? "CidDock — All downloads completed" : "CidDock — 全部下载已完成");
        try { _trayIcon.Text = tip; } catch { }
    }

    private static bool IsTrustedUri(string? uri) =>
        !string.IsNullOrEmpty(uri) &&
        uri.StartsWith(VirtualOrigin + "/", StringComparison.OrdinalIgnoreCase);

    private static void OpenExternal(string? uri)
    {
        if (string.IsNullOrEmpty(uri)) return;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return;
        if (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp) return;
        try { Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true }); } catch { }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // 只处理来自内置界面的消息
        if (!IsTrustedUri(e.Source)) return;

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var requestId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var action = root.GetProperty("action").GetString() ?? "";
            var payload = root.TryGetProperty("payload", out var pEl) ? pEl : default;

            object? result = action switch
            {
                "init" => new
                {
                    config = _store.GetSafeConfig(),
                    tasks = _engine.GetAllTasks(),
                    maximized = WindowState == WindowState.Maximized,
                    version = AppVersion
                },
                "window.drag" => HandleDrag(),
                "window.resize" => HandleResize(GetStr(payload, "edge")),
                "window.minimize" => HandleMinimize(),
                "window.toggleMaximize" => HandleToggleMaximize(),
                "window.close" => HandleClose(),
                "clipboard.read" => new { text = ReadClipboardText() },
                "cid.parse" => new
                {
                    items = CidParser.ParseMany(GetStr(payload, "text"))
                },
                "download.enqueue" => await HandleEnqueueAsync(payload),
                "download.resume" => HandleResume(GetStr(payload, "taskId")),
                "download.pause" => new { ok = _engine.Pause(GetStr(payload, "taskId")) },
                "download.cancel" => new { ok = _engine.Cancel(GetStr(payload, "taskId")) },
                "download.remove" => new { ok = _engine.Remove(GetStr(payload, "taskId")) },
                "file.reveal" => HandleReveal(GetStr(payload, "path")),
                "dir.pick" => HandlePickDir(),
                "diagnostics.export" => HandleExportDiagnostics(),
                "gateway.save" => HandleSaveGateway(payload),
                "gateway.setActive" => new { config = _store.SetActiveGateway(GetStr(payload, "id")) },
                "gateway.delete" => new { config = _store.DeleteGateway(GetStr(payload, "id")) },
                "gateway.test" => await HandleTestGatewayAsync(payload),
                "gateway.benchmarkPublic" => await _engine.BenchmarkPublicGatewaysAsync(autoSelectFastest: true),
                "prefs.update" => HandleUpdatePrefs(payload),
                "history.clear" => new { config = _store.ClearHistory() },
                // 未知 action 必须让前端 reject，而不是返回 ok=true + { error } 被静默忽略。
                _ => throw new InvalidOperationException($"Unknown action: {action}")
            };

            if (!string.IsNullOrEmpty(requestId))
                PostRaw(new { replyTo = requestId, ok = true, data = result });
        }
        catch (Exception ex)
        {
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var reqId = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (!string.IsNullOrEmpty(reqId))
                {
                    var code = ex is DownloadEngine.EngineErrorException ee ? ee.Code : null;
                    PostRaw(new { replyTo = reqId, ok = false, error = _store.Scrub(ex.Message), errorCode = code });
                }
            }
            catch { }
        }
    }

    private const int WmSysCommand = 0x0112;
    private const int ScSize = 0xF000;
    private const int ScMoveCaption = 0xF012; // SC_MOVE (0xF010) | HTCAPTION (0x0002)

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private object HandleDrag()
    {
        // 延迟到当前 WebMessage 回复完成后再触发模态拖动循环，既不阻塞 RPC，又能 100% 移交 DWM 原生拖动与分屏。
        _ = Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    ReleaseCapture();
                    SendMessage(hwnd, WmSysCommand, (IntPtr)ScMoveCaption, IntPtr.Zero);
                }
            }
            catch { }
        });
        return new { ok = true };
    }

    private object HandleResize(string edge)
    {
        if (WindowState == WindowState.Maximized)
            return new { ok = false };

        var code = edge switch
        {
            "w" => 1,   // WMSZ_LEFT
            "e" => 2,   // WMSZ_RIGHT
            "n" => 3,   // WMSZ_TOP
            "nw" => 4,  // WMSZ_TOPLEFT
            "ne" => 5,  // WMSZ_TOPRIGHT
            "s" => 6,   // WMSZ_BOTTOM
            "sw" => 7,  // WMSZ_BOTTOMLEFT
            "se" => 8,  // WMSZ_BOTTOMRIGHT
            _ => 0
        };
        if (code == 0) return new { ok = false };

        _ = Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    ReleaseCapture();
                    SendMessage(hwnd, WmSysCommand, (IntPtr)(ScSize + code), IntPtr.Zero);
                }
            }
            catch { }
        });
        return new { ok = true };
    }

    private object HandleMinimize()
    {
        WindowState = WindowState.Minimized;
        return new { ok = true };
    }

    private object HandleToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        return new { maximized = WindowState == WindowState.Maximized };
    }

    private object HandleClose()
    {
        Close();
        return new { ok = true };
    }

    private static string ReadClipboardText()
    {
        try
        {
            return System.Windows.Clipboard.ContainsText()
                ? System.Windows.Clipboard.GetText()
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private async Task<object> HandleEnqueueAsync(JsonElement payload)
    {
        var text = GetStr(payload, "text");
        var customName = GetStr(payload, "fileName");
        var items = CidParser.ParseMany(text);
        if (items.Count == 0)
            throw new DownloadEngine.EngineErrorException(
                "ERR_NO_VALID_CID",
                "未检测到有效的 IPFS CID（支持 Qm... / bafy... / /ipfs/... / ipfs://）");

        var singleNameOverride = items.Count == 1 && !string.IsNullOrWhiteSpace(customName) ? customName : null;

        // 单条与批量粘贴均自动探测 UnixFS 目录 CID（最多探测前 20 条，共享 30 秒总超时预算）
        const int maxBatchDirProbes = 20;
        var created = new List<DownloadTaskSnapshot>();
        var dirCount = 0;
        var dirFilesTotal = 0;
        long dirBytesTotal = 0;
        var anyTruncated = false;
        string? lastDirRoot = null;

        using var batchCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var itemName = i == 0 ? singleNameOverride : null;
            var expandedDir = false;

            if (i < maxBatchDirProbes && !batchCts.IsCancellationRequested)
            {
                try
                {
                    var listing = await _engine.TryGetDirectoryListingAsync(item, itemName, batchCts.Token);
                    if (listing is not null && listing.Files.Count > 0)
                    {
                        var expanded = _engine.EnqueueDirectory(item, listing, itemName);
                        created.AddRange(expanded);
                        dirCount++;
                        dirFilesTotal += listing.FileCount;
                        dirBytesTotal += listing.TotalBytes;
                        anyTruncated |= listing.Truncated;
                        lastDirRoot = listing.RootName;
                        expandedDir = true;
                    }
                }
                catch (OperationCanceledException)
                {
                    // 探测超时则按普通文件入队，避免粘贴后长时间无响应
                }
            }

            if (!expandedDir)
            {
                created.Add(_engine.Enqueue(item, itemName));
            }
        }

        if (dirCount > 0)
        {
            return new
            {
                tasks = created,
                directory = new
                {
                    dirCount,
                    fileCount = dirFilesTotal,
                    totalBytes = dirBytesTotal,
                    rootName = lastDirRoot ?? "",
                    truncated = anyTruncated
                }
            };
        }

        return new { tasks = created };
    }

    private object HandleResume(string taskId)
    {
        var snap = _engine.Resume(taskId)
                   ?? throw new DownloadEngine.EngineErrorException("ERR_RESUME_NOT_FOUND", "未找到可续传的任务");
        return new { task = snap };
    }

    private object HandleExportDiagnostics()
    {
        using var dialog = new System.Windows.Forms.SaveFileDialog
        {
            Title = "导出 CidDock 脱敏诊断包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = $"CidDock-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            InitialDirectory = _store.GetSafeConfig().DownloadDir
        };

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
            return new { exported = false };

        var path = _logger.ExportDiagnosticsZip(dialog.FileName, _store, AppVersion, _webView2Version);
        return new { exported = true, path };
    }

    private object HandleReveal(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new { ok = false };
        // Reject embedded quotes or control chars to prevent explorer.exe argument injection.
        if (path.Contains('"') || path.Any(c => c < 0x20 || c == 0x7f))
            return new { ok = false };
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
                return new { ok = true };
            }
            var dir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                return new { ok = true };
            }
        }
        catch { }
        return new { ok = false };
    }

    private object HandlePickDir()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择 CidDock 默认下载目录",
            SelectedPath = _store.GetSafeConfig().DownloadDir,
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            var cfg = _store.UpdatePreferences(dialog.SelectedPath, null, null);
            return new { selected = true, config = cfg };
        }
        return new { selected = false };
    }

    private object HandleSaveGateway(JsonElement payload)
    {
        var req = JsonSerializer.Deserialize<SaveGatewayRequest>(payload.GetRawText(), JsonOptions)
                  ?? throw new InvalidOperationException("参数无效");
        return new { config = _store.SaveGateway(req) };
    }

    private Task<GatewayTestResult> HandleTestGatewayAsync(JsonElement payload)
    {
        var req = payload.ValueKind == JsonValueKind.Object
            ? JsonSerializer.Deserialize<TestGatewayRequest>(payload.GetRawText(), JsonOptions)
            : null;
        return _engine.TestGatewayAsync(req);
    }

    private object HandleUpdatePrefs(JsonElement payload)
    {
        string? dir = payload.TryGetProperty("downloadDir", out var d) ? d.GetString() : null;
        int? workers = payload.TryGetProperty("parallelWorkers", out var w) && w.ValueKind == JsonValueKind.Number
            ? w.GetInt32()
            : null;
        long? maxSpeed = payload.TryGetProperty("maxSpeedBytesPerSec", out var m) && m.ValueKind == JsonValueKind.Number
            ? m.GetInt64()
            : null;
        string? theme = payload.TryGetProperty("theme", out var t) ? t.GetString() : null;
        string? language = payload.TryGetProperty("language", out var l) ? l.GetString() : null;
        var cfg = _store.UpdatePreferences(dir, workers, theme, maxSpeed, language);
        if (!string.IsNullOrEmpty(language))
            RefreshTrayLanguage();
        return new { config = cfg };
    }

    private void OnTaskUpdated(DownloadTaskSnapshot snapshot)
    {
        if (_isClosed) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            PushEvent("taskUpdate", snapshot);
            if (snapshot.Status == DownloadTaskStatus.Completed)
            {
                PushEvent("configUpdate", _store.GetSafeConfig());
            }

            if (_inTray && _trayIcon is not null)
            {
                var active = _engine.GetActiveTaskCount();
                UpdateTrayTooltip(active);
                if (active == 0 && snapshot.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed)
                {
                    try
                    {
                        var en = IsEnglish();
                        _trayIcon.ShowBalloonTip(
                            3500,
                            snapshot.Status == DownloadTaskStatus.Completed
                                ? (en ? "CidDock downloads completed" : "CidDock 后台下载完成")
                                : (en ? "CidDock background queue finished" : "CidDock 后台下载已结束"),
                            en
                                ? "All queued downloads have finished. Click the tray icon to open CidDock."
                                : "所有队列任务已处理完毕，点击托盘图标可恢复主窗口查看。",
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                    catch { }
                }
            }
        });
    }

    private void PushEvent(string eventName, object data)
    {
        PostRaw(new { @event = eventName, data });
    }

    private void PostRaw(object payload)
    {
        try
        {
            if (WebView.CoreWebView2 is null) return;
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            WebView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch { }
    }

    private static string GetStr(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object) return string.Empty;
        return el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? string.Empty)
            : string.Empty;
    }
}
