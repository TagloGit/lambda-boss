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
    private int _fromFirst;

    public int Count => _keys.Count;

    public KeyStroke this[int index] => _keys[index];

    /// <summary>The keyboard changes hands again: every key so far was typed before.</summary>
    public void HandOver() => _fromFirst = _keys.Count;

    public void Add(KeyStroke key, bool onFirstThread)
    {
        if (onFirstThread)
            _keys.Insert(_fromFirst++, key);
        else
            _keys.Add(key);
    }

    /// <summary>A key typed before all of these.</summary>
    public void PutFirst(KeyStroke key)
    {
        _keys.Insert(0, key);
        _fromFirst++;
    }

    public void RemoveFirst(int count)
    {
        _keys.RemoveRange(0, count);
        _fromFirst = Math.Max(0, _fromFirst - count);
    }

    public void RemoveLast()
    {
        _keys.RemoveAt(_keys.Count - 1);
        _fromFirst = Math.Min(_fromFirst, _keys.Count);
    }

    /// <summary>Only what Shift, Ctrl, Alt, Win and the locks did stays.</summary>
    public void RemoveLetters()
    {
        _keys.RemoveAll(k => !CommitKeys.IsModifier(k.Vk) && !CommitKeys.IsLock(k.Vk));
        _fromFirst = _keys.Count;
    }

    public void Clear()
    {
        _keys.Clear();
        _fromFirst = 0;
    }

    public IEnumerator<KeyStroke> GetEnumerator() => _keys.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
