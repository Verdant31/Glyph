using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using Nefarius.ViGEm.Client.Exceptions;

// =============================================================
//  Controller Mapper - POC
//  Experimento 2: criar um controle Xbox 360 VIRTUAL via ViGEmBus
//  e move-lo por codigo (sem nenhum controle fisico envolvido).
//
//    dotnet run -- virtual
//
//  Go: o virtual aparece no joy.cpl como "Controller (Xbox 360 For
//  Windows)" e reage sozinho aos comandos enviados aqui.
//
//  Requisito: ViGEmBus instalado (setup.ps1 / winget ViGEm.ViGEmBus).
// =============================================================

internal static class VirtualPad
{
    public static void Run()
    {
        Console.WriteLine("=== Experimento 2 (ViGEmBus): controle Xbox 360 virtual ===");
        Console.WriteLine();

        ViGEmClient client;
        try
        {
            client = new ViGEmClient();
        }
        catch (VigemBusNotFoundException)
        {
            Console.WriteLine("ViGEmBus nao encontrado.");
            Console.WriteLine("Instale com setup.ps1 (winget ViGEm.ViGEmBus) e REINICIE o Windows; depois tente de novo.");
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Falha ao iniciar o ViGEmClient: {ex.Message}");
            return;
        }

        using (client)
        {
            var pad = client.CreateXbox360Controller();
            pad.Connect();

            Console.WriteLine("Controle Xbox 360 VIRTUAL criado e conectado!");
            Console.WriteLine("Abra o testador:  Win+R -> joy.cpl");
            Console.WriteLine("Deve surgir 'Controller (Xbox 360 For Windows)'. Selecione -> Propriedades para ver reagir.");
            Console.WriteLine("Vou animar o controle SOZINHO: botoes em sequencia + stick em circulo + gatilhos.");
            Console.WriteLine("Ctrl+C para sair (o controle virtual some ao sair).");
            Console.WriteLine();

            bool running = true;
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; running = false; };

            var buttons = new (string name, Xbox360Button btn)[]
            {
                ("A", Xbox360Button.A), ("B", Xbox360Button.B), ("X", Xbox360Button.X), ("Y", Xbox360Button.Y),
                ("LB", Xbox360Button.LeftShoulder), ("RB", Xbox360Button.RightShoulder),
                ("Back", Xbox360Button.Back), ("Start", Xbox360Button.Start),
                ("L3", Xbox360Button.LeftThumb), ("R3", Xbox360Button.RightThumb),
                ("Up", Xbox360Button.Up), ("Down", Xbox360Button.Down),
                ("Left", Xbox360Button.Left), ("Right", Xbox360Button.Right),
            };

            int step = 0;
            while (running)
            {
                // 1) pisca cada botao na sua vez
                var (name, btn) = buttons[step % buttons.Length];
                pad.SetButtonState(btn, true);
                Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  botao {name} = ON");
                Sleep(220, ref running);
                pad.SetButtonState(btn, false);

                // 2) varre o stick esquerdo em circulo + gatilhos proporcionais (LT/RT opostos)
                for (double a = 0; a < Math.PI * 2 && running; a += Math.PI / 8)
                {
                    pad.SetAxisValue(Xbox360Axis.LeftThumbX, (short)(Math.Cos(a) * short.MaxValue));
                    pad.SetAxisValue(Xbox360Axis.LeftThumbY, (short)(Math.Sin(a) * short.MaxValue));

                    byte t = (byte)((Math.Sin(a) * 0.5 + 0.5) * 255);
                    pad.SetSliderValue(Xbox360Slider.LeftTrigger, t);
                    pad.SetSliderValue(Xbox360Slider.RightTrigger, (byte)(255 - t));

                    Sleep(40, ref running);
                }

                // recentra o stick
                pad.SetAxisValue(Xbox360Axis.LeftThumbX, 0);
                pad.SetAxisValue(Xbox360Axis.LeftThumbY, 0);

                step++;
            }

            Console.WriteLine();
            Console.WriteLine("Desconectando o controle virtual...");
            pad.Disconnect();
        }
    }

    // Sleep que aborta cedo se o usuario pediu para sair.
    static void Sleep(int ms, ref bool running)
    {
        int waited = 0;
        while (waited < ms && running)
        {
            Thread.Sleep(10);
            waited += 10;
        }
    }
}
