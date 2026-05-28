using System.Text.Json;

// =============================================================
//  Controller Mapper - POC
//  Experimento 7: modelo do profile-map.json (mapa exe->perfil).
//
//  Schema:
//    {
//      "default": "profiles/default.json",
//      "games": {
//        "csgo.exe":      "profiles/kbm-wasd.json",
//        "HeroSiege.exe": "profiles/swap-ab.json"
//      }
//    }
//
//  Nomes de exe casam case-insensitive contra Win32_Process.Name (que
//  preserva o case original mas pode variar — sempre comparar com OIC).
// =============================================================

internal sealed class ProfileMap
{
    public string Default { get; set; } = "profiles/default.json";
    public Dictionary<string, string> Games { get; set; } = new();

    public static ProfileMap Load(string path)
    {
        string json = File.ReadAllText(path);
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        var map = JsonSerializer.Deserialize<ProfileMap>(json, options)
            ?? throw new InvalidOperationException("profile-map vazio ou invalido");
        // Normaliza pro lookup case-insensitive
        map.Games = new Dictionary<string, string>(map.Games, StringComparer.OrdinalIgnoreCase);
        return map;
    }
}
