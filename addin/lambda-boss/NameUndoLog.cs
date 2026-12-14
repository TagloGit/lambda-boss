namespace LambdaBoss;

internal enum NameOpKind
{
    /// <summary>A new name (<c>Names.Add</c>, which clears Excel's undo).</summary>
    Define,

    /// <summary>An existing name pointed somewhere else (Ctrl+Shift+N's Replace).</summary>
    Repoint,

    /// <summary>The Name Box guard's rewrite to a spill reference.</summary>
    GuardRewrite,

    /// <summary>A defined name renamed (Ctrl+Shift+R, Ctrl+F3).</summary>
    Rename,

    /// <summary>
    ///     A LET name or LAMBDA parameter renamed in one cell's formula: <see cref="NameOp.FullName" />
    ///     is the cell (<c>Case!H3</c>), the RefersTo fields hold the formula before and after.
    /// </summary>
    LetRename
}

/// <summary>
///     One name change the add-in made. <paramref name="FullName" /> is the name as it is after the
///     change (<c>Name.Name</c>: <c>downs</c> or <c>Case!downs</c>); <paramref name="OldFullName" />
///     is its name before a rename. <paramref name="Book" /> is the Workbook object (the COM side
///     finds the workbook by it, since <paramref name="Workbook" />, its FullName then, changes on
///     Save As).
/// </summary>
internal sealed record NameOp(
    NameOpKind Kind,
    string Workbook,
    string FullName,
    string? OldRefersTo,
    string NewRefersTo,
    string? OldFullName = null,
    object? Book = null);

internal enum NameUndoKind
{
    Delete,
    SetRefersTo,
    Rename,

    /// <summary>Put the cell's old formula back (<see cref="NameUndoStep.RefersTo" />).</summary>
    SetFormula
}

/// <summary>
///     How to reverse a <see cref="NameOp" />: act on <see cref="FullName" /> in <see cref="Workbook" />,
///     but only while it still refers to <see cref="ExpectedRefersTo" /> (nothing has changed it since).
/// </summary>
internal sealed record NameUndoStep(
    NameUndoKind Kind,
    string Workbook,
    string FullName,
    string ExpectedRefersTo,
    string? RefersTo,
    string? NewName,
    string Description,
    object? Book = null);

/// <summary>
///     The add-in's own name undo (spec 0022): the name changes made this session, newest last.
///     Excel can't undo a COM <c>Names.Add</c>; the popup's <c>Names: undo</c> reverses the last
///     change here instead. A name write made from inside the add-in clears Excel's undo (seen in
///     the VM), so this is the way back for every change here.
/// </summary>
internal sealed class NameUndoLog
{
    public const int Capacity = 50;
    private readonly List<NameOp> _ops = new();
    private readonly object _gate = new();

    public int Count
    {
        get
        {
            lock (_gate)
                return _ops.Count;
        }
    }

    public void Record(NameOp op)
    {
        lock (_gate)
        {
            _ops.Add(op);
            if (_ops.Count > Capacity)
                _ops.RemoveAt(0);
        }
    }

    /// <summary>The step that reverses the newest change, or null when there's none.</summary>
    public NameUndoStep? Peek()
    {
        lock (_gate)
            return _ops.Count == 0 ? null : UndoOf(_ops[^1]);
    }

    /// <summary>Drops the newest change (after undoing it, or when it can't be undone).</summary>
    public void Pop()
    {
        lock (_gate)
            if (_ops.Count > 0)
                _ops.RemoveAt(_ops.Count - 1);
    }

    public static NameUndoStep UndoOf(NameOp op) => op.Kind switch
    {
        NameOpKind.Define => new NameUndoStep(NameUndoKind.Delete, op.Workbook, op.FullName, op.NewRefersTo, null, null,
            $"{op.FullName} deleted (was {op.NewRefersTo})", op.Book),
        NameOpKind.Rename => new NameUndoStep(NameUndoKind.Rename, op.Workbook, op.FullName, op.NewRefersTo, null,
            A1.SplitNameKey(op.OldFullName ?? op.FullName).Local,
            $"{op.FullName} renamed back to {op.OldFullName}", op.Book),
        NameOpKind.LetRename => new NameUndoStep(NameUndoKind.SetFormula, op.Workbook, op.FullName, op.NewRefersTo,
            op.OldRefersTo, null, $"{op.FullName}'s formula put back", op.Book),
        _ => new NameUndoStep(NameUndoKind.SetRefersTo, op.Workbook, op.FullName, op.NewRefersTo, op.OldRefersTo, null,
            $"{op.FullName} → {op.OldRefersTo} again", op.Book)
    };

    /// <summary>True when the name is still as the change left it, so undoing it loses nothing.</summary>
    public static bool StillAsLeft(NameUndoStep step, string? currentRefersTo) =>
        NameDefinitionRules.SameRefersTo(currentRefersTo, step.ExpectedRefersTo);
}
