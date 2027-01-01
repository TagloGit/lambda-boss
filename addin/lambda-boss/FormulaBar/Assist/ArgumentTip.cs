namespace LambdaBoss.FormulaBar.Assist;

/// <summary>
///     A piece of the argument tip. <see cref="Current" />: the argument at the caret, in bold.
///     <see cref="Argument" />: its index in the call, to select it with a click; -1 when it isn't one
///     that's written.
/// </summary>
internal sealed record TipPart(string Text, bool Current = false, int Argument = -1);

/// <summary>
///     The argument tip: the call at the caret with its arguments, as Excel's ScreenTip shows them, and
///     for a LAMBDA with documentation a line about the current argument. Pure.
/// </summary>
internal sealed record ArgumentTip(ScannedCall Call, IReadOnlyList<TipPart> Parts, string Note)
{
    /// <summary>Everything shown: two tips with the same key look the same.</summary>
    public string Key => string.Concat(Parts.Select(p => p.Current ? $"<{p.Text}>" : p.Text)) + "\n" + Note;

    /// <summary>The tip for the innermost call around <paramref name="caret" />, or null when its arguments aren't known.</summary>
    public static ArgumentTip? At(FormulaScan scan, int caret, AssistCatalog catalog)
    {
        if (!scan.Text.TrimStart().StartsWith("=", StringComparison.Ordinal) || scan.InnermostAt(caret) is not { } call)
            return null;
        var index = call.ArgumentIndexAt(caret);
        switch (call.BareName.ToUpperInvariant())
        {
            case "LET":
                return new ArgumentTip(call, Build(call, LetParts(scan, call, index)), "");
            case "LAMBDA":
                return new ArgumentTip(call, Build(call, LambdaParts(scan, call, index)), "");
        }

        if (scan.SignatureOf(call, catalog) is not { } sig || (sig.Parameters.Count == 0 && sig.MaxArguments != 0))
            return null;
        var note = "";
        if (sig.Source is SignatureSource.LibraryLambda or SignatureSource.WorkbookLambda)
        {
            var parameter = sig.ParameterAt(index)?.Name;
            var doc = catalog.DocOf(sig.Name);
            var about = doc?.Parameters.FirstOrDefault(p => string.Equals(p.Name, parameter, StringComparison.OrdinalIgnoreCase))?.Description;
            note = string.IsNullOrEmpty(about) ? catalog.Summary(sig.Name) : $"{parameter}: {about}";
        }

        return new ArgumentTip(call, Build(call, SignatureParts(call, sig, index)), note);
    }

    private static List<TipPart> Build(ScannedCall call, List<TipPart> arguments)
    {
        var parts = new List<TipPart> { new(call.BareName.ToUpperInvariant() == call.BareName ? call.BareName + "(" : call.Name + "(") };
        for (var i = 0; i < arguments.Count; i++)
        {
            if (i > 0)
                parts.Add(new TipPart(", "));
            parts.Add(arguments[i]);
        }

        parts.Add(new TipPart(")"));
        return parts;
    }

    /// <summary>The listed arguments; past them, a repeating function shows the group the caret is in (<c>…, [number7], …</c>).</summary>
    private static List<TipPart> SignatureParts(ScannedCall call, CallSignature sig, int index)
    {
        var parts = new List<TipPart>();

        void Add(int i)
        {
            if (sig.ParameterAt(i) is { } p)
                parts.Add(new TipPart(i < sig.MinArguments ? p.Name : p.Display, i == index, i < call.Arguments.Count ? i : -1));
        }

        for (var i = 0; i < sig.Parameters.Count; i++)
            Add(i);
        if (sig.RepeatingTail > 0 && sig.Parameters.Count >= sig.RepeatingTail)
        {
            if (index >= sig.Parameters.Count)
            {
                var first = index - (index - sig.Parameters.Count) % sig.RepeatingTail;
                if (first > sig.Parameters.Count)
                    parts.Add(new TipPart("…"));
                for (var i = first; i < first + sig.RepeatingTail; i++)
                    Add(i);
            }

            parts.Add(new TipPart("…"));
        }

        return parts;
    }

    /// <summary>LET: the name being given a value by its own name, or that the next argument is a name or the result.</summary>
    private static List<TipPart> LetParts(FormulaScan scan, ScannedCall let, int index)
    {
        var parts = new List<TipPart>();
        var pair = index / 2 * 2;
        var closedResult = index % 2 == 0 && index >= 2 && index == let.Arguments.Count - 1 && let.IsClosed;
        if (pair > 0)
            parts.Add(new TipPart("…"));
        if (index % 2 == 1)
        {
            var name = let.ArgumentText(scan.Text, pair);
            parts.Add(new TipPart(name.Length > 0 ? name : "name", false, pair));
            parts.Add(new TipPart(name.Length > 0 ? $"value of {name}" : "value", true, index));
            parts.Add(new TipPart(pair == 0 && let.Arguments.Count <= 2 ? "next name or result" : "…"));
        }
        else if (index == 0)
        {
            parts.Add(new TipPart("name", true, 0));
            parts.Add(new TipPart("value", false, let.Arguments.Count > 1 ? 1 : -1));
            parts.Add(new TipPart("…"));
            parts.Add(new TipPart("result"));
        }
        else if (index < let.Arguments.Count - 1)
        {
            parts.Add(new TipPart("name", true, index));
            parts.Add(new TipPart("value", false, index + 1));
            parts.Add(new TipPart("…"));
        }
        else
        {
            parts.Add(new TipPart(closedResult ? "result" : "next name, or the result", true, index));
        }

        return parts;
    }

    /// <summary>LAMBDA: its parameters as written, those still to come by what they'll hold (REDUCE: accumulator, value), then the calculation.</summary>
    private static List<TipPart> LambdaParts(FormulaScan scan, ScannedCall lambda, int index)
    {
        var roles = LambdaRoles.For(scan, lambda);
        var count = lambda.Arguments.Count;
        var parameters = roles is null ? count - 1 : Math.Max(roles.Count, count - 1);
        var parts = new List<TipPart>();
        for (var i = 0; i < parameters; i++)
        {
            var written = i < count - 1 ? lambda.ArgumentText(scan.Text, i) : "";
            var role = roles is not null && i < roles.Count ? roles[i] : "parameter";
            var text = written.Length == 0 ? role : roles is null || i >= roles.Count ? written : $"{written} ({role})";
            parts.Add(new TipPart(text, i == index, i < count ? i : -1));
        }

        if (roles is null && count == 1)
            parts.Add(new TipPart("parameter", true, 0));
        var last = roles is null && !lambda.IsClosed && count > 1 ? "next parameter, or the calculation" : "calculation";
        parts.Add(new TipPart(last, index >= parameters && !(roles is null && count == 1), index >= parameters && count > 1 ? index : -1));
        return parts;
    }
}
