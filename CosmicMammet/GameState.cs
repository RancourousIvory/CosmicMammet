using System;
using System.Collections.Generic;
using System.Linq;
using CosmicMammet.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using GameAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;

namespace CosmicMammet;

/// <summary>What the game said about one class, for the Checks tab.</summary>
public sealed record RawClass(uint Job, int Stage, int Unlocked, int[] Current, int[] Needed, int[] Max, bool[] Available);

/// <summary>
/// Read-only view of the character's Cosmic Exploration state. Tools, scores and finished missions are only loaded on a
/// planet, achievements only after the Achievements window was opened; both are remembered per character.
/// Nothing is sent to the server.
/// </summary>
public sealed unsafe class GameState
{
    private const byte AnnounceRedAlertIncoming = 1;

    // Where a bought item can be. Saddlebags only count once they were opened this session.
    private static readonly InventoryType[] Containers =
    [
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.Currency, InventoryType.EquippedItems,
        InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets,
        InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    ];
    private const uint HighQualityOffset = 1_000_000;

    private readonly CosmicData data;
    private readonly Configuration config;
    private readonly uint[] questIds;
    private readonly Dictionary<uint, AchievementInfo> achievementInfo;
    private readonly HashSet<uint> creditIds;
    private readonly HashSet<uint> shopIds;
    private readonly Dictionary<uint, int> credits = new();
    private bool creditsRead;
    private CharacterMemory memory = new();
    private readonly HashSet<uint> questsDone = new();
    private readonly Dictionary<uint, int> levels = new();
    private readonly HashSet<uint> criticals = new();
    private bool achievementListWasLoaded;

    // The mission being run, to measure how long it takes and what it pays.
    private (uint Mission, uint Job, DateTime Start, int Score) running;
    private (uint Mission, uint Job, double Minutes, int Score, DateTime Ended) finished;

    public bool Valid { get; private set; }
    public ulong ContentId { get; private set; }
    public CharacterMemory Memory => memory;
    public int? Planet { get; private set; }
    public int? DevGrade { get; private set; }

    /// <summary>The planet's own data is loaded and was read this session.</summary>
    public bool Live { get; private set; }
    public bool Dirty { get; private set; }

    // Raw reads, for the Checks tab and diagnostics.
    public List<RawClass> Raw { get; } = new();
    public int[] RawRates { get; private set; } = [];
    public int RawLatestPlanet { get; private set; } = -1;
    public string RawEvents { get; private set; } = "";
    public Dictionary<uint, (int Current, int Max)> SeenCounters { get; } = new();

    private DateTime? redAlertAt;
    private bool pilotSignup;
    private bool mechOp;

    public GameState(CosmicData data, Configuration config)
    {
        this.data = data;
        this.config = config;
        achievementInfo = data.Tables.Achievements.ToDictionary(a => a.Id);
        creditIds = data.Tables.Credits.Select(c => c.Item).ToHashSet();
        shopIds = data.Tables.Shop.Where(s => s.Kind is not (ShopKind.Materia or ShopKind.Other)).Select(s => s.Item).ToHashSet();
        questIds = data.Tables.Quests.SelectMany(q => q.Previous.Append(q.Id)).Concat(data.Tables.Planets.Select(p => p.UnlockQuest))
            .Concat(data.Tables.Missions.SelectMany(m => m.Quests)).Concat(data.Tables.Shop.Select(s => s.Quest)).Append(CosmicData.EndwalkerQuest).Where(q => q != 0).Distinct().ToArray();
    }

    public bool OnPlanet => Planet != null;

    /// <summary>Forgets the character on logout, so the next one never sees (or inherits) their data.</summary>
    public void Clear()
    {
        Save();
        Valid = Live = Dirty = false;
        ContentId = 0;
        Planet = DevGrade = null;
        memory = new CharacterMemory();
        questsDone.Clear();
        levels.Clear();
        achievementListWasLoaded = false;
        credits.Clear();
        creditsRead = false;
        running = default;
        finished = default;
        ClearPlanet();
        Raw.Clear();
        RawRates = [];
        RawLatestPlanet = -1;
        SeenCounters.Clear();
    }

    private void ClearPlanet()
    {
        criticals.Clear();
        redAlertAt = null;
        pilotSignup = mechOp = false;
        RawEvents = "";
    }

    public void Save()
    {
        if (!Dirty || ContentId == 0)
            return;
        Dirty = false;
        config.Characters[ContentId] = memory;
        config.Save();
    }

    /// <summary>Reads everything that can be read right now. False while the character isn't loaded.</summary>
    public bool Read(DateTime now)
    {
        if (!Plugin.PlayerState.IsLoaded || Plugin.PlayerState.ContentId == 0)
            return false;
        if (Plugin.PlayerState.ContentId != ContentId)
        {
            Clear();
            ContentId = Plugin.PlayerState.ContentId;
            memory = config.Characters.GetValueOrDefault(ContentId) ?? new CharacterMemory();
        }
        Planet = data.PlanetByTerritory(Plugin.ClientState.TerritoryType)?.Index;

        var jobs = Plugin.DataManager.GetExcelSheet<ClassJob>();
        foreach (var j in data.Tables.Jobs)
            levels[j.Id] = Plugin.PlayerState.GetClassJobLevel(jobs.GetRow(j.Id));
        questsDone.Clear();
        foreach (var q in questIds)
            if (QuestManager.IsQuestComplete((ushort)(q & 0xFFFF)))
                questsDone.Add(q);

        ReadPlanet(now);
        ReadAchievements();
        ReadBelongings();
        Valid = true;
        return true;
    }

    /// <summary>Credit balances, and which vendor items the character already has.</summary>
    private void ReadBelongings()
    {
        var inv = InventoryManager.Instance();
        if (inv == null)
            return;
        var seen = new HashSet<uint>();
        var held = new Dictionary<uint, int>();
        var currencyLoaded = false;
        foreach (var t in Containers)
        {
            var c = inv->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded)
                continue;
            currencyLoaded |= t == InventoryType.Currency;
            for (var i = 0; i < c->Size; i++)
            {
                var slot = c->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0)
                    continue;
                var id = slot->ItemId % HighQualityOffset;
                if (creditIds.Contains(id))
                    held[id] = held.GetValueOrDefault(id) + (int)slot->Quantity;
                else if (shopIds.Contains(id))
                    seen.Add(id);
            }
        }
        var mirage = MirageManager.Instance();
        if (mirage != null && mirage->PrismBoxLoaded)
            foreach (var id in mirage->PrismBoxItemIds)
                if (shopIds.Contains(id % HighQualityOffset))
                    seen.Add(id % HighQualityOffset);
        var items = Plugin.DataManager.GetExcelSheet<Item>();
        foreach (var id in shopIds)
            if (items.TryGetRow(id, out var row) && Plugin.UnlockState.IsItemUnlockable(row) && Plugin.UnlockState.IsItemUnlocked(row))
                seen.Add(id);
        if (!seen.IsSubsetOf(memory.Owned))
        {
            memory.Owned.UnionWith(seen);
            Dirty = true;
        }
        if (!currencyLoaded)
            return;
        creditsRead = true;
        credits.Clear();
        foreach (var id in creditIds)
            credits[id] = held.GetValueOrDefault(id);
    }

    private void ReadPlanet(DateTime now)
    {
        if (Live && Planet == null)
            Dirty = true; // left the planet: keep when it was last seen
        Live = false;
        DevGrade = null;
        ClearPlanet();
        var wks = WKSManager.Instance();
        if (Planet == null || wks == null || !wks->IsLoaded)
        {
            running = default;
            return;
        }
        DevGrade = wks->State.DevGrade;
        RawLatestPlanet = wks->State.LatestPlanetIndex;
        ReadEvents(wks);

        var research = wks->ResearchModule;
        if (research == null || !research->IsLoaded)
            return;
        Live = true;

        var before = Signature();
        Raw.Clear();
        RawRates = research->RatePercentages.ToArray().Select(x => (int)x).ToArray();
        foreach (var j in data.Tables.Jobs)
        {
            var index = (int)j.Id - 8;
            var tool = (byte)(index + 1);
            int[] Types(Func<byte, int> f) => Enumerable.Range(1, CosmicData.ResearchTypes).Select(t => f((byte)t)).ToArray();
            var raw = new RawClass(j.Id, research->CurrentStages[index], research->UnlockedStages[index],
                Types(t => WKSManager.Instance()->ResearchModule->GetCurrentAnalysis(tool, t)),
                Types(t => WKSManager.Instance()->ResearchModule->GetNeededAnalysis(tool, t)),
                Types(t => WKSManager.Instance()->ResearchModule->GetMaxAnalysis(tool, t)),
                Types(t => WKSManager.Instance()->ResearchModule->IsTypeAvailable(tool, t) ? 1 : 0).Select(x => x != 0).ToArray());
            Raw.Add(raw);
            if (raw.Stage > data.FinalStage)
                continue; // a newer game version than the data file: keep what's remembered
            if (!memory.Classes.TryGetValue(j.Id, out var c))
                memory.Classes[j.Id] = c = new ClassMemory();
            // None of these ever go down, so a half-loaded read can't lose progress.
            if (raw.Stage >= c.Stage)
                c.Stage = raw.Stage;
            for (var t = 0; t < c.Research.Length; t++)
                c.Research[t] = Math.Max(c.Research[t], raw.Current[t]);
            c.Score = Math.Max(c.Score, wks->State.Scores[index]);
        }
        foreach (var m in data.Tables.Missions)
        {
            if (wks->IsMissionCompleted(m.Id))
                memory.Completed.Add(m.Id);
            if (wks->IsMissionGolded(m.Id))
                memory.Golded.Add(m.Id);
        }
        Measure(wks, now);
        Dirty |= memory.SeenUtc == null || before != Signature();
        memory.SeenUtc = now;
    }

    private void ReadEvents(WKSManager* wks)
    {
        foreach (ref var job in wks->State.JobStates)
            foreach (ref var m in job.CriticalMissions.AsSpan())
                if (data.Missions.TryGetValue(m.MissionUnitId, out var mission) && mission.Kind == MissionKind.Critical)
                    criticals.Add(mission.Id);
        var announce = AgentWKSAnnounce.Instance();
        if (announce != null && announce->Data != null)
        {
            var d = announce->Data;
            RawEvents = $"announce state {d->State}, ends {d->EndTime}; ";
            if (d->State == AnnounceRedAlertIncoming && d->EndTime > 0)
                redAlertAt = DateTimeOffset.FromUnixTimeSeconds(d->EndTime).UtcDateTime;
        }
        var mech = wks->MechaEventModule;
        if (mech != null && mech->CurrentEvent != null)
        {
            var e = mech->CurrentEvent;
            pilotSignup = e->Flags.HasFlag(WKSMechaEventFlag.PilotRegistrationOpen);
            mechOp = e->Flags.HasFlag(WKSMechaEventFlag.IsEventActive);
            RawEvents += $"mech op {e->WKSMechaEventDataRowId} flags {(uint)e->Flags}; ";
        }
        RawEvents += $"critical missions {string.Join(",", criticals.Order())}";
    }

    /// <summary>Times each mission from accepting it to its score arriving. A mission that paid nothing (abandoned) isn't counted.</summary>
    private void Measure(WKSManager* wks, DateTime now)
    {
        uint current = wks->State.CurrentMission.MissionUnitRowId;
        var job = Plugin.PlayerState.ClassJob.RowId;
        int Score(uint j) => memory.Classes.TryGetValue(j, out var c) ? c.Score : 0;

        if (finished.Mission != 0)
        {
            var gain = Score(finished.Job) - finished.Score;
            if (gain > 0)
            {
                if (!memory.Measured.TryGetValue(finished.Mission, out var m))
                    memory.Measured[finished.Mission] = m = new Measured();
                // A running average that slowly forgets, so better gear shows up.
                var weight = Math.Min(m.Runs, 9);
                m.Minutes = (m.Minutes * weight + finished.Minutes) / (weight + 1);
                m.Runs++;
                m.BestScore = Math.Max(m.BestScore, gain);
                Dirty = true;
                // A score that arrives late belongs to the mission before, not to the one already running.
                if (running.Job == finished.Job)
                    running.Score = Score(finished.Job);
                finished = default;
            }
            else if (now - finished.Ended > TimeSpan.FromSeconds(15))
                finished = default;
        }
        if (current == running.Mission)
            return;
        if (running.Mission != 0 && data.Missions.ContainsKey(running.Mission))
        {
            finished = (running.Mission, running.Job, (now - running.Start).TotalMinutes, running.Score, now);
            // The score may have arrived in this very read.
            if (Score(running.Job) > running.Score)
            {
                running = default;
                Measure(wks, now);
                return;
            }
        }
        running = current != 0 && data.Jobs.ContainsKey(job) ? (current, job, now, Score(job)) : default;
    }

    private string Signature() =>
        $"{memory.Completed.Count}/{memory.Golded.Count}/{string.Join(";", memory.Classes.OrderBy(c => c.Key).Select(c => $"{c.Value.Stage},{c.Value.Score},{string.Join(",", c.Value.Research)}"))}";

    private void ReadAchievements()
    {
        var loaded = Plugin.UnlockState.IsAchievementListLoaded;
        achievementListWasLoaded = loaded;
        if (!loaded)
            return;
        var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Achievement>();
        var done = data.Tables.Achievements.Where(a => sheet.TryGetRow(a.Id, out var row) && Plugin.UnlockState.IsAchievementComplete(row)).Select(a => a.Id).ToHashSet();
        if (memory.Achievements != null && memory.Achievements.SetEquals(done))
            return;
        memory.Achievements = done;
        Dirty = true;
    }

    /// <summary>
    /// Picks up the counter of the achievement you clicked in the Achievements window, and notices the list loading.
    /// A few field reads, so it can run every frame. True when something is new.
    /// </summary>
    public bool WatchAchievements()
    {
        var changed = Plugin.UnlockState.IsAchievementListLoaded && !achievementListWasLoaded;
        var a = GameAchievement.Instance();
        if (a == null || a->ProgressRequestState != GameAchievement.AchievementState.Loaded || !achievementInfo.ContainsKey(a->ProgressAchievementId))
            return changed;
        var id = a->ProgressAchievementId;
        var seen = ((int)a->ProgressCurrent, (int)a->ProgressMax);
        if (SeenCounters.TryGetValue(id, out var old) && old == seen)
            return changed;
        SeenCounters[id] = seen;
        if (memory.Counters.GetValueOrDefault(id, -1) != seen.Item1)
        {
            memory.Counters[id] = seen.Item1;
            Dirty = true;
        }
        return true;
    }

    /// <summary>A copy of everything, so the plan can be worked out while the game goes on.</summary>
    public Progress Snapshot(DateTime now) => new()
    {
        NowUtc = now,
        CurrentJob = Plugin.PlayerState.ClassJob.RowId,
        PreferredJob = config.PreferredJob,
        Planet = Planet,
        DevGrade = DevGrade,
        Classes = data.Tables.Jobs.ToDictionary(j => j.Id, j => memory.Classes.TryGetValue(j.Id, out var c)
            ? new ClassProgress { Job = j.Id, Level = levels.GetValueOrDefault(j.Id), ToolKnown = true, Stage = c.Stage, Research = (int[])c.Research.Clone(), Score = c.Score }
            : new ClassProgress { Job = j.Id, Level = levels.GetValueOrDefault(j.Id) }),
        MissionsKnown = memory.SeenUtc != null,
        Completed = memory.Completed.ToHashSet(),
        Golded = memory.Golded.ToHashSet(),
        QuestsDone = questsDone.ToHashSet(),
        Achievements = memory.Achievements?.ToHashSet(),
        Counters = new Dictionary<uint, int>(memory.Counters),
        OpenCriticals = criticals.ToHashSet(),
        RedAlertAtUtc = redAlertAt,
        PilotSignupOpen = pilotSignup,
        MechOpRunning = mechOp,
        Credits = creditsRead ? new Dictionary<uint, int>(credits) : null,
        Owned = memory.Owned.ToHashSet(),
        Measured = memory.Measured.ToDictionary(x => x.Key, x => new Measured { Runs = x.Value.Runs, Minutes = x.Value.Minutes, BestScore = x.Value.BestScore }),
    };
}
