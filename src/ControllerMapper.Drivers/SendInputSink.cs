using System.Runtime.InteropServices;
using ControllerMapper.Core;

namespace ControllerMapper.Drivers;

/// <summary>
/// <see cref="IKeyboardMouseSink"/> via Win32 SendInput (user32). Portado de
/// poc/WinInput.cs — injeta teclas e eventos de mouse no stream normal de input.
/// Visto por apps comuns e pela maioria dos jogos (inclusive Raw Input);
/// alguns AAA/anti-cheat filtram o bit injected (plano B: driver Interception).
/// </summary>
public sealed class SendInputSink : IKeyboardMouseSink
{
    public void SendKey(VirtualKey key, bool down)
    {
        // VK + scancode. Sem o flag SCANCODE puro: a maioria dos jogos aceita VK,
        // e o scancode preenchido ajuda os que olham wScan.
        ushort scan = (ushort)MapVirtualKey((uint)key, MAPVK_VK_TO_VSC);
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            data = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)key,
                    wScan = scan,
                    dwFlags = (down ? 0u : KEYEVENTF_KEYUP)
                              | (IsExtendedKey(key) ? KEYEVENTF_EXTENDEDKEY : 0u),
                }
            }
        };
        SendInput(1, new[] { input }, InputSize);
    }

    public void SendMouseButton(MouseButton button, bool down)
    {
        uint flags;
        uint extra = 0;
        switch (button)
        {
            case MouseButton.Left:   flags = down ? MOUSEEVENTF_LEFTDOWN   : MOUSEEVENTF_LEFTUP;   break;
            case MouseButton.Right:  flags = down ? MOUSEEVENTF_RIGHTDOWN  : MOUSEEVENTF_RIGHTUP;  break;
            case MouseButton.Middle: flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
            case MouseButton.X1:     flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; extra = XBUTTON1; break;
            case MouseButton.X2:     flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; extra = XBUTTON2; break;
            default: return;
        }
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            data = new InputUnion { mi = new MOUSEINPUT { mouseData = extra, dwFlags = flags } }
        };
        SendInput(1, new[] { input }, InputSize);
    }

    public void MoveMouseRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            data = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE } }
        };
        SendInput(1, new[] { input }, InputSize);
    }

    // Teclas fora do bloco principal (modifiers da direita, setas, nav). O flag
    // EXTENDED preserva o comportamento real do hardware nesses casos.
    private static bool IsExtendedKey(VirtualKey vk) => vk switch
    {
        VirtualKey.RAlt or VirtualKey.RCtrl
            or VirtualKey.Insert or VirtualKey.Delete
            or VirtualKey.Home or VirtualKey.End
            or VirtualKey.PageUp or VirtualKey.PageDown
            or VirtualKey.Up or VirtualKey.Down
            or VirtualKey.Left or VirtualKey.Right => true,
        _ => false,
    };

    // -------- P/Invoke --------
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    private const uint MAPVK_VK_TO_VSC = 0x00;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080, MOUSEEVENTF_XUP = 0x0100;
    private const uint XBUTTON1 = 0x0001, XBUTTON2 = 0x0002;

    private static readonly int InputSize = Marshal.SizeOf<INPUT>();
}
