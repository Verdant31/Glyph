using System.Runtime.InteropServices;
using ControllerMapper.Core;

namespace ControllerMapper.Drivers;

/// <summary>
/// Leitor via API XInput (xinput1_4.dll): cobre qualquer controle XInput —
/// Xbox e o 8BitDo em modo X. Estado ja normalizado pela propria API
/// (sticks short, gatilhos independentes, botoes nomeados). Portado de
/// poc/Program.cs (RunXInput).
///
/// Nota: XInput nao bloqueia (e polling), entao TryReadState faz um sleep
/// curto pra nao girar a CPU a 100%.
/// </summary>
public sealed class XInputController : IPhysicalController
{
    // Deadzones radiais recomendadas pela Microsoft.
    private const float LeftDeadzone = 7849f;
    private const float RightDeadzone = 8689f;

    private int _slot = -1;

    public void Open()
    {
        for (int i = 0; i < 4; i++)
        {
            var probe = default(XINPUT_STATE);
            if (XInputGetState(i, ref probe) == 0) { _slot = i; return; }
        }
        throw new InvalidOperationException(
            "Nenhum controle XInput conectado (no 8BitDo: ligue em modo X, normalmente START+X).");
    }

    public bool TryReadState(out PhysicalState state)
    {
        state = default;
        if (_slot < 0) return false;

        var raw = default(XINPUT_STATE);
        if (XInputGetState(_slot, ref raw) != 0)
        {
            _slot = -1; // desconectou
            return false;
        }

        state = Map(raw.Gamepad);
        Thread.Sleep(1); // pacing do polling (~1 kHz)
        return true;
    }

    public void Dispose() { /* XInput nao mantem handle */ }

    /// <summary>True se ha algum controle XInput conectado (qualquer slot 0-3).</summary>
    public static bool AnyConnected()
    {
        for (int i = 0; i < 4; i++)
        {
            var probe = default(XINPUT_STATE);
            if (XInputGetState(i, ref probe) == 0) return true;
        }
        return false;
    }

    private static PhysicalState Map(XINPUT_GAMEPAD g)
    {
        var (lx, ly) = Stick(g.sThumbLX, g.sThumbLY, LeftDeadzone);
        var (rx, ry) = Stick(g.sThumbRX, g.sThumbRY, RightDeadzone);

        var s = new PhysicalState
        {
            LeftStickX = lx,
            LeftStickY = ly,
            RightStickX = rx,
            RightStickY = ry,
            LeftTrigger = g.bLeftTrigger / 255f,
            RightTrigger = g.bRightTrigger / 255f,
        };

        // wButtons (layout Xbox) -> PhysicalButtons (rotulo DS4, por posicao).
        var w = g.wButtons;
        var b = PhysicalButtons.None;
        if ((w & 0x1000) != 0) b |= PhysicalButtons.Cross;     // A (sul)
        if ((w & 0x2000) != 0) b |= PhysicalButtons.Circle;    // B (leste)
        if ((w & 0x4000) != 0) b |= PhysicalButtons.Square;    // X (oeste)
        if ((w & 0x8000) != 0) b |= PhysicalButtons.Triangle;  // Y (norte)
        if ((w & 0x0100) != 0) b |= PhysicalButtons.L1;        // LB
        if ((w & 0x0200) != 0) b |= PhysicalButtons.R1;        // RB
        if ((w & 0x0020) != 0) b |= PhysicalButtons.Share;     // Back
        if ((w & 0x0010) != 0) b |= PhysicalButtons.Options;   // Start
        if ((w & 0x0040) != 0) b |= PhysicalButtons.L3;
        if ((w & 0x0080) != 0) b |= PhysicalButtons.R3;
        if ((w & 0x0001) != 0) b |= PhysicalButtons.DpadUp;
        if ((w & 0x0002) != 0) b |= PhysicalButtons.DpadDown;
        if ((w & 0x0004) != 0) b |= PhysicalButtons.DpadLeft;
        if ((w & 0x0008) != 0) b |= PhysicalButtons.DpadRight;
        s.Buttons = b;

        return s;
    }

    // Deadzone radial; saida em [-1,1] na orientacao crua do PhysicalState
    // (cima/esquerda = negativo). XInput tem Y pra cima = positivo, entao Y e invertido.
    private static (float x, float y) Stick(short rawX, short rawY, float deadzone)
    {
        float x = rawX, y = rawY;
        if (MathF.Sqrt(x * x + y * y) < deadzone) return (0f, 0f);
        float nx = Math.Clamp(x / 32767f, -1f, 1f);
        float ny = Math.Clamp(y / 32767f, -1f, 1f);
        return (nx, -ny);
    }

    // -------- P/Invoke XInput --------
    [DllImport("xinput1_4.dll")]
    private static extern int XInputGetState(int dwUserIndex, ref XINPUT_STATE pState);

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }
}
