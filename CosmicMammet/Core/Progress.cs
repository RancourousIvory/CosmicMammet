using System;
using System.Collections.Generic;

namespace CosmicMammet.Core;

/// <summary>One class's standing. Stage 0 means no cosmic tool yet, or not read yet when <see cref="ToolKnown"/> is false.</summary>
public sealed record ClassProgress
{
    public uint Job { get; init; }
    public int Level { get; init; }
    public bool ToolKnown { get; init; }

    /// <summary>Tool stage, 1 (first prototype) to 20 (final).</summary>
    public int Stage { get; init; }

    /// <summary>Research held per type, index 0 = type I. Totals: an upgrade doesn't use them up.</summary>
    public int[] Research { get; init; } = new int[CosmicData.ResearchTypes];

    /// <summary>Cosmic class score, or null until it was read once.</summary>
    public int? Score { get; init; }
}

/// <summary>What one finished mission gave, measured while you played. Used for estimates instead of guesses.</summary>
public sealed class Measured
{
    public int Runs { get; set; }
    public double Minutes { get; set; }

    /// <summary>The best class score a single run gave.</summary>
    public int BestScore { get; set; }
}

/// <summary>A character's whole Cosmic Exploration standing, as plain data. The planner only sees this.</summary>
public sealed record Progress
{
    public DateTime NowUtc { get; init; } = DateTime.UtcNow;
    public IReadOnlyDictionary<uint, ClassProgress> Classes { get; init; } = new Dictionary<uint, ClassProgress>();

    /// <summary>The class the character is on now (0 when it isn't a crafter or gatherer).</summary>
    public uint CurrentJob { get; init; }

    /// <summary>The class the player chose to work on first, or 0 to let the planner pick.</summary>
    public uint PreferredJob { get; init; }

    /// <summary>Index of the planet the character is on, or null.</summary>
    public int? Planet { get; init; }

    /// <summary>The current planet's infrastructure stage, or null.</summary>
    public int? DevGrade { get; init; }

    /// <summary>The mission log was read at least once, so the two sets below mean something.</summary>
    public bool MissionsKnown { get; init; }
    public IReadOnlySet<uint> Completed { get; init; } = new HashSet<uint>();
    public IReadOnlySet<uint> Golded { get; init; } = new HashSet<uint>();
    public IReadOnlySet<uint> QuestsDone { get; init; } = new HashSet<uint>();

    /// <summary>Earned achievements, or null until the game loaded the list.</summary>
    public IReadOnlySet<uint>? Achievements { get; init; }

    /// <summary>Counters the Achievements window showed (achievement id to current count).</summary>
    public IReadOnlyDictionary<uint, int> Counters { get; init; } = new Dictionary<uint, int>();

    /// <summary>Critical missions on offer right now (a Red Alert).</summary>
    public IReadOnlySet<uint> OpenCriticals { get; init; } = new HashSet<uint>();

    /// <summary>When an announced Red Alert starts, or null.</summary>
    public DateTime? RedAlertAtUtc { get; init; }
    public bool PilotSignupOpen { get; init; }
    public bool MechOpRunning { get; init; }
    /// <summary>Cosmocredits and planet credits held, by item, or null until the inventory was read.</summary>
    public IReadOnlyDictionary<uint, int>? Credits { get; init; }

    /// <summary>Vendor items the character has: unlocked, in a bag or armoury chest, equipped or in the glamour dresser.</summary>
    public IReadOnlySet<uint> Owned { get; init; } = new HashSet<uint>();
    public IReadOnlyDictionary<uint, Measured> Measured { get; init; } = new Dictionary<uint, Measured>();

    public ClassProgress Class(uint job) => Classes.TryGetValue(job, out var c) ? c : new ClassProgress { Job = job };
}
