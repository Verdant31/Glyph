namespace ControllerMapper.Core;

/// <summary>
/// Tabelas de nome -> tecla/botao de mouse usadas pelo parser de perfil
/// (targets "key:Space", "mouse:left", e os keyNeg/keyPos dos eixos).
/// Portado de poc/WinInput.cs; e logica pura (so nomes), sem Win32.
/// </summary>
public static class KeyNames
{
    public static readonly IReadOnlyDictionary<string, VirtualKey> KeyByName;
    public static readonly IReadOnlyDictionary<string, MouseButton> MouseButtonByName;

    static KeyNames()
    {
        var keys = new Dictionary<string, VirtualKey>(StringComparer.OrdinalIgnoreCase);

        // Letras e digitos
        for (char c = 'A'; c <= 'Z'; c++) keys[c.ToString()] = (VirtualKey)c;
        for (char c = '0'; c <= '9'; c++) keys[c.ToString()] = (VirtualKey)c;
        // F1..F12
        for (int i = 1; i <= 12; i++) keys[$"F{i}"] = (VirtualKey)(0x70 + i - 1);

        // Nomes friendly comuns
        keys["Space"]     = VirtualKey.Space;
        keys["Enter"]     = VirtualKey.Enter;
        keys["Return"]    = VirtualKey.Enter;
        keys["Tab"]       = VirtualKey.Tab;
        keys["Escape"]    = VirtualKey.Escape;
        keys["Esc"]       = VirtualKey.Escape;
        keys["Backspace"] = VirtualKey.Backspace;
        keys["Delete"]    = VirtualKey.Delete;
        keys["Del"]       = VirtualKey.Delete;
        keys["Insert"]    = VirtualKey.Insert;
        keys["Ins"]       = VirtualKey.Insert;
        keys["Home"]      = VirtualKey.Home;
        keys["End"]       = VirtualKey.End;
        keys["PageUp"]    = VirtualKey.PageUp;
        keys["PgUp"]      = VirtualKey.PageUp;
        keys["PageDown"]  = VirtualKey.PageDown;
        keys["PgDn"]      = VirtualKey.PageDown;
        keys["Up"]        = VirtualKey.Up;
        keys["Down"]      = VirtualKey.Down;
        keys["Left"]      = VirtualKey.Left;
        keys["Right"]     = VirtualKey.Right;
        keys["Shift"]     = VirtualKey.Shift;
        keys["Ctrl"]      = VirtualKey.Ctrl;
        keys["Control"]   = VirtualKey.Ctrl;
        keys["Alt"]       = VirtualKey.Alt;
        keys["LShift"]    = VirtualKey.LShift;
        keys["RShift"]    = VirtualKey.RShift;
        keys["LCtrl"]     = VirtualKey.LCtrl;
        keys["RCtrl"]     = VirtualKey.RCtrl;
        keys["LAlt"]      = VirtualKey.LAlt;
        keys["RAlt"]      = VirtualKey.RAlt;

        KeyByName = keys;

        MouseButtonByName = new Dictionary<string, MouseButton>(StringComparer.OrdinalIgnoreCase)
        {
            ["left"]   = MouseButton.Left,
            ["right"]  = MouseButton.Right,
            ["middle"] = MouseButton.Middle,
            ["x1"]     = MouseButton.X1,
            ["x2"]     = MouseButton.X2,
        };
    }
}
