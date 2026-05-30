namespace ControllerMapper.Core;

/// <summary>
/// Abstracao da saida de gamepad virtual. O Core so conhece esta interface;
/// a implementacao concreta (ViGEmBus hoje) vive em ControllerMapper.Drivers.
/// Esse limite isola o projeto do ViGEmBus arquivado — trocar de backend nao
/// toca no engine (ver docs/ARCHITECTURE.md secao 7.1 e docs/adr/0001).
/// </summary>
public interface IVirtualPad : IDisposable
{
    /// <summary>Conecta o dispositivo virtual ao sistema (passa a aparecer no joy.cpl).</summary>
    void Connect();

    /// <summary>Envia o estado atual pro dispositivo virtual.</summary>
    void Submit(in GamepadState state);
}
