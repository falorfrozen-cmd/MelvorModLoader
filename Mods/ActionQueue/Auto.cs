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
using GamesByMalcs.Melvor2.Entities.Ranching;

namespace ActionQueue;

/// <summary>
/// The "do" step: the things a player clicks that are not an action (open chests, plant, quests, stars, the path of an
/// Agility course, attack stance, spell, land and animals). TargetId is "kind:id" (see <see cref="AutoKinds"/>). Every
/// step calls what the game's own button calls, after the checks that button makes: it costs the same, needs the same,
/// and nothing is given away. It waits for the steps before it, is over at once, and runs only while the game is open.
/// </summary>
public static partial class Queue
{
    internal static class AutoKinds
    {
        public const string Open = "open";            // item
        public const string Farm = "farm";            // farming recipe: plant it, and keep that category tended; or recipe / number of a plot: once, on that plot
        public const string FarmBest = "farmbest";    // farming category: always the best recipe there are seeds for
        public const string FarmStop = "farmstop";    // farming category: no longer tended
        public const string Plot = "plot";            // farming category: buy its next plot
        public const string Ranch = "ranch";          // animal: land, enclosure, animals
        public const string Enclosure = "enclosure";  // animal: the next tier of its enclosures
        public const string Quest = "quest";          // quest, or "*" for every quest that is open
        public const string Path = "path";            // agility course / path
        public const string Stance = "stance";        // weapon type / attack stance
        public const string Spell = "spell";          // magic spell
        public const string Stars = "stars";          // constellation, or constellation / node
    }

    /// <summary>How many of an item are opened per tick: a large pile does not hold the game up.</summary>
    const int OpenAtOnce = 500;
    /// <summary>Seconds between two rounds of tending.</summary>
    const double TendEvery = 10;
    /// <summary>Repair an enclosure below this share of its maintenance.</summary>
    const double RepairBelow = 0.8;

    /// <summary>What is tended beside the queue for this character: farming category id -> recipe id, and <see cref="TendRanch"/>.</summary>
    static Dictionary<string, string> s_tended = new();
    const string TendRanch = "ranch";
    /// <summary>Tended with the best recipe there are seeds for, chosen anew each time a plot is planted.</summary>
    const string TendBest = "*";
    static double s_tendClock;
    static bool s_tendFailed;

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

    static FarmingRecipe? RecipeOf(FarmingEntity? farming, string id) => farming?.Passive.ActiveCategories.Values.SelectMany(c => c.Recipes).FirstOrDefault(r => r.Id == id);
    static ActiveFarmingCategory? FarmingCategoryOf(FarmingEntity? farming, string id) => farming?.Passive.ActiveCategories.Values.FirstOrDefault(c => c.Data.Id == id);
    static IEnumerable<RanchingEnclosure> FirstEnclosures(RanchingEntity ranching) => ranching.Passive.FirstEnclosureCache.Values.Distinct();
    static RanchingAnimal? AnimalOf(RanchingEntity? ranching, string id) => ranching == null ? null : FirstEnclosures(ranching).SelectMany(e => e.Animals).FirstOrDefault(a => a.Id == id);

    /// <summary>True when this game has what a "do" step is about.</summary>
    internal static bool KnowsAuto(Game game, Step step)
    {
        var (kind, id, part) = AutoParts(step.TargetId);
        try
        {
            switch (kind)
            {
                case AutoKinds.Open: return ItemOf(game, id) is { } item && item.Capabilities.TryGet<OpenableCapability>(out _);
                case AutoKinds.Farm:
                    return EntityOf<FarmingEntity>(game) is { } farm && RecipeOf(farm, id) is { } crop
                        && (part == "" || int.TryParse(part, out int number) && number >= 1 && number <= farm.Passive.ActiveCategories[crop.Category].Plots.Count());
                case AutoKinds.FarmBest:
                case AutoKinds.FarmStop:
                case AutoKinds.Plot: return FarmingCategoryOf(EntityOf<FarmingEntity>(game), id) != null;
                case AutoKinds.Ranch:
                case AutoKinds.Enclosure: return AnimalOf(EntityOf<RanchingEntity>(game), id) != null;
                case AutoKinds.Quest: return EntityOf<QuestsEntity>(game) is { } quests && (id == "*" || quests.Quests.ActiveQuests.Keys.Any(q => q.Id == id));
                case AutoKinds.Path:
                    return EntityOf<AgilityEntity>(game)?.Action.Courses.Values.FirstOrDefault(c => c.Course.Id == id)?.ActivePaths.Keys.Any(p => p.Id == part) == true;
                case AutoKinds.Stance:
                    return game.Data.GetDataRegistryOutput<WeaponType>().GetAllObjects().FirstOrDefault(w => w.Id == id)?.Stances.Any(s => s.Id == part) == true;
                case AutoKinds.Spell: return EntityOf<CombatEntity>(game)?.MagicSpells.ActiveSpells.Keys.Any(s => s.Id == id) == true;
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
        AutoKinds.Farm => Lang.T("auto.goal.farm", "plant it, then harvest and replant beside the queue"),
        AutoKinds.FarmBest => Lang.T("auto.goal.farmbest", "plant the best there are seeds for, harvest and replant beside the queue"),
        AutoKinds.FarmStop => Lang.T("auto.goal.farmstop", "no longer harvest and replant"),
        AutoKinds.Plot => Lang.T("auto.goal.plot", "buy the next plot"),
        AutoKinds.Ranch => Lang.T("auto.goal.ranch", "buy land, an enclosure and animals"),
        AutoKinds.Enclosure => Lang.T("auto.goal.enclosure", "improve its enclosures"),
        AutoKinds.Quest => Lang.T("auto.goal.quest", "accept, hand in, take the reward"),
        AutoKinds.Path => Lang.T("auto.goal.path", "choose this path"),
        AutoKinds.Stance => Lang.T("auto.goal.stance", "fight in this stance"),
        AutoKinds.Spell => Lang.T("auto.goal.spell", "cast this spell"),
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
                case AutoKinds.Farm: DoFarm(game, step, id, part); break;
                case AutoKinds.FarmBest: DoFarmBest(game, step, id); break;
                case AutoKinds.FarmStop: DoFarmStop(step, id); break;
                case AutoKinds.Plot: DoPlot(game, step, id); break;
                case AutoKinds.Ranch: DoRanch(game, step, id); break;
                case AutoKinds.Enclosure: DoEnclosure(game, step, id); break;
                case AutoKinds.Quest: DoQuest(game, step, id); break;
                case AutoKinds.Path: DoPath(game, step, id, part); break;
                case AutoKinds.Stance: DoStance(game, step, id, part); break;
                case AutoKinds.Spell: DoSpell(game, step, id); break;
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

    static void DoFarm(Game game, Step step, string id, string part)
    {
        FarmingEntity farming = EntityOf<FarmingEntity>(game)!;
        FarmingRecipe recipe = RecipeOf(farming, id)!;
        if (Unmet(recipe.Requirements, recipe.DisplayRequirements) is { } needs) { AutoSkip(step, needs); return; }
        ActiveFarmingCategory category = farming.Passive.ActiveCategories[recipe.Category];
        if (!category.Plots.Any(p => p.IsPurchased) && BuyPlot(farming, category, out string why) == null) { AutoSkip(step, why); return; }
        if (part == "")
        {
            foreach (ActiveFarmingPlot plot in category.Plots.Where(p => p.IsPurchased)) plot.SelectRecipe(recipe);
            s_tended[category.Data.Id] = recipe.Id;
        }
        else
        {
            // one plot, once: when it is planted, that plot goes back to what the others are tended with
            if (!category.Plots.ElementAt(int.Parse(part) - 1).IsPurchased) { AutoSkip(step, Lang.T("auto.plot_not_bought", "this plot is not bought yet")); return; }
            s_tended[category.Data.Id + "/" + int.Parse(part)] = recipe.Id;
        }
        s_saveLater = true;
        int planted = TendCategory(farming, category);
        int growing = category.Plots.Count(p => p.PlantedRecipe?.Recipe == recipe);
        AutoDone(step, planted + growing == 0
            ? Lang.T("auto.done_farm_later", "done: planted as soon as there are seeds and a free plot")
            : Lang.F("auto.done_farm", "done: grows on {count:N0} plots and is tended from now on", ("count", growing)));
    }

    static void DoFarmBest(Game game, Step step, string id)
    {
        FarmingEntity farming = EntityOf<FarmingEntity>(game)!;
        ActiveFarmingCategory category = FarmingCategoryOf(farming, id)!;
        if (!category.Plots.Any(p => p.IsPurchased) && BuyPlot(farming, category, out string why) == null) { AutoSkip(step, why); return; }
        s_tended[category.Data.Id] = TendBest;
        s_saveLater = true;
        TendCategory(farming, category);
        int growing = category.Plots.Count(p => p.PlantedRecipe != null);
        AutoDone(step, growing == 0
            ? Lang.T("auto.done_farm_later", "done: planted as soon as there are seeds and a free plot")
            : Lang.F("auto.done_farm", "done: grows on {count:N0} plots and is tended from now on", ("count", growing)));
    }

    static void DoFarmStop(Step step, string id)
    {
        foreach (string once in s_tended.Keys.Where(k => k.StartsWith(id + "/")).ToList()) s_tended.Remove(once);
        if (!s_tended.Remove(id)) { AutoAlready(step); return; }
        s_saveLater = true;
        AutoDone(step, Lang.T("auto.done_farmstop", "done: no longer tended"));
    }

    static void DoPlot(Game game, Step step, string id)
    {
        FarmingEntity farming = EntityOf<FarmingEntity>(game)!;
        ActiveFarmingCategory category = FarmingCategoryOf(farming, id)!;
        if (category.Plots.All(p => p.IsPurchased)) { AutoAlready(step); return; }
        if (BuyPlot(farming, category, out string why) is not { } plot) { AutoSkip(step, why); return; }
        if (s_tended.TryGetValue(id, out string? tended) && RecipeOf(farming, tended) is { } recipe) plot.SelectRecipe(recipe);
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

    /// <summary>
    /// Harvests what is ripe, then composts, plants and waters. A category tended with one recipe leaves each plot the
    /// recipe it has selected, so one the player picks by hand on the Farming page stays. Returns how many plots were planted.
    /// </summary>
    static int TendCategory(FarmingEntity farming, ActiveFarmingCategory category)
    {
        int planted = 0, number = 0;
        s_tended.TryGetValue(category.Data.Id, out string? tended);
        foreach (ActiveFarmingPlot plot in category.Plots)
        {
            string once = category.Data.Id + "/" + ++number;
            bool hasOnce = s_tended.TryGetValue(once, out string? onceId);
            if (!plot.IsPurchased || tended == null && !hasOnce) continue;
            if (plot.CanHarvest) plot.Harvest();
            if (plot.PlantedRecipe == null)   // (the game's CanPlant is also false while no recipe is selected)
            {
                if (hasOnce && RecipeOf(farming, onceId!) is { } wanted) plot.SelectRecipe(wanted);
                else if (tended == TendBest) SelectBest(category, plot);
                else if (plot.SelectedRecipe == null && RecipeOf(farming, tended ?? "") is { } recipe) plot.SelectRecipe(recipe);
                if (!plot.CanPlant || !plot.CanPlantSelectedRecipe()) continue;
                if (plot.SelectedCompost == null && farming.Passive.CompostItems.FirstOrDefault(i => farming.Passive.Inventory.GetQuantity(i) > 0) is { } compost) plot.SelectCompost(compost);
                if (plot.CanCompost && farming.Passive.Inventory.GetQuantity(plot.SelectedCompost) > 0) plot.Compost();
                plot.Plant();
                if (!plot.CanPlant)
                {
                    planted++;
                    if (hasOnce && s_tended.Remove(once)) s_saveLater = true;
                }
            }
            if (plot.PlantedRecipe != null && plot.CanWater) plot.Water();
        }
        return planted;
    }

    /// <summary>Selects the recipe with the most experience that is open and has its seeds in the bank.</summary>
    static void SelectBest(ActiveFarmingCategory category, ActiveFarmingPlot plot)
    {
        foreach (FarmingRecipe recipe in category.Recipes.Where(r => Met(r.Requirements)).OrderByDescending(r => r.BaseExperience))
        {
            plot.SelectRecipe(recipe);
            if (plot.CanPlantSelectedRecipe()) return;
        }
    }

    // ---------------------------------------------------------------- ranching

    static void DoRanch(Game game, Step step, string id)
    {
        RanchingEntity ranching = EntityOf<RanchingEntity>(game)!;
        RanchingAnimal animal = AnimalOf(ranching, id)!;
        if (Unmet(animal.Requirements, animal.DisplayRequirements) is { } needs) { AutoSkip(step, needs); return; }
        var lands = ranching.Passive.ActiveLand.Values;
        bool Holds(ActiveRanchingLand l) => l.ActiveEnclosure?.CurrentEnclosure.Animals.Contains(animal) == true;
        bool worked = false;
        // no enclosure for it with room: build one on land that is empty (an enclosure that stands is never replaced: its animals would be lost)
        if (!lands.Any(l => Holds(l) && l.ActiveEnclosure!.CanAddNewAnimal(animal)))
        {
            if (lands.Any(Holds)) { AutoAlready(step); return; }
            RanchingEnclosure first = FirstEnclosures(ranching).First(e => e.Animals.Contains(animal));
            if (Unmet(first.Requirements, first.DisplayRequirements) is { } locked) { AutoSkip(step, locked); return; }
            if (!CanPay(ranching, first.Costs)) { AutoSkip(step, CannotPay(first.DisplayName.Text, first.Costs)); return; }
            ActiveRanchingLand? free = lands.FirstOrDefault(l => l.IsPurchased && l.ActiveEnclosure == null);
            if (free == null)
            {
                string why = "";
                foreach (ActiveRanchingLand land in lands.Where(l => !l.IsPurchased))
                {
                    if (Unmet(land.Land.Requirements, land.Land.DisplayRequirements) is { } closed) { if (why == "") why = closed; continue; }
                    land.PurchaseLand();
                    if (land.IsPurchased) { free = land; worked = true; break; }
                    if (why == "") why = CannotPay(land.Land.DisplayName.Text, land.Land.Costs);
                }
                if (free == null) { AutoSkip(step, why != "" ? why : Lang.T("auto.no_free_land", "no land is free")); return; }
            }
            free.BuildEnclosure(first);
            if (!Holds(free)) { if (worked) DidWork(step); AutoSkip(step, CannotPay(first.DisplayName.Text, first.Costs)); return; }
            worked = true;
        }
        int bought = 0;
        foreach (ActiveRanchingLand land in lands.Where(Holds))
        {
            ActiveRanchingEnclosure enclosure = land.ActiveEnclosure!;
            while (enclosure.AddNewAnimal(animal, isFree: false)) bought++;
            // (the game's own box: an animal that dies of old age is bought again)
            if (!enclosure.AutoBuyAnimals.Contains(animal)) enclosure.ToggleAutoBuyForAnimal(animal, true);
        }
        s_tended[TendRanch] = "";
        s_saveLater = true;
        if (bought == 0 && !worked) { AutoSkip(step, CannotPay(animal.DisplayName.GetPluralText(1), animal.PurchaseCosts)); return; }
        AutoDone(step, Lang.F("auto.done_bought_animals", "done: bought {count:N0} {animal}", ("count", bought), ("animal", animal.DisplayName.GetPluralText(bought))));
    }

    static void DoEnclosure(Game game, Step step, string id)
    {
        RanchingEntity ranching = EntityOf<RanchingEntity>(game)!;
        RanchingAnimal animal = AnimalOf(ranching, id)!;
        int improved = 0;
        string why = "";
        foreach (ActiveRanchingLand land in ranching.Passive.ActiveLand.Values)
        {
            if (land.ActiveEnclosure is not { } enclosure || !enclosure.CurrentEnclosure.Animals.Contains(animal) || enclosure.NextEnclosure is not { } next) continue;
            if (Unmet(next.Requirements, next.DisplayRequirements) is { } needs) { why = needs; continue; }
            enclosure.UpgradeTo(next);
            if (enclosure.CurrentEnclosure == next) improved++; else why = CannotPay(next.DisplayName.Text, next.Costs);
        }
        if (improved > 0) AutoDone(step, Lang.F("auto.done_improved", "done: improved {count:N0}", ("count", improved)));
        else if (why != "") AutoSkip(step, why);
        else AutoAlready(step);
    }

    static bool CanPay(RanchingEntity ranching, GamesByMalcs.Melvor2.Data.Recipes.RecipeIngredients costs) =>
        ranching.Passive.GetBuildCostsTransaction(costs).Validate() == GamesByMalcs.Melvor2.Core.InventoryWalletTransactions.InventoryWalletTransactionResult.Success;
    static string CannotPay(string what, GamesByMalcs.Melvor2.Data.Recipes.RecipeIngredients costs) =>
        Lang.F("auto.cannot_pay", "cannot pay for {what} ({cost})", ("what", what), ("cost", CostText(costs, 1)));

    // ---------------------------------------------------------------- quests

    static void DoQuest(Game game, Step step, string id)
    {
        QuestsComponent quests = EntityOf<QuestsEntity>(game)!.Quests;
        int did = 0;
        string why = "";
        bool open = false;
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
        }
        if (did > 0)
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
        AutoDone(step, Lang.T("auto.done_chosen", "done: chosen"));
    }

    static void DoStance(Game game, Step step, string id, string part)
    {
        CombatEntity combat = EntityOf<CombatEntity>(game)!;
        WeaponType type = game.Data.GetDataRegistryOutput<WeaponType>().GetAllObjects().First(w => w.Id == id);
        AttackStance stance = type.Stances.First(s => s.Id == part);
        if (combat.Player.GetSelectedStance(type) == stance) { AutoAlready(step); return; }
        combat.Player.SetSelectedStance(type, stance);
        AutoDone(step, Lang.T("auto.done_chosen", "done: chosen"));
    }

    static void DoSpell(Game game, Step step, string id)
    {
        MagicSpellsComponent spells = EntityOf<CombatEntity>(game)!.MagicSpells;
        MagicSpell spell = spells.ActiveSpells.Keys.First(s => s.Id == id);
        if (spells.SelectedSpell?.Data == spell) { AutoAlready(step); return; }
        if (Unmet(spell.UnlockRequirements) is { } needs) { AutoSkip(step, needs); return; }
        if (!spells.AvailableElements.Contains(spell.Element)) { AutoSkip(step, Lang.T("auto.needs_element", "the weapon that is worn cannot cast this element")); return; }
        spells.SelectSpell(spell);
        AutoDone(step, Lang.T("auto.done_chosen", "done: chosen"));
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

    // ---------------------------------------------------------------- beside the queue

    /// <summary>
    /// Tends what "do" steps have set going: farming and ranching run beside every action in the game, so this runs
    /// beside the queue too, also while it is paused. Called on the main thread while the game is open.
    /// </summary>
    internal static void Tend(Game game, double seconds)
    {
        if (s_tendFailed || s_tended.Count == 0 || !ReferenceEquals(game, s_game) || game.Flags.IsOffline || (s_tendClock += seconds) < TendEvery) return;
        s_tendClock = 0;
        try
        {
            if (EntityOf<FarmingEntity>(game) is { } farming)
                foreach (string id in s_tended.Keys.Select(k => k.Split('/')[0]).Distinct().ToList())
                    if (FarmingCategoryOf(farming, id) is { } category) TendCategory(farming, category);
            if (s_tended.ContainsKey(TendRanch) && EntityOf<RanchingEntity>(game) is { } ranching)
            {
                if (ranching.Passive.AnimalsWantingPets > 0) ranching.Passive.PetAllAnimals();
                foreach (ActiveRanchingLand land in ranching.Passive.ActiveLand.Values)
                    if (land.IsPurchased && land.ActiveEnclosure is { Maintenance: < RepairBelow } enclosure) enclosure.Repair();
            }
        }
        catch (Exception e)
        {
            s_tendFailed = true;   // (once, not every ten seconds; the next character opened tries again)
            Log("Tending the farm or the ranch failed and is off until a character is opened again: " + e);
            Trace("tending failed: " + e.Message);
        }
    }
}
