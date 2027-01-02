using System.Linq;
using CheatMenu;
using Godot;

namespace ActionQueue;

/// <summary>
/// The window's "only these monsters, reroll the rest": a part of "switch loadout for each monster" for a slayer step,
/// shown under that box while it is ticked. It uses the same monster rows, and adds the coins to keep and a short hint.
/// </summary>
public sealed partial class QueueWindow
{
    readonly HBoxContainer _onlyRow = new();
    readonly CheckBox _onlyBox = new() { Text = Lang.T("window.only.box", "only these monsters, reroll the rest") };
    readonly SpinBox _onlyKeep = new() { MinValue = 0, MaxValue = Queue.MaxKeepCoins, Step = 1, Value = 0, CustomMinimumSize = new Vector2(120, 0), SelectAllOnFocus = true };
    Label _onlyKeepText = null!, _onlyCurrency = null!, _onlyHint = null!;

    /// <summary>Ticked, for a slayer step that switches loadouts.</summary>
    bool OnlyOn => _onlyRow.Visible && _onlyBox.ButtonPressed;

    void BuildOnlyRow()
    {
        _onlyRow.AddThemeConstantOverride("separation", 10);
        _onlyRow.AddChild(new Control { CustomMinimumSize = new Vector2(24, 0) });
        _onlyBox.TooltipText = Lang.F("window.only.tip", "This step fights only the tasks for the monsters you list (up to {most}). For any other task it pays the slayer master\nfor a new one until one of yours comes up. Nothing is paid when none of them can come up (blocked, locked).\nOnly while the game is open: when it is closed, the step ends and the queue goes on with the next one.", ("most", Queue.MostMonsterRules));
        _onlyBox.Toggled += on =>
        {
            if (!on && _gearMonsterCount == 1 && _gearMonsters[0].Monster.SelectedKey == null) _gearMonsterCount = 0;   // (the row it opened)
            GearShown();
        };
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

    /// <summary>The box for a slayer step that switches loadouts; the coins and the hint only while it is ticked.</summary>
    void ShowOnlyRow(Target? target)
    {
        _onlyRow.Visible = target?.Extra == Targets.Slayer && _gearBox.ButtonPressed;
        _onlyKeepText.Visible = _onlyKeep.Visible = _onlyCurrency.Visible = OnlyOn;
        if (_onlyHint != null) _onlyHint.Visible = OnlyOn;
    }

    /// <summary>The coins the character has, and what is missing or what happens when the game is closed.</summary>
    void PaintOnlyHint(Target? target)
    {
        if (_onlyHint == null || target == null || !OnlyOn) return;
        var monsters = _gearMonsters.Take(_gearMonsterCount).Select(r => r.Monster.SelectedKey ?? "").Where(k => k != "").ToList();
        PaintOnlyCoins();
        _onlyHint.Text = monsters.Count > 0 && !Targets.AnyCanCome(target.Id, monsters)
            ? Lang.T("window.only.hint_none", "None of these monsters can come up now (blocked, or not unlocked yet): the step would be skipped.")
            : Lang.T("window.only.hint", "Only while the game is open. When you close it, this step ends and the queue goes on with the next one.");
    }

    /// <summary>"Slayer Coins (18,420)": what the character has now, kept up to date while the window is open.</summary>
    void PaintOnlyCoins()
    {
        if (OnlyOn && GearTarget is { } target) _onlyCurrency.Text = Targets.RerollWallet(target.Id);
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
    public string OnlyCoinsText => _onlyCurrency.Visible ? _onlyCurrency.Text : "";
}
