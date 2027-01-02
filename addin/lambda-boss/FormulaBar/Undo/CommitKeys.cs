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
    CtrlShiftEnter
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
    ///     In Excel's edit: held keys up, select all the text, paste, the finishing key. Ctrl+End then
    ///     Ctrl+Shift+Home selects; Ctrl+A would open the Function Arguments dialog.
    /// </summary>
    public static List<KeyStroke> Fill(IEnumerable<ushort> heldKeys, Content content, FinishKey finish)
    {
        var keys = LetGo(heldKeys);
        if (content != Content.Unchanged)
        {
            Press(keys, VkEnd, VkControl);
            Press(keys, VkHome, VkControl, VkShift);
            if (content == Content.Paste)
                Press(keys, VkV, VkControl);
            else
                Press(keys, VkDelete);
        }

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

    private static List<KeyStroke> LetGo(IEnumerable<ushort> heldKeys) =>
        heldKeys.Select(k => new KeyStroke(k, true)).ToList();

    /// <summary>
    ///     The modifiers to let go when held keys are given up: those we pressed (playing keys back)
    ///     that the user has let go since. Without this they would stay down.
    /// </summary>
    public static List<ushort> StillDownByUs(IEnumerable<ushort> pressedByUs, IReadOnlyList<KeyStroke> heldFromUser) =>
        pressedByUs.Where(m => heldFromUser.Any(k => k.Vk == m) && heldFromUser.Last(k => k.Vk == m).Up).ToList();

    /// <summary>
    ///     The modifiers whose last held stroke is an up. Windows knows they are up, but the program
    ///     never saw it: to Excel, F2 would be Ctrl+F2. They are let go once more.
    /// </summary>
    public static List<ushort> UpsHeldBack(IEnumerable<KeyStroke> held) =>
        held.Where(k => IsModifier(k.Vk)).GroupBy(k => k.Vk).Where(g => g.Last().Up).Select(g => g.Key).ToList();

    /// <summary>
    ///     The modifiers these keys would leave down though the user has let them go: that happened
    ///     while another program had the keyboard.
    /// </summary>
    public static List<ushort> LeftDown(IReadOnlyList<KeyStroke> keys, IEnumerable<ushort> released, Func<ushort, bool> isDown) =>
        keys.Where(k => IsModifier(k.Vk)).GroupBy(k => k.Vk)
            .Where(g => !g.Last().Up && !released.Contains(g.Key) && !isDown(g.Key))
            .Select(g => g.Key).ToList();

    private static void Press(List<KeyStroke> keys, ushort vk, params ushort[] modifiers)
    {
        foreach (var m in modifiers)
            keys.Add(new KeyStroke(m, false));
        keys.Add(new KeyStroke(vk, false));
        keys.Add(new KeyStroke(vk, true));
        for (var i = modifiers.Length - 1; i >= 0; i--)
            keys.Add(new KeyStroke(modifiers[i], true));
    }

    private static readonly ushort[] ShiftAndCtrl = { VkLShift, VkRShift, VkLControl, VkRControl };

    /// <summary>
    ///     What to play back of the held keys. Meanwhile the user goes on typing, so Shift and Ctrl may
    ///     by now be as they are for a later key: they are first put back to <paramref name="down" />,
    ///     the modifiers down when the first held key was typed, and left as the last one leaves them
    ///     (which <paramref name="down" /> is on return). <paramref name="isDown" /> is how Windows has them
    ///     now; <paramref name="released" /> are those a commit let go while the user held them. A key whose
    ///     press went elsewhere (the Enter coming up) is dropped; so is a modifier that did nothing.
    /// </summary>
    public static List<KeyStroke> PlayBack(ISet<ushort> down, IReadOnlyList<KeyStroke> held, Func<ushort, bool> isDown,
        IReadOnlyCollection<ushort> released)
    {
        var start = new HashSet<ushort>(down);
        var others = new HashSet<ushort>();
        var keys = new List<KeyStroke>();
        foreach (var k in held)
        {
            if (!IsModifier(k.Vk))
            {
                if (!k.Up || others.Remove(k.Vk))
                    keys.Add(k);
                if (!k.Up)
                    others.Add(k.Vk);
                continue;
            }

            if (!k.Up)
            {
                // Held down it repeats: one press is enough.
                if (down.Add(k.Vk))
                    keys.Add(k);
                continue;
            }

            var wasDown = down.Remove(k.Vk);
            var last = keys.FindLastIndex(x => x.Vk == k.Vk && !x.Up);
            // Pressed and let go with nothing in between does nothing (Alt alone would open the key tips).
            if (wasDown && last >= 0 && !keys.Skip(last + 1).Any(x => !x.Up && !IsModifier(x.Vk)))
                keys.RemoveAt(last);
            else if (wasDown || !ShiftAndCtrl.Contains(k.Vk))
                keys.Add(k);
        }

        if (!keys.Any(k => !k.Up && !IsModifier(k.Vk)))
        {
            // Nothing typed: only see that Shift and Ctrl are as the user has them.
            keys.RemoveAll(k => ShiftAndCtrl.Contains(k.Vk));
            foreach (var m in ShiftAndCtrl.Where(m => (released.Contains(m) || held.Any(k => k.Vk == m)) && down.Contains(m) != isDown(m)))
                keys.Add(new KeyStroke(m, !down.Contains(m)));
            return keys;
        }

        keys.InsertRange(0, ShiftAndCtrl.Where(m => start.Contains(m) != isDown(m) || released.Contains(m) || held.Any(k => k.Vk == m))
            .Select(m => new KeyStroke(m, !start.Contains(m))));
        return keys;
    }
}
