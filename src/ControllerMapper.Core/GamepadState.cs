namespace ControllerMapper.Core;

/// <summary>
/// Estado normalizado de um gamepad: a saida do engine de remapeamento que
/// alimenta o <see cref="IVirtualPad"/>. Eixos em [-1, 1], gatilhos em [0, 1].
/// Placeholder do scaffold — sera expandido na migracao do engine (ver
/// poc/RemapExp.cs e poc/VirtualPad.cs).
/// </summary>
public struct GamepadState
{
    public float LeftStickX;
    public float LeftStickY;
    public float RightStickX;
    public float RightStickY;
    public float LeftTrigger;
    public float RightTrigger;
    public GamepadButtons Buttons;
}

/// <summary>Botoes digitais de um gamepad (layout Xbox).</summary>
[Flags]
public enum GamepadButtons
{
    None = 0,
    A = 1 << 0,
    B = 1 << 1,
    X = 1 << 2,
    Y = 1 << 3,
    LeftBumper = 1 << 4,
    RightBumper = 1 << 5,
    Back = 1 << 6,
    Start = 1 << 7,
    LeftThumb = 1 << 8,
    RightThumb = 1 << 9,
    DpadUp = 1 << 10,
    DpadDown = 1 << 11,
    DpadLeft = 1 << 12,
    DpadRight = 1 << 13,
    Guide = 1 << 14,
}
