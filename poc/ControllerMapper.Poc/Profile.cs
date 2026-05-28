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
//        "RightStickX": { "scale": 0.5 },
//        // Exp 6: desvia o eixo pra mouse (ignora o output X360 dele)
//        "RightStickY": { "mouse": "y", "sensitivity": 8 },
//        // Exp 7: desvia o eixo pra teclas (WASD): keyNeg dispara quando o
//        // eixo passa do threshold pro lado negativo (X-=esquerda, Y-=cima);
//        // keyPos pro lado positivo (X+=direita, Y+=baixo).
//        "LeftStickX":  { "keyNeg": "A", "keyPos": "D" },
//        "LeftStickY":  { "keyNeg": "W", "keyPos": "S" }
//      }
//    }
//
//  Targets de botao (exp 6 adiciona prefixos):
//    "A", "B", "X", "Y", "LB", "RB", ... -> botao Xbox 360 (sem prefixo)
//    "key:<Name>"   -> tecla via SendInput (ver WinInput.KeyByName)
//    "mouse:<btn>"  -> clique de mouse (left/right/middle/x1/x2)
//
//  Regras (validadas/aplicadas em RemapExp):
//    - O que NAO esta no perfil cai pro mapping padrao (default 1:1).
//    - 'invert' nas Axes e XOR com a inversao padrao do eixo (Y default
//      ja vem invertido por convencao HID->XInput); logo, 'invert: true'
//      em LeftStickY = eixo Y invertido DA PERSPECTIVA DO JOGO.
//    - 'scale' multiplica o valor final (clamp em -32767..+32767).
//    - 'mouse' (exp 6) desvia o eixo do output X360 pra movimento de mouse:
//      "x" ou "y", sensitivity em pixels por unidade-de-stick por tick.
//    - 'keyNeg'/'keyPos' (exp 7) desviam o eixo pro teclado: a tecla fica
//      pressionada enquanto |deflexao normalizada| > threshold (default 0.5)
//      no lado correspondente. Edge-detected como os botoes->tecla. Tem
//      prioridade sobre 'mouse', e ambos silenciam o output X360 do eixo.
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

    // Exp 6: se presente ("x" ou "y"), desvia esse eixo pra movimento de
    // mouse (e o output X360 desse eixo vira 0). Sensitivity = PX POR SEGUNDO
    // em deflexao total do stick. O movimento e baseado em tempo e sai numa thread
    // de cadencia fixa, entao a velocidade independe da taxa de report do DS4.
    public string? Mouse { get; set; }
    public double Sensitivity { get; set; } = 800.0;

    // Exp 7: stick -> teclado (ex.: WASD). Se KeyNeg/KeyPos presentes, o eixo
    // vira duas teclas digitais em vez de eixo analogico: KeyNeg fica
    // pressionada enquanto a deflexao normalizada <= -Threshold (X-=esquerda,
    // Y-=cima) e KeyPos enquanto >= +Threshold (X+=direita, Y+=baixo). Os nomes
    // seguem WinInput.KeyByName. Silencia o output X360 do eixo (igual ao mouse)
    // e tem prioridade sobre Mouse se ambos forem definidos no mesmo eixo.
    public string? KeyNeg { get; set; }
    public string? KeyPos { get; set; }
    public double Threshold { get; set; } = 0.5;
}
