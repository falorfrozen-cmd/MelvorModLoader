using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;

namespace ActionQueue;

/// <summary>
/// Turns an open mastery task into queue steps: finds what works on it (read from the game), plans the materials with
/// <see cref="Planner"/>, and ends with a step "until the mastery task is complete". It only reads the game.
/// </summary>
public static class MasteryPlanner
{
    /// <summary>Every open task of the skills (combat aside) with its ways. Takes a moment: call it once, not per frame.</summary>
    public static MasteryBook Read(Game game)
    {
        var book = new MasteryBook();
        Dictionary<Item, List<Maker>> makers = Planner.Makers(game);
        ILookup<string, MasteryTarget> targets = MasteryTargetReader.Read(game, makers).ToLookup(t => t.Entity.Id);
        BankEntity? bank = game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? e) ? e as BankEntity : null;
        var drivable = Targets.Skills(game).Select(s => s.Entity.Id).ToHashSet();

        foreach (Mastery.Task task in Mastery.All(drivable).Where(t => !t.Done && !Mastery.CombatSkills.Contains(t.Entity)))
        {
            var ways = new List<MasteryWay>();
            try
            {
                if (!task.AboutMaterials)
                    foreach (MasteryTarget target in targets[task.Entity])
                        if (MasteryRules.PerAction(task, target) is { } per) ways.Add(new MasteryWay(target, per));
            }
            catch (Exception x) { Queue.Log($"Mastery planner: the task \"{task.Text}\" could not be read: {x.Message}"); ways.Clear(); }

            if (ways.Count == 0)
            {
                book.Skipped.Add((task, drivable.Contains(task.Entity) ? MasteryRules.WhyNot(task) : "the queue cannot drive this skill"));
                continue;
            }
            book.Open.Add(task);
            // the best first: unlocked (else the one unlocked first), its materials can be had, the fewest materials, then the fastest
            book.Ways[task.Id] = ways.OrderBy(w => w.At.Problem == "" ? 0 : 1).ThenBy(w => w.At.Problem == "" ? 0 : w.At.Level)
                .ThenBy(w => w.At.Costs.All(c => Obtainable(c, makers, bank)) ? 0 : 1)
                .ThenBy(w => w.At.Costs.Sum(c => c.Quantity) / (w.PerAction > 0 ? w.PerAction : 1))
                .ThenBy(w => w.At.Seconds > 0 && w.PerAction > 0 ? w.At.Seconds / w.PerAction : double.MaxValue)
                .ToList();
        }
        return book;
    }

    static bool Obtainable((Item Item, int Quantity) cost, Dictionary<Item, List<Maker>> makers, BankEntity? bank) =>
        (bank?.Inventory.GetQuantity(cost.Item) ?? 0) >= cost.Quantity
        || makers.TryGetValue(cost.Item, out List<Maker>? list) && list.Any(m => !m.Hidden && Targets.Unlocked(m.Action, m.Target, out _));

    /// <summary>
    /// The plan for a task done one way, with what the bank holds and the queued steps will leave. With
    /// <paramref name="everything"/> the bank is not used: every material is gathered new.
    /// </summary>
    public static MasteryPlan Plan(Game game, Mastery.Task task, MasteryWay way, IEnumerable<Step>? queued = null, bool everything = false)
    {
        var plan = new MasteryPlan { Task = task, Way = way };
        if (task.Done)
        {
            plan.Problem = Lang.T("mastery_plan.done", "That task is complete now.");
            return plan;
        }
        // (asked again: a level may have been reached since the list was read)
        if (!Targets.Unlocked(way.At.Action, way.At.Target, out string why))
        {
            plan.Problem = Lang.F("mastery_plan.locked", "You cannot do this yet: {why}.", ("why", why));
            return plan;
        }
        List<Step> before = (queued ?? Queue.Steps).ToList();
        var ahead = new MasteryForecast(game);
        // (one with an "only if" may be skipped: not counted)
        foreach (Step step in before.Where(s => s.Until == Until.Mastery && s.If == null && !Planner.IsOver(s))) ahead.Add(step);
        double left = MasteryRules.Left(task, way.At.Entity);
        plan.Left = Math.Max(0, left - ahead.Of(task));
        if (ahead.Has(task) || left > 0 && plan.Left <= 0)
        {
            plan.InQueue = true;
            plan.Problem = Lang.T("mastery_plan.in_queue", "The steps already in the queue complete this task.");
            return plan;
        }
        plan.Actions = Actions(task, plan.Left, way);
        plan.Average = way.PerAction > 0 ? Math.Ceiling(plan.Left / way.PerAction - 1e-9) : 0;

        List<(Item Item, int Quantity)> costs = Costs(task, way);
        if (costs.Count > 0 && plan.Actions > 0)
            plan.Materials = Planner.Compute(game, null!, 0, before, everything: everything, basket: costs.Select(c => (c.Item, c.Quantity * plan.Actions)).ToList(), forecast: ahead.Restart());
        return plan;
    }

    /// <summary>What one action of this way uses up, the bait included when the task asks for it.</summary>
    public static List<(Item Item, int Quantity)> Costs(Mastery.Task task, MasteryWay way)
    {
        var costs = way.At.Costs.ToList();
        if (MasteryRules.NeedsBait(task) && way.At.Bait is { } bait) costs.Add((bait, 1));
        return costs;
    }

    /// <summary>The actions to plan for: a little more than the average where chance has a say.</summary>
    internal static long Actions(Mastery.Task task, double left, MasteryWay way)
    {
        if (left <= 0 || way.PerAction <= 0) return 0;
        double average = left / way.PerAction;
        if (MasteryRules.Uncertain(task, way.At))
        {
            // Three times the spread, like the planner's own margin for a chance: short only about 1 time in 100.
            double chance = Math.Max(0.01, way.At.Success);
            double spread = MasteryRules.FirstTryOnly(task) ? average * (1 - chance) * (1 + 3 * chance) / (chance * chance) : average * (1 - chance) / chance;
            average += Math.Max(average * 0.1 + 2 * Math.Sqrt(average), 3 * Math.Sqrt(spread));
        }
        return (long)Math.Ceiling(average - 1e-9);
    }

    /// <summary>The steps of a plan, in the order they run: the materials first, then the task.</summary>
    public static List<Step> Steps(MasteryPlan plan, int lane = 1)
    {
        if (plan.Problem != "") return new List<Step>();
        List<Step> steps = plan.Materials == null ? new List<Step>() : Planner.StepsFor(plan.Materials, lane);
        // everything new: "make N more", because "until I own N" would be over at once when the bank already holds N
        if (plan.Materials is { Everything: true }) foreach (Step step in steps) step.Until = Until.Made;
        MasteryTarget at = plan.Way.At;
        steps.Add(new Step
        {
            Entity = at.Entity.Id, TargetId = at.Target.Id, Extra = at.Target.Extra,
            Name = $"{at.Entity.DisplayName.Text}: {at.Target.Name}",
            Until = Until.Mastery, Amount = 1, Subject = plan.Task.Id, SubjectName = plan.Task.Text, Lane = lane,
            Bait = MasteryRules.NeedsBait(plan.Task) ? true : null,
        });
        return steps;
    }
}
