using System.Management;

namespace ControllerMapper.Drivers;

/// <summary>
/// Detector de inicio/fim de processos via WMI (__InstanceCreation/Deletion
/// sobre Win32_Process, WITHIN 1). Sem admin, latencia ~1-2 s. Portado de
/// poc/GameWatcher.cs sem mudancas de logica.
///
/// Os eventos disparam numa thread de pool do WMI (nao na principal) — quem
/// consome precisa estar pronto pra concorrencia.
/// </summary>
public sealed class GameWatcher : IDisposable
{
    private readonly HashSet<string> _watched;
    private ManagementEventWatcher? _startWatcher;
    private ManagementEventWatcher? _stopWatcher;

    public event Action<string>? ProcessStarted;
    public event Action<string>? ProcessStopped;

    public GameWatcher(IEnumerable<string> exeNames)
    {
        _watched = new HashSet<string>(exeNames, StringComparer.OrdinalIgnoreCase);
    }

    public void Start()
    {
        if (_watched.Count == 0) return; // nada pra observar

        _startWatcher = new ManagementEventWatcher(new WqlEventQuery(
            "SELECT * FROM __InstanceCreationEvent WITHIN 1 WHERE TargetInstance ISA 'Win32_Process'"));
        _startWatcher.EventArrived += (_, e) => OnEvent(e, ProcessStarted);
        _startWatcher.Start();

        _stopWatcher = new ManagementEventWatcher(new WqlEventQuery(
            "SELECT * FROM __InstanceDeletionEvent WITHIN 1 WHERE TargetInstance ISA 'Win32_Process'"));
        _stopWatcher.EventArrived += (_, e) => OnEvent(e, ProcessStopped);
        _stopWatcher.Start();
    }

    private void OnEvent(EventArrivedEventArgs e, Action<string>? handler)
    {
        if (handler == null) return;
        if (e.NewEvent["TargetInstance"] is not ManagementBaseObject inst) return;
        try
        {
            if (inst["Name"] is string name && _watched.Contains(name))
                handler(name);
        }
        catch { /* nome ausente / corrida com fim do processo */ }
        finally { inst.Dispose(); }
    }

    /// <summary>Processos da watchlist ja rodando (snapshot do startup).</summary>
    public IEnumerable<string> ScanRunning()
    {
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            string? name = null;
            try { name = p.ProcessName + ".exe"; } catch { }
            try { p.Dispose(); } catch { }
            if (name != null && _watched.Contains(name))
                yield return name;
        }
    }

    public void Dispose()
    {
        try { _startWatcher?.Stop(); _startWatcher?.Dispose(); } catch { }
        try { _stopWatcher?.Stop(); _stopWatcher?.Dispose(); } catch { }
    }
}
