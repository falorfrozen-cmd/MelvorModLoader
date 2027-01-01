using System;
using System.Collections.Generic;
using System.Linq;
using ActionQueue;
using CheatMenu;
using GamesByMalcs.Melvor2.Components.ItemBurying;
using GamesByMalcs.Melvor2.Components.Prayers;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Equipment;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Astrology;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Farming;
using GamesByMalcs.Melvor2.Entities.Quests;
using MelvorModLoader;
using Engine = CheatMenu.Engine;

namespace TestHarness;

/// <summary>The "do" steps of the Action Queue, one kind after the other (MML_ONLY=do).</summary>
static partial class Tests
{
    static IEnumerator<int> DoTests(Game game, ModContext ctx)
    {
        Out("=== Do steps ===");
        Engine.Bind(game);
        Engine.ResetAll();
        Engine.SetValue("bank.slots", 10000);
        game.ActionManager.TryStopActive(force: true);
        Queue.Bind(game);
        Queue.Clear();
        Queue.SetIdle(null);
        T Entity<T>() => game.Entities.GetAllObjects().OfType<T>().First();
        int Qty(Item i) => s_bank.Inventory.GetQuantity(i);
        void Level(string skill, int level) => Actions.SetLevel(Actions.Skills(game).First(s => s.DisplayName.Text == skill), level);
        string Do(string target)   // one step alone in the queue, until the queue is over
        {
            Queue.Clear();
            Queue.Add(new Step { Entity = "ActionQueue:Do", TargetId = target, Name = target });
            Step step = Queue.Steps[^1];
            Queue.Start();
            for (int s = 0; s < 30 && Queue.Running; s++) { for (int i = 0; i < 60; i++) game.PropagateTick(); Queue.Tick(game, 1); }
            return step.State;
        }
        bool Done(string state) => state.StartsWith("done");
        bool Skipped(string state) => state.StartsWith("skipped") && !state.Contains("see the log");

        var combat = Entity<CombatEntity>();
        var gold = Actions.Currencies(game).First(c => c.Id == "MelvorBase:GoldPieces");
        s_bank.Wallet.AddQuantity(gold, 50_000_000);
        foreach (Item any in Actions.Items(game)) s_bank.Inventory.AddQuantity(any, 500);
        yield return 2;

        foreach (var skill in Actions.Skills(game)) Actions.SetLevel(skill, 99);
        yield return 2;

        // ---- open
        string state;
        Item? chest = Actions.Items(game).FirstOrDefault(i => i.Capabilities.TryGet<OpenableCapability>(out OpenableCapability? o) && o.Requirements is null or { AreMet: true } && Qty(i) > 0);
        if (chest != null) { s_bank.Inventory.AddQuantity(chest, 700); state = Do("open:" + chest.Id); Check("open: a pile larger than one tick's worth", Done(state) && Qty(chest) == 0, $"{chest.Id}: '{state}', {Qty(chest)} left"); }

        // ---- farming
        FarmingPassiveComponent farm = Entity<FarmingEntity>().Passive;
        foreach (ActiveFarmingCategory category in farm.ActiveCategories.Values)
        {
            int owned = category.PurchasedPlotCount;
            state = Do("plot:" + category.Data.Id);
            Check($"plot: {category.Data.Id}", Done(state) && category.PurchasedPlotCount == owned + 1 || Skipped(state) || owned == category.Plots.Count, $"{owned} -> {category.PurchasedPlotCount}, '{state}'");
        }

        // ---- path, stance, spell
        ActiveAgilityCourse course = Entity<AgilityEntity>().Action.Courses.Values.First(c => c.Course.Requirements.AreMet && c.ActivePaths.Count > 1);
        var path = course.ActivePaths.First(p => p.Value != course.SelectedPath);
        state = Do($"path:{course.Course.Id}/{path.Key.Id}");
        Check("path: chosen", Done(state) && course.SelectedPath == path.Value, $"'{state}'");
        WeaponType type = game.Data.GetDataRegistryOutput<WeaponType>().GetAllObjects().First(w => w.Stances.Count() > 1);
        AttackStance stance = type.Stances.First(s => s != combat.Player.GetSelectedStance(type));
        state = Do($"stance:{type.Id}/{stance.Id}");
        Check("stance: chosen", Done(state) && combat.Player.GetSelectedStance(type) == stance, $"'{state}'");
        var spell = combat.MagicSpells.ActiveSpells.Keys.First(s => s.UnlockRequirements.AreMet && s != combat.MagicSpells.SelectedSpell?.Data);
        bool castable = combat.MagicSpells.AvailableElements.Contains(spell.Element);
        state = Do("spell:" + spell.Id);
        Check("spell: chosen, or the weapon cannot cast it", castable ? Done(state) && combat.MagicSpells.SelectedSpell?.Data == spell : Skipped(state), $"{spell.Id}, castable {castable}: '{state}'");

        // ---- bury
        Item bone = Actions.Items(game).First(i => i.Id == "MelvorBase:Bone");
        s_bank.Inventory.SetItemLocked(bone, true);
        state = Do("bury:" + bone.Id);
        Check("bury: a locked item is left alone", Skipped(state) && Qty(bone) >= 500, $"'{state}', {Qty(bone)} left");
        s_bank.Inventory.SetItemLocked(bone, false);
        bone.Capabilities.TryGet<BuryCapability>(out BuryCapability? grave);
        long points = s_bank.Wallet.GetQuantity(grave!.CurrencyGain.Currency);
        state = Do("bury:" + bone.Id);
        long gained = s_bank.Wallet.GetQuantity(grave.CurrencyGain.Currency) - points;
        Check("bury: all of it, for Prayer Points", Done(state) && Qty(bone) == 0 && gained > 0, $"'{state}', {gained} points");
        state = Do("bury:" + bone.Id);
        Check("bury: none there is nothing to do", Done(state), $"'{state}'");

        // ---- prayer: needs, first place, second place, replacing
        CombatPrayerComponent prayers = combat.Prayer;
        foreach (PrayerSlot slot in prayers.Config.PrayerSlots) if (prayers.ActiveSlots[slot].Selected is { } on) prayers.TogglePrayer(on.Data);
        Level("Prayer", 1);
        state = Do("prayer:MelvorBase:Chivalry");
        Check("prayer: a locked one is skipped with its needs", Skipped(state), $"'{state}'");
        state = Do("prayer:MelvorBase:Guard");
        Check("prayer: goes into the first place", Done(state) && prayers.ActiveSlots[prayers.Config.PrayerSlots.First()].Selected?.Data.Id == "MelvorBase:Guard", $"'{state}'");
        Level("Prayer", 40);
        state = Do("prayer:MelvorBase:Strength/2");
        Check("prayer: a locked place is skipped with its needs", Skipped(state), $"'{state}'");
        state = Do("prayer:MelvorBase:Strength");
        Check("prayer: replaces the one in the only open place", Done(state) && prayers.ActivePrayers.Keys.Count(prayers.IsPrayerSelected) == 1 && prayers.IsPrayerSelected(prayers.ActivePrayers.Keys.First(p => p.Id == "MelvorBase:Strength")), $"'{state}'");
        Level("Prayer", 99);
        state = Do("prayer:MelvorBase:Guard");
        Check("prayer: then the second place", Done(state) && prayers.ActivePrayers.Keys.Count(prayers.IsPrayerSelected) == 2, $"'{state}'");

        // ---- stars
        ActiveAstrologyConstellation stars = Entity<AstrologyEntity>().Action.ActiveConstellations.Values.First();
        state = Do("stars:" + stars.Constellation.Id);
        Check("stars: none without knowledge", stars.UnlockableMinorNodeCount > 0 || Skipped(state) || Done(state), $"'{state}'");
        for (int i = 0; i < 20000 && stars.UnlockableMinorNodeCount < 2; i++) stars.AddStudyKnowledge();
        int could = stars.UnlockableMinorNodeCount, lit = stars.MinorNodeUnlockCount;
        state = Do("stars:" + stars.Constellation.Id);
        Check("stars: all that can be unlocked", could > 0 && Done(state) && stars.MinorNodeUnlockCount == lit + could, $"{could} could be, {stars.MinorNodeUnlockCount - lit} were, '{state}'");

        // ---- quests
        QuestsComponent quests = Entity<QuestsEntity>().Quests;
        int Claimed() => quests.ActiveQuests.Values.Count(q => q.State == QuestState.Claimed);
        int Started() => quests.ActiveQuests.Values.Count(q => q.State != QuestState.Unstarted);
        int claimed = Claimed(), started = Started();
        state = Do("quest:*");
        Check("quest: accepts and hands in", Done(state) && (Started() > started || Claimed() > claimed), $"started {started} -> {Started()}, finished {claimed} -> {Claimed()}, '{state}'");

        // ---- a queue that goes round and holds only choices must come to an end; an unknown target is skipped
        Queue.Clear();
        Queue.Add(new Step { Entity = "ActionQueue:Do", TargetId = $"stance:{type.Id}/{type.Stances.First().Id}", Name = "a" });
        Queue.Add(new Step { Entity = "ActionQueue:Do", TargetId = $"stance:{type.Id}/{type.Stances.Last().Id}", Name = "b" });
        Queue.SetRepeat(true);
        Queue.Start();
        int seconds = 0;
        for (; seconds < 120 && Queue.Running; seconds++) Queue.Tick(game, 1);
        Queue.SetRepeat(false);
        Check("a repeating queue of choices only ends", !Queue.Running, $"{seconds} s");
        state = Do("open:MelvorBase:NoSuchThing");
        Check("an unknown target is skipped", Skipped(state), $"'{state}'");

        // ---- share codes keep the steps
        Queue.Clear();
        Queue.Add(new Step { Entity = "ActionQueue:Do", TargetId = "quest:*", Name = "Quests" });
        bool imported = Share.TryImport(Queue.ExportCode(null), out _, out List<Step> back, out _, out string problem);
        Check("a share code keeps the step", imported && back.Count == 1 && back[0].TargetId == "quest:*", imported ? back[0].TargetId : problem);

        Queue.Clear();
        Engine.ResetAll();
        yield return 2;
    }
}
