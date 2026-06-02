using System.Text.Json;

namespace ControllerMapper.Core;

/// <summary>
/// Perfil de remapeamento. Portado de poc/Profile.cs sem mudar o schema JSON.
///
/// Schema minimo:
///   {
///     "name": "swap-ab",
///     "buttons": { "Cross": "B", "Circle": "A" },   // entrada DS4 -> saida (por nome)
///     "axes": {
///       "LeftStickY":  { "invert": true },
///       "RightStickY": { "mouse": "y", "sensitivity": 800 },
///       "LeftStickX":  { "keyNeg": "A", "keyPos": "D" }
///     }
///   }
///
/// Targets de botao: "A".."Guide" -> botao do pad; "key:&lt;Nome&gt;" -> tecla;
/// "mouse:&lt;btn&gt;" -> clique. O que nao esta no perfil cai pro mapping padrao.
/// </summary>
public sealed class Profile
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>
    /// Rotulos de jogos a que este perfil se aplica (ex.: "CS2", "Hero Siege"),
    /// so pra exibir na lista. Quem dispara a auto-troca por executavel e o
    /// <see cref="MatchExes"/> — este campo e puramente cosmetico.
    /// </summary>
    public List<string>? Games { get; set; }

    /// <summary>
    /// Executaveis (nome do processo, ex.: "cs2.exe") que disparam a troca
    /// automatica pra este perfil quando o jogo abre. Vazio/ausente = so selecao
    /// manual. Distinto de <see cref="Games"/> (rotulo de exibicao). O casamento
    /// e case-insensitive e a normalizacao (sufixo .exe) fica no <c>AutoProfileSwitcher</c>.
    /// </summary>
    public List<string>? MatchExes { get; set; }

    public Dictionary<string, string>? Buttons { get; set; }
    public Dictionary<string, AxisTransform>? Axes { get; set; }

    /// <summary>True se o perfil produz teclado/mouse (botao key:/mouse: ou eixo
    /// com mouse/keyNeg/keyPos). A UI usa pra marcar o perfil como "Teclado + mouse".</summary>
    public bool UsesKeyboardMouse =>
        (Buttons != null && Buttons.Values.Any(IsKbmTarget)) ||
        (Axes != null && Axes.Values.Any(a => a.Mouse != null || a.KeyNeg != null || a.KeyPos != null));

    private static bool IsKbmTarget(string target) =>
        target.StartsWith("key:", StringComparison.OrdinalIgnoreCase) ||
        target.StartsWith("mouse:", StringComparison.OrdinalIgnoreCase);

    public string? ResolveButton(string ds4Name) =>
        Buttons != null && Buttons.TryGetValue(ds4Name, out var v) ? v : null;

    public AxisTransform? ResolveAxis(string ds4Axis) =>
        Axes != null && Axes.TryGetValue(ds4Axis, out var v) ? v : null;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Profile Load(string path) => Parse(File.ReadAllText(path));

    public static Profile Parse(string json)
    {
        var profile = JsonSerializer.Deserialize<Profile>(json, JsonOpts)
            ?? throw new InvalidOperationException("Perfil JSON vazio ou invalido.");

        // Normaliza para lookup case-insensitive (JSON aceita "Cross" ou "cross").
        if (profile.Buttons != null)
            profile.Buttons = new Dictionary<string, string>(profile.Buttons, StringComparer.OrdinalIgnoreCase);
        if (profile.Axes != null)
            profile.Axes = new Dictionary<string, AxisTransform>(profile.Axes, StringComparer.OrdinalIgnoreCase);

        return profile;
    }
}

/// <summary>Transformacao de um eixo. Portado de poc/Profile.cs.</summary>
public sealed class AxisTransform
{
    public bool Invert { get; set; }
    public double Scale { get; set; } = 1.0;

    /// <summary>"x"|"y": desvia o eixo pra movimento de mouse (px/segundo na deflexao total).</summary>
    public string? Mouse { get; set; }
    public double Sensitivity { get; set; } = 800.0;

    /// <summary>stick -> teclado (ex.: WASD): tecla pressionada quando a deflexao passa do threshold.</summary>
    public string? KeyNeg { get; set; }
    public string? KeyPos { get; set; }
    public double Threshold { get; set; } = 0.5;
}
