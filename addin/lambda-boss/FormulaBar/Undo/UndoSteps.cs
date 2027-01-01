namespace LambdaBoss.FormulaBar.Undo;

/// <summary>Steps done and steps undone, newest first. A new step forgets the undone ones. Pure.</summary>
internal sealed class UndoSteps<T> where T : class
{
    /// <summary>As many as Excel keeps.</summary>
    public const int Max = 100;

    private readonly List<T> _done = new();
    private readonly List<T> _undone = new();

    public T? NextUndo => _done.Count > 0 ? _done[_done.Count - 1] : null;

    public T? NextRedo => _undone.Count > 0 ? _undone[_undone.Count - 1] : null;

    public void Add(T step)
    {
        _undone.Clear();
        _done.Add(step);
        if (_done.Count > Max)
            _done.RemoveAt(0);
    }

    public void MarkUndone() => Move(_done, _undone);

    public void MarkRedone() => Move(_undone, _done);

    public void Clear()
    {
        _done.Clear();
        _undone.Clear();
    }

    private static void Move(List<T> from, List<T> to)
    {
        if (from.Count == 0)
            return;
        to.Add(from[from.Count - 1]);
        from.RemoveAt(from.Count - 1);
    }
}
