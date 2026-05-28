using HidSharp;
using Nefarius.Drivers.HidHide;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;

// =============================================================
//  Controller Mapper - POC
//  Experimento 7: deteccao automatica de jogo + troca de perfil.
//
//    dotnet run -- auto                          (profile-map.json)
//    dotnet run -- auto outro-mapa.json          (caminho explicito)
//    dotnet run -- a                             (alias)
//
//  Mesma estrutura do exp 6 (HidHide + virtual + DS4 + loop), mas:
//
//    1. Carrega um profile-map.json que diz "exe X -> perfil Y" e
//       pre-carrega TODOS os perfis referenciados (valida cedo).
//    2. Sobe um GameWatcher (WMI) que escuta inicio/fim dos processos
//       listados; eventos disparam em thread propria do WMI.
//    3. Mantem uma PILHA de jogos ativos (LIFO). O perfil atual e o do
//       topo, ou o default se a pilha estiver vazia. Cobre o caso de
//       dois jogos abertos ao mesmo tempo de forma previsivel:
//       o mais recente ganha; ao fechar, volta pro anterior.
//    4. _currentProfile e `volatile` — escrita no thread do WMI e
//       leitura no loop principal sao atomicas (referencia em x64).
//       Engine le _currentProfile a CADA TICK, entao o swap propaga
//       no tick seguinte sem reiniciar nada.
//
//  Engine compartilhado com RemapExp via membros 'internal' (mesmas
//  tabelas, mesma traducao DS4->X360+KB/M, mesma thread emissora de
//  mouse). Sem nova abstracao — POC valoriza diff minimo.
//
//  Go: abrir um jogo da lista swap-a pro perfil dele em ~1-2s; fechar
//  reverte. Empilhamento funciona. Sem regressao no 'remap'.
// =============================================================

internal static class AutoExp
{
    // Hot-swappable: escrita pela thread do WMI, lida pelo loop principal.
    // Volatile garante visibilidade sem cache; a referencia em si troca atomica.
    // Nunca mutamos um Profile carregado — sempre trocamos por outro inteiro.
    static volatile Profile? _currentProfile;

    public static void Run(string[] args)
    {
        Console.WriteLine("=== Experimento 7 (auto): troca automatica de perfil por jogo ===");
        Console.WriteLine();

        // -------- 0) Carrega profile-map e todos os perfis citados --------
        string mapPath = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
            ? args[1]
            : "profile-map.json";

        if (!File.Exists(mapPath))
        {
            Console.WriteLine($"profile-map nao encontrado: {mapPath}");
            Console.WriteLine("Uso: dotnet run -- auto [caminho-do-profile-map.json]");
            return;
        }

        ProfileMap map;
        try { map = ProfileMap.Load(mapPath); }
        catch (Exception ex)
        {
            Console.WriteLine($"Falha ao carregar profile-map '{mapPath}': {ex.Message}");
            return;
        }

        Console.WriteLine($"Map: {mapPath}");

        // Default profile e obrigatorio — sem ele, nao temos pra onde voltar.
        Profile defaultProfile;
        try { defaultProfile = Profile.Load(map.Default); }
        catch (Exception ex)
        {
            Console.WriteLine($"Falha ao carregar default '{map.Default}': {ex.Message}");
            return;
        }
        Console.WriteLine($"  default        -> {map.Default} ({defaultProfile.Name})");
        RemapExp.ValidateProfileAndWarn(defaultProfile);

        // Pre-carrega cada perfil citado. Perfil que falha vira warning e e
        // pulado — o jogo correspondente nao terá efeito, mas o auto continua.
        var profileCache = new Dictionary<string, Profile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (exe, profilePath) in map.Games)
        {
            try
            {
                var p = Profile.Load(profilePath);
                profileCache[exe] = p;
                Console.WriteLine($"  {exe,-22} -> {profilePath} ({p.Name})");
                RemapExp.ValidateProfileAndWarn(p);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  WARN: '{exe}' -> '{profilePath}' falhou ({ex.Message}); ignorado");
            }
        }

        _currentProfile = defaultProfile;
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
            Console.WriteLine($"Falha ao iniciar ViGEmClient: {ex.Message}");
            return;
        }

        using (vigem)
        {
            var pad = vigem.CreateXbox360Controller();

            // -------- 2) HidHide allowlist ANTES de enumerar (mesmo raciocinio do exp 6) --------
            string appPath = Environment.ProcessPath ?? "";
            HidHideControlService hh;
            try { hh = new HidHideControlService(); }
            catch (Exception ex)
            {
                Console.WriteLine($"Falha ao acessar HidHide: {ex.Message}");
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
            string instanceId = "";

            // -------- 3) GameWatcher + pilha de jogos ativos --------
            var stack = new Stack<string>();           // ordem cronologica de detecao
            object stackLock = new();

            void UpdateActiveProfile()
            {
                Profile target = defaultProfile;
                lock (stackLock)
                {
                    // Procura o topo cujo perfil esta cacheado (pula falhas de load).
                    while (stack.Count > 0)
                    {
                        var top = stack.Peek();
                        if (profileCache.TryGetValue(top, out var p)) { target = p; break; }
                        stack.Pop();
                    }
                }
                _currentProfile = target;
            }

            var watcher = new GameWatcher(map.Games.Keys);
            watcher.ProcessStarted += exe =>
            {
                lock (stackLock) { stack.Push(exe); }
                UpdateActiveProfile();
                Console.WriteLine($"[auto] + {exe} -> perfil '{_currentProfile?.Name}'");
            };
            watcher.ProcessStopped += exe =>
            {
                lock (stackLock)
                {
                    // Remove TODAS as ocorrencias deste exe (pode ter empilhado mais
                    // de uma vez se o mesmo jogo abriu/fechou em ciclos rapidos).
                    var keep = stack.Where(e => !string.Equals(e, exe, StringComparison.OrdinalIgnoreCase))
                                    .Reverse().ToList();
                    stack.Clear();
                    foreach (var e in keep) stack.Push(e);
                }
                UpdateActiveProfile();
                Console.WriteLine($"[auto] - {exe} -> perfil '{_currentProfile?.Name}'");
            };
            watcher.Start();

            // Initial scan: jogos JA rodando quando o auto subiu
            foreach (var running in watcher.ScanRunning())
            {
                lock (stackLock) { stack.Push(running); }
                Console.WriteLine($"[auto] ja rodando: {running}");
            }
            UpdateActiveProfile();
            Console.WriteLine($"[auto] perfil ativo no startup: '{_currentProfile?.Name}'");
            Console.WriteLine();

            using (watcher)
            try
            {
                if (!string.IsNullOrEmpty(appPath))
                {
                    hh.AddApplicationPath(appPath, throwIfInvalid: true);
                    weAllowed = true;
                }

                // -------- 4) Localiza DS4 fisico --------
                var ds4 = DeviceList.Local.GetHidDevices()
                    .FirstOrDefault(d => d.VendorID == RemapExp.DS4_VID && d.ProductID == RemapExp.DS4_PID);
                if (ds4 == null)
                {
                    Console.WriteLine($"DS4 nao encontrado (VID_{RemapExp.DS4_VID:X4} PID_{RemapExp.DS4_PID:X4}).");
                    return;
                }

                string devicePath = ds4.GetFileSystemName();
                instanceId = HideExp.PathToInstanceId(devicePath);

                Console.WriteLine($"DS4         : {RemapExp.SafeName(ds4)}");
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

                // -------- 5) HidHide blocklist + ativa + virtual --------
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

                // -------- 6) Abre DS4 + calibra --------
                if (!ds4.TryOpen(out HidStream opened))
                {
                    Console.WriteLine("Nao consegui abrir o DS4 (mesmo com allowlist). Abortando.");
                    return;
                }

                HidStream? stream = opened;
                bool running = true;
                Thread? mouseThread = null;
                try
                {
                    stream.ReadTimeout = 200;
                    int maxLen = 64;
                    try { maxLen = Math.Max(maxLen, ds4.GetMaxInputReportLength()); } catch { }
                    var buf = new byte[maxLen];
                    var canon = new byte[10];

                    byte[] centers = RemapExp.CalibrateDs4Centers(stream, buf);
                    Console.WriteLine();
                    Console.WriteLine(">> AUTO ATIVO. Abra/feche jogos da lista pra ver o perfil trocar. <<");
                    Console.WriteLine("Ctrl+C para sair (restaura tudo automaticamente).");
                    Console.WriteLine();

                    // -------- 7) Loop com hot-swap de perfil --------
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; running = false; };

                    RemapExp._previousKeys.Clear();
                    RemapExp._previousMouseBtns.Clear();
                    RemapExp._mouseAccumX = 0;
                    RemapExp._mouseAccumY = 0;
                    RemapExp._mouseVelX = 0;
                    RemapExp._mouseVelY = 0;

                    // Em auto mode, sempre subimos a thread de mouse: qualquer perfil
                    // do mapa pode usar 'mouse' nos eixos, e nao da pra prever isso
                    // ao startup. Se nenhum perfil usar, _mouseVelX/Y ficam em 0 e o
                    // loop spinna a custo desprezivel.
                    WinInput.BeginHighResTimer();
                    mouseThread = new Thread(() => RemapExp.MouseEmitLoop(() => running))
                    {
                        IsBackground = true,
                        Name = "mouse-emit",
                    };
                    mouseThread.Start();

                    long reports = 0;
                    var statusSw = System.Diagnostics.Stopwatch.StartNew();
                    var sinceLastReport = System.Diagnostics.Stopwatch.StartNew();
                    bool stallLogged = false;

                    while (running)
                    {
                        if (stream == null)
                        {
                            stream = RemapExp.TryReopenDs4(ds4);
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
                            RemapExp.ReleaseAllHeldInputs();
                            RemapExp.StopMouse();
                            stream.Dispose();
                            stream = null;
                            continue;
                        }

                        if (count >= 0 && RemapExp.TryNormalizeDs4(buf, count, canon))
                        {
                            sinceLastReport.Restart();
                            stallLogged = false;

                            // Le a referencia volatile UMA VEZ por tick — se o WMI
                            // trocar no meio do tick, pega no proximo (consistencia
                            // dentro do tick > frescor sub-tick).
                            var profile = _currentProfile ?? defaultProfile;
                            RemapExp.ApplyProfile(canon, centers, profile, pad);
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
                        else if (sinceLastReport.ElapsedMilliseconds >= RemapExp.DS4_STALL_MS)
                        {
                            if (!stallLogged)
                            {
                                Console.WriteLine(
                                    $"{DateTime.Now:HH:mm:ss.fff}  sem reports ha {sinceLastReport.ElapsedMilliseconds} ms — " +
                                    "DS4 pode ter sido agarrado por outro app (Steam Input?). Tentando reabrir...");
                                stallLogged = true;
                            }
                            RemapExp.ReleaseAllHeldInputs();
                            RemapExp.StopMouse();
                            stream.Dispose();
                            stream = null;
                        }
                    }
                }
                finally
                {
                    running = false;
                    RemapExp.StopMouse();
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
                Console.WriteLine($"Erro durante o auto: {ex.Message}");
            }
            finally
            {
                Console.WriteLine();
                Console.WriteLine("Encerrando: parando watcher, desconectando virtual, restaurando HidHide...");

                try { RemapExp.ReleaseAllHeldInputs(); }
                catch (Exception ex) { Console.WriteLine($"  warn: release KB/M falhou: {ex.Message}"); }

                try { if (padConnected) pad.Disconnect(); }
                catch (Exception ex) { Console.WriteLine($"  warn: pad.Disconnect falhou: {ex.Message}"); }

                try
                {
                    if (weBlocked) hh.RemoveBlockedInstanceId(instanceId);
                    if (weAllowed && !string.IsNullOrEmpty(appPath)) hh.RemoveApplicationPath(appPath);
                    hh.IsActive = prevActive;
                    Console.WriteLine("Pronto: DS4 visivel, virtual desconectado, HidHide restaurado.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"ATENCAO: falha ao restaurar HidHide ({ex.Message}).");
                }
            }
        }
    }
}
