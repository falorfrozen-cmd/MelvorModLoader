using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Data.Items;

namespace ActionQueue;

/// <summary>
/// Follows queued "until the mastery task is complete" steps in the order they run: what each will use up, and how far
/// they get other tasks. The 250 armour pieces of one task count for the next one's 1,000 too, so only 750 are left.
/// </summary>
public sealed class MasteryForecast
{
    readonly Game _game;
    Dictionary<Item, List<Maker>>? _makers;
    /// <summary>What each skill can do, read once.</summary>
    Dictionary<string, List<MasteryTarget>> _targets = new();
    readonly List<(Mastery.Task Task, MasteryTarget Target, double Actions)> _ahead = new();

    public MasteryForecast(Game game) => _game = game;

    /// <summary>What makes what, read when it is first asked for.</summary>
    public Dictionary<Item, List<Maker>> Makers => _makers ??= Planner.Makers(_game);

    /// <summary>A forecast without steps that keeps what was read from the game: reading it again would take most of the time.</summary>
    public MasteryForecast Restart() => new(_game) { _makers = _makers, _targets = _targets };

    /// <summary>The next queued mastery step; returns the items it uses up, as far as it can be told.</summary>
    public List<(Item Item, long Amount)> Add(Step step)
    {
        var used = new List<(Item, long)>();
        if (step.Until != Until.Mastery || Mastery.Find(step.Subject) is not { Done: false } task) return used;
        if (!_targets.TryGetValue(step.Entity, out List<MasteryTarget>? targets))
            _targets[step.Entity] = targets = MasteryTargetReader.Read(_game, Makers, step.Entity);
        MasteryTarget? target = targets.FirstOrDefault(t => t.Target.Id == step.TargetId);
        if (target == null || MasteryRules.PerAction(task, target) is not { } per) return used;

        var way = new MasteryWay(target, per);
        double left = Math.Max(0, MasteryRules.Left(task, target.Entity) - Of(task));
        long actions = MasteryPlanner.Actions(task, left, way);
        foreach ((Item item, int quantity) in MasteryPlanner.Costs(task, way)) used.Add((item, quantity * actions));
        // (a step with a second goal may end before the task is complete: later tasks do not count on it)
        if (!step.HasOthers) _ahead.Add((task, target, per > 0 ? left / per : 0));
        return used;
    }

    /// <summary>True when a step for this very task is already queued.</summary>
    public bool Has(Mastery.Task task) => _ahead.Any(a => a.Task.Id == task.Id);

    /// <summary>How far the steps added so far get a task's count.</summary>
    public double Of(Mastery.Task task) => _ahead
        .Where(a => a.Task.Entity == task.Entity && (!MasteryRules.NeedsBait(task) || MasteryRules.NeedsBait(a.Task)))
        .Sum(a => (MasteryRules.PerAction(task, a.Target) ?? 0) * a.Actions);
}
