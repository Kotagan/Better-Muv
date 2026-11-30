using System.IO;
using System.Text.Json;
using BetterMuv.Models;

namespace BetterMuv.Services.Roster;

/// <summary>用户图鉴：%LocalAppData%\Better-Muv\roster.json</summary>
public static class RosterStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string RosterPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Better-Muv",
            "roster.json");

    public static string IzanamiCharConfigExportPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Better-Muv",
            "izanami-char-config.json");

    public static RosterData Load()
    {
        try
        {
            if (!File.Exists(RosterPath))
                return new RosterData();
            var json = File.ReadAllText(RosterPath);
            return JsonSerializer.Deserialize<RosterData>(json, JsonOptions) ?? new RosterData();
        }
        catch
        {
            return new RosterData();
        }
    }

    public static void Save(RosterData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RosterPath)!);
        data.Version = Math.Max(1, data.Version);
        File.WriteAllText(RosterPath, JsonSerializer.Serialize(data, JsonOptions));
    }

    public static IReadOnlyList<int> GetOwnedCharacterIds(RosterData? data = null)
    {
        data ??= Load();
        return data.Characters
            .Where(kv => kv.Value.Owned && int.TryParse(kv.Key, out _))
            .Select(kv => int.Parse(kv.Key))
            .OrderBy(id => id)
            .ToList();
    }

    public static IReadOnlyList<int> GetOwnedMemoryIds(RosterData? data = null)
    {
        data ??= Load();
        return data.Memories
            .Where(kv => kv.Value.Owned && int.TryParse(kv.Key, out _))
            .Select(kv => int.Parse(kv.Key))
            .OrderBy(id => id)
            .ToList();
    }

    /// <summary>
    /// 导出为 Izanami 风格 characters 覆盖表（与 char_config.json 的 characters 段兼容），
    /// 供推荐桥 / 本地模拟读取。
    /// </summary>
    public static void ExportIzanamiCharConfig(RosterData data, RosterCatalog? catalog = null)
    {
        catalog ??= RosterCatalogLoader.Load();
        var skillLookup = catalog.Characters.ToDictionary(c => c.Id, c => c.SkillIds);

        var characters = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, entry) in data.Characters)
        {
            if (!entry.Owned || !int.TryParse(key, out var cid))
                continue;

            var skillLevels = new Dictionary<string, int>(StringComparer.Ordinal);
            if (entry.SkillLevels.Count > 0)
            {
                foreach (var (sid, lv) in entry.SkillLevels)
                    skillLevels[sid] = lv;
            }
            else if (skillLookup.TryGetValue(cid, out var ids) && ids.Count > 0)
            {
                foreach (var sid in ids)
                    skillLevels[sid.ToString()] = entry.UniformSkillLevel;
            }

            characters[key] = new Dictionary<string, object?>
            {
                ["level"] = entry.Level,
                ["rarity"] = entry.Rarity,
                ["affection"] = entry.Affection,
                ["skill_levels"] = skillLevels,
                ["mod_tier"] = new Dictionary<string, int>
                {
                    ["hp"] = entry.ModHp.Tier,
                    ["atk"] = entry.ModAtk.Tier,
                    ["def"] = entry.ModDef.Tier,
                },
                ["mod_level"] = new Dictionary<string, int>
                {
                    ["hp"] = entry.ModHp.Level,
                    ["atk"] = entry.ModAtk.Level,
                    ["def"] = entry.ModDef.Level,
                },
            };
        }

        var memories = data.Memories
            .Where(kv => kv.Value.Owned)
            .Select(kv => kv.Key)
            .OrderBy(k => k)
            .ToList();

        var payload = new Dictionary<string, object>
        {
            ["version"] = 1,
            ["source"] = "Better-Muv roster",
            ["characters"] = characters,
            ["owned_memories"] = memories,
            ["defaults"] = new Dictionary<string, int>
            {
                ["character_level"] = data.Defaults.CharacterLevel,
                ["affection"] = data.Defaults.Affection,
                ["skill_level"] = data.Defaults.SkillLevel,
                ["mod_tier"] = data.Defaults.ModTier,
                ["mod_level"] = data.Defaults.ModLevel,
            },
        };

        Directory.CreateDirectory(Path.GetDirectoryName(IzanamiCharConfigExportPath)!);
        File.WriteAllText(
            IzanamiCharConfigExportPath,
            JsonSerializer.Serialize(payload, JsonOptions));
    }
}
