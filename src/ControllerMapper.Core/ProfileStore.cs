namespace ControllerMapper.Core;

/// <summary>Um perfil carregado do disco + seu id estavel (o nome do arquivo).</summary>
public sealed record ProfileEntry(string Id, Profile Profile);

/// <summary>
/// Carrega os perfis de uma pasta (*.json). O <see cref="ProfileEntry.Id"/> e o
/// nome do arquivo sem extensao — identificador estavel pra UI selecionar,
/// independente do <see cref="Profile.Name"/> (que e so o rotulo exibido).
///
/// Perfis que nao parseiam sao pulados (um arquivo quebrado nao derruba a lista).
/// </summary>
public static class ProfileStore
{
    public static IReadOnlyList<ProfileEntry> LoadAll(string dir)
    {
        var list = new List<ProfileEntry>();
        if (!Directory.Exists(dir)) return list;

        foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
        {
            Profile profile;
            try { profile = Profile.Load(path); }
            catch { continue; } // arquivo invalido: pula, nao derruba a lista

            var id = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(profile.Name)) profile.Name = id;
            list.Add(new ProfileEntry(id, profile));
        }

        // "default" sempre primeiro (o fallback), o resto alfabetico por rotulo.
        return list
            .OrderByDescending(e => string.Equals(e.Id, "default", StringComparison.OrdinalIgnoreCase))
            .ThenBy(e => e.Profile.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Carrega um perfil pelo id (nome do arquivo). Lanca se nao existir.</summary>
    public static Profile Find(string dir, string id) =>
        Profile.Load(Path.Combine(dir, id + ".json"));
}
