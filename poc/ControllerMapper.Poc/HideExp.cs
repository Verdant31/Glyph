using HidSharp;
using Nefarius.Drivers.HidHide;

// =============================================================
//  Controller Mapper - POC
//  Experimento 3: ocultar o controle fisico com o HidHide (device
//  firewall) de forma PROGRAMATICA, e provar que a POC continua
//  lendo o controle enquanto ele some para todo o resto (joy.cpl, jogos).
//
//    dotnet run -- hide
//
//  Fluxo:
//    1. escolher o controle (igual ao Exp. 1)
//    2. allowlist do nosso .exe   -> a POC continua enxergando o fisico
//    3. blocklist do instance id  -> some para todos os outros processos
//    4. ativar o HidHide
//    5. ler em loop (provando o acesso) enquanto voce confere o joy.cpl
//    6. RESTAURAR tudo ao sair (nao deixa o controle oculto)
//
//  NAO precisa de admin para configurar (so a INSTALACAO do driver precisou).
//  Requisito: HidHide instalado (setup.ps1 / winget Nefarius.HidHide) + reboot.
// =============================================================

internal static class HideExp
{
    public static void Run()
    {
        Console.WriteLine("=== Experimento 3 (HidHide): ocultar o fisico de forma programatica ===");
        Console.WriteLine();

        HidHideControlService hh;
        try
        {
            hh = new HidHideControlService();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Falha ao acessar o HidHide: {ex.Message}");
            Console.WriteLine("Confirme que o driver esta instalado (setup.ps1) e que o Windows foi reiniciado.");
            return;
        }

        if (!hh.IsInstalled)
        {
            Console.WriteLine("HidHide NAO esta instalado.");
            Console.WriteLine("Rode setup.ps1 (winget Nefarius.HidHide) e REINICIE o Windows; depois tente de novo.");
            return;
        }

        // 1) Escolher o dispositivo a ocultar (mesma listagem do Exp. 1).
        var devices = DeviceList.Local.GetHidDevices().ToList();
        if (devices.Count == 0)
        {
            Console.WriteLine("Nenhum dispositivo HID encontrado.");
            return;
        }

        for (int i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            Console.WriteLine($"[{i,2}] VID_{d.VendorID:X4} PID_{d.ProductID:X4}  {Name(d)}");
        }

        Console.WriteLine();
        Console.Write("Escolha o indice do controle a OCULTAR (ex.: o DS4 - HID puro e o caso limpo) e tecle Enter: ");
        if (!int.TryParse(Console.ReadLine(), out int idx) || idx < 0 || idx >= devices.Count)
        {
            Console.WriteLine("Indice invalido. Saindo.");
            return;
        }

        var dev = devices[idx];
        string devicePath = dev.GetFileSystemName();          // \\?\HID#VID_...#...#{guid}
        string instanceId = PathToInstanceId(devicePath);     // HID\VID_...\...
        string appPath = Environment.ProcessPath ?? "";       // ...\ControllerMapper.Poc.exe

        Console.WriteLine();
        Console.WriteLine($"Device path : {devicePath}");
        Console.WriteLine($"Instance ID : {instanceId}");
        Console.WriteLine($"App (allow) : {appPath}");
        Console.WriteLine();

        // Sanidade: o HidHide aceita qualquer string sem validar, e um id quebrado
        // (ex.: "HID" sozinho, como acontecia com DS4 em Bluetooth antes do fix do parser)
        // entra na blocklist sem efeito nenhum — sintoma: o controle continua no joy.cpl.
        if (string.IsNullOrEmpty(instanceId)
            || !instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)
            || instanceId.Length < "HID\\VID_0000&PID_0000\\X".Length)
        {
            Console.WriteLine($"Instance ID derivado parece invalido: '{instanceId}'. Abortando para nao baguncar a config.");
            return;
        }

        // 2) Guardar o estado anterior para restaurar no fim (idempotencia/seguranca).
        bool prevActive = hh.IsActive;
        bool weBlocked = false;
        bool weAllowed = false;

        try
        {
            // Allowlist do nosso .exe: so a POC continua vendo o fisico.
            if (!string.IsNullOrEmpty(appPath))
            {
                hh.AddApplicationPath(appPath, throwIfInvalid: true);
                weAllowed = true;
            }

            // Blocklist do controle: some para todo o resto.
            if (!hh.BlockedInstanceIds.Contains(instanceId))
            {
                hh.AddBlockedInstanceId(instanceId);
                weBlocked = true;
            }

            // Liga o firewall.
            hh.IsActive = true;

            // DIAG: confirma o que o driver realmente esta enxergando.
            Console.WriteLine();
            Console.WriteLine($"DIAG  IsInstalled    = {hh.IsInstalled}");
            Console.WriteLine($"DIAG  IsOperational  = {hh.IsOperational}");
            Console.WriteLine($"DIAG  IsActive       = {hh.IsActive}");
            Console.WriteLine($"DIAG  IsAppListInverted = {hh.IsAppListInverted}  (false = lista e ALLOWlist)");
            var blocked = hh.BlockedInstanceIds.ToList();
            Console.WriteLine($"DIAG  BlockedInstanceIds.Count = {blocked.Count}");
            for (int i = 0; i < Math.Min(blocked.Count, 5); i++)
                Console.WriteLine($"DIAG    blocked[{i}] = {blocked[i]}");
            var allowed = hh.ApplicationPaths.ToList();
            Console.WriteLine($"DIAG  ApplicationPaths.Count   = {allowed.Count}");
            for (int i = 0; i < Math.Min(allowed.Count, 5); i++)
                Console.WriteLine($"DIAG    allowed[{i}] = {allowed[i]}");
            Console.WriteLine($"DIAG  Nosso instance id submetido: {instanceId}");
            Console.WriteLine($"DIAG  Bate com algum blocked?     : {blocked.Any(b => string.Equals(b, instanceId, StringComparison.OrdinalIgnoreCase))}");
            Console.WriteLine();

            Console.WriteLine("HidHide ATIVO. O controle deve ter sumido do joy.cpl / jogos.");
            Console.WriteLine(">> Abra agora Win+R -> joy.cpl e confirme que o controle NAO aparece mais la. <<");
            Console.WriteLine();
            Console.WriteLine("Enquanto isso, a POC (allowlisted) continua lendo o MESMO controle abaixo.");
            Console.WriteLine("Mexa nos botoes/sticks. Ctrl+C para sair (restaura tudo automaticamente).");
            Console.WriteLine();

            bool running = true;
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; running = false; };

            if (!dev.TryOpen(out HidStream stream))
            {
                Console.WriteLine("Nao consegui abrir o controle mesmo com a allowlist.");
                Console.WriteLine("Verifique se o exe allowlistado bate com este processo (Environment.ProcessPath).");
            }
            else
            {
                using (stream)
                {
                    stream.ReadTimeout = 200; // permite checar 'running' periodicamente
                    int len = SafeMaxIn(dev);
                    if (len <= 0) len = 64;
                    var buf = new byte[len];
                    byte[]? prev = null;
                    int n = 0;

                    while (running)
                    {
                        int count;
                        try { count = stream.Read(buf, 0, buf.Length); }
                        catch (TimeoutException) { continue; }
                        catch (IOException ex) { Console.WriteLine($"Leitura encerrada: {ex.Message}"); break; }

                        if (count <= 0) continue;

                        var cur = new byte[count];
                        Array.Copy(buf, cur, count);
                        if (prev != null && cur.AsSpan().SequenceEqual(prev)) continue;
                        prev = cur;

                        n++;
                        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  [POC le OK #{n,4}]  {count,3}b  {Brief(cur)}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine($"Erro durante o experimento: {ex.Message}");
        }
        finally
        {
            // 3) RESTAURAR: nunca deixar o controle oculto / a config suja.
            Console.WriteLine();
            Console.WriteLine("Restaurando o HidHide ao estado anterior...");
            try
            {
                if (weBlocked) hh.RemoveBlockedInstanceId(instanceId);
                if (weAllowed && !string.IsNullOrEmpty(appPath)) hh.RemoveApplicationPath(appPath);
                hh.IsActive = prevActive;
                Console.WriteLine("Pronto: controle visivel de novo, estado do HidHide restaurado.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ATENCAO: falha ao restaurar ({ex.Message}).");
                Console.WriteLine("Se o controle ficou oculto, rode 'dotnet run -- hide' de novo e saia com Ctrl+C,");
                Console.WriteLine("ou desfaca manualmente pela GUI do HidHide (Configuration Client).");
            }
        }
    }

    // Converte o device path do HidSharp no Device Instance ID que o HidHide espera.
    //   USB:  \\?\HID#VID_054C&PID_09CC#7&abc&0&0000#{4d1e55b2-...}
    //         ->  HID\VID_054C&PID_09CC\7&ABC&0&0000
    //   BT :  \\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c_PID&09cc#8&xxxx&0&0000#{4d1e55b2-...}
    //         ->  HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054C_PID&09CC\8&XXXX&0&0000
    // Critico: no caminho BT existem DOIS GUIDs (o HID Service GUID no meio + o
    // interface GUID no fim). Tem que cortar pelo ULTIMO `{`, nao pelo primeiro.
    internal static string PathToInstanceId(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";

        string s = path;
        if (s.StartsWith(@"\\?\") || s.StartsWith(@"\\.\"))
            s = s.Substring(4);

        // Remove o sufixo do GUID de interface: ...#{xxxxxxxx-....}
        int brace = s.LastIndexOf('{');
        if (brace > 0)
        {
            int hash = s.LastIndexOf('#', brace);
            if (hash >= 0) s = s.Substring(0, hash);
        }

        s = s.Replace('#', '\\');
        return s.ToUpperInvariant();
    }

    static int SafeMaxIn(HidDevice d)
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

    // Resumo curto so para "ver" o controle reagindo enquanto esta oculto.
    // (decodificacao completa ja foi validada no Exp. 1.)
    static string Brief(byte[] r)
    {
        if (r.Length == 64 && r[0] == 0x01 && r.Length >= 10)
            return $"DS4 LX={r[1],3} LY={r[2],3} RX={r[3],3} RY={r[4],3} btn5=0x{r[5]:X2} btn6=0x{r[6]:X2}";
        if (r.Length == 15)
            return $"8BitDo b11=0x{r[11]:X2} b12=0x{r[12]:X2}";
        int k = Math.Min(8, r.Length);
        return "bytes " + string.Join(" ", r.Take(k).Select(b => b.ToString("X2")));
    }
}
