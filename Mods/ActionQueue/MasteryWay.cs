namespace ActionQueue;

/// <summary>One way to work on a task: a target and how much one action adds to the task's count (0: cannot be told).</summary>
public sealed record MasteryWay(MasteryTarget At, double PerAction);
