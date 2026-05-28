using HidSharp;
using Nefarius.Drivers.HidHide;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

// =============================================================
//  Controller Mapper - POC
//  Experimento 5: passthrough COM remapeamento via perfil JSON.
//  Experimento 6: alem do X360 virtual, o perfil pode tambem mandar
//  teclas e cliques de mouse via SendInput (WinInput.cs).
//
//    dotnet run -- remap                              (default.json)
//    dotnet run -- remap profiles/swap-ab.json        (caminho explicito)
//    dotnet run -- remap profiles/kbm-demo.json       (exp 6: KB/M)
//    dotnet run -- rm    profiles/invert-y.json       (alias)
//
//  Estrutura identica ao exp 4 (HidHide + Xbox 360 virtual + loop), mas
//  o passo de traducao consulta um PERFIL JSON carregado no startup
//  (Profile.cs) em vez do mapping hardcoded. O exp 4 (PassthroughExp)
//  fica como referencia intacta de "fixed 1:1".
//
//  Dispatch por prefixo no valor do mapping (exp 6):
//    "A", "B", "X", ...        -> botao Xbox 360 (sem prefixo, default)
//    "key:<Name>"              -> tecla via SendInput
//    "mouse:<left|right|...>"  -> clique de mouse via SendInput
//  Pra eixos, AxisTransform.Mouse = "x"|"y" desvia o eixo do output
//  X360 pra movimento de mouse relativo.
//
//  Edge detection (necessaria pra SendInput):
//    - Teclas/cliques precisam de KeyDown na transicao false->true e
//      KeyUp na transicao true->false. O engine guarda o estado do
//      tick anterior (_previousKeys, _previousMouseBtns) e so dispara
//      eventos nas mudancas.
//    - Botoes X360 sao idempotentes (SetButtonState a cada tick), entao
//      nao precisam de edge detection.
//    - Movimento de mouse e CONTINUO e sai numa THREAD emissora de cadencia fixa
//      (MouseEmitLoop), desacoplada da taxa de report — o loop so atualiza a
//      velocidade-alvo (_mouseVelX/Y). Isso deixa a camera suave ate no Bluetooth.
//
//  Regras do engine:
//    - Botoes ausentes no perfil  -> mapping padrao (DefaultButtonMap).
//    - Eixos ausentes             -> sem transform.
//    - Gatilhos L2/R2             -> sempre L2->LT, R2->RT (POC).
//    - Nomes desconhecidos        -> warning no startup, ignorados em runtime.
//    - Multiplas entradas DS4 mapeando o mesmo botao X360 -> OR (HashSet).
//
//  Go (exp 5): o swap descrito no JSON e refletido no joy.cpl e jogo.
//  Go (exp 6): SendInput funciona DENTRO de um jogo real, nao so no
//  Notepad. Se um jogo ignorar (Raw Input puro), plano B = driver
//  Interception (modo kernel, fora do POC).
// =============================================================

internal static class RemapExp
{
    // Constantes e estado expostos como 'internal' pra que AutoExp (exp 7)
    // possa reusar o mesmo engine sem duplicar — single-use por processo.
    internal const ushort DS4_VID = 0x054C;
    internal const ushort DS4_PID = 0x09CC;
    internal const int DS4_AXIS_DEADZONE = 8;
    internal const int DS4_CALIBRATION_MS = 500;
    // Sem report valido por este tempo => assume que o DS4 foi agarrado por outro
    // app (ex.: Steam Input reagarra no alt-tab) e reabre o stream pra se recuperar.
    internal const int DS4_STALL_MS = 1500;

    // Estado de edge detection (exp 6). Estatico porque o engine e single-use
    // por processo: o entry point reseta no startup; cleanup libera tudo no shutdown.
    internal static readonly HashSet<VirtualKey> _previousKeys = new();
    internal static readonly HashSet<MouseButton> _previousMouseBtns = new();
    internal static double _mouseAccumX;   // fracao de pixel retida pelo emissor de mouse
    internal static double _mouseAccumY;
    // Velocidade-alvo do mouse em PX/SEGUNDO (escrita pelo loop de leitura a cada
    // report, lida pela thread emissora). Mouse e relativo: desacoplar a emissao da
    // taxa de report e o que deixa a camera suave no Bluetooth (taxa baixa + jitter).
    internal static double _mouseVelX;
    internal static double _mouseVelY;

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

            // -------- 2) HidHide: inicializa e allowlist do .exe PRIMEIRO --------
            // A allowlist e aplicada ANTES de enumerar o DS4 de proposito: se um
            // cloak ficou preso ATIVO de uma execucao anterior (crash antes do
            // finally, kill, driver em estado ruim), o DS4 fica oculto pra todo
            // processo fora da allowlist — inclusive este, no ponto da enumeracao.
            // Na ordem antiga a enumeracao vinha primeiro e, nesse caso, o app dava
            // 'DS4 nao encontrado' e saia ANTES de tocar no HidHide, sem nunca
            // conseguir se recuperar. Registrando o .exe primeiro, passamos a
            // enxergar o DS4 mesmo oculto e o app consegue se auto-curar.
            string appPath = Environment.ProcessPath ?? "";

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
            string instanceId = "";   // preenchido no passo 3; declarado aqui pra ficar visivel no finally

            try
            {
                if (!string.IsNullOrEmpty(appPath))
                {
                    hh.AddApplicationPath(appPath, throwIfInvalid: true);
                    weAllowed = true;
                }

                // -------- 3) Localiza o DS4 fisico (ja allowlisted: enxerga mesmo oculto) --------
                var ds4 = DeviceList.Local.GetHidDevices()
                    .FirstOrDefault(d => d.VendorID == DS4_VID && d.ProductID == DS4_PID);
                if (ds4 == null)
                {
                    Console.WriteLine($"DS4 nao encontrado (VID_{DS4_VID:X4} PID_{DS4_PID:X4}).");
                    return;
                }

                string devicePath = ds4.GetFileSystemName();
                instanceId = HideExp.PathToInstanceId(devicePath);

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

                // -------- 4) HidHide: blocklist do DS4 + ativa --------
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

                // -------- 5) Abre o DS4 + calibra --------
                if (!ds4.TryOpen(out HidStream opened))
                {
                    Console.WriteLine("Nao consegui abrir o DS4 (mesmo com allowlist). Abortando.");
                    return;
                }

                // Stream gerenciado manualmente (nao 'using') pra poder reabrir dentro do
                // loop quando outro app (ex.: Steam Input no alt-tab) agarra o DS4 e nossas
                // leituras secam. O finally abaixo descarta o stream que estiver ativo.
                HidStream? stream = opened;
                bool running = true;
                Thread? mouseThread = null;
                bool usesMouse = profile.Axes?.Values.Any(t => t.Mouse != null) == true;
                try
                {
                    stream.ReadTimeout = 200;

                    // Buffer dimensionado pro maior report do device: o DS4 via BT em
                    // modo full (0x11) tem 78 bytes — 64 (USB/0x01) nao caberia e a
                    // leitura falharia silenciosamente. canon = layout normalizado.
                    int maxLen = 64;
                    try { maxLen = Math.Max(maxLen, ds4.GetMaxInputReportLength()); } catch { }
                    var buf = new byte[maxLen];
                    var canon = new byte[10];

                    byte[] centers = CalibrateDs4Centers(stream, buf);
                    Console.WriteLine();
                    Console.WriteLine($">> Perfil '{profile.Name}' ATIVO. Teste no joy.cpl e/ou jogo. <<");
                    Console.WriteLine("Ctrl+C para sair (restaura tudo automaticamente).");
                    Console.WriteLine();

                    // -------- 6) Loop: read -> ApplyProfile -> SubmitReport --------
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; running = false; };

                    // Reset estado de KB/M (caso o exe seja reusado em algum cenario futuro).
                    _previousKeys.Clear();
                    _previousMouseBtns.Clear();
                    _mouseAccumX = 0;
                    _mouseAccumY = 0;
                    _mouseVelX = 0;
                    _mouseVelY = 0;

                    // Emissor de mouse em cadencia fixa e alta (desacoplado da taxa de
                    // report). So sobe se o perfil usa mouse. BeginHighResTimer deixa o
                    // Thread.Sleep curto valer (~1-2ms em vez dos ~15ms padrao).
                    if (usesMouse)
                    {
                        WinInput.BeginHighResTimer();
                        mouseThread = new Thread(() => MouseEmitLoop(() => running))
                        {
                            IsBackground = true,
                            Name = "mouse-emit",
                        };
                        mouseThread.Start();
                    }

                    long reports = 0;
                    var statusSw = System.Diagnostics.Stopwatch.StartNew();
                    var sinceLastReport = System.Diagnostics.Stopwatch.StartNew();
                    bool stallLogged = false;

                    while (running)
                    {
                        // Stream caiu (estagnacao ou IOException): tenta reabrir ate conseguir
                        // ou ate o usuario sair. Reusa os 'centers' ja calibrados.
                        if (stream == null)
                        {
                            stream = TryReopenDs4(ds4);
                            if (stream == null) { Thread.Sleep(300); continue; }
                            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  DS4 reaberto, retomando leitura.");
                            sinceLastReport.Restart();
                            stallLogged = false;
                        }

                        int count;
                        try { count = stream.Read(buf, 0, buf.Length); }
                        catch (TimeoutException) { count = -1; }
                        catch (IOException ex)
                        {
                            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  leitura caiu ({ex.Message}); reabrindo DS4...");
                            ReleaseAllHeldInputs();
                            StopMouse();
                            stream.Dispose();
                            stream = null;
                            continue;
                        }

                        if (count >= 0 && TryNormalizeDs4(buf, count, canon))
                        {
                            sinceLastReport.Restart();
                            stallLogged = false;

                            ApplyProfile(canon, centers, profile, pad);
                            pad.SubmitReport();
                            reports++;

                            if (statusSw.ElapsedMilliseconds >= 500)
                            {
                                Console.WriteLine(
                                    $"{DateTime.Now:HH:mm:ss.fff}  reports={reports,6}  " +
                                    $"perfil={profile.Name}  " +
                                    $"raw L({canon[1],3},{canon[2],3}) R({canon[3],3},{canon[4],3}) LT={canon[8],3} RT={canon[9],3}");
                                statusSw.Restart();
                            }
                        }
                        else if (sinceLastReport.ElapsedMilliseconds >= DS4_STALL_MS)
                        {
                            // Estagnou: nenhum report valido por DS4_STALL_MS. Solta inputs
                            // presos (evita tecla/clique travado), fecha e reabre no proximo giro.
                            if (!stallLogged)
                            {
                                Console.WriteLine(
                                    $"{DateTime.Now:HH:mm:ss.fff}  sem reports ha {sinceLastReport.ElapsedMilliseconds} ms — " +
                                    "DS4 pode ter sido agarrado por outro app (Steam Input?). Tentando reabrir...");
                                stallLogged = true;
                            }
                            ReleaseAllHeldInputs();
                            StopMouse();
                            stream.Dispose();
                            stream = null;
                        }
                    }
                }
                finally
                {
                    running = false;
                    StopMouse();
                    if (mouseThread != null)
                    {
                        try { mouseThread.Join(500); } catch { }
                        WinInput.EndHighResTimer();
                    }
                    stream?.Dispose();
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

                // Solta qualquer tecla/clique que tenha ficado pressionada (exp 6).
                // Sem isso, sair com Ctrl+C enquanto o usuario segura um botao
                // mapeado pra tecla deixaria o OS achando que a tecla ainda esta
                // pressionada.
                try { ReleaseAllHeldInputs(); }
                catch (Exception ex) { Console.WriteLine($"  warn: release KB/M falhou: {ex.Message}"); }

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
    //  Engine: aplica o perfil num report DS4 -> X360 + KB/M
    // =========================================================
    internal static void ApplyProfile(byte[] r, byte[] centers, Profile profile, IXbox360Controller pad)
    {
        // Coleta o estado deste tick em tres sets separados (um por canal de saida).
        // HashSet garante que multiplas entradas DS4 mapeando o mesmo alvo viram OR.
        var pressedX360  = new HashSet<Xbox360Button>();
        var pressedKeys  = new HashSet<VirtualKey>();
        var pressedMouse = new HashSet<MouseButton>();

        void MapButton(string ds4Name, bool isPressed)
        {
            if (!isPressed) return;
            string target = profile.ResolveButton(ds4Name) ?? DefaultButtonMap[ds4Name];
            DispatchButtonTarget(target, pressedX360, pressedKeys, pressedMouse);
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

        // -------- Eixos: keys OU mouse OU X360 (mutuamente exclusivos por eixo) --------
        // Pra cada eixo: se keyNeg/keyPos presentes, vira tecla digital (acumula em
        // pressedKeys); senao se 'mouse' presente, acumula no delta de mouse; senao,
        // calcula valor X360 normal. O Y default ja vem invertido (convencao
        // HID->XInput); 'invert: true' no perfil inverte DA PERSPECTIVA DO JOGO (XOR).
        // Resolvido ANTES de EmitKeyEdges pra que as teclas de eixo entrem no mesmo
        // set e ganhem edge detection junto com as teclas de botao.
        short lx = ResolveAxisOutput("LeftStickX",  r[1], centers[0], profile, defaultInvertX360: false, pressedKeys);
        short ly = ResolveAxisOutput("LeftStickY",  r[2], centers[1], profile, defaultInvertX360: true,  pressedKeys);
        short rx = ResolveAxisOutput("RightStickX", r[3], centers[2], profile, defaultInvertX360: false, pressedKeys);
        short ry = ResolveAxisOutput("RightStickY", r[4], centers[3], profile, defaultInvertX360: true,  pressedKeys);

        // -------- Push: X360 buttons (idempotente, sem edge detection) --------
        foreach (var btn in AllX360Buttons)
            pad.SetButtonState(btn, pressedX360.Contains(btn));

        // -------- Push: teclas (edge-detected via _previousKeys) --------
        // Inclui teclas de botao E de eixo (WASD), coletadas acima.
        EmitKeyEdges(pressedKeys);

        // -------- Push: cliques de mouse (edge-detected via _previousMouseBtns) --------
        EmitMouseButtonEdges(pressedMouse);

        pad.SetAxisValue(Xbox360Axis.LeftThumbX,  lx);
        pad.SetAxisValue(Xbox360Axis.LeftThumbY,  ly);
        pad.SetAxisValue(Xbox360Axis.RightThumbX, rx);
        pad.SetAxisValue(Xbox360Axis.RightThumbY, ry);

        // -------- Mouse: o movimento sai na thread emissora (cadencia fixa) --------
        // (ResolveAxisOutput acima ja atualizou a velocidade-alvo _mouseVelX/Y)

        // -------- Gatilhos: fixos nesta POC (L2->LT, R2->RT, sempre) --------
        pad.SetSliderValue(Xbox360Slider.LeftTrigger,  r[8]);
        pad.SetSliderValue(Xbox360Slider.RightTrigger, r[9]);
    }

    // Despacha um target de botao pro set correto (X360 / tecla / mouse-btn).
    // Targets desconhecidos foram avisados em ValidateProfileAndWarn; aqui sao
    // silenciosamente ignorados pra nao spammar o console em runtime.
    static void DispatchButtonTarget(string target,
        HashSet<Xbox360Button> x360, HashSet<VirtualKey> keys, HashSet<MouseButton> mouse)
    {
        if (target.StartsWith("key:", StringComparison.OrdinalIgnoreCase))
        {
            string name = target.Substring(4);
            if (WinInput.KeyByName.TryGetValue(name, out var vk))
                keys.Add(vk);
        }
        else if (target.StartsWith("mouse:", StringComparison.OrdinalIgnoreCase))
        {
            string name = target.Substring(6);
            if (WinInput.MouseButtonByName.TryGetValue(name, out var mb))
                mouse.Add(mb);
        }
        else
        {
            if (X360ButtonByName.TryGetValue(target, out var x360btn))
                x360.Add(x360btn);
        }
    }

    // Emite KeyDown nas teclas que entraram, KeyUp nas que sairam, atualiza
    // _previousKeys. SendKey faz SendInput de 1 evento — barato.
    static void EmitKeyEdges(HashSet<VirtualKey> nowPressed)
    {
        foreach (var vk in nowPressed)
            if (!_previousKeys.Contains(vk)) WinInput.SendKey(vk, keyDown: true);
        foreach (var vk in _previousKeys)
            if (!nowPressed.Contains(vk)) WinInput.SendKey(vk, keyDown: false);

        _previousKeys.Clear();
        _previousKeys.UnionWith(nowPressed);
    }

    static void EmitMouseButtonEdges(HashSet<MouseButton> nowPressed)
    {
        foreach (var mb in nowPressed)
            if (!_previousMouseBtns.Contains(mb)) WinInput.SendMouseButton(mb, down: true);
        foreach (var mb in _previousMouseBtns)
            if (!nowPressed.Contains(mb)) WinInput.SendMouseButton(mb, down: false);

        _previousMouseBtns.Clear();
        _previousMouseBtns.UnionWith(nowPressed);
    }

    // Para um eixo: se keyNeg/keyPos presentes, dispara tecla(s) digitais e
    // retorna 0; senao se 'mouse' presente, acumula delta de mouse e retorna 0
    // (o output X360 deste eixo fica em repouso). Senao, aplica o transform
    // padrao (deadzone + scale simetrico + invert XOR).
    static short ResolveAxisOutput(string axisName, byte raw, byte center, Profile profile,
        bool defaultInvertX360, HashSet<VirtualKey> pressedKeys)
    {
        var transform = profile.ResolveAxis(axisName);

        // Caminho de teclas (exp 7): stick -> WASD. Prioridade sobre mouse.
        if (transform?.KeyNeg != null || transform?.KeyPos != null)
        {
            // Mesma normalizacao do mouse: stick pro lado negativo (esquerda/cima)
            // => norm < 0. 'invert: true' ainda troca os lados se o usuario quiser.
            double norm = NormalizeStick(raw, center, transform!.Invert);
            double thr = transform.Threshold > 0 ? transform.Threshold : 0.5;

            if (norm <= -thr && transform.KeyNeg != null
                && WinInput.KeyByName.TryGetValue(transform.KeyNeg, out var vkNeg))
                pressedKeys.Add(vkNeg);
            if (norm >= thr && transform.KeyPos != null
                && WinInput.KeyByName.TryGetValue(transform.KeyPos, out var vkPos))
                pressedKeys.Add(vkPos);

            return 0; // X360 axis silenciado neste eixo
        }

        // Caminho de mouse (exp 6)
        if (transform?.Mouse != null)
        {
            // Sem default-invert no caminho de mouse: stick UP (delta negativo
            // apos centrar) -> cursor pra cima (Y negativo na tela). Direto.
            // 'invert: true' no perfil ainda funciona se o usuario quiser
            // estilo flight sim no mouse.
            double norm = NormalizeStick(raw, center, transform.Invert);
            double vel = norm * transform.Sensitivity;   // px/segundo na deflexao atual

            // Seta a velocidade-alvo; a thread emissora (MouseEmitLoop) converte em
            // movimento suave e regular, independente de quando o proximo report chega.
            if (transform.Mouse.Equals("x", StringComparison.OrdinalIgnoreCase))
                _mouseVelX = vel;
            else if (transform.Mouse.Equals("y", StringComparison.OrdinalIgnoreCase))
                _mouseVelY = vel;
            // axis name desconhecido -> warning ja foi dado em validate, ignora

            return 0; // X360 axis silenciado neste eixo
        }

        // Caminho X360 (existente do exp 5)
        bool finalInvert = defaultInvertX360 ^ (transform?.Invert ?? false);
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

    // Thread emissora de mouse: roda em cadencia fixa e alta, independente da taxa de
    // report do DS4. A cada tick move o cursor por (velocidade * dt), retendo a fracao
    // de pixel pro proximo tick. E isso que deixa a camera suave no Bluetooth: mesmo que
    // a posicao do stick so atualize a ~60-125Hz, o cursor anda em passos pequenos e
    // regulares na velocidade implicada pela ultima deflexao lida.
    // Nota: _mouseVelX/Y sao escritos por outra thread (o loop de leitura); a corrida e
    // benigna (no pior caso uma velocidade defasada por ~1 tick).
    internal static void MouseEmitLoop(Func<bool> isRunning)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        double last = 0;
        while (isRunning())
        {
            double now = sw.Elapsed.TotalSeconds;
            double dt = now - last;
            last = now;
            if (dt > 0.05) dt = 0.05; // clamp: se a thread atrasou (GC etc), evita salto grande

            _mouseAccumX += _mouseVelX * dt;
            _mouseAccumY += _mouseVelY * dt;
            int dx = (int)_mouseAccumX; _mouseAccumX -= dx;
            int dy = (int)_mouseAccumY; _mouseAccumY -= dy;
            if (dx != 0 || dy != 0) WinInput.MoveMouseRelative(dx, dy);

            Thread.Sleep(2);
        }
    }

    // Para o mouse imediatamente (zera velocidade e fracao). Chamado quando os reports
    // somem (stall/IOException) pra o cursor nao continuar derivando, e na saida.
    internal static void StopMouse()
    {
        _mouseVelX = 0;
        _mouseVelY = 0;
        _mouseAccumX = 0;
        _mouseAccumY = 0;
    }

    // Normaliza um eixo do DS4 (byte centrado) pra -1..+1 com deadzone +
    // escala simetrica por lado. Usado SO no caminho de mouse (X360 usa
    // ScaleAxis direto pra ir pra short).
    static double NormalizeStick(byte raw, byte center, bool invert)
    {
        int delta = raw - center;
        if (Math.Abs(delta) <= DS4_AXIS_DEADZONE) return 0;
        int range = delta < 0 ? center : (255 - center);
        if (range <= 0) return 0;
        double norm = (double)delta / range;
        if (norm >  1) norm =  1;
        if (norm < -1) norm = -1;
        return invert ? -norm : norm;
    }

    // Solta tudo que esta segurado no exit (Ctrl+C, exception, etc).
    // Sem isso, o OS continua "vendo" a tecla/botao pressionada apos a saida.
    internal static void ReleaseAllHeldInputs()
    {
        foreach (var vk in _previousKeys) WinInput.SendKey(vk, keyDown: false);
        _previousKeys.Clear();
        foreach (var mb in _previousMouseBtns) WinInput.SendMouseButton(mb, down: false);
        _previousMouseBtns.Clear();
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
    internal static void ValidateProfileAndWarn(Profile profile)
    {
        if (profile.Buttons != null)
        {
            foreach (var (ds4Name, target) in profile.Buttons)
            {
                if (!DefaultButtonMap.ContainsKey(ds4Name))
                {
                    Console.WriteLine($"  WARN: entrada DS4 desconhecida no perfil: '{ds4Name}' (sera ignorada)");
                    continue;
                }

                // Reconhece o tipo de target pelo prefixo (exp 6).
                if (target.StartsWith("key:", StringComparison.OrdinalIgnoreCase))
                {
                    string name = target.Substring(4);
                    if (!WinInput.KeyByName.ContainsKey(name))
                        Console.WriteLine($"  WARN: tecla desconhecida: 'key:{name}' (entrada '{ds4Name}' nao tera efeito)");
                }
                else if (target.StartsWith("mouse:", StringComparison.OrdinalIgnoreCase))
                {
                    string name = target.Substring(6);
                    if (!WinInput.MouseButtonByName.ContainsKey(name))
                        Console.WriteLine($"  WARN: botao de mouse desconhecido: 'mouse:{name}' (entrada '{ds4Name}' nao tera efeito)");
                }
                else
                {
                    if (!X360ButtonByName.ContainsKey(target))
                        Console.WriteLine($"  WARN: saida Xbox 360 desconhecida: '{target}' (entrada '{ds4Name}' nao tera efeito; use prefixo 'key:' ou 'mouse:' pra KB/M)");
                }
            }
        }
        if (profile.Axes != null)
        {
            foreach (var (axisName, transform) in profile.Axes)
            {
                if (axisName is not ("LeftStickX" or "LeftStickY" or "RightStickX" or "RightStickY"))
                {
                    Console.WriteLine($"  WARN: eixo desconhecido no perfil: '{axisName}' (sera ignorado)");
                    continue;
                }

                if (transform.Mouse != null
                    && !transform.Mouse.Equals("x", StringComparison.OrdinalIgnoreCase)
                    && !transform.Mouse.Equals("y", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"  WARN: eixo '{axisName}' tem mouse='{transform.Mouse}' invalido (use 'x' ou 'y'); eixo nao tera efeito");
                }

                if (transform.KeyNeg != null && !WinInput.KeyByName.ContainsKey(transform.KeyNeg))
                    Console.WriteLine($"  WARN: eixo '{axisName}' tem keyNeg='{transform.KeyNeg}' desconhecida (sera ignorada)");
                if (transform.KeyPos != null && !WinInput.KeyByName.ContainsKey(transform.KeyPos))
                    Console.WriteLine($"  WARN: eixo '{axisName}' tem keyPos='{transform.KeyPos}' desconhecida (sera ignorada)");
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

    // Normaliza um input report do DS4 pro layout canonico (canon[1]=LX, [2]=LY,
    // [3]=RX, [4]=RY, [5..7]=botoes, [8]=L2, [9]=R2), aceitando os dois formatos:
    //   0x01 = USB / BT basico       -> dados em raw[1..9]   (offset 0)
    //   0x11 = BT full (giro/touch)  -> dados em raw[3..11]  (offset +2)
    // O DS4 via BT troca pro 0x11 (e fica nele ate religar) quando um app le o
    // feature report 0x02 — Steam Input e jogos SDL2 fazem isso. Sem normalizar, todo
    // report 0x11 era descartado e o input "sumia". Retorna false pro que nao reconhece.
    internal static bool TryNormalizeDs4(byte[] raw, int count, byte[] canon)
    {
        int off;
        if      (count >= 10 && raw[0] == 0x01) off = 0;   // USB / BT basico
        else if (count >= 12 && raw[0] == 0x11) off = 2;   // BT full
        else return false;

        canon[0] = 0x01;
        Array.Copy(raw, 1 + off, canon, 1, 9);             // LX,LY,RX,RY,btn1,btn2,btn3,L2,R2
        return true;
    }

    // Uma tentativa de reabrir o DS4 apos o stream cair. Re-enumera por VID/PID
    // (a conexao pode ter trocado de path, ex.: re-pareamento BT) com fallback pra
    // referencia atual, e abre com o mesmo timeout. Retorna null se nao conseguir.
    internal static HidStream? TryReopenDs4(HidDevice fallback)
    {
        try
        {
            var dev = DeviceList.Local.GetHidDevices()
                .FirstOrDefault(d => d.VendorID == DS4_VID && d.ProductID == DS4_PID) ?? fallback;
            if (dev.TryOpen(out HidStream s))
            {
                s.ReadTimeout = 200;
                return s;
            }
        }
        catch { /* device sumiu/ocupado: chamador faz backoff e tenta de novo */ }
        return null;
    }

    internal static byte[] CalibrateDs4Centers(HidStream stream, byte[] buffer)
    {
        Console.WriteLine($"Calibrando centros dos sticks: NAO TOQUE no controle por ~{DS4_CALIBRATION_MS} ms...");

        int prevTimeout = stream.ReadTimeout;
        stream.ReadTimeout = 100;

        var canon = new byte[10];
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
                if (!TryNormalizeDs4(buffer, n, canon)) continue;

                sums[0] += canon[1];
                sums[1] += canon[2];
                sums[2] += canon[3];
                sums[3] += canon[4];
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

    internal static string SafeName(HidDevice d)
    {
        try { return d.GetFriendlyName(); }
        catch { try { return d.GetProductName(); } catch { return "(sem nome)"; } }
    }
}
