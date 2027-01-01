using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2.Components.ItemBurying;
using GamesByMalcs.Melvor2.Components.Prayers;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Components.MagicSpells;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology;
using GamesByMalcs.Melvor2.Entities.Bank;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Farming;
using GamesByMalcs.Melvor2.Entities.Quests;

namespace ActionQueue;

/// <summary>
/// The "do" step: the things a player clicks that are not an action (open chests, buy a plot, quests, stars, the path of an
/// Agility course, attack stance, spell). TargetId is "kind:id" (see <see cref="AutoKinds"/>). Every
/// step calls what the game's own button calls, after the checks that button makes: it costs the same, needs the same,
/// and nothing is given away. It waits for the steps before it, is over at once, and runs only while the game is open.
/// </summary>
public static partial class Queue
{
    internal static class AutoKinds
    {
        public const string Open = "open";            // item
        public const string Plot = "plot";            // farming category: buy its next plot
        public const string Quest = "quest";          // quest, or "*" for every quest that is open
        public const string Path = "path";            // agility course / path
        public const string Stance = "stance";        // weapon type / attack stance
        public const string Spell = "spell";          // magic spell
        public const string Prayer = "prayer";        // prayer, or prayer / slot number (1 is the first)
        public const string Bury = "bury";            // item
        public const string Stars = "stars";          // constellation, or constellation / node
    }

    /// <summary>How many of an item are opened per tick: a large pile does not hold the game up.</summary>
    const int OpenAtOnce = 500;

    internal static (string Kind, string Id, string Part) AutoParts(string target)
    {
        int colon = target.IndexOf(':');
        if (colon < 0) return (target, "", "");
        string id = target[(colon + 1)..];
        int slash = id.IndexOf('/');
        return slash < 0 ? (target[..colon], id, "") : (target[..colon], id[..slash], id[(slash + 1)..]);
    }

    internal static T? EntityOf<T>(Game game) where T : GameEntity
    {
        try { return game.Entities.GetAllObjects().OfType<T>().FirstOrDefault(); }
        catch (Exception) { return null; }
    }

    static bool Met(ConditionGroup? needs) => needs == null || needs.AreMet;
    static string? Unmet(params ConditionGroup?[] needs) => needs.FirstOrDefault(n => !Met(n)) is { } n ? Needs(n) : null;

    static ActiveFarmingCategory? FarmingCategoryOf(FarmingEntity? farming, string id) => farming?.Passive.ActiveCategories.Values.FirstOrDefault(c => c.Data.Id == id);

    /// <summary>True when this game has what a "do" step is about.</summary>
    internal static bool KnowsAuto(Game game, Step step)
    {
        var (kind, id, part) = AutoParts(step.TargetId);
        try
        {
            switch (kind)
            {
                case AutoKinds.Open: return ItemOf(game, id) is { } item && item.Capabilities.TryGet<OpenableCapability>(out _);
                case AutoKinds.Plot: return FarmingCategoryOf(EntityOf<FarmingEntity>(game), id) != null;
                case AutoKinds.Quest: return EntityOf<QuestsEntity>(game) is { } quests && (id == "*" || quests.Quests.ActiveQuests.Keys.Any(q => q.Id == id));
                case AutoKinds.Path:
                    return EntityOf<AgilityEntity>(game)?.Action.Courses.Values.FirstOrDefault(c => c.Course.Id == id)?.ActivePaths.Keys.Any(p => p.Id == part) == true;
                case AutoKinds.Stance:
                    return game.Data.GetDataRegistryOutput<WeaponType>().GetAllObjects().FirstOrDefault(w => w.Id == id)?.Stances.Any(s => s.Id == part) == true;
                case AutoKinds.Spell: return EntityOf<CombatEntity>(game)?.MagicSpells.ActiveSpells.Keys.Any(s => s.Id == id) == true;
                case AutoKinds.Prayer: return PrayerOf(game, id) is { } prayer && (part == "" || int.TryParse(part, out int place) && place >= 1 && place <= PlacesFor(game, prayer).Count);
                case AutoKinds.Bury: return ItemOf(game, id) is { } bone && bone.Capabilities.TryGet<BuryCapability>(out _);
                case AutoKinds.Stars:
                    return EntityOf<AstrologyEntity>(game)?.Action.ActiveConstellations.Keys.FirstOrDefault(c => c.Id == id) is { } stars
                        && (part == "" || stars.MinorNodes.Concat(stars.MajorNodes).Any(n => n.Id == part));
            }
        }
        catch (Exception) { }
        return false;
    }

    /// <summary>The goal column of a "do" step.</summary>
    internal static string AutoGoal(string target) => AutoParts(target).Kind switch
    {
        AutoKinds.Open => Lang.T("auto.goal.open", "open all of them"),
        AutoKinds.Plot => Lang.T("auto.goal.plot", "buy the next plot"),
        AutoKinds.Quest => Lang.T("auto.goal.quest", "accept, hand in, take the reward"),
        AutoKinds.Path => Lang.T("auto.goal.path", "choose this path"),
        AutoKinds.Stance => Lang.T("auto.goal.stance", "fight in this stance"),
        AutoKinds.Spell => Lang.T("auto.goal.spell", "cast this spell"),
        AutoKinds.Prayer => Lang.T("auto.goal.prayer", "pray this in every fight"),
        AutoKinds.Bury => Lang.T("auto.goal.bury", "bury all of them"),
        AutoKinds.Stars => Lang.T("auto.goal.stars", "unlock what can be unlocked"),
        _ => "",
    };

    /// <summary>A "do" step: once what comes before it is over, does its one thing.</summary>
    static void Do(Game game, Step step)
    {
        if (EarlierAtWork(step)) { Wait(step, Lang.T("queue.waiting_steps_before_finish", "waiting: for the steps before it to finish")); return; }
        if (!TakeIf(game, step)) return;
        if (!Targets.OnMainThread)
        {
            string later = Lang.T("auto.waits_game_open", "waits for the game to be open");
            if (step.State != later) { step.Run = RunState.Waiting; Say(step, StepStatus.Waiting, later); Trace($"{Number(step)}: {later}"); }
            return;
        }
        if (!KnowsAuto(game, step)) { End(step, StepStatus.Skipped, Lang.T("auto.skipped_not_in_game", "skipped: this is not in this game")); return; }
        var (kind, id, part) = AutoParts(step.TargetId);
        try
        {
            switch (kind)
            {
                case AutoKinds.Open: DoOpen(game, step, id); break;
                case AutoKinds.Plot: DoPlot(game, step, id); break;
                case AutoKinds.Quest: DoQuest(game, step, id); break;
                case AutoKinds.Path: DoPath(game, step, id, part); break;
                case AutoKinds.Stance: DoStance(game, step, id, part); break;
                case AutoKinds.Spell: DoSpell(game, step, id); break;
                case AutoKinds.Prayer: DoPrayer(game, step, id, part); break;
                case AutoKinds.Bury: DoBury(game, step, id); break;
                case AutoKinds.Stars: DoStars(game, step, id, part); break;
            }
        }
        catch (Exception e)
        {
            Log($"The step '{step.Name}' failed: {e}");
            End(step, StepStatus.Skipped, Lang.T("auto.skipped_failed", "skipped: it did not work (see the log)"));
        }
    }

    /// <summary>Marks that the step changed something (an empty round of a queue that goes round must end).</summary>
    static void DidWork(Step step) { step.Ran = true; s_ranThisRound = true; s_workedThisRound = true; s_laneRan.Add(LaneOf(step)); }
    static void AutoDone(Step step, string text) { DidWork(step); End(step, StepStatus.Done, text); }
    /// <summary>A choice is no work (see <see cref="Step.IsChoice"/>): two stances in a queue that goes round must not keep it going for ever.</summary>
    static void AutoChosen(Step step) { step.Ran = true; s_ranThisRound = true; End(step, StepStatus.Done, Lang.T("auto.done_chosen", "done: chosen")); }
    static void AutoAlready(Step step) => End(step, StepStatus.Done, Lang.T("auto.done_already", "done: nothing to do"));
    static void AutoSkip(Step step, string needs) => End(step, StepStatus.Skipped, Lang.F("auto.skipped_needs", "skipped: {needs}", ("needs", needs)));

    // ---------------------------------------------------------------- opening

    static void DoOpen(Game game, Step step, string id)
    {
        if (Bank(game) is not { } bank || ItemOf(game, id) is not { } item) { AutoAlready(step); return; }
        item.Capabilities.TryGet<OpenableCapability>(out OpenableCapability? opens);
        if (Unmet(opens?.Requirements) is { } needs) { AutoSkip(step, needs); return; }
        int have = bank.Inventory.GetQuantity(item);
        if (have <= 0)
        {
            if (step.Ran) End(step, StepStatus.Done, Lang.T("auto.done_opened", "done: opened all of them")); else AutoAlready(step);
            return;
        }
        var opened = bank.ItemOpening.OpenItem(item, Math.Min(have, OpenAtOnce));
        if (opened.Count > 0) DidWork(step);
        if (opened.Count <= 0 || opened.WasStopped) { End(step, StepStatus.Skipped, Lang.T("auto.skipped_bank_full", "skipped: the bank is full")); return; }
        Trace($"{Number(step)}: opened {opened.Count:N0}");
        if (bank.Inventory.GetQuantity(item) <= 0) End(step, StepStatus.Done, Lang.T("auto.done_opened", "done: opened all of them"));
        else Wait(step, Lang.T("auto.waiting_opening", "waiting: opening the rest"));
    }

    // ---------------------------------------------------------------- farming

    static void DoPlot(Game game, Step step, string id)
    {
        FarmingEntity farming = EntityOf<FarmingEntity>(game)!;
        ActiveFarmingCategory category = FarmingCategoryOf(farming, id)!;
        if (category.Plots.All(p => p.IsPurchased)) { AutoAlready(step); return; }
        if (BuyPlot(farming, category, out string why) is not { } plot) { AutoSkip(step, why); return; }
        AutoDone(step, Lang.F("auto.done_bought", "done: bought {what}", ("what", plot.Plot.DisplayName.Text)));
    }

    /// <summary>Buys the first plot of a category that is open and can be paid for (the game's Purchase does not look at a plot's requirements).</summary>
    static ActiveFarmingPlot? BuyPlot(FarmingEntity farming, ActiveFarmingCategory category, out string why)
    {
        why = "";
        foreach (ActiveFarmingPlot plot in category.Plots.Where(p => !p.IsPurchased))
        {
            if (Unmet(plot.Plot.Requirements, plot.Plot.DisplayRequirements) is { } needs) { if (why == "") why = needs; continue; }
            plot.Purchase();
            if (plot.IsPurchased) return plot;
            if (why == "") why = Lang.F("auto.cannot_pay", "cannot pay for {what} ({cost})", ("what", plot.Plot.DisplayName.Text), ("cost", CostText(plot.Plot.Costs, 1)));
        }
        return null;
    }

    // ---------------------------------------------------------------- quests

    static void DoQuest(Game game, Step step, string id)
    {
        QuestsComponent quests = EntityOf<QuestsEntity>(game)!.Quests;
        int did = 0;
        string why = "";
        bool open = false, full = false;
        foreach (ActiveQuest quest in quests.ActiveQuests.Values.Where(q => id == "*" || q.Data.Id == id).ToList())
        {
            if (quest.State == QuestState.Claimed) continue;
            if (Unmet(quest.Requirements, quest.DisplayRequirements) is { } needs && quest.State == QuestState.Unstarted) { why = needs; continue; }
            // handing in one step opens the next: go on until nothing more can be done (bounded, as a safety net)
            for (int round = 0; round < 100; round++)
            {
                int now = Advance(quests, quest);
                if (now == 0) break;
                did += now;
            }
            if (quest.State != QuestState.Claimed) open = true;
            if (quest.State == QuestState.Completed) full = true;   // (only a reward there is no room for is left behind)
        }
        if (did == 0 && full) End(step, StepStatus.Skipped, Lang.T("auto.skipped_bank_full", "skipped: the bank is full"));
        else if (did > 0)
            AutoDone(step, open ? Lang.T("auto.done_quest_part", "done: handed in what there was, the quest is still open") : Lang.T("auto.done_quest", "done: quest finished"));
        else if (open) End(step, StepStatus.Skipped, Lang.T("auto.skipped_quest_open", "skipped: the quest still needs something"));
        else if (why != "" && id != "*") AutoSkip(step, why);
        else AutoAlready(step);
    }

    /// <summary>Presses each button of the quest's page that is enabled now: accept, give, confirm, claim. Returns how many.</summary>
    static int Advance(QuestsComponent quests, ActiveQuest quest)
    {
        if (quest.State == QuestState.Unstarted) { quest.Start(); return 1; }
        if (quest.State == QuestState.Completed) return quests.ClaimRewards(quest) ? 1 : 0;
        if (quest.State != QuestState.InProgress) return 0;
        int did = 0;
        foreach (ActiveQuestStep part in quest.ActiveSteps.Where(s => s.State == QuestStepState.Active).ToList())
            foreach (ActiveQuestTask task in part.ActiveTasks.Where(t => t.State == QuestStepState.Active).ToList())
            {
                if (task.Costs != null && !task.CostsMet && quests.ExecuteTaskCosts(task)) did++;
                if (task.State == QuestStepState.Active && task.ConditionGoals is { AreMet: true } && !task.ConditionGoalsConfirmed) { task.ConfirmConditionGoals(); did++; }
            }
        return did;
    }

    // ---------------------------------------------------------------- choices

    static void DoPath(Game game, Step step, string id, string part)
    {
        ActiveAgilityCourse course = EntityOf<AgilityEntity>(game)!.Action.Courses.Values.First(c => c.Course.Id == id);
        ActiveAgilityCoursePath path = course.ActivePaths.First(p => p.Key.Id == part).Value;
        if (course.SelectedPath == path) { AutoAlready(step); return; }
        if (Unmet(course.Course.Requirements, course.Course.DisplayRequirements) is { } needs) { AutoSkip(step, needs); return; }
        course.SelectPath(path);
        AutoChosen(step);
    }

    static void DoStance(Game game, Step step, string id, string part)
    {
        CombatEntity combat = EntityOf<CombatEntity>(game)!;
        WeaponType type = game.Data.GetDataRegistryOutput<WeaponType>().GetAllObjects().First(w => w.Id == id);
        AttackStance stance = type.Stances.First(s => s.Id == part);
        if (combat.Player.GetSelectedStance(type) == stance) { AutoAlready(step); return; }
        combat.Player.SetSelectedStance(type, stance);
        AutoChosen(step);
    }

    static void DoSpell(Game game, Step step, string id)
    {
        MagicSpellsComponent spells = EntityOf<CombatEntity>(game)!.MagicSpells;
        MagicSpell spell = spells.ActiveSpells.Keys.First(s => s.Id == id);
        if (spells.SelectedSpell?.Data == spell) { AutoAlready(step); return; }
        if (Unmet(spell.UnlockRequirements) is { } needs) { AutoSkip(step, needs); return; }
        if (!spells.AvailableElements.Contains(spell.Element)) { AutoSkip(step, Lang.T("auto.needs_element", "the weapon that is worn cannot cast this element")); return; }
        spells.SelectSpell(spell);
        AutoChosen(step);
    }

    static Prayer? PrayerOf(Game game, string id) => EntityOf<CombatEntity>(game)?.Prayer.ActivePrayers.Keys.FirstOrDefault(p => p.Id == id);

    /// <summary>The places of the game's prayer bar this prayer fits into, in the game's order.</summary>
    static List<PrayerSlot> PlacesFor(Game game, Prayer prayer) => EntityOf<CombatEntity>(game)!.Prayer.Config.PrayerSlots.Where(s => s.FitsType == prayer.FitsInSlot).ToList();

    /// <summary>Puts a prayer into its place (no place given: the first free one, or else the first). What was there is no longer prayed.</summary>
    static void DoPrayer(Game game, Step step, string id, string part)
    {
        CombatPrayerComponent prayers = EntityOf<CombatEntity>(game)!.Prayer;
        Prayer prayer = PrayerOf(game, id)!;
        if (prayers.IsPrayerSelected(prayer)) { AutoAlready(step); return; }
        if (Unmet(prayer.UnlockRequirements) is { } needs) { AutoSkip(step, needs); return; }
        List<PrayerSlot> places = PlacesFor(game, prayer);
        PrayerSlot? place = part != "" ? places[int.Parse(part) - 1]
            : places.FirstOrDefault(p => Met(p.UnlockRequirements) && prayers.ActiveSlots[p].Selected == null) ?? places.FirstOrDefault(p => Met(p.UnlockRequirements));
        if (place == null || Unmet(place.UnlockRequirements) is not null) { AutoSkip(step, Unmet((place ?? places.FirstOrDefault())?.UnlockRequirements) ?? Lang.T("auto.no_prayer_place", "a free place for this prayer")); return; }
        prayers.SelectPrayerInSlot(prayer, place);
        if (prayers.IsPrayerSelected(prayer)) AutoChosen(step); else AutoSkip(step, Lang.T("auto.no_prayer_place", "a free place for this prayer"));
    }

    static void DoBury(Game game, Step step, string id)
    {
        if (Bank(game) is not { } bank || ItemOf(game, id) is not { } item) { AutoAlready(step); return; }
        int have = bank.Inventory.GetQuantity(item);
        if (have <= 0) { AutoAlready(step); return; }
        if (bank.Inventory.Stacks.Any(s => s.Item == item && s.IsLocked)) { End(step, StepStatus.Skipped, Lang.F("queue.skipped_locked_your_bank", "skipped: {name} is locked in your bank", ("name", item.DisplayName.GetPluralText(2)))); return; }   // (as a sale: a lock means "keep")
        bank.ItemBurying.BuryItem(item, bank.ItemBurying.GetItemStats(item), have);
        AutoDone(step, Lang.F("auto.done_buried", "done: buried {count:N0}", ("count", have - bank.Inventory.GetQuantity(item))));
    }

    static void DoStars(Game game, Step step, string id, string part)
    {
        ActiveAstrologyConstellation stars = EntityOf<AstrologyEntity>(game)!.Action.ActiveConstellations.Values.First(c => c.Constellation.Id == id);
        int unlocked = 0;
        // one major star is asked for: the small ones first (they open the major ones), then that one
        AstrologyNode? wanted = part == "" ? null : stars.Constellation.MinorNodes.Concat(stars.Constellation.MajorNodes).First(n => n.Id == part);
        if (wanted != null && (stars.IsMinorNodeUnlocked(wanted) || stars.IsMajorNodeUnlocked(wanted))) { AutoAlready(step); return; }
        if (wanted != null && stars.UnlockMinorNode(wanted)) unlocked++;
        foreach (AstrologyNode node in stars.Constellation.MinorNodes) if (stars.UnlockMinorNode(node)) unlocked++;
        foreach (AstrologyNode node in stars.Constellation.MajorNodes) if ((wanted == null || node == wanted) && stars.UnlockMajorNode(node)) unlocked++;
        if (unlocked > 0) AutoDone(step, Lang.F("auto.done_unlocked", "done: unlocked {count:N0}", ("count", unlocked)));
        else if (wanted != null || stars.MinorNodeUnlockCount < stars.Constellation.MinorNodes.Count) AutoSkip(step, Lang.T("auto.needs_knowledge", "needs more knowledge of this constellation"));
        else AutoAlready(step);
    }
}
