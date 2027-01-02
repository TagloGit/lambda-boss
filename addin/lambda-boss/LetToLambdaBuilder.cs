using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LambdaBoss;

/// <summary>
///     User's decision for a single LET binding whose RHS is a value.
/// </summary>
/// <param name="DefaultExpression">
///     Custom default for an optional param, as typed by the user in the
///     dialog. When null or blank the builder falls back to the binding's
///     original RHS, preserving the pre-edit behaviour. Only consulted when
///     <paramref name="IsOptional" /> is true.
/// </param>
public record InputChoice(
    string OriginalBindingName,
    string ParamName,
    bool Keep,
    bool IsOptional = false,
    string? DefaultExpression = null);

/// <summary>
///     Marks a LET as a state step. A binding with an input choice may be a parameter even when
///     it is a calculation, and bindings that only fed the named two are dropped from the LAMBDA body.
/// </summary>
public record StateStepRoles(string StateBinding, string? InputBinding);

public record LambdaGenerationRequest(
    string LambdaName,
    ParsedLet ParsedLet,
    IReadOnlyList<InputChoice> Inputs,
    StateStepRoles? StateStep = null);

public static class LetToLambdaBuilder
{
    private static readonly Regex CellAddress = new(@"^\$?([A-Za-z]{1,3})\$?([0-9]+)$");

    /// <summary>
    ///     Why this LET can't become a LAMBDA, or null. Text after the LET isn't in its bindings or
    ///     its result, so converting would lose it (#605).
    /// </summary>
    public static string? Refusal(ParsedLet parsed)
    {
        if (parsed is null) throw new ArgumentNullException(nameof(parsed));
        if (parsed.Trailing.Length == 0) return null;
        var shown = parsed.Trailing.Length > 40 ? parsed.Trailing[..40] + "…" : parsed.Trailing;
        return "LET to LAMBDA needs the LET to be the whole formula, and this one is followed by "
            + $"{shown}\n\nMove that inside the LET, into its last argument, and try again. Nothing was changed.";
    }

    public static string Build(LambdaGenerationRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var parsed = request.ParsedLet;
        if (Refusal(parsed) is { } refusal) throw new InvalidOperationException(refusal);

        var choicesByName = request.Inputs.ToDictionary(
            c => c.OriginalBindingName, c => c, StringComparer.OrdinalIgnoreCase);

        // Validate each value-binding has a matching choice.
        foreach (var b in parsed.Bindings.Where(b => !b.IsCalculation))
        {
            if (!choicesByName.ContainsKey(b.Name))
                throw new InvalidOperationException(
                    $"No input choice provided for binding '{b.Name}'.");
        }

        // On a state step the dialog lists the role bindings, and a row keeps its choice when
        // the input badge moves away, so any listed calculation counts. So does an edited LAMBDA's
        // input that the cell gave as a calculation: F(A1, B1+2).
        var roleNames = request.Inputs.Select(c => c.OriginalBindingName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var bindingsByName = parsed.Bindings
            .Where(b => !b.IsCalculation || roleNames.Contains(b.Name))
            .ToDictionary(b => b.Name, b => b, StringComparer.OrdinalIgnoreCase);

        // Kept bindings follow the order of request.Inputs, which lets the
        // caller control the generated LAMBDA's parameter order independently
        // of the LET source order.
        var kept = request.Inputs
            .Where(c => c.Keep)
            .Select(c => (Binding: bindingsByName[c.OriginalBindingName], Choice: c))
            .ToList();

        // Validate param names: non-empty, unique, no collision with non-kept binding names.
        var paramNames = kept.Select(k => k.Choice.ParamName).ToList();
        if (paramNames.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("Parameter names must be non-empty.");
        var dup = paramNames
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (dup != null)
            throw new InvalidOperationException($"Duplicate parameter name: '{dup.Key}'.");

        var keptNames = kept.Select(k => k.Binding.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dropped = request.StateStep == null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : SamplingOnlyBindings(parsed, request.StateStep, kept.Select(k => k.Choice).ToList());

        var internalBindingNames = parsed.Bindings
            .Where(b => !keptNames.Contains(b.Name) && !dropped.Contains(b.Name))
            .Where(b => b.IsCalculation
                || (choicesByName.TryGetValue(b.Name, out var c) && !c.Keep))
            .Select(b => b.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paramNames)
            if (internalBindingNames.Contains(p))
                throw new InvalidOperationException(
                    $"Parameter name '{p}' collides with a retained LET binding name.");

        // Optional flag only makes sense on kept rows.
        var invalidOptional = request.Inputs
            .FirstOrDefault(c => c.IsOptional && !c.Keep);
        if (invalidOptional != null)
            throw new InvalidOperationException(
                $"Input '{invalidOptional.OriginalBindingName}' is marked optional but not kept.");

        // Build rename map for kept inputs where chosen name differs from original.
        var renames = kept
            .Where(k => !string.Equals(k.Binding.Name, k.Choice.ParamName, StringComparison.Ordinal))
            .ToDictionary(k => k.Binding.Name, k => k.Choice.ParamName,
                StringComparer.OrdinalIgnoreCase);

        // Internal bindings preserve source order; their RHS text has renames
        // applied. Every reference left in the LAMBDA, in an excluded input, a
        // step or the result, is forced absolute for the same reason as in
        // optional defaults: a relative one reads other cells when the LAMBDA
        // is called from another cell (#609). That comes before the renames and
        // sees only the names bound by then: in LET(t, A1+1, a1, 5, t+a1) the
        // first A1 is the cell, whatever a1 becomes.
        var inValue = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bound = new List<string>();
        foreach (var b in parsed.Bindings)
        {
            inValue[b.Name] = Renamed(b.RhsText);
            bound.Add(b.Name);
        }

        // Only the names bound so far, and by scope: an inner LAMBDA's k keeps its name.
        string Renamed(string text) => LetRenamer.RenameUses(
            AbsolutizeCellRefs(text, bound),
            renames.Where(r => bound.Contains(r.Key, StringComparer.OrdinalIgnoreCase))
                .ToDictionary(r => r.Key, r => r.Value));

        var taken = TakenParameter(parsed.Bindings
                .Where(b => !dropped.Contains(b.Name) && (!keptNames.Contains(b.Name) || kept.Any(k =>
                    k.Choice.IsOptional && string.IsNullOrWhiteSpace(k.Choice.DefaultExpression)
                    && FormulaScopes.NameEquals(k.Binding.Name, b.Name))))
                .Select(b => b.Name).ToList(), parsed, kept.Select(k => k.Choice).ToList());
        if (taken != null) throw new InvalidOperationException(NameMarks.ClashReason(taken));

        var internalBindings = parsed.Bindings
            .Where(b => !keptNames.Contains(b.Name) && !dropped.Contains(b.Name))
            .Select(b => new LetBinding(
                b.Name, inValue[b.Name], b.IsCalculation))
            .ToList();

        // Optional bindings wrap each optional kept param with an
        // IF(ISOMITTED(...)) defaulting to the user's custom default (or the
        // original RHS when none was supplied), with renames applied. They
        // appear before internal bindings so internal bindings can reference
        // the defaulted value. Cell references in the default are
        // forced absolute: when Excel stores a LAMBDA as a workbook Name,
        // relative refs shift by the offset between the active cell at
        // registration time and the calling cell, which in practice baked
        // wrong defaults into the LAMBDA. Absolute refs resolve the same
        // regardless of where the LAMBDA is invoked.
        var optionalBindings = kept
            .Where(k => k.Choice.IsOptional)
            .Select(k =>
            {
                // A blank custom default falls back to the original RHS so the
                // builder behaves exactly as before when no edit was made. One that
                // was typed may use any name, the parameters' new ones included.
                var defaultExpr = string.IsNullOrWhiteSpace(k.Choice.DefaultExpression)
                    ? inValue[k.Binding.Name]
                    : ApplyRenames(
                        AbsolutizeCellRefs(k.Choice.DefaultExpression!, bound.Concat(paramNames).ToList()), renames);
                return new LetBinding(
                    k.Choice.ParamName,
                    $"IF(ISOMITTED({k.Choice.ParamName}), {defaultExpr}, {k.Choice.ParamName})",
                    IsCalculation: false);
            })
            .ToList();

        var body = Renamed(parsed.Body);

        // Optional params wrap their name in [] per Excel's IntelliSense
        // convention; the bare name is still used for inner-LET bindings and
        // body references.
        var paramSignatures = kept
            .Select(k => k.Choice.IsOptional
                ? $"[{k.Choice.ParamName}]"
                : k.Choice.ParamName)
            .ToList();

        var innerBindings = optionalBindings.Concat(internalBindings).ToList();

        string lambdaBody;
        if (innerBindings.Count == 0)
        {
            lambdaBody = body;
        }
        else
        {
            // LET sits one level below the LAMBDA (indent 4); its bindings sit
            // two levels below (indent 8). Pre-format the block and pass it to
            // AppendLambda so the LAMBDA layout stays uniform.
            var bodyBuilder = new StringBuilder();
            FormulaFormatter.AppendLet(
                bodyBuilder,
                FormulaFormatter.IndentStep,
                innerBindings.Select(ib => (ib.Name, ib.RhsText)).ToList(),
                body);
            lambdaBody = bodyBuilder.ToString();
        }

        var sb = new StringBuilder();
        sb.Append('=');
        FormulaFormatter.AppendLambda(sb, indent: 0, paramSignatures, lambdaBody);
        return sb.ToString();
    }

    /// <summary>
    ///     The first parameter whose name means something else where the LAMBDA would read it (#629),
    ///     or null. <c>x</c> in place of <c>k</c> in <c>MAP(r, LAMBDA(x, x*k))</c> would be the inner
    ///     <c>x</c>; <c>rate</c> would hide a defined name <c>rate</c> that a step reads.
    /// </summary>
    /// <param name="written">The bindings whose text goes into the LAMBDA; the body always does.</param>
    private static string? TakenParameter(
        IReadOnlyCollection<string> written, ParsedLet parsed, IReadOnlyList<InputChoice> kept)
    {
        var before = new List<string>();
        foreach (var (name, text) in parsed.Bindings.Select(b => (b.Name, b.RhsText)).Append(("", parsed.Body)))
        {
            if (name.Length == 0 || written.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                var head = before.Count == 0 ? "" : "LET(" + string.Concat(before.Select(n => n + ",0,"));
                var scopes = FormulaScopes.TryAnalyze(head + text + (head.Length == 0 ? "" : ")"));
                foreach (var choice in kept)
                {
                    var own = FormulaScopes.NameEquals(choice.OriginalBindingName, choice.ParamName);
                    if (scopes == null)
                    {
                        // It can't be read, so a new name that is anywhere in it is refused.
                        if (!own && NameMarks.Words(text).Contains(choice.ParamName, StringComparer.OrdinalIgnoreCase))
                            return choice.ParamName;
                        continue;
                    }

                    bool IsNew(string other) => FormulaScopes.NameEquals(other, choice.ParamName);
                    // A parameter named sum would win over the SUM in BYROW(r, SUM).
                    if (scopes.BareFunctions.Any(IsNew)) return choice.ParamName;
                    if (scopes.Uses.Any(u => u.Binding == null
                            ? u.Qualifier == null && IsNew(u.Name)
                            : !own && u.Binding.NameStart < head.Length
                              && FormulaScopes.NameEquals(u.Name, choice.OriginalBindingName)
                              && u.Visible.Any(v => v.NameStart >= head.Length && IsNew(v.Name))))
                        return choice.ParamName;
                }
            }

            before.Add(name);
        }

        return null;
    }

    /// <summary>
    ///     The bindings that only fed a state step's sample state or sample input. Once those
    ///     two are parameters their RHS is gone, so anything nothing else reads goes with it
    ///     (<c>k</c> in the part 4 stepper). A kept binding always stays, and so does a binding
    ///     that fed neither (a <c>_note</c>). When a RHS can't be parsed nothing is dropped.
    /// </summary>
    private static HashSet<string> SamplingOnlyBindings(
        ParsedLet parsed, StateStepRoles roles, IReadOnlyList<InputChoice> keptChoices)
    {
        var dropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keptNames = keptChoices.Select(c => c.OriginalBindingName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = parsed.Bindings.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        try
        {
            var reads = StateStepParser.DirectReads(parsed);

            var samples = new[] { roles.StateBinding, roles.InputBinding }
                .Where(n => n != null && keptNames.Contains(n))
                .SelectMany(n => reads[n!]);
            var fedSamples = StateStepParser.Closure(samples, reads);
            fedSamples.ExceptWith(keptNames);

            var stillRead = new HashSet<string>(StateStepParser.NamesIn(parsed.Body, names),
                StringComparer.OrdinalIgnoreCase);
            foreach (var b in parsed.Bindings)
                if (!fedSamples.Contains(b.Name) && !keptNames.Contains(b.Name))
                    stillRead.UnionWith(reads[b.Name]);

            // An optional parameter's default still lands in the body.
            foreach (var c in keptChoices.Where(c => c.IsOptional))
            {
                var rhs = string.IsNullOrWhiteSpace(c.DefaultExpression)
                    ? parsed.Bindings.First(b => string.Equals(b.Name, c.OriginalBindingName,
                        StringComparison.OrdinalIgnoreCase)).RhsText
                    : c.DefaultExpression!;
                stillRead.UnionWith(StateStepParser.NamesIn(rhs, names));
            }

            // A kept binding's RHS is gone, so reading it no longer reads what it read.
            foreach (var kept in keptNames) reads.Remove(kept);

            dropped.UnionWith(fedSamples);
            dropped.ExceptWith(StateStepParser.Closure(stillRead, reads));
        }
        catch (FormatException)
        {
            dropped.Clear();
        }

        return dropped;
    }

    /// <summary>
    ///     Replaces each name in <paramref name="text" /> that is a rename key, matched
    ///     case-insensitively on whole tokens. A token is a whole reference, so strings, array
    ///     constants, errors, <c>$B$2</c>, <c>Sheet1!B2</c>, <c>t[b]</c> and <c>'b'!A1</c> are never
    ///     hit. <c>b:b</c> is renamed, because in real Excel a LET name wins over the column, but
    ///     <c>Data!A:B</c> isn't: both ends are on the sheet. An inner optional parameter
    ///     (<c>LAMBDA([x], …)</c>) follows its body. Text the lexer can't read comes back unchanged.
    /// </summary>
    internal static string ApplyRenames(string text, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) return text;

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, newName) in renames) byName[name] = newName;

        return RewriteNames(text, use =>
        {
            if (use.IsOptionalParam)
                return byName.TryGetValue(use.Text[1..^1], out var newParam) ? $"[{newParam}]" : use.Text;

            if (use.EndsSheetRange || !byName.TryGetValue(use.Text, out var newName)) return use.Text;

            // A binding can hold a LAMBDA, so a call can be a rename. But a built-in wins over a
            // LET name of the same spelling (LET(max, 5, MAX(max, 1)) is 5). Excel shows a
            // built-in in capitals and a binding's call in the binding's case, so the exact case
            // tells them apart.
            return !use.IsCall || renames.Keys.Contains(use.Text, StringComparer.Ordinal) ? newName : use.Text;
        });
    }

    /// <summary>
    ///     Forces any A1-style cell reference in <paramref name="text" /> to
    ///     fully absolute form (e.g. <c>A1</c>, <c>$A1</c>, <c>A$1</c> all
    ///     become <c>$A$1</c>). Ranges like <c>A1:B5</c> and sheet-qualified
    ///     refs like <c>Sheet1!A1</c> are handled, and so are whole columns and rows
    ///     (<c>A:B</c>, <c>1:2</c>), which shift too. It works on whole tokens, so
    ///     strings, function names (<c>LOG10(</c>), table columns and sheet names are left
    ///     alone. Used so the references in a registered LAMBDA don't shift when the Name is
    ///     invoked from a cell other than the one it was registered against.
    /// </summary>
    /// <param name="text">The expression. Text the lexer can't read comes back unchanged.</param>
    /// <param name="letNames">
    ///     Names in scope around the expression. Excel lets a LET name shadow a cell or column
    ///     (<c>LET(x1, 5, x1)</c> is 5), so a use of one is left alone, as is a use of a name the
    ///     expression binds itself. Only real uses are: in <c>REDUCE(0, A:A, LAMBDA(a, v, a+v))</c>
    ///     the column is outside the LAMBDA. Excel writes the shadowed cell's other uses as
    ///     <c>'x1'</c>, which isn't an address.
    /// </param>
    internal static string AbsolutizeCellRefs(string text, IReadOnlyCollection<string>? letNames = null)
    {
        IReadOnlyList<FormulaToken> tokens;
        try
        {
            tokens = FormulaParser.Tokenize(text);
        }
        catch (FormatException)
        {
            return text;
        }

        var isBound = BoundNames(text, tokens, letNames ?? Array.Empty<string>());

        // Columns and rows are references only in pairs: A:B, Data!A:B, 1:2.
        LineKind KindAt(int i) =>
            i < 0 || i >= tokens.Count || isBound(i) || tokens[i].Type is not (FormulaTokenType.Name or FormulaTokenType.Number)
                ? LineKind.None
                : KindOfLine(tokens[i].Text[(tokens[i].Text.LastIndexOf('!') + 1)..]);
        bool IsLine(int i) => KindAt(i) is var kind && kind != LineKind.None
            && ((i >= 2 && tokens[i - 1].IsRange && KindAt(i - 2) == kind)
                || (i + 2 < tokens.Count && tokens[i + 1].IsRange && KindAt(i + 2) == kind));

        var result = new StringBuilder();
        var copied = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            string absolute;
            if (IsLine(i))
            {
                var at = token.Text.LastIndexOf('!') + 1;
                absolute = token.Text[..at] + AbsoluteLine(token.Text[at..]);
            }
            else if (token.Type == FormulaTokenType.Name && !IsCallAt(tokens, i) && !isBound(i))
            {
                absolute = AbsolutizeReference(token.Text);
            }
            else
            {
                continue;
            }

            result.Append(text, copied, token.Start - copied).Append(absolute);
            copied = token.End;
        }

        return result.Append(text, copied, text.Length - copied).ToString();
    }

    private static bool IsCallAt(IReadOnlyList<FormulaToken> tokens, int i) =>
        i + 1 < tokens.Count && tokens[i + 1].Type == FormulaTokenType.LParen && tokens[i + 1].Lead.Length == 0;

    /// <summary>
    ///     Tells which tokens are a LET name or LAMBDA parameter, by scope. When the text can't be
    ///     parsed, every token spelled like one of <paramref name="names" />, or like a name the
    ///     text binds itself, is taken for it.
    /// </summary>
    internal static Func<int, bool> BoundNames(
        string text, IReadOnlyList<FormulaToken> tokens, IReadOnlyCollection<string> names)
    {
        var head = names.Count == 0 ? "" : "LET(" + string.Concat(names.Select(n => n + ",0,"));
        var scopes = FormulaScopes.TryAnalyze(head + text + (names.Count == 0 ? "" : ")"));
        if (scopes == null)
        {
            var spelled = new HashSet<string>(names.Concat(DeclaredNames(tokens)), StringComparer.OrdinalIgnoreCase);
            return i => spelled.Contains(tokens[i].Text) && !EndsSheetRange(tokens, i);
        }

        var starts = new HashSet<int>(scopes.Uses.Where(u => u.Binding != null).Select(u => u.NameStart - head.Length));
        starts.UnionWith(scopes.Bindings.Select(b => b.NameStart - head.Length));
        return i => starts.Contains(tokens[i].Start);
    }

    /// <summary>The names an inner LET or LAMBDA binds, found by where they stand: alone in an argument with more to follow.</summary>
    private static IEnumerable<string> DeclaredNames(IReadOnlyList<FormulaToken> tokens)
    {
        var calls = new Stack<bool>(); // whether each open bracket is a LET's or LAMBDA's
        for (var i = 0; i < tokens.Count; i++)
            switch (tokens[i].Type)
            {
                case FormulaTokenType.LParen:
                    calls.Push(i > 0 && tokens[i - 1].Type == FormulaTokenType.Name
                                     && FormulaScopes.Keyword(tokens[i - 1].Text) != null);
                    break;
                case FormulaTokenType.RParen when calls.Count > 0:
                    calls.Pop();
                    break;
                case FormulaTokenType.Name when i > 0 && calls.Count > 0 && calls.Peek()
                                                && tokens[i - 1].Type is (FormulaTokenType.LParen or FormulaTokenType.Comma)
                                                && tokens[i + 1].Type == FormulaTokenType.Comma:
                    yield return tokens[i].Text.Trim('[', ']');
                    break;
            }
    }

    private static bool EndsSheetRange(IReadOnlyList<FormulaToken> tokens, int i) =>
        i >= 2 && tokens[i - 1].IsRange
        && tokens[i - 2].Type == FormulaTokenType.Name && tokens[i - 2].Text.Contains('!');

    private enum LineKind { None, Column, Row }

    /// <summary>Whether <paramref name="text" /> could be one end of whole columns or rows: <c>A</c>, <c>$B</c>, <c>12</c>.</summary>
    private static LineKind KindOfLine(string text)
    {
        var bare = text.StartsWith("$", StringComparison.Ordinal) ? text[1..] : text;
        if (bare.Length == 0) return LineKind.None;
        if (FormulaScopes.IsColumn(bare)) return LineKind.Column;
        return bare.Length <= 7 && bare.All(c => c is >= '0' and <= '9') ? LineKind.Row : LineKind.None;
    }

    private static string AbsoluteLine(string text) => text.StartsWith("$", StringComparison.Ordinal) ? text : "$" + text;

    /// <summary>
    ///     Makes the cell address in one reference token absolute: <c>H1</c>, <c>'Q1 data'!H1</c>
    ///     or the two-sheet range <c>Sheet1!A1:Sheet1!B2</c>, which lexes as one token. In a
    ///     3-D reference, only the address after the <c>!</c> is one.
    /// </summary>
    internal static string AbsolutizeReference(string token)
    {
        // Where each address after a ! starts and ends.
        var addresses = new List<(int Start, int End)>();
        var i = 0;
        while (i < token.Length)
        {
            switch (token[i])
            {
                case '\'':
                    i = FormulaParser.SkipSingleQuoted(token, i);
                    break;
                case '[':
                    i = FormulaParser.SkipBrackets(token, i);
                    break;
                case '!':
                    var end = i + 1;
                    while (end < token.Length && token[end] != ':')
                        end = token[end] switch
                        {
                            '\'' => FormulaParser.SkipSingleQuoted(token, end),
                            '[' => FormulaParser.SkipBrackets(token, end),
                            _ => end + 1
                        };
                    addresses.Add((i + 1, end));
                    i = end;
                    break;
                default:
                    i++;
                    break;
            }
        }

        if (addresses.Count == 0) return AbsoluteAddress(token);

        // Data!A:Data!B is two columns; one Data!A by itself is a name.
        var kinds = addresses.Select(a => KindOfLine(token[a.Start..a.End])).Distinct().ToList();
        var lines = addresses.Count > 1 && kinds.Count == 1 && kinds[0] != LineKind.None;

        var sb = new StringBuilder();
        var copied = 0;
        foreach (var (start, end) in addresses)
        {
            var address = token[start..end];
            sb.Append(token, copied, start - copied).Append(lines ? AbsoluteLine(address) : AbsoluteAddress(address));
            copied = end;
        }

        return sb.Append(token, copied, token.Length - copied).ToString();
    }

    /// <summary>True for a cell on Excel's grid, written with or without <c>$</c>.</summary>
    internal static bool IsGridCell(string address)
    {
        var match = CellAddress.Match(address);
        return match.Success && IsOnGrid(match.Groups[1].Value, match.Groups[2].Value);
    }

    private static string AbsoluteAddress(string text)
    {
        var match = CellAddress.Match(text);
        return IsGridCell(text) ? "$" + match.Groups[1].Value + "$" + match.Groups[2].Value : text;
    }

    // Past the grid it's a name: A0, XFE1 and A1048577 are all valid names.
    private static bool IsOnGrid(string column, string row)
    {
        var columnNumber = column.Aggregate(0, (n, c) => n * 26 + char.ToUpperInvariant(c) - 'A' + 1);
        var digits = row.TrimStart('0');
        return columnNumber <= 16384
            && digits.Length is > 0 and <= 7
            && int.Parse(digits, CultureInfo.InvariantCulture) <= 1048576;
    }

    /// <summary>One name token and how it's used.</summary>
    /// <param name="Text">The token.</param>
    /// <param name="IsCall">A <c>(</c> touches it. With a space it's an intersection: Excel refuses <c>LOG10 (1)</c>.</param>
    /// <param name="EndsSheetRange">It's the end of a qualified range, like <c>B</c> in <c>Data!A:B</c>.</param>
    /// <param name="IsOptionalParam">It's <c>[x]</c> in the parameters of an inner <c>LAMBDA</c>.</param>
    private readonly record struct NameUse(string Text, bool IsCall, bool EndsSheetRange, bool IsOptionalParam);

    /// <summary>
    ///     Copies <paramref name="text" /> with each name token passed through
    ///     <paramref name="rewrite" />.
    /// </summary>
    private static string RewriteNames(string text, Func<NameUse, string> rewrite)
    {
        IReadOnlyList<FormulaToken> tokens;
        try
        {
            tokens = FormulaParser.Tokenize(text);
        }
        catch (FormatException)
        {
            return text;
        }

        var result = new StringBuilder();
        var copied = 0;
        var calls = new Stack<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var previous = i == 0 ? null : tokens[i - 1];

            if (token.Type == FormulaTokenType.LParen)
                calls.Push(previous is { Type: FormulaTokenType.Name } && token.Lead.Length == 0 ? previous.Text : "");
            else if (token.Type == FormulaTokenType.RParen && calls.Count > 0)
                calls.Pop();

            if (token.Type != FormulaTokenType.Name) continue;

            var next = tokens[i + 1];
            var isCall = IsCallAt(tokens, i);
            var endsSheetRange = EndsSheetRange(tokens, i);
            var isOptionalParam = token.Text.StartsWith("[", StringComparison.Ordinal)
                && token.Text.EndsWith("]", StringComparison.Ordinal)
                && next.Type == FormulaTokenType.Comma
                && calls.Count > 0 && StateStepParser.IsNamed(calls.Peek(), "LAMBDA");

            result.Append(text, copied, token.Start - copied);
            result.Append(rewrite(new NameUse(token.Text, isCall, endsSheetRange, isOptionalParam)));
            copied = token.End;
        }

        return result.Append(text, copied, text.Length - copied).ToString();
    }
}
