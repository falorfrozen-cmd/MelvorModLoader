using System;
using System.Collections.Generic;
using System.Linq;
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
        public const string Gear = "gear";            // "*": the best armour and jewellery there is in the bank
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
                case AutoKinds.Gear: return id == "*" && EntityOf<CombatEntity>(game) != null;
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
        AutoKinds.Gear => Lang.T("auto.goal.gear", "wear the best there is in the bank"),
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
                case AutoKinds.Gear: DoGear(game, step); break;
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

    /// <summary>
    /// Puts on the best armour and jewellery there is in the bank, a slot at a time. The weapon is only changed for a stronger
    /// one of the same kind (the kind decides which skill is trained), and nothing else goes on that would take it off.
    /// </summary>
    static void DoGear(Game game, Step step)
    {
        CombatEntity combat = EntityOf<CombatEntity>(game)!;
        if (Bank(game) is not { } bank) { AutoAlready(step); return; }
        EquipmentCapability weapon = combat.Equipment.CurrentWeapon.Equipment;
        string style = new[] { "Melee", "Ranged", "Magic" }.MaxBy(s => AttackOf(weapon, s))!;
        var worn = new List<string>();
        if (BetterWeapon(combat, bank) is { } stronger)
        {
            combat.ItemEquipping.EquipItem(stronger, 1, combat.Equipment.GetAvailableSlotsForItem(stronger)[0].Slot.Slot);
            if (combat.Equipment.IsItemEquipped(stronger)) worn.Add(stronger.DisplayName.GetPluralText(1));
        }
        var tried = new HashSet<Item>();
        while (worn.Count < 40)
        {
            Item? best = null; EquipmentSlot? where = null; double gain = 0;
            foreach (Item item in bank.Inventory.Stacks.Where(s => s.Quantity > 0 && !s.IsLocked).Select(s => s.Item).Distinct())
            {
                if (tried.Contains(item) || !item.Capabilities.TryGet<EquipmentCapability>(out EquipmentCapability? gear) || gear.CanEquipQuantity || gear.ConsumesOn is { Count: > 0 }) continue;
                if (!GearSlots.Contains(gear.Type.LocalId) || !gear.Requirements.AreMet || combat.Equipment.IsItemEquipped(item)) continue;
                double worth = GearWorth(gear, style);
                foreach (AvailableEquipmentSlot place in combat.Equipment.GetAvailableSlotsForItem(item))
                {
                    if (!Met(place.Slot.Slot.UnlockRequirements) || place.Replaces.Any(r => r.Slot != place.Slot.Slot)) continue;   // (a place still locked, such as the second ring, is none)
                    double better;
                    if (place.Slot.IsEmpty) better = 1000 + worth;
                    else
                    {
                        EquipmentCapability now = place.Slot.Equipped!.Equipment;
                        if (now.Bonuses != null && gear.Bonuses == null) continue;   // (what a special effect is worth cannot be told from the numbers)
                        better = worth - GearWorth(now, style);
                    }
                    if (worth >= 0 && better > gain + 0.001) (best, where, gain) = (item, place.Slot.Slot, better);
                }
            }
            if (best == null || where == null) break;
            tried.Add(best);
            combat.ItemEquipping.EquipItem(best, 1, where);
            if (combat.Equipment.IsItemEquipped(best)) worn.Add(best.DisplayName.GetPluralText(1));
        }
        if (worn.Count == 0) { AutoAlready(step); return; }
        step.Ran = true; s_ranThisRound = true;
        End(step, StepStatus.Done, Lang.F("auto.done_gear", "done: now wearing {items}", ("items", string.Join(", ", worn))));
    }

    /// <summary>The strongest weapon in the bank of the same kind as the one worn (kind, damage, ammo, elements and slots), or null when none is stronger.</summary>
    static Item? BetterWeapon(CombatEntity combat, BankEntity bank)
    {
        var now = combat.Equipment.CurrentWeapon;
        static string Slots(EquipmentCapability g) => string.Join(",", (g.OccupiesSlots ?? Enumerable.Empty<EquipmentSlot>()).Select(s => s.Id).OrderBy(s => s));
        static double Power(EquipmentCapability g) => g.Stats.PowerRatings.Sum(p => (double)p.Value);
        Item? best = null; double most = Power(now.Equipment);
        foreach (Item item in bank.Inventory.Stacks.Where(s => s.Quantity > 0 && !s.IsLocked).Select(s => s.Item).Distinct())
        {
            if (!item.Capabilities.TryGet<WeaponCapability>(out WeaponCapability? weapon) || !item.Capabilities.TryGet<EquipmentCapability>(out EquipmentCapability? gear)) continue;
            if (gear.CanEquipQuantity || gear.ConsumesOn is { Count: > 0 } || !gear.Requirements.AreMet) continue;
            if (weapon.Type != now.Weapon.Type || weapon.DamageType != now.Weapon.DamageType || weapon.RequiredAmmoType != now.Weapon.RequiredAmmoType) continue;
            if (!now.Weapon.Elements.All(weapon.Elements.Contains) || Slots(gear) != Slots(now.Equipment) || Power(gear) <= most) continue;
            (best, most) = (item, Power(gear));
        }
        return best;
    }

    static readonly HashSet<string> GearSlots = new() { "Helmet", "Torso", "Legs", "Boots", "Gloves", "Offhand", "Ring", "Amulet", "Cape" };

    static readonly Dictionary<string, string[]> StyleAttacks = new()
    {
        ["Melee"] = new[] { "StabAttackBonus", "SlashAttackBonus", "CrushAttackBonus", "BlockAttackBonus" },
        ["Ranged"] = new[] { "AccurateAttackBonus", "PowerfulAttackBonus", "LongRangeAttackBonus" },
        ["Magic"] = new[] { "OffensiveAttackBonus", "DefensiveAttackBonus" },
    };

    static double StatOf(EquipmentCapability gear, string stat) => gear.Stats.Stats.Where(s => s.Stat.LocalId == stat).Sum(s => s.Value);

    static double AttackOf(EquipmentCapability gear, string style) => StyleAttacks[style].Average(s => StatOf(gear, s));

    /// <summary>How good a piece is for a fighting style: accuracy, damage (counted three times) and half of its average defence.</summary>
    static double GearWorth(EquipmentCapability gear, string style)
    {
        double damage = style switch { "Ranged" => StatOf(gear, "RangedStrengthBonus"), "Magic" => 100 * StatOf(gear, "MagicDamageBonus"), _ => StatOf(gear, "MeleeStrengthBonus") };
        double defence = StyleAttacks.Values.SelectMany(a => a).Average(a => StatOf(gear, a.Replace("AttackBonus", "DefenceBonus")));
        return AttackOf(gear, style) + 3 * damage + defence / 2;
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
