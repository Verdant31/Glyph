using ControllerMapper.Core;
using HidSharp;

namespace ControllerMapper.Drivers;

/// <summary>
/// Leitor do DualShock 4 via HID (HidSharp). Abre, calibra os centros dos
/// sticks, le os reports e os decodifica num <see cref="PhysicalState"/>
/// normalizado (sticks em [-1,1] com deadzone aplicada). Cuida da reabertura
/// quando o stream cai/estagna (ex.: Steam Input reagarra o DS4 no alt-tab).
/// Portado de poc/RemapExp.cs (leitura/decode/calibracao/reopen).
/// </summary>
public sealed class Ds4Controller : IPhysicalController
{
    public const ushort Vid = 0x054C;
    public const ushort Pid = 0x09CC;

    private const int Deadzone = 8;
    private const int CalibrationMs = 500;
    private const int StallMs = 1500;

    private HidDevice? _device;
    private HidStream? _stream;
    private byte[] _buf = new byte[64];
    private readonly byte[] _canon = new byte[10];
    private byte[] _centers = { 128, 128, 128, 128 };
    private readonly System.Diagnostics.Stopwatch _sinceLastReport = new();

    /// <summary>Localiza o DS4, abre o stream e calibra os centros. Lanca se nao achar/abrir.</summary>
    public void Open()
    {
        _device = DeviceList.Local.GetHidDevices()
            .FirstOrDefault(d => d.VendorID == Vid && d.ProductID == Pid)
            ?? throw new InvalidOperationException($"DS4 nao encontrado (VID_{Vid:X4} PID_{Pid:X4}).");

        int maxLen = 64;
        try { maxLen = Math.Max(maxLen, _device.GetMaxInputReportLength()); } catch { }
        _buf = new byte[maxLen];

        if (!_device.TryOpen(out var stream))
            throw new InvalidOperationException("Nao consegui abrir o DS4 (mesmo com allowlist do HidHide).");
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
        catch (IOException)
        {
            _stream.Dispose();
            _stream = null;
            return false;
        }

        if (count >= 0 && TryNormalize(_buf, count, _canon))
        {
            _sinceLastReport.Restart();
            state = Decode(_canon, _centers);
            return true;
        }

        // Estagnou: nenhum report valido por StallMs -> fecha e reabre no proximo giro.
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

    // -------- decode report canonico -> PhysicalState --------
    private PhysicalState Decode(byte[] r, byte[] centers)
    {
        var s = new PhysicalState
        {
            LeftStickX  = NormAxis(r[1], centers[0]),
            LeftStickY  = NormAxis(r[2], centers[1]),
            RightStickX = NormAxis(r[3], centers[2]),
            RightStickY = NormAxis(r[4], centers[3]),
            LeftTrigger  = r[8] / 255f,
            RightTrigger = r[9] / 255f,
        };

        var b = PhysicalButtons.None;
        byte b1 = r[5];
        if ((b1 & 0x10) != 0) b |= PhysicalButtons.Square;
        if ((b1 & 0x20) != 0) b |= PhysicalButtons.Cross;
        if ((b1 & 0x40) != 0) b |= PhysicalButtons.Circle;
        if ((b1 & 0x80) != 0) b |= PhysicalButtons.Triangle;

        byte b2 = r[6];
        if ((b2 & 0x01) != 0) b |= PhysicalButtons.L1;
        if ((b2 & 0x02) != 0) b |= PhysicalButtons.R1;
        if ((b2 & 0x10) != 0) b |= PhysicalButtons.Share;
        if ((b2 & 0x20) != 0) b |= PhysicalButtons.Options;
        if ((b2 & 0x40) != 0) b |= PhysicalButtons.L3;
        if ((b2 & 0x80) != 0) b |= PhysicalButtons.R3;

        if ((r[7] & 0x01) != 0) b |= PhysicalButtons.PS;

        int hat = b1 & 0x0F;
        if (hat == 0 || hat == 1 || hat == 7) b |= PhysicalButtons.DpadUp;
        if (hat == 1 || hat == 2 || hat == 3) b |= PhysicalButtons.DpadRight;
        if (hat == 3 || hat == 4 || hat == 5) b |= PhysicalButtons.DpadDown;
        if (hat == 5 || hat == 6 || hat == 7) b |= PhysicalButtons.DpadLeft;

        s.Buttons = b;
        return s;
    }

    // Eixo cru centrado -> [-1,1] na orientacao crua (cima/esquerda = negativo),
    // com deadzone e escala simetrica por lado (corrige assimetria do hardware).
    private static float NormAxis(byte raw, byte center)
    {
        int delta = raw - center;
        if (Math.Abs(delta) <= Deadzone) return 0f;
        int range = delta < 0 ? center : (255 - center);
        if (range <= 0) return 0f;
        float n = (float)delta / range;
        return n < -1f ? -1f : n > 1f ? 1f : n;
    }

    // -------- helpers de stream (portados de RemapExp) --------

    // Normaliza um report do DS4 pro layout canonico (canon[1..4]=LX,LY,RX,RY,
    // [5..7]=botoes, [8]=L2, [9]=R2), aceitando 0x01 (USB/BT basico, offset 0) e
    // 0x11 (BT full, offset +2; o DS4 troca pra ele quando Steam/SDL toca no device).
    private static bool TryNormalize(byte[] raw, int count, byte[] canon)
    {
        int off;
        if      (count >= 10 && raw[0] == 0x01) off = 0;
        else if (count >= 12 && raw[0] == 0x11) off = 2;
        else return false;

        canon[0] = 0x01;
        Array.Copy(raw, 1 + off, canon, 1, 9);
        return true;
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
        catch { /* sumiu/ocupado: chamador faz backoff */ }
        return null;
    }

    private byte[] CalibrateCenters(HidStream stream, byte[] buffer)
    {
        int prevTimeout = stream.ReadTimeout;
        stream.ReadTimeout = 100;

        var canon = new byte[10];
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
                if (!TryNormalize(buffer, n, canon)) continue;
                sums[0] += canon[1]; sums[1] += canon[2];
                sums[2] += canon[3]; sums[3] += canon[4];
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
