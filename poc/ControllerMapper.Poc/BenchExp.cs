using System.Diagnostics;
using HidSharp;
using Nefarius.Drivers.HidHide;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;

// =============================================================
//  Controller Mapper - POC
//  Experimento 8: medicao instrumentada de overhead.
//
//    dotnet run -- bench                              (default.json)
//    dotnet run -- bench profiles/kbm-wasd.json       (pior caso)
//    dotnet run -- b     profiles/swap-ab.json        (alias)
//
//  Roda o mesmo loop de producao do RemapExp/AutoExp (HidHide + virtual
//  + leitura DS4 + ApplyProfile + SubmitReport) mas envolto em Stopwatch
//  pra quantificar o overhead que NOS adicionamos por tick.
//
//  Mede SO o que da pra medir em software:
//    per-tick overhead  = stream.Read retornar -> SubmitReport retornar
//    inter-report time  = entre dois stream.Read consecutivos (cadencia DS4)
//
//  NAO mede end-to-end (botao fisico -> jogo responde) — isso exigiria
//  camera de alta velocidade ou fotodiodo. Limite honesto do POC.
//
//  Bar (roadmap): avg < 2 ms; p99 < 5 ms; max < 20 ms.
// =============================================================

internal static class BenchExp
{
    // 10k samples = ~10-30s de medicao continua (cobre bem o histograma sem
    // bagunçar com fases iniciais de aquecimento de JIT/cache).
    const int BUFFER_SIZE = 10_000;
    const int STATUS_INTERVAL_MS = 5_000;

    public static void Run(string[] args)
    {
        Console.WriteLine("=== Experimento 8 (bench): medicao instrumentada de overhead ===");
        Console.WriteLine();

        // -------- 0) Carrega perfil --------
        string profilePath = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
            ? args[1]
            : Path.Combine("profiles", "default.json");

        if (!File.Exists(profilePath))
        {
            Console.WriteLine($"Perfil nao encontrado: {profilePath}");
            Console.WriteLine("Uso: dotnet run -- bench [caminho-do-perfil.json]");
            return;
        }

        Profile profile;
        try { profile = Profile.Load(profilePath); }
        catch (Exception ex) { Console.WriteLine($"Falha ao carregar perfil: {ex.Message}"); return; }

        Console.WriteLine($"Perfil   : {profile.Name}  ({profilePath})");
        if (!string.IsNullOrWhiteSpace(profile.Description))
            Console.WriteLine($"           {profile.Description}");
        RemapExp.ValidateProfileAndWarn(profile);
        Console.WriteLine($"Timer    : Stopwatch.Frequency = {Stopwatch.Frequency:N0} ticks/s (resolucao ~{1e9 / Stopwatch.Frequency:F1} ns)");
        Console.WriteLine();

        // -------- 1) ViGEmBus + virtual --------
        ViGEmClient vigem;
        try { vigem = new ViGEmClient(); }
        catch (VigemBusNotFoundException)
        {
            Console.WriteLine("ViGEmBus nao encontrado. Rode setup.ps1 e REINICIE o Windows.");
            return;
        }
        catch (Exception ex) { Console.WriteLine($"Falha ao iniciar ViGEmClient: {ex.Message}"); return; }

        using (vigem)
        {
            var pad = vigem.CreateXbox360Controller();

            // -------- 2) HidHide allowlist antes da enumeracao --------
            string appPath = Environment.ProcessPath ?? "";
            HidHideControlService hh;
            try { hh = new HidHideControlService(); }
            catch (Exception ex) { Console.WriteLine($"Falha ao acessar HidHide: {ex.Message}"); return; }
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

            try
            {
                if (!string.IsNullOrEmpty(appPath))
                {
                    hh.AddApplicationPath(appPath, throwIfInvalid: true);
                    weAllowed = true;
                }

                // -------- 3) Localiza DS4 + valida instance id --------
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
                Console.WriteLine();

                if (string.IsNullOrEmpty(instanceId)
                    || !instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)
                    || instanceId.Length < "HID\\VID_0000&PID_0000\\X".Length)
                {
                    Console.WriteLine($"Instance ID invalido: '{instanceId}'. Abortando.");
                    return;
                }

                // -------- 4) HidHide blocklist + virtual --------
                if (!hh.BlockedInstanceIds.Contains(instanceId))
                {
                    hh.AddBlockedInstanceId(instanceId);
                    weBlocked = true;
                }
                hh.IsActive = true;
                pad.Connect();
                padConnected = true;
                Console.WriteLine("Pipeline pronto: HidHide ATIVO, X360 virtual CONECTADO.");
                Console.WriteLine();

                // -------- 5) Abre DS4 + calibra (fora da medicao) --------
                if (!ds4.TryOpen(out HidStream opened))
                {
                    Console.WriteLine("Nao consegui abrir o DS4. Abortando.");
                    return;
                }

                using (var stream = opened)
                {
                    stream.ReadTimeout = 200;
                    int maxLen = 64;
                    try { maxLen = Math.Max(maxLen, ds4.GetMaxInputReportLength()); } catch { }
                    var buf = new byte[maxLen];
                    var canon = new byte[10];

                    byte[] centers = RemapExp.CalibrateDs4Centers(stream, buf);
                    Console.WriteLine();
                    Console.WriteLine(">> Mexa no controle pra gerar reports (idle tambem mede). Ctrl+C pra summary final. <<");
                    Console.WriteLine();

                    // Reset estado de KB/M e mouse vel (perfis pesados usam)
                    RemapExp._previousKeys.Clear();
                    RemapExp._previousMouseBtns.Clear();
                    RemapExp._mouseAccumX = 0;
                    RemapExp._mouseAccumY = 0;
                    RemapExp._mouseVelX = 0;
                    RemapExp._mouseVelY = 0;

                    // Sobe a thread de mouse se o perfil usar — mantem fidelidade
                    // ao caminho de producao (contencao de CPU realista).
                    bool usesMouse = profile.Axes?.Values.Any(t => t.Mouse != null) == true;
                    bool running = true;
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; running = false; };

                    Thread? mouseThread = null;
                    if (usesMouse)
                    {
                        WinInput.BeginHighResTimer();
                        mouseThread = new Thread(() => RemapExp.MouseEmitLoop(() => running))
                        {
                            IsBackground = true, Name = "mouse-emit",
                        };
                        mouseThread.Start();
                    }

                    // -------- 6) Loop instrumentado --------
                    // Circular buffer: applyTicks[i % N] = ticks do hot path no tick i.
                    // interTicks[i % N] = ticks entre Read i-1 e Read i.
                    var applyTicks = new long[BUFFER_SIZE];
                    var interTicks = new long[BUFFER_SIZE];
                    long applyCount = 0;   // total observado (pode passar de N)
                    long interCount = 0;
                    long maxApplyTicks = 0;
                    long maxInterTicks = 0;

                    long startTs = Stopwatch.GetTimestamp();
                    long lastReadTs = 0;
                    long statusEveryTicks = Stopwatch.Frequency * STATUS_INTERVAL_MS / 1000L;
                    long nextStatusAt = startTs + statusEveryTicks;

                    try
                    {
                        while (running)
                        {
                            int count;
                            try { count = stream.Read(buf, 0, buf.Length); }
                            catch (TimeoutException) { continue; }
                            catch (IOException ex) { Console.WriteLine($"Leitura caiu: {ex.Message}"); break; }

                            long readReturnTs = Stopwatch.GetTimestamp();

                            // Jitter entre reports (cadencia da fonte; nao e nosso overhead).
                            if (lastReadTs != 0)
                            {
                                long delta = readReturnTs - lastReadTs;
                                interTicks[(int)(interCount % BUFFER_SIZE)] = delta;
                                interCount++;
                                if (delta > maxInterTicks) maxInterTicks = delta;
                            }
                            lastReadTs = readReturnTs;

                            if (!RemapExp.TryNormalizeDs4(buf, count, canon))
                                continue; // report nao reconhecido — nao mede

                            // ============ HOT PATH MEDIDO ============
                            long t0 = Stopwatch.GetTimestamp();
                            RemapExp.ApplyProfile(canon, centers, profile, pad);
                            pad.SubmitReport();
                            long t1 = Stopwatch.GetTimestamp();
                            // =========================================

                            long applyDelta = t1 - t0;
                            applyTicks[(int)(applyCount % BUFFER_SIZE)] = applyDelta;
                            applyCount++;
                            if (applyDelta > maxApplyTicks) maxApplyTicks = applyDelta;

                            if (readReturnTs >= nextStatusAt)
                            {
                                PrintStats(applyTicks, applyCount, interTicks, interCount,
                                    maxApplyTicks, maxInterTicks);
                                nextStatusAt = readReturnTs + statusEveryTicks;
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

                        // -------- Summary final --------
                        long endTs = Stopwatch.GetTimestamp();
                        double elapsedSec = (endTs - startTs) * 1.0 / Stopwatch.Frequency;
                        PrintFinalSummary(profile, profilePath,
                            applyTicks, applyCount, interTicks, interCount,
                            maxApplyTicks, maxInterTicks, elapsedSec);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine($"Erro durante bench: {ex.Message}");
            }
            finally
            {
                Console.WriteLine();
                Console.WriteLine("Encerrando: restaurando HidHide e desconectando virtual...");
                try { RemapExp.ReleaseAllHeldInputs(); } catch { }
                try { if (padConnected) pad.Disconnect(); }
                catch (Exception ex) { Console.WriteLine($"  warn: pad.Disconnect falhou: {ex.Message}"); }
                try
                {
                    if (weBlocked) hh.RemoveBlockedInstanceId(instanceId);
                    if (weAllowed && !string.IsNullOrEmpty(appPath)) hh.RemoveApplicationPath(appPath);
                    hh.IsActive = prevActive;
                    Console.WriteLine("Pronto: DS4 visivel, virtual desconectado, HidHide restaurado.");
                }
                catch (Exception ex) { Console.WriteLine($"ATENCAO: falha ao restaurar HidHide ({ex.Message})."); }
            }
        }
    }

    // -------- Stats helpers --------

    static void PrintStats(long[] applyTicks, long applyCount, long[] interTicks, long interCount,
        long maxApplyTicks, long maxInterTicks)
    {
        int applyN = (int)Math.Min(applyCount, BUFFER_SIZE);
        int interN = (int)Math.Min(interCount, BUFFER_SIZE);
        if (applyN == 0) return;

        var apply = SortedCopy(applyTicks, applyN);
        var inter = interN > 0 ? SortedCopy(interTicks, interN) : Array.Empty<long>();

        Console.WriteLine(
            $"[bench] {DateTime.Now:HH:mm:ss.fff}  " +
            $"N={applyCount,7}  " +
            $"avg={MsAvg(apply):F3}ms  " +
            $"p50={MsAt(apply, 0.50):F3}ms  " +
            $"p95={MsAt(apply, 0.95):F3}ms  " +
            $"p99={MsAt(apply, 0.99):F3}ms  " +
            $"max={Ms(maxApplyTicks):F3}ms  " +
            $"|  inter avg={(inter.Length > 0 ? MsAvg(inter) : 0):F2}ms");
    }

    static void PrintFinalSummary(Profile profile, string profilePath,
        long[] applyTicks, long applyCount, long[] interTicks, long interCount,
        long maxApplyTicks, long maxInterTicks, double elapsedSec)
    {
        int applyN = (int)Math.Min(applyCount, BUFFER_SIZE);
        int interN = (int)Math.Min(interCount, BUFFER_SIZE);

        Console.WriteLine();
        Console.WriteLine("[bench] === final summary ===");
        Console.WriteLine($"[bench] perfil          : {profile.Name}  ({profilePath})");
        Console.WriteLine($"[bench] total reports   : {applyCount:N0}");
        Console.WriteLine($"[bench] elapsed         : {elapsedSec:F1} s");
        Console.WriteLine($"[bench] buffer (window) : ultimos {applyN:N0} samples");

        if (applyN == 0)
        {
            Console.WriteLine("[bench] sem samples — nenhum report processado.");
            return;
        }

        var apply = SortedCopy(applyTicks, applyN);
        double avgMs = MsAvg(apply);
        Console.WriteLine("[bench] per-tick overhead (ApplyProfile + SubmitReport):");
        Console.WriteLine(
            $"[bench]   avg={avgMs:F3}ms  " +
            $"p50={MsAt(apply, 0.50):F3}ms  " +
            $"p95={MsAt(apply, 0.95):F3}ms  " +
            $"p99={MsAt(apply, 0.99):F3}ms  " +
            $"p99.9={MsAt(apply, 0.999):F3}ms  " +
            $"max={Ms(maxApplyTicks):F3}ms");

        if (interN > 0)
        {
            var inter = SortedCopy(interTicks, interN);
            double interAvgMs = MsAvg(inter);
            Console.WriteLine("[bench] inter-report (cadencia do DS4 — nao e nosso overhead):");
            Console.WriteLine(
                $"[bench]   avg={interAvgMs:F2}ms  " +
                $"min={Ms(inter[0]):F2}ms  " +
                $"p95={MsAt(inter, 0.95):F2}ms  " +
                $"max={Ms(maxInterTicks):F2}ms  " +
                $"-> ~{(interAvgMs > 0 ? 1000.0 / interAvgMs : 0):F0} Hz");
        }

        // Veredito vs alvos do roadmap (avg<2ms, p99<5ms, max<20ms).
        string V(bool ok) => ok ? "OK" : "ALERTA";
        double p99Ms = MsAt(apply, 0.99);
        double maxMs = Ms(maxApplyTicks);
        Console.WriteLine("[bench] veredito (alvo do roadmap):");
        Console.WriteLine($"[bench]   avg<2ms   : {avgMs:F3}ms  -> {V(avgMs < 2)}");
        Console.WriteLine($"[bench]   p99<5ms   : {p99Ms:F3}ms  -> {V(p99Ms < 5)}");
        Console.WriteLine($"[bench]   max<20ms  : {maxMs:F3}ms  -> {V(maxMs < 20)}");
    }

    static long[] SortedCopy(long[] src, int n)
    {
        var copy = new long[n];
        Array.Copy(src, copy, n);
        Array.Sort(copy);
        return copy;
    }

    static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    static double MsAvg(long[] ticks)
    {
        if (ticks.Length == 0) return 0;
        long sum = 0;
        foreach (var t in ticks) sum += t;
        return Ms(sum / ticks.Length);
    }

    static double MsAt(long[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        int idx = (int)Math.Round(p * (sorted.Length - 1));
        if (idx < 0) idx = 0;
        if (idx >= sorted.Length) idx = sorted.Length - 1;
        return Ms(sorted[idx]);
    }
}
