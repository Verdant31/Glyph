namespace ControllerMapper.Core;

/// <summary>
/// Estado fisico normalizado de um controle, ja independente do hardware: a
/// saida do leitor (ex.: o DS4 reader em ControllerMapper.Drivers) e a entrada
/// do <see cref="RemapEngine"/>. Os sticks vem em [-1, 1] na orientacao crua
/// (negativo = cima/esquerda, positivo = baixo/direita) com deadzone e
/// calibracao de centro JA aplicadas pelo leitor; gatilhos em [0, 1].
/// </summary>
public struct PhysicalState
{
    public PhysicalButtons Buttons;
    public float LeftStickX;
    public float LeftStickY;
    public float RightStickX;
    public float RightStickY;
    public float LeftTrigger;
    public float RightTrigger;
}

/// <summary>Botoes fisicos pelo rotulo do DS4 (o schema do perfil usa esses nomes).</summary>
[Flags]
public enum PhysicalButtons
{
    None = 0,
    Square = 1 << 0,
    Cross = 1 << 1,
    Circle = 1 << 2,
    Triangle = 1 << 3,
    L1 = 1 << 4,
    R1 = 1 << 5,
    Share = 1 << 6,
    Options = 1 << 7,
    L3 = 1 << 8,
    R3 = 1 << 9,
    PS = 1 << 10,
    DpadUp = 1 << 11,
    DpadRight = 1 << 12,
    DpadDown = 1 << 13,
    DpadLeft = 1 << 14,
}
