using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ActionQueue;

/// <summary>
/// Turns a queue into a short piece of text ("AQ1:...") that can be pasted into a chat, and back.
/// A code holds only names, ids and numbers. Reading one never runs anything: it is unpacked with size
/// limits, checked field by field, and whatever does not exist in the reader's game is simply skipped
/// by the queue later, like any step that cannot be started.
/// </summary>
public static class Share
{
    public const string Prefix = "AQ1:";
    /// <summary>Codes that use what 0.10 added ("or" goals, astrology goals, equip and saved-queue steps): an older
    /// version refuses them with a clear message instead of quietly dropping those parts.</summary>
    public const string Prefix2 = "AQ2:";
    /// <summary>Codes with the queue's own stop (0.12.0): an older version refuses them instead of running the queue without
    /// its stop, which would go round for ever.</summary>
    public const string Prefix3 = "AQ3:";
    /// <summary>Codes with what 0.13.0 added (the "food runs out" goal, food for a skill, a stop looked at when a round is
    /// over): an older version refuses them instead of reading the food step as gear or stopping too early.</summary>
    public const string Prefix4 = "AQ4:";
    /// <summary>Codes with a step of more than two goals (0.15.0): an older version refuses them instead of running the
    /// step with only two of its goals.</summary>
    public const string Prefix5 = "AQ5:";
    /// <summary>Codes with the toolbelt (0.17.0: an Equip step for a toolbelt item, the goal "no X is left in the toolbelt"):
    /// an older version refuses them instead of skipping the potion as gear it cannot put on.</summary>
    public const string Prefix6 = "AQ6:";
    /// <summary>Codes with an Agility technique as a level goal (0.18.0), on a step or as the queue's stop: an older version
    /// refuses them instead of waiting for a skill it cannot find.</summary>
    public const string Prefix7 = "AQ7:";
    /// <summary>Codes with a step's "only if" (0.19.0): an older version refuses them instead of always taking that step.</summary>
    public const string Prefix8 = "AQ8:";
    /// <summary>Codes with an "only if" of a kind 0.20.0 added (below a level, fewer than N, two items compared): an older
    /// version refuses them instead of taking that step always.</summary>
    public const string Prefix9 = "AQ9:";
    /// <summary>Codes with an Equip step for bait (0.21.0): an older version refuses them instead of skipping the bait as
    /// gear it cannot put on.</summary>
    public const string Prefix10 = "AQ10:";
    /// <summary>Codes with an Unequip step (0.22.0): an older version refuses them instead of skipping the step it does not
    /// know, which would leave the potion in the toolbelt.</summary>
    public const string Prefix11 = "AQ11:";
    /// <summary>Codes with a fight step that switches loadout for each monster (0.23.0): an older version refuses them
    /// instead of running the fight in whatever loadout is on.</summary>
    public const string Prefix12 = "AQ12:";
    /// <summary>Codes with a currency as a goal, an "only if" or the queue's stop: an older version refuses them instead of
    /// running the step to some other goal, or taking it always.</summary>
    public const string Prefix14 = "AQ14:";
    /// <summary>Codes with a hunt step's own trap or bait: an older version refuses them instead of hunting with whatever
    /// trap and bait the Hunting page has set.</summary>
    public const string Prefix15 = "AQ15:";
    /// <summary>Codes with a "Loop until" step: an older version refuses them instead of skipping the loop and its steps.</summary>
    public const string Prefix17 = "AQ17:";
    /// <summary>Codes with a fishing step's own priority fish or bait: an older version refuses them instead of fishing with
    /// whatever the Fishing page has set. (AQ16 is left for another change.)</summary>
    public const string Prefix18 = "AQ18:";
    /// <summary>Codes with a Buy step (0.27.0): an older version refuses them instead of skipping the purchase it does not know.</summary>
    public const string Prefix19 = "AQ19:";

    /// <summary>Codes with a loop's goal or an "only if" about how many the toolbelt holds: an older version refuses them
    /// instead of running the loop for ever, or taking the step always.
    /// (AQ19 is the Buy step's, 0.27.0.)</summary>
    public const string Prefix20 = "AQ20:";
    /// <summary>Codes with "only this many Prayer Points are left": an older version refuses them instead of fighting on for ever.</summary>
    public const string Prefix21 = "AQ21:";
    /// <summary>Codes with a slayer step that rerolls, or with more than three monsters that have a loadout of their own: an
    /// older version refuses them instead of fighting every task. (AQ22 is left for another change.)</summary>
    public const string Prefix23 = "AQ23:";

    static bool UsesNew(Step s) => s.Or != null || s.Until > Until.Spent || s.IsEquip || s.IsSwitch;
    static bool Uses018(Step s) => Techniques.Is(s.Subject) || s.Others.Any(g => Techniques.Is(g.Subject));
    static bool Uses019(Step s) => s.If != null;
    static bool Uses020(Step s) => s.If != null && s.If.Until > Until.ToolRunsOut;
    static bool Uses021(Step s) => s.IsBait;
    static bool Uses022(Step s) => s.IsUnequip;
    static bool Uses023(Step s) => s.Loadouts is { Count: > 0 };
    static bool UsesCurrency(Step s) => s.Until == Until.Currency || s.Others.Any(g => g.Until == Until.Currency) || s.If?.Until == Until.Currency;
    /// <summary>A toolbelt goal a plain step cannot have: "fewer than", or "holds N" on a step that does not put what it makes in the toolbelt.</summary>
    static bool StepTool(PackedStep s, int until) => Queue.IfIsTool((Until)until) && !((Until)until == Until.ToolAtLeast && s.Q == true);
    static bool UsesToolIf(Step s) => s.ToToolbelt == true || Queue.IfIsTool(s.Until) || s.Others.Any(g => Queue.IfIsTool(g.Until)) || s.If is { } c && Queue.IfIsTool(c.Until);
    static bool UsesHuntSetup(Step s) => s.Entity == Step.HuntingId && (s.Mode != null || s.Bait != null);
    static bool UsesBuy(Step s) => s.IsBuy;
    static bool UsesFishSetup(Step s) => s.Entity == Step.FishingId && (s.Mode != null || s.FishBait != null);
    static bool UsesPrayerLeft(Step s) => s.Until == Until.PrayerLeft || s.Others.Any(g => g.Until == Until.PrayerLeft);
    static bool UsesReroll(Step s) => s.OnlyListed == true || s.Loadouts?.Count(r => r.Monster) > 3;
    static bool Uses015(Step s) => s.Or != null && s.More is { Count: > 0 };
    static bool Uses017(Step s) => s.IsToolbelt || s.Until == Until.ToolRunsOut || s.Others.Any(g => g.Until == Until.ToolRunsOut);
    static bool Uses013(Step s) => s.Until == Until.FoodRunsOut || s.Others.Any(g => g.Until == Until.FoodRunsOut) || s.IsFood;
    public const int MaxCodeLength = 20_000;
    public const int MaxSteps = 200;
    const int MaxText = 120;
    const int MaxUnpackedBytes = 400_000;

    // Short property names keep the code small.
    sealed class Packed
    {
        public string N { get; set; } = "";
        public bool R { get; set; }
        public List<PackedStep> S { get; set; } = new();
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PackedGoal? W { get; set; }    // the queue's own stop, "stop the whole queue when ..." (missing: none)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Z { get; set; }           // that stop is looked at when a round is over (0.13.0; missing: at once)
    }

    sealed class PackedStep
    {
        public string E { get; set; } = "";   // skill
        public string T { get; set; } = "";   // target
        public string X { get; set; } = "";   // extra (combat area)
        public string N { get; set; } = "";   // shown name
        public int U { get; set; }            // until
        public double A { get; set; }         // amount
        public string J { get; set; } = "";   // goal subject (item id / skill name)
        public string K { get; set; } = "";   // its shown name
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int L { get; set; }            // lane (0 or missing: lane 1; older versions ignore it)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? M { get; set; }        // the recipe's way of making (Sacrificial Anvil id, "" normal; missing: leave the game's switch); a hunt's trap or a fishing spot's priority fish ("" none)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? B { get; set; }          // a hunt's bait (missing: leave the game's box)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? F { get; set; }        // a fishing step's bait ("" none; missing: leave the bait box)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PackedGoal? O { get; set; }    // the second goal, "or until ..." (missing: none; older versions ignore it)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<PackedGoal>? P { get; set; }   // the third and later goals (0.15.0, only next to O; missing: none)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PackedGoal? C { get; set; }    // "only if" (0.19.0; missing: none)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<PackedRule>? G { get; set; }   // "switch loadout for each monster" (0.23.0; missing: none)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<PackedStep>? I { get; set; }   // a "Loop until" step's own steps (missing: not a loop)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? Y { get; set; }          // a loop's goal is looked at after each step (missing: as each round starts)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? Q { get; set; }          // what it makes goes into the toolbelt as it is made (missing: no)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? R { get; set; }          // a slayer step that fights only the monsters in G and rerolls the rest (missing: no)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public long? V { get; set; }          // the coins it keeps then (missing: none)
    }

    sealed class PackedRule
    {
        public string A { get; set; } = "";   // against: a combat style id, or a monster id (M)
        public string N { get; set; } = "";   // its shown name
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool M { get; set; }           // A is a monster
        public string L { get; set; } = "";   // the loadout slot id
        public string K { get; set; } = "";   // its shown name
    }

    sealed class PackedGoal
    {
        public int U { get; set; }
        public double A { get; set; }
        public string J { get; set; } = "";
        public string K { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? T { get; set; }        // an "only if" that compares two items: the second item (0.20.0; missing: none)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? TN { get; set; }       // its shown name
    }

    static bool Sensible(int until, double amount) =>
        (until >= 0 && until <= (int)Until.ToolRunsOut || until is (int)Until.Currency or (int)Until.PrayerLeft || Queue.IfIsTool((Until)until)) && !double.IsNaN(amount) && !double.IsInfinity(amount) && amount >= 0 && amount <= 1_000_000_000;

    /// <summary>A goal's shown name in a code: a mastery task's in the game's words (never an older saved placeholder, 0.24.2).</summary>
    static string Named(Until until, string subject, string saved) => until == Until.Mastery ? Mastery.NameOf(subject, saved) : saved;

    public static string Export(string name, IEnumerable<Step> steps, bool repeat, Goal? stop = null, bool stopAtEnd = false)
    {
        stopAtEnd = stopAtEnd && stop != null;
        var packed = new Packed
        {
            N = name, R = repeat, Z = stopAtEnd,
            W = stop == null ? null : new PackedGoal { U = (int)stop.Until, A = stop.Amount, J = stop.Subject, K = Named(stop.Until, stop.Subject, stop.SubjectName) },
            S = steps.Select(Pack).ToList(),
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(packed);
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true)) deflate.Write(json, 0, json.Length);
        string head = steps.Any(s => UsesReroll(s) || s.Inner?.Any(UsesReroll) == true) ? Prefix23
            : steps.Any(s => UsesPrayerLeft(s) || s.Inner?.Any(UsesPrayerLeft) == true) ? Prefix21
            : steps.Any(s => UsesToolIf(s) || s.Inner?.Any(UsesToolIf) == true) ? Prefix20
            : steps.Any(s => UsesBuy(s) || s.Inner?.Any(UsesBuy) == true) ? Prefix19
            : steps.Any(s => UsesFishSetup(s) || s.Inner?.Any(UsesFishSetup) == true) ? Prefix18 : steps.Any(s => s.IsLoop) ? Prefix17 : Head(steps, stop, stopAtEnd);
        return head + Convert.ToBase64String(buffer.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    static string Head(IEnumerable<Step> steps, Goal? stop, bool stopAtEnd) =>
        steps.Any(UsesHuntSetup) ? Prefix15 : steps.Any(UsesCurrency) || stop?.Until == Until.Currency ? Prefix14 : steps.Any(Uses023) ? Prefix12 : steps.Any(Uses022) ? Prefix11 : steps.Any(Uses021) ? Prefix10 : steps.Any(Uses020) ? Prefix9 : steps.Any(Uses019) ? Prefix8 : steps.Any(Uses018) || Techniques.Is(stop?.Subject) ? Prefix7 : steps.Any(Uses017) ? Prefix6 : steps.Any(Uses015) ? Prefix5 : stopAtEnd || steps.Any(Uses013) ? Prefix4 : stop != null ? Prefix3 : steps.Any(UsesNew) ? Prefix2 : Prefix;

    static PackedStep Pack(Step s) => new PackedStep { E = s.Entity, T = s.TargetId, X = s.Extra, N = s.Name, U = (int)s.Until, A = s.Amount, J = s.Subject, K = Named(s.Until, s.Subject, s.SubjectName), L = s.Lane > 1 ? Math.Min(s.Lane, Queue.MaxLanes) : 0, M = s.Mode, B = s.Bait, F = s.FishBait, Q = s.ToToolbelt == true ? true : null,
                O = s.Or == null ? null : new PackedGoal { U = (int)s.Or.Until, A = s.Or.Amount, J = s.Or.Subject, K = Named(s.Or.Until, s.Or.Subject, s.Or.SubjectName) },
                P = s.Or == null || s.More is not { Count: > 0 } ? null : s.More.Select(g => new PackedGoal { U = (int)g.Until, A = g.Amount, J = g.Subject, K = Named(g.Until, g.Subject, g.SubjectName) }).ToList(),
                C = s.If == null ? null : new PackedGoal { U = (int)s.If.Until, A = s.If.Amount, J = s.If.Subject, K = s.If.SubjectName, T = s.If.Than, TN = s.If.ThanName },
                G = s.Loadouts is not { Count: > 0 } ? null : s.Loadouts.Select(r => new PackedRule { A = r.Against, N = r.AgainstName, M = r.Monster, L = r.Loadout, K = r.LoadoutName }).ToList(),
                R = s.OnlyListed == true ? true : null, V = s.OnlyListed == true ? s.KeepCoins : null,
                I = s.IsLoop ? (s.Inner ?? new()).Select(Pack).ToList() : null, Y = s.IsLoop && s.CheckEach == true ? true : null };

    public static bool TryImport(string? code, out string name, out List<Step> steps, out bool repeat, out string problem) =>
        TryImport(code, out name, out steps, out repeat, out _, out _, out problem);

    public static bool TryImport(string? code, out string name, out List<Step> steps, out bool repeat, out Goal? stop, out string problem) =>
        TryImport(code, out name, out steps, out repeat, out stop, out _, out problem);

    public static bool TryImport(string? code, out string name, out List<Step> steps, out bool repeat, out Goal? stop, out bool stopAtEnd, out string problem)
    {
        name = "";
        steps = new List<Step>();
        repeat = false;
        stop = null;
        stopAtEnd = false;
        problem = "";
        code = new string((code ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (code.Length == 0) { problem = Lang.T("share.there_no_code_read_paste", "There is no code to read. Paste one into the box first."); return false; }
        if (code.Length > MaxCodeLength) { problem = Lang.T("share.text_too_long_share_code", "That text is too long to be a share code."); return false; }
        string prefix = new[] { Prefix23, Prefix21, Prefix20, Prefix19, Prefix18, Prefix17, Prefix15, Prefix14, Prefix12, Prefix11, Prefix10, Prefix9, Prefix8, Prefix7, Prefix6, Prefix5, Prefix4, Prefix3, Prefix2 }.FirstOrDefault(p => code.StartsWith(p, StringComparison.Ordinal)) ?? Prefix;
        if (!code.StartsWith(prefix, StringComparison.Ordinal))
        {
            // "AQ24:..." and later (and AQ16, AQ22): made by a newer Action Queue than this one.
            int colon = code.IndexOf(':');
            problem = colon > 2 && colon <= 6 && code.StartsWith("AQ", StringComparison.Ordinal) && code[2..colon].All(char.IsDigit)
                ? Lang.T("share.code_was_made_by_newer", "That code was made by a newer version of Action Queue. Update the mod to read it.")
                : Lang.T("share.not_a_share_code", "That is not an Action Queue share code (it must start with AQ1: to AQ23:).");
            return false;
        }

        Packed? packed;
        try
        {
            string body = code[prefix.Length..].Replace('-', '+').Replace('_', '/');
            body = body.PadRight(body.Length + (4 - body.Length % 4) % 4, '=');
            using var source = new MemoryStream(Convert.FromBase64String(body));
            using var deflate = new DeflateStream(source, CompressionMode.Decompress);
            using var unpacked = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = deflate.Read(chunk, 0, chunk.Length)) > 0)
            {
                unpacked.Write(chunk, 0, read);
                if (unpacked.Length > MaxUnpackedBytes) { problem = Lang.T("share.code_unpacks_far_more_than", "That code unpacks to far more than a queue can be."); return false; }
            }
            packed = JsonSerializer.Deserialize<Packed>(unpacked.ToArray());
        }
        catch (Exception)
        {
            problem = Lang.T("share.code_damaged_part_may_missing", "That code is damaged (part of it may be missing). Copy it again in full.");
            return false;
        }
        if (packed?.S == null || packed.S.Count == 0) { problem = Lang.T("share.code_holds_no_steps", "That code holds no steps."); return false; }
        if (packed.S.Count + packed.S.Sum(s => s?.I?.Count ?? 0) > MaxSteps) { problem = Lang.F("share.code_holds_more_than_steps", "That code holds more than {maxSteps} steps.", ("maxSteps", MaxSteps)); return false; }

        foreach (PackedStep s in packed.S)
        {
            Step? step = Unpack(s, outer: true);
            if (step == null)
            {
                problem = Lang.T("share.code_holds_step_makes_no", "That code holds a step that makes no sense, so none of it was taken.");
                steps.Clear();
                return false;
            }
            steps.Add(step);
        }
        if (packed.W is { } w)
        {
            if (!Sensible(w.U, w.A) || !Queue.StopKind((Until)w.U) || string.IsNullOrWhiteSpace(w.J)
                || Queue.CleanStop(new Goal { Until = (Until)w.U, Amount = w.A, Subject = w.J, SubjectName = w.K ?? "" }) == null)
            {
                problem = Lang.T("share.code_holds_stop_queue_makes", "That code holds a stop for the queue that makes no sense, so none of it was taken.");
                steps.Clear();
                return false;
            }
            stop = new Goal { Until = (Until)w.U, Amount = w.A, Subject = Clip(w.J), SubjectName = Clip(w.K) };
            stopAtEnd = packed.Z;
        }
        name = CleanName(packed.N);
        repeat = packed.R;
        return true;
    }

    /// <summary>A packed step as the queue gets it, null when it makes no sense (a loop only at the top, holding no loop).</summary>
    static Step? Unpack(PackedStep s, bool outer)
    {
        if (s?.E != null) s.E = Clip(s.E);   // (first: the checks below read it as the step will)
        if (s == null || string.IsNullOrWhiteSpace(s.E) || string.IsNullOrWhiteSpace(s.T) || !Sensible(s.U, s.A)
            || s.L < 0 || s.L > Queue.MaxLanes || s.O != null && (!Sensible(s.O.U, s.O.A) || s.O.U == (int)Until.Stops)
            || s.P != null && (s.O == null || s.P.Count > Step.MostGoals - 2 || s.P.Any(g => g == null || !Sensible(g.U, g.A) || g.U == (int)Until.Stops))
            || (s.O != null || s.P != null) && s.E is Step.SellEntity or Step.BuyEntity or Step.EquipEntity or Step.UnequipEntity or Step.SwitchEntity
            || s.C != null && IfOf(s.C) == null
            || s.B != null && s.E != Step.HuntingId   // (hunt steps only)
            || s.F != null && s.E != Step.FishingId   // (fishing steps only)
            || s.G != null && (s.G.Count == 0 || s.G.Count > Queue.CombatStyles.Length + Queue.MostMonsterRules || s.E != "MelvorBase:Combat"   // (fight steps only)
                || Queue.CleanLoadouts(RulesOf(s.G)) is not { } clean || clean.Count != s.G.Count)
            || s.R != null && (s.E != "MelvorBase:Combat" || s.X != Targets.Slayer || s.G?.Any(r => r.M) != true)   // (slayer steps with a list only)
            || s.V != null && (s.R != true || s.V is < 0 or > Queue.MaxKeepCoins)
            || s.I != null && (!outer || s.E != Step.LoopEntity)   // (a loop with no steps is kept: it is skipped when it runs)
            || s.E == Step.LoopEntity && (s.I == null || !outer)
            || s.E != Step.LoopEntity && (StepTool(s, s.U) || s.O != null && StepTool(s, s.O.U) || s.P != null && s.P.Any(g => StepTool(s, g.U)))   // (a loop's goal, or "until the toolbelt holds" what the step puts in it)
            || s.Y != null && s.E != Step.LoopEntity
            || s.Q != null && s.E is Step.SellEntity or Step.EquipEntity or Step.UnequipEntity or Step.SwitchEntity or Step.LoopEntity   // (an action's)
            || s.E == Step.LoopEntity && (!Step.LoopKind((Until)s.U) || s.O != null && !Step.LoopKind((Until)s.O.U) || s.P != null && s.P.Any(g => !Step.LoopKind((Until)g.U))))   // (goals the window offers a loop)
            return null;
        var step = new Step
        {
            Entity = Clip(s.E), TargetId = Clip(s.T), Extra = Clip(s.X), Name = Clip(s.N),
            Until = (Until)s.U, Amount = s.A, Subject = Clip(s.J), SubjectName = Clip(s.K), Lane = Math.Max(1, s.L), Mode = s.M == null ? null : Clip(s.M), Bait = s.B, FishBait = s.F == null ? null : Clip(s.F), ToToolbelt = s.Q == true ? true : null,
            Or = s.O == null ? null : new Goal { Until = (Until)s.O.U, Amount = s.O.A, Subject = Clip(s.O.J), SubjectName = Clip(s.O.K) },
            More = s.P is { Count: > 0 } ? s.P.Select(g => new Goal { Until = (Until)g.U, Amount = g.A, Subject = Clip(g.J), SubjectName = Clip(g.K) }).ToList() : null,
            If = s.C == null ? null : IfOf(s.C),
            Loadouts = s.G == null ? null : Queue.CleanLoadouts(RulesOf(s.G)), OnlyListed = s.R == true ? true : null, KeepCoins = s.V is > 0 ? s.V : null,
        };
        if (s.I != null)
        {
            step.CheckEach = s.Y == true ? true : null;
            step.Inner = new List<Step>();
            foreach (PackedStep i in s.I)
            {
                if (Unpack(i, outer: false) is not { } inner) return null;
                inner.Lane = 1;   // (it runs in its loop's lane)
                step.Inner.Add(inner);
            }
        }
        return step;
    }

    /// <summary>A packed "only if" as the step gets it: clipped first, then checked, so what is checked is what is kept
    /// (Gemini, round 2: a code whose condition only falls apart when clipped is refused, not taken without it).</summary>
    static Goal? IfOf(PackedGoal c) => Queue.CleanIf(new Goal
    {
        Until = (Until)c.U, Amount = c.A, Subject = Clip(c.J), SubjectName = Clip(c.K), Than = c.T == null ? null : Clip(c.T), ThanName = c.T == null ? null : Clip(c.TN),
    });

    /// <summary>Packed loadout rules as the step gets them, clipped (then checked by the caller through CleanLoadouts).</summary>
    static List<LoadoutRule> RulesOf(List<PackedRule> rules) =>
        rules.Select(r => new LoadoutRule { Against = Clip(r?.A), AgainstName = Clip(r?.N), Monster = r?.M ?? false, Loadout = Clip(r?.L), LoadoutName = Clip(r?.K) }).ToList();

    static string Clip(string? text)
    {
        text = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length <= MaxText ? text : text[..MaxText];
    }

    /// <summary>A name a queue may be saved under: no line breaks, not too long.</summary>
    public static string CleanName(string? name)
    {
        name = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return name.Length <= 40 ? name : name[..40].Trim();
    }
}
