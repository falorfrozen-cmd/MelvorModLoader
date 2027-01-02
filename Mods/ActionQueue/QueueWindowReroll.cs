using System;
using System.Linq;
using CheatMenu;
using Godot;

namespace ActionQueue;

/// <summary>
/// The window's "only these monsters, reroll the rest" for a slayer step: the box, the coins to keep, and under the
/// monster rows a hint with what it costs. The monsters themselves are the rows of "switch loadout for each monster".
/// </summary>
public sealed partial class QueueWindow
{
    readonly HBoxContainer _onlyRow = new();
    readonly CheckBox _onlyBox = new() { Text = Lang.T("window.only.box", "only these monsters, reroll the rest") };
    readonly SpinBox _onlyKeep = new() { MinValue = 0, MaxValue = Queue.MaxKeepCoins, Step = 1, Value = 0, CustomMinimumSize = new Vector2(120, 0), SelectAllOnFocus = true };
    Label _onlyKeepText = null!, _onlyCurrency = null!, _onlyHint = null!;

    /// <summary>Ticked, for a slayer step.</summary>
    bool OnlyOn => _onlyRow.Visible && _onlyBox.ButtonPressed;

    void BuildOnlyRow()
    {
        _onlyRow.AddThemeConstantOverride("separation", 10);
        _onlyBox.TooltipText = Lang.F("window.only.tip", "This step fights only the tasks for the monsters you list (up to {most}). For any other task it pays the slayer master\nfor a new one until one of yours comes up. Nothing is paid when none of them can come up (blocked, locked).", ("most", Queue.MostMonsterRules));
        _onlyBox.Toggled += _ => GearShown();
        _onlyRow.AddChild(_onlyBox);
        _onlyKeepText = Style.Label(Lang.T("window.only.keep", "keep at least"), Style.Text);
        _onlyRow.AddChild(_onlyKeepText);
        _onlyKeep.TooltipText = Lang.T("window.only.keep_tip", "No reroll that would leave you with fewer coins than this. The step is over then, and the queue goes on.");
        _onlyRow.AddChild(_onlyKeep);
        _onlyCurrency = Style.Label("", Style.Text);
        _onlyRow.AddChild(_onlyCurrency);
        _stepForm.AddChild(_onlyRow);
    }

    void BuildOnlyHint()
    {
        _onlyHint = Style.Label("", Style.Muted);
        _onlyHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _stepForm.AddChild(_onlyHint);
    }

    /// <summary>The box for a slayer step only; the coins and the hint only while it is ticked.</summary>
    void ShowOnlyRow(Target? target)
    {
        _onlyRow.Visible = target?.Extra == Targets.Slayer;
        _onlyKeepText.Visible = _onlyKeep.Visible = _onlyCurrency.Visible = OnlyOn;
        if (_onlyHint != null) _onlyHint.Visible = OnlyOn;
    }

    /// <summary>What a task of the listed monsters costs about, and what the step does only while the game is open.</summary>
    void PaintOnlyHint(Target? target)
    {
        if (_onlyHint == null || target == null || !OnlyOn) return;
        var monsters = _gearMonsters.Take(_gearMonsterCount).Select(r => r.Monster.SelectedKey ?? "").Where(k => k != "").ToList();
        if (Targets.RerollOdds(target.Id, monsters) is not { } odds) { _onlyHint.Text = ""; return; }
        _onlyCurrency.Text = odds.Currency;
        string cost = monsters.Count == 0 ? Lang.F("window.only.hint_pick", "Pick the monsters to fight. A reroll costs {cost:N0} {currency}.", ("cost", odds.Cost), ("currency", odds.Currency))
            : odds.Rerolls is not { } rerolls ? Lang.T("window.only.hint_none", "None of these monsters can come up now (blocked, or not unlocked yet): the step would be skipped.")
            : Lang.F("window.only.hint_cost", "About {rerolls:0.#} reroll(s) for each task, {coins:N0} {currency} (one costs {cost:N0}).", ("rerolls", rerolls), ("coins", Math.Round(rerolls * odds.Cost)), ("currency", odds.Currency), ("cost", odds.Cost));
        _onlyHint.Text = cost + " " + Lang.T("window.only.hint_offline", "A reroll also drops the progress of the task it replaces. It rerolls while the game is closed too, but loadouts are only switched while it is open: a monster that needs another one waits for you.");
    }

    /// <summary>The box and the coins into the step being added or saved.</summary>
    void PutOnly(Step step)
    {
        bool only = OnlyOn && step.Extra == Targets.Slayer && step.Loadouts != null;
        step.OnlyListed = only ? true : null;
        step.KeepCoins = only && _onlyKeep.Value > 0 ? (long)_onlyKeep.Value : null;
    }

    void LoadOnly(Step s)
    {
        _onlyBox.SetPressedNoSignal(s.OnlyListed == true);
        _onlyKeep.Value = s.KeepCoins ?? 0;
    }

    void ClearOnly()
    {
        _onlyBox.SetPressedNoSignal(false);
        _onlyKeep.Value = 0;
    }

    // ---------------------------------------------------------------- for tests

    /// <summary>For tests: ticking the box and typing the coins to keep, as the player does; the hint as it reads.</summary>
    public void PressOnly(bool on) => _onlyBox.ButtonPressed = on;
    public void SetOnlyKeep(long coins) => _onlyKeep.Value = coins;
    public string OnlyHintText => _onlyHint.Visible ? _onlyHint.Text : "";
}
