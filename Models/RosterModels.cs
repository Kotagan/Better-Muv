using System.Text.Json.Serialization;

namespace BetterMuv.Models;

/// <summary>用户拥有的角色/回忆录入，对齐 Izanami char_config 覆盖字段。</summary>
public sealed class RosterData
{
    public int Version { get; set; } = 1;

    /// <summary>全局默认：新录入角色时预填。</summary>
    public RosterDefaults Defaults { get; set; } = new();

    public Dictionary<string, RosterCharacterEntry> Characters { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, RosterMemoryEntry> Memories { get; set; } = new(StringComparer.Ordinal);
}

public sealed class RosterDefaults
{
    public int CharacterLevel { get; set; } = 200;
    public int Affection { get; set; } = 40;
    public int SkillLevel { get; set; } = 15;
    public int ModTier { get; set; } = 10;
    public int ModLevel { get; set; } = 55;
}

public sealed class RosterCharacterEntry
{
    public bool Owned { get; set; } = true;
    public int Level { get; set; } = 200;
    /// <summary>星级 / 突破档，对应 Izanami rarity（常见 1–14）。</summary>
    public int Rarity { get; set; } = 14;
    public int Affection { get; set; } = 40;

    /// <summary>技能等级：skillId → level。空则用 UniformSkillLevel。</summary>
    public Dictionary<string, int> SkillLevels { get; set; } = new(StringComparer.Ordinal);

    /// <summary>未单独配置技能时统一等级。</summary>
    public int UniformSkillLevel { get; set; } = 15;

    public RosterModuleEntry ModHp { get; set; } = new();
    public RosterModuleEntry ModAtk { get; set; } = new();
    public RosterModuleEntry ModDef { get; set; } = new();
}

public sealed class RosterModuleEntry
{
    public int Tier { get; set; } = 10;
    public int Level { get; set; } = 55;
}

public sealed class RosterMemoryEntry
{
    public bool Owned { get; set; } = true;
    /// <summary>预留：回忆强化等级（当前战斗模拟主要用是否持有）。</summary>
    public int Level { get; set; } = 1;
}

/// <summary>从 Assets/Roster/catalog.json 加载的图鉴条目。</summary>
public sealed class RosterCatalog
{
    public int Version { get; set; }
    public string? Source { get; set; }
    public List<RosterCatalogCharacter> Characters { get; set; } = new();
    public List<RosterCatalogMemory> Memories { get; set; } = new();
}

public sealed class RosterCatalogCharacter
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public int DefaultRarity { get; set; } = 1;
    public int? Attribute { get; set; }
    public List<int> SkillIds { get; set; } = new();

    [JsonIgnore]
    public string DisplayName =>
        string.IsNullOrWhiteSpace(ShortName) ? $"{Name} ({Id})" : $"{ShortName} · {Name} ({Id})";
}

public sealed class RosterCatalogMemory
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Rarity { get; set; } = 1;

    [JsonIgnore]
    public string DisplayName => $"{Name} ★{Rarity} ({Id})";
}
