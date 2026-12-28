using System;
using System.Collections.Generic;
using System.Linq;

namespace CosmicMammet.Core;

public enum AdviceKind { Unlock, Now, Upgrade, Tool, Gold, Score, Mastery, Other }

/// <param name="Mission">The mission it's about, or 0.</param>
/// <param name="Job">The class it's about, or 0.</param>
public sealed record Advice(AdviceKind Kind, string Title, string Detail, uint Job = 0, uint Mission = 0);

/// <summary>Missions still to run to take a tool to a stage, if every one is rated gold.</summary>
/// <param name="Runs">Null when no mission on an open planet gives a type the tool still needs.</param>
public sealed record ToolEstimate(int TargetStage, int? Runs, double Minutes, IReadOnlyDictionary<uint, int> Missions);

/// <summary>The class to work on next, and why it was picked.</summary>
/// <summary>The spending list's steps, in the order the list takes them.</summary>
public enum SpendStep { Gear, Collectable, Fortune, Materia }

/// <summary>One thing to spend credits on. Open is false while a quest still locks it; Affordable when the balance covers it now.</summary>
public sealed record SpendLine(SpendStep Step, uint Currency, string Title, string Detail, int Cost, bool Open, bool Affordable);

public sealed record ToolChoice(uint Job, ToolEstimate Estimate, string Why);

public sealed record Pick(Mission Mission, double PerMinute, double Useful, bool NewGold);
public sealed record Window(Mission Mission, Opening Opening);
public sealed record AchievementStatus(AchievementInfo Info, bool Done, int? Current, int Goal);

/// <summary>Works out what's left and the best next step. Pure: no game, no clock of its own.</summary>
public sealed class Planner
{
    /// <summary>A gold rating pays five times the listed research, silver four times.</summary>
    public const int GoldMultiplier = 5;

    /// <summary>The level a mission class opens at: D, C, B, A.</summary>
    public static readonly int[] RankLevels = { 10, 50, 90, 100 };

    /// <summary>Research only a later stage needs counts this much: a tie-breaker between missions.</summary>
    private const double LaterWeight = 0.1;

    /// <summary>A mission that also earns a missing gold star is worth a little more than its research.</summary>
    private const double NewGoldBonus = 1.25;

    private readonly CosmicData data;

    public Planner(CosmicData data) => this.data = data;

    // ---- What's open ----

    public bool PlanetOpen(Progress p, int planet) => p.QuestsDone.Contains(data.Tables.Planets[planet].UnlockQuest);

    /// <summary>The highest mission class open to a class: 1 (D) to 4 (A), or 0 below level 10.</summary>
    public int OpenRank(Progress p, uint job)
    {
        var level = p.Class(job).Level;
        if (level < RankLevels[0])
            return 0;
        var rank = 1;
        foreach (var need in data.Tables.Promotions)
        {
            if (level < RankLevels[rank])
                break;
            var (done, gold) = RankCounts(p, job, rank);
            if (done < need.Complete || gold < need.Gold)
                break;
            rank++;
        }
        return rank;
    }

    /// <summary>Different missions of a class (D = 1 ...) finished and golded, on every planet together.</summary>
    public (int Done, int Gold) RankCounts(Progress p, uint job, int rank)
    {
        var set = data.MissionsByJob[job].Where(m => m.Rank == rank && m.Kind is not (MissionKind.Critical or MissionKind.Master)).ToArray();
        return (set.Count(m => p.Completed.Contains(m.Id)), set.Count(m => p.Golded.Contains(m.Id)));
    }

    /// <summary>Why a mission can't be taken yet, or null when it can (its time or weather window aside).</summary>
    public string? Blocked(Progress p, Mission m, uint job)
    {
        var planet = data.Tables.Planets[m.Planet];
        if (!PlanetOpen(p, m.Planet))
            return $"{planet.Name} isn't open yet";
        foreach (var other in m.Jobs.Where(j => j != job))
            if (p.Class(other).Level < RankLevels[^1])
                return $"also needs {data.Jobs[other].Name} at level {RankLevels[^1]}";
        foreach (var q in m.Quests)
            if (!p.QuestsDone.Contains(q))
                return $"needs the quest {QuestName(q)}";
        if (m.Planet == p.Planet && p.DevGrade is { } grade && grade > 0 && grade < m.DevGrade)
            return "needs more infrastructure on this planet";
        var level = p.Class(job).Level;
        switch (m.Kind)
        {
            case MissionKind.Critical:
                return level < RankLevels[0] ? $"needs level {RankLevels[0]}" : null;
            case MissionKind.Master:
                var c = p.Class(job);
                return c.Stage >= data.FinalStage ? null : "needs the final cosmic tool";
        }
        var rank = Math.Min(m.Rank, 4);
        return OpenRank(p, job) >= rank ? null : $"class {"DCBA"[rank - 1]} missions aren't open yet";
    }

    // ---- Tools ----

    /// <summary>
    /// The speed-up for a tool at this stage: +50% when one or two classes finished its tier, +100% at three or four,
    /// +150% from five.
    /// </summary>
    public double Rate(Progress p, int stage)
    {
        var tier = data.Tier(stage);
        return RateFor(p.Classes.Values.Count(c => c.Stage >= tier.Finished));
    }

    public static double RateFor(int finished) => finished switch { 0 => 1, <= 2 => 1.5, <= 4 => 2, _ => 2.5 };

    /// <summary>The last stage the open planets allow.</summary>
    public int StageCap(Progress p)
    {
        var cap = 0;
        for (var i = 0; i < data.Tables.Planets.Length && i < data.Tables.Tiers.Length; i++)
            if (PlanetOpen(p, i))
                cap = data.Tables.Tiers[i].To;
        return cap;
    }

    /// <summary>All research for the next stage is in: Researchingway can upgrade the tool.</summary>
    public bool ReadyToUpgrade(Progress p, uint job)
    {
        var c = p.Class(job);
        return c.ToolKnown && c.Stage > 0 && c.Stage < StageCap(p) && Enough(c.Stage, c.Research);
    }

    private bool Enough(int stage, int[] held)
    {
        var need = data.Stage(stage + 1).Required;
        for (var i = 0; i < need.Length; i++)
            if (held[i] < need[i])
                return false;
        return true;
    }

    /// <summary>The research a gold rating of this mission adds that the tool can still use.</summary>
    public double Useful(Mission m, uint job, int stage, int[] held, int target, double rate)
    {
        if (stage < 1 || stage >= target)
            return 0;
        var next = data.Stage(stage + 1).Required;
        var max = data.Stage(stage).Max;
        var final = data.Stage(target).Required;
        double value = 0;
        foreach (var r in m.Research)
        {
            if (r.Job != job)
                continue;
            var i = r.Type - 1;
            var kept = Math.Min(Math.Floor(r.Amount * GoldMultiplier * rate), Math.Max(0, max[i] - held[i]));
            var now = Math.Min(kept, Math.Max(0, next[i] - held[i]));
            var later = Math.Min(kept - now, Math.Max(0, final[i] - Math.Max(held[i], next[i])));
            value += now + LaterWeight * later;
        }
        return value;
    }

    /// <summary>Minutes a mission takes: measured when you've run it, otherwise a rough figure for its class.</summary>
    public static double Minutes(Progress p, Mission m)
    {
        if (p.Measured.TryGetValue(m.Id, out var seen) && seen.Runs > 0 && seen.Minutes > 0)
            return seen.Minutes;
        var guess = m.Kind switch
        {
            MissionKind.Critical => 4,
            MissionKind.Master => 8,
            _ => m.Rank switch { 1 => 2, 2 => 2.5, 3 => 3, 4 => 4, _ => 5.0 },
        };
        return m.TimeLimit > 0 ? Math.Min(guess, m.TimeLimit / 60.0) : guess;
    }

    /// <summary>
    /// Plays out the upgrade from here to <paramref name="target"/>, always taking the mission that gives the most
    /// useful research per minute. Only missions that are always on offer, so it doesn't depend on weather or time.
    /// </summary>
    public ToolEstimate Estimate(Progress p, uint job, int target)
    {
        var c = p.Class(job);
        var stage = Math.Max(1, c.Stage);
        var held = (int[])c.Research.Clone();
        var counts = new Dictionary<uint, int>();
        var options = data.MissionsByJob[job].Where(m => m.Kind == MissionKind.Basic && m.Research.Length > 0 && Blocked(p, m, job) == null)
            .Select(m => (Mission: m, Minutes: Minutes(p, m))).ToArray();
        var runs = 0;
        double minutes = 0;
        while (stage < target)
        {
            if (Enough(stage, held))
            {
                stage++;
                continue;
            }
            var rate = Rate(p, stage);
            var need = data.Stage(stage + 1).Required;
            (Mission? Mission, double Minutes, double Value) best = (null, 0, 0);
            foreach (var (m, time) in options)
            {
                // It has to move the next stage forward, or the loop would fill up on later research and never end.
                if (!m.Research.Any(r => r.Job == job && held[r.Type - 1] < need[r.Type - 1]))
                    continue;
                var v = Useful(m, job, stage, held, target, rate) / time;
                if (v > best.Value)
                    best = (m, time, v);
            }
            if (best.Mission == null)
                return new ToolEstimate(target, null, 0, counts);
            var max = data.Stage(stage).Max;
            foreach (var r in best.Mission.Research.Where(r => r.Job == job))
                held[r.Type - 1] = Math.Max(held[r.Type - 1], Math.Min(max[r.Type - 1], held[r.Type - 1] + (int)(r.Amount * GoldMultiplier * rate)));
            runs++;
            minutes += best.Minutes;
            counts[best.Mission.Id] = counts.GetValueOrDefault(best.Mission.Id) + 1;
        }
        return new ToolEstimate(target, runs, minutes, counts);
    }

    /// <summary>
    /// The class to work on. Each class that finishes a tier speeds up that tier for the rest, so finish the one
    /// that's closest before starting the next, lowest tier first. The current class wins when it's nearly as close.
    /// </summary>
    public (uint Job, ToolEstimate Estimate)? NextTool(Progress p) => ToolChoice(p) is { } c ? (c.Job, c.Estimate) : null;

    /// <summary>Two classes this close to the end of their tier count as equally close.</summary>
    private const double SameProgress = 0.02;

    /// <summary>
    /// The class to work on, and why. Order: the class you chose in the settings; the lowest unfinished tier; the
    /// class furthest through it (finishing it speeds up the rest); then, between equals, crafters before gatherers,
    /// the class you're on, the highest level, and the game's class order.
    /// </summary>
    public ToolChoice? ToolChoice(Progress p)
    {
        var cap = StageCap(p);
        var open = data.Tables.Jobs.Select(j => p.Class(j.Id))
            .Where(c => c.ToolKnown && c.Stage > 0 && c.Stage < cap && OpenRank(p, c.Job) > 0).ToArray();
        if (open.Length == 0)
            return null;
        var tier = open.Min(c => data.Tier(c.Stage).To);
        var inTier = open.Where(c => data.Tier(c.Stage).To == tier).ToArray();
        ToolChoice Choose(ClassProgress c, string why) => new(c.Job, Estimate(p, c.Job, tier), why);

        if (inTier.FirstOrDefault(c => c.Job == p.PreferredJob) is { } preferred)
            return Choose(preferred, "You chose to work on it first in the settings.");
        var furthest = inTier.Max(c => TierProgress(c, tier));
        var equal = inTier.Where(c => TierProgress(c, tier) >= furthest - SameProgress).ToArray();
        var best = equal.OrderByDescending(c => data.Jobs[c.Job].Crafter).ThenByDescending(c => c.Job == p.CurrentJob)
            .ThenByDescending(c => c.Level).ThenBy(c => c.Job).First();
        if (equal.Length == 1)
            return Choose(best, inTier.Length > 1 ? "It's the furthest through this tier." : "");
        var why = best.Job == p.CurrentJob ? "you're on it"
            : !data.Jobs[best.Job].Crafter || equal.All(c => !data.Jobs[c.Job].Crafter) ? best.Level > equal.Where(c => c.Job != best.Job).Max(c => c.Level) ? "it's your highest level" : "it's first in the game's class order"
            : equal.Any(c => !data.Jobs[c.Job].Crafter) && equal.Count(c => data.Jobs[c.Job].Crafter) == 1 ? "crafter tools go faster than gatherer ones"
            : best.Level > equal.Where(c => c.Job != best.Job && data.Jobs[c.Job].Crafter).Max(c => c.Level) ? "it's your highest level crafter"
            : "it's first in the game's class order";
        var others = equal.Count(c => c.Job != best.Job);
        return Choose(best, $"{others} other class{(others == 1 ? " is" : "es are")} just as far along, so any of them would do; this one because {why}. You can pick your own in Settings.");
    }

    /// <summary>How far a class is through the research for the end of a tier, from 0 to 1.</summary>
    public double TierProgress(ClassProgress c, int tierEnd)
    {
        var from = data.Tables.Tiers.First(t => t.To == tierEnd).From;
        var start = data.Stage(Math.Max(1, from - 1)).Required;
        var end = data.Stage(tierEnd).Required;
        double done = 0, total = 0;
        for (var i = 0; i < end.Length; i++)
        {
            total += end[i] - start[i];
            done += Math.Clamp(c.Research[i], start[i], end[i]) - start[i];
        }
        return total <= 0 ? 1 : done / total;
    }

    /// <summary>The best missions for a class's tool right now, on one planet or (null) all of them.</summary>
    public List<Pick> ToolPicks(Progress p, uint job, int? planet = null)
    {
        var c = p.Class(job);
        var target = data.Tier(Math.Max(1, c.Stage)).To;
        var rate = Rate(p, c.Stage);
        return data.MissionsByJob[job]
            .Where(m => (planet == null || m.Planet == planet) && Offered(p, m) && Blocked(p, m, job) == null)
            .Select(m =>
            {
                var useful = Useful(m, job, c.Stage, c.Research, target, rate);
                var newGold = m.Rated && !p.Golded.Contains(m.Id);
                return new Pick(m, useful * (newGold ? NewGoldBonus : 1) / Minutes(p, m), useful, newGold);
            })
            .Where(x => x.Useful > 0).OrderByDescending(x => x.PerMinute).ThenBy(x => x.Mission.Id).ToList();
    }

    /// <summary>Could be in the list right now. Sequential missions only follow another, so they're never a plan on their own.</summary>
    private bool Offered(Progress p, Mission m) => m.Kind switch
    {
        MissionKind.Basic or MissionKind.Master => true,
        MissionKind.Critical => p.OpenCriticals.Contains(m.Id),
        MissionKind.Sequential => false,
        _ => EorzeaClock.Next(m, data.Tables.Planets[m.Planet], p.NowUtc) is { } o && o.OpenAt(p.NowUtc),
    };

    // ---- Gold stars, timed windows, score ----

    public (int Gold, int Total) GoldCount(Progress p, int planet, uint? job = null)
    {
        var set = data.Tables.Missions.Where(m => m.Rated && m.Planet == planet && (job == null || m.Jobs.Contains(job.Value))).ToArray();
        return (set.Count(m => p.Golded.Contains(m.Id)), set.Length);
    }

    /// <summary>Timed and weather missions still without a gold star, soonest first.</summary>
    public List<Window> Windows(Progress p, int? planet = null) =>
        data.Tables.Missions
            .Where(m => m.Kind is MissionKind.Timed or MissionKind.Weather && (planet == null || m.Planet == planet)
                && !p.Golded.Contains(m.Id) && Blocked(p, m, m.Jobs[0]) == null)
            .Select(m => (Mission: m, Next: EorzeaClock.Next(m, data.Tables.Planets[m.Planet], p.NowUtc)))
            .Where(x => x.Next != null).Select(x => new Window(x.Mission, x.Next!.Value))
            .OrderBy(w => w.Opening.StartUtc).ThenBy(w => w.Opening.EndUtc).ThenBy(w => w.Mission.Id).ToList();

    /// <summary>Runs left to a class score, from the best mission you've measured. Null until one was measured.</summary>
    public (Mission Mission, int Runs, double Minutes)? ScorePlan(Progress p, uint job, int goal)
    {
        var left = goal - (p.Class(job).Score ?? 0);
        if (left <= 0)
            return null;
        var best = data.MissionsByJob[job].Where(m => p.Measured.TryGetValue(m.Id, out var x) && x.BestScore > 0)
            .OrderByDescending(m => p.Measured[m.Id].BestScore / Minutes(p, m)).FirstOrDefault();
        if (best == null)
            return null;
        var runs = (int)Math.Ceiling(left / (double)p.Measured[best.Id].BestScore);
        return (best, runs, runs * Minutes(p, best));
    }

    // ---- Achievements ----

    public List<AchievementStatus> Achievements(Progress p) => data.Tables.Achievements.Select(a => Status(p, a)).ToList();

    public AchievementStatus Status(Progress p, AchievementInfo a)
    {
        int? current;
        var goal = Math.Max(1, a.Goal);
        switch (a.Kind)
        {
            case AchievementKind.Tool:
                goal = a.Stage;
                current = p.Class(a.Job).ToolKnown ? p.Class(a.Job).Stage : null;
                break;
            case AchievementKind.AnyToolMaxed:
                goal = a.Stage;
                current = p.Classes.Values.Any(c => c.ToolKnown) ? p.Classes.Values.Max(c => c.Stage) : null;
                break;
            case AchievementKind.Score:
                current = p.Class(a.Job).Score;
                break;
            case AchievementKind.AnyScore:
                current = data.JobsIn(a.Group).Max(j => p.Class(j.Id).Score);
                break;
            case AchievementKind.EveryScore:
                var jobs = data.JobsIn(a.Group);
                current = jobs.All(j => p.Class(j.Id).Score == null) ? null : jobs.Count(j => p.Class(j.Id).Score >= a.Goal);
                goal = jobs.Length;
                break;
            case AchievementKind.AllGold:
                var (gold, total) = GoldCount(p, a.Planet);
                current = p.MissionsKnown ? gold : null;
                goal = total;
                break;
            case AchievementKind.EveryMastery:
                var mastery = data.Tables.Achievements.Where(x => x.Kind == AchievementKind.Mastery).ToArray();
                current = p.Achievements == null ? null : mastery.Count(x => p.Achievements.Contains(x.Id));
                goal = mastery.Length;
                break;
            case AchievementKind.Quest:
                current = p.QuestsDone.Contains(a.Quest) ? 1 : 0;
                break;
            default: // fortunes and mastery points: only the Achievements window shows them
                current = p.Counters.TryGetValue(a.Id, out var n) ? n : null;
                break;
        }
        // The game's own list decides. Without it, the numbers we can read do, except for the gold-star ones:
        // the tables don't say exactly which missions the game counts for those.
        var done = p.Achievements?.Contains(a.Id) ?? (a.Kind != AchievementKind.AllGold && current >= goal);
        return new AchievementStatus(a, done, done ? goal : current, goal);
    }

    // ---- Quests ----

    public string QuestName(uint id) => data.Quests.TryGetValue(id, out var q) ? q.Name : id == CosmicData.EndwalkerQuest ? "Endwalker" : $"quest {id}";

    /// <summary>The first unfinished Cosmic quests whose earlier quests are done, main ones first.</summary>
    public List<QuestInfo> OpenQuests(Progress p) =>
        data.Tables.Quests.Where(q => q.Cosmic && !p.QuestsDone.Contains(q.Id)
                && q.Previous.All(x => p.QuestsDone.Contains(x) || (!data.Quests.ContainsKey(x) && x != CosmicData.EndwalkerQuest)))
            .OrderByDescending(q => q.Main).ThenBy(q => q.Id).ToList();

    // ---- The list ----

    public List<Advice> Advise(Progress p)
    {
        var list = new List<Advice>();
        var planets = data.Tables.Planets;
        var here = p.Planet;
        string Job(uint j) => data.Jobs[j].Name;
        string On(Mission m) => here == m.Planet ? "" : $" on {planets[m.Planet].Name}";

        // Getting started.
        if (!PlanetOpen(p, 0))
        {
            if (!p.QuestsDone.Contains(CosmicData.EndwalkerQuest))
                list.Add(new Advice(AdviceKind.Unlock, "Finish the Endwalker main story", "Cosmic Exploration opens after the quest Endwalker."));
            else if (p.Classes.Values.All(c => c.Level < RankLevels[0]))
                list.Add(new Advice(AdviceKind.Unlock, "Level a crafter or gatherer to 10", "Any one Disciple of the Hand or Land at level 10 can start Cosmic Exploration."));
            else
                list.Add(QuestAdvice(data.Quests[planets[0].UnlockQuest]));
            return list;
        }
        var quests = OpenQuests(p);
        if (quests.FirstOrDefault(q => q.Main) is { } main)
            list.Add(QuestAdvice(main));

        // Things that won't wait.
        foreach (var g in data.Tables.Missions.Where(m => p.OpenCriticals.Contains(m.Id) && m.Planet == here)
                     .SelectMany(m => m.Jobs.Select(j => (Mission: m, Job: j))).Where(x => Blocked(p, x.Mission, x.Job) == null)
                     .OrderBy(x => p.Golded.Contains(x.Mission.Id)).ThenByDescending(x => x.Job == p.CurrentJob).ThenBy(x => x.Mission.Id).Take(1))
        {
            var missing = data.Tables.Missions.Count(m => p.OpenCriticals.Contains(m.Id) && !p.Golded.Contains(m.Id));
            list.Add(new Advice(AdviceKind.Now, $"Red Alert: {g.Mission.Name} as {Job(g.Job)}",
                missing > 0 ? $"{missing} of the critical missions open now are new to you. They only show up during a Red Alert." : "You've done the ones open now, but they still give research and score.", g.Job, g.Mission.Id));
        }
        if (p.RedAlertAtUtc is { } alert && alert > p.NowUtc && p.OpenCriticals.Count == 0)
            list.Add(new Advice(AdviceKind.Now, $"Red Alert in {Span(alert - p.NowUtc)}", "Critical missions open when it starts. Finish what you're doing first."));
        if (p.PilotSignupOpen)
            list.Add(new Advice(AdviceKind.Now, "Mech op: pilot sign-up is open", "Piloting counts for the Stellar Successes and gives the special fortune tickets."));
        else if (p.MechOpRunning)
            list.Add(new Advice(AdviceKind.Now, "A mech op is running", "Ground support counts for the Stellar Successes."));
        if (here != null)
            foreach (var w in Windows(p, here).Where(w => w.Opening.OpenAt(p.NowUtc)).OrderByDescending(w => w.Mission.Jobs.Contains(p.CurrentJob)).ThenBy(w => w.Opening.EndUtc).Take(2))
                list.Add(new Advice(AdviceKind.Now, $"Open now: {w.Mission.Name} as {Job(w.Mission.Jobs[0])}",
                    $"No gold star yet. The window closes in {Span(w.Opening.EndUtc - p.NowUtc)}.", w.Mission.Jobs[0], w.Mission.Id));

        // Tools.
        if (!p.Classes.Values.Any(c => c.ToolKnown))
            list.Add(new Advice(AdviceKind.Unlock, "Visit a Cosmic Exploration planet once", "The game only loads your tools, missions and score there. Cosmic Mammet remembers them afterwards."));
        foreach (var j in data.Tables.Jobs.Where(j => ReadyToUpgrade(p, j.Id)))
            list.Add(new Advice(AdviceKind.Upgrade, $"Upgrade your {j.Name} tool", $"All the research for {data.Tools[j.Id].Stages[p.Class(j.Id).Stage].Name} is in. Talk to Researchingway; research over the cap is lost until you do.", j.Id));
        if (ToolChoice(p) is { } next)
        {
            var why = next.Why;
            var c = p.Class(next.Job);
            var goal = data.Tools[next.Job].Stages[next.Estimate.TargetStage - 1].Name;
            var pick = ToolPicks(p, next.Job).FirstOrDefault();
            var opens = NextRankMission(p, next.Job);
            if (opens != null)
                list.Add(new Advice(AdviceKind.Tool, $"Open class {"DCBA"[OpenRank(p, next.Job)]} missions: {opens.Name} as {Job(next.Job)}{On(opens)}", RankHint(p, next.Job) + " They give more research and score.", next.Job, opens.Id));
            var left = next.Estimate.Runs is { } runs ? $"About {runs} gold missions ({Span(TimeSpan.FromMinutes(next.Estimate.Minutes))}) to {goal}." : $"Working towards {goal}. {RankHint(p, next.Job)}".TrimEnd();
            var bonus = Rate(p, c.Stage) is > 1 and var rate ? $"Research is at +{(rate - 1) * 100:0}% because other classes finished this tier." : "Once it's there, every other class gets +50% research in this tier.";
            if (pick != null)
                list.Add(new Advice(AdviceKind.Tool, $"{Job(next.Job)} tool: {pick.Mission.Name}{On(pick.Mission)}",
                    $"{left} {bonus} {why}".TrimEnd(), next.Job, pick.Mission.Id));
            else if (!ReadyToUpgrade(p, next.Job))
                list.Add(new Advice(AdviceKind.Tool, $"{Job(next.Job)} tool: open more missions", left, next.Job));
        }
        var noTool = data.Tables.Jobs.Where(j => p.Class(j.Id) is { ToolKnown: true, Stage: 0, Level: >= 10 }).ToArray();
        if (noTool.Length > 0)
            list.Add(new Advice(AdviceKind.Tool, $"Pick up {(noTool.Length == 1 ? $"the {noTool[0].Name} tool" : $"{noTool.Length} more cosmic tools")}", $"Ask Researchingway about cosmic tools: {string.Join(", ", noTool.Select(j => j.Abbr))}."));

        // Gold stars: the open planet closest to done.
        if (p.MissionsKnown)
        {
            var planet = planets.Where(x => PlanetOpen(p, x.Index) && p.Achievements?.Contains(GoldAchievement(x.Index)) != true)
                .Select(x => (x, Count: GoldCount(p, x.Index))).Where(x => x.Count.Gold < x.Count.Total).OrderBy(x => x.Count.Total - x.Count.Gold).FirstOrDefault();
            if (planet.x != null)
            {
                var m = data.Tables.Missions.Where(m => m.Planet == planet.x.Index && m.Rated && !p.Golded.Contains(m.Id) && Offered(p, m))
                    .SelectMany(m => m.Jobs.Take(1).Select(j => (Mission: m, Job: j))).Where(x => Blocked(p, x.Mission, x.Job) == null)
                    .OrderByDescending(x => x.Job == p.CurrentJob).ThenByDescending(x => x.Mission.Rank).ThenBy(x => x.Mission.Id).FirstOrDefault();
                var detail = $"{planet.Count.Gold} of {planet.Count.Total} on {planet.x.Name} are gold.";
                list.Add(m.Mission != null
                    ? new Advice(AdviceKind.Gold, $"Gold star: {m.Mission.Name} as {Job(m.Job)}{On(m.Mission)}", detail, m.Job, m.Mission.Id)
                    : new Advice(AdviceKind.Gold, $"Gold stars on {planet.x.Name}", detail + " The rest wait for a time, weather or Red Alert window, or for more of your classes."));
            }
        }

        // Class score: the class closest to its next score achievement.
        var score = data.Tables.Achievements.Where(a => a.Kind == AchievementKind.Score).Select(a => Status(p, a))
            .Where(s => !s.Done && s.Current != null && OpenRank(p, s.Info.Job) > 0).OrderBy(s => s.Goal - s.Current).FirstOrDefault();
        if (score != null)
        {
            var plan = ScorePlan(p, score.Info.Job, score.Goal);
            list.Add(new Advice(AdviceKind.Score, $"{Job(score.Info.Job)} class score: {score.Goal - score.Current:N0} to {score.Info.Name}",
                plan is { } x ? $"About {x.Runs:N0} runs of {x.Mission.Name}, your best measured mission for score." : "Higher mission classes give far more score. Runs are estimated once you've finished a mission with Cosmic Mammet on.", score.Info.Job));
        }

        // Tool mastery, after the final tool.
        var master = data.Tables.Achievements.Where(a => a.Kind == AchievementKind.Mastery && p.Class(a.Job).Stage >= data.FinalStage)
            .Select(a => Status(p, a)).Where(s => !s.Done).OrderByDescending(s => s.Current ?? 0).FirstOrDefault();
        if (master != null)
            list.Add(new Advice(AdviceKind.Mastery, $"{Job(master.Info.Job)} tool mastery: {(master.Current is { } have ? $"{have:N0} of " : "")}{master.Goal:N0} points",
                "Master missions on Auxesia, with the final tool. Click the achievement in the Achievements window and Cosmic Mammet picks up your points.", master.Info.Job));

        if (quests.FirstOrDefault(q => !q.Main) is { } side)
            list.Add(QuestAdvice(side));
        foreach (var c in data.Tables.Credits)
            if (p.Credits?.GetValueOrDefault(c.Item) is { } held && held >= c.Cap * FullShare && (c.Planet < 0 || PlanetOpen(p, c.Planet)))
                list.Add(new Advice(AdviceKind.Other, $"{c.Name}s nearly full: {held:N0} of {c.Cap:N0}", "Missions can't pay you more past the cap. Spend some first: see the Credits tab."));
        if (Spending(p).FirstOrDefault(x => x.Affordable) is { } buy)
            list.Add(new Advice(AdviceKind.Other, $"Spend credits: {buy.Title}", buy.Detail));
        return list;
    }

    // ---- Credits ----

    private const double FullShare = 0.9;

    private static readonly ShopKind[] Collectables = [ShopKind.Mount, ShopKind.Emote, ShopKind.Facewear, ShopKind.Orchestrion, ShopKind.FramerKit, ShopKind.Card];

    private static string KindName(ShopKind k) => k switch
    {
        ShopKind.Mount => "Mount",
        ShopKind.Emote => "Emote",
        ShopKind.Facewear => "Facewear",
        ShopKind.Orchestrion => "Orchestrion roll",
        ShopKind.FramerKit => "Framer's kit",
        ShopKind.Card => "Triple Triad card",
        _ => "Item",
    };

    public int? Balance(Progress p, uint currency) => p.Credits == null ? null : p.Credits.GetValueOrDefault(currency);

    /// <summary>
    /// What to spend credits on, in order: outfits you don't have, then collectables you haven't unlocked, then
    /// Cosmic Fortunes while a fortune achievement is left, then crafting and gathering materia with what's over.
    /// Things a quest still locks come after the open ones of their step.
    /// </summary>
    public List<SpendLine> Spending(Progress p)
    {
        var list = new List<SpendLine>();
        var cosmo = data.Tables.Credits.First(c => c.Planet < 0);
        var have = Balance(p, cosmo.Item);
        bool Open(ShopItem s) => s.Quest == 0 || p.QuestsDone.Contains(s.Quest);
        string Lock(ShopItem s) => Open(s) ? "" : $" Opens with the quest {QuestName(s.Quest)}.";
        string Price(int n) => $"{n:N0} {cosmo.Name}s";

        var gear = data.Tables.Shop.Where(s => s.Kind == ShopKind.Gear).GroupBy(s => s.Set)
            .Select(g => (Set: g.Key, All: g.ToArray(), Left: g.Where(s => !p.Owned.Contains(s.Item)).ToArray()))
            .Where(g => g.Left.Length > 0).OrderBy(g => Open(g.Left[0]) ? 0 : 1);
        foreach (var g in gear)
        {
            var cost = g.Left.Sum(s => s.Cost);
            var open = Open(g.Left[0]);
            var pieces = g.Left.Length == g.All.Length ? $"All {g.All.Length} pieces" : $"{g.Left.Length} of {g.All.Length} pieces left ({string.Join(", ", g.Left.Select(s => s.Name[(g.Set.Length + 1)..]))})";
            list.Add(new SpendLine(SpendStep.Gear, cosmo.Item, $"{g.Set} outfit", $"{pieces}: {Price(cost)}.{Lock(g.Left[0])}",
                cost, open, open && have >= g.Left.Min(s => s.Cost)));
        }

        foreach (var s in data.Tables.Shop.Where(s => Collectables.Contains(s.Kind) && !p.Owned.Contains(s.Item))
                     .OrderBy(s => Open(s) ? 0 : 1).ThenBy(s => Array.IndexOf(Collectables, s.Kind)).ThenBy(s => s.Cost))
            list.Add(new SpendLine(SpendStep.Collectable, cosmo.Item, s.Name, $"{KindName(s.Kind)}, {Price(s.Cost)}.{Lock(s)}", s.Cost, Open(s), Open(s) && have >= s.Cost));

        if (data.Tables.Achievements.Where(a => a.Kind == AchievementKind.Fortune).Select(a => Status(p, a)).FirstOrDefault(x => !x.Done) is { } fortune)
        {
            var draws = fortune.Current is { } n ? $" {fortune.Goal - n:N0} more draws for {fortune.Info.Name}." : $" Draws count towards {fortune.Info.Name}.";
            var planets = data.Tables.Credits.Where(c => c.Planet >= 0 && PlanetOpen(p, c.Planet)).OrderByDescending(c => Balance(p, c.Item) ?? 0).ToArray();
            foreach (var c in planets)
            {
                var name = data.Tables.Planets[c.Planet].Name;
                var held = Balance(p, c.Item);
                var detail = held < CosmicData.FortuneCost
                    ? $"{held:N0} {c.Name}s: not enough for a draw yet ({CosmicData.FortuneCost:N0} each). Missions on {name} pay them."
                    : held is { } h
                    ? $"{h:N0} {c.Name}s: {h / CosmicData.FortuneCost:N0} draws at Orbitingway on {name}, {CosmicData.FortuneCost:N0} each."
                    : $"Draw at Orbitingway on {name} for {CosmicData.FortuneCost:N0} {c.Name}s each.";
                list.Add(new SpendLine(SpendStep.Fortune, c.Item, $"Cosmic Fortunes on {name}", detail + draws, CosmicData.FortuneCost, true, held >= CosmicData.FortuneCost));
            }
        }

        var materia = data.Tables.Shop.Where(s => s.Kind == ShopKind.Materia).ToArray();
        if (materia.Length > 0)
        {
            var best = materia.MaxBy(s => s.Cost)!;
            var cheap = materia.MinBy(s => s.Cost)!;
            string Rank(ShopItem s) => s.Name[(s.Name.LastIndexOf(' ') + 1)..];
            var count = have is { } h ? $" You can buy {h / best.Cost:N0}." : "";
            list.Add(new SpendLine(SpendStep.Materia, cosmo.Item, $"Craftsman's or Gatherer's materia {Rank(best)}",
                $"{Price(best.Cost)} each, for crafter and gatherer gear (rank {Rank(cheap)} is {cheap.Cost:N0}).{count}", best.Cost, true, have >= best.Cost));
        }
        return list;
    }

    private uint GoldAchievement(int planet) => data.Tables.Achievements.First(a => a.Kind == AchievementKind.AllGold && a.Planet == planet).Id;

    private Advice QuestAdvice(QuestInfo q) =>
        new(q.Main ? AdviceKind.Unlock : AdviceKind.Other, $"Quest: {q.Name}", $"Level {q.Level}, starts in {q.Place}." + (q.Main ? "" : " Some side quests only appear after enough missions on that planet."));

    /// <summary>
    /// A mission that counts towards the next mission class, or null when the class is at the top, is too low in
    /// level for the next one, or has all it needs.
    /// </summary>
    public Mission? NextRankMission(Progress p, uint job)
    {
        var rank = OpenRank(p, job);
        if (rank == 0 || rank >= RankLevels.Length || p.Class(job).Level < RankLevels[rank])
            return null;
        // Once enough are finished, only a new gold star helps. A new mission rated gold counts for both.
        var needNew = RankCounts(p, job, rank).Done < data.Tables.Promotions[rank - 1].Complete;
        return data.MissionsByJob[job].Where(m => m.Rank == rank && m.Kind == MissionKind.Basic && Blocked(p, m, job) == null
                && !(needNew ? p.Completed : p.Golded).Contains(m.Id))
            .OrderByDescending(m => m.Planet == p.Planet).ThenBy(m => m.Id).FirstOrDefault();
    }

    /// <summary>What a class still needs for its next mission class.</summary>
    public string RankHint(Progress p, uint job)
    {
        var rank = OpenRank(p, job);
        if (rank == 0)
            return $"{data.Jobs[job].Name} needs level {RankLevels[0]}.";
        if (rank >= RankLevels.Length)
            return "";
        var need = data.Tables.Promotions[rank - 1];
        var (done, gold) = RankCounts(p, job, rank);
        var parts = new List<string>();
        if (p.Class(job).Level < RankLevels[rank])
            parts.Add($"level {RankLevels[rank]}");
        if (done < need.Complete)
            parts.Add($"{need.Complete - done} more different class {"DCBA"[rank - 1]} missions");
        if (gold < need.Gold)
            parts.Add($"{need.Gold - gold} more of them gold");
        return $"Class {"DCBA"[rank]} missions need {string.Join(" and ", parts)}.";
    }

    public static string Span(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : $"{Math.Max(0, (int)t.TotalSeconds)}s";
}
