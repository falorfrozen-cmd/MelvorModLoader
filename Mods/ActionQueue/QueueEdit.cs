using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Data.Items;

namespace ActionQueue;

/// <summary>
/// 0.21.0 (boboteatea on Nexus): several steps at once (move as a block, remove, paste, save as a queue of their own),
/// how long a step still takes, and whether a step will find its materials. Designed with Codex and Gemini
/// (Ortak-Calisma\aq-arayuz-021\karar.md).
/// </summary>
public static partial class Queue
{
    // ---------------------------------------------------------------- several steps at once

    /// <summary>What a step is, without anything of its run (for Copy, Paste, Duplicate and Save selected).</summary>
    public static Step CopyOf(Step s) => Copy(s);

    /// <summary>
    /// Moves steps as one block, in their list order, before or after <paramref name="anchor"/> (or to the end of
    /// <paramref name="lane"/>, or of the list, when there is none). With <paramref name="lane"/> they also go into that
    /// lane. A running step keeps running wherever it goes; what a step has done stays with it, as with Move up/down.
    /// False when nothing moved (the anchor is one of the steps moved).
    /// </summary>
    public static bool MoveSteps(IReadOnlyCollection<Step> moving, Step? anchor, bool after, int? lane = null)
    {
        var set = new HashSet<Step>(moving.Where(Steps.Contains));
        foreach (Step loop in set.Where(s => s.IsLoop).ToList()) set.UnionWith(MembersOf(loop));   // (a running loop takes its steps along)
        // (dropped just below a running loop: among its steps; "after" a loop whose steps are elsewhere in the list: after them)
        if (anchor != null && after && anchor.IsLoop && MembersOf(anchor).LastOrDefault(s => !set.Contains(s)) is { } lastLeft) anchor = lastLeft;
        // (a loop dropped among a running loop's steps: after them, or it would take the rest of them as its own)
        if (anchor is { IsMember: true } && set.Any(s => s.IsLoop) && OwnerOf(anchor) is { } host && !set.Contains(host) && MembersOf(host).LastOrDefault(s => !set.Contains(s)) is { } hostLast)
        {
            anchor = hostLast;
            after = true;
        }
        if (set.Count == 0 || anchor != null && set.Contains(anchor)) return false;
        List<Step> block = Steps.Where(set.Contains).ToList();
        List<Step> before = Steps.ToList();
        // A running loop's step stays one only when it lands among its loop's steps; a step dropped between a loop's steps joins it.
        Step? into = set.Any(s => s.IsLoop) ? null : anchor is { IsMember: true } ? OwnerOf(anchor) : anchor is { IsLoop: true } && after && set.Any(s => OwnerOf(s) == anchor) ? anchor : null;
        var owners = block.ToDictionary(s => s, OwnerOf);
        List<Step> open = OpenLoops();
        Steps.RemoveAll(set.Contains);
        int at;
        if (anchor != null) { at = Steps.IndexOf(anchor); at = at < 0 ? Steps.Count : after ? at + 1 : at; }
        else if (lane is { } l && Steps.Any(s => LaneOf(s) == l)) at = Steps.FindLastIndex(s => LaneOf(s) == l) + 1;
        else at = Steps.Count;
        Steps.InsertRange(at, block);
        bool between = into != null && at + block.Count < Steps.Count && Steps[at + block.Count].IsMember;
        foreach (Step s in block)
        {
            if (s.IsLoop || owners[s] is { } own && set.Contains(own)) continue;   // (a loop, or a step that went along with it)
            s.InLoop = into != null && (between || owners[s] == into) ? true : null;
            if (s.IsMember) lane = LaneOf(into!);
        }
        LeftEmpty(open);
        bool laneChanged = false;
        bool lanesBefore = before.Select(LaneOf).Distinct().Count() > 1;
        if (lane is { } to)
            foreach (Step s in block)
            {
                int clamped = Math.Clamp(to, 1, MaxLanes);
                if (LaneOf(s) == clamped) continue;
                s.Lane = clamped;
                laneChanged = true;
                if (Running && s.Run == RunState.Waiting) { s.Run = RunState.Idle; Say(s, StepStatus.None, ""); }
                if (s.Ran) s_laneRan.Add(clamped);
            }
        if (Steps.SequenceEqual(before) && !laneChanged) return false;   // (Codex and Gemini: a lane change alone must still be saved)
        LanesLeft(lanesBefore);
        if (Running)
        {
            LineUpAgain();
            Trace($"moved {block.Count} step(s) while running: {string.Join(" | ", Steps.Select(s => $"{s.Name} [{s.Run}]"))}");
        }
        Save();
        RaiseChanged();
        return true;
    }

    /// <summary>
    /// Move up / down for the chosen steps, as one block. A loop counts as one step with all it holds; steps of a running
    /// loop move only among its steps. False when they are at the end already, or are of several loops or lanes.
    /// </summary>
    public static bool ShiftSteps(IReadOnlyCollection<Step> chosen, int by)
    {
        if (Among(chosen) is not { } among) return false;
        (List<Step> steps, List<Step> all) = among;
        int first = all.IndexOf(steps[0]), last = all.IndexOf(steps[^1]);
        Step? anchor = by < 0 ? all.Take(first).LastOrDefault(s => !steps.Contains(s)) : all.Skip(last + 1).FirstOrDefault(s => !steps.Contains(s));
        return anchor != null && MoveSteps(steps, anchor, after: by > 0);
    }

    /// <summary>The step the chosen ones go above for "Move to top" (of their lane, or of their running loop); null when they lead it already.</summary>
    public static Step? TopAnchor(IReadOnlyCollection<Step> chosen)
    {
        if (Among(chosen) is not { } among) return null;
        (List<Step> steps, List<Step> all) = among;
        Step? anchor = all.FirstOrDefault(s => !steps.Contains(s));
        return anchor != null && all.IndexOf(anchor) < all.IndexOf(steps[^1]) ? anchor : null;
    }

    /// <summary>
    /// The chosen steps, and the steps they move among: a running loop's working steps, or the steps of their lane
    /// without any loop's. A step whose loop is chosen too goes along with it. Null for a mix of these.
    /// </summary>
    static (List<Step> Steps, List<Step> All)? Among(IReadOnlyCollection<Step> chosen)
    {
        var steps = Steps.Where(s => chosen.Contains(s) && !(OwnerOf(s) is { } owner && chosen.Contains(owner))).ToList();
        if (steps.Count == 0) return null;
        Step? loop = OwnerOf(steps[0]);
        if (steps.Any(s => OwnerOf(s) != loop)) return null;
        if (loop != null) return (steps, MembersOf(loop));
        bool laneMode = LaneMode;
        if (laneMode && steps.Any(s => LaneOf(s) != LaneOf(steps[0]))) return null;
        return (steps, Steps.Where(s => !s.IsMember && (!laneMode || LaneOf(s) == LaneOf(steps[0]))).ToList());
    }

    /// <summary>The loops whose steps are in the queue now.</summary>
    static List<Step> OpenLoops() => Steps.Where(s => s.IsLoop && MembersOf(s).Count > 0).ToList();

    /// <summary>Those of these loops that have lost all their working steps hold none any more (or their old ones would show again).</summary>
    static void LeftEmpty(List<Step> open)
    {
        foreach (Step loop in open.Where(l => Steps.Contains(l) && MembersOf(l).Count == 0))
        {
            loop.Inner = new List<Step>();
            loop.Name = LoopName(0);
        }
    }

    // ---------------------------------------------------------------- a loop's own steps (in the list, under the loop)

    /// <summary>A loop that is in the list and has not put its steps in the queue (those are changed as steps of the queue).</summary>
    internal static bool LoopEditable(Step loop) => loop.IsLoop && loop.Inner != null && Steps.Contains(loop) && MembersOf(loop).Count == 0;

    /// <summary>A loop in the list that steps can be added to, also while it runs.</summary>
    internal static bool LoopTakes(Step loop) => loop.IsLoop && loop.Inner != null && Steps.Contains(loop);

    /// <summary>Whether this is one of the loop's steps: in its own list, or a working step while it runs.</summary>
    internal static bool InThisLoop(Step loop, Step step) => loop.Inner?.Contains(step) == true || OwnerOf(step) == loop;

    /// <summary>Puts steps among a running loop's working steps, after one of them (null: after the last).</summary>
    static void Join(Step loop, IReadOnlyCollection<Step> steps, Step? anchor, bool after)
    {
        List<Step> members = MembersOf(loop);
        if (anchor == null || !members.Contains(anchor)) { anchor = members[^1]; after = true; }
        foreach (Step s in steps) { s.InLoop = true; s.Lane = LaneOf(loop); }
        Steps.InsertRange(Steps.IndexOf(anchor) + (after ? 1 : 0), steps);
        loop.Name = LoopName(members.Count + steps.Count);
        if (Running) LineUpAgain(); else SetIndex();
        Save();
        RaiseChanged();
    }

    static void LoopChanged(Step loop)
    {
        loop.Name = LoopName(loop.Inner!.Count);
        Save();
        RaiseChanged();
    }

    /// <summary>Where steps go in a loop's own list: before or after this one of its steps (null, or one not there: the end).</summary>
    static int PlaceIn(List<Step> inner, Step? anchor, bool after) =>
        anchor != null && inner.IndexOf(anchor) is int i && i >= 0 ? (after ? i + 1 : i) : inner.Count;

    /// <summary>Puts an edited step in the place of one of a loop's steps.</summary>
    public static bool ReplaceInner(Step loop, Step old, Step step)
    {
        int at = loop.Inner?.IndexOf(old) ?? -1;
        if (at < 0 || !LoopEditable(loop) || step.IsLoop) return false;
        step.Lane = 1;
        loop.Inner![at] = step;
        LoopChanged(loop);
        return true;
    }

    /// <summary>Puts new steps into a loop, after one of its steps (null: at its end).</summary>
    public static bool AddInner(Step loop, IReadOnlyCollection<Step> steps, Step? anchor)
    {
        if (steps.Count == 0 || !LoopTakes(loop) || steps.Any(s => s.IsLoop)) return false;
        if (MembersOf(loop).Count > 0) { Join(loop, steps, anchor, after: true); return true; }
        foreach (Step s in steps) s.Lane = 1;
        loop.Inner!.InsertRange(PlaceIn(loop.Inner, anchor, after: true), steps);
        LoopChanged(loop);
        return true;
    }

    /// <summary>Takes some of a loop's steps out of it for good.</summary>
    public static int RemoveInner(Step loop, IEnumerable<Step> steps)
    {
        if (!LoopEditable(loop)) return 0;
        var set = new HashSet<Step>(steps);
        int removed = loop.Inner!.RemoveAll(set.Contains);
        if (removed > 0) LoopChanged(loop);
        return removed;
    }

    /// <summary>Moves some of a loop's steps before or after another of its steps (null: to its end).</summary>
    public static bool MoveInner(Step loop, IReadOnlyCollection<Step> moving, Step? anchor, bool after)
    {
        if (!LoopEditable(loop)) return false;
        List<Step> inner = loop.Inner!;
        var set = new HashSet<Step>(moving.Where(inner.Contains));
        if (set.Count == 0 || anchor != null && set.Contains(anchor)) return false;
        List<Step> before = inner.ToList();
        List<Step> block = inner.Where(set.Contains).ToList();
        inner.RemoveAll(set.Contains);
        inner.InsertRange(PlaceIn(inner, anchor, after), block);
        if (inner.SequenceEqual(before)) return false;
        LoopChanged(loop);
        return true;
    }

    /// <summary>Move up / down for a loop's steps: past the one before (or after) them.</summary>
    public static bool ShiftInner(Step loop, IReadOnlyCollection<Step> moving, int by)
    {
        if (loop.Inner is not { } inner) return false;
        var ordered = inner.Where(moving.Contains).ToList();
        if (ordered.Count == 0) return false;
        int first = inner.IndexOf(ordered[0]), last = inner.IndexOf(ordered[^1]);
        Step? anchor = by < 0 ? inner.Take(first).LastOrDefault(s => !ordered.Contains(s)) : inner.Skip(last + 1).FirstOrDefault(s => !ordered.Contains(s));
        return anchor != null && MoveInner(loop, ordered, anchor, after: by > 0);
    }

    /// <summary>Moves steps of the list, or of another loop that runs, into a loop, before or after one of its steps (null: to its end).</summary>
    public static List<Step> MoveIntoLoop(IReadOnlyCollection<Step> moving, Step loop, Step? anchor, bool after)
    {
        var block = Steps.Where(moving.Contains).ToList();
        if (block.Count == 0 || !LoopTakes(loop) || block.Any(s => s.IsLoop || OwnerOf(s) == loop || Running && s.Run is RunState.Running or RunState.Waiting)) return new();
        foreach (Step s in block) StopOwn(s);
        bool lanesBefore = Steps.Select(LaneOf).Distinct().Count() > 1;
        List<Step> open = OpenLoops();
        Steps.RemoveAll(block.Contains);
        LeftEmpty(open);
        foreach (Step left in open.Where(l => MembersOf(l).Count > 0)) left.Name = LoopName(MembersOf(left).Count);
        if (MembersOf(loop).Count > 0)
        {
            LanesLeft(lanesBefore);
            Join(loop, block, anchor, after);
            return block;
        }
        List<Step> inner = loop.Inner!;
        var copies = block.Select(InnerCopy).ToList();
        inner.InsertRange(PlaceIn(inner, anchor, after), copies);
        if (Steps.Count > 0) LanesLeft(lanesBefore);
        if (Running) LineUpAgain(); else SetIndex();
        LoopChanged(loop);
        return copies;
    }

    /// <summary>Moves some of a loop's steps into another loop that is not running either, before or after one of its steps.</summary>
    public static bool MoveToLoop(Step from, IReadOnlyCollection<Step> moving, Step to, Step anchor, bool after)
    {
        if (from == to || !LoopEditable(from) || !LoopEditable(to)) return false;
        var block = from.Inner!.Where(moving.Contains).ToList();
        if (block.Count == 0) return false;
        from.Inner!.RemoveAll(block.Contains);
        from.Name = LoopName(from.Inner.Count);
        to.Inner!.InsertRange(PlaceIn(to.Inner, anchor, after), block);
        LoopChanged(to);
        return true;
    }

    /// <summary>Takes some of a loop's steps out into the list, before or after a step of the list (null: the end of the lane).</summary>
    public static List<Step> MoveOutOfLoop(Step loop, IReadOnlyCollection<Step> moving, Step? anchor, bool after, int? lane = null)
    {
        if (!LoopEditable(loop)) return new();
        var block = loop.Inner!.Where(moving.Contains).ToList();
        if (block.Count == 0) return new();
        loop.Inner!.RemoveAll(block.Contains);
        int to = lane ?? (anchor != null ? LaneOf(anchor) : LaneOf(loop));
        var copies = block.Select(Copy).ToList();
        foreach (Step c in copies)
        {
            c.Lane = Math.Clamp(to, 1, MaxLanes);
            // out of a loop that is over this round: over too, as with "Ungroup loop" (it does not run again before the round is over)
            if ((Running || s_resume) && loop.Run == RunState.Done) { c.Run = RunState.Done; c.Ran = Worked(loop); Say(c, loop.Status, loop.State); }
        }
        int at = anchor != null && Steps.IndexOf(anchor) is int i && i >= 0 ? (after ? i + 1 : i)
            : Steps.FindLastIndex(s => LaneOf(s) == to) + 1 is int end && end > 0 ? end : Steps.Count;
        // Dropped below a running loop: after its steps; between its steps: they become that loop's.
        if (at > 0 && Steps[at - 1].IsLoop) while (at < Steps.Count && Steps[at].IsMember) at++;
        if (at < Steps.Count && Steps[at].IsMember && OwnerOf(Steps[at]) is { } host) Join(host, copies, Steps[at], after: false);
        else Steps.InsertRange(at, copies);
        if (Running) LineUpAgain(); else SetIndex();
        LoopChanged(loop);
        return copies;
    }

    /// <summary>Takes these steps out (the window's Remove with several selected); what a running one started stops, as with one.</summary>
    public static int RemoveSteps(IEnumerable<Step> steps)
    {
        var set = new HashSet<Step>(steps.Where(Steps.Contains));
        if (set.Count == 0) return 0;
        foreach (Step loop in set.Where(s => s.IsLoop).ToList()) set.UnionWith(MembersOf(loop));
        foreach (Step s in set) StopOwn(s);
        bool lanesBefore = Steps.Select(LaneOf).Distinct().Count() > 1;
        List<Step> open = OpenLoops();
        Steps.RemoveAll(set.Contains);
        LeftEmpty(open);
        if (Steps.Count > 0) LanesLeft(lanesBefore);
        if (Steps.Count == 0) Finish(Lang.T("queue.queue_empty", "The queue is empty."));
        else SetIndex();
        Save();
        RaiseChanged();
        return set.Count;
    }

    /// <summary>
    /// After steps left a lane: one lane that ran once is all that is left -> start over off and the once-list cleared (the
    /// window shows no lane boxes for one lane, so "start over: ON" could never make it go round); lanes with no step drop out.
    /// </summary>
    static void LanesLeft(bool lanesBefore)
    {
        var left = Steps.Select(LaneOf).Distinct().ToList();
        if (lanesBefore && left.Count == 1 && Repeat && s_onceLanes.Contains(left[0]))
        {
            Repeat = false;
            s_onceLanes.Clear();
            Trace($"only lane {left[0]} is left, which ran once: start over is off");
        }
        s_onceLanes.RemoveWhere(l => !left.Contains(l));
    }

    /// <summary>
    /// Copies of chosen steps as they stand on their own, in the list's order: a running loop with the steps it holds now,
    /// and without its working steps when it is chosen too (else they would come twice, in the loop and after it).
    /// </summary>
    public static List<Step> CopiesOf(IEnumerable<Step> chosen)
    {
        var set = new HashSet<Step>(chosen);
        return Steps.Where(s => set.Contains(s) && !(OwnerOf(s) is { } owner && set.Contains(owner)))
            .Select(s => s.IsLoop && MembersOf(s) is { Count: > 0 } members ? WithInner(s, members) : Copy(s)).ToList();
    }

    /// <summary>Puts new steps (pasted or duplicated copies) in at this place of the list.</summary>
    public static void InsertSteps(int index, IReadOnlyCollection<Step> steps)
    {
        if (steps.Count == 0) return;
        index = Math.Clamp(index, 0, Steps.Count);
        // Right after a running loop: after its working steps, or they would become the new steps' own. A loop among them:
        // after them too (a plain step put there becomes one of the loop's, as a dragged one does).
        if (index > 0 && Steps[index - 1].IsLoop || steps.Any(s => s.IsLoop))
            while (index < Steps.Count && Steps[index].IsMember) index++;
        // Between a running loop's steps: they become the loop's too.
        else if (index < Steps.Count && Steps[index].IsMember && OwnerOf(Steps[index]) is { } loop) { Join(loop, steps, Steps[index], after: false); return; }
        Steps.InsertRange(index, steps);
        if (Running) LineUpAgain();
        Save();
        RaiseChanged();
    }

    /// <summary>
    /// Saves only these steps as a queue of their own. The queue on screen keeps its name and steps, and the queue's own
    /// stop is not taken along (it belongs to the whole queue). Steps of one lane become one plain list that starts over
    /// as that lane did; steps of several lanes keep their lanes (Codex and Gemini).
    /// </summary>
    public static bool SaveSelected(string? name, IReadOnlyCollection<Step> steps, out string message)
    {
        name = Share.CleanName(name);
        if (name == "") { message = Lang.T("queue.type_name_queue_first", "Type a name for the queue first."); return false; }
        List<Step> chosen = Steps.Where(steps.Contains).ToList();
        if (chosen.Count == 0) { message = Lang.T("queue.select_steps_to_save", "Select the steps to save in the list first."); return false; }
        List<int> lanes = chosen.Select(LaneOf).Distinct().ToList();
        List<Step> copies = CopiesOf(chosen);
        var preset = new Preset();
        if (lanes.Count == 1)
        {
            foreach (Step c in copies) c.Lane = 1;
            preset.Repeat = LaneRepeats(lanes[0]);
        }
        else
        {
            preset.Repeat = Repeat;
            preset.OnceLanes = s_onceLanes.Where(lanes.Contains).OrderBy(l => l).ToList();
        }
        preset.Steps = copies;
        string? existing = s_presets.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        s_presets[existing ?? name] = preset;
        s_emptyVisited.Clear();
        Save();
        message = existing != null
            ? Lang.P("queue.saved_selected_over", copies.Count, "Saved the selected step over '{name}'.", "Saved the {count} selected steps over '{name}'.", ("name", Shown(existing)))
            : Lang.P("queue.saved_selected_as", copies.Count, "Saved the selected step as '{name}'.", "Saved the {count} selected steps as '{name}'.", ("name", Shown(name)));
        RaiseChanged();
        return true;
    }

    // ---------------------------------------------------------------- how long a step still takes

    /// <summary>A recipe's numbers for the estimates and the material check: its maker, looked up by skill and target.</summary>
    static Dictionary<string, Maker> s_makers = new();
    /// <summary>Everything an action gives (a fishing spot's other fish too), by skill and target.</summary>
    static Dictionary<string, List<Item>> s_makes = new();
    static ulong s_makersAt;

    static Maker? MakerFor(Game game, Step step)
    {
        ulong now = Godot.Time.GetTicksMsec();
        if (s_makersAt == 0 || now - s_makersAt > 20_000)
        {
            s_makersAt = now;
            var index = new Dictionary<string, Maker>();
            var makes = new Dictionary<string, List<Item>>();
            try
            {
                foreach (Maker m in Planner.Makers(game).Values.SelectMany(l => l).OrderBy(m => m.Main ? 0 : 1))
                {
                    string key = m.Entity.Id + "|" + m.Target.Id;
                    index.TryAdd(key, m);
                    if (!makes.TryGetValue(key, out List<Item>? items)) makes[key] = items = new List<Item>();
                    items.Add(m.Product);
                }
            }
            catch (Exception e) { Log("estimates: the recipes could not be read: " + e.Message); }
            s_makers = index;
            s_makes = makes;
        }
        return s_makers.GetValueOrDefault(step.Entity + "|" + step.TargetId);
    }

    /// <summary>What is left of a step's own goal, in its own unit (seconds for "for N minutes"); null when it cannot be counted.</summary>
    static double? Left(Game game, Step step) => step.Until switch
    {
        Until.Minutes => Math.Max(0, step.Amount * 60 - step.Seconds),
        Until.Item => Math.Max(0, step.Amount - Counted(game, step)),
        Until.Made => Math.Max(0, step.Amount - Made(step, step)),
        Until.Times => Math.Max(0, step.Amount - Times(step, step)),
        Until.Spent => Math.Max(0, step.Amount - Spent(step, step)),
        _ => null,
    };

    /// <summary>The pace a running step has kept so far: its running time and what was left when the measuring began.</summary>
    static readonly Dictionary<Step, (double Seconds, double Left)> s_pace = new();

    /// <summary>
    /// About how many seconds a step still needs at the current speed, and where the number comes from (its own pace so
    /// far, or the recipe's time). Null when it cannot be told honestly: fights, hunts, levels, mastery tasks, a step
    /// that stops by itself. Time spent waiting is never counted.
    /// </summary>
    public static (double Seconds, EstimateFrom From)? Estimate(Step step)
    {
        Game? game = s_game;
        if (game == null || step.IsInstant || step.Run == RunState.Done || step.HasOthers) { s_pace.Remove(step); return null; }   // (another goal may end it sooner)
        double? left;
        try { left = Left(game, step); } catch { return null; }
        if (left is not { } rest || rest <= 0) return null;
        if (step.Until == Until.Minutes) return (rest, EstimateFrom.Exact);
        if (s_pace.Count > 400) foreach (Step gone in s_pace.Keys.Where(k => !Steps.Contains(k)).ToList()) s_pace.Remove(gone);
        // Its own pace, once it has been at it for a while: what it got done in the time it ran.
        if (step.Run == RunState.Running || step.SecondsBefore > 0)
        {
            if (!s_pace.TryGetValue(step, out var start) || step.Seconds < start.Seconds || rest > start.Left) s_pace[step] = start = (step.Seconds, rest);
            double ran = step.Seconds - start.Seconds, done = start.Left - rest;
            if (ran >= 15 && done > 0) return (rest * ran / done, EstimateFrom.Pace);
        }
        else s_pace.Remove(step);
        return Modelled(game, step, rest) is { } model ? (model, EstimateFrom.Recipe) : null;
    }

    /// <summary>Where a step's time left comes from: its own number of minutes, the pace it kept, or the recipe's time.</summary>
    public enum EstimateFrom { Exact, Pace, Recipe }

    /// <summary>The recipe's own time for what is left, where one counted unit is plainly known (Codex and Gemini: no guesses).</summary>
    static double? Modelled(Game game, Step step, double rest)
    {
        Maker? m = MakerFor(game, step);
        if (m == null || m.Seconds <= 0 || m.PerAction <= 0) return null;
        switch (step.Until)
        {
            case Until.Item or Until.Made:
                return m.Product.Id == step.Subject ? rest / m.PerAction * m.Seconds : null;
            case Until.Times:
                // Trees and rocks count every hit, Herblore every bottle: one count is not one of these actions.
                return m.Costs.Count > 0 || step.Entity == FishingId ? rest * m.Seconds : null;
            case Until.Spent:
                int each = m.Costs.Where(c => c.Item.Id == step.Subject).Sum(c => c.Quantity);
                return each > 0 ? rest / (each * (1 - m.Preservation)) * m.Seconds : null;
        }
        return null;
    }

    const string FishingId = "MelvorBase:Fishing", HuntingId = "MelvorBase:Hunting";

    /// <summary>A short time for the list's Time column: "40s", "12m", "2h 5m", "3d 4h".</summary>
    public static string Short(double seconds)
    {
        double s = Math.Max(0, seconds);
        if (s < 59.5) return Lang.F("window.short_s", "{s:0}s", ("s", Math.Max(1, Math.Round(s))));
        if (s < 5370) return Lang.F("window.short_m", "{m:0}m", ("m", Math.Round(s / 60)));
        if (s < 172800) { double h = Math.Floor(s / 3600), m = Math.Round((s - h * 3600) / 60); if (m >= 60) { h++; m = 0; } return Lang.F("window.short_hm", "{h:0}h {m:0}m", ("h", h), ("m", m)); }
        double d = Math.Floor(s / 86400), hours = Math.Round((s - d * 86400) / 3600);
        if (hours >= 24) { d++; hours = 0; }
        return Lang.F("window.short_dh", "{d:0}d {h:0}h", ("d", d), ("h", hours));
    }

    // ---------------------------------------------------------------- will a step find its materials?

    /// <summary>
    /// Steps that may run short of a material this round, with the line to show: the steps still to come, in order, from
    /// what the bank holds now. Only what can be counted is judged: a crafting step with a known number of creations;
    /// anything a step with no plain end (or another lane, a sale of unknown size, an equip, a "go to") changes is not
    /// judged at all, so a warning is never a guess (Codex and Gemini).
    /// </summary>
    public static Dictionary<Step, string> Shortages()
    {
        var found = new Dictionary<Step, string>();
        Game? game = s_game;
        if (game == null || Steps.Count == 0) return found;
        try
        {
            foreach (int lane in Steps.Select(LaneOf).Distinct())
                ShortagesIn(game, lane, found);
        }
        catch (Exception e) { Trace("shortages: " + e.Message); }
        return found;
    }

    static void ShortagesIn(Game game, int lane, Dictionary<Step, string> found)
    {
        var stock = new Dictionary<string, double>();
        var unsure = new HashSet<string>();
        // What other lanes make or use runs beside this one: none of it is judged here.
        bool anything = false;   // a step that may bring in anything at all (a fight's drops, thieving): nothing is judged after it
        foreach (Step other in Steps.Where(s => LaneOf(s) != lane && !s.IsInstant))
        {
            if (MakerFor(game, other) is not { } om) { anything = true; continue; }
            foreach (Item made in s_makes.GetValueOrDefault(other.Entity + "|" + other.TargetId) ?? new List<Item>()) unsure.Add(made.Id);
            foreach (string id in UsedBy(other, om)) unsure.Add(id);
        }
        // what a step uses up: a hunt its own trap and bait (its maker's trap is any one), fishing its own bait, anything else its costs
        IEnumerable<string> UsedBy(Step s, Maker m) => s.Entity is HuntingId or FishingId && Targets.Find(game, s.Entity) is { } hunt
            ? Targets.Ingredients(hunt, s.Target) : m.Costs.Select(c => c.Item.Id);
        double Have(string id) => stock.TryGetValue(id, out double n) ? n : ItemOf(game, id) is { } item ? Bank(game)?.Inventory.GetQuantity(item) ?? 0 : 0;
        // An "only if" by its turn: as far as the forecast knows (a level, the wallet or the toolbelt as it is now); unknown when it reads an item not judged.
        bool? WouldHold(Step s, Goal c)
        {
            // (a step before it puts that item in or takes it out, or switches to a loadout with a toolbelt of its own)
            if (IfIsTool(c.Until) && (unsure.Contains(c.Subject) || unsure.Any(id => id.StartsWith(Step.LoadoutPrefix, StringComparison.Ordinal)))) return null;
            if (IfReadsNow(c.Until)) return IfHolds(game, c, s);
            if (unsure.Contains(c.Subject) || IfIsRelative(c.Until) && unsure.Contains(c.Than ?? "")) return null;
            // (with the toolbelt when this step puts the item there as made, as the queue reads it: see Belted)
            double Reads(string id) => Have(id) + BeltedExtra(game, id, s);
            return Holds(c.Until, Reads(c.Subject), IfIsRelative(c.Until) ? Reads(c.Than ?? "") : c.Amount);
        }

        // (0.25.0, Gemini) A step that runs now comes first, also when a step was put above it ("Add at the top", a move):
        // it finishes before that one starts, so what it makes counts for it. (OrderBy keeps the list order otherwise.)
        // Not in a paused queue: Start then goes through the list from the top again (Gemini, round 2).
        bool running = Running;
        foreach (Step step in Steps.Where(s => LaneOf(s) == lane).OrderBy(s => running && s.Run == RunState.Running ? 0 : 1))
        {
            if (anything) return;
            if (step.Run == RunState.Done) continue;
            if (step.IsSwitch) return;   // the queue goes on with another one: nothing after it is this queue's
            bool? taken = step.If is { } condition && !step.Ran ? WouldHold(step, condition) : true;
            if (taken == false) continue;   // (not taken by its turn)
            if (step.IsSell)
            {
                if (step.Amount >= 0) stock[step.TargetId] = Math.Min(Have(step.TargetId), step.Amount);
                continue;
            }
            if (step.IsBuy)
            {
                // (0.27.0) up to its number, with what is worn or in a toolbelt, if the money lasts: counted as bought;
                // what it pays with is not judged
                if (PurchaseOf(game, step.TargetId) is not { } ware) { if (step.IsBuyItem) unsure.Add(step.Subject); continue; }
                if (step.IsBuyItem)
                {
                    if (ProvidedItem(ware) is { } give && give.Item.Id == step.Subject)
                    {
                        double have = Have(step.Subject), held = have + InUse(game, give.Item);
                        if (held < step.Amount) stock[step.Subject] = have + Math.Ceiling((step.Amount - held) / give.Each) * give.Each;
                    }
                    else unsure.Add(step.Subject);
                }
                foreach (var cost in ware.Costs.Items) unsure.Add(cost.Item.Id);
                continue;
            }
            if (step.IsEquip || step.IsUnequip) { unsure.Add(step.TargetId); continue; }
            if (step.IsDo) continue;   // (what it opens, plants or hands in is not foretold)
            Maker? m = MakerFor(game, step);
            if (m == null) { anything = true; continue; }
            string product = m.Product.Id;
            foreach (Item made in s_makes.GetValueOrDefault(step.Entity + "|" + step.TargetId) ?? new List<Item>())
                if (made.Id != product) unsure.Add(made.Id);   // (a spot's other fish, side products: amounts not known)
            // Not judged: an "only if" that may or may not hold, the anvil's way of making (no product), hunts (any trap will do).
            double? creations = step.HasOthers || taken == null || !string.IsNullOrEmpty(step.Mode) || step.FishBait is { Length: > 0 } || step.Entity == HuntingId ? null : step.Until switch
            {
                Until.Item when step.Subject == product => Math.Ceiling(Math.Max(0, step.Amount - (step.Ran ? Counted(game, step) : Have(product))) / m.PerAction),
                Until.Made when step.Subject == product => Math.Ceiling(Math.Max(0, step.Amount - Made(step, step)) / m.PerAction),
                Until.Times when m.Costs.Count > 0 => Math.Max(0, step.Amount - Times(step, step)),
                _ => null,
            };
            if (creations is not { } n)
            {
                // No plain end: what it makes and uses is not judged from here on (a hunt: also its own trap and bait).
                unsure.Add(product);
                foreach (string id in UsedBy(step, m)) unsure.Add(id);
                continue;
            }
            double possible = n;
            string? warning = null;
            foreach ((Item item, int quantity) in m.Costs)
            {
                if (unsure.Contains(item.Id)) continue;
                double need = n * quantity * (1 - m.Preservation), have = Have(item.Id);
                // (one batch needs the whole cost however lucky the preservation is)
                if ((have + 0.5 < need || n >= 1 && have < quantity) && warning == null)
                    warning = Lang.F("queue.may_run_short", "may run short of {item}: ~{need:N0} needed, ~{have:N0} by then",
                        ("item", item.DisplayName.GetPluralText(2)), ("need", Math.Max(quantity, Math.Ceiling(need))), ("have", Math.Floor(have)));
                possible = Math.Min(possible, quantity <= 0 ? n : have / (quantity * (1 - m.Preservation)));
            }
            if (warning != null) found[step] = warning;
            foreach ((Item item, int quantity) in m.Costs)
                if (!unsure.Contains(item.Id)) stock[item.Id] = Math.Max(0, Have(item.Id) - Math.Max(0, possible) * quantity * (1 - m.Preservation));
            if (!unsure.Contains(product)) stock[product] = Have(product) + Math.Max(0, possible) * m.PerAction;
        }
    }
}
