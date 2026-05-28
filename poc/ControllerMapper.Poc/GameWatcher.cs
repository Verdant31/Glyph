using System.Management;

// =============================================================
//  Controller Mapper - POC
//  Experimento 7: detector de inicio/fim de processos via WMI.
//
//  Estrategia: `__InstanceCreationEvent` / `__InstanceDeletionEvent`
//  filtrados por `TargetInstance ISA 'Win32_Process'`. WMI polla
//  internamente a cada ~1-2 segundos, o que da latencia equivalente
//  pra troca de perfil — aceitavel pro produto (sem admin).
//
//  Rejeitados: Win32_ProcessStartTrace (precisa de admin/Performance
//  Log Users) e ETW (precisa de admin / kernel session). Polling
//  manual sobre Process.GetProcesses() seria wasteful.
//
//  Eventos disparam numa thread de pool do WMI, NAO na thread principal.
//  Callers precisam estar prontos pra concorrencia (volatile field /
//  lock se necessario).
// =============================================================

internal sealed class GameWatcher : IDisposable
{
    readonly HashSet<string> _watched;
    ManagementEventWatcher? _startWatcher;
    ManagementEventWatcher? _stopWatcher;

    public event Action<string>? ProcessStarted;
    public event Action<string>? ProcessStopped;

    public GameWatcher(IEnumerable<string> exeNames)
    {
        _watched = new HashSet<string>(exeNames, StringComparer.OrdinalIgnoreCase);
    }

    public void Start()
    {
        if (_watched.Count == 0) return; // nada pra observar — economiza recursos

        // WITHIN 1 = WMI checa o estado a cada 1 segundo. Diminui a latencia
        // (sub-2s na maioria dos casos) sem o custo de polling manual.
        _startWatcher = new ManagementEventWatcher(new WqlEventQuery(
            "SELECT * FROM __InstanceCreationEvent WITHIN 1 WHERE TargetInstance ISA 'Win32_Process'"));
        _startWatcher.EventArrived += (_, e) => OnEvent(e, ProcessStarted);
        _startWatcher.Start();

        _stopWatcher = new ManagementEventWatcher(new WqlEventQuery(
            "SELECT * FROM __InstanceDeletionEvent WITHIN 1 WHERE TargetInstance ISA 'Win32_Process'"));
        _stopWatcher.EventArrived += (_, e) => OnEvent(e, ProcessStopped);
        _stopWatcher.Start();
    }

    void OnEvent(EventArrivedEventArgs e, Action<string>? handler)
    {
        if (handler == null) return;
        if (e.NewEvent["TargetInstance"] is not ManagementBaseObject inst) return;
        try
        {
            string? name = inst["Name"] as string;
            if (name != null && _watched.Contains(name))
                handler(name);
        }
        catch { /* nome ausente / corrida com fim do processo: ignora */ }
        finally { inst.Dispose(); }
    }

    // Snapshot dos processos ja rodando que casam com a watchlist. Usado uma
    // vez no startup pra que o auto reaja a jogos que JA estavam abertos
    // quando o app subiu (senao so detectaria os que abrirem dali em diante).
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
