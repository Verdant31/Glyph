using ControllerMapper.Core;

namespace ControllerMapper.Tests;

public class GamepadStateTests
{
    // Smoke test do scaffold: garante que o Core compila e e referenciavel
    // de forma headless (sem driver). Vira teste de verdade na migracao do engine.
    [Fact]
    public void Default_state_is_neutral()
    {
        var state = new GamepadState();

        Assert.Equal(0f, state.LeftStickX);
        Assert.Equal(0f, state.RightTrigger);
        Assert.Equal(GamepadButtons.None, state.Buttons);
    }
}
