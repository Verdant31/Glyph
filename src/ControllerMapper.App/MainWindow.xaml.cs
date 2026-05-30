using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ControllerMapper.Core;
using ControllerMapper.Drivers;
using Microsoft.Web.WebView2.Core;

namespace ControllerMapper.App;

/// <summary>
/// Casca frameless do app: hospeda o prototipo HTML/CSS (assets/ui-proto) no
/// WebView2 e liga a titlebar HTML aos controles da janela. Prova de stack do
/// scaffold — a logica de produto entra depois (ver docs/adr/0001).
/// </summary>
public partial class MainWindow : Window
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x2;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // Runtime de remap (DS4 -> virtual + KB/M). Trigger de dev: F9 na janela.
    private readonly RemapService _remap = new();

    // Sonda de leitura (so loga PhysicalState, sem esconder/virtual). Trigger: F10.
    private readonly ReaderProbe _probe = new();

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Cantos arredondados nativos do Windows 11 (DWM). Como a janela e
        // frameless, sem isto ela fica com os cantos retos.
        int corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,
                              DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        // Cor de fundo antes do conteudo pintar -> sem flash branco.
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x05, 0x06, 0x0A);

        await Web.EnsureCoreWebView2Async();
        var core = Web.CoreWebView2;

        // Serve assets/ui-proto (copiados pro bin em ui/) como uma origem real.
        var uiPath = Path.Combine(AppContext.BaseDirectory, "ui");
        core.SetVirtualHostNameToFolderMapping(
            "glyph.app", uiPath, CoreWebView2HostResourceAccessKind.Allow);

        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;

        // Ponte: titlebar HTML -> minimizar/maximizar/fechar/arrastar/redimensionar.
        // Injeta a cada navegacao (DOM ja pronto), valido pra cada pagina do proto.
        core.WebMessageReceived += OnWebMessage;
        core.NavigationCompleted += async (_, _) =>
            await core.ExecuteScriptAsync(HostBridge);

        Web.Source = new Uri("https://glyph.app/index.html");
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var msg = e.TryGetWebMessageAsString();

        // Redimensionar: o WebView2 cobre a borda do WindowChrome, entao as alcas de
        // resize vem do HTML e disparam o resize nativo aqui. O numero apos "resize:"
        // e o codigo de hit-test do Win32 (HTLEFT=10 ... HTBOTTOMRIGHT=17).
        if (msg is not null && msg.StartsWith("resize:"))
        {
            if (int.TryParse(msg.AsSpan("resize:".Length), out var ht))
            {
                ReleaseCapture();
                SendMessage(new WindowInteropHelper(this).Handle,
                            WM_NCLBUTTONDOWN, (IntPtr)ht, IntPtr.Zero);
            }
            return;
        }

        // Sonda de leitura: "read-probe:xinput" (F10) ou "read-probe:dinput" (F11).
        if (msg is not null && msg.StartsWith("read-probe:"))
        {
            ToggleReadProbe(msg["read-probe:".Length..]);
            return;
        }

        switch (msg)
        {
            case "drag":
                // DragMove() do WPF falha porque o WebView2 captura o mouse no HWND
                // dele. WM_NCLBUTTONDOWN/HTCAPTION inicia o loop de move do Windows.
                ReleaseCapture();
                SendMessage(new WindowInteropHelper(this).Handle,
                            WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                break;
            case "minimize":
                WindowState = WindowState.Minimized;
                break;
            case "toggle-max":
                WindowState = WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
                break;
            case "remap-toggle":
                ToggleRemap();
                break;
            case "close":
                Close();
                break;
        }
    }

    private async void ToggleRemap()
    {
        if (_remap.IsRunning)
        {
            await Task.Run(_remap.Stop);
            SetTitlebar("Glyph");
            return;
        }

        SetTitlebar("Glyph — iniciando remap...");
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "profiles", "default.json");
            var profile = Profile.Load(path);
            await Task.Run(() => _remap.Start(profile));
            SetTitlebar("Glyph — REMAP ON  (F9 desliga)");
        }
        catch (Exception ex)
        {
            await Task.Run(_remap.Stop);
            SetTitlebar("Glyph — erro: " + ex.Message);
        }
    }

    // Sonda de leitura: so loga PhysicalState pra conferir a decodificacao, sem
    // esconder/virtual. F10 = XInput; F11 = DInput (8BitDo modo D).
    private async void ToggleReadProbe(string kind)
    {
        if (_probe.IsRunning)
        {
            await Task.Run(_probe.Stop);
            SetTitlebar("Glyph");
            return;
        }

        IPhysicalController reader = kind == "dinput"
            ? new Ds8BitDoController()
            : new XInputController();
        string label = kind == "dinput" ? "DInput (8BitDo modo D)" : "XInput";

        SetTitlebar($"Glyph — sonda {label}: abrindo...");
        try
        {
            await Task.Run(() => _probe.Start(reader));
            SetTitlebar($"Glyph — LENDO {label} (log: %TEMP%\\glyph-read.log)");
        }
        catch (Exception ex)
        {
            await Task.Run(_probe.Stop);
            SetTitlebar("Glyph — erro: " + ex.Message);
        }
    }

    // Feedback de status no texto da titlebar HTML (.tb-title).
    private void SetTitlebar(string text)
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        string js = System.Text.Json.JsonSerializer.Serialize(text);
        _ = core.ExecuteScriptAsync(
            $"(function(){{var t=document.querySelector('.tb-title');if(t)t.textContent={js};}})()");
    }

    protected override void OnClosed(EventArgs e)
    {
        _remap.Dispose(); // garante HidHide restaurado e pad desconectado
        _probe.Dispose();
        base.OnClosed(e);
    }

    // Roda apos o DOM carregar (NavigationCompleted), a cada pagina do proto:
    //  1) adapta o prototipo (card centralizado 1040x700) pra preencher a janela;
    //  2) liga a titlebar (.titlebar / .winctl) aos controles da janela host;
    //  3) cria alcas de resize nas 4 bordas + 4 cantos.
    private const string HostBridge = """
        (function () {
          var s = document.createElement('style');
          s.textContent =
            'html,body{margin:0!important;padding:0!important;background:#05060a!important;display:block!important}' +
            '.window{width:100vw!important;height:100vh!important;border:0!important;border-radius:0!important;box-shadow:none!important}' +
            '.winctl button{-webkit-app-region:no-drag;cursor:pointer}';
          (document.head || document.documentElement).appendChild(s);

          function post(m){ window.chrome.webview.postMessage(m); }

          var bar = document.querySelector('.titlebar');
          if (bar) {
            bar.addEventListener('mousedown', function (e) {
              if (e.button !== 0 || e.target.closest('.winctl')) return;
              post('drag');
            });
            bar.addEventListener('dblclick', function (e) {
              if (e.target.closest('.winctl')) return;
              post('toggle-max');
            });
          }

          var b = document.querySelectorAll('.winctl button');
          if (b.length >= 3) {
            b[0].addEventListener('click', function(){ post('minimize'); });
            b[1].addEventListener('click', function(){ post('toggle-max'); });
            b[2].addEventListener('click', function(){ post('close'); });
          }

          function grip(css, cur, ht) {
            var d = document.createElement('div');
            d.style.cssText = 'position:fixed;z-index:2147483647;' + css;
            d.style.cursor = cur;
            d.addEventListener('mousedown', function (e) {
              if (e.button !== 0) return;
              e.preventDefault();
              post('resize:' + ht);
            });
            document.body.appendChild(d);
          }
          var T = '6px';
          grip('top:0;left:0;right:0;height:' + T, 'ns-resize', 12);              // topo
          grip('bottom:0;left:0;right:0;height:' + T, 'ns-resize', 15);           // base
          grip('top:0;bottom:0;left:0;width:' + T, 'ew-resize', 10);              // esquerda
          grip('top:0;bottom:0;right:0;width:' + T, 'ew-resize', 11);             // direita
          grip('top:0;left:0;width:' + T + ';height:' + T, 'nwse-resize', 13);    // sup-esq
          grip('top:0;right:0;width:' + T + ';height:' + T, 'nesw-resize', 14);   // sup-dir
          grip('bottom:0;left:0;width:' + T + ';height:' + T, 'nesw-resize', 16); // inf-esq
          grip('bottom:0;right:0;width:' + T + ';height:' + T, 'nwse-resize', 17);// inf-dir

          // F9 liga/desliga o remap (trigger de dev ate ter botao na UI).
          document.addEventListener('keydown', function (e) {
            if (e.key === 'F9') { e.preventDefault(); post('remap-toggle'); }
            if (e.key === 'F10') { e.preventDefault(); post('read-probe:xinput'); }
            if (e.key === 'F11') { e.preventDefault(); post('read-probe:dinput'); }
          });
        })();
        """;
}
