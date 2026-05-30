using System.Runtime.InteropServices;
using System.Text;
using HidSharp;

// =============================================================
//  Controller Mapper - POC
//  Experimento 1: ler o controle fisico. Tres backends:
//
//    dotnet run            -> backend HID/DInput com deadzone DS4
//    dotnet run -- raw     -> HID sem deadzone (drift bruto visivel)
//    dotnet run -- xinput  -> backend XInput     (8BitDo em modo X, Xbox)
//
//  O backend XInput entrega estado normalizado (gatilhos LT/RT
//  independentes, botoes nomeados). O HID entrega o report bruto
//  (com decodificacao do 8BitDo de 15 bytes).
// =============================================================

internal static class Program
{
    // Deadzone simetrica em torno do CENTRO MEDIDO de cada eixo do DS4.
    // O repouso varia muito por unidade (este controle: LX~128, LY~122, RX~134, RY~125),
    // entao 128 nominal nao serve — calibramos em runtime. Raio 8 cobre o drift
    // tipico (~±5) com folga sem ficar enorme.
    const int DS4_AXIS_DEADZONE = 8;
    const int DS4_CALIBRATION_MS = 500;

    static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "hid";

        Directory.CreateDirectory("logs");
        string logPath = Path.Combine("logs", $"poc-{mode}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
        using var logFile = new StreamWriter(logPath, append: false, Encoding.UTF8) { AutoFlush = true };
        Console.SetOut(new TeeTextWriter(Console.Out, logFile));

        Console.WriteLine($"Log: {Path.GetFullPath(logPath)}");
        Console.WriteLine();

        if (mode is "xinput" or "x")
            RunXInput();
        else if (mode is "virtual" or "v")
            VirtualPad.Run();
        else if (mode is "hide" or "h")
            HideExp.Run();
        else if (mode is "passthrough" or "pt")
            PassthroughExp.Run();
        else if (mode is "remap" or "rm")
            RemapExp.Run(args);
        else if (mode is "auto" or "a")
            AutoExp.Run(args);
        else if (mode is "bench" or "b")
            BenchExp.Run(args);
        else if (mode is "dump" or "d")
            DumpExp.Run(args);
        else if (mode is "raw" or "r")
            RunHid(rawMode: true);
        else
            RunHid();
    }

    static string DecodeDs4(byte[] r)
    {
        if (r.Length < 10)
            return "DS4 report curto";

        byte lx = r[1];
        byte ly = r[2];
        byte rx = r[3];
        byte ry = r[4];

        byte b1 = r[5];
        byte b2 = r[6];
        byte b3 = r[7];

        byte l2 = r[8];
        byte r2 = r[9];

        int dpad = b1 & 0x0F;

        bool square = (b1 & 0x10) != 0;
        bool cross = (b1 & 0x20) != 0;
        bool circle = (b1 & 0x40) != 0;
        bool triangle = (b1 & 0x80) != 0;

        bool l1 = (b2 & 0x01) != 0;
        bool r1 = (b2 & 0x02) != 0;
        bool l2btn = (b2 & 0x04) != 0;
        bool r2btn = (b2 & 0x08) != 0;
        bool share = (b2 & 0x10) != 0;
        bool options = (b2 & 0x20) != 0;
        bool l3 = (b2 & 0x40) != 0;
        bool r3 = (b2 & 0x80) != 0;

        bool ps = (b3 & 0x01) != 0;
        bool touch = (b3 & 0x02) != 0;

        return
            $"LX={lx,3} LY={ly,3} RX={rx,3} RY={ry,3} " +
            $"L2={l2,3} R2={r2,3} " +
            $"DPad={dpad} " +
            $"□={square} X={cross} O={circle} △={triangle} " +
            $"L1={l1} R1={r1} Share={share} Opt={options} " +
            $"PS={ps} TP={touch}";
    }

    // =========================================================
    //  Backend HID / DInput
    // =========================================================
    static void RunHid(bool rawMode = false)
    {
        Console.WriteLine("=== Experimento 1 (HID/DInput): leitura de report bruto ===");
        Console.WriteLine("(dica: para o backend XInput use  dotnet run -- xinput)");
        Console.WriteLine();

        var devices = DeviceList.Local.GetHidDevices().ToList();
        if (devices.Count == 0)
        {
            Console.WriteLine("Nenhum dispositivo HID encontrado.");
            Console.WriteLine("Se o HidHide estiver ativo, confirme que este .exe esta na allowlist dele.");
            return;
        }

        Console.WriteLine($"{devices.Count} dispositivos HID encontrados:");
        Console.WriteLine();
        for (int i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            Console.WriteLine($"[{i,2}] VID_{d.VendorID:X4} PID_{d.ProductID:X4}  in={MaxIn(d),3}b  {Name(d)}");
        }

        Console.WriteLine();
        Console.Write("Escolha o indice do controle (DS4 ou 8BitDo em modo D) e tecle Enter: ");
        if (!int.TryParse(Console.ReadLine(), out int idx) || idx < 0 || idx >= devices.Count)
        {
            Console.WriteLine("Indice invalido. Saindo.");
            return;
        }

        var dev = devices[idx];
        Console.WriteLine();
        Console.WriteLine($"Abrindo: {Name(dev)}  (VID_{dev.VendorID:X4} PID_{dev.ProductID:X4})");

        if (!dev.TryOpen(out HidStream stream))
        {
            Console.WriteLine("Nao consegui abrir o dispositivo.");
            Console.WriteLine("Causas comuns: falta de permissao, dispositivo em uso, ou oculto pelo HidHide sem allowlist.");
            return;
        }

        using (stream)
        {
            stream.ReadTimeout = Timeout.Infinite;

            int len;

            bool isDs4 =
                dev.VendorID == 0x054C &&
                dev.ProductID == 0x09CC;

            if (isDs4)
            {
                len = 64;
            }
            else
            {
                len = MaxIn(dev);
                if (len <= 0)
                    len = 64;
            }
            var buffer = new byte[len];
            byte[]? prev = null;

            // Calibracao DS4: amostra o repouso e usa como centro por-eixo da deadzone.
            // Pulada em rawMode pra preservar comportamento bruto puro.
            byte[] ds4Centers = new byte[] { 128, 128, 128, 128 };
            if (isDs4 && !rawMode)
                ds4Centers = CalibrateDs4Centers(stream, buffer);

            Console.WriteLine();
            Console.WriteLine("Lendo relatorios. Mexa nos botoes e sticks. Ctrl+C para sair.");
            Console.WriteLine("Bytes entre [colchetes] = mudaram desde o ultimo relatorio.");
            Console.WriteLine("Para o 8BitDo (15 bytes) tambem mostro os eixos/botoes decodificados.");
            if (isDs4)
            {
                if (rawMode)
                    Console.WriteLine("Modo RAW: deadzone desativada — drift sera exibido.");
                else
                    Console.WriteLine($"Deadzone DS4: raio {DS4_AXIS_DEADZONE} em torno dos centros medidos. Use  dotnet run -- raw  para ver o drift bruto.");
            }
            Console.WriteLine();

            while (true)
            {
                int count;
                try { count = stream.Read(buffer, 0, buffer.Length); }
                catch (TimeoutException) { continue; }
                catch (IOException ex) { Console.WriteLine($"Leitura encerrada: {ex.Message}"); break; }

                if (count <= 0) continue;

                var current = new byte[count];
                Array.Copy(buffer, current, count);

                if (prev != null && current.AsSpan().SequenceEqual(prev)) continue;

                // Para DS4 em modo normal, suprime linhas cujas unicas mudancas sao drift dentro da deadzone.
                bool shouldPrint = rawMode || !isDs4 || !Ds4IsDriftOnly(current, prev, ds4Centers);

                if (shouldPrint)
                {
                    string ts = DateTime.Now.ToString("HH:mm:ss.fff");
                    if (count == 64 && current[0] == 0x01)
                    {
                        Console.WriteLine($"{ts}  {DecodeDs4(current)}");
                    }
                    else if (count == 15)
                    {
                        string raw = HighlightHex(current, prev);
                        Console.WriteLine($"{ts}  {Decode8BitDo(current)}   raw {raw}");
                    }
                    else
                    {
                        string raw = HighlightHex(current, prev);
                        Console.WriteLine($"{ts}  [{count,3}b]  {raw}");
                    }
                }

                prev = current;
            }
        }
    }

    // =========================================================
    //  Backend XInput
    // =========================================================
    static void RunXInput()
    {
        Console.WriteLine("=== Experimento 1 (XInput): leitura via XInput API ===");
        Console.WriteLine();

        var connected = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            var probe = default(XINPUT_STATE);
            if (XInputGetState(i, ref probe) == 0) connected.Add(i);
        }

        if (connected.Count == 0)
        {
            Console.WriteLine("Nenhum controle XInput conectado.");
            Console.WriteLine("Coloque o 8BitDo em modo XInput (normalmente segure START + X ao ligar) e tente de novo.");
            return;
        }

        int slot = connected[0];
        Console.WriteLine($"Slots XInput conectados: {string.Join(", ", connected)}  ->  lendo slot {slot}");
        Console.WriteLine("Mexa nos controles. Ctrl+C para sair.");
        Console.WriteLine("Agora os gatilhos LT/RT sao INDEPENDENTES (0-255) e os botoes vem nomeados.");
        Console.WriteLine();

        uint lastPacket = uint.MaxValue;
        while (true)
        {
            var st = default(XINPUT_STATE);
            int res = XInputGetState(slot, ref st);
            if (res != 0)
            {
                Console.WriteLine("Controle desconectado.");
                break;
            }

            if (st.dwPacketNumber != lastPacket)
            {
                lastPacket = st.dwPacketNumber;
                var g = st.Gamepad;
                Console.WriteLine(
                    $"{DateTime.Now:HH:mm:ss.fff}  " +
                    $"L({g.sThumbLX,6},{g.sThumbLY,6}) R({g.sThumbRX,6},{g.sThumbRY,6}) " +
                    $"LT={g.bLeftTrigger,3} RT={g.bRightTrigger,3}  btn[{XButtons(g.wButtons)}]");
            }

            Thread.Sleep(1); // XInput nao bloqueia; faz polling
        }
    }

    // ----------------------- helpers HID -----------------------

    // Retorna true quando a unica mudanca entre cur e prev sao eixos dentro da deadzone.
    // (botoes, gatilhos ou movimento real fora da deadzone => false => deve imprimir)
    // centers = [LX, LY, RX, RY] medidos durante a calibracao.
    static bool Ds4IsDriftOnly(byte[] cur, byte[]? prev, byte[] centers)
    {
        if (prev == null || cur.Length < 10 || prev.Length < 10) return false;

        // Botoes ou gatilhos mudaram => nao e drift
        if (cur[5] != prev[5] || cur[6] != prev[6] || cur[7] != prev[7]) return false;
        if (cur[8] != prev[8] || cur[9] != prev[9]) return false;

        // Cada eixo: se o valor com deadzone aplicada mudou => movimento real
        if (Dz(cur[1], centers[0]) != Dz(prev[1], centers[0])) return false; // LX
        if (Dz(cur[2], centers[1]) != Dz(prev[2], centers[1])) return false; // LY
        if (Dz(cur[3], centers[2]) != Dz(prev[3], centers[2])) return false; // RX
        if (Dz(cur[4], centers[3]) != Dz(prev[4], centers[3])) return false; // RY

        return true; // apenas drift dentro da deadzone
    }

    // Aplica deadzone simetrica em torno do center medido; valores dentro do limiar colapsam para o center.
    static byte Dz(byte v, byte center) =>
        Math.Abs(v - center) <= DS4_AXIS_DEADZONE ? center : v;

    // Calibra o centro de repouso por eixo amostrando reports DS4 durante DS4_CALIBRATION_MS.
    // Retorna byte[4] na ordem LX, LY, RX, RY. Em falha, devolve [128,128,128,128].
    static byte[] CalibrateDs4Centers(HidStream stream, byte[] buffer)
    {
        Console.WriteLine($"Calibrando centros dos sticks: NAO TOQUE no controle por ~{DS4_CALIBRATION_MS}ms...");

        int prevTimeout = stream.ReadTimeout;
        stream.ReadTimeout = 100;

        int[] sums = new int[4];
        int samples = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (sw.ElapsedMilliseconds < DS4_CALIBRATION_MS)
            {
                int n;
                try { n = stream.Read(buffer, 0, buffer.Length); }
                catch (TimeoutException) { continue; }
                catch (IOException) { break; }
                if (n < 10 || buffer[0] != 0x01) continue;

                sums[0] += buffer[1];
                sums[1] += buffer[2];
                sums[2] += buffer[3];
                sums[3] += buffer[4];
                samples++;
            }
        }
        finally
        {
            stream.ReadTimeout = prevTimeout;
        }

        if (samples == 0)
        {
            Console.WriteLine("Calibracao falhou (nenhum sample). Caindo para 128 nominal.");
            return new byte[] { 128, 128, 128, 128 };
        }

        var centers = new byte[4];
        for (int i = 0; i < 4; i++) centers[i] = (byte)(sums[i] / samples);
        Console.WriteLine($"Centros medidos ({samples} samples): LX={centers[0]} LY={centers[1]} RX={centers[2]} RY={centers[3]}");
        return centers;
    }

    static int MaxIn(HidDevice d)
    {
        try { return d.GetMaxInputReportLength(); }
        catch { return 0; }
    }

    static string Name(HidDevice d)
    {
        try { return d.GetFriendlyName(); }
        catch
        {
            try { return d.GetProductName(); }
            catch { return "(sem nome)"; }
        }
    }

    static string HighlightHex(byte[] cur, byte[]? prev)
    {
        var sb = new StringBuilder(cur.Length * 4);
        for (int i = 0; i < cur.Length; i++)
        {
            bool changed = prev != null && i < prev.Length && prev[i] != cur[i];
            sb.Append(changed ? $"[{cur[i]:X2}]" : $" {cur[i]:X2} ");
        }
        return sb.ToString();
    }

    static string Decode8BitDo(byte[] r)
    {
        ushort lx = (ushort)(r[1] | (r[2] << 8));
        ushort ly = (ushort)(r[3] | (r[4] << 8));
        ushort rx = (ushort)(r[5] | (r[6] << 8));
        ushort ry = (ushort)(r[7] | (r[8] << 8));
        ushort tr = (ushort)(r[9] | (r[10] << 8));

        return $"L({lx,5},{ly,5}) R({rx,5},{ry,5}) T({tr,5}) " +
               $"btn[b11:{SetBits(r[11])} b12:{SetBits(r[12])} b13:{SetBits(r[13])} b14:{SetBits(r[14])}]";
    }

    static string SetBits(byte b)
    {
        if (b == 0) return "-";
        var bits = new List<int>();
        for (int i = 0; i < 8; i++)
            if (((b >> i) & 1) == 1) bits.Add(i);
        return string.Join(",", bits);
    }

    // ----------------------- helpers XInput -----------------------

    static string XButtons(ushort w)
    {
        if (w == 0) return "-";
        var n = new List<string>();
        void Add(ushort flag, string name) { if ((w & flag) != 0) n.Add(name); }
        Add(0x0001, "DUp"); Add(0x0002, "DDown"); Add(0x0004, "DLeft"); Add(0x0008, "DRight");
        Add(0x0010, "Start"); Add(0x0020, "Back"); Add(0x0040, "L3"); Add(0x0080, "R3");
        Add(0x0100, "LB"); Add(0x0200, "RB"); Add(0x1000, "A"); Add(0x2000, "B");
        Add(0x4000, "X"); Add(0x8000, "Y");
        return string.Join("+", n);
    }

    // ----------------------- P/Invoke XInput -----------------------

    [DllImport("xinput1_4.dll")]
    static extern int XInputGetState(int dwUserIndex, ref XINPUT_STATE pState);

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_GAMEPAD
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

// Duplica writes em dois TextWriters (console + arquivo de log).
internal sealed class TeeTextWriter : TextWriter
{
    private readonly TextWriter _a;
    private readonly TextWriter _b;
    public TeeTextWriter(TextWriter a, TextWriter b) { _a = a; _b = b; }
    public override Encoding Encoding => _a.Encoding;
    public override void Write(char value) { _a.Write(value); _b.Write(value); }
    public override void Write(string? value) { _a.Write(value); _b.Write(value); }
    public override void WriteLine() { _a.WriteLine(); _b.WriteLine(); }
    public override void WriteLine(string? value) { _a.WriteLine(value); _b.WriteLine(value); }
    public override void Flush() { _a.Flush(); _b.Flush(); }
}
