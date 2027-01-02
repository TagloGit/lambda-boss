namespace LambdaBoss.FormulaBar.Assist;

/// <summary>What can be completed at the caret.</summary>
internal enum SpotKind
{
    /// <summary>A function or any name.</summary>
    Name,

    /// <summary>A value of an argument with a fixed list (a number, or nothing typed yet).</summary>
    Value,

    /// <summary>Inside a table's square brackets: its columns, @, #Headers…</summary>
    TablePart,

    /// <summary>A quoted sheet name being typed.</summary>
    Sheet
}

/// <summary>
///     The place being completed: what's typed from <see cref="Start" /> to the caret.
/// </summary>
internal sealed record CompletionSpot(SpotKind Kind, int Start, string Typed)
{
    /// <summary>The caret: a sheet's opening quote is replaced too, but isn't part of what's typed.</summary>
    public int End => Start + Typed.Length + (Kind == SpotKind.Sheet ? 1 : 0);

    /// <summary>
    ///     This may be a new LET name or LAMBDA parameter rather than a use of a name (the last argument
    ///     of an unfinished LET is either): the list holds back.
    /// </summary>
    public bool MaybeNewName { get; init; }

    /// <summary>The caret is inside a word, not at its end.</summary>
    public bool InsideWord { get; init; }

    /// <summary>
    ///     Where the word ends after the caret; accepting replaces up to there. It stops at a dot
    ///     (<c>A1:A9.UNI|.SORT</c>: the next link stays) unless the whole dotted word is a name's.
    /// </summary>
    public int WordEnd { get; init; }

    /// <summary>A finished cell reference (A1, AB12): only the formula's own names may follow it.</summary>
    public bool LooksLikeCell { get; init; }

    /// <summary>The fixed values of the argument being typed, if it has them.</summary>
    public IReadOnlyList<ArgumentValue>? Values { get; init; }

    /// <summary>The argument takes a function by name (GROUPBY's function, BYROW's lambda): no bracket after one.</summary>
    public bool TakesFunction { get; init; }

    /// <summary>The table whose brackets these are; empty for the table the edited cell is in.</summary>
    public string Table { get; init; } = "";

    /// <summary>Square brackets open at the caret (1 in <c>T[</c>, 2 in <c>T[[</c>).</summary>
    public int Depth { get; init; }

    /// <summary>Straight after <c>@</c> (this row's column).</summary>
    public bool AfterAt { get; init; }

    /// <summary>Something comes before it in the same brackets (<c>T[[#Headers],</c>): a column needs its own brackets.</summary>
    public bool AfterPart { get; init; }
}

/// <summary>Works out what the caret is completing, or that nothing is. Pure.</summary>
internal static class CompletionSpots
{
    // EXPON.DIST and POISSON have a lambda too, but it's a number.
    private static readonly HashSet<string> TakeFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "GROUPBY", "PIVOTBY", "BYROW", "BYCOL", "MAKEARRAY", "REDUCE", "SCAN"
    };

    private const int LastColumn = 16384;
    private const int LastRow = 1048576;

    /// <param name="scan">The formula's scan.</param>
    /// <param name="caret">The caret's offset.</param>
    /// <param name="catalog">Signatures, for the argument's fixed values.</param>
    /// <param name="isKnownPrefix">Whether some name starts with a dotted run (<c>CEILING.M</c>), so it isn't a chain.</param>
    /// <param name="chaining">Dot chaining is on: <c>A1:A9.FI</c> completes after its dot.</param>
    public static CompletionSpot? At(FormulaScan scan, int caret, AssistCatalog catalog, Func<string, bool> isKnownPrefix,
        bool chaining)
    {
        var text = scan.Text;
        if (caret < 1 || caret > text.Length || text.TrimStart().Length == 0 || text.TrimStart()[0] != '=')
            return null;
        if (scan.LiteralAt(caret) is { } literal)
            return InLiteral(scan, literal.Start, literal.Open, caret);

        var call = scan.InnermostAt(caret);
        var index = call?.ArgumentIndexAt(caret) ?? 0;
        var typedArgument = "";
        IReadOnlyList<ArgumentValue>? values = null;
        var takesFunction = false;
        if (call is not null)
        {
            var from = call.Arguments[index].Start;
            while (from < caret && char.IsWhiteSpace(text[from]))
                from++;
            typedArgument = text.Substring(from, caret - from);
            if (scan.SignatureOf(call, catalog) is { Source: SignatureSource.Native } sig && sig.ParameterAt(index) is { } parameter)
            {
                values = ArgumentValues.For(sig.Name, parameter.Name);
                takesFunction = parameter.Name is "function" or "lambda" && TakeFunctions.Contains(sig.Name);
            }

            if (values is not null && IsNumberStart(typedArgument) && IsBlankTo(text, caret, call.Arguments[index].End))
                return new CompletionSpot(SpotKind.Value, from, typedArgument) { Values = values };
        }

        var start = caret;
        while (start > 0 && FormulaScan.IsNameChar(text[start - 1]) && !FormulaScan.IsAfterColon(text, start - 1))
            start--;
        var wholeStart = start;
        var run = text.Substring(start, caret - start);
        var dot = run.LastIndexOf('.');
        if (dot >= 0 && !isKnownPrefix(run))
        {
            if (!chaining)
                return null;
            start += dot + 1;
            run = run.Substring(dot + 1);
        }

        if (run.Length > 0 && !(char.IsLetter(run[0]) || run[0] is '_' or '\\'))
            return null;
        if (start == wholeStart && !CanStartName(text, start, run))
            return null;

        var wordEnd = caret;
        while (wordEnd < text.Length && FormulaScan.IsNameChar(text[wordEnd]) && text[wordEnd] != '.')
            wordEnd++;
        var dottedEnd = wordEnd;
        while (dottedEnd < text.Length && FormulaScan.IsNameChar(text[dottedEnd]))
            dottedEnd++;
        if (dottedEnd > wordEnd && isKnownPrefix(text.Substring(start, dottedEnd - start)))
            wordEnd = dottedEnd;

        var spot = new CompletionSpot(SpotKind.Name, start, run)
        {
            WordEnd = wordEnd,
            InsideWord = caret < text.Length && FormulaScan.IsNameChar(text[caret]),
            LooksLikeCell = start == wholeStart && IsCell(run),
            Values = typedArgument == run ? values : null,
            TakesFunction = takesFunction && typedArgument == run
        };
        if (call is null || typedArgument != run)
            return spot;
        return NewName(scan, call, index) switch
        {
            true => null,
            null => spot with { MaybeNewName = true },
            _ => spot
        };
    }

    /// <summary>A cell address within the sheet: <c>A1</c>, <c>xfd99</c>.</summary>
    internal static bool IsCell(string word)
    {
        var letters = 0;
        var column = 0;
        while (letters < word.Length && letters < 4 && char.ToUpperInvariant(word[letters]) is >= 'A' and <= 'Z')
            column = column * 26 + (char.ToUpperInvariant(word[letters++]) - 'A' + 1);
        if (letters is 0 or 4 || column > LastColumn || letters == word.Length || word.Length - letters > 7)
            return false;
        var row = 0;
        for (var i = letters; i < word.Length; i++)
        {
            if (word[i] is < '0' or > '9')
                return false;
            row = row * 10 + (word[i] - '0');
        }

        return row is >= 1 and <= LastRow;
    }

    private static bool IsNumberStart(string s)
    {
        var i = s.Length > 0 && s[0] is '-' or '+' ? 1 : 0;
        for (; i < s.Length; i++)
            if (!char.IsDigit(s[i]))
                return false;
        return true;
    }

    private static bool IsBlankTo(string text, int from, int to)
    {
        for (var i = from; i < to; i++)
            if (!char.IsWhiteSpace(text[i]))
                return false;
        return true;
    }

    /// <summary>A word here isn't the rest of a reference (<c>Sheet1!A</c>, <c>$A</c>, <c>A:A</c>) or an error (<c>#N</c>).</summary>
    private static bool CanStartName(string text, int start, string run)
    {
        if (start == 0)
            return false;
        var before = text[start - 1];
        if (before is '!' or '$' or '#' or '"' or ']' or ')' or '}' or '\'')
            return false;
        var end = FormulaScan.IsAfterColon(text, start - 1) ? start - 2 : start - 1;
        if (text[end] != ':')
            return true;

        // After a range's colon: a column for A:A, and one letter more often starts a column than a function.
        if (end > 0 && text[end - 1] == '.')
            end--; // A.:A
        var from = end;
        while (from > 0 && (FormulaScan.IsNameChar(text[from - 1]) || text[from - 1] == '$'))
            from--;
        var left = text.Substring(from, end - from).Replace("$", "");
        var leftIsColumn = left.Length is > 0 and <= 3 && left.All(char.IsLetter);
        return !leftIsColumn && (run.Length >= 2 || !IsCell(left));
    }

    /// <summary>
    ///     Whether the argument (holding only a word) names something new: true for a LET name or LAMBDA
    ///     parameter, false for a use, null when it may be either.
    /// </summary>
    internal static bool? NewName(FormulaScan scan, ScannedCall call, int index)
    {
        var last = index == call.Arguments.Count - 1;
        switch (call.BareName.ToUpperInvariant())
        {
            case "LET":
                if (index % 2 == 1)
                    return false;
                return index == 0 || !last ? true : null;
            case "LAMBDA":
                if (!last)
                    return true;
                if (LambdaRoles.For(scan, call) is { } roles)
                    return index < roles.Count;
                return index == 0 ? true : null;
            default:
                return false;
        }
    }

    private static CompletionSpot? InLiteral(FormulaScan scan, int start, bool open, int caret)
    {
        var text = scan.Text;
        switch (text[start])
        {
            case '\'' when open:
                return new CompletionSpot(SpotKind.Sheet, start, text.Substring(start + 1, caret - start - 1));
            case '[':
                break;
            default:
                return null;
        }

        var nameStart = start;
        while (nameStart > 0 && FormulaScan.IsNameChar(text[nameStart - 1]))
            nameStart--;
        var table = text.Substring(nameStart, start - nameStart);
        if (nameStart > 0 && text[nameStart - 1] is '\'' or '!')
            return null;
        // LAMBDA(x, [y: an optional parameter.
        if (table.Length == 0 && scan.InnermostAt(start) is { } call
                              && string.Equals(call.BareName, "LAMBDA", StringComparison.OrdinalIgnoreCase)
                              && IsBlankTo(text, call.Arguments[call.ArgumentIndexAt(start)].Start, start))
            return null;

        var depth = 0;
        var from = start + 1;
        var afterPart = false;
        for (var i = start; i < caret; i++)
        {
            switch (text[i])
            {
                case '\'':
                    i++;
                    break;
                case '[':
                    depth++;
                    from = i + 1;
                    break;
                case ']':
                    depth--;
                    from = i + 1;
                    afterPart = true;
                    break;
                case ',' or ':' when depth == 1 && afterPart:
                case '@' when i == from:
                    from = i + 1;
                    break;
            }
        }

        while (from < caret && text[from] == ' ')
            from++;
        if (depth is < 1 or > 2 || from > caret || text[from - 1] == ']')
            return null;
        return new CompletionSpot(SpotKind.TablePart, from, text.Substring(from, caret - from))
        {
            Table = table,
            Depth = depth,
            AfterAt = text[from - 1] == '@',
            AfterPart = depth == 1 && afterPart
        };
    }
}

/// <summary>What a LAMBDA's parameters hold when the function it's given to decides it (REDUCE's running value and item).</summary>
internal static class LambdaRoles
{
    /// <summary>The parameters' roles, in order, or null when the LAMBDA isn't an argument of such a function.</summary>
    public static IReadOnlyList<string>? For(FormulaScan scan, ScannedCall lambda)
    {
        if (lambda.Parent is not { } parent)
            return null;
        // Directly an argument, not inside brackets or another expression in it.
        var argument = parent.Arguments[parent.ArgumentIndexAt(lambda.NameStart)];
        for (var i = argument.Start; i < lambda.NameStart; i++)
            if (!char.IsWhiteSpace(scan.Text[i]))
                return null;
        switch (parent.BareName.ToUpperInvariant())
        {
            case "REDUCE" or "SCAN":
                return new[] { "accumulator", "value" };
            case "BYROW":
                return new[] { "row" };
            case "BYCOL":
                return new[] { "column" };
            case "MAKEARRAY":
                return new[] { "row_number", "column_number" };
            case "MAP":
                var arrays = parent.ArgumentIndexAt(lambda.NameStart);
                return arrays == 1 ? new[] { "value" } : Enumerable.Range(1, arrays).Select(i => $"value{i}").ToList();
            default:
                return null;
        }
    }
}
