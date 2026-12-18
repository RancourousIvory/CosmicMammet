using CosmicMammet.Core;
using Lumina;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using AchievementKind = CosmicMammet.Core.AchievementKind;

/// <summary>Turns the game's Cosmic Exploration (WKS) sheets, quests and achievements into the plugin's tables.</summary>
internal static class Builder
{
    public static CosmicTables Build(GameData gd, string version)
    {
        var cats = gd.GetExcelSheet<ClassJobCategory>()!;
        var classJobs = gd.GetExcelSheet<ClassJob>()!;
        // WKSScoreList has one row per class, in tool-class order, with its score and mastery achievements.
        var scoreRows = gd.GetExcelSheet<WKSScoreList>()!.ToArray();
        var jobs = scoreRows.Select(r => classJobs.GetRow((uint)r.Unknown4))
            .Select(j => new JobInfo(j.RowId, T(j.Abbreviation), Capital(T(j.Name)), j.RowId < 16)).ToArray();
        uint JobOfTool(uint toolClass) => jobs[toolClass - 1].Id;
        uint JobOfCategory(uint cat)
        {
            var name = T(cats.GetRow(cat).Name);
            return jobs.Single(j => j.Abbr == name).Id;
        }

        var units = gd.GetExcelSheet<WKSMissionUnit>()!.Where(m => T(m.Name) != "").ToArray();
        // Every planet's missions are one block of rows that ends with its critical missions.
        var blocks = new List<(uint First, uint Last)>();
        for (var i = 0; i < units.Length; i++)
        {
            if (i == 0 || (units[i - 1].IsSpecialQuest && !units[i].IsSpecialQuest))
                blocks.Add((units[i].RowId, units[i].RowId));
            blocks[^1] = (blocks[^1].First, units[i].RowId);
        }

        var selects = gd.GetExcelSheet<WKSPlanetSelect>()!.OrderBy(p => p.RowId).ToArray();
        if (blocks.Count != selects.Length)
            throw new InvalidDataException($"{blocks.Count} mission blocks for {selects.Length} planets: the mission sheet's layout changed.");
        var unlock = gd.GetExcelSheet<WKSAchievementDailyDefine>()!.GetRow(1);
        var territories = gd.GetExcelSheet<WKSTerritoryInfo>()!.Where(t => t.TerritoryType.RowId != 0).Select(t => t.TerritoryType.Value).ToArray();
        var rates = gd.GetExcelSheet<WeatherRate>()!;
        var planets = selects.Select((p, i) =>
        {
            var terr = territories.Single(t => t.PlaceName.RowId == p.Name.RowId);
            var rate = rates.GetRow((uint)terr.WeatherRate.RowId);
            var weather = rate.Weather.Zip(rate.Rate, (w, r) => new WeatherChance(w.RowId, T(w.ValueNullable?.Name ?? default), r)).Where(w => w.Chance > 0).ToArray();
            return new PlanetInfo(i, T(p.Name.Value.Name), terr.RowId, unlock.Reward[i].RequiredQuest.RowId, blocks[i].First, blocks[i].Last, weather);
        }).ToArray();

        var lottery = gd.GetExcelSheet<WKSMissionLotteryCond>()!;
        var functions = gd.GetExcelSheet<WKSFunction>()!;
        var missions = units.Select(m =>
        {
            var planet = planets.Single(p => m.RowId >= p.FirstMission && m.RowId <= p.LastMission).Index;
            var cond = m.WKSMissionLotterySpecialCond.Value;
            var kind = m.IsSpecialQuest ? MissionKind.Critical
                : m.Unknown2 ? MissionKind.Master
                : m.LockedBehind.RowId != 0 ? MissionKind.Sequential
                : cond.WeatherRequired.RowId != 0 ? MissionKind.Weather
                : cond.EndTimeHour != 0 ? MissionKind.Timed
                : MissionKind.Basic;
            var fn = m.WKSFunction.Value;
            var quests = new[] { fn.RequiredQuests0, fn.RequiredQuests1, fn.RequiredQuests2 }
                .Select(q => q[planet].RowId).Where(q => q != 0).Distinct().ToArray();
            var gate = functions.GetRow(lottery.GetRow(m.Unknown0).Unknown0);
            var r = m.MissionReward.Value;
            var research = Enumerable.Range(0, 3).Where(i => r.ResearchReward[i] != 0 && r.Tool[i].RowId != 0)
                .Select(i => new ResearchReward(JobOfTool(r.Tool[i].RowId), r.TypeIndex[i], r.ResearchReward[i])).ToArray();
            return new Mission(m.RowId, Clean(T(m.Name)), planet,
                m.ClassJobCategory.Where(c => c.RowId != 0).Select(c => JobOfCategory(c.RowId)).ToArray(),
                m.LevelGroup, kind, m.MissionTime, (int)m.SilverStarRequirement, (int)m.GoldStarRequirement, m.LockedBehind.RowId,
                cond.StartTimeHour, cond.EndTimeHour, cond.WeatherRequired.RowId, quests, (int)gate.RequiredDevGrade[planet].RowId,
                m.PlaceName.RowId == 0 ? "" : T(m.PlaceName.Value.Name).Trim(), r.CosmoCredits, r.PlanetCredits, research);
        }).ToArray();

        var stages = gd.GetExcelSheet<WKSCosmoToolDataAmount>()!.GetRow(1).Stages
            .Select(s => new StageInfo(s.RequiredAmount.Select(x => (int)x).ToArray(), s.MaxAmount.Select(x => (int)x).ToArray())).ToArray();
        var tiers = gd.GetExcelSheet<WKSCosmoToolPassiveBuff>()!.Where(r => r.RowId != 0)
            .Select(r => new TierInfo(r.Unknown0, r.Unknown1, r.Unknown2)).ToArray();
        var promotions = gd.GetExcelSheet<WKSMissionPromotionCondition>()!.Where(r => r.RowId is >= 1 and <= 3)
            .Select(r => new Promotion(r.Unknown2, r.Unknown3)).ToArray();

        var questSheet = gd.GetExcelSheet<Quest>()!;
        static bool IsCosmic(Quest q) => T(q.JournalGenre.ValueNullable?.Name ?? default).StartsWith("Cosmic Exploration");
        // Cosmic's own quests, plus the outside ones some missions need (collectables and the fisher's line).
        var needed = missions.SelectMany(m => m.Quests).ToHashSet();
        var quests = questSheet.Where(q => IsCosmic(q) || needed.Contains(q.RowId)).Select(q => new QuestInfo(q.RowId, Clean(T(q.Name)), q.ClassJobLevel[0],
            q.PreviousQuest.Where(p => p.RowId != 0).Select(p => p.RowId).ToArray(), IsCosmic(q),
            T(q.JournalGenre.ValueNullable?.Name ?? default) == "Cosmic Exploration Main Quests", T(q.PlaceName.ValueNullable?.Name ?? default))).ToArray();

        var tools = BuildTools(gd, JobOfTool);
        var successes = gd.GetExcelSheet<WKSAchievement>()!
            .Select(a => new SuccessInfo(a.RowId, T(a.Description), (int)a.Unknown1, a.Category == 1)).ToArray();
        return new CosmicTables(version, jobs, planets, stages, tiers, promotions, tools, quests,
            BuildAchievements(gd, jobs, planets, tools, quests, scoreRows), successes, missions);
    }

    private static ToolInfo[] BuildTools(GameData gd, Func<uint, uint> jobOf)
    {
        // A stage names its achievement by the achievement's counter (its Key), not its row.
        var byKey = gd.GetExcelSheet<Achievement>()!.Where(a => a.Type == 1 && a.Key.RowId != 0).GroupBy(a => a.Key.RowId).ToDictionary(g => g.Key, g => g.First().RowId);
        return gd.GetExcelSheet<WKSCosmoToolClass>()!.Where(c => c.RowId != 0).Select(c => new ToolInfo(jobOf(c.RowId),
            c.Stages.Select(s => new ToolStage(s.Item.RowId, T(s.Item.Value.Name), s.Unknown0 == 0 ? 0 : byKey[s.Unknown0])).ToArray())).ToArray();
    }

    private static AchievementInfo[] BuildAchievements(GameData gd, JobInfo[] jobs, PlanetInfo[] planets, ToolInfo[] tools, QuestInfo[] quests, WKSScoreList[] scoreRows)
    {
        var sheet = gd.GetExcelSheet<Achievement>()!;
        var found = new Dictionary<uint, AchievementInfo>();
        void Add(uint id, AchievementKind kind, uint job = 0, ClassGroup group = ClassGroup.None, int planet = -1, int stage = 0, int goal = 0, uint quest = 0)
        {
            var a = sheet.GetRow(id);
            found.Add(id, new AchievementInfo(id, T(a.Name), T(a.Description), a.Points, T(a.Title.ValueNullable?.Masculine ?? default),
                a.Item.RowId == 0 ? "" : T(a.Item.Value.Name), kind, job, group, planet, stage, goal, quest));
        }

        foreach (var t in tools)
            for (var i = 0; i < t.Stages.Length; i++)
                if (t.Stages[i].Achievement != 0)
                    Add(t.Stages[i].Achievement, AchievementKind.Tool, t.Job, stage: i + 1);
        for (var i = 0; i < scoreRows.Length; i++)
        {
            var r = scoreRows[i];
            foreach (var id in new uint[] { r.Unknown0, r.Unknown1, r.Unknown2 })
                Add(id, AchievementKind.Score, jobs[i].Id, goal: Number(T(sheet.GetRow(id).Description)));
            Add(r.Unknown6, AchievementKind.Mastery, jobs[i].Id, goal: Number(T(sheet.GetRow(r.Unknown6).Description)));
        }
        foreach (var a in sheet.Where(a => a.Type == 6))
            if (quests.FirstOrDefault(q => q.Cosmic && q.Id == a.Key.RowId) is { } quest)
                Add(a.RowId, AchievementKind.Quest, quest: quest.Id);

        // The rest have no link from the Cosmic sheets, only their wording.
        foreach (var a in sheet.Where(a => !found.ContainsKey(a.RowId)).ToArray())
        {
            var d = T(a.Description);
            var group = d.Contains("Disciple of the Hand and Land") ? ClassGroup.Both : d.Contains("Disciple of the Hand") ? ClassGroup.Hand : ClassGroup.Land;
            if (d.Contains("complete all stellar missions"))
                Add(a.RowId, AchievementKind.AllGold, planet: planets.Single(p => d.Contains(p.Name)).Index);
            else if (d.Contains("cosmic fortunes"))
                Add(a.RowId, AchievementKind.Fortune, goal: Number(d));
            else if (d.Contains("cosmic class score"))
                Add(a.RowId, d.Contains("with any") ? AchievementKind.AnyScore : AchievementKind.EveryScore, group: group, goal: Number(d));
            else if (d.Contains("tool mastery points"))
                Add(a.RowId, AchievementKind.EveryMastery, group: group, goal: Number(d));
            else if (d.Contains("upgrade any cosmic tool"))
                Add(a.RowId, AchievementKind.AnyToolMaxed, group: ClassGroup.Both, stage: tools[0].Stages.Length);
        }
        return found.Values.OrderBy(a => a.Id).ToArray();
    }

    public static string T(ReadOnlySeString s) => s.ExtractText();

    /// <summary>Some names start with a private-use icon glyph.</summary>
    public static string Clean(string s) => new string(s.Where(c => c is < '\uE000' or > '\uF8FF').ToArray()).Trim();
    private static string Capital(string s) => s == "" ? s : char.ToUpperInvariant(s[0]) + s[1..];
    private static int Number(string s) => int.Parse(new string(s.SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == ',').Where(char.IsDigit).ToArray()));
}
