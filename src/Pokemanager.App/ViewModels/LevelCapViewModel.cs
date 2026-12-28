using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Pokemanager.App.Resources;
using Pokemanager.App.Services;
using Pokemanager.Bridge;
using Pokemanager.Model.Data;
using Pokemanager.Model.Dump;
using Pokemanager.Model.Projects;
using Pokemanager.Multiplayer;
using Pokemanager.Save;

namespace Pokemanager.App.ViewModels;

/// <summary>
/// The level cap by milestones (<see cref="LevelCaps"/>): the plan, the step the save is on and the cap the next ROM gets.
/// The save is watched while the project is open, so when the game saves with a new badge or crystal the next cap is
/// unlocked at once: <see cref="Model.Projects.GameSettings.LevelCap"/> changes and the "build the ROM" notice appears.
/// </summary>
public sealed partial class LevelCapViewModel : ObservableObject, IDisposable
{
    private readonly EditorViewModel editor;
    private SaveWatcher? watcher;
    private string? watchedPath;
    private IReadOnlyList<LevelCapStep> plan = [];

    public LevelCapViewModel(EditorViewModel editor)
    {
        this.editor = editor;
        Supported = LevelCaps.Supported(editor.Session.Current.Title);
    }

    /// <summary>This game has a plan (Generation 6 and Ultra Sun/Ultra Moon).</summary>
    public bool Supported { get; }

    public string EnabledTip => Supported ? Strings.Tip_LevelCapEnabled : Strings.LevelCap_Unsupported;

    public ObservableCollection<LevelCapStepViewModel> Steps { get; } = [];

    public bool Enabled
    {
        get => editor.Session.Project.Tweaks.LevelCapByMilestones;
        set
        {
            if (Enabled == value)
                return;
            editor.Session.Project.Tweaks.LevelCapByMilestones = value;
            if (!value)
                editor.Session.Project.Tweaks.LevelCap = null;
            OnPropertyChanged();
            editor.MarkDirty(Strings.LevelCap_Undo);
            Refresh();
        }
    }

    /// <summary>
    /// Bring back to the cap whatever got past it, as soon as the emulator is closed. A Rare Candy ignores the cap
    /// (it writes the next level's value straight in), so without this the cap can be walked past by accident.
    /// </summary>
    public bool TrimOverCap
    {
        get => editor.Session.Project.Tweaks.TrimsOverCap;
        set
        {
            if (TrimOverCap == value)
                return;
            editor.Session.Project.Tweaks.TrimOverCap = value;
            OnPropertyChanged();
            editor.MarkDirty(Strings.LevelCap_Undo, affectsRom: false); // it changes no byte of the ROM
            Watch();
        }
    }

    /// <summary>The cap now (null: none), and what it waits for.</summary>
    [ObservableProperty]
    public partial int? CurrentLevel { get; private set; }

    [ObservableProperty]
    public partial string CurrentText { get; private set; } = "";

    /// <summary>The short form for the editor's bar and the start screen.</summary>
    [ObservableProperty]
    public partial string BadgeText { get; private set; } = "";

    [ObservableProperty]
    public partial bool ShowBadge { get; private set; }

    /// <summary>Recomputes the plan and the current step from the save the editor has, or the one on disk.</summary>
    public void Refresh()
    {
        Apply(CurrentSave(), fromGame: false);
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(CardRowSpan));
        OnPropertyChanged(nameof(NeighbourColumnSpan));
    }

    /// <summary>
    /// Options → Reglas → Ajustes (2026-11-13, user): with the plan open, this card runs down the right and the levels
    /// and shiny cards stack on the left at its height; closed, the shiny card takes the row under them as before.
    /// </summary>
    public int CardRowSpan => Enabled ? 3 : 1;

    public int NeighbourColumnSpan => Enabled ? 1 : 3;

    /// <summary>A step's level was edited by the player.</summary>
    internal void SetOverride(int index, int? level)
    {
        var overrides = editor.Session.Project.Tweaks.LevelCapOverrides;
        if (level is { } l && l != plan[index].Computed)
            overrides[index] = l;
        else if (!overrides.Remove(index))
            return;
        editor.MarkDirty(Strings.LevelCap_Undo);
        Refresh();
    }

    private void Apply(SaveDocument? save, bool fromGame)
    {
        plan = Supported ? LevelCaps.Plan(editor.Session) ?? [] : [];
        int current = save is null || plan.Count == 0 ? -1 : LevelCaps.Current(plan, step => Earned(save, step));
        bool noSave = save is null;

        Steps.Clear();
        for (int i = 0; i < plan.Count; i++)
            Steps.Add(new LevelCapStepViewModel(this, i, plan[i], Name(plan[i]), Icon(plan[i]),
                earned: save is not null && Earned(save, plan[i]), isCurrent: i == current));

        int? level = current >= 0 ? plan[current].Level : null;
        CurrentLevel = Enabled ? level : null;
        CurrentText = !Enabled ? Strings.LevelCap_Off
            : noSave ? Strings.LevelCap_NoSave
            : current < 0 ? Strings.LevelCap_None
            : string.Format(Strings.LevelCap_Current, level, Name(plan[current]));
        BadgeText = !Enabled || noSave ? "" : current < 0 ? Strings.LevelCap_BadgeNone : string.Format(Strings.LevelCap_Badge, level);
        ShowBadge = Enabled && !noSave;

        // What the next ROM gets. With no save in the emulator the run has not begun: the first step (2026-12-27, user:
        // a new run was built with the cap of 26 its project came with). A save that is there but cannot be read, or
        // no emulator, keeps the last cap: better than moving it by accident.
        var tweaks = editor.Session.Project.Tweaks;
        bool notBegun = noSave && plan.Count > 0 && editor.Randomizer.SavePath is { } path && !File.Exists(path);
        if (notBegun)
            level = plan[0].Level;
        if (Enabled && (!noSave || notBegun) && tweaks.LevelCap != level)
        {
            int? before = tweaks.LevelCap;
            tweaks.LevelCap = level;
            editor.MarkDirty(Strings.LevelCap_Undo);
            if (fromGame && (before is null || level is null || level > before))
                editor.SetStatus(string.Format(Strings.LevelCap_Unlocked, level is null ? Strings.LevelCap_BadgeNone : level.ToString()));
        }
        Watch();
    }

    private SaveDocument? CurrentSave()
    {
        if (editor.SaveEditor.Document is { } open)
            return open;
        return ReadFromDisk();
    }

    private SaveDocument? ReadFromDisk()
    {
        if (editor.Randomizer.SavePath is not { } path || !File.Exists(path))
            return null;
        try
        {
            return SaveDocument.Open(path, editor.Session.Current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SaveUpdateException)
        {
            return null;
        }
    }

    /// <summary>Watches the save while the cap is on: a save by the game may unlock the next cap.</summary>
    private void Watch()
    {
        string? path = Enabled ? editor.Randomizer.SavePath : null;
        if (path == watchedPath)
            return;
        watcher?.Dispose();
        watcher = null;
        watchedPath = path;
        if (path is null)
            return;
        watcher = new SaveWatcher(path);
        watcher.Saved += () => Dispatcher.UIThread.Post(() =>
        {
            // The game wrote the file: read it as it is now. Unwritten edits in the save editor are not the game's.
            if (ReadFromDisk() is { } saved)
                Apply(saved, fromGame: true);
        });
    }

    /// <summary>
    /// Brings back to the cap of the built ROM anything the save got past it. Called by the application when the
    /// emulator closes and when this editor opens (<see cref="MainWindowViewModel"/>); the pass itself is
    /// <see cref="LevelCapGuard"/>. Only unwritten edits in the save editor hold it back: they are not on disk and
    /// would be lost. Unbuilt project changes do not, since the pass touches levels and nothing else.
    /// </summary>
    public void TrimNow()
    {
        if (editor.SaveEditor.IsDirty)
        {
            var tweaks = editor.Session.Project.Tweaks;
            if (tweaks.TrimsOverCap && tweaks.InstalledLevelCap is not null)
                editor.SetStatus(Strings.LevelCap_TrimHeldBack);
            return;
        }
        if (LevelCapGuard.Run(editor.ProjectPath, editor.Session.Project, editor.Session.Current, editor.Dump.Title, editor.Settings) is not { } outcome)
            return;
        if (!outcome.Error)
        {
            editor.SaveEditor.OnRomChanged(); // the document on screen is the old one: read the file again
            editor.History.Refresh();
        }
        editor.SetStatus(outcome.Message ?? "", error: outcome.Error);
    }

    /// <summary>Whether the save has the milestone of a step.</summary>
    public static bool Earned(SaveDocument save, LevelCapStep step) => step.Milestone switch
    {
        LevelCapMilestone.Badge => save.GetBadge(step.Value),
        LevelCapMilestone.Crystal => save.HasItem(step.Value) || save.HasItem(step.Value + 31),
        _ => save.HallOfFame is not null,
    };

    private string Name(LevelCapStep step) => StepName(step, editor.Session.Current.Title, editor.Names.Items);

    /// <summary>What a step waits for, as the player reads it: the badge's name, the crystal's item name, the league.</summary>
    public static string StepName(LevelCapStep step, GameTitle title, IReadOnlyList<string> items) => step.Milestone switch
    {
        LevelCapMilestone.Badge => title.Milestones() is var m && step.Value < m.Count ? m[step.Value].Name : $"#{step.Value + 1}",
        LevelCapMilestone.Crystal => step.Value < items.Count ? items[step.Value] : $"#{step.Value}",
        _ => Strings.LevelCap_League,
    };

    /// <summary>The indicator for a save, or null when the cap by milestones is off or the game has no plan.</summary>
    public static string? Indicator(Model.Editing.EditorSession session, SaveDocument save, IReadOnlyList<string> items)
    {
        if (!session.Project.Tweaks.LevelCapByMilestones || LevelCaps.Plan(session) is not { Count: > 0 } plan)
            return null;
        int current = LevelCaps.Current(plan, step => Earned(save, step));
        return current < 0
            ? string.Format(Strings.LevelCap_Badge, Strings.LevelCap_BadgeNone)
            : string.Format(Strings.LevelCap_Current, plan[current].Level, StepName(plan[current], session.Current.Title, items));
    }

    private static Bitmap? Icon(LevelCapStep step) => step.Milestone == LevelCapMilestone.Crystal ? PkhexImages.Item(step.Value) : null;

    public void Dispose()
    {
        watcher?.Dispose();
        watcher = null;
        watchedPath = null;
    }
}

/// <summary>One step of the plan in the list: what it waits for, its cap (editable) and where the save is.</summary>
public sealed class LevelCapStepViewModel(LevelCapViewModel owner, int index, LevelCapStep step, string name, Bitmap? icon, bool earned, bool isCurrent)
{
    public string Name { get; } = name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : name;
    public Bitmap? Icon { get; } = icon;
    public bool HasIcon => Icon is not null;
    public bool IsEarned { get; } = earned;
    public bool IsCurrent { get; } = isCurrent;
    public string State => IsCurrent ? Strings.LevelCap_StateCurrent : IsEarned ? Strings.LevelCap_StateEarned : "";
    public bool IsOverridden => step.Level != step.Computed;
    public string Tip => string.Format(Strings.LevelCap_StepTip, step.Computed);

    public decimal? Level
    {
        get => step.Level;
        set => owner.SetOverride(index, value is { } v ? (int)v : null);
    }
}
