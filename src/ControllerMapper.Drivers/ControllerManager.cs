using ControllerMapper.Core;
using HidSharp;

namespace ControllerMapper.Drivers;

/// <summary>
/// Controle detectado: o leitor a usar + se/como ocultar o fisico.
/// <see cref="HideTarget"/> null = controle XInput, que o HidHide nao consegue
/// ocultar (input dobrado na saida de pad virtual — limite da plataforma).
/// </summary>
public sealed record DetectedController(
    string Name,
    IPhysicalController Reader,
    (ushort vid, ushort pid)? HideTarget,
    string? Advice = null);

/// <summary>
/// Detecta o controle conectado e escolhe o leitor certo. Prioriza os HID
/// especificos (DS4, 8BitDo modo D) e cai pro XInput. E a base da futura
/// secao de controle na UI (mostrar o detectado + permitir override).
/// </summary>
public static class ControllerManager
{
    public static DetectedController? Detect()
    {
        // HID/DInput primeiro (hideaveis, pipeline limpo):
        if (HidPresent(Ds4Controller.Vid, Ds4Controller.Pid))
            return new("DualShock 4", new Ds4Controller(), (Ds4Controller.Vid, Ds4Controller.Pid));

        if (HidPresent(Ds8BitDoController.Vid, Ds8BitDoController.Pid))
            return new("8BitDo (modo DInput)", new Ds8BitDoController(),
                       (Ds8BitDoController.Vid, Ds8BitDoController.Pid));

        // XInput: nao da pra ocultar a metade XUSB (o driver XUSB expoe XUSB pra
        // jogos XInput E HID pra DirectInput; o HidHide so esconde a metade HID, o
        // que nao resolve o dobrado em jogos XInput). Em vez de tentar, orientamos o
        // usuario a usar o modo DInput, que e 100% hideavel e limpo. Ver pesquisa em
        // docs/CONTROLLER_SUPPORT.md.
        if (XInputController.AnyConnected())
            return new DetectedController(
                "Controle XInput",
                new XInputController(),
                HideTarget: null,
                Advice: XInputAdvice);

        return null;
    }

    private const string XInputAdvice =
        "No modo XInput o jogo enxerga seu controle e o virtual ao mesmo tempo (input " +
        "dobrado), e o Windows nao deixa esconder esse modo. Pra um remap de pad limpo, " +
        "ligue o controle em modo DInput — no 8BitDo, segure START + B. Mapas de teclado " +
        "e mouse funcionam normal.";

    private static bool HidPresent(ushort vid, ushort pid) =>
        DeviceList.Local.GetHidDevices().Any(d => d.VendorID == vid && d.ProductID == pid);
}
