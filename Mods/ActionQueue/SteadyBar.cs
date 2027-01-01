using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.CurrencyWallets;
using GamesByMalcs.Melvor2.Components.Inventories;
using GamesByMalcs.Melvor2.Components.Trackers;
using GamesByMalcs.Melvor2.Data.Currencies;
using GamesByMalcs.Melvor2.Data.Items;
using Godot;

namespace ActionQueue;

/// <summary>
/// Keeps the game's bottom bar still while the queue runs. The game counts its rates from the start of the current
/// action, closes the bar whenever no action runs, and makes each part as wide as its text: with short steps or a loop
/// it empties, closes and jumps at every step. While the queue runs, the rates are taken over the bar's whole tracking
/// period (the game's own "current only" button, switched off), the last skill stays shown until the next step starts,
/// and each part keeps the most room it needed lately. When the queue stops, the bar is the game's again.
/// </summary>
sealed class SteadyBar
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const string SwitchedMeta = "action_queue_switched_off";
    /// <summary>Room that was not needed for this many seconds is given back.</summary>
    const double KeepRoom = 600;
    /// <summary>After this many milliseconds of one action its own speed says when its materials run out.</summary>
    const double OwnSpeedAfter = 60_000;
    /// <summary>Room is given in steps, so one more digit does not move anything.</summary>
    const float RoomStep = 12;

    /// <summary>The parts whose width changes, by the footer's own part they are in ("" for the footer itself).
    /// (The time to the next level is not one: the game gives it a fixed width, and the XP Left mod its own.)</summary>
    static readonly (string Owner, string Name)[] s_parts =
    {
        ("", "EntityName"), ("", "CurrentActionContainer"),
        ("ExperienceView", "ExperienceRateContainer"),
        ("BankView", "BankGainLoss"), ("BankView", "GainsContainer"), ("BankView", "LossesContainer"), ("BankView", "TimeUntilDepletionLabel"),
        ("EquipableView", "LossesContainer"),
    };

    /// <summary>The parts the game shows only at times: while one is hidden, an empty one of its width takes its place.</summary>
    static readonly (string Owner, string Name)[] s_hiding =
    {
        ("", "PresenceContainer"), ("", "DamageView"), ("", "EquipableView"), ("BankView", "ShowAllGainsLabel"), ("BankView", "ShowAllLossesLabel"),
    };

    /// <summary>The most room a part needed in this stretch of <see cref="KeepRoom"/> seconds and in the one before it.</summary>
    sealed class Room
    {
        public Vector2 Before;
        public float Width, WidthBefore;
        public double Since;
        public Control? Spacer;
        public float Most => Math.Max(Width, WidthBefore);
    }

    readonly Dictionary<Control, Room> _rooms = new();
    readonly List<TrackerComponentFooterView> _footers = new();
    readonly SceneTree _tree;
    readonly Action<string> _log;
    TrackerComponent? _last;
    Game? _game;
    bool _on, _broken;
    /// <summary>What each action used up when it was last measured (a step that just started has no samples yet).</summary>
    readonly Dictionary<object, HashSet<object>> _uses = new(ReferenceEqualityComparer.Instance);
    /// <summary>The time left written last, and for which action.</summary>
    (object? Action, double Hours) _written;
    object? _action;
    /// <summary>With no bar in the tree: not searched for again before this moment.</summary>
    ulong _lookAgain;

    public SteadyBar(SceneTree tree, Action<string> log)
    {
        (_tree, _log) = (tree, log);
        // Runs last in each frame, so what the game changed in the bar is put right before it is drawn. (The loader's
        // Frame comes before the game's own updates.) It stands still while the game computes offline progress.
        var last = new Timer { Name = "ActionQueueSteadyBar", WaitTime = 0.001, Autostart = true, ProcessPriority = int.MaxValue };
        last.Timeout += Tick;
        tree.Root.CallDeferred(Node.MethodName.AddChild, last);
    }

    void Tick()
    {
        try { Look(); }
        catch (Exception e)
        {
            // (the bar is given back as it was; the next start of the queue tries again)
            _broken = true;
            _log("The bottom bar could not be kept still: " + e.Message);
            try { Undo(); }
            catch (Exception again) { _log("The bottom bar could not be put back: " + again.Message); }
            _on = false;
        }
    }

    void Look()
    {
        Game? game = Queue.CurrentGame;
        // (another character's skill must not be shown, nor kept alive)
        if (!ReferenceEquals(game, _game)) { _game = game; _last = null; _uses.Clear(); _lookAgain = 0; }
        if (game == null || !Queue.SteadyBar || !Queue.Running)
        {
            bool on = _on;
            _on = _broken = false;
            if (on) Undo();
            return;
        }
        if (_broken) return;
        ulong now = Time.GetTicksMsec();
        // Searching the whole tree takes longer than a frame on a busy page: the bar found is kept while it is there.
        bool there = _footers.Count > 0 && _footers.TrueForAll(f => GodotObject.IsInstanceValid(f) && f.IsInsideTree());
        if (!there && now >= _lookAgain)
        {
            _lookAgain = now + 5000;
            _footers.Clear();
            Collect(_tree.Root);
        }
        _on = true;
        foreach (TrackerComponentFooterView footer in _footers)
        {
            if (!GodotObject.IsInstanceValid(footer) || !footer.IsInsideTree()) continue;
            CountWholePeriod(footer);
            StayOpen(footer);
            TimeLeft(footer);
            KeepLine(footer);
            KeepWidths(footer, now / 1000.0);
        }
    }

    void Collect(Node node)
    {
        if (node is TrackerComponentFooterView footer) { _footers.Add(footer); return; }
        foreach (Node child in node.GetChildren()) Collect(child);
    }

    Label? TimeLine(TrackerComponentFooterView footer) =>
        Part(footer, "BankView") is { } bank ? Part(bank, "TimeUntilDepletionLabel") as Label : null;

    /// <summary>The line with the time left keeps its height while it is empty, so the rates above it stay where they are.</summary>
    void KeepLine(TrackerComponentFooterView footer)
    {
        if (TimeLine(footer) is not { Visible: false } line) return;
        line.Text = " ";
        line.Visible = true;
    }

    void KeepWidths(TrackerComponentFooterView footer, double now)
    {
        if (!footer.IsVisibleInTree()) return;
        foreach (var (owner, name) in s_parts)
            if (Find(footer, owner, name) is { } part && part.IsVisibleInTree())
            {
                Room room = Measure(part, now);
                float width = Math.Max(room.Before.X, room.Most);
                if (Math.Abs(part.CustomMinimumSize.X - width) >= 1) part.CustomMinimumSize = new Vector2(width, part.CustomMinimumSize.Y);
            }
        foreach (var (owner, name) in s_hiding)
            if (Find(footer, owner, name) is { } part && part.GetParent() is HBoxContainer row) KeepPlace(part, row, now);
    }

    Control? Find(TrackerComponentFooterView footer, string owner, string name) =>
        (owner == "" ? footer : Part(footer, owner)) is { } from ? Part(from, name) as Control : null;

    Room Measure(Control part, double now)
    {
        if (!_rooms.TryGetValue(part, out Room? room)) _rooms[part] = room = new Room { Before = part.CustomMinimumSize, Since = now };
        if (now - room.Since > KeepRoom) (room.WidthBefore, room.Width, room.Since) = (room.Width, 0, now);
        // (what the content needs, without the room given here)
        if (part.Visible) room.Width = Math.Max(room.Width, MathF.Ceiling(part.GetMinimumSize().X / RoomStep) * RoomStep);
        return room;
    }

    void KeepPlace(Control part, HBoxContainer row, double now)
    {
        Room room = Measure(part, now);
        float width = part.Visible ? 0 : room.Most;
        if (width > 0 && room.Spacer == null)
        {
            room.Spacer = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
            row.AddChild(room.Spacer);
            row.MoveChild(room.Spacer, part.GetIndex() + 1);
        }
        if (room.Spacer == null || !GodotObject.IsInstanceValid(room.Spacer)) return;
        room.Spacer.CustomMinimumSize = new Vector2(Math.Max(room.Before.X, width), 0);
        room.Spacer.Visible = width > 0;
    }

    /// <summary>
    /// The time until something runs out, for what the current action uses. Over the whole period the game also counts
    /// what only earlier steps used: once that is gone its time is 0, which empties the line.
    /// </summary>
    void TimeLeft(TrackerComponentFooterView footer)
    {
        if (Part(footer, "BankView") is not TrackerBankView { ShowCurrentOnly: false } bank || s_write == null
            || Part(bank, "Tracker") is not TrackerComponent { IsPassive: false } tracker || Part(bank, "Period") is not IReadOnlyTrackerPeriod period) return;
        if (tracker.ActionDescription is { } now) _action = now;
        if (_action == null || ReferenceEquals(_written.Action, _action) && Part(bank, "TimeUntilDepleted") is double shown && shown == _written.Hours) return;

        // The current action's own speed once it has run for a while; before that (short steps, a loop) the whole period's,
        // in which the time other steps took is counted too.
        HashSet<object>? uses = null;
        (int Min, int Max)? own = null;
        if (tracker.ActionDescription is { } action && tracker.GetSampleRangeForDescription(action, period) is { Min: >= 0 } range)
        {
            var found = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var (item, samples) in period.Items) if (Sum(i => samples[i], range) < 0) found.Add(item);
            foreach (var (item, samples) in period.Equipables) if (Sum(i => samples[i], range) < 0) found.Add(item);
            foreach (var (currency, samples) in period.Currencies) if (Sum(i => samples[i], range) < 0) found.Add(currency);
            if (found.Count > 0)
            {
                _uses[action] = found;
                if ((range.Max - range.Min) * period.SamplePeriod >= Math.Min(OwnSpeedAfter, period.CycleDuration / 2)) own = range;
            }
        }
        _uses.TryGetValue(_action, out uses);

        double hours = double.MaxValue;
        Item? first = null;
        Currency? money = null;
        double span = (own is { } o ? o.Max - o.Min : period.Items.RecordedCount) * period.SamplePeriod / 3600000.0;
        double Used(double total, Func<int, double> sample) => own is { } run ? Sum(sample, run) : total;
        if (uses != null && span > 0)
        {
            TrackableInventory? inventory = tracker.TrackedInventories.FirstOrDefault();
            TrackableWallet? wallet = tracker.TrackedWallets.FirstOrDefault();
            void Take(double total, double left, Item? item, Currency? currency)
            {
                if (total >= 0 || left * span / -total >= hours) return;
                (hours, first, money) = (left * span / -total, item, currency);
            }
            foreach (var (item, samples) in period.Items) if (uses.Contains(item)) Take(Used(samples.Total, i => samples[i]), inventory?.GetQuantity(item) ?? 0, item, null);
            foreach (var (item, samples) in period.Equipables) if (uses.Contains(item)) Take(Used(samples.Total, i => samples[i]), tracker.GetEquipableQuantity(item), item, null);
            foreach (var (currency, samples) in period.Currencies) if (uses.Contains(currency)) Take(Used(samples.Total, i => samples[i]), wallet?.GetQuantity(currency) ?? 0, null, currency);
        }
        Set(bank, "TimeUntilDepleted", hours);
        Set(bank, "ItemBeingDepleted", first);
        Set(bank, "CurrencyBeingDepleted", money);
        s_write.Invoke(bank, null);
        if (TimeLine(footer) is { } line) line.Visible = hours < double.MaxValue;
        _written = (_action, hours);
    }

    static double Sum(Func<int, double> sample, (int Min, int Max) range)
    {
        double sum = 0;
        for (int i = range.Min; i < range.Max; i++) sum += sample(i);
        return sum;
    }

    static readonly MethodInfo? s_write = typeof(TrackerBankView).GetMethod("UpdateDepletionLabelText", All, Type.EmptyTypes);

    static void Set(object on, string name, object? value) => typeof(TrackerBankView).GetProperty(name, All)?.SetValue(on, value);

    /// <summary>Switches the game's "current only" off, once per footer: the player can still switch it on again.</summary>
    void CountWholePeriod(TrackerComponentFooterView footer)
    {
        if (Part(footer, "CurrentOnlyButton") is not BaseButton button || button.HasMeta(SwitchedMeta)) return;
        button.SetMeta(SwitchedMeta, button.ButtonPressed);
        button.ButtonPressed = false;
    }

    /// <summary>Shows the last skill again when the game closed the footer because its action stopped.</summary>
    void StayOpen(TrackerComponentFooterView footer)
    {
        if (Part(footer, "Tracker") is TrackerComponent tracker)
        {
            if (!tracker.IsPassive) _last = tracker;
        }
        else if (_last != null) footer.Bind(_last);
    }

    void Undo()
    {
        foreach (var (part, room) in _rooms)
        {
            if (GodotObject.IsInstanceValid(part) && room.Spacer == null) part.CustomMinimumSize = new Vector2(room.Before.X, part.CustomMinimumSize.Y);
            if (room.Spacer != null && GodotObject.IsInstanceValid(room.Spacer)) room.Spacer.QueueFree();
        }
        _rooms.Clear();
        foreach (TrackerComponentFooterView footer in _footers)
        {
            if (!GodotObject.IsInstanceValid(footer)) continue;
            if (Part(footer, "CurrentOnlyButton") is BaseButton button && button.HasMeta(SwitchedMeta))
            {
                if (button.GetMeta(SwitchedMeta).AsBool()) button.ButtonPressed = true;
                button.RemoveMeta(SwitchedMeta);
            }
            if (TimeLine(footer) is { Text: " " } line) line.Visible = false;
            // (its action no longer runs, so only this mod kept it open)
            if (Part(footer, "Tracker") is TrackerComponent { IsPassive: false, IsPaused: true }) footer.Unbind();
        }
        _last = null;
        (_action, _written) = (null, default);
    }

    readonly Dictionary<(Type, string), PropertyInfo?> _properties = new();

    /// <summary>One of the game's private parts; one that a game update took away is told once and left out.</summary>
    object? Part(object from, string name)
    {
        var key = (from.GetType(), name);
        if (!_properties.TryGetValue(key, out PropertyInfo? property))
        {
            _properties[key] = property = from.GetType().GetProperty(name, All);
            if (property == null) _log($"This game version's skill footer has no {name}: the steady bar works without it.");
        }
        return property?.GetValue(from);
    }
}
