using ControllerMapper.Core;

namespace ControllerMapper.Drivers;

/// <summary>
/// Implementacao de <see cref="IVirtualPad"/> sobre o ViGEmBus
/// (Nefarius.ViGEm.Client). Stub do scaffold: a logica real sera migrada de
/// poc/VirtualPad.cs. Existe agora so pra provar a fronteira Core -> Drivers
/// e o restore do pacote.
/// </summary>
public sealed class ViGEmVirtualPad : IVirtualPad
{
    public void Connect() =>
        throw new NotImplementedException("TODO: migrar de poc/VirtualPad.cs");

    public void Submit(in GamepadState state) =>
        throw new NotImplementedException("TODO: migrar de poc/VirtualPad.cs");

    public void Dispose() { }
}
