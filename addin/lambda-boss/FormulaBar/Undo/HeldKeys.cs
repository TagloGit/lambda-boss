using System.Collections;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Keys kept while the keyboard goes from one thread to the other, in the order typed. A key the
///     first thread takes was typed before every key the second one takes, even when it comes later
///     (the first was busy).
/// </summary>
internal sealed class HeldKeys : IReadOnlyList<KeyStroke>
{
    private readonly List<KeyStroke> _keys = new();

    /// <summary>For each, whether it was pressed with Alt up.</summary>
    private readonly List<bool> _noAlt = new();
    private int _fromFirst;

    public int Count => _keys.Count;

    public KeyStroke this[int index] => _keys[index];

    /// <summary>The keyboard changes hands again: every key so far was typed before.</summary>
    public void HandOver() => _fromFirst = _keys.Count;

    /// <param name="noAlt">It was pressed with Alt up.</param>
    public void Add(KeyStroke key, bool onFirstThread, bool noAlt = false)
    {
        var at = onFirstThread ? _fromFirst++ : _keys.Count;
        _keys.Insert(at, key);
        _noAlt.Insert(at, noAlt);
    }

    /// <summary>
    ///     Alt's release can go elsewhere (Windows' window for Alt+Tab): a key pressed with Alt up says that it
    ///     was let go before. Else that key would be played back with Alt: Enter as a line break, a letter as a command.
    /// </summary>
    /// <param name="down">The modifiers down before the first of these.</param>
    public void LetAltGo(IEnumerable<ushort> down)
    {
        var alts = new HashSet<ushort>(down.Where(IsAlt));
        for (var i = 0; i < _keys.Count; i++)
        {
            var key = _keys[i];
            if (IsAlt(key.Vk))
            {
                if (key.Up)
                    alts.Remove(key.Vk);
                else
                    alts.Add(key.Vk);
            }
            else if (_noAlt[i])
            {
                foreach (var alt in alts)
                {
                    _keys.Insert(i, new KeyStroke(alt, true));
                    _noAlt.Insert(i, false);
                    if (i < _fromFirst)
                        _fromFirst++;
                    i++;
                }

                alts.Clear();
            }
        }
    }

    private static bool IsAlt(ushort vk) => CommitKeys.KindOf(vk) == CommitKeys.VkMenu;

    /// <summary>A key typed before all of these.</summary>
    public void PutFirst(KeyStroke key)
    {
        _keys.Insert(0, key);
        _noAlt.Insert(0, false);
        _fromFirst++;
    }

    public void RemoveFirst(int count)
    {
        _keys.RemoveRange(0, count);
        _noAlt.RemoveRange(0, count);
        _fromFirst = Math.Max(0, _fromFirst - count);
    }

    public void RemoveLast()
    {
        _keys.RemoveAt(_keys.Count - 1);
        _noAlt.RemoveAt(_keys.Count);
        _fromFirst = Math.Min(_fromFirst, _keys.Count);
    }

    /// <summary>Only what Shift, Ctrl, Alt, Win and the locks did stays.</summary>
    public void RemoveLetters()
    {
        for (var i = _keys.Count - 1; i >= 0; i--)
            if (!CommitKeys.IsModifier(_keys[i].Vk) && !CommitKeys.IsLock(_keys[i].Vk))
            {
                _keys.RemoveAt(i);
                _noAlt.RemoveAt(i);
            }

        _fromFirst = _keys.Count;
    }

    public void Clear()
    {
        _keys.Clear();
        _noAlt.Clear();
        _fromFirst = 0;
    }

    public IEnumerator<KeyStroke> GetEnumerator() => _keys.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
