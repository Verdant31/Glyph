using HidSharp;
using Nefarius.Drivers.HidHide;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

// =============================================================
//  Controller Mapper - POC
//  Experimento 5: passthrough COM remapeamento via perfil JSON.
//
//    dotnet run -- remap                              (default.json)
//    dotnet run -- remap profiles/swap-ab.json        (caminho explicito)
//    dotnet run -- rm    profiles/invert-y.json       (alias)
//
//  Estrutura identica ao exp 4 (HidHide + Xbox 360 virtual + loop), mas
//  o passo de traducao consulta um PERFIL JSON carregado no startup
//  (Profile.cs) em vez do mapping hardcoded. O exp 4 (PassthroughExp)
//  fica como referencia intacta de "fixed 1:1".
//
//  Regras do engine:
//    - Botoes ausentes no perfil  -> mapping padrao (DefaultButtonMap).
//    - Eixos ausentes             -> sem transform.
//    - Gatilhos L2/R2             -> sempre L2->LT, R2->RT (POC).
//    - Nomes desconhecidos        -> warning no startup, ignorados em runtime.
//    - Multiplas entradas DS4 mapeando o mesmo botao X360 -> OR (HashSet).
//
//  Go: o swap descrito no JSON e refletido no joy.cpl e dentro do jogo.
// =============================================================

internal static class RemapExp
{
    const ushort DS4_VID = 0x054C;
    const ushort DS4_PID = 0x09CC;
    const int DS4_AXIS_DEADZONE = 8;
    const int DS4_CALIBRATION_MS = 500;

    // =========================================================
    //  Entry point
    // =========================================================
    public static void Run(string[] args)
    {
        Console.WriteLine("=== Experimento 5 (remap): passthrough com perfil JSON ===");
        Console.WriteLine();

        // -------- 0) Carrega o perfil --------
        string profilePath = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
            ? args[1]
            : Path.Combine("profiles", "default.json");

        if (!File.Exists(profilePath))
        {
            Console.WriteLine($"Perfil nao encontrado: {profilePath}");
            Console.WriteLine("Uso: dotnet run -- remap [caminho-do-perfil.json]");
            Console.WriteLine("Exemplos em profiles/: default.json, swap-ab.json, invert-y.json");
            return;
        }

        Profile profile;
        try { profile = Profile.Load(profilePath); }
        catch (Exception ex)
        {
            Console.WriteLine($"Falha ao carregar perfil '{profilePath}': {ex.Message}");
            return;
        }

        Console.WriteLine($"Perfil   : {profile.Name}  ({profilePath})");
        if (!string.IsNullOrWhiteSpace(profile.Description))
            Console.WriteLine($"           {profile.Description}");
        ValidateProfileAndWarn(profile);
        Console.WriteLine();

        // -------- 1) ViGEmBus + Xbox 360 virtual --------
        ViGEmClient vigem;
        try { vigem = new ViGEmClient(); }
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
                Console.WriteLine($"DS4 nao encontrado (VID_{DS4_VID:X4} PID_{DS4_PID:X4}).");
                return;
            }

            string devicePath = ds4.GetFileSystemName();
            string instanceId = HideExp.PathToInstanceId(devicePath);
            string appPath = Environment.ProcessPath ?? "";

            Console.WriteLine($"DS4         : {SafeName(ds4)}");
            Console.WriteLine($"Instance ID : {instanceId}");
            Console.WriteLine($"App (allow) : {appPath}");
            Console.WriteLine();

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
                Console.WriteLine("HidHide ATIVO. DS4 deve ter sumido do joy.cpl.");

                pad.Connect();
                padConnected = true;
                Console.WriteLine("Xbox 360 virtual CONECTADO.");
                Console.WriteLine();

                // -------- 4) Abre o DS4 + calibra --------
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
                    Console.WriteLine($">> Perfil '{profile.Name}' ATIVO. Teste no joy.cpl e/ou jogo. <<");
                    Console.WriteLine("Ctrl+C para sair (restaura tudo automaticamente).");
                    Console.WriteLine();

                    // -------- 5) Loop: read -> ApplyProfile -> SubmitReport --------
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

                        ApplyProfile(buf, centers, profile, pad);
                        pad.SubmitReport();
                        reports++;

                        if (statusSw.ElapsedMilliseconds >= 500)
                        {
                            Console.WriteLine(
                                $"{DateTime.Now:HH:mm:ss.fff}  reports={reports,6}  " +
                                $"perfil={profile.Name}  " +
                                $"raw L({buf[1],3},{buf[2],3}) R({buf[3],3},{buf[4],3}) LT={buf[8],3} RT={buf[9],3}");
                            statusSw.Restart();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine($"Erro durante o remap: {ex.Message}");
            }
            finally
            {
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
                }
            }
        }
    }

    // =========================================================
    //  Engine: aplica o perfil num report DS4 -> pad X360
    // =========================================================
    static void ApplyProfile(byte[] r, byte[] centers, Profile profile, IXbox360Controller pad)
    {
        // Botoes: agrega em HashSet pra que multiplas entradas DS4 mapeando o
        // mesmo botao X360 funcionem como OR (e nao um sobrescrever o outro).
        var pressed = new HashSet<Xbox360Button>();

        void MapButton(string ds4Name, bool isPressed)
        {
            if (!isPressed) return;
            string x360Name = profile.ResolveButton(ds4Name) ?? DefaultButtonMap[ds4Name];
            if (X360ButtonByName.TryGetValue(x360Name, out var x360))
                pressed.Add(x360);
            // nome desconhecido ja foi avisado em ValidateProfileAndWarn
        }

        byte b1 = r[5];
        MapButton("Square",   (b1 & 0x10) != 0);
        MapButton("Cross",    (b1 & 0x20) != 0);
        MapButton("Circle",   (b1 & 0x40) != 0);
        MapButton("Triangle", (b1 & 0x80) != 0);

        byte b2 = r[6];
        MapButton("L1",      (b2 & 0x01) != 0);
        MapButton("R1",      (b2 & 0x02) != 0);
        MapButton("Share",   (b2 & 0x10) != 0);
        MapButton("Options", (b2 & 0x20) != 0);
        MapButton("L3",      (b2 & 0x40) != 0);
        MapButton("R3",      (b2 & 0x80) != 0);

        byte b3 = r[7];
        MapButton("PS", (b3 & 0x01) != 0);

        int hat = b1 & 0x0F;
        MapButton("DPadUp",    hat == 0 || hat == 1 || hat == 7);
        MapButton("DPadRight", hat == 1 || hat == 2 || hat == 3);
        MapButton("DPadDown",  hat == 3 || hat == 4 || hat == 5);
        MapButton("DPadLeft",  hat == 5 || hat == 6 || hat == 7);

        // Push: cada botao X360 conhecido recebe true se esta no set, false se nao.
        // Sem isso, um botao que estava pressionado no tick anterior ficaria preso.
        foreach (var btn in AllX360Buttons)
            pad.SetButtonState(btn, pressed.Contains(btn));

        // Eixos: aplica transform do perfil (invert XOR default, scale).
        // O Y default ja vem invertido (convencao HID->XInput); 'invert: true'
        // no perfil inverte DA PERSPECTIVA DO JOGO.
        pad.SetAxisValue(Xbox360Axis.LeftThumbX,  ApplyAxisTransform("LeftStickX",  r[1], centers[0], profile, defaultInvert: false));
        pad.SetAxisValue(Xbox360Axis.LeftThumbY,  ApplyAxisTransform("LeftStickY",  r[2], centers[1], profile, defaultInvert: true));
        pad.SetAxisValue(Xbox360Axis.RightThumbX, ApplyAxisTransform("RightStickX", r[3], centers[2], profile, defaultInvert: false));
        pad.SetAxisValue(Xbox360Axis.RightThumbY, ApplyAxisTransform("RightStickY", r[4], centers[3], profile, defaultInvert: true));

        // Gatilhos: fixos nesta POC (L2->LT, R2->RT, sempre).
        pad.SetSliderValue(Xbox360Slider.LeftTrigger,  r[8]);
        pad.SetSliderValue(Xbox360Slider.RightTrigger, r[9]);
    }

    static short ApplyAxisTransform(string axisName, byte raw, byte center, Profile profile, bool defaultInvert)
    {
        var transform = profile.ResolveAxis(axisName);
        bool finalInvert = defaultInvert ^ (transform?.Invert ?? false);
        double scale = transform?.Scale ?? 1.0;

        short value = ScaleAxis(raw, center, finalInvert);
        if (scale != 1.0)
        {
            long scaled = (long)(value * scale);
            if (scaled >  32767) scaled =  32767;
            if (scaled < -32767) scaled = -32767;
            value = (short)scaled;
        }
        return value;
    }

    // Identico ao do exp 4 (PassthroughExp.ScaleAxis): deadzone calibrada +
    // escala simetrica por lado do centro (corrige assimetria do hardware).
    static short ScaleAxis(byte v, byte center, bool invert)
    {
        int delta = v - center;
        if (Math.Abs(delta) <= DS4_AXIS_DEADZONE) return 0;

        int range = delta < 0 ? center : (255 - center);
        if (range <= 0) return 0;

        long scaled = (long)delta * 32767 / range;
        if (scaled >  32767) scaled =  32767;
        if (scaled < -32767) scaled = -32767;

        return (short)(invert ? -scaled : scaled);
    }

    // =========================================================
    //  Validacao: warning leve, nunca trava o loop
    // =========================================================
    static void ValidateProfileAndWarn(Profile profile)
    {
        if (profile.Buttons != null)
        {
            foreach (var (ds4Name, x360Name) in profile.Buttons)
            {
                if (!DefaultButtonMap.ContainsKey(ds4Name))
                    Console.WriteLine($"  WARN: entrada DS4 desconhecida no perfil: '{ds4Name}' (sera ignorada)");
                else if (!X360ButtonByName.ContainsKey(x360Name))
                    Console.WriteLine($"  WARN: saida Xbox 360 desconhecida: '{x360Name}' (entrada '{ds4Name}' nao tera efeito)");
            }
        }
        if (profile.Axes != null)
        {
            foreach (var axisName in profile.Axes.Keys)
            {
                if (axisName is not ("LeftStickX" or "LeftStickY" or "RightStickX" or "RightStickY"))
                    Console.WriteLine($"  WARN: eixo desconhecido no perfil: '{axisName}' (sera ignorado)");
            }
        }
    }

    // =========================================================
    //  Tabelas de mapping
    // =========================================================
    // DS4 (label fisico) -> Xbox 360 (nome do botao no schema do perfil)
    static readonly Dictionary<string, string> DefaultButtonMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Square"]    = "X",
        ["Cross"]     = "A",
        ["Circle"]    = "B",
        ["Triangle"]  = "Y",
        ["L1"]        = "LB",
        ["R1"]        = "RB",
        ["Share"]     = "Back",
        ["Options"]   = "Start",
        ["L3"]        = "LeftThumb",
        ["R3"]        = "RightThumb",
        ["PS"]        = "Guide",
        ["DPadUp"]    = "DPadUp",
        ["DPadRight"] = "DPadRight",
        ["DPadDown"]  = "DPadDown",
        ["DPadLeft"]  = "DPadLeft",
    };

    // Nome do schema -> enum do ViGEm
    static readonly Dictionary<string, Xbox360Button> X360ButtonByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"]          = Xbox360Button.A,
        ["B"]          = Xbox360Button.B,
        ["X"]          = Xbox360Button.X,
        ["Y"]          = Xbox360Button.Y,
        ["LB"]         = Xbox360Button.LeftShoulder,
        ["RB"]         = Xbox360Button.RightShoulder,
        ["Back"]       = Xbox360Button.Back,
        ["Start"]      = Xbox360Button.Start,
        ["LeftThumb"]  = Xbox360Button.LeftThumb,
        ["RightThumb"] = Xbox360Button.RightThumb,
        ["Guide"]      = Xbox360Button.Guide,
        ["DPadUp"]     = Xbox360Button.Up,
        ["DPadDown"]   = Xbox360Button.Down,
        ["DPadLeft"]   = Xbox360Button.Left,
        ["DPadRight"]  = Xbox360Button.Right,
    };

    static readonly Xbox360Button[] AllX360Buttons = X360ButtonByName.Values.Distinct().ToArray();

    // =========================================================
    //  Setup helpers (duplicados de PassthroughExp pra cada exp
    //  ser legivel standalone — POC valoriza autocontido)
    // =========================================================
    static byte[] CalibrateDs4Centers(HidStream stream, byte[] buffer)
    {
        Console.WriteLine($"Calibrando centros dos sticks: NAO TOQUE no controle por ~{DS4_CALIBRATION_MS} ms...");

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
        finally { stream.ReadTimeout = prevTimeout; }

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
