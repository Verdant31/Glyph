using System.Threading;
using System.Windows;
// WinForms (NotifyIcon) e WPF coexistem no projeto -> 'Application' fica ambiguo.
// Aqui sempre falamos da Application da WPF.
using Application = System.Windows.Application;

namespace ControllerMapper.App;

/// <summary>
/// Casca do processo. Garante instancia unica (uma segunda execucao apenas traz a
/// janela existente pra frente e sai) e cria a MainWindow manualmente — sem
/// StartupUri — pra controlar esse fluxo. O <c>ShutdownMode=OnExplicitShutdown</c>
/// (App.xaml) mantem o app vivo na bandeja mesmo com a janela fechada.
/// </summary>
public partial class App : Application
{
    // "Local\" = por sessao de logon (cada usuario tem a sua instancia).
    private const string MutexName = @"Local\GlyphControllerMapper.Instance";
    private const string ShowEventName = @"Local\GlyphControllerMapper.Show";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        if (!createdNew)
        {
            // Ja existe uma instancia rodando: avisa ela pra aparecer e encerra esta.
            _showEvent.Set();
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        // Escuta pedidos de "aparecer" vindos de execucoes futuras (que setam o evento).
        var listener = new Thread(ShowListenerLoop)
        {
            IsBackground = true,
            Name = "single-instance-listener",
        };
        listener.Start();
    }

    private void ShowListenerLoop()
    {
        var ev = _showEvent;
        if (ev is null) return;
        while (true)
        {
            try { ev.WaitOne(); }
            catch { break; }   // handle descartado no shutdown
            Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is { } w)
                {
                    w.Show();
                    if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                    w.Activate();
                }
            });
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _showEvent?.Dispose();
        base.OnExit(e);
    }
}
