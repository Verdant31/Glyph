using ControllerMapper.Core;

namespace ControllerMapper.Tests;

public class ProfileTests
{
    [Fact]
    public void UsesKeyboardMouse_false_for_pad_only()
    {
        var p = Profile.Parse("""{ "buttons": { "Cross": "B" }, "axes": { "LeftStickY": { "invert": true } } }""");
        Assert.False(p.UsesKeyboardMouse);
    }

    [Fact]
    public void UsesKeyboardMouse_true_for_key_button_target()
    {
        var p = Profile.Parse("""{ "buttons": { "Cross": "key:Space" } }""");
        Assert.True(p.UsesKeyboardMouse);
    }

    [Fact]
    public void UsesKeyboardMouse_true_for_mouse_axis()
    {
        var p = Profile.Parse("""{ "axes": { "RightStickX": { "mouse": "x" } } }""");
        Assert.True(p.UsesKeyboardMouse);
    }

    [Fact]
    public void UsesKeyboardMouse_true_for_wasd_axis()
    {
        var p = Profile.Parse("""{ "axes": { "LeftStickX": { "keyNeg": "A", "keyPos": "D" } } }""");
        Assert.True(p.UsesKeyboardMouse);
    }

    [Fact]
    public void Games_parsed_as_labels()
    {
        var p = Profile.Parse("""{ "name": "x", "games": ["CS2", "Hero Siege"] }""");
        Assert.Equal(new[] { "CS2", "Hero Siege" }, p.Games);
    }

    [Fact]
    public void MatchExes_parsed_when_present()
    {
        var p = Profile.Parse("""{ "name": "x", "matchExes": ["cs2.exe", "valorant.exe"] }""");
        Assert.Equal(new[] { "cs2.exe", "valorant.exe" }, p.MatchExes);
    }

    [Fact]
    public void MatchExes_null_when_absent()
    {
        var p = Profile.Parse("""{ "name": "x" }""");
        Assert.Null(p.MatchExes);
    }
}

public class ProfileStoreTests
{
    [Fact]
    public void LoadAll_lists_profiles_with_file_id_default_first()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "swap-ab.json"), """{ "name": "Troca de A/B" }""");
            File.WriteAllText(Path.Combine(dir, "default.json"), """{ "name": "Padrao" }""");

            var entries = ProfileStore.LoadAll(dir);

            Assert.Equal(2, entries.Count);
            Assert.Equal("default", entries[0].Id);          // default sempre primeiro
            Assert.Equal("swap-ab", entries[1].Id);
            Assert.Equal("Troca de A/B", entries[1].Profile.Name);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void LoadAll_skips_invalid_files_without_throwing()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "ok.json"), """{ "name": "ok" }""");
            File.WriteAllText(Path.Combine(dir, "broken.json"), "{ not json");

            var entries = ProfileStore.LoadAll(dir);

            Assert.Single(entries);
            Assert.Equal("ok", entries[0].Id);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void LoadAll_uses_filename_as_name_when_missing()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "no-name.json"), "{}");
            var entries = ProfileStore.LoadAll(dir);
            Assert.Equal("no-name", entries[0].Profile.Name);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void LoadAll_empty_for_missing_dir()
    {
        var entries = ProfileStore.LoadAll(Path.Combine(Path.GetTempPath(), "glyph-nope-" + Guid.NewGuid()));
        Assert.Empty(entries);
    }

    [Fact]
    public void Save_then_Find_round_trips()
    {
        var dir = NewTempDir();
        try
        {
            ProfileStore.Save(dir, "swap", """{ "name": "Swap", "buttons": { "Cross": "B" } }""");
            var p = ProfileStore.Find(dir, "swap");
            Assert.Equal("Swap", p.Name);
            Assert.Equal("B", p.ResolveButton("Cross"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Save_rejects_invalid_json()
    {
        var dir = NewTempDir();
        try
        {
            Assert.ThrowsAny<Exception>(() => ProfileStore.Save(dir, "bad", "{ not json"));
            Assert.False(File.Exists(Path.Combine(dir, "bad.json"))); // nada gravado
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NewId_avoids_collisions()
    {
        var dir = NewTempDir();
        try
        {
            Assert.Equal("novo-perfil", ProfileStore.NewId(dir, "Novo perfil"));
            File.WriteAllText(Path.Combine(dir, "novo-perfil.json"), "{}");
            Assert.Equal("novo-perfil-2", ProfileStore.NewId(dir, "Novo perfil"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glyph-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
