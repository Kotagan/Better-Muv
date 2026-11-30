using System.IO;
using System.Reflection;
using System.Text.Json;
using BetterMuv.Models;

namespace BetterMuv.Services.Roster;

public static class RosterCatalogLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static RosterCatalog? _cached;

    public static RosterCatalog Load(bool forceReload = false)
    {
        if (!forceReload && _cached is not null)
            return _cached;

        foreach (var path in EnumerateCandidatePaths())
        {
            try
            {
                if (!File.Exists(path))
                    continue;
                var json = File.ReadAllText(path);
                var cat = JsonSerializer.Deserialize<RosterCatalog>(json, JsonOptions);
                if (cat is null || (cat.Characters.Count == 0 && cat.Memories.Count == 0))
                    continue;
                _cached = cat;
                return cat;
            }
            catch
            {
                // try next
            }
        }

        _cached = new RosterCatalog();
        return _cached;
    }

    private static IEnumerable<string> EnumerateCandidatePaths()
    {
        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "Assets", "Roster", "catalog.json");
        yield return Path.Combine(baseDir, "Roster", "catalog.json");

        // 开发时：从输出目录向上找仓库 Assets
        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "Assets", "Roster", "catalog.json");

        var asm = Assembly.GetExecutingAssembly().Location;
        if (!string.IsNullOrEmpty(asm))
        {
            var asmDir = Path.GetDirectoryName(asm);
            if (!string.IsNullOrEmpty(asmDir))
                yield return Path.Combine(asmDir, "Assets", "Roster", "catalog.json");
        }
    }
}
