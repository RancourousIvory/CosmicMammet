using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CosmicMammet.Core;

/// <summary>How a stellar mission is offered.</summary>
public enum MissionKind { Basic, Timed, Weather, Sequential, Critical, Master }

/// <summary>What an achievement asks for, so progress can be worked out from the live numbers.</summary>
public enum AchievementKind { Tool, AnyToolMaxed, Score, AnyScore, EveryScore, AllGold, Fortune, Mastery, EveryMastery, Quest }

/// <summary>Which classes an "any" or "every" achievement means.</summary>
public enum ClassGroup { None, Hand, Land, Both }

public sealed record JobInfo(uint Id, string Abbr, string Name, bool Crafter);
public sealed record WeatherChance(uint Id, string Name, int Chance);
public sealed record PlanetInfo(int Index, string Name, uint Territory, uint UnlockQuest, uint FirstMission, uint LastMission, WeatherChance[] Weather);

/// <summary>Research totals for one tool stage: what it takes to reach it, and the most a class can hold while on it.</summary>
public sealed record StageInfo(int[] Required, int[] Max);

/// <summary>Classes whose tool reached <paramref name="Finished"/> speed up everyone working towards stages From to To.</summary>
public sealed record TierInfo(int Finished, int From, int To);
public sealed record ToolStage(uint Item, string Name, uint Achievement);
public sealed record ToolInfo(uint Job, ToolStage[] Stages);
public sealed record ResearchReward(uint Job, int Type, int Amount);

/// <summary>What a class needs in one mission class before the next opens (D to C, C to B, B to A).</summary>
public sealed record Promotion(int Complete, int Gold);

public sealed record Mission(
    uint Id, string Name, int Planet, uint[] Jobs, int Rank, MissionKind Kind, int TimeLimit, int Silver, int Gold,
    uint After, int StartHour, int EndHour, uint Weather, uint[] Quests, int DevGrade, string Place,
    int Cosmocredits, int PlanetCredits, ResearchReward[] Research)
{
    /// <summary>The mission class as the game's list shows it. EX and EX+ are both class A.</summary>
    [JsonIgnore]
    public string RankName => Kind switch
    {
        MissionKind.Critical => "Critical",
        MissionKind.Master => "Master",
        _ => Rank switch { 1 => "D", 2 => "C", 3 => "B", 4 => "A", 5 => "A EX", 6 => "A EX+", _ => "?" },
    };

    /// <summary>Can be rated gold, so it counts towards "every mission with the highest rating".</summary>
    [JsonIgnore]
    public bool Rated => Kind != MissionKind.Master;
}

public sealed record AchievementInfo(
    uint Id, string Name, string Description, int Points, string Title, string Item, AchievementKind Kind,
    uint Job, ClassGroup Group, int Planet, int Stage, int Goal, uint Quest);

/// <summary>What a credit vendor item is, in the order the spending list takes them.</summary>
public enum ShopKind { Gear, Mount, Emote, Facewear, Orchestrion, FramerKit, Card, Materia, Other }

/// <summary>A Cosmic currency: Cosmocredits (Planet -1) or one planet's credits.</summary>
public sealed record CreditInfo(uint Item, string Name, int Cap, int Planet);

/// <summary>One item the Cosmocredit vendor sells. Set groups outfit pieces; Quest, when not 0, has to be done first.</summary>
public sealed record ShopItem(uint Item, string Name, uint Currency, int Cost, ShopKind Kind, string Set, uint Quest);

/// <summary>An entry of the in-game Stellar Successes list.</summary>
public sealed record SuccessInfo(uint Id, string Text, int Count, bool Daily);
public sealed record QuestInfo(uint Id, string Name, int Level, uint[] Previous, bool Cosmic, bool Main, string Place);

/// <summary>Everything the plugin knows about Cosmic Exploration, generated from the game's tables by tools/DataGen.</summary>
public sealed record CosmicTables(
    string GameVersion, JobInfo[] Jobs, PlanetInfo[] Planets, StageInfo[] Stages, TierInfo[] Tiers, Promotion[] Promotions,
    ToolInfo[] Tools, QuestInfo[] Quests, AchievementInfo[] Achievements, SuccessInfo[] Successes, Mission[] Missions,
    CreditInfo[] Credits, ShopItem[] Shop);

public sealed class CosmicData
{
    public const int ResearchTypes = 7;
    public const uint EndwalkerQuest = 70000;

    /// <summary>Planet credits one Cosmic Fortunes draw costs. Not in the tables; the wiki's Cosmic Fortune page.</summary>
    public const int FortuneCost = 1000;
    public static readonly string[] Numerals = { "I", "II", "III", "IV", "V", "VI", "VII" };

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public CosmicTables Tables { get; }
    public IReadOnlyDictionary<uint, Mission> Missions { get; }
    public IReadOnlyDictionary<uint, JobInfo> Jobs { get; }
    public IReadOnlyDictionary<uint, Mission[]> MissionsByJob { get; }
    public IReadOnlyDictionary<uint, ToolInfo> Tools { get; }
    public IReadOnlyDictionary<uint, QuestInfo> Quests { get; }
    public int FinalStage => Tables.Stages.Length;

    public CosmicData(CosmicTables tables)
    {
        Tables = tables;
        Missions = tables.Missions.ToDictionary(m => m.Id);
        Jobs = tables.Jobs.ToDictionary(j => j.Id);
        MissionsByJob = tables.Jobs.ToDictionary(j => j.Id, j => tables.Missions.Where(m => m.Jobs.Contains(j.Id)).ToArray());
        Tools = tables.Tools.ToDictionary(t => t.Job);
        Quests = tables.Quests.ToDictionary(q => q.Id);
    }

    /// <summary>The totals for a stage, counted from 1 (the first prototype) like the game does.</summary>
    public StageInfo Stage(int stage) => Tables.Stages[stage - 1];

    public PlanetInfo? PlanetByTerritory(uint territory) => Tables.Planets.FirstOrDefault(p => p.Territory == territory);

    /// <summary>The tier a tool at this stage is working through: the one its next stage belongs to.</summary>
    public TierInfo Tier(int stage) => Tables.Tiers.FirstOrDefault(t => stage + 1 >= t.From && stage + 1 <= t.To) ?? Tables.Tiers[^1];

    public JobInfo[] JobsIn(ClassGroup g) => Tables.Jobs.Where(j => g == ClassGroup.Both || (g == ClassGroup.Hand) == j.Crafter).ToArray();

    public static CosmicData Parse(Stream json) =>
        new(JsonSerializer.Deserialize<CosmicTables>(json, Json) ?? throw new InvalidDataException("The Cosmic data file is empty."));

    public static CosmicData LoadEmbedded()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("cosmic-data.json")
            ?? throw new InvalidDataException("The Cosmic data file is missing from the plugin.");
        return Parse(s);
    }
}
