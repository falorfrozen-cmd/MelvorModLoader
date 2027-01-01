using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.ArtisanAction;
using GamesByMalcs.Melvor2.Components.CategorizedCraftingAction;
using GamesByMalcs.Melvor2.Components.CraftingAction;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Recipes;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Cooking;
using GamesByMalcs.Melvor2.Entities.Firemaking;
using GamesByMalcs.Melvor2.Entities.Fishing;
using GamesByMalcs.Melvor2.Entities.Herblore;
using GamesByMalcs.Melvor2.Entities.Hunting;
using GamesByMalcs.Melvor2.Entities.Mining;
using GamesByMalcs.Melvor2.Entities.Thieving;
using GamesByMalcs.Melvor2.Entities.Woodcutting;

namespace ActionQueue;

/// <summary>Reads from the game everything the skills (not combat) can do right now. Nothing is changed.</summary>
public static class MasteryTargetReader
{
    public static List<MasteryTarget> Read(Game game, IReadOnlyDictionary<GamesByMalcs.Melvor2.Data.Items.Item, List<Maker>> makers, string? only = null)
    {
        var all = new List<MasteryTarget>();
        // the planner's times, per action and target (the same that "Plan an item" shows)
        var seconds = makers.Values.SelectMany(l => l).GroupBy(m => (m.Action, m.Target.Id)).ToDictionary(g => g.Key, g => g.First().Seconds);
        foreach ((GameEntity entity, ActionComponent action) in Targets.Skills(game))
        {
            if (action is CombatActionComponent) continue;
            if (only != null && entity.Id != only) continue;
            try
            {
                HashSet<string> hidden = Catalog.HiddenIds(game, action);
                var found = new List<MasteryTarget>();
                Collect(action, found);
                foreach (MasteryTarget t in found)
                {
                    if (hidden.Contains(t.Target.Id)) continue;
                    t.Entity = entity;
                    t.Action = action;
                    t.Level = Level(t.Data, entity);
                    if (seconds.TryGetValue((action, t.Target.Id), out double known) && known > 0) t.Seconds = known;
                    t.Problem = Targets.Unlocked(action, t.Target, out string why) ? "" : why;
                    all.Add(t);
                }
            }
            catch (Exception e) { Queue.Log($"Mastery planner: {entity.DisplayName.Text} could not be read: {e.Message}"); }
        }
        return all;
    }

    static MasteryTarget New(string id, string name, object data) => new()
    {
        Target = new Target(id, name), Data = data, Xp = Number(data, "BaseExperience"),
    };

    static double Number(object data, string property) =>
        data.GetType().GetProperty(property)?.GetValue(data) is IConvertible value ? Convert.ToDouble(value) : 0;

    /// <summary>The level of the skill itself that a target asks for; 0 when it asks for none.</summary>
    static int Level(object data, GameEntity skill) =>
        data.GetType().GetProperty("Requirements")?.GetValue(data) is ConditionGroup needs
            ? needs.Conditions.OfType<LevelCondition>().Where(l => l.Component?.Entity is not { } of || ReferenceEquals(of, skill))
                .Select(l => (int)l.Level).DefaultIfEmpty(0).Max() : 0;

    /// <summary>A chance as 0..1 (some of the game's chances are written in percent).</summary>
    static double Chance(double value) => Math.Clamp(value > 1 ? value / 100 : value, 0, 1);

    static void Collect(ActionComponent action, List<MasteryTarget> list)
    {
        switch (action)
        {
            case WoodcuttingActionComponent c:
                foreach ((WoodcuttingRecipe recipe, WoodcuttingTree tree) in c.Trees)
                {
                    MasteryTarget t = New(recipe.Id, recipe.DisplayName.Text, recipe);
                    t.Health = tree.Stats.MaxHealth.Value;
                    t.Drops.Add(new MasteryDrop(recipe.Product.Item, tree.Stats.ProductQuantity.Value, true, true));
                    foreach (var p in recipe.RandomProductsPerCut)
                        t.Drops.Add(new MasteryDrop(p.Item, p.Quantity * Chance(p.Chance), false, false));
                    foreach (var p in recipe.RandomProductsPerHit)   // (how many hits a tree takes is not told in advance)
                        t.Drops.Add(new MasteryDrop(p.Item, 0, false, false));
                    list.Add(t);
                }
                break;

            case MiningActionComponent c:
                foreach ((MiningRecipe recipe, MiningRock rock) in c.Rocks)
                {
                    MasteryTarget t = New(recipe.Id, recipe.DisplayName.Text, recipe);
                    t.Drops.Add(new MasteryDrop(recipe.Product.Item, rock.Stats.ProductQuantity.Value, true, true));
                    foreach (var p in recipe.RandomProductsPerHit)
                        t.Drops.Add(new MasteryDrop(p.Item, 0, false, false));
                    list.Add(t);
                }
                break;

            case FishingActionComponent c:
                foreach (ActiveFishingRecipe spot in c.Locations.Values.SelectMany(l => l.Recipes))
                {
                    MasteryTarget t = New(spot.Recipe.Id, spot.Recipe.DisplayName.Text, spot.Recipe);
                    t.Success = Chance(spot.Stats.FishChance.Value);
                    var fish = spot.Recipe.RandomProducts.Items.ToList();
                    double weights = fish.Sum(p => (double)p.Weight);
                    if (weights > 0)
                        foreach (FishingProduct p in fish)
                            t.Drops.Add(new MasteryDrop(p.Item, t.Success * p.Weight / weights * (p.MinQuantity + p.MaxQuantity) / 2.0, true, false));
                    foreach (var p in spot.Recipe.SpecialProducts)
                        t.Drops.Add(new MasteryDrop(p.Item, p.Quantity * Chance(p.Chance), false, false));
                    if (spot.Recipe.JunkItem != null) t.Drops.Add(new MasteryDrop(spot.Recipe.JunkItem, 0, false, false));
                    list.Add(t);
                }
                break;

            case ArtisanActionComponent c: Crafting(c, list, r => r.Stats.Steps.Value, _ => 1); break;
            case CookingActionComponent c: Crafting(c, list, _ => 1, r => r.Stats.SuccessChance.Value); break;
            case FiremakingActionComponent c:
                Crafting(c, list, _ => 1, _ => 1);
                // ash and charcoal are not among a fire's stats: read them from the recipe
                foreach (MasteryTarget t in list)
                    if (t.Data is FiremakingRecipe fire)
                        foreach (var p in fire.Products) t.Drops.Add(new MasteryDrop(p.Item, p.Quantity * Chance(p.Chance), false, false));
                break;
            case HerbloreActionComponent c: Crafting(c, list, _ => 1, _ => 1); break;

            case ThievingActionComponent c:
                foreach ((ThievingRecipe recipe, ActiveThievingRecipe active) in c.ActiveRecipes)
                {
                    MasteryTarget t = New(recipe.Id, recipe.DisplayName.Text, recipe);
                    t.Success = Chance(active.Stats.SuccessChance.Value);
                    // (a skipped stage counts as done: on average that is so many stages fewer to do)
                    t.Stages = Math.Max(1, active.Stats.MaxStages.Value / (1 + Chance(active.Stats.SkipStageChance.Total.Value)));
                    t.Xp *= t.Success / t.Stages;
                    t.Seconds = active.Stats.Interval.Value / 1000.0;
                    Loot(t, recipe.CommonDropTable?.Items.Select(d => (d.Item, (d.MinQuantity + d.MaxQuantity) / 2.0, (double)d.Weight)), t.Success * Chance(active.Stats.CommonLootChance.Value));
                    Loot(t, recipe.RareDropTable?.Items.Select(d => (d.Item, (d.MinQuantity + d.MaxQuantity) / 2.0, (double)d.Weight)), t.Success * Chance(active.Stats.RareLootChance.Value));
                    Loot(t, recipe.CompletionDropTable?.Items.Select(d => (d.Item, (d.MinQuantity + d.MaxQuantity) / 2.0, (double)d.Weight)), 0);
                    list.Add(t);
                }
                break;

            case AgilityActionComponent c:
                foreach ((AgilityCourse course, ActiveAgilityCourse active) in c.Courses)
                {
                    MasteryTarget t = New(course.Id, course.DisplayName.Text, course);
                    if (active.SelectedPath?.Path is { } path)
                    {
                        t.Xp = path.BaseExperience;
                        foreach (var p in path.RandomObstacleProducts) t.Drops.Add(new MasteryDrop(p.Item, 0, false, false));
                    }
                    else if (t.Xp <= 0) t.Xp = course.Paths.Select(p => (double)p.BaseExperience).FirstOrDefault();
                    if (course.CompletionRewards is { } rewards)
                        foreach (var r in rewards.Items) t.Drops.Add(new MasteryDrop(r.Item, r.Quantity, false, true));
                    if (course.EntryCost is { } entry)
                    {
                        foreach (var cost in entry.Items) t.Costs.Add((cost.Item, cost.Quantity));
                        foreach (var cost in entry.Currencies) t.Money.Add((cost.Currency.DisplayName.Text, cost.Quantity));
                    }
                    list.Add(t);
                }
                break;

            case AstrologyActionComponent c:
                foreach ((AstrologyConstellation constellation, _) in c.ActiveConstellations)
                {
                    MasteryTarget t = New(constellation.Id, constellation.DisplayName.Text, constellation);
                    t.Seconds = constellation.BaseInterval / 1000.0;
                    list.Add(t);
                }
                break;

            case HuntingActionComponent c:
                foreach (ActiveHuntingAnimal animal in c.Locations.Values.SelectMany(l => l.Animals))
                {
                    MasteryTarget t = New(animal.Animal.Id, animal.Animal.DisplayName.Text, animal.Animal);
                    double catches = 1;
                    try { catches = Math.Clamp(animal.Stats.TrappingSuccessChance.Value, 0.01, 1); } catch (Exception) { }
                    t.Success = catches;
                    t.Xp *= catches;
                    bool first = true;
                    foreach (var p in animal.Animal.Products)
                    {
                        t.Drops.Add(new MasteryDrop(p.Item, p.Quantity * Math.Clamp(p.Chance, 0, 1) * catches, first, false));
                        first = false;
                    }
                    if (!animal.TraplessEnabled && Targets.TrapFor(c, animal) is { } trap) t.Costs.Add((trap, 1));
                    t.Bait = animal.Animal.PreferredBait;
                    list.Add(t);
                }
                break;
        }
    }

    /// <summary>A weighted loot table that is rolled with the given chance per action (0: the rate cannot be told).</summary>
    static void Loot(MasteryTarget t, IEnumerable<(GamesByMalcs.Melvor2.Data.Items.Item Item, double Quantity, double Weight)>? table, double chance)
    {
        if (table == null) return;
        var drops = table.ToList();
        double weights = drops.Sum(d => d.Weight);
        foreach ((var item, double quantity, double weight) in drops)
            if (item != null) t.Drops.Add(new MasteryDrop(item, weights > 0 ? chance * weight / weights * quantity : 0, true, false));
    }

    static void Crafting<TRecipe, TActive>(CraftingActionComponent<TRecipe, TActive> c, List<MasteryTarget> list,
        Func<TActive, double> steps, Func<TActive, double> success)
        where TRecipe : class, ICraftingRecipe, INamespacedDataClass<TRecipe> where TActive : class, IActiveCraftingRecipe
    {
        foreach ((TRecipe recipe, TActive active) in c.ActiveRecipes)
        {
            ICraftingActionStats stats = active.Stats;
            MasteryTarget t = New(recipe.Id, recipe.DisplayName.Text, recipe);
            t.Success = Chance(success(active));
            t.Xp *= t.Success;
            t.Steps = Math.Max(1, steps(active));
            if (stats.Product != null)
                t.Drops.Add(new MasteryDrop(stats.Product.Value.Item, stats.Product.Value.Quantity * t.Success, true, t.Success >= 1));
            if (stats.Products != null)
                foreach (var made in stats.Products.Values)
                {
                    double chance = Math.Clamp(made.Value.Chance, 0, 1);
                    t.Drops.Add(new MasteryDrop(made.Value.Item, made.Value.Quantity * chance * t.Success, true, chance * t.Success >= 1));
                }
            foreach (var cost in stats.ItemCost.Values)
                if (cost.Value.Quantity > 0) t.Costs.Add((cost.Value.Item, cost.Value.Quantity));
            foreach (var cost in stats.CurrencyCost.Values)
                t.Money.Add((cost.Value.Currency.DisplayName.Text, cost.Value.Quantity));
            list.Add(t);
        }
    }
}
