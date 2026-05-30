using System.Runtime.InteropServices;

namespace ControllerMapper.Drivers;

/// <summary>
/// Sobe a resolucao do timer do sistema pra ~1 ms, pra Thread.Sleep curto valer
/// (sem isto dorme ~15 ms). Usado pela thread emissora de mouse. Sempre parear
/// Begin/End — e estado global do processo. Portado de poc/WinInput.cs.
/// </summary>
public static class HighResTimer
{
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint uPeriod);

    public static void Begin() => TimeBeginPeriod(1);
    public static void End() => TimeEndPeriod(1);
}
