using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using CidDock.Core;

namespace CidDock;

public partial class App : System.Windows.Application
{
    private const string PrimaryMutexName = @"Global\CidDock";
    private const string FallbackMutexName = @"Local\CidDock";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private CancellationTokenSource? _pipeCts;
    private SecretStore? _store;
    private AppLogger? _logger;

    private static string ActivationPipeName
    {
        get
        {
            var identity = $"{Environment.UserDomainName}\\{Environment.UserName}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant())))[..12];
            return $"CidDock.Activate.{hash}";
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!TryAcquireSingleInstanceMutex())
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        _store = new SecretStore();
        _logger = new AppLogger(s => _store.Scrub(s));
        RegisterGlobalExceptionHandlers();
        _logger.Info("App", "CidDock 启动成功（单实例锁已获取）");

        base.OnStartup(e);

        var mainWindow = new MainWindow(_store, _logger);
        MainWindow = mainWindow;
        mainWindow.Show();

        StartActivationListener();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.Info("App", "CidDock 正常退出");

        try
        {
            _pipeCts?.Cancel();
            _pipeCts?.Dispose();
        }
        catch { }

        if (_singleInstanceMutex is not null)
        {
            if (_ownsMutex)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.Error("Crash", "UI 线程未处理异常", e.Exception);
        var msg = _store?.Scrub(e.Exception.Message) ?? e.Exception.Message;
        try
        {
            System.Windows.MessageBox.Show(
                $"CidDock 遇到未预期错误：{msg}\n详细脱敏日志已写入 %LocalAppData%\\CidDock\\logs\\",
                "CidDock 异常提示",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch { }
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            _logger?.Error("Crash", $"AppDomain 未处理异常 (IsTerminating={e.IsTerminating})", ex);
        }
        else
        {
            _logger?.Error("Crash", $"AppDomain 未处理非托管异常 (IsTerminating={e.IsTerminating}): {e.ExceptionObject}");
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _logger?.Error("Crash", "后台任务未观察异常", e.Exception);
        e.SetObserved();
    }

    private bool TryAcquireSingleInstanceMutex()
    {
        try
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, PrimaryMutexName, out var createdNew);
            _ownsMutex = createdNew;
            return createdNew;
        }
        catch (UnauthorizedAccessException)
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, FallbackMutexName, out var createdNew);
            _ownsMutex = createdNew;
            return createdNew;
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                ActivationPipeName,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly);
            client.Connect(500);
            var payload = Encoding.UTF8.GetBytes("ACTIVATE\n");
            client.Write(payload, 0, payload.Length);
            client.Flush();
        }
        catch
        {
            // Existing instance may still be initializing or shutting down; exit cleanly either way.
        }
    }

    private void StartActivationListener()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        ActivationPipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(ct);

                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var cmd = await reader.ReadLineAsync();
                    if (string.Equals(cmd, "ACTIVATE", StringComparison.Ordinal))
                    {
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (MainWindow is MainWindow mw)
                                mw.BringToFront();
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(300, ct); } catch { break; }
                }
            }
        }, ct);
    }
}
