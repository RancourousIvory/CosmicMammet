using System;
using System.Collections.Generic;
using CosmicMammet.Core;
using Dalamud.Configuration;

namespace CosmicMammet;

/// <summary>What Cosmic Mammet remembers about one class. The game only loads these on a Cosmic Exploration planet.</summary>
[Serializable]
public class ClassMemory
{
    public int Stage { get; set; }
    public int[] Research { get; set; } = new int[CosmicData.ResearchTypes];
    public int Score { get; set; }
}

/// <summary>What Cosmic Mammet remembers about one character between sessions.</summary>
[Serializable]
public class CharacterMemory
{
    public Dictionary<uint, ClassMemory> Classes { get; set; } = new();
    public HashSet<uint> Completed { get; set; } = new();
    public HashSet<uint> Golded { get; set; } = new();

    /// <summary>When tools, scores and missions were last read, or null if never.</summary>
    public DateTime? SeenUtc { get; set; }

    /// <summary>Earned Cosmic achievements, from the last time the achievement list was loaded.</summary>
    public HashSet<uint>? Achievements { get; set; }

    /// <summary>Counters the Achievements window showed, by achievement.</summary>
    public Dictionary<uint, int> Counters { get; set; } = new();
    public Dictionary<uint, Measured> Measured { get; set; } = new();

    /// <summary>Credit vendor items seen in a bag, the armoury chest or the glamour dresser, or unlocked.</summary>
    public HashSet<uint> Owned { get; set; } = new();
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool ShowWidget = true;
    public bool WidgetLocked = false;
    public float WidgetOpacity { get; set; } = 0.6f;
    public bool HideInCutscene = true;

    /// <summary>Only show the widget on a Cosmic Exploration planet.</summary>
    public bool WidgetOnlyOnPlanets = true;
    public int WidgetAdviceCount { get; set; } = 4;
    public bool ShowServerInfoBar = true;

    /// <summary>The class to work on first while its tier is unfinished, or 0 to let Cosmic Mammet pick.</summary>
    public uint PreferredJob { get; set; }
    public bool HideEarned = false;

    public Dictionary<ulong, CharacterMemory> Characters { get; set; } = new();

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
