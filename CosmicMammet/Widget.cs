using System;
using System.Linq;
using System.Numerics;
using CosmicMammet.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using RancourousIvory.Theme;

namespace CosmicMammet;

/// <summary>Small borderless widget: the class to work on and the top few recommendations.</summary>
public sealed class Widget : ThemedWindow
{
    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking;

    private readonly Plugin plugin;
    private readonly MainWindow mainWindow;

    public Widget(Plugin plugin, MainWindow mainWindow) : base("Cosmic Mammet###CosmicMammetWidget", BaseFlags)
    {
        this.plugin = plugin;
        this.mainWindow = mainWindow;
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Position = new Vector2(80, 420);
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    public override bool DrawConditions()
    {
        var c = plugin.Config;
        if (!c.ShowWidget || !Plugin.ClientState.IsLoggedIn || plugin.Plan == null || (c.WidgetOnlyOnPlanets && !plugin.State.OnPlanet))
            return false;
        var cond = Plugin.Condition;
        return !c.HideInCutscene || !(cond[ConditionFlag.OccupiedInCutSceneEvent] || cond[ConditionFlag.WatchingCutscene] || cond[ConditionFlag.WatchingCutscene78]);
    }

    public override void PreDraw()
    {
        base.PreDraw();
        Flags = plugin.Config.WidgetLocked ? BaseFlags | ImGuiWindowFlags.NoMove : BaseFlags;
        BgAlpha = plugin.Config.WidgetOpacity;
    }

    public override void Draw()
    {
        if (plugin.Plan is not { } plan)
            return;
        ImGui.TextColored(MammetTheme.Accent, "Cosmic Mammet");
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Click: open Cosmic Mammet");
            // On release and only without a drag, so moving the widget by its title doesn't open the window.
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && ImGui.GetMouseDragDelta(ImGuiMouseButton.Left) == Vector2.Zero)
                mainWindow.IsOpen = true;
        }
        if (plan.Classes.FirstOrDefault(c => c.Job.Id == plan.Progress.CurrentJob) is { Progress.Stage: > 0 } mine)
        {
            ImGui.SameLine();
            ImGui.TextColored(MammetTheme.Muted, $"{mine.Job.Abbr} tool {mine.Progress.Stage}/{plugin.Data.FinalStage} · score {mine.Progress.Score ?? 0:N0}");
        }
        ImGui.Separator();
        if (plan.Advice.Count == 0)
            ImGui.TextColored(MammetTheme.Good, "Everything is done.");
        foreach (var a in plan.Advice.Take(Math.Max(1, plugin.Config.WidgetAdviceCount)))
        {
            ImGui.TextColored(ColorOf(a.Kind), a.Title);
            Ui.Tooltip(a.Detail);
        }
    }

    public static Vector4 ColorOf(AdviceKind kind) => kind switch
    {
        AdviceKind.Unlock => MammetTheme.Bad,
        AdviceKind.Now or AdviceKind.Upgrade => MammetTheme.Good,
        AdviceKind.Tool => MammetTheme.Warn,
        _ => MammetTheme.Text,
    };
}
