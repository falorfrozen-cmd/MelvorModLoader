namespace ActionQueue;

/// <summary>What it takes to complete one task one way: the material steps and the step that works on the task.</summary>
public sealed class MasteryPlan
{
    public Mastery.Task Task = null!;
    public MasteryWay Way = null!;
    /// <summary>What is left of the task's count, and the actions planned for it (0: cannot be told).</summary>
    public double Left;
    public long Actions;
    /// <summary>The actions it takes on average: what the time shown is for.</summary>
    public double Average;
    /// <summary>The materials those actions use up, planned like "Plan an item" does; null when none are needed.</summary>
    public PlanResult? Materials;
    /// <summary>Set when there is nothing to add.</summary>
    public string Problem = "";
    /// <summary>True when that is because the queue already completes the task.</summary>
    public bool InQueue;
}
