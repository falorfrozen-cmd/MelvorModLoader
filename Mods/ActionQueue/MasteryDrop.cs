using GamesByMalcs.Melvor2.Data.Items;

namespace ActionQueue;

/// <summary>
/// An item an action can give. PerAction is the average number per action (0: the rate cannot be told), Product is true
/// for what the action makes or steals (not a random find), Sure is true when every action gives it.
/// </summary>
public sealed record MasteryDrop(Item Item, double PerAction, bool Product, bool Sure);
