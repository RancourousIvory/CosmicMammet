using System;
using System.Linq;
using System.Threading.Tasks;
using CosmicMammet.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CosmicMammet;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IUnlockState UnlockState { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;

    /// <summary>On a planet, missions and events change without a Dalamud event, so they're polled.</summary>
    private static readonly TimeSpan PlanetInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan OpenInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMinutes(10);

    /// <summary>Time and weather windows move on by themselves, so the plan is redone this often while it's on screen.</summary>
    private static readonly TimeSpan PlanInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(30);

    private const string Command = "/cosmic";

    public Configuration Config { get; }
    public CosmicData Data { get; }
    public Planner Planner { get; }
    public GameState State { get; }
    public Checks Checks { get; }

    /// <summary>The latest plan, or null before the first read.</summary>
    public Plan? Plan { get; private set; }

    private readonly WindowSystem windows = new("CosmicMammet");
    private readonly MainWindow mainWindow;
    private readonly IDtrBarEntry dtrEntry;
    private Task<Plan>? planning;
    private ulong planningFor;
    private bool readNow = true;
    private DateTime lastRead = DateTime.MinValue;
    private DateTime lastPlan = DateTime.MinValue;
    private DateTime lastSave = DateTime.MinValue;
    private string lastSignature = "";
    private bool readFailed;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Data = CosmicData.LoadEmbedded();
        Planner = new Planner(Data);
        State = new GameState(Data, Config);
        Checks = new Checks(this);
        mainWindow = new MainWindow(this);
        windows.AddWindow(mainWindow);
        windows.AddWindow(new Widget(this, mainWindow));

        CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Cosmic Mammet. '/cosmic widget' shows or hides the widget.",
        });
        dtrEntry = DtrBar.Get("Cosmic Mammet");
        dtrEntry.OnClick = _ => mainWindow.Toggle();
        dtrEntry.Shown = false;

        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += mainWindow.OpenSettings;
        Framework.Update += OnUpdate;
        ClientState.ClassJobChanged += OnClassJobChanged;
        ClientState.TerritoryChanged += OnTerritoryChanged;
        ClientState.LevelChanged += OnLevelChanged;
        Condition.ConditionChange += OnConditionChange;
    }

    public void Dispose()
    {
        Condition.ConditionChange -= OnConditionChange;
        ClientState.LevelChanged -= OnLevelChanged;
        ClientState.TerritoryChanged -= OnTerritoryChanged;
        ClientState.ClassJobChanged -= OnClassJobChanged;
        Framework.Update -= OnUpdate;
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.OpenSettings;
        CommandManager.RemoveHandler(Command);
        dtrEntry.Remove();
        windows.RemoveAllWindows();
        State.Save();
    }

    public void RequestRead() => readNow = true;

    private void OnClassJobChanged(uint job) => readNow = true;
    private void OnTerritoryChanged(uint territory) => readNow = true;
    private void OnLevelChanged(uint job, uint level) => readNow = true;

    /// <summary>Quests finish at the end of a quest event or cutscene, and Dalamud has no quest-complete event.</summary>
    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (!value && flag is ConditionFlag.OccupiedInQuestEvent or ConditionFlag.OccupiedInCutSceneEvent or ConditionFlag.WatchingCutscene)
            readNow = true;
    }

    private void OnUpdate(IFramework framework)
    {
        if (!ClientState.IsLoggedIn)
        {
            dtrEntry.Shown = false;
            if (State.ContentId != 0)
            {
                State.Clear();
                Checks.Clear();
                Plan = null;
                lastSignature = "";
            }
            readNow = true;
            return;
        }
        CollectPlan();

        var now = DateTime.UtcNow;
        try
        {
            if (State.Valid && State.WatchAchievements())
                readNow = true;
            var interval = State.OnPlanet ? PlanetInterval : mainWindow.IsOpen ? OpenInterval : IdleInterval;
            var since = now - lastRead;
            // Events come in bursts; never read more than twice a second.
            if (since < interval && !(readNow && since >= TimeSpan.FromMilliseconds(500)))
                return;
            lastRead = now;
            if (!State.Read(now))
                return; // the character isn't loaded yet: the request stays up
            readNow = false;
            var p = State.Snapshot(now);
            if (State.Dirty && (!State.OnPlanet || now - lastSave >= SaveInterval))
            {
                lastSave = now;
                State.Save();
            }
            if (mainWindow.IsOpen)
                Checks.Run();
            var signature = SignatureOf(p);
            var stale = now - lastPlan >= PlanInterval && (mainWindow.IsOpen || State.OnPlanet);
            if (planning == null && (signature != lastSignature || stale || Plan == null))
            {
                lastSignature = signature;
                lastPlan = now;
                planningFor = State.ContentId;
                planning = Task.Run(() => Plan.Build(Data, Planner, p));
            }
            readFailed = false;
        }
        catch (Exception e)
        {
            readNow = false;
            // Once per streak, not every read.
            if (!readFailed)
                Log.Error(e, "Failed to read the Cosmic Exploration state");
            readFailed = true;
        }
    }

    private void CollectPlan()
    {
        if (planning is not { IsCompleted: true } done)
            return;
        planning = null;
        if (done.IsFaulted)
            Log.Error(done.Exception!, "Failed to work out the plan");
        else if (planningFor == State.ContentId)
            Plan = done.Result;
        UpdateServerInfoBar();
    }

    /// <summary>Everything the plan depends on except the clock.</summary>
    private static string SignatureOf(Progress p) =>
        $"{p.CurrentJob}|{p.PreferredJob}|{p.Planet}|{p.DevGrade}|{p.Completed.Count}|{p.Golded.Count}|{p.QuestsDone.Count}|{p.Achievements?.Count}|{p.PilotSignupOpen}|{p.MechOpRunning}|{p.RedAlertAtUtc}|{p.Owned.Count}|"
        + string.Join(",", p.Credits?.Values ?? []) + "|"
        + string.Join(",", p.OpenCriticals.Order()) + "|" + string.Join(",", p.Counters.Select(c => $"{c.Key}={c.Value}")) + "|"
        + string.Join(";", p.Classes.Values.Select(c => $"{c.Level},{c.ToolKnown},{c.Stage},{c.Score},{string.Join("/", c.Research)}"));

    /// <summary>Redraws the server info bar entry from the latest plan (after a plan, or when its setting changes).</summary>
    public void UpdateServerInfoBar()
    {
        var plan = Plan;
        dtrEntry.Shown = Config.ShowServerInfoBar && plan != null && plan.Progress.MissionsKnown;
        if (plan == null || !dtrEntry.Shown)
            return;
        var next = plan.Classes.FirstOrDefault(c => c.Job.Id == plan.NextTool);
        dtrEntry.Text = next != null ? $"Cosmic {next.Job.Abbr} {next.Progress.Stage}/{next.Target}" : "Cosmic";
        dtrEntry.Tooltip = (plan.Advice.Count > 0 ? $"Next: {plan.Advice[0].Title}" : "Nothing left to recommend") + "\nClick: open Cosmic Mammet";
    }

    private void OnCommand(string command, string args)
    {
        if (!args.Trim().Equals("widget", StringComparison.OrdinalIgnoreCase))
        {
            mainWindow.Toggle();
            return;
        }
        Config.ShowWidget = !Config.ShowWidget;
        Config.Save();
        ChatGui.Print(!Config.ShowWidget ? "Widget hidden."
            : Config.WidgetOnlyOnPlanets && !State.OnPlanet ? "Widget on. It shows on the Cosmic Exploration planets; you can change that in /cosmic, Settings."
            : "Widget on.", "Cosmic Mammet");
    }
}
