namespace ControllerMapper.Core;

/// <summary>
/// Engine de remapeamento puro (sem Windows): recebe um <see cref="PhysicalState"/>
/// normalizado, aplica o perfil ativo e empurra o resultado pro pad virtual
/// (<see cref="IVirtualPad"/>) e pra teclado/mouse (<see cref="IKeyboardMouseSink"/>).
///
/// Portado de poc/RemapExp.cs (ApplyProfile + edge detection + eixos), mas
/// separado do HID/ViGEm/SendInput. O estado de edge detection e a velocidade
/// de mouse vivem na instancia (uma por sessao de remap).
/// </summary>
public sealed class RemapEngine
{
    private readonly Profile _profile;

    // Edge detection (teclas/mouse precisam de down na transicao e up na volta).
    private readonly HashSet<VirtualKey> _previousKeys = new();
    private readonly HashSet<MouseButton> _previousMouseBtns = new();

    // Buffers reusados por frame pra nao alocar no hot path.
    private readonly HashSet<VirtualKey> _keys = new();
    private readonly HashSet<MouseButton> _mouse = new();

    // Velocidade-alvo do mouse (px/segundo), escrita por Process e consumida por
    // EmitMouseStep (chamado numa cadencia fixa pelo runtime). _accum guarda a
    // fracao de pixel retida entre passos.
    private double _mouseVelX, _mouseVelY;
    private double _mouseAccumX, _mouseAccumY;

    // Quanto de curso do gatilho conta como "apertado" quando ele e remapeado pra
    // um botao/tecla/mouse (meia-pull). So vale pro modo digital; o passthrough
    // analogico (sem remap) ignora isso.
    private const float TriggerThreshold = 0.5f;

    public RemapEngine(Profile profile) => _profile = profile;

    public Profile Profile => _profile;

    /// <summary>True se algum eixo do perfil desvia pra mouse (o runtime so sobe a thread de mouse se sim).</summary>
    public bool UsesMouse => _profile.Axes?.Values.Any(t => t.Mouse != null) == true;

    // =========================================================
    //  Aplica o perfil a um frame: pad + teclado/mouse
    // =========================================================
    public void Process(in PhysicalState input, IVirtualPad pad, IKeyboardMouseSink km)
    {
        var x360 = GamepadButtons.None;
        _keys.Clear();
        _mouse.Clear();

        // -------- Botoes: input DS4 -> alvo do perfil (ou default) --------
        foreach (var (flag, name) in PhysicalButtonList)
        {
            if ((input.Buttons & flag) == 0) continue;
            string target = _profile.ResolveButton(name) ?? DefaultButtonMap[name];
            DispatchButtonTarget(target, ref x360, _keys, _mouse);
        }

        // -------- Eixos: keys OU mouse OU pad (mutuamente exclusivos por eixo) --------
        // Y default invertido (convencao HID->XInput: cima = positivo no pad).
        float lx = ResolveAxis("LeftStickX",  input.LeftStickX,  defaultInvert: false, _keys);
        float ly = ResolveAxis("LeftStickY",  input.LeftStickY,  defaultInvert: true,  _keys);
        float rx = ResolveAxis("RightStickX", input.RightStickX, defaultInvert: false, _keys);
        float ry = ResolveAxis("RightStickY", input.RightStickY, defaultInvert: true,  _keys);

        // -------- Gatilhos: passthrough analogico OU botao digital (por threshold) --------
        // Sem remap no perfil: o gatilho vai direto pro gatilho virtual (L2->LT, R2->RT).
        // Com remap: vira um "toque" — apertado >= TriggerThreshold dispara o alvo
        // (botao/tecla/mouse) e o gatilho virtual zera (foi repropósito).
        float lt = ResolveTrigger("L2", input.LeftTrigger, ref x360, _keys, _mouse);
        float rt = ResolveTrigger("R2", input.RightTrigger, ref x360, _keys, _mouse);

        // -------- Push pad (idempotente, sem edge detection) --------
        pad.Submit(new GamepadState
        {
            Buttons = x360,
            LeftStickX = lx,
            LeftStickY = ly,
            RightStickX = rx,
            RightStickY = ry,
            LeftTrigger = lt,
            RightTrigger = rt,
        });

        // -------- Push teclado/mouse (edge-detected) --------
        EmitKeyEdges(_keys, km);
        EmitMouseButtonEdges(_mouse, km);

        // (movimento de mouse sai em EmitMouseStep, na cadencia do runtime)
    }

    // Despacha um target de botao pro canal certo (pad / tecla / clique).
    private static void DispatchButtonTarget(string target,
        ref GamepadButtons x360, HashSet<VirtualKey> keys, HashSet<MouseButton> mouse)
    {
        if (target.StartsWith("key:", StringComparison.OrdinalIgnoreCase))
        {
            if (KeyNames.KeyByName.TryGetValue(target[4..], out var vk)) keys.Add(vk);
        }
        else if (target.StartsWith("mouse:", StringComparison.OrdinalIgnoreCase))
        {
            if (KeyNames.MouseButtonByName.TryGetValue(target[6..], out var mb)) mouse.Add(mb);
        }
        else if (X360ButtonByName.TryGetValue(target, out var btn))
        {
            x360 |= btn;
        }
    }

    // Para um eixo: keys (prioridade) -> mouse -> pad. Retorna o valor do pad
    // em [-1, 1] (0 quando o eixo foi desviado pra tecla/mouse).
    private float ResolveAxis(string axisName, float n, bool defaultInvert, HashSet<VirtualKey> keys)
    {
        var t = _profile.ResolveAxis(axisName);

        // stick -> teclado (WASD). Sem default-invert; so o invert do perfil.
        if (t?.KeyNeg != null || t?.KeyPos != null)
        {
            double norm = t!.Invert ? -n : n;
            double thr = t.Threshold > 0 ? t.Threshold : 0.5;
            if (norm <= -thr && t.KeyNeg != null && KeyNames.KeyByName.TryGetValue(t.KeyNeg, out var vkNeg))
                keys.Add(vkNeg);
            if (norm >= thr && t.KeyPos != null && KeyNames.KeyByName.TryGetValue(t.KeyPos, out var vkPos))
                keys.Add(vkPos);
            return 0f;
        }

        // stick -> mouse. Sem default-invert: stick pra cima (norm negativo) ->
        // cursor pra cima. Atualiza a velocidade-alvo; o movimento sai na cadencia fixa.
        if (t?.Mouse != null)
        {
            double norm = t.Invert ? -n : n;
            double vel = norm * t.Sensitivity;
            if (t.Mouse.Equals("x", StringComparison.OrdinalIgnoreCase)) _mouseVelX = vel;
            else if (t.Mouse.Equals("y", StringComparison.OrdinalIgnoreCase)) _mouseVelY = vel;
            return 0f;
        }

        // stick -> pad. invert final = default XOR perfil; scale com clamp em [-1,1].
        bool finalInvert = defaultInvert ^ (t?.Invert ?? false);
        double v = finalInvert ? -n : n;
        v *= t?.Scale ?? 1.0;
        if (v > 1) v = 1;
        if (v < -1) v = -1;
        return (float)v;
    }

    // Gatilho -> passthrough analogico (sem remap) ou botao digital por threshold.
    private float ResolveTrigger(string name, float value,
        ref GamepadButtons x360, HashSet<VirtualKey> keys, HashSet<MouseButton> mouse)
    {
        var target = _profile.ResolveButton(name);
        if (target == null) return value;                  // sem remap: L2->LT / R2->RT
        if (value >= TriggerThreshold) DispatchButtonTarget(target, ref x360, keys, mouse);
        return 0f;                                         // repropósito: nao alimenta o gatilho virtual
    }

    private void EmitKeyEdges(HashSet<VirtualKey> nowPressed, IKeyboardMouseSink km)
    {
        foreach (var vk in nowPressed)
            if (!_previousKeys.Contains(vk)) km.SendKey(vk, down: true);
        foreach (var vk in _previousKeys)
            if (!nowPressed.Contains(vk)) km.SendKey(vk, down: false);

        _previousKeys.Clear();
        _previousKeys.UnionWith(nowPressed);
    }

    private void EmitMouseButtonEdges(HashSet<MouseButton> nowPressed, IKeyboardMouseSink km)
    {
        foreach (var mb in nowPressed)
            if (!_previousMouseBtns.Contains(mb)) km.SendMouseButton(mb, down: true);
        foreach (var mb in _previousMouseBtns)
            if (!nowPressed.Contains(mb)) km.SendMouseButton(mb, down: false);

        _previousMouseBtns.Clear();
        _previousMouseBtns.UnionWith(nowPressed);
    }

    // =========================================================
    //  Mouse: emissor de cadencia fixa (chamado pelo runtime)
    // =========================================================
    /// <summary>
    /// Avanca o cursor por (velocidade * dt), retendo a fracao de pixel. Chamado
    /// numa thread de cadencia fixa pelo runtime — desacoplar da taxa de report e
    /// o que deixa a camera suave no Bluetooth. dt em segundos.
    /// </summary>
    public void EmitMouseStep(double dt, IKeyboardMouseSink km)
    {
        if (dt > 0.05) dt = 0.05; // clamp: se a thread atrasou (GC), evita salto
        _mouseAccumX += _mouseVelX * dt;
        _mouseAccumY += _mouseVelY * dt;
        int dx = (int)_mouseAccumX; _mouseAccumX -= dx;
        int dy = (int)_mouseAccumY; _mouseAccumY -= dy;
        if (dx != 0 || dy != 0) km.MoveMouseRelative(dx, dy);
    }

    /// <summary>Zera o movimento de mouse (quando os reports somem ou na saida).</summary>
    public void StopMouse()
    {
        _mouseVelX = _mouseVelY = 0;
        _mouseAccumX = _mouseAccumY = 0;
    }

    /// <summary>Solta toda tecla/clique segurado (Ctrl+C, stall, shutdown).</summary>
    public void ReleaseAllHeld(IKeyboardMouseSink km)
    {
        foreach (var vk in _previousKeys) km.SendKey(vk, down: false);
        _previousKeys.Clear();
        foreach (var mb in _previousMouseBtns) km.SendMouseButton(mb, down: false);
        _previousMouseBtns.Clear();
    }

    // =========================================================
    //  Validacao: avisos, nunca lanca (espelha ValidateProfileAndWarn da POC)
    // =========================================================
    public IReadOnlyList<string> Validate() => Validate(_profile);

    public static IReadOnlyList<string> Validate(Profile profile)
    {
        var warnings = new List<string>();

        if (profile.Buttons != null)
        {
            foreach (var (ds4Name, target) in profile.Buttons)
            {
                if (!DefaultButtonMap.ContainsKey(ds4Name) && !IsTriggerInput(ds4Name))
                {
                    warnings.Add($"entrada DS4 desconhecida no perfil: '{ds4Name}' (sera ignorada)");
                    continue;
                }

                if (target.StartsWith("key:", StringComparison.OrdinalIgnoreCase))
                {
                    string name = target[4..];
                    if (!KeyNames.KeyByName.ContainsKey(name))
                        warnings.Add($"tecla desconhecida: 'key:{name}' (entrada '{ds4Name}' nao tera efeito)");
                }
                else if (target.StartsWith("mouse:", StringComparison.OrdinalIgnoreCase))
                {
                    string name = target[6..];
                    if (!KeyNames.MouseButtonByName.ContainsKey(name))
                        warnings.Add($"botao de mouse desconhecido: 'mouse:{name}' (entrada '{ds4Name}' nao tera efeito)");
                }
                else if (!X360ButtonByName.ContainsKey(target))
                {
                    warnings.Add($"saida desconhecida: '{target}' (entrada '{ds4Name}' nao tera efeito; use 'key:' ou 'mouse:' pra KB/M)");
                }
            }
        }

        if (profile.Axes != null)
        {
            foreach (var (axisName, t) in profile.Axes)
            {
                if (axisName is not ("LeftStickX" or "LeftStickY" or "RightStickX" or "RightStickY"))
                {
                    warnings.Add($"eixo desconhecido no perfil: '{axisName}' (sera ignorado)");
                    continue;
                }
                if (t.Mouse != null
                    && !t.Mouse.Equals("x", StringComparison.OrdinalIgnoreCase)
                    && !t.Mouse.Equals("y", StringComparison.OrdinalIgnoreCase))
                    warnings.Add($"eixo '{axisName}' tem mouse='{t.Mouse}' invalido (use 'x' ou 'y'); eixo nao tera efeito");
                if (t.KeyNeg != null && !KeyNames.KeyByName.ContainsKey(t.KeyNeg))
                    warnings.Add($"eixo '{axisName}' tem keyNeg='{t.KeyNeg}' desconhecida (sera ignorada)");
                if (t.KeyPos != null && !KeyNames.KeyByName.ContainsKey(t.KeyPos))
                    warnings.Add($"eixo '{axisName}' tem keyPos='{t.KeyPos}' desconhecida (sera ignorada)");
            }
        }

        return warnings;
    }

    // Gatilhos analogicos: viram entradas de botao validas quando remapeados (L2/R2).
    private static bool IsTriggerInput(string name) =>
        name.Equals("L2", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("R2", StringComparison.OrdinalIgnoreCase);

    // =========================================================
    //  Tabelas de mapping (portadas de poc/RemapExp.cs)
    // =========================================================
    // Cada botao fisico + seu nome no schema do perfil.
    private static readonly (PhysicalButtons flag, string name)[] PhysicalButtonList =
    {
        (PhysicalButtons.Square,    "Square"),
        (PhysicalButtons.Cross,     "Cross"),
        (PhysicalButtons.Circle,    "Circle"),
        (PhysicalButtons.Triangle,  "Triangle"),
        (PhysicalButtons.L1,        "L1"),
        (PhysicalButtons.R1,        "R1"),
        (PhysicalButtons.Share,     "Share"),
        (PhysicalButtons.Options,   "Options"),
        (PhysicalButtons.L3,        "L3"),
        (PhysicalButtons.R3,        "R3"),
        (PhysicalButtons.PS,        "PS"),
        (PhysicalButtons.DpadUp,    "DPadUp"),
        (PhysicalButtons.DpadRight, "DPadRight"),
        (PhysicalButtons.DpadDown,  "DPadDown"),
        (PhysicalButtons.DpadLeft,  "DPadLeft"),
    };

    // DS4 (rotulo fisico) -> nome de saida (schema). Default 1:1 por posicao.
    private static readonly Dictionary<string, string> DefaultButtonMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Square"]    = "X",
        ["Cross"]     = "A",
        ["Circle"]    = "B",
        ["Triangle"]  = "Y",
        ["L1"]        = "LB",
        ["R1"]        = "RB",
        ["Share"]     = "Back",
        ["Options"]   = "Start",
        ["L3"]        = "LeftThumb",
        ["R3"]        = "RightThumb",
        ["PS"]        = "Guide",
        ["DPadUp"]    = "DPadUp",
        ["DPadRight"] = "DPadRight",
        ["DPadDown"]  = "DPadDown",
        ["DPadLeft"]  = "DPadLeft",
    };

    // Nome de saida (schema) -> bit do GamepadState. O driver ViGEm traduz depois.
    private static readonly Dictionary<string, GamepadButtons> X360ButtonByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"]          = GamepadButtons.A,
        ["B"]          = GamepadButtons.B,
        ["X"]          = GamepadButtons.X,
        ["Y"]          = GamepadButtons.Y,
        ["LB"]         = GamepadButtons.LeftBumper,
        ["RB"]         = GamepadButtons.RightBumper,
        ["Back"]       = GamepadButtons.Back,
        ["Start"]      = GamepadButtons.Start,
        ["LeftThumb"]  = GamepadButtons.LeftThumb,
        ["RightThumb"] = GamepadButtons.RightThumb,
        ["Guide"]      = GamepadButtons.Guide,
        ["DPadUp"]     = GamepadButtons.DpadUp,
        ["DPadDown"]   = GamepadButtons.DpadDown,
        ["DPadLeft"]   = GamepadButtons.DpadLeft,
        ["DPadRight"]  = GamepadButtons.DpadRight,
    };
}
