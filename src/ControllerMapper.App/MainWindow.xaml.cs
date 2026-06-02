using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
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

    // Runtime de remap (DS4 -> virtual + KB/M). Liga/desliga pela UI (botao
    // Ativar/Pausar) ou pelo F9 de dev.
    private readonly RemapService _remap = new();

    // Sonda de leitura (so loga PhysicalState, sem esconder/virtual). Trigger: F10.
    private readonly ReaderProbe _probe = new();

    // Leitor so-leitura pro highlight do editor quando o remap esta PAUSADO (abre o
    // controle sem esconder/virtual/SendInput). Com o remap ativo, quem publica o
    // estado e o _remap. So um dos dois roda por vez (contencao do device).
    private readonly PreviewReader _preview = new();
    private bool _previewStarting;

    // Sessao ativa: o controle e o perfil em uso enquanto o remap roda. Null quando
    // pausado. Alimentam o estado empurrado pra UI sem re-detectar.
    private DetectedController? _active;
    private Profile? _activeProfile;
    private string? _activeId;

    // Perfil selecionado na UI (id = nome do arquivo). E o que o Ativar usa, e o
    // que o SwapProfile aplica ao vivo. Comeca no "default" (fallback).
    private string _selectedId = "default";

    // Perfil aberto no editor (id = nome do arquivo). Setado ao navegar pro editor.
    private string? _editingId;

    // Editor aberto e recebendo highlight ao vivo do controle fisico. So vale
    // quando o remap roda (e quem le o controle). Liga em editor:ready, desliga
    // em ui-ready; o _liveTimer empurra o estado fisico pro editor ~30x/s.
    private bool _editorLive;
    private DispatcherTimer? _liveTimer;

    // Auto-troca de perfil por jogo: observa (via WMI) os executaveis declarados
    // nos perfis (matchExes) e troca o perfil ATIVO ao vivo conforme os jogos
    // abrem/fecham. So roda enquanto o remap esta ativo (SwapProfile e no-op
    // parado). A pilha LIFO mora no _switcher (Core, testavel).
    private GameWatcher? _watcher;
    private AutoProfileSwitcher? _switcher;

    // Bandeja do sistema: o app roda em segundo plano. Fechar a janela esconde pra
    // bandeja (remap segue ativo); so "Sair" no menu encerra de fato. _exiting marca
    // o fechamento real pra OnClosing nao interceptar.
    private TrayIcon? _tray;
    private bool _exiting;
    private bool _trayHintShown;

    private static string ProfilesDir => Path.Combine(AppContext.BaseDirectory, "profiles");

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Bandeja: liga o app ao menu da tray (abrir / ativar-pausar / sair).
        _tray = new TrayIcon();
        _tray.OpenRequested += ShowFromTray;
        _tray.ToggleRequested += ToggleRemap;
        _tray.ExitRequested += ExitApp;
        _tray.SetRunning(_remap.IsRunning);

        // Icone da janela (taskbar / alt-tab). A janela e frameless, entao nao ha
        // icone na titlebar — isto e so pro entorno do Windows.
        try
        {
            var ico = Path.Combine(AppContext.BaseDirectory, "glyph.ico");
            if (File.Exists(ico))
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(ico));
        }
        catch { /* sem icone custom: segue com o padrao */ }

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

        // Empurra o estado fisico pro editor (highlight ao vivo) so quando ativo.
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _liveTimer.Tick += (_, _) => PushLive();

        // Aviso de estagnacao (controle parou de responder — tipicamente Steam Input).
        _remap.StallChanged += OnStallChanged;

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

        // Seleciona um perfil pelo id (clique na lista). Aplica ao vivo se rodando.
        if (msg is not null && msg.StartsWith("profile:select:"))
        {
            SelectProfile(msg["profile:select:".Length..]);
            return;
        }

        // Abre o editor pra um perfil existente (clique no menu da lista).
        if (msg is not null && msg.StartsWith("editor:open:"))
        {
            _editingId = msg["editor:open:".Length..];
            Navigate("editor.html");
            return;
        }

        // Duplica um perfil e abre a copia no editor (pra ajustar o nome etc.).
        if (msg is not null && msg.StartsWith("profile:duplicate:"))
        {
            DuplicateProfile(msg["profile:duplicate:".Length..]);
            return;
        }

        // Exclui um perfil (o "default" e protegido no store).
        if (msg is not null && msg.StartsWith("profile:delete:"))
        {
            DeleteProfile(msg["profile:delete:".Length..]);
            return;
        }

        // Grava o perfil editado (JSON vindo do editor). Valida antes de gravar.
        if (msg is not null && msg.StartsWith("editor:save:"))
        {
            SaveEditor(msg["editor:save:".Length..]);
            return;
        }

        switch (msg)
        {
            case "ui-ready":
                // A UI montou (glyph.js) e pediu o estado inicial. Saiu do editor:
                // para o highlight ao vivo (PushState reavalia o _liveTimer).
                _editorLive = false;
                PushState();
                break;
            case "editor:new":
                // "Novo perfil": cria um arquivo minimo e abre no editor.
                NewProfile();
                break;
            case "editor:ready":
                // O editor montou e pediu o perfil pra carregar. Liga o highlight ao
                // vivo: sobe o leitor de preview (se o remap estiver pausado) e o timer.
                PushEditorProfile();
                PushEditorSuggestions();
                _editorLive = true;
                SyncLiveSources();
                break;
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
            StopAutoDetect();
            await Task.Run(_remap.Stop);
            _active = null;
            _activeProfile = null;
            _activeId = null;
            PushState();
            return;
        }

        try
        {
            // Libera o controle do leitor de preview antes do remap abri-lo.
            _preview.Stop();

            var detected = ControllerManager.Detect()
                ?? throw new InvalidOperationException(
                    "Nenhum controle detectado. Conecte um DualShock 4, um 8BitDo no modo D, ou um controle XInput.");
            var profile = ProfileStore.Find(ProfilesDir, _selectedId);
            await Task.Run(() => _remap.Start(profile, detected));
            _active = detected;
            _activeProfile = profile;
            _activeId = _selectedId;
            PushState();
            StartAutoDetect();   // passa a observar jogos e trocar de perfil sozinho
            if (detected.Advice is not null) ShowXInputModal();
        }
        catch (Exception ex)
        {
            StopAutoDetect();
            await Task.Run(_remap.Stop);
            _active = null;
            _activeProfile = null;
            _activeId = null;
            PushState(error: ex.Message);
        }
    }

    // Clique num perfil da lista: vira o selecionado. Se o remap estiver rodando,
    // troca ao vivo (sem reabrir nada); senao, so define o que o Ativar vai usar.
    private void SelectProfile(string id)
    {
        _selectedId = id;
        if (!_remap.IsRunning) { PushState(); return; }
        try
        {
            var profile = ProfileStore.Find(ProfilesDir, id);
            _remap.SwapProfile(profile);
            _activeProfile = profile;
            _activeId = id;
            PushState();
        }
        catch (Exception ex) { PushState(error: ex.Message); }
    }

    // Sobe o observador de jogos a partir dos matchExes de todos os perfis. Re-seeda
    // a pilha com os jogos que ja estavam abertos. Idempotente (para o anterior). So
    // segue se o remap continuar rodando depois dos awaits.
    private async void StartAutoDetect()
    {
        StopAutoDetect();
        var dir = ProfilesDir;
        var entries = await Task.Run(() => ProfileStore.LoadAll(dir));
        var switcher = new AutoProfileSwitcher(entries);
        if (switcher.IsEmpty || !_remap.IsRunning) return;   // nenhum perfil pede auto-troca / parou no meio

        var watcher = new GameWatcher(switcher.WatchedExes);
        watcher.ProcessStarted += OnGameStarted;
        watcher.ProcessStopped += OnGameStopped;
        watcher.Start();

        // Jogos da watchlist que ja estavam abertos quando ativamos.
        var running = await Task.Run(() => watcher.ScanRunning().ToList());
        if (!_remap.IsRunning)   // revalida apos o await: pode ter pausado no meio
        {
            watcher.ProcessStarted -= OnGameStarted;
            watcher.ProcessStopped -= OnGameStopped;
            watcher.Dispose();
            return;
        }

        _switcher = switcher;
        _watcher = watcher;
        foreach (var exe in running) _switcher.OnStarted(exe);
        ApplyAutoProfile();
    }

    // Para o observador e zera o switcher. Idempotente.
    private void StopAutoDetect()
    {
        if (_watcher != null)
        {
            _watcher.ProcessStarted -= OnGameStarted;
            _watcher.ProcessStopped -= OnGameStopped;
            _watcher.Dispose();
            _watcher = null;
        }
        _switcher = null;
    }

    // Eventos do WMI chegam numa thread de pool -> volta pra UI antes de tocar estado.
    private void OnGameStarted(string exe) =>
        Dispatcher.InvokeAsync(() => { _switcher?.OnStarted(exe); ApplyAutoProfile(); });

    private void OnGameStopped(string exe) =>
        Dispatcher.InvokeAsync(() => { _switcher?.OnStopped(exe); ApplyAutoProfile(); });

    // Aplica o perfil que o switcher resolve (topo da pilha LIFO, ou _selectedId de
    // fallback quando nenhum jogo observado esta aberto). So troca se mudou de fato
    // e se o remap roda. Sempre na thread de UI.
    private void ApplyAutoProfile()
    {
        if (!_remap.IsRunning || _switcher is null) return;
        string id = _switcher.ActiveProfileId(_selectedId);
        if (string.Equals(id, _activeId, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var profile = ProfileStore.Find(ProfilesDir, id);
            _remap.SwapProfile(profile);
            _activeProfile = profile;
            _activeId = id;
            PushState();
        }
        catch (Exception ex) { PushState(error: ex.Message); }
    }

    // Empurra o estado real do app pra UI (glyph.js -> window.glyph.render).
    // Quando pausado, detecta o controle em background so pra mostrar no chip;
    // quando rodando, reusa a sessao ativa (sem re-detectar).
    private async void PushState(string? error = null)
    {
        var core = Web.CoreWebView2;
        if (core == null) return;

        bool running = _remap.IsRunning;
        _tray?.SetRunning(running);
        string dir = ProfilesDir;
        var entries = await Task.Run(() => ProfileStore.LoadAll(dir));
        var ctrl = running ? _active : await Task.Run(ControllerManager.Detect);

        var profiles = entries.Select(e => new
        {
            id = e.Id,
            name = DisplayName(e.Profile),
            description = e.Profile.Description,
            kbm = e.Profile.UsesKeyboardMouse,
            games = e.Profile.Games,
            active = running && string.Equals(e.Id, _activeId, StringComparison.OrdinalIgnoreCase),
            selected = string.Equals(e.Id, _selectedId, StringComparison.OrdinalIgnoreCase),
        });

        var state = new
        {
            running,
            controllerName = ctrl?.Name,
            controllerSub = running ? "Em uso pelo Glyph"
                                    : ctrl is null ? "Conecte um controle" : "Conectado",
            controllerConnected = ctrl is not null,
            profileName = running ? DisplayName(_activeProfile) : null,
            profileSub = running ? _activeProfile?.Description : null,
            profiles,
            error,
        };

        string json = System.Text.Json.JsonSerializer.Serialize(state);
        if (Web.CoreWebView2 == null) return; // a janela pode ter fechado durante o await
        _ = core.ExecuteScriptAsync($"window.glyph&&window.glyph.render({json})");
        SyncLiveSources();   // o remap pode ter ligado/desligado: reavalia as fontes ao vivo
    }

    // Decide as fontes do highlight ao vivo (chamada a cada mudanca de estado):
    //  - editor aberto + remap PAUSADO  -> sobe o leitor de preview (so-leitura);
    //  - editor aberto + remap ATIVO    -> o _remap ja publica; preview fica parado;
    //  - editor fechado                 -> para tudo e limpa o realce no editor.
    private void SyncLiveSources()
    {
        // Preview roda so com editor aberto e remap parado. O start e async (abre +
        // calibra o controle ~500ms); guardado por _previewStarting/IsRunning.
        if (_editorLive && !_remap.IsRunning && !_preview.IsRunning) StartPreviewAsync();
        else if ((!_editorLive || _remap.IsRunning) && _preview.IsRunning) _preview.Stop();

        if (_liveTimer == null) return;
        bool want = _editorLive && (_remap.IsRunning || _preview.IsRunning);
        if (want)
        {
            if (!_liveTimer.IsEnabled) _liveTimer.Start();
        }
        else if (_liveTimer.IsEnabled)
        {
            _liveTimer.Stop();
            Web.CoreWebView2?.ExecuteScriptAsync("window.glyphEditor&&window.glyphEditor.live(null)");
        }
    }

    // Abre o leitor de preview fora da thread de UI (Detect + Open calibram). Revalida
    // o estado apos os awaits (o editor pode ter fechado / o remap ligado nesse meio).
    private async void StartPreviewAsync()
    {
        if (_preview.IsRunning || _previewStarting) return;
        _previewStarting = true;
        try
        {
            var detected = await Task.Run(ControllerManager.Detect);
            if (detected is null || !_editorLive || _remap.IsRunning) return;
            await Task.Run(() => _preview.Start(detected.Reader));
        }
        catch { /* sem controle/abertura: segue sem preview */ }
        finally { _previewStarting = false; }
        SyncLiveSources();   // liga o timer agora que o preview (talvez) subiu
    }

    // Empurra o estado fisico (botoes + eixos) pro editor acender o controle no pad.
    // Le da fonte ativa: o remap quando rodando, senao o leitor de preview.
    private void PushLive()
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        int buttons;
        (float lx, float ly, float rx, float ry, float lt, float rt) ax;
        if (_remap.IsRunning) { buttons = _remap.LiveButtons; ax = _remap.LiveAxes; }
        else if (_preview.IsRunning) { buttons = _preview.LiveButtons; ax = _preview.LiveAxes; }
        else return;
        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            buttons, ax.lx, ax.ly, ax.rx, ax.ry, ax.lt, ax.rt,
        });
        _ = core.ExecuteScriptAsync($"window.glyphEditor&&window.glyphEditor.live({json})");
    }

    // Nome amigavel do perfil pra UI (o "default" tecnico vira "Padrao").
    private static string DisplayName(Profile? p) =>
        p is null ? "Perfil ativo"
        : string.Equals(p.Name, "default", StringComparison.OrdinalIgnoreCase) ? "Padrão"
        : p.Name;

    // Navega a WebView pra outra pagina do proto (mesma origem virtual glyph.app).
    private void Navigate(string page) => Web.Source = new Uri("https://glyph.app/" + page);

    // Traz a janela de volta da bandeja (menu "Abrir" / duplo-clique no icone).
    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;   // garante vir pra frente sem ficar preso no topo
    }

    // "Sair" no menu da bandeja: marca o fechamento real e fecha (OnClosing libera,
    // OnClosed restaura HidHide/pad e encerra o app).
    private void ExitApp()
    {
        _exiting = true;
        Close();
    }

    // Fechar a janela (X da titlebar) esconde pra bandeja em vez de encerrar — o
    // remap segue rodando em segundo plano. So o "Sair" da bandeja (_exiting) fecha.
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray?.ShowBalloon("O Glyph continua rodando",
                    "Fechei pra bandeja — o remap segue ativo. Use o menu da bandeja pra abrir ou sair.");
            }
            return;
        }
        base.OnClosing(e);
    }

    // "Novo perfil": grava um perfil minimo num id livre e abre no editor.
    private void NewProfile()
    {
        try
        {
            var id = ProfileStore.NewId(ProfilesDir, "novo-perfil");
            ProfileStore.Save(ProfilesDir, id, "{\n  \"name\": \"Novo perfil\",\n  \"description\": \"\"\n}\n");
            _editingId = id;
            Navigate("editor.html");
        }
        catch (Exception ex) { SetTitlebar("Glyph — erro: " + ex.Message); }
    }

    // Duplica o perfil e abre a copia no editor (id novo derivado do nome).
    private void DuplicateProfile(string id)
    {
        try
        {
            _editingId = ProfileStore.Duplicate(ProfilesDir, id);
            Navigate("editor.html");
        }
        catch (Exception ex) { PushState(error: ex.Message); }
    }

    // Exclui o perfil e atualiza a lista. Se era o selecionado, volta pro default.
    private void DeleteProfile(string id)
    {
        try
        {
            ProfileStore.Delete(ProfilesDir, id);
            if (string.Equals(_selectedId, id, StringComparison.OrdinalIgnoreCase)) _selectedId = "default";
            PushState();
            if (_remap.IsRunning) StartAutoDetect();   // o perfil excluido pode estar na watchlist
        }
        catch (Exception ex) { PushState(error: ex.Message); }
    }

    // Empurra o perfil em edicao pro editor (window.glyphEditor.load). O texto do
    // arquivo ja e um literal de objeto valido em JS, entao vai direto como objeto.
    private void PushEditorProfile()
    {
        var core = Web.CoreWebView2;
        if (core == null || _editingId == null) return;
        string json;
        try { json = File.ReadAllText(Path.Combine(ProfilesDir, _editingId + ".json")); }
        catch { json = "{}"; }
        string idJson = System.Text.Json.JsonSerializer.Serialize(_editingId);
        _ = core.ExecuteScriptAsync($"window.glyphEditor&&window.glyphEditor.load({json},{idJson})");
    }

    // Sugestoes de autocomplete pro editor: jogos ja usados em qualquer perfil +
    // programas abertos agora (marcados "aberto agora"). Fora da thread de UI.
    private async void PushEditorSuggestions()
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        string dir = ProfilesDir;
        var payload = await Task.Run(() =>
        {
            var entries = ProfileStore.LoadAll(dir);
            var games = entries
                .SelectMany(e => e.Profile.Games ?? Enumerable.Empty<string>())
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new { label = g })
                .ToList();

            var running = RunningAppExes();
            var profileExes = entries
                .SelectMany(e => e.Profile.MatchExes ?? Enumerable.Empty<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x));
            var exes = running.Concat(profileExes)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x => running.Contains(x))   // abertos primeiro
                .ThenBy(x => x, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => new { label = x, running = running.Contains(x) })
                .Take(60)
                .ToList();

            return new { games, exes };
        });
        if (Web.CoreWebView2 == null) return;
        string json = System.Text.Json.JsonSerializer.Serialize(payload);
        _ = core.ExecuteScriptAsync($"window.glyphEditor&&window.glyphEditor.suggest&&window.glyphEditor.suggest({json})");
    }

    // Processos rodando agora -> nome do exe (ex.: "cs2.exe"), filtrando o ruido
    // de sistema por um blocklist simples (basta pro autocomplete; o usuario filtra digitando).
    private static HashSet<string> RunningAppExes()
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "svchost", "System", "Idle", "Registry", "Memory Compression", "dwm", "csrss",
            "wininit", "winlogon", "services", "lsass", "smss", "fontdrvhost", "spoolsv",
            "RuntimeBroker", "ctfmon", "conhost", "dllhost", "taskhostw", "sihost", "explorer",
            "SearchHost", "SearchIndexer", "ShellExperienceHost", "StartMenuExperienceHost",
            "TextInputHost", "WidgetService", "Widgets", "WmiPrvSE", "audiodg", "Glyph",
            "backgroundTaskHost", "ApplicationFrameHost", "LockApp", "SystemSettings", "msedgewebview2",
        };
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                string n = p.ProcessName;
                if (!string.IsNullOrWhiteSpace(n) && !skip.Contains(n))
                    result.Add(n + ".exe");
            }
            catch { /* processo terminou / acesso negado */ }
            finally { try { p.Dispose(); } catch { } }
        }
        return result;
    }

    // Grava o JSON editado no perfil em edicao e avisa o editor (ok/erro).
    private void SaveEditor(string json)
    {
        var core = Web.CoreWebView2;
        if (_editingId == null) return;
        try
        {
            ProfileStore.Save(ProfilesDir, _editingId, json);

            // Validacao do engine (nunca bloqueia o save; so avisa). Vazio quando
            // o editor gerou o perfil; util pra JSON importado/editado na mao.
            var warnings = RemapEngine.Validate(Profile.Parse(json));
            string warnJson = System.Text.Json.JsonSerializer.Serialize(warnings);
            _ = core?.ExecuteScriptAsync($"window.glyphEditor&&window.glyphEditor.saved({warnJson})");

            // Se o perfil salvo e o que esta ATIVO agora, recarrega ao vivo (sem
            // pausar) — mesmo mecanismo da troca de perfil; o loop aplica na proxima volta.
            if (_remap.IsRunning && string.Equals(_editingId, _activeId, StringComparison.OrdinalIgnoreCase))
            {
                var profile = ProfileStore.Find(ProfilesDir, _editingId);
                _remap.SwapProfile(profile);
                _activeProfile = profile;
                PushState();
            }

            // matchExes do perfil pode ter mudado: reconstroi a watchlist ao vivo.
            if (_remap.IsRunning) StartAutoDetect();
        }
        catch (Exception ex)
        {
            string m = System.Text.Json.JsonSerializer.Serialize(ex.Message);
            _ = core?.ExecuteScriptAsync($"window.glyphEditor&&window.glyphEditor.error({m})");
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

    // Estagnacao do controle (RemapService, thread do loop) -> UI. Marshala pra UI.
    private void OnStallChanged(bool stalled) =>
        Dispatcher.InvokeAsync(() => ShowStallWarning(stalled));

    // Banner no topo da UI quando o controle para de responder (tipicamente Steam
    // Input agarrando o DS4). Se a janela esta escondida na bandeja, solta um balao
    // tambem — o usuario nao veria o banner. Edge-triggered, entao nao spamma.
    private void ShowStallWarning(bool stalled)
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        if (stalled)
        {
            _ = core.ExecuteScriptAsync(StallBannerScript);
            if (!IsVisible)
                _tray?.ShowBalloon("O controle parou de responder",
                    "O Steam Input pode estar com ele. Desligue \"Compatibilidade com controles PlayStation\" no Steam, ou reconecte o controle.");
        }
        else
        {
            _ = core.ExecuteScriptAsync(
                "(function(){var e=document.getElementById('glyph-stall');if(e)e.remove();})()");
        }
    }

    // Banner coral dispensavel (id unico, re-injetavel). Tokens var(--...) do design system.
    private const string StallBannerScript = """
        (function () {
          var ID = 'glyph-stall';
          var old = document.getElementById(ID); if (old) old.remove();
          if (!document.getElementById('glyph-modal-style')) {
            var st = document.createElement('style'); st.id = 'glyph-modal-style';
            st.textContent = '@keyframes glyphFade{from{opacity:0}to{opacity:1}}';
            (document.head || document.documentElement).appendChild(st);
          }
          var b = document.createElement('div'); b.id = ID;
          b.style.cssText = 'position:fixed;top:14px;left:50%;transform:translateX(-50%);z-index:2147483646;display:flex;align-items:flex-start;gap:10px;max-width:560px;padding:10px 12px 10px 14px;background:var(--surface-1);border:1px solid var(--accent-coral);border-left-width:3px;border-radius:var(--r-md);box-shadow:var(--shadow-overlay);font-family:var(--font-ui);animation:glyphFade .15s ease-out';
          var ic = document.createElement('span'); ic.style.cssText = 'flex:0 0 auto;display:flex;margin-top:1px';
          ic.innerHTML = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="var(--accent-coral)" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M10.29 3.86 1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z"/><line x1="12" y1="9" x2="12" y2="13"/><line x1="12" y1="17" x2="12.01" y2="17"/></svg>';
          var tx = document.createElement('div'); tx.style.cssText = 'font-size:13px;line-height:18px;color:var(--text-secondary)';
          var h = document.createElement('div'); h.textContent = 'O controle parou de responder';
          h.style.cssText = 'font-weight:600;color:var(--text-primary);margin-bottom:1px';
          var p = document.createElement('div');
          p.textContent = 'O Steam Input pode estar com ele — desligue "Compatibilidade com controles PlayStation" no Steam (Config → Controle), ou reconecte o controle.';
          tx.appendChild(h); tx.appendChild(p);
          var x = document.createElement('button'); x.textContent = '×'; x.setAttribute('aria-label', 'Dispensar');
          x.style.cssText = 'flex:0 0 auto;font:inherit;font-size:16px;line-height:1;color:var(--text-tertiary);background:transparent;border:0;cursor:pointer;padding:2px 4px';
          x.onclick = function () { b.remove(); };
          b.appendChild(ic); b.appendChild(tx); b.appendChild(x);
          document.body.appendChild(b);
        })();
        """;

    // Modal explicativo (com ilustracao) seguindo o design system. Orienta o usuario
    // ao modo DInput quando detecta XInput. Copy menos tecnica + ilustracao line-art.
    private void ShowXInputModal()
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        static string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);
        string vars =
            "var __title=" + Q("Seu controle está no modo X") + ";" +
            "var __p1=" + Q("Nesse modo, o Windows mostra seu controle pro jogo duas vezes — o seu e o virtual que o Glyph cria. Aí o jogo se confunde (o famoso input dobrado), e não dá pra esconder isso no modo X.") + ";" +
            "var __p2=" + Q("Pra ficar tudo redondo, é só usar o controle no modo D: o remap de pad fica limpo, sem o controle aparecer duas vezes.") + ";" +
            "var __comboLabel=" + Q("Desligue e ligue o controle segurando") + ";" +
            "var __comboNote=" + Q("O combo varia conforme o modelo. Se esse não funcionar, pesquise no Google como colocar o seu controle no modo D (DInput).") + ";" +
            "var __foot=" + Q("Mapas de teclado e mouse já funcionam normal, mesmo no modo X.") + ";";
        _ = core.ExecuteScriptAsync(vars + ModalScript);
    }

    // Usa __title/__p1/__p2/__comboLabel/__foot injetados antes. Tudo via tokens var(--...).
    private const string ModalScript = """
        (function () {
          var ID = 'glyph-modal';
          var old = document.getElementById(ID); if (old) old.remove();
          if (!document.getElementById('glyph-modal-style')) {
            var st = document.createElement('style'); st.id = 'glyph-modal-style';
            st.textContent = '@keyframes glyphFade{from{opacity:0}to{opacity:1}}@keyframes glyphPop{from{opacity:0;transform:translateY(8px) scale(.98)}to{opacity:1;transform:none}}';
            (document.head || document.documentElement).appendChild(st);
          }
          var ov = document.createElement('div'); ov.id = ID;
          ov.style.cssText = 'position:fixed;inset:0;z-index:2147483647;display:grid;place-items:center;padding:24px;background:rgba(5,6,10,.55);backdrop-filter:blur(3px);font-family:var(--font-ui);animation:glyphFade .15s ease-out';
          function close(){ ov.remove(); document.removeEventListener('keydown', onKey); }
          function onKey(e){ if (e.key === 'Escape') close(); }
          document.addEventListener('keydown', onKey);
          ov.addEventListener('mousedown', function (e) { if (e.target === ov) close(); });

          var m = document.createElement('div');
          m.style.cssText = 'width:440px;max-width:100%;background:var(--surface-1);border:1px solid var(--border-default);border-radius:var(--r-lg);overflow:hidden;box-shadow:var(--shadow-overlay);animation:glyphPop .2s ease-out';

          var art = document.createElement('div');
          art.style.cssText = 'display:grid;place-items:center;padding:26px 0 22px;background:linear-gradient(180deg,var(--accent-coral-subtle),var(--surface-1));border-bottom:1px solid var(--border-subtle)';
          art.innerHTML = '<svg width="138" height="84" viewBox="0 0 112 70" fill="none" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><defs><g id="gp"><line x1="6" x2="10" y1="11" y2="11"/><line x1="8" x2="8" y1="9" y2="13"/><line x1="15" x2="15.01" y1="12" y2="12"/><line x1="18" x2="18.01" y1="10" y2="10"/><path d="M17.32 5H6.68a4 4 0 0 0-3.978 3.59c-.006.052-.01.101-.017.152C2.604 9.416 2 14.456 2 16a3 3 0 0 0 3 3c1 0 1.5-.5 2-1l1.414-1.414A2 2 0 0 1 9.828 16h4.344a2 2 0 0 1 1.414.586L17 18c.5.5 1 1 2 1a3 3 0 0 0 3-3c0-1.545-.604-6.584-.685-7.258A4 4 0 0 0 17.32 5z"/></g></defs><use href="#gp" transform="translate(40,20) scale(2.3)" stroke="var(--accent-coral)" opacity=".35"/><use href="#gp" transform="translate(20,6) scale(2.3)" stroke="var(--accent-blue)"/></svg>';

          var c = document.createElement('div'); c.style.cssText = 'padding:20px 24px 22px';
          var h = document.createElement('div'); h.textContent = __title;
          h.style.cssText = 'font-size:19px;font-weight:600;letter-spacing:-.01em;color:var(--text-primary)';
          var p1 = document.createElement('p'); p1.textContent = __p1;
          p1.style.cssText = 'margin:10px 0 0;font-size:14px;line-height:21px;color:var(--text-secondary)';
          var p2 = document.createElement('p'); p2.textContent = __p2;
          p2.style.cssText = 'margin:9px 0 0;font-size:14px;line-height:21px;color:var(--text-secondary)';

          var hint = document.createElement('div');
          hint.style.cssText = 'display:flex;align-items:center;gap:9px;flex-wrap:wrap;margin-top:16px;padding:12px 14px;background:var(--surface-2);border:1px solid var(--border-subtle);border-radius:var(--r-md)';
          var hl = document.createElement('span'); hl.textContent = __comboLabel;
          hl.style.cssText = 'font-size:13px;color:var(--text-secondary)';
          function key(t){ var k=document.createElement('span'); k.textContent=t; k.style.cssText='font-family:var(--font-mono);font-size:12px;color:var(--text-primary);background:var(--surface-1);border:1px solid var(--border-default);border-bottom-width:2px;border-radius:var(--r-sm);padding:3px 8px'; return k; }
          var plus = document.createElement('span'); plus.textContent = '+'; plus.style.cssText = 'color:var(--text-tertiary)';
          hint.appendChild(hl); hint.appendChild(key('START')); hint.appendChild(plus); hint.appendChild(key('B'));

          var note = document.createElement('p'); note.textContent = __comboNote;
          note.style.cssText = 'margin:8px 0 0;font-size:12px;line-height:17px;color:var(--text-tertiary)';

          var foot = document.createElement('div'); foot.textContent = __foot;
          foot.style.cssText = 'margin-top:14px;font-size:12px;line-height:16px;color:var(--text-tertiary)';

          var bar = document.createElement('div'); bar.style.cssText = 'display:flex;justify-content:flex-end;margin-top:20px';
          var ok = document.createElement('button'); ok.textContent = 'Entendi';
          ok.style.cssText = 'font:inherit;font-size:14px;font-weight:600;color:var(--on-blue);background:var(--accent-blue);border:0;border-radius:var(--r-md);padding:9px 18px;cursor:pointer';
          ok.onmouseenter = function () { ok.style.background = 'var(--accent-blue-hover)'; };
          ok.onmouseleave = function () { ok.style.background = 'var(--accent-blue)'; };
          ok.onclick = close;
          bar.appendChild(ok);

          c.appendChild(h); c.appendChild(p1); c.appendChild(p2); c.appendChild(hint); c.appendChild(note); c.appendChild(foot); c.appendChild(bar);
          m.appendChild(art); m.appendChild(c);
          ov.appendChild(m); document.body.appendChild(ov);
          ok.focus();
        })();
        """;

    protected override void OnClosed(EventArgs e)
    {
        _editorLive = false;   // corta um preview que esteja subindo durante o fechamento
        _liveTimer?.Stop();
        StopAutoDetect();
        _preview.Dispose();
        _remap.Dispose(); // garante HidHide restaurado e pad desconectado
        _probe.Dispose();
        _tray?.Dispose();
        base.OnClosed(e);

        // OnExplicitShutdown: o fechamento real (Sair) tem que encerrar o processo.
        System.Windows.Application.Current?.Shutdown();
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
