using System.Text;
using HidSharp;

// =============================================================
//  Controller Mapper - POC
//  Modo DUMP: captura o HID report descriptor (cru) + os bytes crus
//  dos reports, pra decodificar controles novos (ex.: 8BitDo Ultimate 2C,
//  que manda 64 bytes e NAO e DS4). Diferente do Exp1, aqui nao ha
//  decodificacao por modelo — so o layout bruto pra eu mapear.
//
//    dotnet run -- dump
//
//  Tenta achar o 8BitDo Ultimate 2C (VID_2DC8 PID_301C) automaticamente;
//  se nao achar, lista e deixa escolher.
// =============================================================
internal static class DumpExp
{
    public static void Run(string[] args)
    {
        Console.WriteLine("=== DUMP: report descriptor + bytes crus ===");
        Console.WriteLine();

        var devices = DeviceList.Local.GetHidDevices().ToList();

        HidDevice? dev = devices.FirstOrDefault(d => d.VendorID == 0x2DC8 && d.ProductID == 0x301C);
        if (dev == null)
        {
            Console.WriteLine("8BitDo Ultimate 2C (VID_2DC8 PID_301C) nao achado direto. Escolha na lista:");
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                Console.WriteLine($"[{i,2}] VID_{d.VendorID:X4} PID_{d.ProductID:X4}  in={SafeInt(() => d.GetMaxInputReportLength()),3}b  {SafeStr(() => d.GetFriendlyName())}");
            }
            Console.Write("Indice do controle (8BitDo em modo D): ");
            if (!int.TryParse(Console.ReadLine(), out int idx) || idx < 0 || idx >= devices.Count)
            {
                Console.WriteLine("Indice invalido. Saindo.");
                return;
            }
            dev = devices[idx];
        }

        Console.WriteLine();
        Console.WriteLine($"Dispositivo : VID_{dev.VendorID:X4} PID_{dev.ProductID:X4}  {SafeStr(() => dev.GetFriendlyName())}");
        Console.WriteLine($"MaxInput    : {SafeInt(() => dev.GetMaxInputReportLength())} bytes");

        // 1) Report descriptor cru (o mapa do layout).
        try
        {
            byte[] rd = dev.GetRawReportDescriptor();
            Console.WriteLine();
            Console.WriteLine($"--- RAW REPORT DESCRIPTOR ({rd.Length} bytes) ---");
            Console.WriteLine(Hex(rd));
            Console.WriteLine("--- FIM DESCRIPTOR ---");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"(nao consegui o descriptor: {ex.Message})");
        }

        // 2) Bytes crus dos reports, com indice de coluna e highlight do que mudou.
        if (!dev.TryOpen(out HidStream stream))
        {
            Console.WriteLine("Nao consegui abrir o dispositivo.");
            return;
        }

        using (stream)
        {
            stream.ReadTimeout = 200;
            int len = Math.Max(64, SafeInt(() => dev.GetMaxInputReportLength()));
            var buf = new byte[len];
            byte[]? prev = null;

            Console.WriteLine();
            Console.WriteLine("Agora aperte UM botao/eixo de cada vez (X, depois Y, A, B, L1, R1, sticks, dpad, gatilhos...).");
            Console.WriteLine("[colchetes] = byte mudou desde o ultimo report. Ctrl+C para sair.");
            Console.WriteLine(IndexHeader(Math.Min(len, 32)));
            Console.WriteLine();

            bool running = true;
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; running = false; };

            while (running)
            {
                int n;
                try { n = stream.Read(buf, 0, buf.Length); }
                catch (TimeoutException) { continue; }
                catch (IOException ex) { Console.WriteLine($"Leitura encerrada: {ex.Message}"); break; }
                if (n <= 0) continue;

                var cur = new byte[n];
                Array.Copy(buf, cur, n);
                if (prev != null && cur.AsSpan().SequenceEqual(prev)) continue;

                Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{n,3}b] {HiHex(cur, prev)}");
                prev = cur;
            }
        }
    }

    static string Hex(byte[] b) => string.Join(" ", b.Select(x => x.ToString("X2")));

    // Cabecalho com o indice de cada byte (00 01 02 ...), alinhado com HiHex.
    static string IndexHeader(int count)
    {
        var sb = new StringBuilder("            idx: ");
        for (int i = 0; i < count; i++) sb.Append($" {i:D2} ");
        return sb.ToString();
    }

    static string HiHex(byte[] cur, byte[]? prev)
    {
        var sb = new StringBuilder(cur.Length * 4);
        for (int i = 0; i < cur.Length; i++)
        {
            bool changed = prev != null && i < prev.Length && prev[i] != cur[i];
            sb.Append(changed ? $"[{cur[i]:X2}]" : $" {cur[i]:X2} ");
        }
        return sb.ToString();
    }

    static int SafeInt(Func<int> f) { try { return f(); } catch { return 0; } }
    static string SafeStr(Func<string> f) { try { return f(); } catch { return "(sem nome)"; } }
}
