using System.Text.Json;

// =============================================================
//  Controller Mapper - POC
//  Modelo do perfil de remapeamento (exp 5).
//
//  Schema minimo do JSON:
//    {
//      "name": "swap-ab",
//      "description": "...",
//      "buttons": {                     // input DS4 -> output Xbox 360 (por nome)
//        "Cross":  "B",
//        "Circle": "A"
//      },
//      "axes": {                        // transforma o eixo de origem
//        "LeftStickY":  { "invert": true },
//        "RightStickX": { "scale": 0.5 }
//      }
//    }
//
//  Regras (validadas/aplicadas em RemapExp):
//    - O que NAO esta no perfil cai pro mapping padrao (default 1:1).
//    - 'invert' nas Axes e XOR com a inversao padrao do eixo (Y default
//      ja vem invertido por convencao HID->XInput); logo, 'invert: true'
//      em LeftStickY = eixo Y invertido DA PERSPECTIVA DO JOGO.
//    - 'scale' multiplica o valor final (clamp em -32767..+32767).
//    - Gatilhos L2/R2 NAO sao remapeados nesta POC (sempre L2->LT, R2->RT).
// =============================================================

internal sealed class Profile
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public Dictionary<string, string>? Buttons { get; set; }
    public Dictionary<string, AxisTransform>? Axes { get; set; }

    public string? ResolveButton(string ds4Name) =>
        Buttons != null && Buttons.TryGetValue(ds4Name, out var v) ? v : null;

    public AxisTransform? ResolveAxis(string ds4Axis) =>
        Axes != null && Axes.TryGetValue(ds4Axis, out var v) ? v : null;

    public static Profile Load(string path)
    {
        string json = File.ReadAllText(path);
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        var profile = JsonSerializer.Deserialize<Profile>(json, options)
            ?? throw new InvalidOperationException("Perfil JSON vazio ou invalido.");

        // Normaliza para lookup case-insensitive (JSON aceita "Cross" ou "cross").
        if (profile.Buttons != null)
            profile.Buttons = new Dictionary<string, string>(profile.Buttons, StringComparer.OrdinalIgnoreCase);
        if (profile.Axes != null)
            profile.Axes = new Dictionary<string, AxisTransform>(profile.Axes, StringComparer.OrdinalIgnoreCase);

        return profile;
    }
}

internal sealed class AxisTransform
{
    public bool Invert { get; set; }
    public double Scale { get; set; } = 1.0;
}
