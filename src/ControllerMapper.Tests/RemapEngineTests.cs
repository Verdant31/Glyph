using ControllerMapper.Core;

namespace ControllerMapper.Tests;

public class RemapEngineTests
{
    // ---- fakes (provam o engine sem driver nenhum) ----
    private sealed class FakePad : IVirtualPad
    {
        public GamepadState? Last;
        public bool Connected;
        public void Connect() => Connected = true;
        public void Submit(in GamepadState s) => Last = s;
        public void Dispose() { }
    }

    private sealed class FakeSink : IKeyboardMouseSink
    {
        public readonly List<(VirtualKey key, bool down)> Keys = new();
        public readonly List<(MouseButton btn, bool down)> Mouse = new();
        public int MoveX, MoveY, Moves;
        public void SendKey(VirtualKey key, bool down) => Keys.Add((key, down));
        public void SendMouseButton(MouseButton b, bool down) => Mouse.Add((b, down));
        public void MoveMouseRelative(int dx, int dy) { MoveX += dx; MoveY += dy; Moves++; }
    }

    private static (FakePad pad, FakeSink sink) Run(RemapEngine engine, PhysicalState input)
    {
        var pad = new FakePad();
        var sink = new FakeSink();
        engine.Process(input, pad, sink);
        return (pad, sink);
    }

    // ---- botoes ----
    [Fact]
    public void Default_map_Cross_to_A()
    {
        var engine = new RemapEngine(Profile.Parse("{}"));
        var (pad, _) = Run(engine, new PhysicalState { Buttons = PhysicalButtons.Cross });

        Assert.True(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.A));
        Assert.False(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.B));
    }

    [Fact]
    public void SwapAB_profile_sends_Cross_to_B()
    {
        var engine = new RemapEngine(Profile.Parse(
            @"{""buttons"":{""Cross"":""B"",""Circle"":""A""}}"));
        var (pad, _) = Run(engine, new PhysicalState { Buttons = PhysicalButtons.Cross });

        Assert.True(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.B));
        Assert.False(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.A));
    }

    [Fact]
    public void PS_button_maps_to_Guide()
    {
        var engine = new RemapEngine(Profile.Parse("{}"));
        var (pad, _) = Run(engine, new PhysicalState { Buttons = PhysicalButtons.PS });

        Assert.True(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.Guide));
    }

    // ---- eixos ----
    [Fact]
    public void LeftStickY_up_is_positive_on_pad_by_default()
    {
        // Raw up = -1; default-invert (HID->XInput) deixa cima = positivo no pad.
        var engine = new RemapEngine(Profile.Parse("{}"));
        var (pad, _) = Run(engine, new PhysicalState { LeftStickY = -1f });

        Assert.Equal(1.0, pad.Last!.Value.LeftStickY, 3);
    }

    [Fact]
    public void InvertY_profile_flips_the_default()
    {
        var engine = new RemapEngine(Profile.Parse(
            @"{""axes"":{""LeftStickY"":{""invert"":true}}}"));
        var (pad, _) = Run(engine, new PhysicalState { LeftStickY = -1f });

        // invert XOR default => sem inversao liquida: raw up (-1) sai -1 no pad.
        Assert.Equal(-1.0, pad.Last!.Value.LeftStickY, 3);
    }

    [Fact]
    public void Scale_halves_the_axis()
    {
        var engine = new RemapEngine(Profile.Parse(
            @"{""axes"":{""RightStickX"":{""scale"":0.5}}}"));
        var (pad, _) = Run(engine, new PhysicalState { RightStickX = 1f });

        Assert.Equal(0.5, pad.Last!.Value.RightStickX, 3);
    }

    [Fact]
    public void Triggers_pass_through()
    {
        var engine = new RemapEngine(Profile.Parse("{}"));
        var (pad, _) = Run(engine, new PhysicalState { LeftTrigger = 1f, RightTrigger = 0.5f });

        Assert.Equal(1.0, pad.Last!.Value.LeftTrigger, 3);
        Assert.Equal(0.5, pad.Last!.Value.RightTrigger, 3);
    }

    [Fact]
    public void Remapped_trigger_acts_as_button_past_threshold()
    {
        var engine = new RemapEngine(Profile.Parse(@"{""buttons"":{""R2"":""A""}}"));
        var (pad, _) = Run(engine, new PhysicalState { RightTrigger = 1f });

        Assert.True(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(0.0, pad.Last!.Value.RightTrigger, 3); // repropósito: nao alimenta mais o RT
    }

    [Fact]
    public void Remapped_trigger_below_threshold_does_nothing()
    {
        var engine = new RemapEngine(Profile.Parse(@"{""buttons"":{""R2"":""A""}}"));
        var (pad, _) = Run(engine, new PhysicalState { RightTrigger = 0.3f });

        Assert.False(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(0.0, pad.Last!.Value.RightTrigger, 3); // gatilho remapeado nunca volta pro RT
    }

    [Fact]
    public void Remapped_trigger_to_key_emits_edges()
    {
        var engine = new RemapEngine(Profile.Parse(@"{""buttons"":{""L2"":""key:Space""}}"));
        var pad = new FakePad();
        var sink = new FakeSink();

        engine.Process(new PhysicalState { LeftTrigger = 1f }, pad, sink);   // apertado -> down
        engine.Process(new PhysicalState { LeftTrigger = 0f }, pad, sink);   // solto    -> up

        Assert.Equal(new[] { (VirtualKey.Space, true), (VirtualKey.Space, false) }, sink.Keys);
        Assert.Equal(0.0, pad.Last!.Value.LeftTrigger, 3);
    }

    [Fact]
    public void Validate_accepts_trigger_inputs()
    {
        var warnings = RemapEngine.Validate(Profile.Parse(
            @"{""buttons"":{""L2"":""key:Space"",""R2"":""A""}}"));

        Assert.Empty(warnings);
    }

    // ---- teclado (edge detection) ----
    [Fact]
    public void Button_to_key_emits_down_then_up_on_edges()
    {
        var engine = new RemapEngine(Profile.Parse(
            @"{""buttons"":{""Square"":""key:Space""}}"));
        var pad = new FakePad();
        var sink = new FakeSink();

        engine.Process(new PhysicalState { Buttons = PhysicalButtons.Square }, pad, sink); // press
        engine.Process(new PhysicalState { Buttons = PhysicalButtons.Square }, pad, sink); // hold
        engine.Process(new PhysicalState(), pad, sink);                                    // release

        Assert.Equal(new[]
        {
            (VirtualKey.Space, true),
            (VirtualKey.Space, false),
        }, sink.Keys);
        // Square nao deve virar botao de pad quando vira tecla.
        Assert.False(pad.Last!.Value.Buttons.HasFlag(GamepadButtons.X));
    }

    [Fact]
    public void Stick_to_WASD_presses_key_past_threshold()
    {
        var engine = new RemapEngine(Profile.Parse(
            @"{""axes"":{""LeftStickX"":{""keyNeg"":""A"",""keyPos"":""D""}}}"));
        var pad = new FakePad();
        var sink = new FakeSink();

        engine.Process(new PhysicalState { LeftStickX = 1f }, pad, sink);  // direita -> D down
        engine.Process(new PhysicalState { LeftStickX = 0f }, pad, sink);  // centro  -> D up

        Assert.Equal(new[]
        {
            (VirtualKey.D, true),
            (VirtualKey.D, false),
        }, sink.Keys);
        Assert.Equal(0.0, pad.Last!.Value.LeftStickX, 3); // eixo silenciado no pad
    }

    // ---- mouse ----
    [Fact]
    public void Stick_to_mouse_moves_cursor_on_emit_step()
    {
        var engine = new RemapEngine(Profile.Parse(
            @"{""axes"":{""RightStickY"":{""mouse"":""y"",""sensitivity"":800}}}"));
        Assert.True(engine.UsesMouse);

        var pad = new FakePad();
        var sink = new FakeSink();
        engine.Process(new PhysicalState { RightStickY = -1f }, pad, sink); // stick pra cima
        engine.EmitMouseStep(0.05, sink);

        // vel = -1 * 800 = -800 px/s; 0.05s => -40 px no Y (cursor pra cima).
        Assert.Equal(-40, sink.MoveY);
        Assert.Equal(0.0, pad.Last!.Value.RightStickY, 3); // eixo silenciado no pad
    }

    // ---- validacao ----
    [Fact]
    public void Validate_flags_unknown_target_and_axis()
    {
        var warnings = RemapEngine.Validate(Profile.Parse(
            @"{""buttons"":{""Cross"":""Nope""},""axes"":{""Bogus"":{""invert"":true}}}"));

        Assert.Contains(warnings, w => w.Contains("Nope"));
        Assert.Contains(warnings, w => w.Contains("Bogus"));
    }

    [Fact]
    public void Validate_passes_clean_profile()
    {
        var warnings = RemapEngine.Validate(Profile.Parse(
            @"{""buttons"":{""Cross"":""B"",""Square"":""key:Space""}}"));

        Assert.Empty(warnings);
    }
}
