using LambdaBoss.Commands;

namespace LambdaBoss;

/// <summary>A LAMBDA's input as Edit Lambda found it.</summary>
/// <param name="Default">What an optional input falls back to; null when callers must give it.</param>
/// <param name="Written">The value the LET was given for it when the edited cell left it out; else null.</param>
internal sealed record EditedInput(string Name, string? Default, string? Written = null)
{
    /// <summary>Its name in the LET, where the dialog gave it another in the LAMBDA.</summary>
    public string InLet { get; init; } = Name;

    /// <summary>The cell it stands for, when it was made from one that a step reads; it has no name in the LET.</summary>
    public string? Cell { get; init; }

    /// <summary>The default now: as edited in the LET, if the LET holds it, or else the LAMBDA's own.</summary>
    public string? DefaultNow(string inLet) => Default != null && Written != null && inLet.Trim() != Written.Trim() ? inLet : Default;
}

/// <summary>The LAMBDA a cell's LET came from: what LET to LAMBDA offers when it is saved back.</summary>
/// <param name="Steps">The LET's other names, as Edit Lambda wrote it.</param>
internal sealed record EditedLambda(string Name, IReadOnlyList<EditedInput> Inputs, IReadOnlyList<string> Steps, string Body);

/// <summary>An input as the dialog has it: the LET name it comes from, its name in the LAMBDA, and whether calls may leave it out.</summary>
internal sealed record NewInput(string LetName, string Name, bool Optional);

/// <summary>
///     Edit Lambda writes a LAMBDA out as a LET, and the LET doesn't show which values were inputs.
///     Saved back with one more ticked, every other call breaks (#584). So the last LAMBDA edited in
///     each cell or saved from it is kept, for as long as Excel runs, and LET to LAMBDA starts from it.
/// </summary>
internal static class LambdaEdits
{
    private static readonly Dictionary<string, EditedLambda> ByCell = new(StringComparer.OrdinalIgnoreCase);

    public static void Remember(string cell, EditedLambda edited) => ByCell[cell] = edited;

    /// <summary>
    ///     What was edited in that cell, while the name still is a LAMBDA and the LET still looks like
    ///     it; null for another LET typed there since, which may well share a name such as <c>x</c>.
    /// </summary>
    public static EditedLambda? For(string cell, ParsedLet let, Func<string, string?> refersTo)
    {
        bool Has(string name) => let.Bindings.Any(b => FormulaScopes.NameEquals(b.Name, name));
        if (!ByCell.TryGetValue(cell, out var edited) || edited.Inputs.Count == 0
            || refersTo(edited.Name) is not { } now || !LambdaSignatureParser.IsLambdaFormula(now) || !edited.Inputs.All(i => RhsOf(let, i) != null))
            return null;
        var kept = edited.Steps.Count(Has);
        return Squash(let.Body) == Squash(edited.Body)
               || (kept == edited.Steps.Count && let.Bindings.Count == edited.Inputs.Count(i => i.Cell == null) + kept)
               || (kept > 0 && kept * 2 >= edited.Steps.Count)
            ? Today(edited, now, let)
            : null;
    }

    // Its inputs as the LAMBDA has them today: it may have been saved since, from here or another cell.
    private static EditedLambda? Today(EditedLambda edited, string definition, ParsedLet let)
    {
        LambdaSignature signature;
        try
        {
            signature = LambdaSignatureParser.Parse(definition);
        }
        catch (FormatException)
        {
            return null;
        }

        var inputs = new List<EditedInput>();
        foreach (var p in signature.Parameters)
        {
            var was = edited.Inputs.FirstOrDefault(i => FormulaScopes.NameEquals(i.Name, p)) ?? new EditedInput(p, null);
            var input = was with { Name = p, Default = DefaultOf(signature, p) };
            if (RhsOf(let, input) is not { } inLet)
                return null;
            // A default edited in the LET can name a step there, but not in the LAMBDA.
            inputs.Add(input.DefaultNow(inLet) is { } value && NamesWhatComesLater(value, p, signature.Parameters, let)
                ? input with { Default = null }
                : input);
        }

        return inputs.Count > 0 ? edited with { Inputs = inputs } : null;
    }

    /// <summary>
    ///     The LAMBDA was just saved from that cell's LET, so it is what the cell holds now. A default
    ///     edited in the LET is in the LAMBDA by then, and one changed there later isn't undone by it.
    /// </summary>
    /// <param name="let">The LET as the cell holds it.</param>
    /// <param name="saved">What the dialog made of it.</param>
    public static void Saved(string cell, string name, ParsedLet let, LambdaGenerationRequest saved, EditedLambda? before)
    {
        var inputs = saved.Inputs.Where(c => c.Keep).Select(c =>
            {
                var inLet = RhsOf(let, c.OriginalBindingName);
                var was = before?.Inputs.FirstOrDefault(i => i.Cell == null && FormulaScopes.NameEquals(i.InLet, c.OriginalBindingName));
                // The LET's value is the default only if it was saved as such. One typed in the dialog, or a
                // value that a call had given, stands for itself: then the LET's is only what this cell tries.
                var own = c.IsOptional && inLet != null && was is not { Default: not null, Written: null }
                          && (string.IsNullOrWhiteSpace(c.DefaultExpression) || Squash(c.DefaultExpression!.Replace("$", "")) == Squash(inLet.Replace("$", "")));
                return new EditedInput(c.ParamName, null, own ? inLet : null)
                {
                    InLet = c.OriginalBindingName,
                    Cell = inLet == null ? RhsOf(saved.ParsedLet, c.OriginalBindingName) : null
                };
            }).ToList();
        Remember(cell, new EditedLambda(name, inputs, StepsOf(let, inputs), let.Body));
    }

    private static string? RhsOf(ParsedLet let, EditedInput input) => input.Cell == null
        ? RhsOf(let, input.InLet)
        : LetCells.In(let).Any(c => string.Equals(c.Cell, input.Cell, StringComparison.OrdinalIgnoreCase)) ? input.Cell : null;

    private static string? RhsOf(ParsedLet? let, string name) =>
        let?.Bindings.FirstOrDefault(b => FormulaScopes.NameEquals(b.Name, name))?.RhsText;

    private static IReadOnlyList<string> StepsOf(ParsedLet let, IReadOnlyList<EditedInput> inputs) =>
        let.Bindings.Select(b => b.Name).Where(n => !inputs.Any(i => i.Cell == null && FormulaScopes.NameEquals(i.InLet, n))).ToList();

    /// <param name="given">How many arguments the edited cell gave.</param>
    /// <param name="let">The LET written in its place.</param>
    public static EditedLambda Of(string name, LambdaSignature signature, int given, string let)
    {
        var parsed = LetParser.IsLetFormula(let) ? LetParser.Parse(let) : null;
        var inputs = signature.Parameters
            .Select((p, i) => new EditedInput(p, DefaultOf(signature, p),
                i >= given ? RhsOf(parsed, p) : null))
            .ToList();
        return new EditedLambda(name, inputs, parsed == null ? Array.Empty<string>() : StepsOf(parsed, inputs), parsed?.Body ?? "");
    }

    /// <summary>
    ///     An optional input's default, when LET to LAMBDA would write the input back just as it is:
    ///     <c>p, IF(ISOMITTED(p), default, p)</c>, nothing else asking whether it was left out, and no
    ///     step or later input in the default, as it is worked out before those. Null otherwise: it can't be kept
    ///     optional, and the dialog then says that calls may break.
    /// </summary>
    private static string? DefaultOf(LambdaSignature signature, string input)
    {
        var body = signature.Body.Trim();
        if (!signature.Optional.Contains(input, StringComparer.OrdinalIgnoreCase))
            return null;
        if (!LetParser.IsLetFormula("=" + body))
            return null;
        ParsedLet let;
        try
        {
            let = LetParser.Parse("=" + body);
        }
        catch (FormatException)
        {
            return null;
        }

        if (let.Trailing.Length > 0
            || let.Bindings.FirstOrDefault(b => FormulaScopes.NameEquals(b.Name, input)) is not { } own
            || !EditLambdaCommand.IsIsOmittedWrapperFor(own.RhsText, input)
            || EditLambdaCommand.ExtractIsOmittedDefault(new[] { own.RhsText }, input) is not { } value)
            return null;
        var asks = NameMarks.Words(body).Count(w => FormulaScopes.NameEquals(w, "ISOMITTED"));
        var wrappers = let.Bindings.Count(b => signature.Optional.Any(p =>
            FormulaScopes.NameEquals(p, b.Name) && EditLambdaCommand.IsIsOmittedWrapperFor(b.RhsText, p)));
        return asks == wrappers && !NamesWhatComesLater(value, input, signature.Parameters, let) ? value : null;
    }

    // The defaults are worked out first, in the order of the inputs: a step, that input and later ones aren't there yet.
    private static bool NamesWhatComesLater(string value, string input, IReadOnlyList<string> inputs, ParsedLet let)
    {
        var earlier = inputs.TakeWhile(p => !FormulaScopes.NameEquals(p, input)).ToList();
        return NameMarks.Words(value).Any(w =>
            !earlier.Any(p => FormulaScopes.NameEquals(p, w))
            && (inputs.Any(p => FormulaScopes.NameEquals(p, w)) || let.Bindings.Any(b => FormulaScopes.NameEquals(b.Name, w))));
    }

    /// <summary>
    ///     The LET with every input of the LAMBDA as one again: a cell may have given it as a
    ///     calculation, as in <c>F(A1, B1+2)</c>, and a calculation is otherwise a step.
    /// </summary>
    public static ParsedLet WithInputs(ParsedLet let, EditedLambda edited) => let with
    {
        Bindings = let.Bindings.Select(b =>
            edited.Inputs.Any(i => i.Cell == null && FormulaScopes.NameEquals(i.InLet, b.Name)) ? b with { IsCalculation = false } : b).ToList()
    };

    /// <summary>
    ///     What saving over a LAMBDA does to the cells that call it, or null if each call still gives
    ///     every input what it gave before. A call gives its inputs by place.
    /// </summary>
    public static string? BreaksCalls(LambdaSignature old, IReadOnlyList<NewInput> now)
    {
        int oldLeast = old.Parameters.Count - old.Optional.Count, oldMost = old.Parameters.Count;
        int least = now.Count(n => !n.Optional), most = now.Count;
        if (least > oldLeast || most < oldMost)
            return $"It takes {Range(oldLeast, oldMost)} now and would take {Range(least, most)}, so cells that call it may stop working.";
        for (var i = 0; i < oldMost; i++)
        {
            var was = old.Parameters[i];
            if (!FormulaScopes.NameEquals(now[i].LetName, was) && !FormulaScopes.NameEquals(now[i].Name, was))
                return $"Its input {i + 1} is {was} now and would be {now[i].Name}, so cells that call it may go wrong.";
            if (!now[i].Optional && old.Optional.Contains(was, StringComparer.OrdinalIgnoreCase))
                return $"{was} can be left out now and couldn't be, so cells that leave it out would stop working.";
        }

        return now.Skip(oldMost).Any(n => !n.Optional)
            ? "It would need an input that the cells that call it don't give."
            : null;
    }

    private static string Squash(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    private static string Range(int least, int most) =>
        (least == most ? $"{most}" : $"{least} to {most}") + (most == 1 ? " input" : " inputs");
}
