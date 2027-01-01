using System;
using System.Collections.Generic;
using System.Linq;
using CheatMenu;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Combat;
using Godot;

namespace ActionQueue;

/// <summary>
/// The window's "Plan a mastery" page: pick an open mastery task (every skill but combat), choose what to work it with
/// when there is more than one way, look at the steps (materials first) and add them. The planning itself is in
/// <see cref="MasteryPlanner"/>.
/// </summary>
public sealed partial class QueueWindow
{
    readonly Button _masteryMode = new() { Text = Lang.T("mastery_plan.tab", "Plan a mastery"), ToggleMode = true };
    readonly VBoxContainer _masteryForm = new() { Visible = false };
    readonly PickList<string> _masteryPick = new(Lang.T("window.choose_mastery_task", "Choose a mastery task"), s_theme);
    readonly PickList<MasteryWay> _masteryWay = new(Lang.T("mastery_plan.choose_way", "Choose what to use"), s_theme);
    readonly HBoxContainer _masteryWayRow = new() { Visible = false };
    readonly OptionButton _masteryLanePick = new() { Visible = false };
    readonly CheckBox _masteryAll = new() { Text = Lang.T("mastery_plan.gather_all", "gather everything new") };
    readonly Button _masteryAdd = new() { Text = Lang.T("window.add_these_steps_queue", "Add these steps to the queue"), Disabled = true };
    readonly Label _masteryNote = Style.Label("", Style.Muted, 12);
    Tree _masteryTable = null!;
    /// <summary>Each target's entry in the target lists (picture, "Lv 25"), by skill and target.</summary>
    readonly Dictionary<(string Skill, string Target), PickEntry<Target>> _masteryListed = new();
    /// <summary>The open tasks and their ways, read once each time the window opens.</summary>
    MasteryBook _masteryBook = new();
    MasteryPlan? _masteryPlan;
    bool _masteryStale = true;
    Game? _masteryGame;
    string _masteryShown = "", _masteryWayFor = "";
    /// <summary>The tasks already written to the log as "nothing found".</summary>
    readonly HashSet<string> _masteryLogged = new();

    void BuildMasteryForm(VBoxContainer form)
    {
        _masteryForm.AddThemeConstantOverride("separation", 8);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        _masteryPick.Control.CustomMinimumSize = new Vector2(560, 0);   // task names are long
        _masteryPick.HintWidth = 110;
        _masteryPick.Control.TooltipText = Lang.T("mastery_plan.pick_tip", "The open mastery tasks of every skill but combat that a step can be planned for. Click and type to search.");
        _masteryPick.Picked += _ => { _masteryShown = ""; ReplanMastery(); };
        row.AddChild(_masteryPick.Control);
        row.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _masteryLanePick.TooltipText = _lanePick.TooltipText;
        _masteryLanePick.ItemSelected += i => { _lanePick.Select((int)i); _planLanePick.Select((int)i); _masteryShown = ""; ReplanMastery(); };
        row.AddChild(_masteryLanePick);
        StyleBoxFlat go = Style.Box(Style.GoodDim, 5, Style.Good, 1, 12, 5);
        _masteryAdd.AddThemeStyleboxOverride("normal", go);
        _masteryAdd.AddThemeStyleboxOverride("hover", Style.Box(new Color(0.16f, 0.38f, 0.23f), 5, Style.Good, 1, 12, 5));
        _masteryAdd.Pressed += AddMastery;
        row.AddChild(_masteryAdd);
        _masteryForm.AddChild(row);

        // the options row, as under "Plan an item"
        var options = new HBoxContainer();
        options.AddThemeConstantOverride("separation", 18);
        _masteryWayRow.AddThemeConstantOverride("separation", 10);
        _masteryWayRow.AddChild(Style.Label(Lang.T("mastery_plan.made_with", "made with"), Style.Muted));
        _masteryWay.Control.CustomMinimumSize = new Vector2(340, 0);
        _masteryWay.Picked += _ => { _masteryShown = ""; ReplanMastery(); };
        _masteryWayRow.AddChild(_masteryWay.Control);
        options.AddChild(_masteryWayRow);
        _masteryAll.TooltipText = Lang.T("mastery_plan.gather_all_tip", "Ticked: the bank is not used, every material is gathered or made new, even if you already own it.\nUnticked: what the bank holds is used, and only what is missing is made.\nWith \"Repeat the queue\" on, ticked steps gather again every round.\nNothing to tick for a task that uses no materials.");
        _masteryAll.Toggled += _ => { _masteryShown = ""; ReplanMastery(); };
        options.AddChild(_masteryAll);
        _masteryForm.AddChild(options);

        _masteryTable = new Tree
        {
            Columns = 4, HideRoot = true, SelectMode = Tree.SelectModeEnum.Row, ColumnTitlesVisible = true,
            CustomMinimumSize = new Vector2(0, 184)
        };
        string[] titles = { Lang.T("window.column.step", "Step"), Lang.T("window.column.until", "Until"), Lang.T("mastery_plan.bank_or_progress", "In bank / progress"), Lang.T("window.takes_about", "Takes about") };
        for (int c = 0; c < titles.Length; c++)
        {
            _masteryTable.SetColumnTitle(c, titles[c]);
            _masteryTable.SetColumnTitleAlignment(c, HorizontalAlignment.Left);
            _masteryTable.SetColumnExpand(c, c is 0 or 1);
        }
        _masteryTable.SetColumnCustomMinimumWidth(2, 130);
        _masteryTable.SetColumnCustomMinimumWidth(3, 130);
        _masteryForm.AddChild(_masteryTable);
        _masteryNote.ClipText = true;
        _masteryNote.MouseFilter = Control.MouseFilterEnum.Stop;
        _masteryForm.AddChild(_masteryNote);
        form.AddChild(_masteryForm);
    }

    void CloseMasteryLists()
    {
        _masteryPick.Close();
        _masteryWay.Close();
    }

    // ---------------------------------------------------------------- which tasks, and with what

    void FillMastery()
    {
        Game game = _game!;
        _masteryStale = false;
        if (!ReferenceEquals(_masteryGame, game))
        {
            _masteryGame = game;   // another character: nothing left over
            _masteryPick.Select(null);
            _masteryWayFor = "";
            _masteryLogged.Clear();
        }
        try { _masteryBook = MasteryPlanner.Read(game); }
        catch (Exception e)
        {
            Queue.Log($"Mastery planner: the tasks could not be read: {e.Message}");
            _masteryBook = new MasteryBook();
        }
        foreach ((Mastery.Task t, string why) in _masteryBook.Skipped)
            if (why.StartsWith("nothing was found", StringComparison.Ordinal) && _masteryLogged.Add(t.Id))
                Queue.Log($"Mastery planner: {t.Skill} task \"{t.Text}\": {why}");
        ReadMasteryListed(game);
        // in a tier: what can be done now first, then by the level it needs, as the game unlocks it (Oak before Magic)
        _masteryPick.SetEntries(_masteryBook.Open.OrderBy(t => t.Skill, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.TierOrder)
            .ThenBy(t => _masteryBook.Ways[t.Id][0].At.Problem != "").ThenBy(t => _masteryBook.Ways[t.Id].Min(w => w.At.Level))
            .Select(MasteryEntry).ToList());
    }

    /// <summary>The entries of every target in the target lists: this page shows the same pictures and "Lv 25".</summary>
    void ReadMasteryListed(Game game)
    {
        _masteryListed.Clear();
        foreach ((GameEntity entity, ActionComponent action) in _skills)
            if (action is not CombatActionComponent)
                foreach (PickEntry<Target> target in Catalog.For(game, entity, action))
                    _masteryListed[(entity.Id, target.Value.Id)] = target;
    }

    Texture2D? MasteryPicture(MasteryTarget at) => MasteryListed(at)?.Icon;

    PickEntry<Target>? MasteryListed(MasteryTarget at) => _masteryListed.GetValueOrDefault((at.Entity.Id, at.Target.Id));

    /// <summary>A task in this page's list: by skill (with its picture) and tier, with the picture of the item it asks for, else of what works on it best.</summary>
    PickEntry<string> MasteryEntry(Mastery.Task t)
    {
        string progress = Mastery.ProgressText(t);
        MasteryTarget best = _masteryBook.Ways[t.Id][0].At;
        bool locked = best.Problem != "";   // (the best way is locked: they all are)
        return new PickEntry<string>(t.Id, t.Text, t.Id, Group: t.Skill, Subgroup: t.Tier,
            Icon: MasteryRules.Wanted(t)?.Icon ?? MasteryPicture(best), GroupIcon: IconOf(new Step { Entity = t.Entity }),
            Hint: locked ? MasteryLocked(best) : progress,
            Tooltip: $"{t.Skill}, {t.Tier}: {t.Text}  ({progress})" + (locked ? $"\n{best.Problem}" : ""), Muted: locked, Keywords: $"{t.Skill} {t.Tier}");
    }

    /// <summary>"Lv 25" as the target lists say it, or "locked".</summary>
    string MasteryLocked(MasteryTarget at) =>
        MasteryListed(at)?.Hint is { Length: > 0 } hint ? hint : Lang.T("window.target.locked", "locked");

    /// <summary>The "made with" list of a task: its best way first, chosen unless the player had chosen another one.</summary>
    void FillMasteryWays(Mastery.Task? task, List<MasteryWay> ways)
    {
        string taskId = task?.Id ?? "";
        string? keep = _masteryWayFor == taskId ? _masteryWay.SelectedKey : null;
        _masteryWayFor = taskId;
        List<PickEntry<MasteryWay>> entries = ways.Select(w =>
        {
            string uses = string.Join(", ", MasteryPlanner.Costs(task!, w).Select(c => $"{c.Quantity:N0} {c.Item.DisplayName.GetPluralText(c.Quantity)}"));
            if (uses != "") uses = Lang.F("mastery_plan.uses", "Uses each time: {items}.", ("items", uses));
            bool locked = w.At.Problem != "";
            return new PickEntry<MasteryWay>(w.At.Target.Id, w.At.Target.Name, w,
                Icon: MasteryPicture(w.At),
                Hint: locked ? MasteryLocked(w.At) : "",
                Tooltip: locked ? $"{w.At.Problem}\n{uses}".Trim() : uses, Muted: locked);
        }).ToList();
        if (keep == null || !entries.Any(e => e.Key == keep)) keep = entries.FirstOrDefault()?.Key;
        _masteryWay.Select(null);
        _masteryWay.SetEntries(entries, keep);
    }

    // ---------------------------------------------------------------- preview and adding

    /// <summary>Works the plan out again and redraws it, but only when something in it has changed.</summary>
    void ReplanMastery()
    {
        if (_game == null || !_masteryForm.Visible) return;
        bool refilled = _masteryStale;
        if (refilled) { FillMastery(); _masteryShown = ""; }
        MirrorMasteryLanes();

        Mastery.Task? task = Mastery.Find(_masteryPick.SelectedKey);
        List<MasteryWay> ways = task != null && _masteryBook.Ways.TryGetValue(task.Id, out List<MasteryWay>? found) ? found : new();
        if (refilled || _masteryWayFor != (task?.Id ?? "")) FillMasteryWays(task, ways);
        _masteryWayRow.Visible = ways.Count > 1;
        MasteryWay? way = _masteryWay.Selected?.Value;

        _masteryAll.Disabled = task == null || way == null || MasteryPlanner.Costs(task, way).Count == 0;   // no materials, nothing to choose
        if (task == null || way == null)
        {
            _masteryPlan = null;
            DrawMastery("none|" + _masteryPick.Count, () => SetMasteryNote(_masteryPick.Count == 0
                ? Lang.T("mastery_plan.none_open", "There is no open mastery task that a step can be planned for.")
                : Lang.T("mastery_plan.choose", "Choose the mastery task: click the list and type its name or the skill.")));
            return;
        }

        // The same as "Plan an item": only what runs before these steps counts as "will be made".
        int lane = NewLane;
        IEnumerable<Step> before = Queue.LaneMode || lane > 1 ? Queue.Steps.Where(st => Math.Clamp(st.Lane, 1, Queue.MaxLanes) == lane) : Queue.Steps;
        if (Queue.AddTop) before = Queue.Running ? before.Where(st => st.Run == RunState.Running) : Enumerable.Empty<Step>();
        MasteryPlan plan = _masteryPlan = MasteryPlanner.Plan(_game, task, way, before.ToList(), everything: !_masteryAll.Disabled && _masteryAll.ButtonPressed);

        string progress = Mastery.ProgressText(task);
        PlanResult? materials = plan.Materials;
        string lines = materials == null ? "" : string.Join(";", materials.Steps.Concat(materials.Supply).Concat(materials.Covered)
            .Select(l => $"{l.Item.Id},{l.Maker?.Target.Id},{l.Need},{l.Have},{l.Problem}"));
        DrawMastery($"{task.Id}|{way.At.Target.Id}|{lane}|{Queue.AddTop}|{progress}|{plan.Problem}|{plan.Actions}|{Queue.LaneRepeats(lane)}|{materials?.Everything}|{lines}",
            () => DrawMasteryPlan(plan, progress));
        _masteryAdd.Disabled = plan.Problem != "";
    }

    void DrawMastery(string shown, Action draw)
    {
        if (shown == _masteryShown) return;
        _masteryShown = shown;
        _masteryTable.Clear();
        _masteryAdd.Disabled = true;
        draw();
    }

    /// <summary>The material rows as "Plan an item" shows them, and the task's own step last.</summary>
    void DrawMasteryPlan(MasteryPlan plan, string progress)
    {
        TreeItem root = _masteryTable.CreateItem();
        int number = 0;
        PlanResult? materials = plan.Materials;
        TreeItem Row(string step, string until, string now, string time)
        {
            TreeItem row = _masteryTable.CreateItem(root);
            row.SetText(0, step);
            row.SetText(1, until);
            row.SetText(2, now);
            row.SetText(3, time);
            row.SetTooltipText(0, step);
            row.SetTooltipText(1, until);
            row.SetCustomColor(2, Style.Muted);
            row.SetCustomColor(3, Style.Muted);
            return row;
        }
        // (everything new: the bank was not looked at, so no number is shown for it)
        bool fresh = materials?.Everything == true;
        string InBank(PlanLine line) => fresh ? "-" : line.Have.ToString("N0");
        foreach (PlanLine line in materials?.Steps ?? new())
            Row($"{++number}.  {line.Maker!.Name}", fresh ? Lang.F("mastery_plan.more", "{need:N0} more {itemName}", ("need", line.Need), ("itemName", line.ItemName)) : $"{line.Need:N0} {line.ItemName}", InBank(line),
                line.Maker.Seconds > 0 ? Planner.Time(line.Seconds) : Lang.T("window.cannot_told", "cannot be told"));
        foreach (PlanLine line in materials?.Covered ?? new())
        {
            TreeItem row = Row(Lang.F("window.no_step_enough_bank", "No step: enough {itemName} in the bank", ("itemName", line.ItemName)),
                Lang.F("window.needed", "{need:N0} {itemName} needed", ("need", line.Need), ("itemName", line.ItemName)), line.Have.ToString("N0"), "-");
            for (int c = 0; c < 4; c++) row.SetCustomColor(c, Style.Muted);
        }
        foreach (PlanLine line in materials?.Supply ?? new())
        {
            TreeItem row = Row(line.Problem != "" ? Lang.T("window.bring_yourself_recipe_still_locked", "Bring yourself (its recipe is still locked)") : Lang.T("window.bring_yourself_no_skill_queue", "Bring yourself (no skill on the queue makes it)"),
                $"{line.Need:N0} {line.ItemName}", InBank(line), "");
            for (int c = 0; c < 3; c++) row.SetCustomColor(c, Style.Accent);
        }
        // How many actions cannot be told (a chance the game does not give): name the materials, the player brings them.
        if (plan.Problem == "" && plan.Actions == 0)
            foreach ((var item, int quantity) in MasteryPlanner.Costs(plan.Task, plan.Way))
            {
                TreeItem row = Row(Lang.T("mastery_plan.bring_unknown", "Bring yourself (how many cannot be told)"),
                    $"{quantity:N0} {item.DisplayName.GetPluralText(quantity)} " + Lang.T("mastery_plan.each_time", "each time"), "", "");
                for (int c = 0; c < 2; c++) row.SetCustomColor(c, Style.Accent);
            }

        MasteryTarget at = plan.Way.At;
        double seconds = plan.Average * at.Seconds;
        TreeItem last = Row($"{++number}.  {at.Entity.DisplayName.Text}: {at.Target.Name}", plan.Task.Text, progress,
            seconds > 0 ? Planner.Time(seconds) : Lang.T("window.cannot_told", "cannot be told"));
        if (plan.InQueue)
        {
            last.SetText(3, "-");
            for (int c = 0; c < 4; c++) last.SetCustomColor(c, Style.Muted);
        }
        else if (plan.Problem != "")
        {
            last.SetText(3, Lang.T("window.target.locked", "locked"));
            last.SetCustomColor(0, Style.Bad);
            last.SetCustomColor(3, Style.Bad);
            for (int c = 0; c < 4; c++) last.SetTooltipText(c, plan.Problem);
        }
        SetMasteryNote(MasterySummary(plan, number, seconds, NewLane));
    }

    static string MasterySummary(MasteryPlan plan, int steps, double lastSeconds, int lane)
    {
        if (plan.Problem != "") return plan.Problem;
        PlanResult? materials = plan.Materials;
        string text = Lang.P("window.step_count", steps, "{count} step", "{count} steps");
        bool allTimed = lastSeconds > 0 && (materials?.UnknownTimes ?? 0) == 0;
        double total = lastSeconds + (materials?.Seconds ?? 0);
        if (allTimed) text += Lang.F("window.about_at_normal_game_speed", ", about {time} at normal game speed", ("time", Planner.Time(total)));
        else text += Lang.T("window.time_cannot_told_advance", ", time cannot be told in advance");
        text += ". " + Lang.T("mastery_plan.note", "The last step is over when the task is complete. If the task says \"while ...\" (gear, potion), set that up yourself.");
        var money = new Dictionary<string, long>(materials?.Money ?? new());
        foreach ((string currency, long quantity) in plan.Way.At.Money)
            if (plan.Actions > 0) money[currency] = money.GetValueOrDefault(currency) + quantity * plan.Actions;
        if (money.Count > 0) text += Lang.F("window.costs", "  Costs {money}.", ("money", string.Join(", ", money.Select(m => $"{Lang.N(m.Value)} {m.Key}"))));
        if (materials?.Steps.Count > 0 && Queue.LaneRepeats(lane)) text += Lang.T("mastery_plan.repeats", "  \"Repeat the queue\" is on: the materials are gathered again each round, also when the task is complete.");
        if (materials?.Covered.Count > 0) text += Lang.T("window.grey_lines_already_bank_so", "  Grey lines: already in the bank, so no step for them.");
        if (materials?.Supply.Count > 0) text += Lang.T("window.yellow_lines_items_you_have", "  Yellow lines: items you have to bring yourself.");
        return text;
    }

    /// <summary>The note under the table is one clipped line: all of it is in the tooltip.</summary>
    void SetMasteryNote(string text) => _masteryNote.Text = _masteryNote.TooltipText = text;

    /// <summary>This page's lane list shows the same as the step form's, which is the one a new step is read from.</summary>
    void MirrorMasteryLanes()
    {
        if (_masteryLanePick.ItemCount != _lanePick.ItemCount)
        {
            _masteryLanePick.Clear();
            for (int i = 0; i < _lanePick.ItemCount; i++) _masteryLanePick.AddItem(_lanePick.GetItemText(i));
        }
        _masteryLanePick.Visible = _lanePick.Visible;
        if (_lanePick.Selected >= 0) _masteryLanePick.Select(_lanePick.Selected);
    }

    void AddMastery()
    {
        // Work the plan out again at this very moment: the task, the bank or the queue may have changed since it was drawn.
        _masteryShown = "";
        ReplanMastery();
        List<Step> steps = _masteryPlan == null ? new() : MasteryPlanner.Steps(_masteryPlan, NewLane);
        if (steps.Count == 0)
        {
            Say(_masteryPlan?.Problem is { Length: > 0 } why ? why : Lang.T("window.there_nothing_add", "There is nothing to add."));
            return;
        }
        int added = steps.Count;
        Step last = steps[^1];
        PutNew(steps);
        Say(Lang.P("mastery_plan.added", added, "Step {number} added: {name}, {goal}.", "Plan added, {count} steps. The last is step {number}: {name}, {goal}.",
            ("number", Queue.NumberOf(last)), ("name", Queue.Shown(last)), ("goal", last.Goal)));
        _masteryShown = "";
        ReplanMastery();   // what was just added now counts as "will be made"
    }

    // ---------------------------------------------------------------- for tests

    /// <summary>For tests: open the page, choose a task (and a way) and return the plan it shows.</summary>
    public MasteryPlan? PlanMastery(string taskId, string? targetId = null)
    {
        _masteryMode.ButtonPressed = true;
        ReplanMastery();
        if (!_masteryPick.Select(taskId)) return null;
        _masteryShown = "";
        ReplanMastery();
        if (targetId != null)
        {
            if (!_masteryWay.Select(targetId)) return null;
            _masteryShown = "";
            ReplanMastery();
        }
        return _masteryPlan;
    }

    /// <summary>For tests: "gather everything new" as ticked or not.</summary>
    public void TickMasteryAll(bool on) => _masteryAll.ButtonPressed = on;
    /// <summary>For tests: press "Add these steps to the queue".</summary>
    public void PressAddMastery() => AddMastery();
    public int MasteryRows => _masteryTable.GetRoot()?.GetChildCount() ?? 0;
    public string MasteryNote => _masteryNote.Text;
    public bool MasteryCanAdd => !_masteryAdd.Disabled;
}
