using System;
using System.Collections.Generic;
using System.Linq;
using CheatMenu;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology;
using GamesByMalcs.Melvor2.Entities.Bank;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Farming;
using GamesByMalcs.Melvor2.Entities.Quests;
using GamesByMalcs.Melvor2.Entities.Ranching;
using Godot;

namespace ActionQueue;

/// <summary>The "Do" face of the form: what a "do" step (Auto.cs) can be about, in groups.</summary>
public sealed partial class QueueWindow
{
    static List<PickEntry<Target>> AutoEntries(Game game)
    {
        var entries = new List<PickEntry<Target>>();
        var seen = new HashSet<string>();
        void Add(string group, string kind, string id, string name, string subgroup = "", Texture2D? icon = null, string hint = "", params ConditionGroup?[] needs)
        {
            string target = kind + ":" + id;
            if (!seen.Add(target)) return;
            string missing = needs.FirstOrDefault(n => n is { AreMet: false }) is { } n ? Queue.Needs(n) : "";
            entries.Add(new PickEntry<Target>(target, name, new Target(target, group + ": " + name), group, subgroup, icon, null,
                missing != "" ? Lang.T("auto.locked", "locked") : hint, missing, Muted: missing != ""));
        }
        void Part(Action fill) { try { fill(); } catch (Exception e) { Queue.Log("The Do list is incomplete: " + e.Message); } }

        string open = Lang.T("auto.group.open", "Open"), farm = Lang.T("auto.group.farm", "Plant and tend"), plot = Lang.T("auto.group.plot", "Buy a farming plot"),
            farmStop = Lang.T("auto.group.farmstop", "Stop tending"), ranch = Lang.T("auto.group.ranch", "Keep animals"), enclosure = Lang.T("auto.group.enclosure", "Improve enclosures"),
            quest = Lang.T("auto.group.quest", "Quest"), path = Lang.T("auto.group.path", "Agility path"), stance = Lang.T("auto.group.stance", "Attack stance"),
            spell = Lang.T("auto.group.spell", "Spell"), stars = Lang.T("auto.group.stars", "Unlock stars");

        Part(() =>
        {
            BankEntity? bank = Queue.EntityOf<BankEntity>(game);
            foreach (Item item in game.Data.GetDataRegistryOutput<Item>().GetAllObjects())
                if (item.Capabilities.TryGet<OpenableCapability>(out OpenableCapability? opens))
                {
                    int have = bank?.Inventory.GetQuantity(item) ?? 0;
                    Add(open, Queue.AutoKinds.Open, item.Id, item.DisplayName.GetPluralText(2), "", item.Icon, have > 0 ? Lang.F("auto.in_bank", "{count:N0} in the bank", ("count", have)) : "", opens?.Requirements);
                }
        });
        Part(() =>
        {
            if (Queue.EntityOf<FarmingEntity>(game) is not { } farming) return;
            foreach (ActiveFarmingCategory category in farming.Passive.ActiveCategories.Values)
            {
                string name = category.Data.DisplayName.Text;
                foreach (FarmingRecipe recipe in category.Recipes) Add(farm, Queue.AutoKinds.Farm, recipe.Id, recipe.DisplayName.Text, name, recipe.Icon, "", recipe.Requirements, recipe.DisplayRequirements);
                Add(farm, Queue.AutoKinds.FarmBest, category.Data.Id, Lang.F("auto.best_seeds", "{category}: the best there are seeds for", ("category", name)), name);
                Add(plot, Queue.AutoKinds.Plot, category.Data.Id, name, "", null, $"{category.PurchasedPlotCount} / {category.Plots.Count}");
                Add(farmStop, Queue.AutoKinds.FarmStop, category.Data.Id, name);
            }
        });
        Part(() =>
        {
            if (Queue.EntityOf<RanchingEntity>(game) is not { } ranching) return;
            foreach (RanchingAnimal animal in ranching.Passive.FirstEnclosureCache.Values.SelectMany(e => e.Animals).Distinct())
            {
                string name = animal.DisplayName.GetPluralText(2);
                Add(ranch, Queue.AutoKinds.Ranch, animal.Id, name, "", animal.Icon, "", animal.Requirements, animal.DisplayRequirements);
                Add(enclosure, Queue.AutoKinds.Enclosure, animal.Id, name, "", animal.Icon, "", animal.Requirements, animal.DisplayRequirements);
            }
        });
        Part(() =>
        {
            if (Queue.EntityOf<QuestsEntity>(game) is not { } quests) return;
            Add(quest, Queue.AutoKinds.Quest, "*", Lang.T("auto.every_open_quest", "Every open quest"));
            foreach (ActiveQuest q in quests.Quests.ActiveQuests.Values)
                if (q.State != QuestState.Claimed) Add(quest, Queue.AutoKinds.Quest, q.Data.Id, q.Data.DisplayName.Text, q.Category.DisplayName.Text, null, "", q.Requirements, q.DisplayRequirements);
        });
        Part(() =>
        {
            if (Queue.EntityOf<AgilityEntity>(game) is not { } agility) return;
            foreach (ActiveAgilityCourse course in agility.Action.Courses.Values)
                foreach (AgilityCoursePath way in course.Course.Paths)
                    Add(path, Queue.AutoKinds.Path, course.Course.Id + "/" + way.Id, course.Course.DisplayName.Text + ": " + way.DisplayName.Text, "", course.Course.Icon, "", course.Course.Requirements, course.Course.DisplayRequirements);
        });
        Part(() =>
        {
            foreach (WeaponType type in game.Data.GetDataRegistryOutput<WeaponType>().GetAllObjects())
                foreach (AttackStance s in type.Stances)
                    Add(stance, Queue.AutoKinds.Stance, type.Id + "/" + s.Id, type.DisplayName.Text + ": " + s.DisplayName.Text, type.DisplayName.Text, s.Icon);
        });
        Part(() =>
        {
            if (Queue.EntityOf<CombatEntity>(game) is not { } combat) return;
            foreach (var s in combat.MagicSpells.ActiveSpells.Keys) Add(spell, Queue.AutoKinds.Spell, s.Id, s.DisplayName.Text, "", s.Icon, "", s.UnlockRequirements);
        });
        Part(() =>
        {
            if (Queue.EntityOf<AstrologyEntity>(game) is not { } astrology) return;
            foreach (AstrologyConstellation c in astrology.Action.ActiveConstellations.Keys)
            {
                string name = c.DisplayName.Text;
                Add(stars, Queue.AutoKinds.Stars, c.Id, Lang.F("auto.all_stars", "{constellation}: everything", ("constellation", name)), name, c.Icon, "", c.Requirements, c.DisplayRequirements);
                foreach (AstrologyNode node in c.MajorNodes) Add(stars, Queue.AutoKinds.Stars, c.Id + "/" + node.Id, name + ": " + node.DisplayName.Text, name, c.Icon, "", c.Requirements, c.DisplayRequirements);
            }
        });
        return entries;
    }

    /// <summary>The picture in front of a "do" step: the item's or the recipe's, or its skill's.</summary>
    static Texture2D? AutoIcon(Game game, Step step) => AutoEntries(game).FirstOrDefault(e => e.Key == step.TargetId)?.Icon;
}
