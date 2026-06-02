using System.Threading;
using ControllerMapper.Core;

namespace ControllerMapper.App;

/// <summary>
/// Leitor só-leitura pro highlight ao vivo do editor: abre o controle e publica
/// o <see cref="PhysicalState"/> lido, SEM HidHide, pad virtual ou SendInput —
/// não remapeia nada. Roda enquanto o editor está aberto e o remap NÃO está
/// ativo (com o remap rodando, o próprio <see cref="RemapService"/> publica o
/// estado). Expõe a mesma superfície de leitura (LiveButtons/LiveAxes) que o
/// RemapService, pra a UI consumir de qualquer uma das fontes.
/// </summary>
public sealed class PreviewReader : IDisposable
{
    private readonly object _lock = new();
    private volatile bool _running;
    private Thread? _thread;
    private IPhysicalController? _reader;

    // Snapshot do último frame lido (mesma convenção do RemapService): só a thread
    // de leitura escreve, a UI lê sem lock (leitura levemente stale é ok pro realce).
    private volatile int _liveButtons;
    private float _liveLx, _liveLy, _liveRx, _liveRy, _liveLt, _liveRt;

    public bool IsRunning => _running;
    public int LiveButtons => _liveButtons;
    public (float lx, float ly, float rx, float ry, float lt, float rt) LiveAxes =>
        (_liveLx, _liveLy, _liveRx, _liveRy, _liveLt, _liveRt);

    /// <summary>Abre o leitor e começa a publicar o estado. Lança se não abrir/achar.</summary>
    public void Start(IPhysicalController reader)
    {
        lock (_lock)
        {
            if (_running) return;
            _reader = reader;
            _reader.Open();   // lança se não achar/abrir (ex.: controle sumiu)
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "preview-read" };
            _thread.Start();
        }
    }

    private void Loop()
    {
        while (_running)
        {
            if (_reader!.TryReadState(out var s))
            {
                _liveButtons = (int)s.Buttons;
                _liveLx = s.LeftStickX; _liveLy = s.LeftStickY;
                _liveRx = s.RightStickX; _liveRy = s.RightStickY;
                _liveLt = s.LeftTrigger; _liveRt = s.RightTrigger;
            }
            // Teto de CPU: o read do DS4 já bloqueia na taxa do report; pro XInput
            // (poll não-bloqueante) este sleep evita girar um core à toa. ~250Hz é
            // muito mais que o suficiente pro highlight (a UI empurra a ~30Hz).
            Thread.Sleep(4);
        }
    }

    /// <summary>Para a leitura e libera o controle. Idempotente.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (!_running && _reader == null) return;
            _running = false;
            try { _thread?.Join(500); } catch { }
            try { _reader?.Dispose(); } catch { }
            _reader = null;
            _thread = null;
            _liveButtons = 0;
            _liveLx = _liveLy = _liveRx = _liveRy = _liveLt = _liveRt = 0f;
        }
    }

    public void Dispose() => Stop();
}
