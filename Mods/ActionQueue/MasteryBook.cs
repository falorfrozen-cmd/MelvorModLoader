using System.Collections.Generic;

namespace ActionQueue;

/// <summary>The open mastery tasks, worked out once: those with their ways, and those no step can be planned for.</summary>
public sealed class MasteryBook
{
    /// <summary>The tasks that can be planned, in the order they are offered.</summary>
    public readonly List<Mastery.Task> Open = new();
    /// <summary>The ways of each open task (by task id), the best first.</summary>
    public readonly Dictionary<string, List<MasteryWay>> Ways = new();
    public readonly List<(Mastery.Task Task, string Why)> Skipped = new();
}
