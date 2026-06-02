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

    /// <summary>Grava o JSON do perfil em &lt;dir&gt;/&lt;id&gt;.json. Valida antes
    /// (lanca se o JSON nao for um perfil valido) pra nunca gravar lixo.</summary>
    public static void Save(string dir, string id, string json)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("id vazio", nameof(id));
        Profile.Parse(json); // valida; lanca em JSON invalido
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, id + ".json"), json);
    }

    /// <summary>Exclui o perfil pelo id. O "default" (fallback) e protegido.</summary>
    public static void Delete(string dir, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("id vazio", nameof(id));
        if (string.Equals(id, "default", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("O perfil padrão não pode ser excluído.");
        string path = Path.Combine(dir, id + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Copia um perfil pra um id novo (conteudo verbatim — preserva o
    /// formato/chaves que o editor le). Retorna o id criado. Lanca se a origem
    /// nao existir ou nao for um perfil valido.</summary>
    public static string Duplicate(string dir, string id)
    {
        string json = File.ReadAllText(Path.Combine(dir, id + ".json"));
        var profile = Profile.Parse(json);   // valida + da o nome pro slug
        string newId = NewId(dir, string.IsNullOrWhiteSpace(profile.Name) ? id : profile.Name);
        File.WriteAllText(Path.Combine(dir, newId + ".json"), json);
        return newId;
    }

    /// <summary>Gera um id de arquivo livre a partir de um nome (slug + sufixo se colidir).</summary>
    public static string NewId(string dir, string baseName = "novo-perfil")
    {
        string slug = Slug(baseName);
        if (slug.Length == 0) slug = "perfil";
        string id = slug;
        for (int n = 2; File.Exists(Path.Combine(dir, id + ".json")); n++)
            id = slug + "-" + n;
        return id;
    }

    // nome -> slug minusculo ascii com hifens (ex.: "Novo perfil" -> "novo-perfil").
    private static string Slug(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool dash = false;
        foreach (char c in s.ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) { sb.Append(c); dash = false; }
            else if (!dash && sb.Length > 0) { sb.Append('-'); dash = true; }
        }
        return sb.ToString().Trim('-');
    }
}
