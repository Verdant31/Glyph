using ControllerMapper.Core;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace ControllerMapper.Drivers;

/// <summary>
/// <see cref="IVirtualPad"/> sobre o ViGEmBus: cria um Xbox 360 virtual e
/// traduz cada <see cref="GamepadState"/> do engine em chamadas do
/// IXbox360Controller. Portado de poc/VirtualPad.cs + RemapExp.ApplyProfile.
/// </summary>
public sealed class ViGEmVirtualPad : IVirtualPad
{
    private ViGEmClient? _client;
    private IXbox360Controller? _pad;

    public void Connect()
    {
        _client = new ViGEmClient();
        _pad = _client.CreateXbox360Controller();
        // Batch: um SubmitReport por frame em vez de auto-submit por Set*.
        _pad.AutoSubmitReport = false;
        _pad.Connect();
    }

    public void Submit(in GamepadState s)
    {
        var pad = _pad ?? throw new InvalidOperationException("Connect() antes de Submit().");

        foreach (var (flag, btn) in ButtonMap)
            pad.SetButtonState(btn, (s.Buttons & flag) != 0);

        pad.SetAxisValue(Xbox360Axis.LeftThumbX,  ToShort(s.LeftStickX));
        pad.SetAxisValue(Xbox360Axis.LeftThumbY,  ToShort(s.LeftStickY));
        pad.SetAxisValue(Xbox360Axis.RightThumbX, ToShort(s.RightStickX));
        pad.SetAxisValue(Xbox360Axis.RightThumbY, ToShort(s.RightStickY));

        pad.SetSliderValue(Xbox360Slider.LeftTrigger,  ToByte(s.LeftTrigger));
        pad.SetSliderValue(Xbox360Slider.RightTrigger, ToByte(s.RightTrigger));

        pad.SubmitReport();
    }

    public void Dispose()
    {
        try { _pad?.Disconnect(); } catch { /* ja desconectado / driver foi-se */ }
        _client?.Dispose();
        _pad = null;
        _client = null;
    }

    private static short ToShort(float v)
    {
        int s = (int)(Math.Clamp(v, -1f, 1f) * 32767f);
        return (short)s;
    }

    private static byte ToByte(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f);

    // GamepadState (Core) -> Xbox360Button (ViGEm). Isola o engine do enum do driver.
    private static readonly (GamepadButtons flag, Xbox360Button btn)[] ButtonMap =
    {
        (GamepadButtons.A,          Xbox360Button.A),
        (GamepadButtons.B,          Xbox360Button.B),
        (GamepadButtons.X,          Xbox360Button.X),
        (GamepadButtons.Y,          Xbox360Button.Y),
        (GamepadButtons.LeftBumper,  Xbox360Button.LeftShoulder),
        (GamepadButtons.RightBumper, Xbox360Button.RightShoulder),
        (GamepadButtons.Back,       Xbox360Button.Back),
        (GamepadButtons.Start,      Xbox360Button.Start),
        (GamepadButtons.LeftThumb,  Xbox360Button.LeftThumb),
        (GamepadButtons.RightThumb, Xbox360Button.RightThumb),
        (GamepadButtons.Guide,      Xbox360Button.Guide),
        (GamepadButtons.DpadUp,     Xbox360Button.Up),
        (GamepadButtons.DpadDown,   Xbox360Button.Down),
        (GamepadButtons.DpadLeft,   Xbox360Button.Left),
        (GamepadButtons.DpadRight,  Xbox360Button.Right),
    };
}
