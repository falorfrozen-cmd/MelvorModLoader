using System;
using System.Collections.Generic;
using System.Linq;
using ActionQueue;
using CheatMenu;
using GamesByMalcs.Melvor2.Entities.Ranching;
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

        // ---- ranching
        RanchingEntity ranching = Entity<RanchingEntity>();
        RanchingAnimal animal = ranching.Passive.FirstEnclosureCache.Values.SelectMany(e => e.Animals).First(a => a.Requirements.AreMet);
        int Animals() => ranching.Passive.ActiveLand.Values.Sum(l => l.ActiveEnclosure?.ActiveAnimals.Count ?? 0);
        int had = Animals();
        state = Do("ranch:" + animal.Id);
        Check("ranch: land, enclosure and animals", Done(state) && Animals() > had, $"{animal.Id}: {had} -> {Animals()}, '{state}'");
        state = Do("enclosure:" + animal.Id);
        Check("enclosure: the next tier, or what it lacks", Done(state) || Skipped(state), $"'{state}'");
        state = Do("care:*");
        Check("care: nothing left to pet", (Done(state) || Skipped(state)) && ranching.Passive.GetAnimalsRequiringPets() == 0, $"'{state}'");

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
