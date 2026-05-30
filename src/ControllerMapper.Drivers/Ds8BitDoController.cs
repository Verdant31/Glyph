using ControllerMapper.Core;
using HidSharp;

namespace ControllerMapper.Drivers;

/// <summary>
/// Leitor do 8BitDo Ultimate 2C em modo DInput (HID), VID_2DC8 PID_301C.
///
/// Layout do report (64 bytes, Report ID 1) extraido do HID report descriptor:
///   [0]=ID(0x01)  [1]=botoes 1-8  [2]=botoes 9-15  [3]=hat(D-pad)
///   [4]=LX  [5]=LY  [6]=RX  [7]=RY  [8]=RT(Accelerator)  [9]=LT(Brake)
///   [10..63]=padding
///
/// Eixos/gatilhos/D-pad vem direto do descriptor (certeza). O mapa de
/// botao->fisico (bytes 1/2) e PROVISORIO — confirmado/ajustado via sonda.
/// </summary>
public sealed class Ds8BitDoController : IPhysicalController
{
    public const ushort Vid = 0x2DC8;
    public const ushort Pid = 0x301C;

    private const int Deadzone = 8;
    private const int CalibrationMs = 500;
    private const int StallMs = 1500;

    private HidDevice? _device;
    private HidStream? _stream;
    private byte[] _buf = new byte[64];
    private byte[] _centers = { 128, 128, 128, 128 }; // LX, LY, RX, RY
    private readonly System.Diagnostics.Stopwatch _sinceLastReport = new();

    public void Open()
    {
        _device = DeviceList.Local.GetHidDevices()
            .FirstOrDefault(d => d.VendorID == Vid && d.ProductID == Pid)
            ?? throw new InvalidOperationException(
                $"8BitDo (modo D) nao encontrado (VID_{Vid:X4} PID_{Pid:X4}). Ligue em modo DInput (normalmente START+B).");

        int maxLen = 64;
        try { maxLen = Math.Max(maxLen, _device.GetMaxInputReportLength()); } catch { }
        _buf = new byte[maxLen];

        if (!_device.TryOpen(out var stream))
            throw new InvalidOperationException("Nao consegui abrir o 8BitDo (mesmo com allowlist do HidHide).");
        _stream = stream;
        _stream.ReadTimeout = 200;

        _centers = CalibrateCenters(_stream, _buf);
        _sinceLastReport.Restart();
    }

    public bool TryReadState(out PhysicalState state)
    {
        state = default;

        if (_stream == null)
        {
            _stream = TryReopen();
            if (_stream == null) return false;
            _sinceLastReport.Restart();
        }

        int count;
        try { count = _stream.Read(_buf, 0, _buf.Length); }
        catch (TimeoutException) { count = -1; }
        catch (IOException) { _stream.Dispose(); _stream = null; return false; }

        if (count >= 10 && _buf[0] == 0x01)
        {
            _sinceLastReport.Restart();
            state = Decode(_buf, _centers);
            return true;
        }

        if (_sinceLastReport.ElapsedMilliseconds >= StallMs)
        {
            _stream.Dispose();
            _stream = null;
        }
        return false;
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }

    private PhysicalState Decode(byte[] r, byte[] c)
    {
        var s = new PhysicalState
        {
            LeftStickX  = NormAxis(r[4], c[0]),
            LeftStickY  = NormAxis(r[5], c[1]),
            RightStickX = NormAxis(r[6], c[2]),
            RightStickY = NormAxis(r[7], c[3]),
            RightTrigger = r[8] / 255f, // Accelerator
            LeftTrigger  = r[9] / 255f, // Brake
        };

        // ---- Botoes (mapa confirmado pela sonda; layout DInput com gaps em btn3/btn6) ----
        byte b1 = r[1], b2 = r[2];
        var b = PhysicalButtons.None;
        if ((b1 & 0x01) != 0) b |= PhysicalButtons.Cross;     // btn1  = A
        if ((b1 & 0x02) != 0) b |= PhysicalButtons.Circle;    // btn2  = B
        // b1 0x04 = btn3 (sem uso)
        if ((b1 & 0x08) != 0) b |= PhysicalButtons.Square;    // btn4  = X
        if ((b1 & 0x10) != 0) b |= PhysicalButtons.Triangle;  // btn5  = Y
        // b1 0x20 = btn6 (sem uso)
        if ((b1 & 0x40) != 0) b |= PhysicalButtons.L1;        // btn7  = L1
        if ((b1 & 0x80) != 0) b |= PhysicalButtons.R1;        // btn8  = R1
        // b2 0x01/0x02 = btn9/10 = L2/R2 digital -> ignorados (gatilho analogico em [8]/[9])
        if ((b2 & 0x04) != 0) b |= PhysicalButtons.Share;     // btn11 = Select/Minus
        if ((b2 & 0x08) != 0) b |= PhysicalButtons.Options;   // btn12 = Start/Plus
        if ((b2 & 0x10) != 0) b |= PhysicalButtons.L3;        // btn13 = L3
        if ((b2 & 0x20) != 0) b |= PhysicalButtons.R3;        // btn14 = R3
        if ((b2 & 0x40) != 0) b |= PhysicalButtons.PS;        // btn15 = Home (Guide)

        // ---- D-pad (hat, mesma convencao do DS4: 0=cima, 2=direita, 4=baixo, 6=esquerda) ----
        int hat = r[3] & 0x0F;
        if (hat == 0 || hat == 1 || hat == 7) b |= PhysicalButtons.DpadUp;
        if (hat == 1 || hat == 2 || hat == 3) b |= PhysicalButtons.DpadRight;
        if (hat == 3 || hat == 4 || hat == 5) b |= PhysicalButtons.DpadDown;
        if (hat == 5 || hat == 6 || hat == 7) b |= PhysicalButtons.DpadLeft;

        s.Buttons = b;
        return s;
    }

    // Eixo cru centrado -> [-1,1] na orientacao crua (cima/esquerda = negativo),
    // com deadzone e escala simetrica por lado.
    private static float NormAxis(byte raw, byte center)
    {
        int delta = raw - center;
        if (Math.Abs(delta) <= Deadzone) return 0f;
        int range = delta < 0 ? center : (255 - center);
        if (range <= 0) return 0f;
        float n = (float)delta / range;
        return n < -1f ? -1f : n > 1f ? 1f : n;
    }

    private HidStream? TryReopen()
    {
        try
        {
            var dev = DeviceList.Local.GetHidDevices()
                .FirstOrDefault(d => d.VendorID == Vid && d.ProductID == Pid) ?? _device;
            if (dev != null && dev.TryOpen(out var s))
            {
                s.ReadTimeout = 200;
                return s;
            }
        }
        catch { /* sumiu/ocupado */ }
        return null;
    }

    private byte[] CalibrateCenters(HidStream stream, byte[] buffer)
    {
        int prevTimeout = stream.ReadTimeout;
        stream.ReadTimeout = 100;

        int[] sums = new int[4];
        int samples = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (sw.ElapsedMilliseconds < CalibrationMs)
            {
                int n;
                try { n = stream.Read(buffer, 0, buffer.Length); }
                catch (TimeoutException) { continue; }
                catch (IOException) { break; }
                if (n < 10 || buffer[0] != 0x01) continue;
                sums[0] += buffer[4]; sums[1] += buffer[5];
                sums[2] += buffer[6]; sums[3] += buffer[7];
                samples++;
            }
        }
        finally { stream.ReadTimeout = prevTimeout; }

        if (samples == 0) return new byte[] { 128, 128, 128, 128 };
        var centers = new byte[4];
        for (int i = 0; i < 4; i++) centers[i] = (byte)(sums[i] / samples);
        return centers;
    }
}
