using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.SlayerTasks;

namespace ActionQueue;

/// <summary>
/// A slayer step's "only these monsters, reroll the rest": it fights only the tasks for the monsters it lists (its
/// loadout rules for single monsters), and pays the master for another task until one of them comes up.
/// A reroll costs coins, so nothing is paid before it is sure that a monster of the list can come up and be fought.
/// Such a step only runs while the game is open.
/// </summary>
public static partial class Queue
{
    /// <summary>The most rerolls in a row for one task. With 1 good monster of 24 that fails about once in 5,000 searches.</summary>
    public const int MostRerolls = 200;

    /// <summary>The most coins a step can be told to keep.</summary>
    public const long MaxKeepCoins = 1_000_000_000;

    /// <summary>The monsters the step lists.</summary>
    static IEnumerable<LoadoutRule> Listed(Step step) => step.Loadouts?.Where(r => r.Monster) ?? Enumerable.Empty<LoadoutRule>();

    /// <summary>The master's task now is a monster of the list, and it can be fought.</summary>
    static bool TaskIsListed(Step step) => Targets.Master(step.TargetId) is { CurrentTask: { } task } master
        && Listed(step).Any(r => r.Against == task.Id) && Targets.CanFightTask(master, task);

    /// <summary>
    /// Gets the master to a task of the list: the first task if there is none yet (free), then rerolls. False, with the
    /// reason, when no monster of the list can come up, when the coins to keep are reached, or after <see cref="MostRerolls"/>.
    /// </summary>
    static bool RerollToListed(Step step, out string problem)
    {
        problem = "";
        if (Targets.Master(step.TargetId) is not { } master) { problem = Targets.W("targets.no_longer_exists_game", "it no longer exists in the game"); return false; }
        if (!master.Data.UnlockRequirements.AreMet) { problem = Targets.W("targets.slayer_master_not_unlocked_yet", "this slayer master is not unlocked yet"); return false; }
        if (TaskIsListed(step)) return true;
        if (!Listed(step).Any(r => Targets.ChanceOf(master, r.Against) == TaskChance.Open)) { problem = NoneCanCome(master, step); return false; }
        if (master.CurrentTask == null) master.StartInitialTask();

        long keep = step.KeepCoins ?? 0, paid = 0;
        int rerolls = 0;
        string currency = master.Stats.RerollCost.Value.Currency.DisplayName.Text;
        while (!TaskIsListed(step))
        {
            long cost = master.Stats.RerollCost.Value.Quantity, have = Targets.RerollCoins(master);
            if (rerolls >= MostRerolls)
                problem = Lang.F("reroll.too_many", "no monster of its list came up in {count} rerolls", ("count", rerolls));
            else if (have - cost < keep)
                problem = keep > 0
                    ? Lang.F("reroll.coins_keep", "{have:N0} {currency} left, a reroll costs {cost:N0} and {keep:N0} are kept", ("have", have), ("currency", currency), ("cost", cost), ("keep", keep))
                    : Lang.F("reroll.coins", "{have:N0} {currency} left, a reroll costs {cost:N0}", ("have", have), ("currency", currency), ("cost", cost));
            else
            {
                master.RerollTask();
                rerolls++;
                paid += have - Targets.RerollCoins(master);
                continue;
            }
            break;
        }
        if (rerolls > 0) Trace($"{Number(step)}: {rerolls} reroll(s) for {paid:N0} {currency}, the task is now {master.CurrentTask?.Id}");
        return problem == "";
    }

    /// <summary>Why no monster of the list can come up, one reason for each ("Golbin is blocked, Bat is not one of this master's").</summary>
    static string NoneCanCome(ActiveSlayerMaster master, Step step)
    {
        var why = Listed(step).Select(r => Targets.ChanceOf(master, r.Against) switch
        {
            TaskChance.Blocked => Lang.F("reroll.blocked", "{monster} is blocked", ("monster", r.AgainstName)),
            TaskChance.Locked => Lang.F("reroll.locked", "{monster} cannot be fought yet", ("monster", r.AgainstName)),
            _ => Lang.F("reroll.not_masters", "{monster} is not one of this master's", ("monster", r.AgainstName)),
        }).ToList();
        return why.Count == 0 ? Lang.T("reroll.empty", "no monster is on its list")
            : Lang.F("reroll.none_can_come", "no monster of its list can come up ({reasons})", ("reasons", string.Join(", ", why)));
    }

    /// <summary>
    /// A fight that could not be fought whatever comes up (out of ammo, and no monster of the list brings another loadout):
    /// known before a coin is spent.
    /// </summary>
    static bool CannotFightAnyListed(Game game, Step step, out string why)
    {
        why = Listed(step).All(r => r.Loadout == "") ? CannotAttack(game) : "";
        return why != "";
    }

    /// <summary>
    /// While the game works out the time it was closed, a step that rerolls is over: it does not fight, reroll or wait, and the
    /// queue goes on with the next one. A lag or a short sleep the game catches up on (up to a minute) is off the main
    /// thread too, but not "offline" to the game: the step goes on through that. True when the step was ended.
    /// </summary>
    static bool EndsWhileClosed(Game game, Step step, ActionComponent? running)
    {
        if (step.OnlyListed != true || Targets.OnMainThread || !game.Flags.IsOffline) return false;
        string why = Lang.T("reroll.game_closed", "it only runs while the game is open");
        if (running != null && Reached(game, step)) End(step, StepStatus.Done, DoneText(game, step));
        else if (step.Ran) End(step, StepStatus.Done, Lang.F("state.done_because", "done: {why}", ("why", why)));
        else End(step, StepStatus.Skipped, Lang.F("state.skipped_because", "skipped: {why}", ("why", why)));
        if (running is { IsStarted: true } && !running.TryStop()) running.TryStop(force: true);
        return true;
    }

    /// <summary>
    /// A running step whose master has a task that is not on the list (the last one was completed): rerolls. True when the
    /// step is over instead: a goal is reached, or there is no way to a monster of the list.
    /// </summary>
    static bool EndsWithoutListed(Game game, Step step, ActionComponent action)
    {
        string done = Reached(game, step) ? DoneText(game, step)   // (reached with this very kill: no coins for a task it does not need)
            : RerollToListed(step, out string problem) ? "" : Lang.F("state.done_because", "done: {why}", ("why", problem));
        if (done == "") return false;
        if (!action.TryStop()) action.TryStop(force: true);
        End(step, StepStatus.Done, done);
        return true;
    }

    /// <summary>"Only" and its coins in their one shape: a slayer step's only, and no coins to keep without it.</summary>
    internal static void CleanOnly(Step step)
    {
        if (step.OnlyListed != true || step.Entity != CombatId || step.Extra != Targets.Slayer) step.OnlyListed = null;
        step.KeepCoins = step.OnlyListed == true && step.KeepCoins is > 0 and var coins ? coins : null;
    }

    /// <summary>"only Golbin, Bat (rerolls the rest)", after the step's goals.</summary>
    internal static string OnlyText(Step step) => Lang.F("goal.only_listed", "only {monsters} (rerolls the rest)", ("monsters", string.Join(", ", Listed(step).Select(r => r.AgainstName))));

    /// <summary>For the step's tooltip: its rules, and the coins it keeps.</summary>
    public static string RulesText(Step step) => LoadoutsText(step.Loadouts)
        + (step.KeepCoins is { } coins ? "\n" + Lang.F("goal.keep_coins", "keeps at least {coins:N0} coins when it rerolls", ("coins", coins)) : "");
}
