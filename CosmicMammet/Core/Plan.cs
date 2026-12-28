using System.Collections.Generic;
using System.Linq;

namespace CosmicMammet.Core;

/// <summary>One class in the Classes tab.</summary>
/// <param name="Target">The stage the planner is heading for: the end of the tier it's in.</param>
/// <param name="Hint">What opens the next mission class, or "".</param>
public sealed record ClassPlan(
    JobInfo Job, ClassProgress Progress, int Rank, int Target, ToolEstimate? Estimate, IReadOnlyList<Pick> Picks, double Rate, bool Ready, string Next, string Hint);

/// <summary>Everything the windows show, worked out once from one snapshot. Safe to build off the game's thread.</summary>
public sealed record Plan(
    Progress Progress, IReadOnlyList<Advice> Advice, IReadOnlyList<ClassPlan> Classes, uint NextTool,
    IReadOnlyList<Window> Windows, IReadOnlyList<AchievementStatus> Achievements, IReadOnlyList<(int Gold, int Total)> Golds,
    IReadOnlyList<SpendLine> Spending)
{
    public static Plan Build(CosmicData data, Planner planner, Progress p) => new(
        p, planner.Advise(p), data.Tables.Jobs.Select(j => ForClass(data, planner, p, j)).ToArray(), planner.NextTool(p)?.Job ?? 0,
        planner.Windows(p), planner.Achievements(p), data.Tables.Planets.Select(x => planner.GoldCount(p, x.Index)).ToArray(),
        planner.Spending(p));

    private static ClassPlan ForClass(CosmicData data, Planner planner, Progress p, JobInfo job)
    {
        var c = p.Class(job.Id);
        var rank = planner.OpenRank(p, job.Id);
        var hint = planner.RankHint(p, job.Id);
        var target = c.Stage > 0 ? System.Math.Min(data.Tier(c.Stage).To, System.Math.Max(c.Stage, planner.StageCap(p))) : 0;
        var working = c.ToolKnown && c.Stage > 0 && c.Stage < target;
        var estimate = working ? planner.Estimate(p, job.Id, target) : null;
        var picks = working ? planner.ToolPicks(p, job.Id).Take(5).ToArray() : [];
        var ready = planner.ReadyToUpgrade(p, job.Id);
        var next = !c.ToolKnown ? "Visit a planet once to read this class"
            : c.Level < Planner.RankLevels[0] ? $"Reach level {Planner.RankLevels[0]}"
            : c.Stage == 0 ? "Get the first cosmic tool from Researchingway"
            : ready ? "Upgrade with Researchingway"
            : c.Stage >= data.FinalStage ? "Tool finished: Master missions on Auxesia for tool mastery"
            : !working ? "Open the next planet for more stages"
            : picks.Length > 0 ? $"{picks[0].Mission.Name} ({data.Tables.Planets[picks[0].Mission.Planet].Name})"
            : hint;
        return new ClassPlan(job, c, rank, target, estimate, picks, c.Stage > 0 ? planner.Rate(p, c.Stage) : 1, ready, next, hint);
    }
}
