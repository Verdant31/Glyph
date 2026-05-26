using HidSharp;
using Nefarius.Drivers.HidHide;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

// =============================================================
//  Controller Mapper - POC
//  Experimento 4: passthrough ponta a ponta.
//
//    dotnet run -- passthrough     (alias: pt)
//
//  Encadeia os tres experimentos anteriores:
//    1. Conecta ao ViGEmBus e cria um Xbox 360 virtual          (exp 2)
//    2. Localiza o DS4 fisico (HID, VID_054C/PID_09CC)          (exp 1)
//    3. Configura HidHide: allowlist do .exe + blocklist do DS4 (exp 3)
//    4. Calibra os centros dos sticks do DS4 (~500 ms parado)   (exp 1)
//    5. LOOP: le report HID do DS4 -> traduz -> submete no X360
//    6. Cleanup garantido (try/finally): desconecta o virtual e
//       restaura o HidHide ao estado anterior.
//
//  Mapping fixo 1:1 (remapeamento configuravel e o exp 5):
//    DS4              -> Xbox 360
//    LX/LY/RX/RY      -> ThumbLX/LY/RX/RY  (byte centrado -> short, Y INVERTIDO)
//    L2/R2 analogicos -> LeftTrigger/RightTrigger (copia direta)
//    [] X O Triangulo -> X A B Y           (por POSICAO)
//    L1/R1            -> LB/RB
//    L3/R3            -> LeftThumb/RightThumb
//    Share/Options    -> Back/Start
//    PS               -> Guide
//    D-pad nibble     -> 4 bits Up/Down/Left/Right
//
//  Go (exp 4): no joy.cpl so aparece o Xbox 360 virtual; todo input
//  do DS4 e refletido no virtual; um jogo real (Hero Siege) responde
//  normalmente sem input dobrado.
// =============================================================

internal static class PassthroughExp
{
    // DS4 USB/BT
    const ushort DS4_VID = 0x054C;
    const ushort DS4_PID = 0x09CC;

    // Mesma deadzone do exp 1 (raio em torno do centro CALIBRADO).
    const int DS4_AXIS_DEADZONE = 8;
    const int DS4_CALIBRATION_MS = 500;

    public static void Run()
    {
        Console.WriteLine("=== Experimento 4 (passthrough): DS4 fisico oculto -> Xbox 360 virtual ===");
        Console.WriteLine();

        // -------- 1) ViGEmBus + Xbox 360 virtual --------
        ViGEmClient vigem;
        try
        {
            vigem = new ViGEmClient();
        }
        catch (VigemBusNotFoundException)
        {
            Console.WriteLine("ViGEmBus nao encontrado. Rode setup.ps1 e REINICIE o Windows.");
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Falha ao iniciar o ViGEmClient: {ex.Message}");
            return;
        }

        using (vigem)
        {
            var pad = vigem.CreateXbox360Controller();

            // -------- 2) Localiza o DS4 fisico --------
            var ds4 = DeviceList.Local.GetHidDevices()
                .FirstOrDefault(d => d.VendorID == DS4_VID && d.ProductID == DS4_PID);

            if (ds4 == null)
            {
                Console.WriteLine($"DS4 nao encontrado (procurando VID_{DS4_VID:X4} PID_{DS4_PID:X4}).");
                Console.WriteLine("Conecte o controle via USB ou Bluetooth e tente de novo.");
                return;
            }

            string devicePath = ds4.GetFileSystemName();
            string instanceId = HideExp.PathToInstanceId(devicePath);
            string appPath = Environment.ProcessPath ?? "";

            Console.WriteLine($"DS4 encontrado : {SafeName(ds4)}");
            Console.WriteLine($"Device path    : {devicePath}");
            Console.WriteLine($"Instance ID    : {instanceId}");
            Console.WriteLine($"App (allow)    : {appPath}");
            Console.WriteLine();

            // Mesmo sanity check do exp 3: um id quebrado entra na blocklist sem efeito.
            if (string.IsNullOrEmpty(instanceId)
                || !instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)
                || instanceId.Length < "HID\\VID_0000&PID_0000\\X".Length)
            {
                Console.WriteLine($"Instance ID derivado parece invalido: '{instanceId}'. Abortando.");
                return;
            }

            // -------- 3) HidHide: allowlist do .exe + blocklist do DS4 --------
            HidHideControlService hh;
            try { hh = new HidHideControlService(); }
            catch (Exception ex)
            {
                Console.WriteLine($"Falha ao acessar o HidHide: {ex.Message}");
                Console.WriteLine("Confirme que o driver esta instalado (setup.ps1) e que o Windows foi reiniciado.");
                return;
            }
            if (!hh.IsInstalled)
            {
                Console.WriteLine("HidHide NAO esta instalado. Rode setup.ps1 e REINICIE o Windows.");
                return;
            }

            bool prevActive = hh.IsActive;
            bool weBlocked = false;
            bool weAllowed = false;
            bool padConnected = false;

            try
            {
                if (!string.IsNullOrEmpty(appPath))
                {
                    hh.AddApplicationPath(appPath, throwIfInvalid: true);
                    weAllowed = true;
                }
                if (!hh.BlockedInstanceIds.Contains(instanceId))
                {
                    hh.AddBlockedInstanceId(instanceId);
                    weBlocked = true;
                }
                hh.IsActive = true;

                Console.WriteLine("HidHide ATIVO. O DS4 deve ter sumido do joy.cpl.");

                // Conecta o virtual SO DEPOIS do HidHide estar ativo, pra evitar janela
                // em que o jogo (se aberto cedo demais) veria os dois ao mesmo tempo.
                pad.Connect();
                padConnected = true;
                Console.WriteLine("Xbox 360 virtual CONECTADO. Deve aparecer no joy.cpl como 'Controller (Xbox 360 For Windows)'.");
                Console.WriteLine();

                // -------- 4) Abre o DS4 + calibra centros --------
                if (!ds4.TryOpen(out HidStream stream))
                {
                    Console.WriteLine("Nao consegui abrir o DS4 (mesmo com allowlist). Abortando.");
                    return;
                }

                using (stream)
                {
                    stream.ReadTimeout = 200;
                    var buf = new byte[64];

                    byte[] centers = CalibrateDs4Centers(stream, buf);
                    Console.WriteLine();
                    Console.WriteLine(">> Abra o joy.cpl e/ou um jogo. Use o DS4 normalmente. <<");
                    Console.WriteLine("Ctrl+C para sair (restaura tudo automaticamente).");
                    Console.WriteLine();

                    // -------- 5) Loop de passthrough --------
                    bool running = true;
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; running = false; };

                    long reports = 0;
                    var statusSw = System.Diagnostics.Stopwatch.StartNew();

                    while (running)
                    {
                        int count;
                        try { count = stream.Read(buf, 0, buf.Length); }
                        catch (TimeoutException) { continue; }
                        catch (IOException ex) { Console.WriteLine($"Leitura encerrada: {ex.Message}"); break; }
                        if (count < 10 || buf[0] != 0x01) continue;

                        TranslateDs4ToX360(buf, centers, pad);
                        pad.SubmitReport();
                        reports++;

                        // Status periodico (nao spamar): linha unica a cada 500 ms.
                        if (statusSw.ElapsedMilliseconds >= 500)
                        {
                            var lx = (short)((buf[1] - centers[0]) * 257);
                            var ly = (short)(-((buf[2] - centers[1]) * 257));
                            var rx = (short)((buf[3] - centers[2]) * 257);
                            var ry = (short)(-((buf[4] - centers[3]) * 257));
                            Console.WriteLine(
                                $"{DateTime.Now:HH:mm:ss.fff}  reports={reports,6}  " +
                                $"L({lx,6},{ly,6}) R({rx,6},{ry,6}) LT={buf[8],3} RT={buf[9],3}  " +
                                $"btn5={buf[5]:X2} btn6={buf[6]:X2} btn7={buf[7]:X2}");
                            statusSw.Restart();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine($"Erro durante o passthrough: {ex.Message}");
            }
            finally
            {
                // -------- 6) Cleanup garantido --------
                Console.WriteLine();
                Console.WriteLine("Encerrando: desconectando virtual e restaurando HidHide...");
                try { if (padConnected) pad.Disconnect(); }
                catch (Exception ex) { Console.WriteLine($"  warn: pad.Disconnect falhou: {ex.Message}"); }

                try
                {
                    if (weBlocked) hh.RemoveBlockedInstanceId(instanceId);
                    if (weAllowed && !string.IsNullOrEmpty(appPath)) hh.RemoveApplicationPath(appPath);
                    hh.IsActive = prevActive;
                    Console.WriteLine("Pronto: DS4 visivel de novo, virtual desconectado, HidHide restaurado.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"ATENCAO: falha ao restaurar HidHide ({ex.Message}).");
                    Console.WriteLine("Rode 'dotnet run -- hide' e saia com Ctrl+C, ou desfaca via GUI do HidHide.");
                }
            }
        }
    }

    // =========================================================
    //  Traducao DS4 -> Xbox 360 (mapping fixo 1:1)
    // =========================================================
    // Aplica todos os campos do report DS4 (formato exp 1) no pad virtual.
    // Nao envia o submit (deixa pro chamador, num so SubmitReport por report).
    static void TranslateDs4ToX360(byte[] r, byte[] centers, IXbox360Controller pad)
    {
        // ----- Sticks (eixos) -----
        // DS4: bytes 0-255 centrados em ~128 (calibrado por unidade no exp 1)
        // X360: short -32768..+32767, Y POSITIVO PARA CIMA (HID e ao contrario)
        pad.SetAxisValue(Xbox360Axis.LeftThumbX,  ScaleAxis(r[1], centers[0], invert: false));
        pad.SetAxisValue(Xbox360Axis.LeftThumbY,  ScaleAxis(r[2], centers[1], invert: true));
        pad.SetAxisValue(Xbox360Axis.RightThumbX, ScaleAxis(r[3], centers[2], invert: false));
        pad.SetAxisValue(Xbox360Axis.RightThumbY, ScaleAxis(r[4], centers[3], invert: true));

        // ----- Gatilhos analogicos (independentes no DS4) -----
        pad.SetSliderValue(Xbox360Slider.LeftTrigger,  r[8]);
        pad.SetSliderValue(Xbox360Slider.RightTrigger, r[9]);

        // ----- Botoes de face: mapping POR POSICAO -----
        byte b1 = r[5];
        pad.SetButtonState(Xbox360Button.X, (b1 & 0x10) != 0); // []      (esquerda)
        pad.SetButtonState(Xbox360Button.A, (b1 & 0x20) != 0); // X       (baixo)
        pad.SetButtonState(Xbox360Button.B, (b1 & 0x40) != 0); // O       (direita)
        pad.SetButtonState(Xbox360Button.Y, (b1 & 0x80) != 0); // Triang. (cima)

        // ----- Shoulders, cliques de stick, Share/Options -----
        byte b2 = r[6];
        pad.SetButtonState(Xbox360Button.LeftShoulder,  (b2 & 0x01) != 0); // L1
        pad.SetButtonState(Xbox360Button.RightShoulder, (b2 & 0x02) != 0); // R1
        pad.SetButtonState(Xbox360Button.Back,          (b2 & 0x10) != 0); // Share
        pad.SetButtonState(Xbox360Button.Start,         (b2 & 0x20) != 0); // Options
        pad.SetButtonState(Xbox360Button.LeftThumb,     (b2 & 0x40) != 0); // L3
        pad.SetButtonState(Xbox360Button.RightThumb,    (b2 & 0x80) != 0); // R3

        // ----- PS -> Guide -----
        byte b3 = r[7];
        pad.SetButtonState(Xbox360Button.Guide, (b3 & 0x01) != 0);

        // ----- D-pad: nibble baixo de b1 (0..7 = direcoes, 8 = solto) -----
        int hat = b1 & 0x0F;
        bool up    = hat == 0 || hat == 1 || hat == 7;
        bool right = hat == 1 || hat == 2 || hat == 3;
        bool down  = hat == 3 || hat == 4 || hat == 5;
        bool left  = hat == 5 || hat == 6 || hat == 7;
        pad.SetButtonState(Xbox360Button.Up,    up);
        pad.SetButtonState(Xbox360Button.Right, right);
        pad.SetButtonState(Xbox360Button.Down,  down);
        pad.SetButtonState(Xbox360Button.Left,  left);
    }

    // Escala um eixo do DS4 (byte 0..255, centro calibrado) pra short do XInput.
    // Estica cada lado do centro pra alcancar o limite full (~32767), corrigindo
    // assimetria do hardware (ex.: centro=131 => -131..+124 vai pra -32768..+32767).
    // 'invert' nega o resultado pra acomodar a diferenca de convencao Y entre HID e XInput.
    static short ScaleAxis(byte v, byte center, bool invert)
    {
        int delta = v - center;
        if (Math.Abs(delta) <= DS4_AXIS_DEADZONE) return 0;

        int range = delta < 0 ? center : (255 - center);
        if (range <= 0) return 0;

        long scaled = (long)delta * 32767 / range;
        if (scaled >  32767) scaled =  32767;
        if (scaled < -32767) scaled = -32767; // evita -32768 pra simplificar inversao

        return (short)(invert ? -scaled : scaled);
    }

    // Calibracao identica a do exp 1: amostra ~500 ms de repouso pra achar o centro real.
    static byte[] CalibrateDs4Centers(HidStream stream, byte[] buffer)
    {
        Console.WriteLine($"Calibrando centros dos sticks do DS4: NAO TOQUE no controle por ~{DS4_CALIBRATION_MS} ms...");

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

    static string SafeName(HidDevice d)
    {
        try { return d.GetFriendlyName(); }
        catch { try { return d.GetProductName(); } catch { return "(sem nome)"; } }
    }
}
