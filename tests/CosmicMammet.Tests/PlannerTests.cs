using System;
using System.Collections.Generic;
using System.Linq;
using CosmicMammet.Core;
using Xunit;

namespace CosmicMammet.Tests;

public class PlannerTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly CosmicData Data = CosmicData.LoadEmbedded();
    private static readonly Planner Planner = new(Data);
    private static readonly uint[] AllJobs = Data.Tables.Jobs.Select(j => j.Id).ToArray();
    private const uint Crp = 8, Bsm = 9, Arm = 10, Fsh = 18;

    /// <summary>A made-up character: every class at a level and stage, on the given number of planets.</summary>
    private static Progress Character(int level = 100, int stage = 1, int planets = 4, bool missions = true, Func<ClassProgress, ClassProgress>? tweak = null)
    {
        var quests = new HashSet<uint> { CosmicData.EndwalkerQuest };
        foreach (var q in Data.Tables.Quests.Where(q => !q.Cosmic))
            quests.Add(q.Id);
        foreach (var p in Data.Tables.Planets.Take(planets))
            quests.Add(p.UnlockQuest);
        // Enough finished missions that every mission class is open.
        var done = missions ? Data.Tables.Missions.Where(m => m.Rank <= 3 && m.Planet == 0 && m.Kind == MissionKind.Basic).Select(m => m.Id).ToHashSet() : new HashSet<uint>();
        return new Progress
        {
            NowUtc = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc),
            Classes = AllJobs.Select(j => new ClassProgress { Job = j, Level = level, ToolKnown = true, Stage = stage, Research = Held(stage), Score = 0 })
                .Select(c => tweak?.Invoke(c) ?? c).ToDictionary(c => c.Job),
            QuestsDone = quests,
            MissionsKnown = true,
            Completed = done,
            Golded = done,
        };
    }

    private static int[] Held(int stage) => (int[])Data.Stage(Math.Max(1, stage)).Required.Clone();

    // ---- The data file ----

    [Fact]
    public void EveryClassHasTwentyToolStagesAndFourToolAchievements()
    {
        Assert.Equal(11, Data.Tables.Tools.Length);
        Assert.All(Data.Tables.Tools, t => Assert.Equal(20, t.Stages.Length));
        Assert.All(Data.Tables.Tools, t => Assert.Equal(new[] { 9, 14, 17, 20 },
            t.Stages.Select((s, i) => (s.Achievement, Stage: i + 1)).Where(x => x.Achievement != 0).Select(x => x.Stage)));
    }

    [Fact]
    public void ResearchCapNeverStopsTheNextStage()
    {
        for (var s = 1; s < Data.FinalStage; s++)
            for (var t = 0; t < CosmicData.ResearchTypes; t++)
                Assert.True(Data.Stage(s).Max[t] >= Data.Stage(s + 1).Required[t], $"stage {s} type {t + 1}");
    }

    [Fact]
    public void SequentialMissionsFollowOneOnTheSamePlanetAndClass()
    {
        foreach (var m in Data.Tables.Missions.Where(m => m.After != 0))
        {
            var before = Data.Missions[m.After];
            Assert.Equal(m.Planet, before.Planet);
            Assert.Equal(m.Jobs, before.Jobs);
        }
    }

    // ---- Tools ----

    public static IEnumerable<object[]> Jobs() => AllJobs.Select(j => new object[] { j });

    /// <summary>The whole model in one: from the first prototype, the always-available missions can finish every tool.</summary>
    [Theory, MemberData(nameof(Jobs))]
    public void EveryToolCanBeFinished(uint job)
    {
        var e = Planner.Estimate(Character(), job, 20);
        Assert.NotNull(e.Runs);
        Assert.InRange(e.Runs!.Value, 50, 2000);
        Assert.Equal(e.Runs, e.Missions.Values.Sum());
    }

    /// <summary>
    /// Each planet supplies its own tier. The first stage of the next tier needs no new research type,
    /// but the one after it can't be reached without the next planet.
    /// </summary>
    [Theory]
    [InlineData(1, 9)]
    [InlineData(2, 14)]
    [InlineData(3, 17)]
    [InlineData(4, 20)]
    public void PlanetsCapTheStageAndSupplyIt(int planets, int cap)
    {
        var p = Character(planets: planets);
        Assert.Equal(cap, Planner.StageCap(p));
        Assert.All(AllJobs, j => Assert.NotNull(Planner.Estimate(p, j, cap).Runs));
        if (cap < 20)
            Assert.All(AllJobs, j => Assert.Null(Planner.Estimate(p, j, cap + 2).Runs));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1.5)]
    [InlineData(2, 1.5)]
    [InlineData(3, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 2.5)]
    [InlineData(11, 2.5)]
    public void FinishedClassesSpeedUpTheRest(int finished, double rate) => Assert.Equal(rate, Planner.RateFor(finished));

    [Fact]
    public void TheSpeedUpOnlyCoversTheFinishedTier()
    {
        var p = Character(tweak: c => c.Job == Bsm ? c with { Stage = 9, Research = Held(9) } : c);
        Assert.Equal(1.5, Planner.Rate(p, 1));
        Assert.Equal(1.5, Planner.Rate(p, 8)); // towards stage 9
        Assert.Equal(1, Planner.Rate(p, 9));   // towards stage 10, the next tier
        Assert.True(Planner.Estimate(p, Crp, 9).Runs < Planner.Estimate(Character(), Crp, 9).Runs);
    }

    [Fact]
    public void UpgradeIsReadyOnlyWithEveryType()
    {
        var need = Data.Stage(5).Required;
        Progress With(int[] held) => Character(tweak: c => c.Job == Crp ? c with { Stage = 4, Research = held } : c);
        Assert.True(Planner.ReadyToUpgrade(With((int[])need.Clone()), Crp));
        var shortOne = (int[])need.Clone();
        shortOne[1]--;
        Assert.False(Planner.ReadyToUpgrade(With(shortOne), Crp));
        Assert.Contains(Planner.Advise(With(need)), a => a.Kind == AdviceKind.Upgrade && a.Job == Crp);
    }

    [Fact]
    public void AFinishedToolIsNeverReadyAndNeverPicked()
    {
        var p = Character(stage: 20);
        Assert.False(Planner.ReadyToUpgrade(p, Crp));
        Assert.Null(Planner.NextTool(p));
        Assert.Empty(Planner.ToolPicks(p, Crp));
        Assert.Equal(0, Planner.Estimate(p, Crp, 20).Runs);
    }

    [Fact]
    public void ResearchOverTheCapIsWorthNothing()
    {
        var m = Data.MissionsByJob[Crp].First(m => m.Kind == MissionKind.Basic && m.Research.All(r => r.Type == 1));
        var held = Held(1);
        held[0] = Data.Stage(1).Max[0];
        Assert.Equal(0, Planner.Useful(m, Crp, 1, held, 9, 1));
    }

    /// <summary>The closest class to its tier's end goes first, so the others get the speed-up.</summary>
    [Fact]
    public void FinishesTheClosestClassFirst()
    {
        var p = Character(tweak: c => c.Job == Fsh ? c with { Stage = 8, Research = Held(8) } : c);
        Assert.Equal(Fsh, Planner.NextTool(p)!.Value.Job);
    }

    /// <summary>Doing the tier one class after another beats raising all of them side by side.</summary>
    [Fact]
    public void OneClassAtATimeTakesFewerRuns()
    {
        var sequential = 0;
        var p = Character();
        for (var i = 0; i < AllJobs.Length; i++)
        {
            var (job, e) = Planner.NextTool(p) ?? throw new InvalidOperationException("no class left");
            if (e.TargetStage != 9)
                break;
            sequential += e.Runs!.Value;
            p = p with { Classes = p.Classes.Values.Select(c => c.Job == job ? c with { Stage = 9, Research = Held(9) } : c).ToDictionary(c => c.Job) };
        }
        var sideBySide = AllJobs.Sum(j => Planner.Estimate(Character(), j, 9).Runs!.Value);
        Assert.All(p.Classes.Values, c => Assert.Equal(9, c.Stage));
        Assert.True(sequential < sideBySide * 0.75, $"{sequential} against {sideBySide}");
    }

    private const uint Wvr = 13, Min = 16;

    /// <summary>All crafters use the same missions, so a fresh character is a tie. Ties go to the class you're on.</summary>
    [Fact]
    public void TiesGoToTheClassYoureOn()
    {
        var choice = Planner.ToolChoice(Character() with { CurrentJob = Wvr })!;
        Assert.Equal(Wvr, choice.Job);
        Assert.Contains("you're on it", choice.Why);
    }

    [Fact]
    public void TiesGoToYourHighestLevelCrafter()
    {
        var p = Character(90, tweak: c => c.Job == Wvr ? c with { Level = 100 } : c) with { CurrentJob = Min };
        var choice = Planner.ToolChoice(p)!;
        Assert.Equal(Wvr, choice.Job);
        Assert.Contains("highest level", choice.Why);
    }

    /// <summary>Gatherer tools are slower to upgrade (Console Games Wiki), so crafters go first when nothing else decides.</summary>
    [Fact]
    public void CraftersBeforeGatherers()
    {
        var p = Character(90, tweak: c => !Data.Jobs[c.Job].Crafter ? c with { Level = 100 } : c);
        Assert.True(Data.Jobs[Planner.ToolChoice(p)!.Job].Crafter);
    }

    [Fact]
    public void TheClassYouPickComesFirst()
    {
        var p = Character(tweak: c => c.Job == Fsh ? c with { Stage = 8, Research = Held(8) } : c) with { PreferredJob = Wvr };
        Assert.Equal(Wvr, Planner.ToolChoice(p)!.Job);
        // Once its tier is done, the planner picks again.
        p = p with { Classes = p.Classes.Values.Select(c => c.Job == Wvr ? c with { Stage = 9, Research = Held(9) } : c).ToDictionary(c => c.Job) };
        Assert.Equal(Fsh, Planner.ToolChoice(p)!.Job);
    }

    [Fact]
    public void TierProgressRunsFromZeroToOne()
    {
        Assert.Equal(0, Planner.TierProgress(new ClassProgress { Job = Crp, Stage = 1, Research = Held(1) }, 9));
        Assert.Equal(1, Planner.TierProgress(new ClassProgress { Job = Crp, Stage = 9, Research = Held(9) }, 9));
        Assert.Equal(0, Planner.TierProgress(new ClassProgress { Job = Crp, Stage = 9, Research = Held(9) }, 14));
        Assert.InRange(Planner.TierProgress(new ClassProgress { Job = Crp, Stage = 5, Research = Held(5) }, 9), 0.1, 0.5);
    }

    [Fact]
    public void LowestTierComesFirst()
    {
        var p = Character(tweak: c => c.Job == Arm ? c with { Stage = 2, Research = Held(2) } : c with { Stage = 13, Research = Held(13) });
        Assert.Equal(Arm, Planner.NextTool(p)!.Value.Job);
    }

    // ---- Unlocks ----

    [Fact]
    public void MissionClassesOpenByLevelAndFinishedMissions()
    {
        var b = Data.MissionsByJob[Crp].Where(m => m.Kind == MissionKind.Basic && m.Rank == 3).Take(5).Select(m => m.Id).ToArray();
        var lower = Data.MissionsByJob[Crp].Where(m => m.Kind == MissionKind.Basic && m.Rank < 3).Select(m => m.Id).ToArray();
        Progress P(int level, IEnumerable<uint> done, IEnumerable<uint> gold) =>
            Character(level, missions: false) with { Completed = done.ToHashSet(), Golded = gold.ToHashSet() };
        Assert.Equal(0, Planner.OpenRank(P(9, lower, lower), Crp));
        Assert.Equal(1, Planner.OpenRank(P(100, lower.Take(2), lower), Crp));
        Assert.Equal(1, Planner.OpenRank(P(49, lower, lower), Crp));
        Assert.Equal(3, Planner.OpenRank(P(99, lower.Concat(b), b), Crp));
        Assert.Equal(3, Planner.OpenRank(P(100, lower.Concat(b), b.Take(2)), Crp));
        Assert.Equal(4, Planner.OpenRank(P(100, lower.Concat(b), b.Take(3)), Crp));
    }

    /// <summary>Following the suggestion each time opens every mission class, in exactly as many missions as the game asks for.</summary>
    [Theory, MemberData(nameof(Jobs))]
    public void SuggestedMissionsOpenEveryMissionClass(uint job)
    {
        var p = Character(planets: 1, missions: false);
        var runs = 0;
        while (Planner.NextRankMission(p, job) is { } m)
        {
            p = p with { Completed = p.Completed.Append(m.Id).ToHashSet(), Golded = p.Golded.Append(m.Id).ToHashSet() };
            Assert.InRange(++runs, 1, 12);
        }
        Assert.Equal(4, Planner.OpenRank(p, job));
        Assert.Equal(3 + 4 + 5, runs);
        // Below the level for the next class there's nothing to suggest.
        Assert.Null(Planner.NextRankMission(Character(49, planets: 1, missions: false), job));
    }

    [Fact]
    public void ClosedPlanetsAreNeverSuggested()
    {
        var p = Character(planets: 1);
        Assert.All(Planner.Advise(p).Where(a => a.Mission != 0), a => Assert.Equal(0, Data.Missions[a.Mission].Planet));
        Assert.All(AllJobs.SelectMany(j => Planner.ToolPicks(p, j)), x => Assert.Equal(0, x.Mission.Planet));
    }

    [Fact]
    public void MissingCollectableQuestBlocksTheMission()
    {
        var m = Data.MissionsByJob[Crp].First(m => m.Quests.Length > 0 && m.Planet == 0 && m.Kind == MissionKind.Basic);
        var p = Character();
        Assert.Null(Planner.Blocked(p, m, Crp));
        Assert.NotNull(Planner.Blocked(p with { QuestsDone = p.QuestsDone.Where(q => q != m.Quests[0]).ToHashSet() }, m, Crp));
    }

    // ---- From the very start ----

    [Fact]
    public void ANewCharacterIsWalkedThroughTheUnlock()
    {
        var p = new Progress { Classes = AllJobs.ToDictionary(j => j, j => new ClassProgress { Job = j, Level = 1 }) };
        Assert.Contains("Endwalker", Planner.Advise(p).Single().Title);
        p = p with { QuestsDone = new HashSet<uint> { CosmicData.EndwalkerQuest } };
        Assert.Contains("10", Planner.Advise(p).Single().Title);
        p = p with { Classes = AllJobs.ToDictionary(j => j, j => new ClassProgress { Job = j, Level = 10 }) };
        Assert.Contains("A Cosmic Homecoming", Planner.Advise(p).Single().Title);
        p = p with { QuestsDone = new HashSet<uint> { CosmicData.EndwalkerQuest, Data.Tables.Planets[0].UnlockQuest } };
        Assert.Contains(Planner.Advise(p), a => a.Title.Contains("Passion, Thy Name Is Ardorum"));
    }

    [Fact]
    public void AFinishedCharacterHasNothingLeft()
    {
        var p = Character(stage: 20) with
        {
            QuestsDone = Data.Tables.Quests.Select(q => q.Id).Append(CosmicData.EndwalkerQuest).ToHashSet(),
            Golded = Data.Tables.Missions.Select(m => m.Id).ToHashSet(),
            Completed = Data.Tables.Missions.Select(m => m.Id).ToHashSet(),
            Achievements = Data.Tables.Achievements.Select(a => a.Id).ToHashSet(),
        };
        Assert.Empty(Planner.Advise(p));
        Assert.All(Planner.Achievements(p), s => Assert.True(s.Done));
    }

    // ---- Achievements ----

    [Fact]
    public void AchievementsFollowTheNumbersUntilTheListLoads()
    {
        var p = Character(tweak: c => c.Job == Crp ? c with { Score = 150_000, Stage = 9 } : c);
        AchievementStatus Of(string name) => Planner.Achievements(p).Single(s => s.Info.Name == name);
        Assert.True(Of("Rocket Carpentry II").Done);
        Assert.True(Of("R&D: Cosmic Saw").Done);
        Assert.False(Of("R&D: Stellar Saw").Done);
        Assert.Equal(150_000, Of("Hammering with the Stars").Current);
        Assert.True(Of("Crafting in Spaaace").Done);
        Assert.False(Of("Gathering in Spaaace").Done);
        Assert.Null(Of("Just One More Spin I").Current);
        // The game's list wins over our own numbers.
        p = p with { Achievements = new HashSet<uint>() };
        Assert.False(Of("Rocket Carpentry II").Done);
    }

    [Fact]
    public void GoldStarsAloneNeverClaimTheAchievement()
    {
        var p = Character() with { Golded = Data.Tables.Missions.Select(m => m.Id).ToHashSet() };
        var s = Planner.Achievements(p).Single(s => s.Info.Name == "One Giant Hop");
        Assert.False(s.Done);
        Assert.Equal(s.Goal, s.Current);
    }

    [Fact]
    public void EveryAchievementIsEarnable()
    {
        Assert.Equal(104, Data.Tables.Achievements.Length);
        Assert.All(Planner.Achievements(Character()), s => Assert.True(s.Goal > 0, s.Info.Name));
        Assert.All(Data.Tables.Achievements.Where(a => a.Kind == AchievementKind.Quest), a => Assert.True(Data.Quests.ContainsKey(a.Quest)));
    }

    // ---- Time and weather ----

    [Fact]
    public void TimedWindowsFollowEorzeaTime()
    {
        var m = Data.Tables.Missions.First(m => m is { Kind: MissionKind.Timed, StartHour: 4, EndHour: 6 });
        var planet = Data.Tables.Planets[m.Planet];
        var midnight = DateTimeOffset.FromUnixTimeSeconds(EorzeaClock.SecondsPerDay * 400_000L).UtcDateTime;
        var o = EorzeaClock.Next(m, planet, midnight)!.Value;
        Assert.Equal(4 * 175, (o.StartUtc - midnight).TotalSeconds);
        Assert.Equal(350, (o.EndUtc - o.StartUtc).TotalSeconds);
        Assert.False(o.OpenAt(midnight));
        // Past the window: tomorrow's.
        Assert.Equal(4 * 175 + EorzeaClock.SecondsPerDay, (EorzeaClock.Next(m, planet, o.EndUtc)!.Value.StartUtc - midnight).TotalSeconds);
    }

    [Fact]
    public void WeatherWindowsShowTheRightWeatherThroughout()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        foreach (var m in Data.Tables.Missions.Where(m => m.Kind == MissionKind.Weather))
        {
            var planet = Data.Tables.Planets[m.Planet];
            Assert.Contains(planet.Weather, w => w.Id == m.Weather);
            var o = EorzeaClock.Next(m, planet, now)!.Value;
            for (var t = o.StartUtc; t < o.EndUtc; t = t.AddSeconds(1400))
                Assert.Equal(m.Weather, EorzeaClock.Weather(planet, new DateTimeOffset(t).ToUnixTimeSeconds()));
        }
    }

    [Fact]
    public void WeatherComesUpAsOftenAsTheTableSays()
    {
        foreach (var planet in Data.Tables.Planets)
        {
            Assert.Equal(100, planet.Weather.Sum(w => w.Chance));
            var seen = Enumerable.Range(0, 20_000).GroupBy(i => EorzeaClock.Weather(planet, 1_790_000_000L / 1400 * 1400 + i * 1400L)).ToDictionary(g => g.Key, g => g.Count() / 200.0);
            Assert.All(planet.Weather, w => Assert.InRange(seen[w.Id], w.Chance - 2, w.Chance + 2));
        }
    }

    // ---- The whole plan ----

    /// <summary>Prints the plan for a few characters, and checks every class has a next step.</summary>
    [Theory]
    [InlineData("new", 10, 1, 1, false)]
    [InlineData("middle", 90, 6, 2, true)]
    [InlineData("late", 100, 16, 4, true)]
    [InlineData("tools done", 100, 20, 4, true)]
    public void EveryClassHasANextStep(string name, int level, int stage, int planets, bool missions)
    {
        var p = Character(level, stage, planets, missions) with { CurrentJob = Bsm, Planet = 0 };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var plan = Plan.Build(Data, Planner, p);
        output.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms");
        foreach (var a in plan.Advice)
            output.WriteLine($"[{a.Kind}] {a.Title} | {a.Detail}");
        foreach (var c in plan.Classes)
            output.WriteLine($"{c.Job.Abbr} {c.Progress.Stage}->{c.Target} runs {c.Estimate?.Runs} {c.Estimate?.Minutes:0} min: {c.Next} | {c.Hint}");
        Assert.All(plan.Classes, c => Assert.NotEqual("", c.Next));
        Assert.NotEmpty(plan.Advice);
    }

    // ---- Score ----

    [Fact]
    public void ScoreIsPlannedFromMeasuredMissionsOnly()
    {
        var p = Character();
        Assert.Null(Planner.ScorePlan(p, Crp, 50_000));
        var m = Data.MissionsByJob[Crp].First(m => m.Rank == 6);
        p = p with { Measured = new Dictionary<uint, Measured> { [m.Id] = new() { Runs = 1, Minutes = 4, BestScore = 1000 } } };
        var plan = Planner.ScorePlan(p, Crp, 50_000)!.Value;
        Assert.Equal((50, 200.0), (plan.Runs, plan.Minutes));
    }

    // ---- Credits ----

    private static uint Credit(int planet) => Data.Tables.Credits.Single(c => c.Planet == planet).Item;

    [Fact]
    public void TheDataFileHasTheCreditVendor()
    {
        Assert.Equal(5, Data.Tables.Credits.Length);
        Assert.Equal(30000, Data.Tables.Credits.Single(c => c.Planet < 0).Cap);
        Assert.Contains(Data.Tables.Shop, s => s.Kind == ShopKind.Gear && s.Set != "");
        Assert.Contains(Data.Tables.Shop, s => s.Kind == ShopKind.Mount);
        Assert.Contains(Data.Tables.Shop, s => s.Kind == ShopKind.Materia);
    }

    [Fact]
    public void SpendingGoesGearCollectablesFortunesMateria()
    {
        var p = Character() with { Credits = Data.Tables.Credits.ToDictionary(c => c.Item, c => c.Cap) };
        foreach (var l in Planner.Spending(p with { Credits = new Dictionary<uint, int> { [Credit(-1)] = 9000, [Credit(0)] = 2500 } }))
            output.WriteLine($"{l.Step} {(l.Affordable ? "*" : l.Open ? " " : "-")} {l.Title} | {l.Detail}");
        var steps = Planner.Spending(p).Select(l => l.Step).ToArray();
        Assert.Equal(steps.Order().ToArray(), steps);
        Assert.Equal(Enum.GetValues<SpendStep>(), steps.Distinct().ToArray());
        Assert.Equal(SpendStep.Gear, Planner.Spending(p).First(l => l.Affordable).Step);
    }

    [Fact]
    public void ThingsYouHaveDropOff()
    {
        var owned = Data.Tables.Shop.Where(s => s.Kind is ShopKind.Gear or ShopKind.Mount or ShopKind.Emote or ShopKind.Facewear or ShopKind.Orchestrion or ShopKind.FramerKit or ShopKind.Card).Select(s => s.Item).ToHashSet();
        var p = Character() with { Owned = owned, Credits = Data.Tables.Credits.ToDictionary(c => c.Item, c => 0) };
        Assert.DoesNotContain(Planner.Spending(p), l => l.Step is SpendStep.Gear or SpendStep.Collectable);
    }

    [Fact]
    public void LockedItemsWaitForTheirQuest()
    {
        var locked = Data.Tables.Shop.First(s => s.Kind == ShopKind.Mount && s.Quest != 0);
        var p = Character() with { QuestsDone = Character().QuestsDone.Where(q => q != locked.Quest).ToHashSet(), Credits = Data.Tables.Credits.ToDictionary(c => c.Item, c => c.Cap) };
        var line = Planner.Spending(p).Single(l => l.Title == locked.Name);
        Assert.False(line.Open);
        Assert.False(line.Affordable);
        Assert.Contains("Opens with the quest", line.Detail);
        var collectables = Planner.Spending(p).Where(l => l.Step == SpendStep.Collectable).ToList();
        Assert.True(collectables.FindIndex(l => !l.Open) > collectables.FindLastIndex(l => l.Open));
    }

    [Fact]
    public void FortunesCountDrawsAndStopWhenEarned()
    {
        var p = Character() with { Credits = new Dictionary<uint, int> { [Credit(0)] = 3500, [Credit(1)] = 999 }, Counters = new Dictionary<uint, int> { [3740] = 4 } };
        var lines = Planner.Spending(p).Where(l => l.Step == SpendStep.Fortune).ToList();
        Assert.Equal(4, lines.Count);
        Assert.Contains("3 draws", lines[0].Detail);
        Assert.Contains("6 more draws", lines[0].Detail);
        Assert.True(lines[0].Affordable);
        Assert.False(lines[1].Affordable);
        var done = p with { Achievements = Data.Tables.Achievements.Where(a => a.Kind == AchievementKind.Fortune).Select(a => a.Id).ToHashSet() };
        Assert.DoesNotContain(Planner.Spending(done), l => l.Step == SpendStep.Fortune);
    }

    [Fact]
    public void NearlyFullCreditsAreFlagged()
    {
        var p = Character() with { Credits = new Dictionary<uint, int> { [Credit(-1)] = 29000 } };
        Assert.Contains(Planner.Advise(p), a => a.Title.StartsWith("Cosmocredits nearly full"));
        Assert.Contains(Planner.Advise(p), a => a.Title.StartsWith("Spend credits:"));
        Assert.DoesNotContain(Planner.Advise(Character()), a => a.Title.Contains("nearly full"));
    }
}

public class CompareTests
{
    private static readonly (string, int)[] Scores = { ("CRP", 123_456), ("BSM", 7_890), ("ARM", 500) };

    [Fact]
    public void NumbersIgnoreSeparators() =>
        Assert.Equal(new[] { 5, 12, 98, 123_456 }, Compare.Numbers(new[] { "Score: 123,456", "(12/98)", "a 5, b" }).OrderBy(x => x));

    [Fact]
    public void ScoresMatchWhenTheWindowShowsThemAll() =>
        Assert.Equal(CheckResult.Match, Compare.Scores(Scores, new[] { new[] { "nothing" }, new[] { "123,456", "7,890 pts", "500" } }).Result);

    [Fact]
    public void AWrongScoreIsReported()
    {
        var line = Compare.Scores(Scores, new[] { new[] { "123,456", "7,890", "501" } });
        Assert.Equal(CheckResult.Mismatch, line.Result);
        Assert.Contains("ARM", line.Detail);
    }

    [Fact]
    public void AnUnrelatedWindowProvesNothing() =>
        Assert.Equal(CheckResult.NotSeen, Compare.Scores(Scores, new[] { new[] { "500", "Red Alert" } }).Result);

    [Fact]
    public void SetsSayWhichSideIsMissingWhat()
    {
        Assert.Equal(CheckResult.Match, Compare.Sets("x", new uint[] { 1, 2 }, new uint[] { 2, 1 }, i => $"#{i}").Result);
        var line = Compare.Sets("x", new uint[] { 1, 2 }, new uint[] { 2, 3 }, i => $"#{i}");
        Assert.Equal(CheckResult.Mismatch, line.Result);
        Assert.Contains("Only the game has: #3", line.Detail);
        Assert.Contains("Only Cosmic Mammet has: #1", line.Detail);
    }
}
