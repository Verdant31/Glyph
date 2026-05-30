using System.Globalization;
using System.IO;
using System.Threading;
using ControllerMapper.Core;

namespace ControllerMapper.App;

/// <summary>
/// Sonda de leitura: abre um <see cref="IPhysicalController"/> e grava cada
/// mudanca de <see cref="PhysicalState"/> num arquivo de log — sem esconder o
/// fisico nem criar pad virtual. Serve so pra VERIFICAR que um controle e lido
/// e decodificado certo (botoes/eixos), isolando o eixo de leitura.
/// Log: %TEMP%\glyph-read.log
/// </summary>
public sealed class ReaderProbe : IDisposable
{
    public static readonly string LogPath =
        Path.Combine(Path.GetTempPath(), "glyph-read.log");

    private readonly object _lock = new();
    private volatile bool _running;
    private Thread? _thread;
    private IPhysicalController? _reader;

    public bool IsRunning => _running;

    /// <summary>Abre o leitor e comeca a logar. Lanca se nao houver controle.</summary>
    public void Start(IPhysicalController reader)
    {
        lock (_lock)
        {
            if (_running) return;
            _reader = reader;
            _reader.Open(); // lanca se nao achar/abrir
            File.WriteAllText(LogPath, $"{DateTime.Now:HH:mm:ss} === read probe ===\n");
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "read-probe" };
            _thread.Start();
        }
    }

    private void Loop()
    {
        PhysicalState prev = default;
        bool first = true;
        while (_running)
        {
            if (!_reader!.TryReadState(out var s)) continue;
            if (first || Changed(prev, s))
            {
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff}  {Format(s)}\n");
                prev = s;
                first = false;
            }
        }
    }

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
        }
    }

    public void Dispose() => Stop();

    // Loga so quando muda algo perceptivel (botao novo, ou stick/gatilho > epsilon).
    private static bool Changed(in PhysicalState a, in PhysicalState b)
    {
        if (a.Buttons != b.Buttons) return true;
        const float e = 0.03f;
        return Diff(a.LeftStickX, b.LeftStickX, e) || Diff(a.LeftStickY, b.LeftStickY, e)
            || Diff(a.RightStickX, b.RightStickX, e) || Diff(a.RightStickY, b.RightStickY, e)
            || Diff(a.LeftTrigger, b.LeftTrigger, e) || Diff(a.RightTrigger, b.RightTrigger, e);
    }

    private static bool Diff(float x, float y, float e) => MathF.Abs(x - y) > e;

    private static string Format(in PhysicalState s)
    {
        string F(float v) => v.ToString("+0.00;-0.00; 0.00", CultureInfo.InvariantCulture);
        return $"L({F(s.LeftStickX)},{F(s.LeftStickY)}) R({F(s.RightStickX)},{F(s.RightStickY)}) " +
               $"LT={s.LeftTrigger.ToString("0.00", CultureInfo.InvariantCulture)} " +
               $"RT={s.RightTrigger.ToString("0.00", CultureInfo.InvariantCulture)}  " +
               $"[{s.Buttons}]";
    }
}
