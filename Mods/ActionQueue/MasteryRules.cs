using System;
using System.Collections;
using System.Linq;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.ArtisanAction;
using GamesByMalcs.Melvor2.Components.Experience;
using GamesByMalcs.Melvor2.Components.Statistics;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Agility.Statistics;
using GamesByMalcs.Melvor2.Entities.Astrology;
using GamesByMalcs.Melvor2.Entities.Astrology.Statistics;
using GamesByMalcs.Melvor2.Entities.Cooking;
using GamesByMalcs.Melvor2.Entities.Firemaking;
using GamesByMalcs.Melvor2.Entities.Fishing;
using GamesByMalcs.Melvor2.Entities.Herblore.Goals;
using GamesByMalcs.Melvor2.Entities.Hunting;
using GamesByMalcs.Melvor2.Entities.Hunting.Goals;
using GamesByMalcs.Melvor2.Entities.Hunting.Statistics;
using GamesByMalcs.Melvor2.Entities.Mining;
using GamesByMalcs.Melvor2.Entities.Mining.Goals;
using GamesByMalcs.Melvor2.Entities.Thieving.Goals;
using GamesByMalcs.Melvor2.Entities.Woodcutting.Goals;

namespace ActionQueue;

/// <summary>
/// What each kind of mastery task counts: whether an action works on it, by how much, and how much is left.
/// A kind that is not listed here is not offered: better no step than one that never ends.
/// </summary>
public static class MasteryRules
{
    /// <summary>
    /// How much the task's count grows by one action on this target (0: it works, but how much cannot be told),
    /// or null when this target does not work on the task.
    /// </summary>
    public static double? PerAction(Mastery.Task task, MasteryTarget t)
    {
        if (task.Data.Goal is { } goal)
            switch (goal)
            {
                case CutTreeGoal g: return Is(t, g.Recipe) ? 1 : null;
                case DamageTreeGoal g: return t.Health > 0 && Is(t, g.Recipe) ? t.Health : null;
                case MineRockGoal g: return t.Data is MiningRecipe && Is(t, g.Recipe) && Has(t, "Category", g.Category) ? 1 : null;
                case EarlyBreakGoal g: return t.Data is MiningRecipe && Is(t, g.Recipe) ? 0 : null;
                case FishRecipeGoal g: return Is(t, g.Recipe) ? t.Success : null;
                case BurnRecipeGoal g: return Is(t, g.Recipe) ? 1 : null;
                case CookRecipeGoal g:
                    return t.Data is CookingRecipe && Is(t, g.Recipe) && Has(t, "Category", g.Category) && Has(t, "Subcategory", g.Subcategory)
                        ? g.UseOutputQuantity ? Made(t) : t.Success : null;
                case CreateRecipeGoal g:
                    return Is(t, g.Recipe) && Has(t, "Category", g.Category) && Has(t, "Subcategory", g.Subcategory)
                        ? g.UseOutputQuantity ? Made(t) : 1 : null;
                case CreateRecipeGoalCategoryGoal g: return Has(t, "GoalCategories", g.GoalCategory) ? Made(t) : null;
                case CompleteStepGoal g:
                    return Is(t, g.Recipe) && Has(t, "Category", g.Category) && Has(t, "Subcategory", g.Subcategory) ? t.Steps : null;
                case BrewPotionCategoryGoal g: return Has(t, "Category", g.Category) && Has(t, "Potency", g.Potency) ? Made(t) : null;
                case BrewPotionGroupGoal g: return Has(t, "PotionGroup", g.PotionGroup) && Has(t, "Potency", g.Potency) ? Made(t) : null;
                case PickpocketTargetTypeGoal g: return Has(t, "RecipeType", g.TargetType) && Has(t, "Category", g.Location) ? t.Success / t.Stages : null;
                case TrapAnimalLocationGoal g: return Has(t, "Location", g.Location) ? t.Success : null;
                case TrapAnimalGoal g:
                    return t.Data is HuntingAnimal animal && Is(t, g.Animal) && HasSpecies(animal, g.Species) && (!g.UsingBait || t.Bait != null)
                        ? g.Species != null ? 0 : g.WithoutFail ? t.Success * t.Success : t.Success : null;
                case GainItemValueGoal g:
                    double value = t.Drops.Where(d => d.Product && d.Item.SellsFor is { } worth && worth.Currency == g.Currency && (g.Item == null || d.Item == g.Item))
                        .Sum(d => d.PerAction * d.Item.SellsFor!.Quantity);
                    return value > 0 ? value : null;
                case GainItemGoal g: return Drop(t, g.Item);
                default: return null;
            }
        return task.Data.ConditionGoal switch
        {
            LevelCondition => t.Xp > 0 ? t.Xp : null,
            ItemStatisticCondition c => Drop(t, c.Item),
            AgilityCourseStatisticCondition c => Is(t, c.Course) ? 1 : null,
            AgilityTechniqueLevelCondition c => Trains(t, c.Technique) ? 0 : null,
            AstrologyEventStatisticCondition c => Sees(t, c.Event) ? 0 : null,
            HuntingAnimalSpeciesStatisticCondition c => t.Data is HuntingAnimal hunted && c.Species != null && HasSpecies(hunted, c.Species) ? 0 : null,
            _ => null,
        };
    }

    /// <summary>The item the task asks for ("Gain 5 Cinders"), or null when it is about something else.</summary>
    public static Item? Wanted(Mastery.Task task) => (task.Data.Goal, task.Data.ConditionGoal) switch
    {
        (GainItemGoal g, _) => g.Item,
        (GainItemValueGoal g, _) => g.Item,
        (_, ItemStatisticCondition c) => c.Item,
        _ => null,
    };

    /// <summary>True when the task counts with the animal's bait on.</summary>
    public static bool NeedsBait(Mastery.Task task) => task.Data.Goal is TrapAnimalGoal { UsingBait: true };

    /// <summary>
    /// True when only an animal caught at the first try counts. One that got away has to be caught before the next one
    /// comes, so a count takes 1/chance animals with 1/chance tries each.
    /// </summary>
    public static bool FirstTryOnly(Mastery.Task task) => task.Data.Goal is TrapAnimalGoal { WithoutFail: true };

    /// <summary>Why no step can be planned for a task that no action was found for.</summary>
    public static string WhyNot(Mastery.Task task)
    {
        if (task.AboutMaterials) return "counts preserved materials, which only comes from bonuses";
        return (task.Data.Goal?.GetType().Name ?? task.Data.ConditionGoal?.GetType().Name ?? task.Data.TriggerGoal?.GetType().Name ?? "") switch
        {
            "InstantCutGoal" => "instant cuts only come from bonuses",
            "SkipStepGoal" => "skipped steps only come from bonuses",
            "PetUnlockedCondition" => "a pet is pure chance",
            "MajorNodeUnlockCountCondition" or "MinorNodeUnlockCountCondition" or "ValueStatisticCondition" => "astrology nodes are unlocked by hand",
            "ToolbeltItemEquippedTrigger" => "an item has to be equipped by hand",
            "AgilityNumTechniquesLevelCondition" => "needs several courses",
            "HuntingMaxLevelAnimalsCondition" or "HuntingUniqueRareSpeciesFoundCondition" or "HuntingUniqueCollectablesFoundCondition" => "needs several different animals",
            var kind => $"nothing was found that works on it ({kind})",
        };
    }

    /// <summary>How much of the task's count is left; 0 when it cannot be told.</summary>
    public static double Left(Mastery.Task task, GameEntity skill)
    {
        if (task.Done) return 0;
        if (task.Counter is { } counter) return Math.Max(0, counter.MaxProgress - counter.CurrentProgress);
        switch (task.Data.ConditionGoal)
        {
            case LevelCondition level:
                ExperienceComponent? xp = skill.Components.Values.OfType<ExperienceComponent>().FirstOrDefault();
                return xp == null ? 0 : Math.Max(0, xp.Table.GetXpForLevel(level.Level) - xp.Xp);
            case ItemStatisticCondition items: return Rest(task, items.Value);
            case AgilityCourseStatisticCondition course: return Rest(task, course.Value);
            default: return 0;
        }
    }

    static double Rest(Mastery.Task task, double goal) =>
        task.Active.ConditionGoal is { } now ? Math.Max(0, Math.Round(goal * (1 - Math.Clamp(now.ProgressPercent, 0, 1)))) : goal;

    /// <summary>What one action makes of its products, on average.</summary>
    static double Made(MasteryTarget t) => t.Drops.Where(d => d.Product).Sum(d => d.PerAction) is > 0 and var made ? made : t.Success;

    /// <summary>How many of the item one action gives (0: it can, at an unknown rate), null when it cannot.</summary>
    static double? Drop(MasteryTarget t, object item)
    {
        var drops = t.Drops.Where(d => ReferenceEquals(d.Item, item)).ToList();
        return drops.Count == 0 ? null : drops.Sum(d => d.PerAction);
    }

    static bool Is(MasteryTarget t, object? wanted) => wanted == null || wanted is INamespacedObject one && one.Id == t.Target.Id;

    /// <summary>True when the task asks for nothing here, or the target's data names it (its category, its group...).</summary>
    static bool Has(MasteryTarget t, string property, object? wanted)
    {
        if (wanted == null) return true;
        if (wanted is not INamespacedObject one) return false;
        object? value = t.Data.GetType().GetProperty(property)?.GetValue(t.Data);
        return value switch
        {
            INamespacedObject named => named.Id == one.Id,
            IEnumerable list => list.OfType<INamespacedObject>().Any(e => e.Id == one.Id),
            _ => false,
        };
    }

    static bool HasSpecies(HuntingAnimal animal, HuntingAnimalSpecies? species) =>
        species == null || animal.RareSpecies != null && animal.RareSpecies.Items.Any(s => s.Species.Id == species.Id);

    /// <summary>True when the course's chosen path trains the technique (no path chosen yet: any of its paths).</summary>
    static bool Trains(MasteryTarget t, AgilityTechnique technique)
    {
        if (t.Action is not AgilityActionComponent agility || t.Data is not AgilityCourse course || !course.GivesTechniqueXP
            || !agility.Courses.TryGetValue(course, out ActiveAgilityCourse? active)) return false;
        var paths = active.SelectedPath?.Path is { } chosen ? new[] { chosen } : course.Paths.ToArray();
        return paths.Any(p => p.Obstacles.Any(o => o.Technique?.Id == technique.Id));
    }

    /// <summary>An event of the constellation, or one that any constellation can bring.</summary>
    static bool Sees(MasteryTarget t, AstrologyEvent wanted) =>
        t.Action is AstrologyActionComponent astrology && t.Data is AstrologyConstellation stars
        && (stars.Events.Any(e => e.Id == wanted.Id) || astrology.Config.GlobalEvents.Any(e => e.Id == wanted.Id));

    /// <summary>True when chance has a say in how far one action gets the task.</summary>
    public static bool Uncertain(Mastery.Task task, MasteryTarget t) => t.Success < 1 || (task.Data.Goal, task.Data.ConditionGoal) switch
    {
        (GainItemGoal g, _) => t.Drops.Any(d => d.Item == g.Item && !d.Sure),
        (GainItemValueGoal, _) => t.Drops.Any(d => d.Product && !d.Sure),
        (_, ItemStatisticCondition c) => t.Drops.Any(d => d.Item == c.Item && !d.Sure),
        _ => false,
    };
}
