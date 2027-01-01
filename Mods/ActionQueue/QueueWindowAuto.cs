using System;
using System.Collections.Generic;
using System.Linq;
using CheatMenu;
using GamesByMalcs.Melvor2.Entities.Ranching;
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

        string open = Lang.T("auto.group.open", "Open"), plot = Lang.T("auto.group.plot", "Buy a farming plot"),
            quest = Lang.T("auto.group.quest", "Quest"), path = Lang.T("auto.group.path", "Agility path"), stance = Lang.T("auto.group.stance", "Attack stance"),
            spell = Lang.T("auto.group.spell", "Spell"), ranch = Lang.T("auto.group.ranch", "Buy animals"),
            enclosure = Lang.T("auto.group.enclosure", "Improve enclosures"), care = Lang.T("auto.group.care", "Pet and repair"), stars = Lang.T("auto.group.stars", "Unlock stars");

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
                Add(plot, Queue.AutoKinds.Plot, category.Data.Id, category.Data.DisplayName.Text, "", null, $"{category.PurchasedPlotCount} / {category.Plots.Count}");
        });
        Part(() =>
        {
            if (Queue.EntityOf<RanchingEntity>(game) is not { } ranching) return;
            Add(care, Queue.AutoKinds.Care, "*", Lang.T("auto.every_animal", "Every animal and enclosure"));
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

    /// <summary>The picture in front of a "do" step: what it is about, or its skill's.</summary>
    static Texture2D? AutoIcon(Game game, Step step)
    {
        var (kind, id, part) = Queue.AutoParts(step.TargetId);
        return kind switch
        {
            Queue.AutoKinds.Open => game.Data.GetDataRegistryOutput<Item>().GetAllObjects().FirstOrDefault(i => i.Id == id)?.Icon,
            Queue.AutoKinds.Plot => Queue.EntityOf<FarmingEntity>(game)?.Icon,
            Queue.AutoKinds.Quest => Queue.EntityOf<QuestsEntity>(game)?.Icon,
            Queue.AutoKinds.Path => Queue.EntityOf<AgilityEntity>(game)?.Action.Courses.Values.FirstOrDefault(c => c.Course.Id == id)?.Course.Icon,
            Queue.AutoKinds.Stance => game.Data.GetDataRegistryOutput<WeaponType>().GetAllObjects().FirstOrDefault(w => w.Id == id)?.Stances.FirstOrDefault(s => s.Id == part)?.Icon,
            Queue.AutoKinds.Spell => Queue.EntityOf<CombatEntity>(game)?.MagicSpells.ActiveSpells.Keys.FirstOrDefault(s => s.Id == id)?.Icon,
            Queue.AutoKinds.Ranch or Queue.AutoKinds.Enclosure => Queue.EntityOf<RanchingEntity>(game)?.Passive.FirstEnclosureCache.Values.SelectMany(e => e.Animals).FirstOrDefault(a => a.Id == id)?.Icon,
            Queue.AutoKinds.Care => Queue.EntityOf<RanchingEntity>(game)?.Icon,
            Queue.AutoKinds.Stars => Queue.EntityOf<AstrologyEntity>(game)?.Action.ActiveConstellations.Keys.FirstOrDefault(c => c.Id == id)?.Icon,
            _ => null,
        };
    }
}
