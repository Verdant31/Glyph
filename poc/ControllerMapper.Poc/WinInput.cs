using System.Runtime.InteropServices;

// =============================================================
//  Controller Mapper - POC
//  Wrapper minimo de Win32 SendInput para o Experimento 6
//  (saida de teclado/mouse a partir do controle).
//
//  Usa SendInput (user32.dll) — a primitiva padrao do Windows para
//  injetar eventos de teclado e mouse. Mesma API que o AutoHotkey usa
//  no modo SendInput. Eventos entram no stream normal de input e sao
//  vistos por:
//    - Apps comuns (Notepad, Word, browser) — sempre.
//    - Jogos que usam GetMessage / GetAsyncKeyState — sempre.
//    - Jogos que usam Raw Input — NA MAIORIA DOS CASOS sim, porque o
//      Windows sintetiza os eventos no Raw Input stream tambem.
//
//  Caso de falha conhecido: alguns AAA / anti-cheats filtram pelo bit
//  LLMHF_INJECTED no LowLevelMouse/KeyboardHook ou olham o flag de
//  injected_event. Se acontecer, o plano B do roadmap e o driver
//  Interception (modo kernel) — fora do escopo do POC.
// =============================================================

internal static class WinInput
{
    // -------- P/Invoke --------
    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint uCode, uint uMapType);
    const uint MAPVK_VK_TO_VSC = 0x00;

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    static extern uint TimeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    static extern uint TimeEndPeriod(uint uPeriod);

    // Sobe a resolucao do timer do sistema pra ~1ms, pra Thread.Sleep curto valer de
    // verdade (sem isso dorme ~15ms). Usado pela thread emissora de mouse do RemapExp.
    // Sempre parear Begin/End — e estado global do processo.
    public static void BeginHighResTimer() => TimeBeginPeriod(1);
    public static void EndHighResTimer() => TimeEndPeriod(1);

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
        public uint type;
        public InputUnion data;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    const uint INPUT_MOUSE    = 0;
    const uint INPUT_KEYBOARD = 1;

    const uint KEYEVENTF_KEYUP        = 0x0002;
    const uint KEYEVENTF_SCANCODE     = 0x0008;
    const uint KEYEVENTF_EXTENDEDKEY  = 0x0001;

    const uint MOUSEEVENTF_MOVE        = 0x0001;
    const uint MOUSEEVENTF_LEFTDOWN    = 0x0002;
    const uint MOUSEEVENTF_LEFTUP      = 0x0004;
    const uint MOUSEEVENTF_RIGHTDOWN   = 0x0008;
    const uint MOUSEEVENTF_RIGHTUP     = 0x0010;
    const uint MOUSEEVENTF_MIDDLEDOWN  = 0x0020;
    const uint MOUSEEVENTF_MIDDLEUP    = 0x0040;
    const uint MOUSEEVENTF_XDOWN       = 0x0080;
    const uint MOUSEEVENTF_XUP         = 0x0100;

    const uint XBUTTON1 = 0x0001;
    const uint XBUTTON2 = 0x0002;

    static readonly int InputSize = Marshal.SizeOf<INPUT>();

    // -------- API publica do helper --------
    public static void SendKey(VirtualKey vk, bool keyDown)
    {
        // Envia VK + scancode. Sem o flag SCANCODE: a maioria dos jogos aceita
        // VK; e o scancode preenchido ajuda os que olham wScan tambem.
        ushort scan = (ushort)MapVirtualKey((uint)vk, MAPVK_VK_TO_VSC);
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            data = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)vk,
                    wScan = scan,
                    dwFlags = (keyDown ? 0u : KEYEVENTF_KEYUP)
                              | (IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0u),
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                }
            }
        };
        SendInput(1, new[] { input }, InputSize);
    }

    public static void SendMouseButton(MouseButton button, bool down)
    {
        uint flags;
        uint extra = 0;
        switch (button)
        {
            case MouseButton.Left:   flags = down ? MOUSEEVENTF_LEFTDOWN   : MOUSEEVENTF_LEFTUP;   break;
            case MouseButton.Right:  flags = down ? MOUSEEVENTF_RIGHTDOWN  : MOUSEEVENTF_RIGHTUP;  break;
            case MouseButton.Middle: flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
            case MouseButton.X1:     flags = down ? MOUSEEVENTF_XDOWN      : MOUSEEVENTF_XUP; extra = XBUTTON1; break;
            case MouseButton.X2:     flags = down ? MOUSEEVENTF_XDOWN      : MOUSEEVENTF_XUP; extra = XBUTTON2; break;
            default: return;
        }
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            data = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = 0, dy = 0,
                    mouseData = extra,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                }
            }
        };
        SendInput(1, new[] { input }, InputSize);
    }

    public static void MoveMouseRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            data = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = dx, dy = dy,
                    mouseData = 0,
                    dwFlags = MOUSEEVENTF_MOVE,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                }
            }
        };
        SendInput(1, new[] { input }, InputSize);
    }

    // Teclas que vivem fora do bloco principal (right-side modifiers,
    // setas, Insert/Delete/Home/End/PgUp/PgDn). O flag EXTENDED preserva
    // o comportamento real do hardware nesses casos.
    static bool IsExtendedKey(VirtualKey vk) => vk switch
    {
        VirtualKey.RAlt or VirtualKey.RCtrl
            or VirtualKey.Insert or VirtualKey.Delete
            or VirtualKey.Home   or VirtualKey.End
            or VirtualKey.PageUp or VirtualKey.PageDown
            or VirtualKey.Up     or VirtualKey.Down
            or VirtualKey.Left   or VirtualKey.Right => true,
        _ => false,
    };

    // -------- Tabelas de nomes (usadas pelo parser de perfil) --------
    public static readonly Dictionary<string, VirtualKey> KeyByName
        = new(StringComparer.OrdinalIgnoreCase);

    public static readonly Dictionary<string, MouseButton> MouseButtonByName
        = new(StringComparer.OrdinalIgnoreCase)
        {
            ["left"]   = MouseButton.Left,
            ["right"]  = MouseButton.Right,
            ["middle"] = MouseButton.Middle,
            ["x1"]     = MouseButton.X1,
            ["x2"]     = MouseButton.X2,
        };

    static WinInput()
    {
        // Letras e digitos
        for (char c = 'A'; c <= 'Z'; c++) KeyByName[c.ToString()] = (VirtualKey)c;
        for (char c = '0'; c <= '9'; c++) KeyByName[c.ToString()] = (VirtualKey)c;
        // F1..F12
        for (int i = 1; i <= 12; i++) KeyByName[$"F{i}"] = (VirtualKey)(0x70 + i - 1);

        // Nomes friendly comuns
        KeyByName["Space"]     = VirtualKey.Space;
        KeyByName["Enter"]     = VirtualKey.Enter;
        KeyByName["Return"]    = VirtualKey.Enter;
        KeyByName["Tab"]       = VirtualKey.Tab;
        KeyByName["Escape"]    = VirtualKey.Escape;
        KeyByName["Esc"]       = VirtualKey.Escape;
        KeyByName["Backspace"] = VirtualKey.Backspace;
        KeyByName["Delete"]    = VirtualKey.Delete;
        KeyByName["Del"]       = VirtualKey.Delete;
        KeyByName["Insert"]    = VirtualKey.Insert;
        KeyByName["Ins"]       = VirtualKey.Insert;
        KeyByName["Home"]      = VirtualKey.Home;
        KeyByName["End"]       = VirtualKey.End;
        KeyByName["PageUp"]    = VirtualKey.PageUp;
        KeyByName["PgUp"]      = VirtualKey.PageUp;
        KeyByName["PageDown"]  = VirtualKey.PageDown;
        KeyByName["PgDn"]      = VirtualKey.PageDown;
        KeyByName["Up"]        = VirtualKey.Up;
        KeyByName["Down"]      = VirtualKey.Down;
        KeyByName["Left"]      = VirtualKey.Left;
        KeyByName["Right"]     = VirtualKey.Right;
        KeyByName["Shift"]     = VirtualKey.Shift;
        KeyByName["Ctrl"]      = VirtualKey.Ctrl;
        KeyByName["Control"]   = VirtualKey.Ctrl;
        KeyByName["Alt"]       = VirtualKey.Alt;
        KeyByName["LShift"]    = VirtualKey.LShift;
        KeyByName["RShift"]    = VirtualKey.RShift;
        KeyByName["LCtrl"]     = VirtualKey.LCtrl;
        KeyByName["RCtrl"]     = VirtualKey.RCtrl;
        KeyByName["LAlt"]      = VirtualKey.LAlt;
        KeyByName["RAlt"]      = VirtualKey.RAlt;
    }
}

internal enum MouseButton { Left, Right, Middle, X1, X2 }

// Subconjunto dos virtual key codes do Win32. Suficiente pra cobrir
// jogos comuns (WASD, Space, modifiers, setas, F-keys, alfanumericos).
internal enum VirtualKey : ushort
{
    Backspace = 0x08,
    Tab       = 0x09,
    Enter     = 0x0D,
    Shift     = 0x10,
    Ctrl      = 0x11,
    Alt       = 0x12,
    Pause     = 0x13,
    CapsLock  = 0x14,
    Escape    = 0x1B,
    Space     = 0x20,
    PageUp    = 0x21,
    PageDown  = 0x22,
    End       = 0x23,
    Home      = 0x24,
    Left      = 0x25,
    Up        = 0x26,
    Right     = 0x27,
    Down      = 0x28,
    Insert    = 0x2D,
    Delete    = 0x2E,

    D0 = 0x30, D1, D2, D3, D4, D5, D6, D7, D8, D9,

    A = 0x41, B, C, D, E, F, G, H, I, J, K, L, M,
    N, O, P, Q, R, S, T, U, V, W, X, Y, Z,

    F1 = 0x70, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,

    LShift = 0xA0,
    RShift = 0xA1,
    LCtrl  = 0xA2,
    RCtrl  = 0xA3,
    LAlt   = 0xA4,
    RAlt   = 0xA5,
}
