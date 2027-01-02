namespace LambdaBoss.FormulaBar.Undo;

/// <summary>The key that ended an edit: Excel finishes its own edit with the same one.</summary>
internal enum FinishKey
{
    /// <summary>The edit was dropped (Esc): nothing is written or moved.</summary>
    None,
    Enter,
    ShiftEnter,
    Tab,
    ShiftTab,

    /// <summary>Write into every selected cell.</summary>
    CtrlEnter,

    /// <summary>A legacy array formula over the selection.</summary>
    CtrlShiftEnter,

    /// <summary>An arrow or a click on the sheet: written with Enter, then the selection goes where that leads.</summary>
    Pointed,

    /// <summary>A save in Excel was called off for the formula: written with Enter, and the selection stays.</summary>
    Stay,

    /// <summary>Ctrl+S: the same, and the workbook is saved once it is in.</summary>
    Save
}

/// <summary>One key going down or up.</summary>
internal readonly record struct KeyStroke(ushort Vk, bool Up);

/// <summary>The keys that write a cell through Excel's own edit, and the order held keys are played back in. Pure.</summary>
internal static class CommitKeys
{
    public const ushort VkBack = 0x08;
    public const ushort VkTab = 0x09;
    public const ushort VkReturn = 0x0D;
    public const ushort VkShift = 0x10;
    public const ushort VkControl = 0x11;
    public const ushort VkMenu = 0x12;
    public const ushort VkEscape = 0x1B;
    public const ushort VkEnd = 0x23;
    public const ushort VkHome = 0x24;
    public const ushort VkDelete = 0x2E;
    public const ushort VkV = 0x56;
    public const ushort VkF2 = 0x71;
    public const ushort VkLShift = 0xA0;
    public const ushort VkRShift = 0xA1;
    public const ushort VkLControl = 0xA2;
    public const ushort VkRControl = 0xA3;
    public const ushort VkLMenu = 0xA4;
    public const ushort VkRMenu = 0xA5;
    public const ushort VkLWin = 0x5B;
    public const ushort VkRWin = 0x5C;

    /// <summary>Each physical modifier key, to see which are held.</summary>
    public static readonly ushort[] Modifiers =
        { VkLShift, VkRShift, VkLControl, VkRControl, VkLMenu, VkRMenu, VkLWin, VkRWin };

    /// <summary>A click kept among the keys: the left button's own code, which no key has.</summary>
    public static readonly KeyStroke Click = new(0x01, false);

    /// <summary>Caps Lock, Num Lock, Scroll Lock: each press turns it over, kept by the gate or not.</summary>
    public static readonly ushort[] Locks = { 0x14, 0x90, 0x91 };

    public static bool IsLock(ushort vk) => Array.IndexOf(Locks, vk) >= 0;

    public static bool IsModifier(ushort vk) =>
        vk is VkShift or VkControl or VkMenu || Array.IndexOf(Modifiers, vk) >= 0;

    /// <summary>What goes into the cell.</summary>
    public enum Content
    {
        /// <summary>The text wasn't changed: F2 and the finishing key, as the user would in Excel's bar.</summary>
        Unchanged,

        /// <summary>The clipboard's text replaces the cell's.</summary>
        Paste,

        /// <summary>The text was deleted: the cell is emptied.</summary>
        Empty
    }

    /// <summary>Alt and Win: while one is down the user may be switching programs, so nothing is sent.</summary>
    public static readonly ushort[] Switching = { VkLMenu, VkRMenu, VkLWin, VkRWin };

    /// <summary>Held keys up, then F2: on its own, so nothing follows until Excel is seen to be editing.</summary>
    public static List<KeyStroke> OpenEdit(IEnumerable<ushort> heldKeys)
    {
        var keys = LetGo(heldKeys);
        Press(keys, VkF2);
        return keys;
    }

    /// <summary>
    ///     In Excel's edit: held keys up, select all the text, paste. Ctrl+End then Ctrl+Shift+Home
    ///     selects; Ctrl+A would open the Function Arguments dialog.
    /// </summary>
    public static List<KeyStroke> Fill(IEnumerable<ushort> heldKeys, Content content)
    {
        var keys = LetGo(heldKeys);
        Press(keys, VkEnd, VkControl);
        Press(keys, VkHome, VkControl, VkShift);
        if (content == Content.Paste)
            Press(keys, VkV, VkControl);
        else
            Press(keys, VkDelete);
        return keys;
    }

    /// <summary>Held keys up, then the finishing key: on its own, once the text is seen to be in the edit.</summary>
    public static List<KeyStroke> Finish(IEnumerable<ushort> heldKeys, FinishKey finish)
    {
        var keys = LetGo(heldKeys);
        switch (finish)
        {
            case FinishKey.ShiftEnter:
                Press(keys, VkReturn, VkShift);
                break;
            case FinishKey.Tab:
                // The caret at the start: Tab after a half-typed name would take Excel's suggestion.
                Press(keys, VkHome, VkControl);
                Press(keys, VkTab);
                break;
            case FinishKey.ShiftTab:
                Press(keys, VkHome, VkControl);
                Press(keys, VkTab, VkShift);
                break;
            case FinishKey.CtrlEnter:
                Press(keys, VkReturn, VkControl);
                break;
            case FinishKey.CtrlShiftEnter:
                Press(keys, VkReturn, VkControl, VkShift);
                break;
            default:
                Press(keys, VkReturn);
                break;
        }

        return keys;
    }

    public static List<KeyStroke> LetGo(IEnumerable<ushort> heldKeys) =>
        heldKeys.Select(k => new KeyStroke(k, true)).ToList();

    /// <summary>
    ///     The modifiers whose last held stroke is an up. Windows knows they are up, but the program
    ///     never saw it: to Excel, F2 would be Ctrl+F2. They are let go once more.
    /// </summary>
    public static List<ushort> UpsHeldBack(IEnumerable<KeyStroke> held) =>
        held.Where(k => IsModifier(k.Vk)).GroupBy(k => k.Vk).Where(g => g.Last().Up).Select(g => g.Key).ToList();

    private static void Press(List<KeyStroke> keys, ushort vk, params ushort[] modifiers)
    {
        foreach (var m in modifiers)
            keys.Add(new KeyStroke(m, false));
        keys.Add(new KeyStroke(vk, false));
        keys.Add(new KeyStroke(vk, true));
        for (var i = modifiers.Length - 1; i >= 0; i--)
            keys.Add(new KeyStroke(modifiers[i], true));
    }

    /// <summary>Shift, Ctrl, Alt or Win, whichever side; 0 for any other key.</summary>
    public static ushort KindOf(ushort vk) => vk switch
    {
        VkShift or VkLShift or VkRShift => VkShift,
        VkControl or VkLControl or VkRControl => VkControl,
        VkMenu or VkLMenu or VkRMenu => VkMenu,
        VkLWin or VkRWin => VkLWin,
        _ => 0
    };

    /// <summary>Which side's key Windows takes a key of ours for.</summary>
    public static ushort Sided(ushort vk) => vk switch { VkShift => VkLShift, VkControl => VkLControl, VkMenu => VkLMenu, _ => vk };

    public static readonly ushort[] ShiftAndCtrl = { VkLShift, VkRShift, VkLControl, VkRControl };

    /// <summary>The modifiers the user holds after typing <paramref name="held" />.</summary>
    public static HashSet<ushort> DownAfter(IEnumerable<ushort> down, IEnumerable<KeyStroke> held)
    {
        var after = new HashSet<ushort>(down);
        foreach (var k in held.Where(k => IsModifier(k.Vk)))
            if (k.Up)
                after.Remove(k.Vk);
            else
                after.Add(k.Vk);
        return after;
    }

    /// <summary>
    ///     What to play back of the held keys. Meanwhile the user goes on typing, so Shift and Ctrl may
    ///     by now be as they are for a later key: they are first put back to <paramref name="down" />,
    ///     the modifiers down when the first held key was typed. From there every change of theirs is
    ///     passed on, also one Windows knows of already: the program never saw it. A key whose press went
    ///     elsewhere (the Enter coming up) is dropped; so is Alt or Win pressed for nothing.
    /// </summary>
    /// <param name="down">The modifiers down when the first held key was typed.</param>
    /// <param name="held">The keys, in order.</param>
    /// <param name="isDown">How Windows has a modifier now.</param>
    /// <param name="released">The modifiers a commit let go while the user held them.</param>
    /// <param name="turned">The locks that aren't as they were for the first held key: turned over once more first.</param>
    public static List<KeyStroke> PlayBack(IReadOnlyCollection<ushort> down, IReadOnlyList<KeyStroke> held, Func<ushort, bool> isDown,
        IReadOnlyCollection<ushort> released, IReadOnlyCollection<ushort>? turned = null)
    {
        turned ??= Array.Empty<ushort>();
        var now = new HashSet<ushort>(down);
        var others = new HashSet<ushort>();
        var keys = new List<KeyStroke>();
        var typed = held.Any(k => !k.Up && !IsModifier(k.Vk));
        foreach (var l in Locks.Where(l => held.Any(k => k.Vk == l && !k.Up) || (typed && turned.Contains(l))))
        {
            if (isDown(l))
                keys.Add(new KeyStroke(l, true)); // pressed while down it would only repeat
            if (!turned.Contains(l))
                continue;
            keys.Add(new KeyStroke(l, false));
            keys.Add(new KeyStroke(l, true));
        }

        foreach (var m in ShiftAndCtrl)
            if (typed ? released.Contains(m) || down.Contains(m) != isDown(m) || held.Any(k => k.Vk == m)
                : released.Contains(m) && down.Contains(m) && !isDown(m))
                keys.Add(new KeyStroke(m, !down.Contains(m)));

        foreach (var k in held)
        {
            if (IsLock(k.Vk))
            {
                // A whole tap at once: left down, the user's next press would only repeat.
                if (!k.Up)
                {
                    keys.Add(k);
                    keys.Add(new KeyStroke(k.Vk, true));
                }

                continue;
            }

            if (!IsModifier(k.Vk))
            {
                if (!k.Up || others.Remove(k.Vk) || isDown(k.Vk))
                    keys.Add(k);
                if (!k.Up)
                    others.Add(k.Vk);
                continue;
            }

            if (!k.Up)
            {
                // Held down it repeats: one press is enough.
                if (now.Add(k.Vk))
                    keys.Add(k);
                continue;
            }

            // Pressed and let go with nothing in between does nothing (Alt alone would open the key
            // tips, Ctrl alone the paste options): only the release is passed on, and of Alt not even that.
            var unused = RemoveUnused(keys, k.Vk);
            now.Remove(k.Vk);
            if (!unused || ShiftAndCtrl.Contains(k.Vk))
                keys.Add(k);
        }

        // Alt or Win let go while another program had the keyboard. (Shift and Ctrl: see GateKeeper.)
        foreach (var m in Switching.Where(m => now.Contains(m) && !isDown(m)))
            if (!RemoveUnused(keys, m))
                keys.Add(new KeyStroke(m, true));
        return keys;
    }

    /// <summary>Takes out the last press of a modifier when no key was typed since.</summary>
    private static bool RemoveUnused(List<KeyStroke> keys, ushort modifier)
    {
        var last = keys.FindLastIndex(k => k.Vk == modifier && !k.Up);
        if (last < 0 || keys.Skip(last + 1).Any(k => k.Vk == modifier || (!k.Up && !IsModifier(k.Vk))))
            return false;
        keys.RemoveAt(last);
        return true;
    }
}
