namespace ControllerMapper.Core;

/// <summary>
/// Resolve qual perfil deve estar ativo conforme os jogos abertos, a partir do
/// campo <see cref="Profile.MatchExes"/> dos perfis. Mantem uma pilha LIFO dos
/// executaveis observados que estao rodando: o topo define o perfil; pilha vazia
/// cai no fallback (a selecao manual da UI). Mesma semantica validada no Exp. 7
/// da POC (mais recente ganha; ao fechar, volta pro de baixo).
///
/// Logica pura e testavel — sem WMI (Drivers) nem UI (App). O App liga os eventos
/// do <c>GameWatcher</c> aqui e aplica o <see cref="ActiveProfileId"/> via SwapProfile.
/// </summary>
public sealed class AutoProfileSwitcher
{
    // exe (normalizado: minusculo, com .exe) -> id do perfil. Quando dois perfis
    // declaram o mesmo exe, o primeiro a aparecer vence (ordem do LoadAll: default
    // primeiro, depois alfabetico) — deterministico e previsivel.
    private readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);

    // Pilha de exes ativos (mais recente no fim). So entram exes presentes no _map.
    private readonly List<string> _stack = new();

    public AutoProfileSwitcher(IEnumerable<ProfileEntry> profiles)
    {
        foreach (var e in profiles)
        {
            if (e.Profile.MatchExes is not { } exes) continue;
            foreach (var exe in exes)
            {
                var key = Normalize(exe);
                if (key.Length != 0) _map.TryAdd(key, e.Id);
            }
        }
    }

    /// <summary>Executaveis que vale a pena observar (chaves do mapa, normalizadas).
    /// Vazio = nenhum perfil pede auto-troca, entao nem da pra observar.</summary>
    public IReadOnlyCollection<string> WatchedExes => _map.Keys;

    /// <summary>True quando nenhum perfil declara <see cref="Profile.MatchExes"/>.</summary>
    public bool IsEmpty => _map.Count == 0;

    /// <summary>Executavel no topo da pilha (jogo ativo agora), ou null se vazia.</summary>
    public string? CurrentExe => _stack.Count > 0 ? _stack[^1] : null;

    /// <summary>Registra um jogo que abriu. Re-empilha pro topo se ja estava na pilha
    /// (cobre relancamento). Exe fora do mapa e ignorado.</summary>
    public void OnStarted(string exe)
    {
        var key = Normalize(exe);
        if (!_map.ContainsKey(key)) return;
        _stack.Remove(key);
        _stack.Add(key);
    }

    /// <summary>Registra um jogo que fechou (remove a ocorrencia mais recente da pilha).</summary>
    public void OnStopped(string exe)
    {
        var key = Normalize(exe);
        int idx = _stack.LastIndexOf(key);
        if (idx >= 0) _stack.RemoveAt(idx);
    }

    /// <summary>Id do perfil que deve estar ativo: o do topo da pilha; se vazia (ou
    /// o topo nao casar mais), cai no <paramref name="fallbackId"/> (selecao manual).</summary>
    public string ActiveProfileId(string fallbackId) =>
        _stack.Count > 0 && _map.TryGetValue(_stack[^1], out var id) ? id : fallbackId;

    // "cs2" e "CS2.exe" viram ambos "cs2.exe". Compara contra Win32_Process.Name.
    private static string Normalize(string exe)
    {
        exe = exe.Trim();
        if (exe.Length == 0) return "";
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
        return exe.ToLowerInvariant();
    }
}
