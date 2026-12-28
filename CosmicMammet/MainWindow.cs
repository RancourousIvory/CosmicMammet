using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CosmicMammet.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace CosmicMammet;

/// <summary>/cosmic window: what to do next, every class, every mission, upcoming windows, achievements, settings and checks.</summary>
public sealed class MainWindow : ThemedWindow
{
    private const ImGuiTableFlags TableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;

    private readonly Plugin plugin;
    private bool openSettings;

    // Missions tab filters. Null means all.
    private uint? missionJob;
    private int? missionPlanet;
    private bool missingGold = true;
    private string search = "";
    private bool windowsHereOnly;

    private List<Mission> filtered = new();
    private (uint?, int?, bool, string, Plan?) filterKey;

    public MainWindow(Plugin plugin) : base("Cosmic Mammet###CosmicMammetMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 320), MaximumSize = new Vector2(1800, 1600) };
        Size = new Vector2(760, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnOpen() => plugin.RequestRead();

    public void OpenSettings()
    {
        IsOpen = true;
        openSettings = true;
    }

    public override void Draw()
    {
        var plan = Plugin.ClientState.IsLoggedIn ? plugin.Plan : null;
        if (plan == null)
            ImGui.TextColored(MammetTheme.Muted, Plugin.ClientState.IsLoggedIn ? "Reading your progress..." : "Log in to a character to see your Cosmic Exploration progress.");
        else if (plugin.State.Memory.SeenUtc is { } seen && !plugin.State.Live)
            ImGui.TextColored(MammetTheme.Muted, $"Tools, scores and missions as of {seen.ToLocalTime():g}. They update while you're on a planet.");
        if (!ImGui.BeginTabBar("tabs"))
            return;
        if (plan != null)
        {
            Tab("Next", () => DrawNext(plan));
            Tab("Classes", () => DrawClasses(plan));
            Tab("Missions", () => DrawMissions(plan));
            Tab("Windows", () => DrawWindows(plan));
            Tab("Achievements", () => DrawAchievements(plan));
            Tab("Credits", () => DrawCredits(plan));
        }
        var flags = openSettings ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        openSettings = false;
        if (ImGui.BeginTabItem("Settings", flags))
        {
            DrawSettings();
            ImGui.EndTabItem();
        }
        if (plan != null)
            Tab("Checks", DrawChecks);
        ImGui.EndTabBar();
    }

    private static void Tab(string name, Action draw)
    {
        if (!ImGui.BeginTabItem(name))
            return;
        if (ImGui.BeginChild($"##{name}", Vector2.Zero))
            draw();
        ImGui.EndChild();
        ImGui.EndTabItem();
    }

    private CosmicData Data => plugin.Data;
    private string PlanetName(int i) => Data.Tables.Planets[i].Name;
    private string JobList(Mission m) => string.Join("/", m.Jobs.Select(j => Data.Jobs[j].Abbr));

    private void DrawNext(Plan plan)
    {
        var tools = plan.Classes.Count(c => c.Progress.Stage >= Data.FinalStage);
        Bar($"Tools finished {tools}/{plan.Classes.Count}", tools, plan.Classes.Count);
        var gold = plan.Golds.Sum(g => g.Gold);
        Bar($"Gold stars {gold:N0}/{plan.Golds.Sum(g => g.Total):N0}", gold, plan.Golds.Sum(g => g.Total));
        var earned = plan.Achievements.Count(a => a.Done);
        Bar($"Achievements {earned}/{plan.Achievements.Count}", earned, plan.Achievements.Count);
        if (plan.Progress.Achievements == null)
            Ui.Wrapped(MammetTheme.Muted, "Open the game's Achievements window once for the exact list. Until then this counts what your tools, scores and quests show.");
        ImGui.Spacing();
        if (plan.Advice.Count == 0)
            ImGui.TextColored(MammetTheme.Good, "Every tool is finished and every achievement is earned.");
        foreach (var a in plan.Advice)
        {
            Ui.Wrapped(Widget.ColorOf(a.Kind), a.Title);
            if (a.Detail == "")
                continue;
            ImGui.Indent();
            Ui.Wrapped(MammetTheme.Muted, a.Detail);
            ImGui.Unindent();
            ImGui.Spacing();
        }
    }

    private static void Bar(string label, int done, int total) => MammetTheme.Progress(total == 0 ? 0 : (float)done / total, new Vector2(-1, 0), label);

    private void DrawClasses(Plan plan)
    {
        ImGui.TextWrapped("Finish one class's tier before starting the next: the first finished class speeds that tier up by 50% for the rest, the third by 100% and the fifth by 150%.");
        if (!ImGui.BeginTable("classes", 6, TableFlags))
            return;
        ImGui.TableSetupColumn("Class", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableSetupColumn("Tool", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("To the tier's end", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Missions", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableSetupColumn("Score", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("Best next step", ImGuiTableColumnFlags.WidthStretch, 2.4f);
        ImGui.TableHeadersRow();
        foreach (var c in plan.Classes)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(c.Job.Id == plan.NextTool ? MammetTheme.Accent : MammetTheme.Text, $"{c.Job.Abbr} {c.Progress.Level}");
            Ui.Tooltip(c.Job.Id == plan.NextTool ? $"{c.Job.Name}: work on this one now" : c.Job.Name);
            ImGui.TableNextColumn();
            if (c.Progress.ToolKnown)
                Bar($"{c.Progress.Stage}/{Data.FinalStage}", c.Progress.Stage, Data.FinalStage);
            else
                ImGui.TextColored(MammetTheme.Muted, "not read yet");
            if (c.Progress.Stage > 0)
                Ui.Tooltip(ResearchText(c));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(c.Estimate is { Runs: { } runs } ? $"~{runs} runs, {Planner.Span(TimeSpan.FromMinutes(c.Estimate.Minutes))}" : c.Progress.Stage >= Data.FinalStage ? "finished" : "-");
            if (c.Estimate is { Runs: not null })
                Ui.Tooltip($"To stage {c.Target} with gold ratings, at +{(c.Rate - 1) * 100:0}% research.\n" + string.Join("\n", c.Estimate.Missions.OrderByDescending(x => x.Value).Take(8).Select(x => $"{x.Value}x {Data.Missions[x.Key].Name}")));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(c.Rank == 0 ? "-" : $"Class {"DCBA"[c.Rank - 1]}");
            Ui.Tooltip(c.Hint);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(c.Progress.Score?.ToString("N0") ?? "?");
            ImGui.TableNextColumn();
            Ui.Wrapped(c.Ready ? MammetTheme.Good : c.Progress.Stage >= Data.FinalStage ? MammetTheme.Muted : MammetTheme.Text, c.Next);
            if (c.Picks.Count > 0)
                Ui.Tooltip("Best for this tool now:\n" + string.Join("\n", c.Picks.Select(x => $"{x.Mission.RankName}  {x.Mission.Name} ({PlanetName(x.Mission.Planet)}){(x.NewGold ? ", new gold star" : "")}")));
        }
        ImGui.EndTable();
    }

    private string ResearchText(ClassPlan c)
    {
        var tool = Data.Tools[c.Job.Id].Stages[c.Progress.Stage - 1].Name;
        if (c.Progress.Stage >= Data.FinalStage)
            return tool;
        var need = Data.Stage(c.Progress.Stage + 1).Required;
        var max = Data.Stage(c.Progress.Stage).Max;
        return tool + "\nResearch held / needed for the next stage (cap)\n" + string.Join("\n", Enumerable.Range(0, need.Length).Where(i => need[i] > 0 || max[i] > 0)
            .Select(i => $"{CosmicData.Numerals[i]}: {c.Progress.Research[i]:N0} / {need[i]:N0} ({max[i]:N0})"));
    }

    private void DrawMissions(Plan plan)
    {
        var p = plan.Progress;
        ImGui.SetNextItemWidth(130);
        if (ImGui.BeginCombo("##class", missionJob is { } mj ? Data.Jobs[mj].Name : "All classes"))
        {
            if (ImGui.Selectable("All classes", missionJob == null))
                missionJob = null;
            foreach (var j in Data.Tables.Jobs)
                if (ImGui.Selectable(j.Name, missionJob == j.Id))
                    missionJob = j.Id;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(130);
        if (ImGui.BeginCombo("##planet", missionPlanet is { } mp ? PlanetName(mp) : "All planets"))
        {
            if (ImGui.Selectable("All planets", missionPlanet == null))
                missionPlanet = null;
            foreach (var x in Data.Tables.Planets)
                if (ImGui.Selectable($"{x.Name}  {plan.Golds[x.Index].Gold}/{plan.Golds[x.Index].Total}", missionPlanet == x.Index))
                    missionPlanet = x.Index;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.Checkbox("No gold star yet", ref missingGold);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##search", "Search", ref search, 60);

        var key = (missionJob, missionPlanet, missingGold, search, plan);
        if (filterKey != key)
        {
            filterKey = key;
            filtered = Data.Tables.Missions.Where(m => (missionJob == null || m.Jobs.Contains(missionJob.Value)) && (missionPlanet == null || m.Planet == missionPlanet)
                && (!missingGold || (m.Rated && !p.Golded.Contains(m.Id))) && m.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        ImGui.TextColored(MammetTheme.Muted, $"{filtered.Count:N0} missions");
        if (!ImGui.BeginTable("missions", 6, TableFlags | ImGuiTableFlags.ScrollY))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 40);
        ImGui.TableSetupColumn("Class", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableSetupColumn("Mission", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("For", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("Research", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableHeadersRow();
        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(filtered.Count);
        while (clipper.Step())
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                MissionRow(p, filtered[i]);
        clipper.Destroy();
        ImGui.EndTable();
    }

    private void MissionRow(Progress p, Mission m)
    {
        var gold = p.Golded.Contains(m.Id);
        var done = p.Completed.Contains(m.Id);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextColored(gold ? MammetTheme.Accent : done ? MammetTheme.Good : MammetTheme.Muted, gold ? "gold" : done ? "done" : "-");
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(m.RankName);
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(m.Name);
        Ui.Tooltip($"{PlanetName(m.Planet)}{(m.Place != "" ? $", {m.Place}" : "")}\n"
            + (m.Gold > 0 ? $"Silver at {m.Silver:N0}, gold at {m.Gold:N0}\n" : "")
            + (m.TimeLimit > 0 ? $"Time limit {Planner.Span(TimeSpan.FromSeconds(m.TimeLimit))}\n" : "")
            + (p.Measured.TryGetValue(m.Id, out var x) ? $"Your runs: {x.Runs}, about {x.Minutes:0.0} minutes, best class score {x.BestScore:N0}" : "Not measured yet"));
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(JobList(m));
        ImGui.TableNextColumn();
        var job = missionJob ?? m.Jobs[0];
        ImGui.TextUnformatted(string.Join(" ", m.Research.Where(r => r.Job == job).Select(r => $"{CosmicData.Numerals[r.Type - 1]} {r.Amount * Planner.GoldMultiplier}")));
        Ui.Tooltip("Research for a gold rating, before the tier bonus.");
        ImGui.TableNextColumn();
        var blocked = plugin.Planner.Blocked(p, m, job);
        ImGui.TextColored(blocked == null ? MammetTheme.Text : MammetTheme.Muted, blocked ?? When(p, m));
    }

    private string When(Progress p, Mission m) => m.Kind switch
    {
        MissionKind.Critical => p.OpenCriticals.Contains(m.Id) ? "open now" : "during a Red Alert",
        MissionKind.Sequential => m.After != 0 ? $"after {Data.Missions[m.After].Name}" : "after another mission",
        MissionKind.Timed or MissionKind.Weather => EorzeaClock.Next(m, Data.Tables.Planets[m.Planet], DateTime.UtcNow) is { } o ? OpeningText(o) : "not in the next two days",
        _ => "always",
    };

    private static string OpeningText(Opening o)
    {
        var now = DateTime.UtcNow;
        return o.OpenAt(now) ? $"open, {Planner.Span(o.EndUtc - now)} left" : $"in {Planner.Span(o.StartUtc - now)}";
    }

    private void DrawWindows(Plan plan)
    {
        ImGui.TextWrapped("Time and weather missions you have no gold star for, soonest first. The game still picks which missions it offers, so one can be missing from your list during its window.");
        ImGui.Checkbox("Only the planet I'm on", ref windowsHereOnly);
        var now = DateTime.UtcNow;
        var list = plan.Windows.Where(w => w.Opening.EndUtc > now && (!windowsHereOnly || w.Mission.Planet == plan.Progress.Planet)).Take(60).ToList();
        if (list.Count == 0)
        {
            ImGui.TextColored(MammetTheme.Muted, "None left for the classes and planets you have open.");
            return;
        }
        if (!ImGui.BeginTable("windows", 5, TableFlags))
            return;
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, 130);
        ImGui.TableSetupColumn("For", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("Mission", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Planet", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Needs", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableHeadersRow();
        foreach (var w in list)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(w.Opening.OpenAt(now) ? MammetTheme.Good : MammetTheme.Text, OpeningText(w.Opening));
            Ui.Tooltip($"{w.Opening.StartUtc.ToLocalTime():t} to {w.Opening.EndUtc.ToLocalTime():t}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(JobList(w.Mission));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{w.Mission.Name} ({w.Mission.RankName})");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(PlanetName(w.Mission.Planet));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(w.Mission.Kind == MissionKind.Timed ? $"{w.Mission.StartHour:00}:00-{w.Mission.EndHour:00}:00 ET"
                : Data.Tables.Planets[w.Mission.Planet].Weather.FirstOrDefault(x => x.Id == w.Mission.Weather)?.Name ?? "weather");
        }
        ImGui.EndTable();
    }

    private static readonly (SpendStep Step, string Name, string Empty)[] SpendSteps =
    {
        (SpendStep.Gear, "1. Outfits", "You have every outfit piece the Cosmocredit vendor sells."),
        (SpendStep.Collectable, "2. Collectables", "You have every mount, emote, facewear, orchestrion roll, framer's kit and card the vendor sells."),
        (SpendStep.Fortune, "3. Fortune achievements", "Every Cosmic Fortunes achievement is earned: planet credits are free to spend on anything."),
        (SpendStep.Materia, "4. Materia", ""),
    };

    private void DrawCredits(Plan plan)
    {
        var p = plan.Progress;
        if (p.Credits == null)
            Ui.Wrapped(MammetTheme.Muted, "Your credits show once the game has loaded your currencies.");
        else if (ImGui.BeginTable("credits", 2, TableFlags))
        {
            ImGui.TableSetupColumn("Currency", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("Held", ImGuiTableColumnFlags.WidthStretch, 1.5f);
            foreach (var c in Data.Tables.Credits)
            {
                var held = p.Credits.GetValueOrDefault(c.Item);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(c.Name);
                ImGui.TableNextColumn();
                Bar($"{held:N0}/{c.Cap:N0}", held, c.Cap);
            }
            ImGui.EndTable();
        }
        Ui.Wrapped(MammetTheme.Muted, "Spend in this order: outfits, then collectables, then Cosmic Fortunes for their achievements, then materia. Green means you can afford it now.");
        Ui.Wrapped(MammetTheme.Muted, "Things you have drop off the list once they're unlocked, or in your bags, armoury chest, saddlebags or glamour dresser (open the dresser or saddlebags once).");
        foreach (var (step, name, empty) in SpendSteps)
        {
            var lines = plan.Spending.Where(l => l.Step == step).ToList();
            if (!ImGui.CollapsingHeader($"{name}###{step}", ImGuiTreeNodeFlags.DefaultOpen))
                continue;
            if (lines.Count == 0 && empty != "")
                ImGui.TextColored(MammetTheme.Good, empty);
            foreach (var l in lines)
            {
                Ui.Wrapped(l.Affordable ? MammetTheme.Good : l.Open ? MammetTheme.Text : MammetTheme.Muted, l.Title);
                ImGui.Indent();
                Ui.Wrapped(MammetTheme.Muted, l.Detail);
                ImGui.Unindent();
            }
        }
    }

    private static readonly (string Name, AchievementKind[] Kinds)[] Groups =
    {
        ("Cosmic tools", [AchievementKind.Tool, AchievementKind.AnyToolMaxed]),
        ("Class score", [AchievementKind.Score, AchievementKind.AnyScore, AchievementKind.EveryScore]),
        ("Gold stars", [AchievementKind.AllGold]),
        ("Tool mastery", [AchievementKind.Mastery, AchievementKind.EveryMastery]),
        ("Story and fortunes", [AchievementKind.Quest, AchievementKind.Fortune]),
    };

    private void DrawAchievements(Plan plan)
    {
        if (ImGui.Checkbox("Hide earned", ref plugin.Config.HideEarned))
            plugin.Config.Save();
        foreach (var (name, kinds) in Groups)
        {
            var all = plan.Achievements.Where(a => kinds.Contains(a.Info.Kind)).ToList();
            if (!ImGui.CollapsingHeader($"{name}: {all.Count(a => a.Done)}/{all.Count}###{name}", ImGuiTreeNodeFlags.DefaultOpen))
                continue;
            if (!ImGui.BeginTable(name, 3, TableFlags))
                continue;
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 2);
            ImGui.TableSetupColumn("Progress", ImGuiTableColumnFlags.WidthStretch, 1.5f);
            ImGui.TableSetupColumn("Reward", ImGuiTableColumnFlags.WidthStretch, 2);
            foreach (var a in all.Where(a => !a.Done || !plugin.Config.HideEarned))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(a.Done ? MammetTheme.Good : MammetTheme.Text, a.Info.Name);
                Ui.Tooltip(a.Info.Description);
                ImGui.TableNextColumn();
                if (a.Current is { } current)
                    Bar(a.Goal == 1 ? a.Done ? "done" : "not yet" : $"{Math.Min(current, a.Goal):N0}/{a.Goal:N0}", current, a.Goal);
                else
                    ImGui.TextColored(MammetTheme.Muted, $"?/{a.Goal:N0}");
                if (a.Current == null)
                    Ui.Tooltip("Click this achievement in the game's Achievements window and Cosmic Mammet picks up the count.");
                ImGui.TableNextColumn();
                ImGui.TextColored(MammetTheme.Muted, string.Join(", ", new[] { $"{a.Info.Points} points", a.Info.Title, a.Info.Item }.Where(s => s != "")));
            }
            ImGui.EndTable();
        }
    }

    private void DrawSettings()
    {
        var c = plugin.Config;
        var changed = false;
        changed |= ImGui.Checkbox("Show the widget", ref c.ShowWidget);
        changed |= ImGui.Checkbox("Only on Cosmic Exploration planets", ref c.WidgetOnlyOnPlanets);
        changed |= ImGui.Checkbox("Lock widget position", ref c.WidgetLocked);
        changed |= ImGui.Checkbox("Hide in cutscenes", ref c.HideInCutscene);
        var opacity = c.WidgetOpacity;
        if (ImGui.SliderFloat("Widget background", ref opacity, 0f, 1f))
        {
            c.WidgetOpacity = opacity;
            changed = true;
        }
        var count = c.WidgetAdviceCount;
        if (ImGui.SliderInt("Recommendations in the widget", ref count, 1, 8))
        {
            c.WidgetAdviceCount = count;
            changed = true;
        }
        changed |= ImGui.Checkbox("Server info bar entry", ref c.ShowServerInfoBar);
        ImGui.Separator();
        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("Work on this class first", c.PreferredJob == 0 ? "Let Cosmic Mammet pick" : Data.Jobs.GetValueOrDefault(c.PreferredJob)?.Name ?? "?"))
        {
            if (ImGui.Selectable("Let Cosmic Mammet pick", c.PreferredJob == 0))
                (c.PreferredJob, changed) = (0, true);
            foreach (var j in Data.Tables.Jobs)
                if (ImGui.Selectable(j.Name, c.PreferredJob == j.Id))
                    (c.PreferredJob, changed) = (j.Id, true);
            ImGui.EndCombo();
        }
        Ui.Tooltip("Used until that class finishes the tier it's in. Otherwise Cosmic Mammet picks the class furthest through the lowest tier, crafters before gatherers.");
        if (changed)
            plugin.RequestRead();
        if (!changed)
            return;
        c.Save();
        plugin.UpdateServerInfoBar();
    }

    private void DrawChecks()
    {
        ImGui.TextWrapped("Compares Cosmic Mammet with the game. Open the window a line asks for while this one is open. If a line says mismatch, copy the diagnostics into a GitHub issue; they don't include your character's name.");
        if (ImGui.Button("Copy diagnostics"))
            ImGui.SetClipboardText(plugin.Checks.Export());
        ImGui.Spacing();
        foreach (var l in plugin.Checks.Lines)
        {
            var (color, text) = l.Result switch
            {
                CheckResult.Match => (MammetTheme.Good, "match"),
                CheckResult.Mismatch => (MammetTheme.Bad, "mismatch"),
                _ => (MammetTheme.Muted, "not checked"),
            };
            ImGui.TextColored(color, $"{l.Name}: {text}");
            ImGui.Indent();
            Ui.Wrapped(MammetTheme.Muted, l.Detail);
            ImGui.Unindent();
        }
    }
}
