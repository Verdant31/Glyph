using ControllerMapper.Core;

namespace ControllerMapper.Tests;

public class AutoProfileSwitcherTests
{
    private static ProfileEntry Entry(string id, params string[] exes) =>
        new(id, new Profile { Name = id, MatchExes = exes.Length == 0 ? null : exes.ToList() });

    [Fact]
    public void Empty_when_no_profile_declares_exes()
    {
        var sw = new AutoProfileSwitcher(new[] { Entry("default"), Entry("swap-ab") });
        Assert.True(sw.IsEmpty);
        Assert.Empty(sw.WatchedExes);
        Assert.Equal("default", sw.ActiveProfileId("default"));
    }

    [Fact]
    public void WatchedExes_normalizes_to_lowercase_with_exe_suffix()
    {
        var sw = new AutoProfileSwitcher(new[] { Entry("fps", "CS2", "valorant.exe") });
        Assert.Equal(new[] { "cs2.exe", "valorant.exe" }, sw.WatchedExes.OrderBy(x => x));
    }

    [Fact]
    public void Start_switches_to_profile_stop_reverts_to_fallback()
    {
        var sw = new AutoProfileSwitcher(new[] { Entry("default"), Entry("fps", "cs2.exe") });

        Assert.Equal("default", sw.ActiveProfileId("default"));   // nada aberto -> fallback
        sw.OnStarted("cs2.exe");
        Assert.Equal("fps", sw.ActiveProfileId("default"));       // jogo abriu -> perfil dele
        sw.OnStopped("cs2.exe");
        Assert.Equal("default", sw.ActiveProfileId("default"));   // fechou -> volta pro fallback
    }

    [Fact]
    public void Matching_is_case_insensitive_and_suffix_tolerant()
    {
        var sw = new AutoProfileSwitcher(new[] { Entry("fps", "cs2") });
        sw.OnStarted("CS2.EXE");                                  // nome cru do Win32_Process
        Assert.Equal("fps", sw.ActiveProfileId("default"));
    }

    [Fact]
    public void Lifo_most_recent_wins_and_pops_back_to_previous()
    {
        var sw = new AutoProfileSwitcher(new[]
        {
            Entry("default"), Entry("a", "a.exe"), Entry("b", "b.exe"),
        });

        sw.OnStarted("a.exe");
        Assert.Equal("a", sw.ActiveProfileId("default"));
        sw.OnStarted("b.exe");
        Assert.Equal("b", sw.ActiveProfileId("default"));         // mais recente ganha
        sw.OnStopped("b.exe");
        Assert.Equal("a", sw.ActiveProfileId("default"));         // volta pro de baixo, nao pro fallback
        sw.OnStopped("a.exe");
        Assert.Equal("default", sw.ActiveProfileId("default"));
    }

    [Fact]
    public void Closing_a_buried_game_keeps_the_top_active()
    {
        var sw = new AutoProfileSwitcher(new[] { Entry("a", "a.exe"), Entry("b", "b.exe") });
        sw.OnStarted("a.exe");
        sw.OnStarted("b.exe");
        sw.OnStopped("a.exe");                                    // fecha o de baixo
        Assert.Equal("b", sw.ActiveProfileId("default"));         // topo (b) segue ativo
        Assert.Equal("b.exe", sw.CurrentExe);
    }

    [Fact]
    public void Relaunch_moves_game_to_top()
    {
        var sw = new AutoProfileSwitcher(new[] { Entry("a", "a.exe"), Entry("b", "b.exe") });
        sw.OnStarted("a.exe");
        sw.OnStarted("b.exe");
        sw.OnStarted("a.exe");                                    // a relancado por cima de b
        Assert.Equal("a", sw.ActiveProfileId("default"));
    }

    [Fact]
    public void Unknown_exe_is_ignored()
    {
        var sw = new AutoProfileSwitcher(new[] { Entry("fps", "cs2.exe") });
        sw.OnStarted("notepad.exe");
        Assert.Null(sw.CurrentExe);
        Assert.Equal("default", sw.ActiveProfileId("default"));
    }

    [Fact]
    public void First_profile_wins_when_two_claim_the_same_exe()
    {
        // LoadAll poe o default primeiro; aqui simulamos a ordem de entrada.
        var sw = new AutoProfileSwitcher(new[] { Entry("first", "dup.exe"), Entry("second", "dup.exe") });
        sw.OnStarted("dup.exe");
        Assert.Equal("first", sw.ActiveProfileId("default"));
    }
}
