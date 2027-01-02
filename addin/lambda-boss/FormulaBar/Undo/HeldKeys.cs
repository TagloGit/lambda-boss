using System.Collections;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Keys kept while the keyboard goes from one thread to the other, in the order typed. Of two whose
///     times don't tell, the one the first thread takes was typed first, even when it comes later (the
///     first was busy).
/// </summary>
internal sealed class HeldKeys : IReadOnlyList<KeyStroke>
{
    private readonly List<KeyStroke> _keys = new();

    /// <summary>For each, when the user made it and whether it may have overtaken a click made at the same time; null: it has its place, whatever came when.</summary>
    private readonly List<(int At, bool MayOvertake)?> _made = new();
    private int _fromFirst;

    public int Count => _keys.Count;

    public KeyStroke this[int index] => _keys[index];

    /// <summary>The keyboard changes hands again: every key so far was typed before.</summary>
    public void HandOver() => _fromFirst = _keys.Count;

    /// <summary>
    ///     In its place by the time it was made: the keyboard can have gone back and forth (the user went to another
    ///     workbook while the overlay was opening). Only on the same tick does the thread decide.
    /// </summary>
    /// <param name="made">See <see cref="AddClick" />. Null: not known, so the thread decides.</param>
    public void Add(KeyStroke key, bool onFirstThread, (int At, bool MayOvertake)? made = null)
    {
        var at = onFirstThread ? _fromFirst : _keys.Count;
        if (made is { } its)
        {
            while (at > 0 && _made[at - 1] is { } before && before.At - its.At > 0)
                at--;
            while (at < _keys.Count && _made[at] is { } after && after.At - its.At < 0)
                at++;
        }

        _keys.Insert(at, key);
        _made.Insert(at, made);
        // What the first thread takes next was made after this one.
        _fromFirst = onFirstThread ? Math.Max(_fromFirst, at) + 1 : at < _fromFirst ? _fromFirst + 1 : _fromFirst;
    }

    /// <summary>
    ///     A click Excel's thread took, in its place by the time it was made. Right after Enter the keyboard is
    ///     still the overlay's, whose thread takes the keys typed after the click while that waits for Excel's.
    ///     Windows' times are some 15 ms apart: at the same one, only such a key counts as later.
    /// </summary>
    /// <param name="madeAt">Null: not known, so after every key so far.</param>
    public void AddClick(int? madeAt)
    {
        var at = _keys.Count;
        while (madeAt is { } click && at > 0 && _made[at - 1] is { } key && (key.At - click > 0 || (key.At == click && key.MayOvertake)))
            at--;
        _keys.Insert(at, CommitKeys.Click);
        _made.Insert(at, madeAt is { } its ? (its, false) : null);
        _fromFirst = _keys.Count;
    }

    /// <summary>A key typed before all of these.</summary>
    public void PutFirst(KeyStroke key)
    {
        _keys.Insert(0, key);
        _made.Insert(0, null);
        _fromFirst++;
    }

    public void RemoveFirst(int count)
    {
        _keys.RemoveRange(0, count);
        _made.RemoveRange(0, count);
        _fromFirst = Math.Max(0, _fromFirst - count);
    }

    public void RemoveLast()
    {
        _keys.RemoveAt(_keys.Count - 1);
        _made.RemoveAt(_keys.Count);
        _fromFirst = Math.Min(_fromFirst, _keys.Count);
    }

    /// <summary>Only what Shift, Ctrl, Alt, Win and the locks did stays.</summary>
    public void RemoveLetters()
    {
        for (var i = _keys.Count - 1; i >= 0; i--)
            if (!CommitKeys.IsModifier(_keys[i].Vk) && !CommitKeys.IsLock(_keys[i].Vk))
            {
                _keys.RemoveAt(i);
                _made.RemoveAt(i);
            }

        _fromFirst = _keys.Count;
    }

    public void Clear()
    {
        _keys.Clear();
        _made.Clear();
        _fromFirst = 0;
    }

    public IEnumerator<KeyStroke> GetEnumerator() => _keys.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
