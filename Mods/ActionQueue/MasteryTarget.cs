using System.Collections.Generic;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;

namespace ActionQueue;

/// <summary>
/// Something a skill can do (a tree, a recipe, an NPC, a course...) with what the mastery planner needs to know about
/// it. All numbers are per action; 0 means it cannot be told in advance.
/// </summary>
public sealed class MasteryTarget
{
    public GameEntity Entity = null!;
    public ActionComponent Action = null!;
    public Target Target = null!;
    /// <summary>The game's own recipe, tree, animal, course or constellation object.</summary>
    public object Data = null!;
    public readonly List<MasteryDrop> Drops = new();
    public readonly List<(Item Item, int Quantity)> Costs = new();
    public readonly List<(string Currency, long Quantity)> Money = new();
    public double Seconds;
    /// <summary>The chance that an action counts: a successful cook or theft, a fish caught, an animal trapped.</summary>
    public double Success = 1;
    /// <summary>The successful actions it takes until one counts: a heist's stages (1 for everything else).</summary>
    public double Stages = 1;
    /// <summary>The XP of one action on average: a burnt dish, an escaped animal or an unfinished heist gives none.</summary>
    public double Xp;
    /// <summary>The level of its own skill it needs (0: none).</summary>
    public int Level;
    /// <summary>Crafting steps one creation takes (Beastcrafting).</summary>
    public double Steps = 1;
    /// <summary>A tree's health: the damage it takes to fell it.</summary>
    public double Health;
    /// <summary>A hunt's preferred bait.</summary>
    public Item? Bait;
    /// <summary>Why the character cannot do this yet; empty when it can.</summary>
    public string Problem = "";
}
