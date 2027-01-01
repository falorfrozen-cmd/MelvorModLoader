using System;
using System.Collections.Generic;
using System.Linq;
using CheatMenu;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.Toolbelt;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using Godot;

namespace ActionQueue;

/// <summary>
/// 0.21.0 (boboteatea on Nexus, designed with Codex and Gemini): the step list takes several steps at once. Ctrl and
/// Shift select more; drag moves them (between two steps, or onto a lane's heading); Remove, Move up/down, Lane, Copy,
/// Paste, Duplicate and "Save selected" work on all of them; Edit and "Run from here" on one. Each row shows its skill's
/// picture, and the Time column how long a step still needs. A step that may run short of materials says so.
/// </summary>
public sealed partial class QueueWindow
{
    // ---------------------------------------------------------------- what is selected

    /// <summary>The rows the player picked, as steps, in list order. (A Tree in Multi mode selects cells: a row counts when any of its cells is.)</summary>
    List<Step> SelectedSteps()
    {
        var steps = new List<Step>();
        foreach (TreeItem row in StepRows())
            if (StepOf(row) is { } step && Enumerable.Range(0, _table.Columns).Any(row.IsSelected)) steps.Add(step);
        return steps;
    }

    /// <summary>The metadata of a row that shows one of a loop's own steps (its loop's place in column 1, its own in 2).</summary>
    const int InnerRow = -3;   // (-1: a lane's heading, -2: the empty list's guide lines)
    static bool IsInner(TreeItem row) => (int)row.GetMetadata(0) == InnerRow;

    /// <summary>The loop and the step a loop's row shows, while both are still there.</summary>
    (Step Loop, Step Step)? InnerOf(TreeItem row)
    {
        if (!IsInner(row)) return null;
        int at = (int)row.GetMetadata(1), j = (int)row.GetMetadata(2);
        if (at < 0 || at >= _painted.Count || !Queue.Steps.Contains(_painted[at]) || _painted[at].Inner is not { } inner || j < 0 || j >= inner.Count) return null;
        return (_painted[at], inner[j]);
    }

    /// <summary>
    /// A loop's own steps that are selected (those of one loop, the first one's), in their order; null when a step of
    /// the queue is selected too or none of a loop's are.
    /// </summary>
    (Step Loop, List<Step> Steps)? SelectedInner()
    {
        Step? loop = null;
        var steps = new List<Step>();
        foreach (TreeItem row in AllRows())
        {
            if (!Enumerable.Range(0, _table.Columns).Any(row.IsSelected)) continue;
            if ((int)row.GetMetadata(0) >= 0) return null;
            if (InnerOf(row) is not { } pair) continue;
            loop ??= pair.Loop;
            if (pair.Loop == loop) steps.Add(pair.Step);
        }
        return loop == null ? null : (loop, steps);
    }

    /// <summary>The loop whose steps are all that is selected, and those steps in order, whether it runs or not (null: something else is).</summary>
    (Step Loop, List<Step> Steps)? SelectedOfLoop()
    {
        if (SelectedInner() is { Steps.Count: > 0 } inner) return inner;
        List<Step> steps = SelectedSteps();
        return steps.Count > 0 && Queue.OwnerOf(steps[0]) is { } loop && steps.All(s => Queue.OwnerOf(s) == loop) ? (loop, steps) : null;
    }

    /// <summary>
    /// These of a loop's own steps selected, the others not, the loop opened to show them. With <paramref name="open"/>
    /// false (the list painted again) the same ones only, nothing opened or unselected.
    /// </summary>
    void SelectInner(Step loop, IReadOnlyCollection<Step> steps, bool open = true)
    {
        if (open)
        {
            _table.DeselectAll();
            _openLoops.Add(loop);   // (it stays open when the list is painted again)
        }
        _syncingRows = true;
        foreach (TreeItem row in AllRows())
            if (InnerOf(row) is { } pair && pair.Loop == loop && steps.Contains(pair.Step))
            {
                if (open) row.GetParent().Collapsed = false;
                for (int c = 0; c < _table.Columns; c++) row.Select(c);
            }
        _syncingRows = false;
        PaintLaneButton();
    }

    /// <summary>The steps as the list was last painted (rows keep their place in it).</summary>
    List<Step> _painted = new();

    /// <summary>The step a row shows, as long as it is still in the queue (a drag can outlive a change of the queue).</summary>
    Step? StepOf(TreeItem row)
    {
        int at = (int)row.GetMetadata(0);
        return at >= 0 && at < _painted.Count && Queue.Steps.Contains(_painted[at]) ? _painted[at] : null;
    }

    /// <summary>
    /// The step that has the focus (the last one clicked) when it is selected, else the first selected one, else none.
    /// Edit, "Run from here" and the lane button act on it.
    /// </summary>
    int SelectedIndex()
    {
        if (_table.GetSelected() is { } focus && (int)focus.GetMetadata(0) is int at && at >= 0)
            for (int c = 0; c < _table.Columns; c++)
                if (focus.IsSelected(c)) return at < _painted.Count ? Queue.Steps.IndexOf(_painted[at]) : -1;   // (a loop may have opened or closed above it since)
        List<Step> all = SelectedSteps();
        return all.Count == 0 ? -1 : Queue.Steps.IndexOf(all[0]);
    }

    /// <summary>Scrolls the list to a step's row (0.25.2: the step opened for editing stays in view).</summary>
    void ScrollToStep(Step step)
    {
        if (!GodotObject.IsInstanceValid(_table)) return;
        int index = Queue.Steps.IndexOf(step);
        if (StepRows().FirstOrDefault(r => (int)r.GetMetadata(0) == index) is { } row) _table.ScrollToItem(row);
    }

    /// <summary>One step selected and focused, the others not.</summary>
    void SelectRow(int index)
    {
        TreeItem? row = StepRows().FirstOrDefault(r => (int)r.GetMetadata(0) == index);
        _table.DeselectAll();
        if (row != null)
        {
            _syncingRows = true;
            _table.SetSelected(row, 1);
            for (int c = 0; c < _table.Columns; c++) row.Select(c);
            _syncingRows = false;
            _table.ScrollToItem(row);
        }
        PaintLaneButton();
    }

    /// <summary>These steps selected (the first one focused), the others not.</summary>
    void SelectSteps(IReadOnlyList<Step> steps)
    {
        if (steps.Count == 0) { _table.DeselectAll(); PaintLaneButton(); return; }
        SelectRow(Queue.Steps.IndexOf(steps[0]));
        _syncingRows = true;
        foreach (TreeItem row in StepRows())
            if (StepOf(row) is { } step && steps.Contains(step))
                for (int c = 0; c < _table.Columns; c++) row.Select(c);
        _syncingRows = false;
        PaintLaneButton();
    }

    /// <summary>
    /// After the list is painted again: the same steps selected, the first one focused, without scrolling (the list is
    /// painted twice a second while the queue runs; a scroll to the selection each time would fight the player's own).
    /// </summary>
    void RestoreSelection(IReadOnlyList<Step> steps)
    {
        var rows = StepRows().ToList();
        TreeItem? RowOf(Step s) => rows.FirstOrDefault(r => StepOf(r) == s);
        _syncingRows = true;
        foreach (Step s in steps)   // (in a Tree's Multi mode the first row selected becomes the focus)
            if (RowOf(s) is { } row)
                for (int c = 0; c < _table.Columns; c++) row.Select(c);
        _syncingRows = false;
        PaintLaneButton();
    }

    bool _syncingRows;
    /// <summary>The rows the last click changed: whether any of their cells was selected, and whether any was unselected.</summary>
    readonly Dictionary<TreeItem, (bool On, bool Off)> _rowsTouched = new();
    /// <summary>Whether Ctrl (or Cmd) was held on the last click in the list.</summary>
    bool _ctrlClick;

    /// <summary>
    /// A cell was selected or unselected: once the click is over, its whole row follows it (Gemini: Multi mode is per
    /// cell). The focused cell decides for its row, so a Ctrl+click on a selected row unselects all of it.
    /// </summary>
    void CellSelected(TreeItem item, long column, bool selected)
    {
        if (_syncingRows) return;
        bool first = _rowsTouched.Count == 0;
        _rowsTouched.TryGetValue(item, out var seen);
        _rowsTouched[item] = (seen.On || selected, seen.Off || !selected);
        if (first) Callable.From(SyncRows).CallDeferred();
    }

    void SyncRows()
    {
        _syncingRows = true;
        TreeItem? focus = _table.GetSelected();
        int focusColumn = _table.GetSelectedColumn();
        foreach ((TreeItem row, var seen) in _rowsTouched)
        {
            if (!GodotObject.IsInstanceValid(row)) continue;
            // A cell selected: the row is. Ctrl+click on a selected row only unselects (all of it). A plain click on the
            // focused row keeps it, though the Tree unselected its other cells.
            bool on = ((int)row.GetMetadata(0) >= 0 || IsInner(row))
                && (seen.On || !_ctrlClick && row == focus && focusColumn >= 0 && row.IsSelected(focusColumn));
            for (int c = 0; c < _table.Columns; c++) { if (on) row.Select(c); else row.Deselect(c); }
        }
        _rowsTouched.Clear();
        _syncingRows = false;
        PaintLaneButton();
    }

    // ---------------------------------------------------------------- mouse and keys on the list

    /// <summary>A press on a row that is one of several selected: kept for a drag; let go without dragging, that row alone is selected.</summary>
    TreeItem? _pressedInGroup;

    void ListInput(InputEvent e)
    {
        if (e is InputEventMouseButton { Pressed: true } click) _ctrlClick = click.CtrlPressed || click.MetaPressed;
        if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } rightOn && _table.GetItemAtPosition(rightOn.Position) is { } innerRow && InnerOf(innerRow) is { } pair)
        {
            // A loop's own step: its own menu (edit, copy, move, take out of the loop, remove).
            if (!Enumerable.Range(0, _table.Columns).Any(innerRow.IsSelected)) SelectInner(pair.Loop, new[] { pair.Step });
            _innerMenu.SetItemDisabled(_innerMenu.GetItemIndex(InnerPaste), s_clipboard.Count == 0);
            _innerMenu.Popup(new Rect2I((Vector2I)(_table.GetScreenPosition() + rightOn.Position), Vector2I.Zero));
            _table.AcceptEvent();
            return;
        }
        // A loop's own step that is one of several selected: the group is kept for a drag, as with the queue's steps below.
        if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, CtrlPressed: false, ShiftPressed: false, MetaPressed: false } innerPress
            && _table.GetItemAtPosition(innerPress.Position) is { } groupRow && InnerOf(groupRow) is { } grouped
            && SelectedInner() is { Steps.Count: > 1 } group && group.Loop == grouped.Loop && group.Steps.Contains(grouped.Step))
        {
            _pressedInGroup = groupRow;
            _table.AcceptEvent();
            return;
        }
        if (e is InputEventMouseButton { Pressed: true } press && _table.GetItemAtPosition(press.Position) is { } row && (int)row.GetMetadata(0) is int at && at >= 0)
        {
            bool selected = Enumerable.Range(0, _table.Columns).Any(row.IsSelected);
            // (0.25.2) a double-click on a step opens it in the form above, as Edit does
            if (press.ButtonIndex == MouseButton.Left && press.DoubleClick && !press.CtrlPressed && !press.ShiftPressed && !press.MetaPressed)
            {
                _pressedInGroup = null;
                SelectRow(at);
                EditSelected();
                _table.AcceptEvent();
                return;
            }
            if (press.ButtonIndex == MouseButton.Right)
            {
                // Right-click: a selected row keeps the group; another row becomes the one selected (Gemini).
                if (!selected) SelectRow(at);
                PaintStepMenu();
                _stepMenu.Popup(new Rect2I((Vector2I)(_table.GetScreenPosition() + press.Position), Vector2I.Zero));
                _table.AcceptEvent();
                return;
            }
            if (press.ButtonIndex == MouseButton.Left && !press.CtrlPressed && !press.ShiftPressed && !press.MetaPressed && selected && SelectedSteps().Count > 1)
            {
                _pressedInGroup = row;
                _table.AcceptEvent();   // (the Tree would unselect the others before a drag could take them along)
                return;
            }
        }
        if (e is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } && _pressedInGroup is { } pressed)
        {
            _pressedInGroup = null;
            if (_dragSteps != null || _dragInner != null || !GodotObject.IsInstanceValid(pressed)) return;
            if ((int)pressed.GetMetadata(0) is int one && one >= 0) SelectRow(one);
            else if (InnerOf(pressed) is { } alone) SelectInner(alone.Loop, new[] { alone.Step });
            return;
        }
        if (e is InputEventKey { Pressed: true, Echo: false } key && (key.CtrlPressed || key.MetaPressed))
        {
            switch (key.Keycode)
            {
                case Key.C: CopySelected(); break;
                case Key.V: PasteAfterSelected(); break;
                case Key.D: DuplicateSelected(); break;
                default: return;
            }
            _table.AcceptEvent();
        }
    }

    const int MenuRunFrom = 0, MenuEdit = 1, MenuCopy = 2, MenuPaste = 3, MenuDuplicate = 4, MenuSaveSelected = 5, MenuRemove = 6, MenuMoveTop = 7, MenuLoop = 8, MenuUngroup = 9, MenuAddToLoop = 10, MenuIntoLoop = 11;

    PopupMenu _innerMenu = null!;
    const int InnerEdit = 0, InnerUp = 1, InnerDown = 2, InnerOut = 3, InnerRemove = 4, InnerAdd = 5, InnerCopy = 6, InnerPaste = 7, InnerDuplicate = 8;

    /// <summary>"Move into a loop": the loops the selected steps can go into, in the menu's order.</summary>
    PopupMenu _loopMenu = null!;
    readonly List<Step> _loopChoices = new();

    /// <summary>The right-click menu of a loop's own steps.</summary>
    void BuildInnerMenu()
    {
        _innerMenu.AddItem(Lang.T("window.edit", "Edit"), InnerEdit);
        _innerMenu.AddItem(Lang.T("window.menu.add_after_in_loop", "Add new steps after this one..."), InnerAdd);
        _innerMenu.AddSeparator();
        _innerMenu.AddItem(Lang.T("window.menu.copy", "Copy  (Ctrl+C)"), InnerCopy);
        _innerMenu.AddItem(Lang.T("window.menu.paste", "Paste after the selection  (Ctrl+V)"), InnerPaste);
        _innerMenu.AddItem(Lang.T("window.menu.duplicate", "Duplicate  (Ctrl+D)"), InnerDuplicate);
        _innerMenu.AddSeparator();
        _innerMenu.AddItem(Lang.T("window.move_up", "Move up"), InnerUp);
        _innerMenu.AddItem(Lang.T("window.move_down", "Move down"), InnerDown);
        _innerMenu.AddSeparator();
        _innerMenu.AddItem(Lang.T("window.menu.out_of_loop", "Take out of the loop"), InnerOut);
        _innerMenu.AddItem(Lang.T("window.remove", "Remove"), InnerRemove);
        _innerMenu.IdPressed += id =>
        {
            switch ((int)id)
            {
                case InnerEdit: EditSelected(); break;
                case InnerAdd: if (SelectedInner() is { Steps.Count: > 0 } on) StartAddToLoop(on.Loop, on.Steps[^1]); break;
                case InnerCopy: CopySelected(); break;
                case InnerPaste: PasteAfterSelected(); break;
                case InnerDuplicate: DuplicateSelected(); break;
                case InnerUp: MoveSelected(-1); break;
                case InnerDown: MoveSelected(1); break;
                case InnerOut: TakeOutOfLoop(); break;
                case InnerRemove: RemoveSelected(); break;
            }
        };
    }

    /// <summary>The selected steps of a loop go back in the list, right after the loop.</summary>
    void TakeOutOfLoop()
    {
        if (SelectedInner() is not { } sel) return;
        List<Step> moved = Queue.MoveOutOfLoop(sel.Loop, sel.Steps, sel.Loop, after: true);
        if (moved.Count == 0) { Say(Lang.T("window.loop_busy", "The loop is running: pause the queue first.")); return; }
        SelectSteps(moved);
        Say(Lang.P("window.out_of_loop", moved.Count, "Took {count} step out of the loop.", "Took {count} steps out of the loop."));
    }

    void BuildStepMenu()
    {
        _stepMenu.AddItem(Lang.T("window.run_from_here", "Run from here"), MenuRunFrom);
        _stepMenu.AddItem(Lang.T("window.edit", "Edit"), MenuEdit);
        _stepMenu.AddItem(Lang.T("window.menu.move_top", "Move to top"), MenuMoveTop);
        _stepMenu.AddSeparator();
        _stepMenu.AddItem(Lang.T("window.menu.copy", "Copy  (Ctrl+C)"), MenuCopy);
        _stepMenu.AddItem(Lang.T("window.menu.paste", "Paste after the selection  (Ctrl+V)"), MenuPaste);
        _stepMenu.AddItem(Lang.T("window.menu.duplicate", "Duplicate  (Ctrl+D)"), MenuDuplicate);
        _stepMenu.AddSeparator();
        _stepMenu.AddItem(Lang.T("window.menu.save_selected", "Save selected as a queue..."), MenuSaveSelected);
        _stepMenu.AddItem(Lang.T("window.menu.loop", "Loop selected until..."), MenuLoop);
        _stepMenu.AddItem(Lang.T("window.menu.add_to_loop", "Add new steps to this loop..."), MenuAddToLoop);
        _loopMenu = new PopupMenu { Theme = s_theme };
        _loopMenu.IndexPressed += i => { if (i >= 0 && i < _loopChoices.Count) MoveSelectedIntoLoop(_loopChoices[(int)i]); };
        _stepMenu.AddSubmenuNodeItem(Lang.T("window.menu.into_loop", "Move into a loop"), _loopMenu, MenuIntoLoop);
        _stepMenu.AddItem(Lang.T("window.menu.ungroup", "Ungroup loop"), MenuUngroup);
        _stepMenu.AddItem(Lang.T("window.remove", "Remove"), MenuRemove);
        _stepMenu.IdPressed += id =>
        {
            switch ((int)id)
            {
                case MenuRunFrom: RunFromSelected(); break;
                case MenuEdit: EditSelected(); break;
                case MenuMoveTop: MoveSelectedToTop(); break;
                case MenuCopy: CopySelected(); break;
                case MenuPaste: PasteAfterSelected(); break;
                case MenuDuplicate: DuplicateSelected(); break;
                case MenuSaveSelected: StartSaveSelected(); break;
                case MenuRemove: RemoveSelected(); break;
                case MenuLoop: StartLoop(); break;
                case MenuUngroup: UngroupSelected(); break;
                case MenuAddToLoop: if (SelectedSteps() is [var one] && (one.IsLoop ? one : Queue.OwnerOf(one)) is { } loop) StartAddToLoop(loop, one.IsLoop ? null : one); break;
            }
        };
    }

    /// <summary>What the right-click menu offers for the selection: one step to edit or run from, a clipboard to paste.</summary>
    void PaintStepMenu()
    {
        int count = SelectedSteps().Count;
        void Enable(int id, bool on) { int i = _stepMenu.GetItemIndex(id); if (i >= 0) _stepMenu.SetItemDisabled(i, !on); }
        Enable(MenuRunFrom, count == 1);
        Enable(MenuEdit, count == 1);
        Enable(MenuPaste, s_clipboard.Count > 0);
        Enable(MenuMoveTop, Queue.TopAnchor(SelectedSteps()) != null);
        Enable(MenuLoop, count > 0 && SelectedSteps().All(s => !s.IsLoop && !s.IsMember));
        Enable(MenuUngroup, count == 1 && SelectedSteps()[0] is { IsLoop: true } loop && !(Queue.Running && loop.Run == RunState.Running));
        bool member = count == 1 && SelectedSteps()[0].IsMember;
        Enable(MenuAddToLoop, count == 1 && (member || Queue.LoopTakes(SelectedSteps()[0])));
        _stepMenu.SetItemText(_stepMenu.GetItemIndex(MenuAddToLoop), member ? Lang.T("window.menu.add_after_in_loop", "Add new steps after this one...") : Lang.T("window.menu.add_to_loop", "Add new steps to this loop..."));
        _loopChoices.Clear();
        _loopChoices.AddRange(Queue.Steps.Where(Queue.LoopTakes));
        _loopMenu.Clear();
        foreach (Step choice in _loopChoices)
            _loopMenu.AddItem(Lang.F("window.menu.loop_choice", "Step {number}: {name}, {goal}", ("number", Queue.NumberOf(choice)), ("name", Queue.Shown(choice)), ("goal", choice.Goal)));
        Enable(MenuIntoLoop, _loopChoices.Count > 0 && count > 0 && SelectedSteps().All(s => !s.IsLoop && !s.IsMember));
        int remove = _stepMenu.GetItemIndex(MenuRemove);
        if (remove >= 0) _stepMenu.SetItemText(remove, count > 1 ? Lang.F("window.remove_n", "Remove ({count})", ("count", count)) : Lang.T("window.remove", "Remove"));
    }

    // ---------------------------------------------------------------- loops

    /// <summary>The form set to "Loop until", for the steps selected in the list (they stay selected).</summary>
    void StartLoop()
    {
        int count = SelectedSteps().Count;
        if (_editing != null || _addInto != null) EndEdit();
        ShowStepForm();
        _skillPick.Select(LoopAt);
        _skillPick.EmitSignal(OptionButton.SignalName.ItemSelected, LoopAt);
        Say(Lang.P("window.loop_choose_goal", count, "Choose how long to loop the selected step, then press Add.", "Choose how long to loop the {count} selected steps, then press Add."));
    }

    void MoveSelectedIntoLoop(Step loop) => PutInLoop(SelectedSteps(), loop, null, after: true);

    /// <summary>Steps of the list go into a loop, before or after one of its steps (null: to its end), and stay selected there.</summary>
    void PutInLoop(IEnumerable<Step> steps, Step loop, Step? anchor, bool after)
    {
        var mine = steps.Where(Queue.Steps.Contains).ToList();
        List<Step> put = Queue.MoveIntoLoop(mine, loop, anchor, after);
        RepaintIfWaiting();
        Say(put.Count > 0 ? Lang.P("window.into_loop", mine.Count, "Put {count} step in the loop.", "Put {count} steps in the loop.")
            : Lang.T("window.into_loop_no", "These steps cannot go in the loop (a loop, or a step at work, is among them)."));
        if (put.Count > 0) ShowInLoop(loop, put);
    }

    void UngroupSelected()
    {
        if (SelectedSteps() is not [{ IsLoop: true } loop]) return;
        if (_editing == loop) EndEdit();
        Queue.Unwrap(loop, out string message);
        Say(message);
    }

    // ---------------------------------------------------------------- remove, move, lane

    void RemoveSelected()
    {
        if (SelectedInner() is { } sel)
        {
            if (_editing != null && sel.Steps.Contains(_editing)) EndEdit();
            int gone = Queue.RemoveInner(sel.Loop, sel.Steps);
            Say(gone == 0 ? Lang.T("window.loop_busy", "The loop is running: pause the queue first.")
                : Lang.P("window.removed_from_loop", gone, "Removed {count} step from the loop.", "Removed {count} steps from the loop."));
            return;
        }
        List<Step> steps = SelectedSteps();
        if (steps.Count == 0) { Say(Lang.T("window.select_step_first", "Select a step first.")); return; }
        if (steps.Count == 1) { Queue.RemoveAt(Queue.Steps.IndexOf(steps[0])); return; }
        int removed = Queue.RemoveSteps(steps);
        Say(Lang.P("window.removed_steps", removed, "Removed {count} step.", "Removed {count} steps."));
    }

    /// <summary>Move up / down: one step as before; several move together, past the step before (or after) them in their lane.</summary>
    void MoveSelected(int by)
    {
        if (SelectedInner() is { } sel)
        {
            if (Queue.ShiftInner(sel.Loop, sel.Steps, by)) SelectInner(sel.Loop, sel.Steps);
            return;
        }
        List<Step> steps = SelectedSteps();
        if (steps.Count <= 1)
        {
            int index = SelectedIndex();
            int to = index < 0 ? -1 : Queue.MoveTo(index, by);   // in lanes it may jump over the steps of other lanes
            if (to >= 0) SelectRow(to);
            return;
        }
        List<int> lanes = steps.Select(s => Math.Clamp(s.Lane, 1, Queue.MaxLanes)).Distinct().ToList();
        if (lanes.Count > 1) { Say(Lang.T("window.move_one_lane", "Select steps of one lane to move them together.")); return; }
        if (Queue.ShiftSteps(steps, by)) SelectSteps(steps);
    }

    /// <summary>"Move to top" (0.25.0, right-click): the selected steps, in their order, go first in their lane. Nothing is stopped.</summary>
    void MoveSelectedToTop()
    {
        List<Step> steps = SelectedSteps();
        if (steps.Count == 0) { Say(Lang.T("window.select_step_first", "Select a step first.")); return; }
        if (steps.Select(s => Math.Clamp(s.Lane, 1, Queue.MaxLanes)).Distinct().Count() > 1) { Say(Lang.T("window.move_one_lane", "Select steps of one lane to move them together.")); return; }
        if (Queue.TopAnchor(steps) is not { } anchor) return;   // (already at the top)
        if (Queue.MoveSteps(steps, anchor, after: false)) SelectSteps(steps);
    }

    void NextLane()
    {
        List<Step> steps = SelectedSteps();
        int index = SelectedIndex();
        if (index < 0 || index >= Queue.Steps.Count || steps.Count == 0) { Say(Lang.T("window.select_step_first", "Select a step first.")); return; }
        int lane = Math.Clamp(Queue.Steps[index].Lane, 1, Queue.MaxLanes) % LanesOffered() + 1;
        if (steps.Count == 1)
        {
            while (Queue.Steps[index].IsMember && index > 0) index--;   // (a step of a running loop goes with its loop)
            Queue.SetLane(index, lane);
            Say(Lang.F("window.step_now_lane", "Step {number} is now in lane {lane}.", ("number", Queue.NumberOf(Queue.Steps[index])), ("lane", lane)));
            SelectRow(Queue.Steps.IndexOf(steps[0]));
            return;
        }
        // Several: they go to the end of that lane together, in their order.
        Queue.MoveSteps(steps, null, after: true, lane: lane);
        Say(Lang.F("window.steps_now_lane", "{count} steps are now in lane {lane}.", ("count", steps.Count), ("lane", lane)));
        SelectSteps(steps);
    }

    // ---------------------------------------------------------------- copy, paste, duplicate

    /// <summary>Copied steps (what they are, not how far they got), kept while the game runs, for any character.</summary>
    static List<Step> s_clipboard = new();

    void CopySelected()
    {
        var own = SelectedInner();
        List<Step> steps = own?.Steps ?? SelectedSteps();
        if (steps.Count == 0) { Say(Lang.T("window.select_step_first", "Select a step first.")); return; }
        s_clipboard = own != null ? steps.Select(Queue.CopyOf).ToList() : Queue.CopiesOf(steps);
        Say(Lang.P("window.copied", s_clipboard.Count, "Copied {count} step: Paste puts it after the selected step.", "Copied {count} steps: Paste puts them after the selected step."));
    }

    void PasteAfterSelected()
    {
        if (s_clipboard.Count == 0) { Say(Lang.T("window.nothing_copied", "Nothing is copied yet: select steps and press Copy (Ctrl+C) first.")); return; }
        // After a loop's step: into that loop (a copied loop cannot go in one, so it goes after it).
        // After the last selected step (the list's order), in its lane; with nothing selected, where new steps go (the end,
        // or the top with "Add at the top") in the lane chosen for new steps.
        var own = SelectedOfLoop();
        Step? after = own?.Loop ?? SelectedSteps().OrderBy(s => Queue.Steps.IndexOf(s)).LastOrDefault();
        int lane = after != null ? Math.Clamp(after.Lane, 1, Queue.MaxLanes) : NewLane;
        List<Step> pasted = s_clipboard.Select(Queue.CopyOf).ToList();
        foreach (Step s in pasted) s.Lane = lane;
        if (own is { } into && Queue.AddInner(into.Loop, pasted, into.Steps[^1])) ShowInLoop(into.Loop, pasted);
        else
        {
            Queue.InsertSteps(after != null ? Queue.Steps.IndexOf(after) + 1 : NewIndex(lane), pasted);
            SelectSteps(pasted);
        }
        Say(Lang.P("window.pasted", pasted.Count, "Pasted {count} step.", "Pasted {count} steps."));
    }

    void DuplicateSelected()
    {
        List<Step> copies;
        if (SelectedOfLoop() is { } own)
        {
            // A loop's steps: the copies go into the loop too.
            copies = own.Steps.Select(Queue.CopyOf).ToList();
            Queue.AddInner(own.Loop, copies, own.Steps[^1]);
            ShowInLoop(own.Loop, copies);
        }
        else
        {
            List<Step> steps = SelectedSteps();
            if (steps.Count == 0) { Say(Lang.T("window.select_step_first", "Select a step first.")); return; }
            List<Step> ordered = steps.OrderBy(s => Queue.Steps.IndexOf(s)).ToList();
            copies = Queue.CopiesOf(ordered);   // (each keeps its own lane)
            Queue.InsertSteps(Queue.Steps.IndexOf(ordered[^1]) + 1, copies);
            SelectSteps(copies);
        }
        Say(Lang.P("window.duplicated", copies.Count, "Duplicated {count} step.", "Duplicated {count} steps."));
    }

    // ---------------------------------------------------------------- save selected

    /// <summary>The right-click "Save selected as a queue...": the Saved queues face, with the name box ready.</summary>
    void StartSaveSelected()
    {
        int count = SelectedSteps().Count;
        if (count == 0) { Say(Lang.T("window.select_step_first", "Select a step first.")); return; }
        _savedMode.ButtonPressed = true;
        _saveSelectedNext = true;
        _presetName.GrabFocus();
        _presetName.SelectAll();
        Say(Lang.P("window.type_name_save_selected", count, "Type a name and press \"Save selected\" ({count} step).", "Type a name and press \"Save selected\" ({count} steps)."));
    }

    /// <summary>After "Save selected as a queue...": Enter in the name box saves the selection, not the whole queue.</summary>
    bool _saveSelectedNext;

    void SaveSelectedNamed()
    {
        _saveSelectedNext = false;
        Queue.SaveSelected(_presetName.Text, SelectedSteps(), out string message);
        Say(message);
        if (_savedForm.Visible) PaintSaved();
    }

    // ---------------------------------------------------------------- drag to move

    /// <summary>The steps being dragged (null while no drag of steps is under way).</summary>
    List<Step>? _dragSteps;
    /// <summary>A repaint that waited for the drag to end (the list is not rebuilt under the mouse).</summary>
    bool _repaintLater;

    /// <summary>A loop's own steps being dragged, and their loop (null while none are).</summary>
    (Step Loop, List<Step> Steps)? _dragInner;

    Variant DragData(Vector2 at)
    {
        _dragInner = null;
        if (_table.GetItemAtPosition(at) is { } innerRow && InnerOf(innerRow) is { } pair)
        {
            if (!Enumerable.Range(0, _table.Columns).Any(innerRow.IsSelected)) SelectInner(pair.Loop, new[] { pair.Step });
            if (SelectedInner() is not { } sel || sel.Loop != pair.Loop) return default;
            _dragInner = sel;
            _pressedInGroup = null;
            var innerLabel = new Label { Text = sel.Steps.Count == 1 ? Queue.Shown(sel.Steps[0]) : Lang.F("window.drag_steps", "{count} steps", ("count", sel.Steps.Count)), Theme = s_theme };
            innerLabel.AddThemeColorOverride("font_color", Style.Accent);
            _table.SetDragPreview(innerLabel);
            return Variant.From(DragKind);
        }
        if (_table.GetItemAtPosition(at) is not { } row || StepOf(row) is not { } under) return default;
        if (!Enumerable.Range(0, _table.Columns).Any(row.IsSelected)) SelectRow(Queue.Steps.IndexOf(under));
        List<Step> steps = SelectedSteps();
        if (steps.Count == 0) return default;
        _dragSteps = steps;
        _pressedInGroup = null;
        var label = new Label
        {
            Text = steps.Count == 1 ? Queue.Shown(steps[0]) : Lang.F("window.drag_steps", "{count} steps", ("count", steps.Count)),
            Theme = s_theme,
        };
        label.AddThemeColorOverride("font_color", Style.Accent);
        _table.SetDragPreview(label);
        return Variant.From(DragKind);
    }

    const string DragKind = "ActionQueue:steps";

    bool CanDrop(Vector2 at, Variant data)
    {
        if (data.VariantType != Variant.Type.String || data.AsString() != DragKind || _dragSteps == null && _dragInner == null) return false;
        // Between two steps a line shows where they go; on a lane's heading the whole heading lights up (to that lane).
        bool heading = _table.GetItemAtPosition(at) is { } row && (int)row.GetMetadata(0) == -1;   // (-2: the empty list's guide lines)
        _table.DropModeFlags = (int)(heading ? Tree.DropModeFlagsEnum.OnItem : Tree.DropModeFlagsEnum.Inbetween);
        return true;
    }

    void Drop(Vector2 at, Variant data)
    {
        List<Step>? steps = _dragSteps;
        _dragSteps = null;
        var inner = _dragInner;
        _dragInner = null;
        // (the section first: with the drop mode reset the Tree would count other parts of the row than the line showed)
        TreeItem? row = _table.GetItemAtPosition(at);
        int section = _table.GetDropSectionAtPosition(at);
        _table.DropModeFlags = (int)Tree.DropModeFlagsEnum.Disabled;
        if (inner is { } dragged && data.VariantType == Variant.Type.String && data.AsString() == DragKind)
        {
            DropInner(dragged.Loop, dragged.Steps, row, section);
            RepaintIfWaiting();
            return;
        }
        // Steps of the list dropped between a loop's own steps go into that loop.
        if (steps != null && row != null && InnerOf(row) is { } into && data.VariantType == Variant.Type.String && data.AsString() == DragKind)
        {
            PutInLoop(steps, into.Loop, into.Step, after: section > 0);
            return;
        }
        if (steps == null || data.VariantType != Variant.Type.String || data.AsString() != DragKind) { RepaintIfWaiting(); return; }
        steps = steps.Where(Queue.Steps.Contains).ToList();
        bool laneMode = Queue.LaneMode;
        bool moved = false;
        if (steps.Count == 0) { }
        else if (row == null)
        {
            // below the last row: to the end (with lanes, of the last lane shown)
            int? last = laneMode ? Queue.Steps.Select(s => Math.Clamp(s.Lane, 1, Queue.MaxLanes)).Max() : null;
            moved = Queue.MoveSteps(steps, null, after: true, lane: last);
        }
        else if ((int)row.GetMetadata(0) == -1)
            moved = Queue.MoveSteps(steps, null, after: true, lane: (int)row.GetMetadata(1));   // a lane's heading: to the end of that lane
        else if (StepOf(row) is { } anchor)
            moved = Queue.MoveSteps(steps, anchor, after: section > 0, lane: laneMode ? Math.Clamp(anchor.Lane, 1, Queue.MaxLanes) : null);
        RepaintIfWaiting();
        if (!moved) return;
        SelectSteps(steps);
        Say(Lang.P("window.moved_steps", steps.Count, "Moved {count} step.", "Moved {count} steps."));
    }

    /// <summary>A loop's own steps let go: between its other steps they move; between another loop's they go into that one;
    /// anywhere else in the list they leave the loop.</summary>
    void DropInner(Step loop, List<Step> steps, TreeItem? row, int section)
    {
        if (row != null && InnerOf(row) is { } on)
        {
            if (on.Loop != loop)
            {
                List<Step> mine = steps;
                if (!Queue.MoveToLoop(loop, mine, on.Loop, on.Step, after: section > 0)) return;
                ShowInLoop(on.Loop, mine);
                Say(Lang.P("window.into_loop", mine.Count, "Put {count} step in the loop.", "Put {count} steps in the loop."));
                return;
            }
            if (Queue.MoveInner(loop, steps, on.Step, after: section > 0)) SelectInner(loop, steps);
            return;
        }
        bool laneMode = Queue.LaneMode;
        List<Step> moved = row == null ? Queue.MoveOutOfLoop(loop, steps, null, after: true, lane: laneMode ? Queue.Steps.Select(s => Math.Clamp(s.Lane, 1, Queue.MaxLanes)).Max() : null)
            : (int)row.GetMetadata(0) == -1 ? Queue.MoveOutOfLoop(loop, steps, null, after: true, lane: (int)row.GetMetadata(1))
            : StepOf(row) is { } anchor ? Queue.MoveOutOfLoop(loop, steps, anchor, after: section > 0)
            : new List<Step>();
        if (moved.Count == 0) return;
        SelectSteps(moved);
        Say(Lang.P("window.out_of_loop", moved.Count, "Took {count} step out of the loop.", "Took {count} steps out of the loop."));
    }

    void RepaintIfWaiting()
    {
        if (!_repaintLater) return;
        _repaintLater = false;
        Repaint();
    }

    /// <summary>A drag let go outside the list (or with Esc): the list is repainted as it should have been meanwhile.</summary>
    void DragOver()
    {
        if (_dragSteps == null && _dragInner == null || _table.GetViewport()?.GuiIsDragging() == true) return;
        _dragSteps = null;
        _dragInner = null;
        _table.DropModeFlags = (int)Tree.DropModeFlagsEnum.Disabled;
        RepaintIfWaiting();
    }

    // ---------------------------------------------------------------- pictures

    /// <summary>
    /// The Goal column's text: a step that puts what it makes in the toolbelt starts with a mark, as the column cuts off the
    /// end of a long goal (where ", into the toolbelt as made" is) at the window's usual width (PR 27 review). The tooltip has it all.
    /// </summary>
    static string GoalCell(Step s) => s.ToToolbelt == true && !s.IsInstant ? Lang.F("window.goal_into_toolbelt", "[toolbelt] {goal}", ("goal", s.Goal)) : s.Goal;

    readonly Dictionary<string, Texture2D?> _icons = new();

    /// <summary>The picture in front of a step: its skill's (a fight: Combat's), or for a sale or an equip the item's.</summary>
    Texture2D? IconOf(Step step)
    {
        if (_game == null || step.IsSwitch || step.IsLoop) return null;
        string key = step.IsDo ? "do|" + step.TargetId : step.IsBuy ? "buy|" + step.TargetId : step.IsSell || step.IsEquip || step.IsUnequip ? "item|" + step.TargetId : "skill|" + step.Entity;
        if (_icons.TryGetValue(key, out Texture2D? known)) return known;
        Texture2D? icon = null;
        try
        {
            // a purchase: the item it gives, or the shop's own picture of it (an upgrade)
            if (step.IsDo) icon = AutoIcon(_game, step);
            else if (step.IsBuy)
                icon = Queue.PurchaseOf(_game, step.TargetId) is { } ware ? Queue.ProvidedItem(ware)?.Item.Icon ?? ware.Icon : null;
            else if (step.IsSell || step.IsEquip || step.IsUnequip)
                icon = _game.Data.GetDataRegistryOutput<Item>().GetAllObjects().FirstOrDefault(i => i.Id == step.TargetId)?.Icon;
            else if (_game.Entities.TryGetObjectById(step.Entity, out GameEntity? skill) && skill != null)
                icon = skill.Icon;
        }
        catch (Exception) { }
        return _icons[key] = icon;
    }

    // ---------------------------------------------------------------- "then equip it"

    /// <summary>
    /// Next to "only if": for a recipe whose product can be put on or into a toolbelt, an Equip step for it right after
    /// the new step (arrows, bolts, potions, oven mitts...). Food is left out (it needs the skill that eats it).
    /// </summary>
    readonly CheckBox _thenEquip = new() { Visible = false };

    /// <summary>What "then equip" would put on for the chosen recipe now (null: nothing, and the box is hidden).</summary>
    Step? ThenEquipStep() => _editing != null ? null : ThenEquipFor();

    /// <summary>The Equip step for what the chosen recipe makes (null: nothing to put on).</summary>
    Step? ThenEquipFor()
    {
        if (_game == null || Pseudo || _skillPick.Selected < 0 || _skillPick.Selected >= _skills.Count) return null;
        if (_mode.Visible && _mode.ButtonPressed) return null;   // (the anvil's way of making gives none of the product)
        if (_target.Selected is not { } chosen) return null;
        Item? item;
        try { item = Targets.Product(_skills[_skillPick.Selected].Action, chosen.Value); } catch { return null; }
        if (item == null) return null;
        // Bait (0.21.0, asked for on Nexus): the skill that fishes with it uses it next, as its own bait box does.
        if (item.Capabilities.TryGet<FishingBaitCapability>(out _)
            && Queue.BaitSkills(_game).FirstOrDefault(s => Queue.BaitSlot(_game, s.Id)?.BaitItems.Contains(item) == true) is { Id: not null } baitSkill)
            return new Step
            {
                Entity = Step.EquipEntity, TargetId = item.Id, Subject = Step.BaitSubject, Extra = baitSkill.Id, SubjectName = baitSkill.Name,
                Amount = 0, Name = $"Equip: {item.DisplayName.GetPluralText(1)}",
            };
        if (item.Capabilities.TryGet<ToolbeltCapability>(out var tool) && Queue.ToolbeltFor(_game, item, "") is { } belt)
            return new Step
            {
                Entity = Step.EquipEntity, TargetId = item.Id, Subject = tool.CanEquipQuantity ? Step.ToolbeltStack : Step.ToolbeltOne,
                Extra = belt.Entity.Id, SubjectName = belt.Entity.DisplayName.Text, Amount = 0, Name = $"Equip: {item.DisplayName.GetPluralText(1)}",
            };
        if (item.Capabilities.TryGet<GamesByMalcs.Melvor2.Components.Equipment.EquipmentCapability>(out var equip))
            return new Step
            {
                Entity = Step.EquipEntity, TargetId = item.Id, Subject = equip.CanEquipQuantity ? "stack" : "", Amount = 0,
                Name = $"Equip: {item.DisplayName.GetPluralText(1)}",
            };
        return null;
    }

    /// <summary>The item the box was last shown for: another one unticks it (it is never ticked by itself for another recipe).</summary>
    string _thenEquipFor = "";

    /// <summary>Shows the box (with what it will do) only when the chosen recipe makes something to put on.</summary>
    void PaintThenEquip()
    {
        // (editing a step: only the toolbelt's, which is the step's own setting, not a step of its own)
        Step? equip = _editing == null ? ThenEquipFor() : ThenEquipFor() is { IsToolbelt: true } own ? own : null;
        string key = equip == null ? "" : equip.TargetId;
        bool another = key != _thenEquipFor;
        if (another) { _thenEquipFor = key; _thenEquip.SetPressedNoSignal(false); }
        _thenEquip.Visible = equip != null;
        RefreshBeltKinds();
        if (another) TickPickedBeltBox();
        if (equip == null) return;
        bool locked = equip.IsToolbelt && _game != null && Queue.ToolLocked(_game, equip.TargetId);
        _thenEquip.RemoveThemeColorOverride("font_color");
        if (locked) _thenEquip.AddThemeColorOverride("font_color", Style.Bad);
        _thenEquip.Text = locked
            ? Lang.F("window.into_toolbelt_locked", "put them in the {skill} toolbelt as they are made (cannot go in yet: the step would be skipped)", ("skill", equip.SubjectName))
            : equip.IsToolbelt
            ? Lang.F("window.into_toolbelt", "put them in the {skill} toolbelt as they are made", ("skill", equip.SubjectName))
            : equip.IsBait ? Lang.F("window.then_bait", "then use it as {skill} bait", ("skill", equip.SubjectName))
            : Lang.T("window.then_equip", "then equip it");
        _thenEquip.TooltipText = locked
            ? Lang.T("window.into_toolbelt_locked_tip", "Its toolbelt slot is still locked, or you do not meet its requirement yet. Ticked, the step is skipped\n(and says why) until it can go in, instead of making what cannot be put in. Untick it to make them for the bank.")
            : equip.IsToolbelt
            ? Lang.T("window.into_toolbelt_tip", "As the step makes them, they go from the bank into their toolbelt slot (also while the game is closed),\nwith no Equip step of their own. \"The bank holds this many\" (a goal, a loop's goal, \"only if\" or the queue's stop)\ncounts the ones in the toolbelt too.")
            : equip.IsBait ? Lang.F("window.then_bait_tip", "Adds an Equip step right after this one: {skill} then uses this bait, as its own bait box does\n(also while the game is closed).", ("skill", equip.SubjectName))
            : Lang.T("window.then_equip_tip", "Adds an Equip step right after this one: it puts on all of them the bank holds (a stack goes on whole).\nGear is only changed while the game is open; the steps after it wait for that.");
    }

    /// <summary>After Add step: the Equip step that goes with it, with the same "only if".</summary>
    void AddThenEquip(Step made)
    {
        if (!_thenEquip.Visible || !_thenEquip.ButtonPressed || ThenEquipStepFor(made) is not { } equip) return;
        if (_addInto is { } into)
        {
            if (!Queue.InThisLoop(into, made)) return;   // (the step itself did not go in)
            Step? place = _addAfter;
            _addAfter = made;
            bool added = AddToLoop(new[] { equip });
            if (place == null) _addAfter = null;
            if (added) Say(Lang.F("window.added_to_loop_with_equip", "Added to the loop: {name}, {goal}, then {equip}.", ("name", Queue.Shown(made)), ("goal", made.Goal), ("equip", Queue.Shown(equip))));
            return;
        }
        // (without the step's "only if": making the item can change what it reads, and the Equip would then not be taken)
        equip.Lane = made.Lane;
        // right after its step: at the end, or at the top with "Add at the top" (0.25.0)
        int after = Queue.Steps.IndexOf(made);
        if (after < 0 || after == Queue.Steps.Count - 1) Queue.Add(equip);
        else Queue.InsertSteps(after + 1, new[] { equip });
        if (Queue.AddTop)
        {
            SelectSteps(new[] { made, equip });
            Say(Lang.F("window.added_with_equip_top", "Added at the top as step {number}: {name}, {goal}, then {equip}.", ("number", Queue.NumberOf(made)),
                ("name", Queue.Shown(made)), ("goal", made.Goal), ("equip", Queue.Shown(equip))));
        }
        else Say(Lang.F("window.added_with_equip", "Added: {name}, {goal}, then {equip}.", ("name", Queue.Shown(made)), ("goal", made.Goal), ("equip", Queue.Shown(equip))));
    }

    Step? ThenEquipStepFor(Step made) => made.IsInstant || made.ToToolbelt == true ? null : ThenEquipStep();

    // ---------------------------------------------------------------- for tests

    /// <summary>For tests: the "Add at the top" box (0.25.0), as a click does it, and whether it is shown and ticked.</summary>
    public void TickAddTop(bool on) => _addTop.ButtonPressed = on;
    public void PressMoveTop() => MoveSelectedToTop();
    public string PlanAddText => _planAdd.Text;
    public bool AddTopShown => _addTop.IsVisibleInTree();
    public bool AddTopTicked => _addTop.ButtonPressed;
    public List<int> SelectedStepIndices => SelectedSteps().Select(s => Queue.Steps.IndexOf(s)).ToList();
    public void SelectSteps(IEnumerable<int> indices) => SelectSteps(indices.Where(i => i >= 0 && i < Queue.Steps.Count).Select(i => Queue.Steps[i]).ToList());
    public void PressCopySteps() => CopySelected();
    public void PressPaste() => PasteAfterSelected();
    public void PressDuplicate() => DuplicateSelected();
    public void PressRemove() => RemoveSelected();
    public void PressMove(int by) => MoveSelected(by);
    public void TypeNameAndSaveSelected(string name) { _presetName.Text = name; SaveSelectedNamed(); }
    /// <summary>For tests: a drag of the selected steps let go over a row (before or after it), a lane heading, or below the list.</summary>
    public bool DragSelectedTo(int index, bool after, int headingLane = 0)
    {
        _dragSteps = SelectedSteps();
        if (_dragSteps.Count == 0) return false;
        if (headingLane > 0) { bool moved = Queue.MoveSteps(_dragSteps, null, true, headingLane); List<Step> s = _dragSteps; _dragSteps = null; SelectSteps(s); return moved; }
        Step? anchor = index >= 0 && index < Queue.Steps.Count ? Queue.Steps[index] : null;
        bool ok = Queue.MoveSteps(_dragSteps, anchor, after, Queue.LaneMode && anchor != null ? Math.Clamp(anchor.Lane, 1, Queue.MaxLanes) : null);
        List<Step> done = _dragSteps;
        _dragSteps = null;
        SelectSteps(done);
        return ok;
    }
    public void ShowStepsFace() => _stepMode.ButtonPressed = true;
    /// <summary>For tests that click like a player: where a step's Do cell is on the screen (canvas coordinates).</summary>
    public Rect2? RowRect(int index)
    {
        TreeItem? row = StepRows().FirstOrDefault(r => (int)r.GetMetadata(0) == index);
        if (row == null) return null;
        Rect2 cell = _table.GetItemAreaRect(row, 1);
        return new Rect2(_table.GetGlobalPosition() + cell.Position, cell.Size);
    }
    public bool StepMenuShown => _stepMenu.Visible;
    public string SelectedLabelText => _selectedLabel.Text;
    public string DragState => $"steps {(_dragSteps?.Count.ToString() ?? "none")}, gui dragging {_table.GetViewport()?.GuiIsDragging()}";
    /// <summary>For tests: a point in a step's row, in the list's own coordinates (dy: from the middle, in row heights).</summary>
    public Vector2 RowLocal(int index, float dy = 0)
    {
        TreeItem row = StepRows().First(r => (int)r.GetMetadata(0) == index);
        Rect2 cell = _table.GetItemAreaRect(row, 1);
        return cell.GetCenter() + new Vector2(0, dy * cell.Size.Y);
    }
    /// <summary>
    /// For tests: the drop the game makes when the mouse is let go during a drag, at a point of the list. (Godot reads the
    /// mouse position from the screen during a drag; the test runs on a hidden desktop, so the drag is started by the test's
    /// own mouse events and let go here, as Godot would call it.)
    /// </summary>
    public bool DropAtForTest(Vector2 local)
    {
        if (!CanDrop(local, Variant.From(DragKind))) return false;
        Drop(local, Variant.From(DragKind));
        return true;
    }
    public void PressMenuSaveSelected() => StartSaveSelected();
    public void SubmitPresetName(string name) { _presetName.Text = name; _presetName.EmitSignal(LineEdit.SignalName.TextSubmitted, name); }
    public void HideStepMenu() => _stepMenu.Hide();
    public string ThenEquipText => _thenEquip.Visible ? _thenEquip.Text : "";
    public string ThenEquipTip => _thenEquip.Visible ? _thenEquip.TooltipText : "";
    public string ChosenTargetKey => _target.SelectedKey ?? "";
    public void TickThenEquip(bool on) => _thenEquip.ButtonPressed = on;
    public string RowName(int index) => StepRows().FirstOrDefault(r => (int)r.GetMetadata(0) == index)?.GetText(1) ?? "";
    public bool RowHasIcon(int index) => StepRows().FirstOrDefault(r => (int)r.GetMetadata(0) == index)?.GetIcon(1) != null;
    public bool StepMenuEnabled(int id) { int i = _stepMenu.GetItemIndex(id); return i >= 0 && !_stepMenu.IsItemDisabled(i); }
    public void PaintMenuForTest() => PaintStepMenu();
}
