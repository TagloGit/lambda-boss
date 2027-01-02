namespace LambdaBoss;

/// <summary>A LAMBDA's input as Edit Lambda found it.</summary>
/// <param name="Default">What an optional input falls back to; null when callers must give it.</param>
internal sealed record EditedInput(string Name, string? Default);

/// <summary>The LAMBDA a cell's LET came from: what LET to LAMBDA offers when it is saved back.</summary>
internal sealed record EditedLambda(string Name, IReadOnlyList<EditedInput> Inputs);

/// <summary>
///     Edit Lambda writes a LAMBDA out as a LET, and the LET doesn't show which values were inputs.
///     Saved back with one more ticked, every other call breaks (#584). So the last edit in each cell
///     is kept, for as long as Excel runs, and LET to LAMBDA starts from it.
/// </summary>
internal static class LambdaEdits
{
    private static readonly Dictionary<string, EditedLambda> ByCell = new(StringComparer.OrdinalIgnoreCase);

    public static void Remember(string cell, EditedLambda edited) => ByCell[cell] = edited;

    /// <summary>
    ///     What was edited in that cell, while the name still is a LAMBDA and the LET still has one of
    ///     its inputs; null for a LET that has nothing to do with it.
    /// </summary>
    public static EditedLambda? For(string cell, ParsedLet let, Func<string, string?> refersTo) =>
        ByCell.TryGetValue(cell, out var edited)
        && LambdaSignatureParser.IsLambdaFormula(refersTo(edited.Name))
        && edited.Inputs.Any(i => let.Bindings.Any(b => FormulaScopes.NameEquals(b.Name, i.Name)))
            ? edited
            : null;

    public static EditedLambda Of(string name, LambdaSignature signature) => new(name, signature.Parameters
        .Select(p => new EditedInput(p, signature.Optional.Contains(p, StringComparer.OrdinalIgnoreCase)
            ? Commands.EditLambdaCommand.ExtractIsOmittedDefault(new[] { signature.Body }, p) ?? ""
            : null)).ToList());

    /// <summary>
    ///     The LET with every input of the LAMBDA as one again: a cell may have given it as a
    ///     calculation, as in <c>F(A1, B1+2)</c>, and a calculation is otherwise a step.
    /// </summary>
    public static ParsedLet WithInputs(ParsedLet let, EditedLambda edited) => let with
    {
        Bindings = let.Bindings.Select(b =>
            edited.Inputs.Any(i => FormulaScopes.NameEquals(i.Name, b.Name)) ? b with { IsCalculation = false } : b).ToList()
    };

    /// <summary>
    ///     What saving over a LAMBDA does to the cells that call it, or null if they all still work:
    ///     a call gives its inputs by place, so their number and order count, not their names.
    /// </summary>
    public static string? BreaksCalls(LambdaSignature old, IReadOnlyList<(string Name, bool Optional)> now)
    {
        int oldLeast = old.Parameters.Count - old.Optional.Count, oldMost = old.Parameters.Count;
        int least = now.Count(n => !n.Optional), most = now.Count;
        if (least > oldLeast || most < oldMost)
            return $"It takes {Range(oldLeast, oldMost)} now and would take {Range(least, most)}, so cells that call it may stop working.";
        var names = now.Select(n => n.Name).Take(oldMost).ToList();
        return !names.SequenceEqual(old.Parameters, StringComparer.OrdinalIgnoreCase)
               && old.Parameters.All(p => now.Any(n => FormulaScopes.NameEquals(n.Name, p)))
            ? "Its inputs would be in another order, so cells that call it would mix them up."
            : null;
    }

    private static string Range(int least, int most) =>
        (least == most ? $"{most}" : $"{least} to {most}") + (most == 1 ? " input" : " inputs");
}
