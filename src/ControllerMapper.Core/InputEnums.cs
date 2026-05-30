namespace ControllerMapper.Core;

/// <summary>Botoes de mouse que o engine pode emitir (via IKeyboardMouseSink).</summary>
public enum MouseButton { Left, Right, Middle, X1, X2 }

/// <summary>
/// Subconjunto dos virtual key codes do Win32, suficiente pra cobrir jogos
/// comuns (WASD, Space, modifiers, setas, F-keys, alfanumericos). Os valores
/// batem com os VKs reais pra a camada de saida (SendInput) usar direto.
/// </summary>
public enum VirtualKey : ushort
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
