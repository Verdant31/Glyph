using System.Diagnostics;
using System.Threading;
using ControllerMapper.Core;
using ControllerMapper.Drivers;

namespace ControllerMapper.App;

/// <summary>
/// Runtime de remapeamento: amarra HidHide + DS4 + ViGEm + SendInput + engine
/// num loop de baixa latencia. Equivalente ao RemapExp.Run da POC, mas como
/// servico Start/Stop (sem Console) que a UI controla. O Stop restaura o
/// HidHide e desconecta o pad — sempre.
/// </summary>
public sealed class RemapService : IDisposable
{
    private const int StallMs = 1500;

    private readonly object _lock = new();
    private volatile bool _running;

    private Thread? _loopThread;
    private Thread? _mouseThread;
    private bool _highRes;

    private HidHideGuard? _guard;
    private IPhysicalController? _reader;
    private ViGEmVirtualPad? _pad;
    private SendInputSink? _sink;
    private volatile RemapEngine? _engine;   // trocavel ao vivo (lido pela thread de mouse)

    // Perfil pedido pela UI pra trocar ao vivo. O loop consome (Interlocked) na
    // proxima volta — toda mutacao do engine fica na thread do loop, sem corrida.
    private Profile? _pendingProfile;

    // Snapshot do ultimo estado fisico lido, pro highlight ao vivo no editor. So
    // o loop escreve; a UI le (sem lock — leitura levemente desatualizada de float
    // e aceitavel pra um realce visual). Botoes como int (PhysicalButtons mask).
    private volatile int _liveButtons;
    private float _liveLx, _liveLy, _liveRx, _liveRy, _liveLt, _liveRt;

    // Verdadeiro quando a leitura estagnou (controle parou de responder por >= StallMs).
    // Causa tipica: Steam Input agarrando o DS4, ou o controle desconectado/sem bateria.
    private volatile bool _stalled;

    public bool IsRunning => _running;

    /// <summary>Disparado (na thread do loop) quando a leitura estagna (true) ou volta
    /// a responder (false). Edge-triggered — so nas transicoes. O assinante deve
    /// marshalar pra UI; excecoes do assinante nao derrubam o loop.</summary>
    public event Action<bool>? StallChanged;

    /// <summary>True enquanto o controle esta sem responder (ver <see cref="StallChanged"/>).</summary>
    public bool IsStalled => _stalled;

    /// <summary>Mascara de <see cref="PhysicalButtons"/> pressionados agora (0 se parado/sem leitura).</summary>
    public int LiveButtons => _liveButtons;

    /// <summary>Deflexao dos sticks e gatilhos lidos agora — pro realce visual do editor.</summary>
    public (float lx, float ly, float rx, float ry, float lt, float rt) LiveAxes =>
        (_liveLx, _liveLy, _liveRx, _liveRy, _liveLt, _liveRt);

    /// <summary>Sobe a sessao de remap com o perfil e o controle detectado.</summary>
    public void Start(Profile profile, DetectedController controller)
    {
        lock (_lock)
        {
            if (_running) return;
            try
            {
                _sink = new SendInputSink();
                _engine = new RemapEngine(profile);
                _pad = new ViGEmVirtualPad();
                _reader = controller.Reader;

                // Ocultar o fisico so vale pra controles HID (DS4, 8BitDo modo D).
                // XInput nao e hideavel (HideTarget null) -> pulamos (input dobrado
                // na saida de pad virtual; perfis de teclado/mouse seguem limpos).
                if (controller.HideTarget is { } hide)
                {
                    _guard = new HidHideGuard();          // lanca se HidHide nao instalado
                    _guard.Hide(hide.vid, hide.pid);      // lanca se o controle nao achado
                }

                // Ordem: allowlist+ocultar -> conectar virtual -> abrir/calibrar leitor.
                _pad.Connect();                         // lanca se ViGEmBus ausente
                _reader.Open();                         // lanca se nao abrir/calibrar

                _running = true;

                // Resolucao de timer alta pra toda a sessao (mouse e troca de perfil).
                HighResTimer.Begin();
                _highRes = true;

                _loopThread = new Thread(Loop)
                {
                    IsBackground = true,
                    Name = "remap-loop",
                    Priority = ThreadPriority.AboveNormal,
                };
                _loopThread.Start();

                // Mouse roda sempre: se o perfil ativo nao usa mouse, EmitMouseStep
                // e no-op. Manter a thread viva deixa a troca de perfil ao vivo
                // (SwapProfile) funcionar sem mexer em ciclo de vida de thread no
                // hot path — inclusive perfil-sem-mouse -> perfil-com-mouse.
                _mouseThread = new Thread(MouseLoop) { IsBackground = true, Name = "mouse-emit" };
                _mouseThread.Start();
            }
            catch
            {
                CleanupLocked();
                throw;
            }
        }
    }

    /// <summary>Troca o perfil ativo ao vivo, sem reabrir reader/pad/HidHide. O loop
    /// aplica na proxima volta. No-op se nao estiver rodando.</summary>
    public void SwapProfile(Profile profile)
    {
        if (!_running) return;
        Interlocked.Exchange(ref _pendingProfile, profile);
    }

    // read -> engine -> saida. Em estagnacao (DS4 agarrado/desconectado), solta
    // os inputs presos pra nao travar tecla/cursor; o reader reabre por dentro.
    private void Loop()
    {
        var sinceGood = Stopwatch.StartNew();
        bool released = false;
        while (_running)
        {
            // Troca de perfil pedida pela UI: aplica aqui (na thread do loop) pra
            // nao correr com o edge-detection. Solta o que estava preso no perfil
            // antigo antes de trocar — senao a tecla fica grudada.
            var pending = Interlocked.Exchange(ref _pendingProfile, null);
            if (pending != null)
            {
                _engine!.ReleaseAllHeld(_sink!);
                _engine.StopMouse();
                _engine = new RemapEngine(pending);
            }

            if (_reader!.TryReadState(out var state))
            {
                sinceGood.Restart();
                released = false;
                if (_stalled) { _stalled = false; RaiseStall(false); }   // voltou a responder
                _engine!.Process(state, _pad!, _sink!);
                PublishLive(state);
            }
            else if (!released && sinceGood.ElapsedMilliseconds >= StallMs)
            {
                _engine!.ReleaseAllHeld(_sink!);
                _engine.StopMouse();
                released = true;
                _stalled = true; RaiseStall(true);                       // parou de responder
                ClearLive();
            }
        }
    }

    // Notifica a transicao de estagnacao. Isolado em try/catch: um assinante com
    // problema nunca derruba o loop de remap.
    private void RaiseStall(bool stalled)
    {
        try { StallChanged?.Invoke(stalled); } catch { }
    }

    private void PublishLive(in PhysicalState s)
    {
        _liveButtons = (int)s.Buttons;
        _liveLx = s.LeftStickX; _liveLy = s.LeftStickY;
        _liveRx = s.RightStickX; _liveRy = s.RightStickY;
        _liveLt = s.LeftTrigger; _liveRt = s.RightTrigger;
    }

    private void ClearLive()
    {
        _liveButtons = 0;
        _liveLx = _liveLy = _liveRx = _liveRy = _liveLt = _liveRt = 0f;
    }

    // Emissor de mouse em cadencia fixa e alta (desacoplado da taxa de report).
    private void MouseLoop()
    {
        var sw = Stopwatch.StartNew();
        double last = 0;
        while (_running)
        {
            double now = sw.Elapsed.TotalSeconds;
            double dt = now - last;
            last = now;
            _engine!.EmitMouseStep(dt, _sink!);
            Thread.Sleep(2);
        }
    }

    /// <summary>Para a sessao e restaura tudo (HidHide, pad). Idempotente.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (!_running && _guard == null) return;
            _running = false;
            try { _loopThread?.Join(800); } catch { }
            try { _mouseThread?.Join(500); } catch { }
            CleanupLocked();
        }
    }

    // Libera recursos e restaura estado externo. Chamado no Stop e no Start que falha.
    private void CleanupLocked()
    {
        ClearLive();
        if (_stalled) { _stalled = false; RaiseStall(false); }   // parou estagnado: limpa o aviso na UI
        if (_highRes) { try { HighResTimer.End(); } catch { } _highRes = false; }
        try { if (_engine != null && _sink != null) _engine.ReleaseAllHeld(_sink); } catch { }
        try { _pad?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _guard?.Dispose(); } catch { }   // restaura o HidHide

        _engine = null;
        _pendingProfile = null;
        _pad = null;
        _reader = null;
        _sink = null;
        _guard = null;
        _loopThread = null;
        _mouseThread = null;
    }

    public void Dispose() => Stop();
}
