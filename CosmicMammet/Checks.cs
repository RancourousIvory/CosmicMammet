using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CosmicMammet.Core;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using AchievementKind = CosmicMammet.Core.AchievementKind;

namespace CosmicMammet;

/// <summary>
/// Compares what Cosmic Mammet worked out with what the game itself shows, window by window.
/// Results are kept until something newer is seen, so a check stays ticked after you close the window.
/// </summary>
public sealed unsafe class Checks
{
    private const uint BasicGroups = 4;

    private readonly Plugin plugin;
    private readonly Dictionary<string, CheckLine> lines = new();
    private CheckLine? dataFile;

    public Checks(Plugin plugin) => this.plugin = plugin;

    public IEnumerable<CheckLine> Lines => lines.Values;

    public void Clear() => lines.Clear();

    private CosmicData Data => plugin.Data;

    private void Set(CheckLine line)
    {
        // "Not seen" never wipes an earlier result.
        if (line.Result != CheckResult.NotSeen || !lines.TryGetValue(line.Name, out var old) || old.Result == CheckResult.NotSeen)
            lines[line.Name] = line;
    }

    public void Run()
    {
        var p = plugin.State.Snapshot(DateTime.UtcNow);
        Set(dataFile ??= DataFile());
        Set(Planets(p));
        Set(ResearchTotals());
        Set(Compare.Scores(p.Classes.Values.Where(c => c.Score > 0).Select(c => (Data.Jobs[c.Job].Abbr, c.Score!.Value)).ToArray(), CosmicWindows()));
        Set(MissionStars(p));
        Set(MissionGroups());
        Set(AchievementList(p));
        Set(AchievementCounters(p));
    }

    /// <summary>The committed data file against the tables of the game that's running.</summary>
    private CheckLine DataFile()
    {
        const string name = "Data file covers this game version";
        var problems = new List<string>();
        var missions = Plugin.DataManager.GetExcelSheet<WKSMissionUnit>().Where(r => r.Name.ExtractText() != "").ToDictionary(r => r.RowId, r => r.Name.ExtractText());
        var added = missions.Keys.Count(id => !Data.Missions.ContainsKey(id));
        var renamed = Data.Tables.Missions.Count(m => !missions.TryGetValue(m.Id, out var n) || n != m.Name);
        if (added > 0)
            problems.Add($"{added} missions are new");
        if (renamed > 0)
            problems.Add($"{renamed} missions changed");
        var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Achievement>();
        var changed = Data.Tables.Achievements.Count(a => !sheet.TryGetRow(a.Id, out var r) || r.Name.ExtractText() != a.Name);
        if (changed > 0)
            problems.Add($"{changed} achievements changed");
        return problems.Count == 0
            ? new CheckLine(name, CheckResult.Match, $"{missions.Count} missions and {Data.Tables.Achievements.Length} achievements are the same (made for {Data.Tables.GameVersion}).")
            : new CheckLine(name, CheckResult.Mismatch, string.Join(", ", problems) + ". Cosmic Mammet needs an update.");
    }

    private CheckLine Planets(Progress p)
    {
        const string name = "Open planets";
        if (!plugin.State.Live)
            return new CheckLine(name, CheckResult.NotSeen, "Visit a planet.");
        var ours = Data.Tables.Planets.Count(x => plugin.Planner.PlanetOpen(p, x.Index)) - 1;
        return ours == plugin.State.RawLatestPlanet
            ? new CheckLine(name, CheckResult.Match, $"Both say {Data.Tables.Planets[Math.Max(0, ours)].Name} is the latest.")
            : new CheckLine(name, CheckResult.Mismatch, $"From quests: planet {ours + 1}. The game: planet {plugin.State.RawLatestPlanet + 1}.");
    }

    private CheckLine ResearchTotals()
    {
        const string name = "Research needed and caps per tool";
        if (!plugin.State.Live)
            return new CheckLine(name, CheckResult.NotSeen, "Visit a planet.");
        var wrong = new List<string>();
        var count = 0;
        foreach (var raw in plugin.State.Raw.Where(r => r.Stage >= 1 && r.Stage < Data.FinalStage))
        {
            var need = Data.Stage(raw.Stage + 1).Required;
            var max = Data.Stage(raw.Stage).Max;
            for (var t = 0; t < need.Length; t++)
            {
                if (!raw.Available[t])
                    continue;
                count++;
                if (raw.Needed[t] != need[t] || raw.Max[t] != max[t])
                    wrong.Add($"{Data.Jobs[raw.Job].Abbr} {CosmicData.Numerals[t]} {raw.Needed[t]}/{raw.Max[t]}, expected {need[t]}/{max[t]}");
            }
        }
        if (count == 0)
            return new CheckLine(name, CheckResult.NotSeen, "Needs a tool that isn't finished.");
        return wrong.Count == 0
            ? new CheckLine(name, CheckResult.Match, $"All {count} totals agree.")
            : new CheckLine(name, CheckResult.Mismatch, string.Join("; ", wrong.Take(4)) + (wrong.Count > 4 ? $" and {wrong.Count - 4} more" : ""));
    }

    private static List<AgentWKSMission.MissionEntry> MissionList()
    {
        var agent = AgentWKSMission.Instance();
        return agent == null || !agent->IsAgentActive() || agent->Data == null ? [] : [.. agent->Data->MissionList.AsSpan()];
    }

    private CheckLine MissionStars(Progress p)
    {
        const string name = "Gold stars in the mission list";
        var list = MissionList().Where(m => Data.Missions.TryGetValue(m.MissionUnitId, out var x) && x.Rated).ToArray();
        if (list.Length == 0)
            return new CheckLine(name, CheckResult.NotSeen, "Open the Stellar Missions window or its mission log.");
        var gold = list.Where(m => m.Flags.HasFlag(AgentWKSMission.MissionFlags.Gold)).Select(m => m.MissionUnitId).ToHashSet();
        var ours = list.Where(m => p.Golded.Contains(m.MissionUnitId)).Select(m => m.MissionUnitId).ToHashSet();
        var line = Compare.Sets(name, ours, gold, id => Data.Missions[id].Name);
        return line.Result == CheckResult.Match ? line with { Detail = $"{list.Length} missions in the list, {gold.Count} gold in both." } : line;
    }

    /// <summary>The game's own grouping (class, weather, time, sequence, critical, master) against ours.</summary>
    private CheckLine MissionGroups()
    {
        const string name = "Mission types in the mission list";
        var list = MissionList().Where(m => Data.Missions.ContainsKey(m.MissionUnitId)).ToArray();
        if (list.Length == 0)
            return new CheckLine(name, CheckResult.NotSeen, "Open the Stellar Missions window or its mission log.");
        var wrong = list.Where(m => !GroupFits(m.MissionGroup, Data.Missions[m.MissionUnitId])).Select(m => $"{Data.Missions[m.MissionUnitId].Name} (group {m.MissionGroup})").ToArray();
        return wrong.Length == 0
            ? new CheckLine(name, CheckResult.Match, $"{list.Length} missions agree.")
            : new CheckLine(name, CheckResult.Mismatch, string.Join(", ", wrong.Take(5)) + (wrong.Length > 5 ? $" and {wrong.Length - 5} more" : ""));
    }

    private static bool GroupFits(byte group, Mission m) => group switch
    {
        >= 1 and <= (byte)BasicGroups => m.Kind is MissionKind.Basic or MissionKind.Sequential && Math.Min(m.Rank, 4) == group,
        12 => m.Kind == MissionKind.Weather,
        13 => m.Kind == MissionKind.Timed,
        14 => m.Kind == MissionKind.Sequential,
        15 => m.Kind == MissionKind.Critical,
        16 => m.Kind == MissionKind.Master,
        _ => true, // a group we don't know says nothing
    };

    /// <summary>What the tools, scores and quests say should be earned, against the game's list.</summary>
    private CheckLine AchievementList(Progress p)
    {
        const string name = "Earned achievements";
        if (p.Achievements == null || !p.MissionsKnown)
            return new CheckLine(name, CheckResult.NotSeen, "Open the Achievements window, and visit a planet once.");
        var derived = plugin.Planner.Achievements(p with { Achievements = null })
            .Where(s => s.Current != null && s.Info.Kind is not (AchievementKind.AllGold or AchievementKind.Fortune or AchievementKind.Mastery or AchievementKind.EveryMastery)).ToArray();
        return Compare.Sets(name, derived.Where(s => s.Done).Select(s => s.Info.Id).ToArray(),
            derived.Select(s => s.Info.Id).Where(p.Achievements.Contains).ToArray(), id => Data.Tables.Achievements.First(a => a.Id == id).Name);
    }

    /// <summary>The counter of each achievement you clicked, against our own count.</summary>
    private CheckLine AchievementCounters(Progress p)
    {
        const string name = "Achievement counters";
        var seen = new List<string>();
        var wrong = new List<string>();
        foreach (var s in plugin.Planner.Achievements(p with { Achievements = null }))
        {
            if (!plugin.State.SeenCounters.TryGetValue(s.Info.Id, out var game) || s.Info.Kind is not (AchievementKind.Score or AchievementKind.AllGold or AchievementKind.Fortune or AchievementKind.Mastery))
                continue;
            seen.Add(s.Info.Name);
            if (game.Max != s.Goal)
                wrong.Add($"{s.Info.Name}: goal {game.Max:N0}, expected {s.Goal:N0}");
            else if (s.Current is { } ours && Math.Min(ours, s.Goal) != Math.Min(game.Current, s.Goal))
                wrong.Add($"{s.Info.Name}: {game.Current:N0} in the game, {ours:N0} here");
        }
        if (seen.Count == 0)
            return new CheckLine(name, CheckResult.NotSeen, "Click a class score, gold star, fortune or mastery achievement in the Achievements window.");
        return wrong.Count == 0 ? new CheckLine(name, CheckResult.Match, "Agrees for " + string.Join(", ", seen)) : new CheckLine(name, CheckResult.Mismatch, string.Join("; ", wrong));
    }

    /// <summary>The text of every open Cosmic Exploration window.</summary>
    private static List<IReadOnlyCollection<string>> CosmicWindows()
    {
        var result = new List<IReadOnlyCollection<string>>();
        var stage = RaptureAtkUnitManager.Instance();
        if (stage == null)
            return result;
        var list = stage->AtkUnitManager.AllLoadedUnitsList;
        for (var i = 0; i < list.Count && i < list.Entries.Length; i++)
        {
            var addon = list.Entries[i].Value;
            if (addon == null || !addon->IsVisible || !addon->NameString.StartsWith("WKS", StringComparison.Ordinal))
                continue;
            var texts = new List<string>();
            Collect(&addon->UldManager, texts, 0);
            result.Add(texts);
        }
        return result;
    }

    private static void Collect(AtkUldManager* uld, List<string> texts, int depth)
    {
        if (depth > 8 || uld->NodeList == null)
            return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null)
                continue;
            if (node->Type == NodeType.Text)
                texts.Add(((AtkTextNode*)node)->NodeText.ToString());
            else if ((ushort)node->Type >= 1000 && ((AtkComponentNode*)node)->Component != null)
                Collect(&((AtkComponentNode*)node)->Component->UldManager, texts, depth + 1);
        }
    }

    /// <summary>Everything needed to look into a mismatch. No character name, id or world.</summary>
    public string Export()
    {
        var st = plugin.State;
        var p = st.Snapshot(DateTime.UtcNow);
        var s = new StringBuilder();
        s.AppendLine($"Cosmic Mammet {typeof(Plugin).Assembly.GetName().Version}, data for {Data.Tables.GameVersion}, {p.NowUtc:u}");
        s.AppendLine($"Planet {p.Planet?.ToString() ?? "none"}, infrastructure {p.DevGrade?.ToString() ?? "-"}, latest planet {st.RawLatestPlanet}, live {st.Live}, rates {string.Join("/", st.RawRates)}");
        s.AppendLine($"Events: {st.RawEvents}");
        s.AppendLine($"Missions done {p.Completed.Count}, gold {p.Golded.Count}; quests done {string.Join(",", p.QuestsDone.Order())}");
        s.AppendLine($"Achievements: {(p.Achievements == null ? "not loaded" : string.Join(",", p.Achievements.Order()))}");
        s.AppendLine($"Credits: {(p.Credits == null ? "not read" : string.Join(", ", Data.Tables.Credits.Select(c => $"{c.Name} {p.Credits.GetValueOrDefault(c.Item)}")))}; vendor items owned {string.Join(",", p.Owned.Order())}");
        s.AppendLine($"Counters: {string.Join(", ", st.SeenCounters.Select(c => $"{c.Key}={c.Value.Current}/{c.Value.Max}"))}");
        s.AppendLine();
        foreach (var l in lines.Values)
            s.AppendLine($"[{l.Result}] {l.Name}: {l.Detail}");
        s.AppendLine();
        foreach (var c in p.Classes.Values)
        {
            s.AppendLine($"{Data.Jobs[c.Job].Abbr} level {c.Level}, stage {c.Stage}, score {c.Score?.ToString() ?? "-"}, research {string.Join("/", c.Research)}, class open {plugin.Planner.OpenRank(p, c.Job)}");
            if (st.Raw.FirstOrDefault(r => r.Job == c.Job) is { } raw)
                s.AppendLine($"  game: stage {raw.Stage} (unlocked {raw.Unlocked}), now {string.Join("/", raw.Current)}, needed {string.Join("/", raw.Needed)}, cap {string.Join("/", raw.Max)}, types {string.Join("", raw.Available.Select(a => a ? 1 : 0))}");
        }
        s.AppendLine();
        foreach (var l in plugin.Plan?.Advice ?? [])
            s.AppendLine($"{l.Kind}: {l.Title} | {l.Detail}");
        foreach (var (id, m) in p.Measured.OrderBy(x => x.Key))
            s.AppendLine($"Measured {id}: {m.Runs} runs, {m.Minutes:0.0} min, best score {m.BestScore}");
        return s.ToString();
    }
}
