using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LambdaBoss;

/// <summary>
///     Spec 0008 — the <c>/Refactor</c> entry point. Takes a formula and
///     the active cell's sheet, hoists every cell ref / range into its own
///     LET binding, and emits a tidy <c>=LET(...)</c>.
///     PR 2 added existing-LET handling (merge value bindings, extract
///     refs from calc bindings and body, keep calc bindings in source
///     order).
///     PR 3 adds the promotable section: external refs and workbook /
///     worksheet-scoped defined names (excluding LAMBDA names) become
///     default-off rows in a separate section the dialog renders below
///     the inputs. When the user toggles Promote, the dialog re-issues
///     the row state with the promotable's Key in <see cref="RefactorRowState" />;
///     the engine recognises the <c>extref:</c> / <c>named:</c> Key prefix
///     and materialises the promoted row as an input binding alongside
///     the extracted ones. The rewrite step uses a second-pass identifier
///     rewriter (separate from <see cref="CellRefExtractor.Rewrite" />) for
///     promoted named ranges, so the bare identifier is swapped for the
///     binding name while leaving cell-shaped tokens, sheet qualifiers,
///     and strings alone.
///     The engine re-derives merge state and promotable state on every
///     <see cref="Recompute" /> call — the dialog only carries name /
///     Include / order / Promote-by-membership for each row via
///     <see cref="RefactorRowState" />, not the underlying merge graph
///     or named-range catalogue, so the engine has to be re-run anchored
///     on the source formula text and the live workbook-name lookup.
/// </summary>
public static class RefactorEngine
{
    // What CellRefExtractor takes for a cell when it stands alone.
    private static readonly Regex CellSpelling = new("^[A-Za-z]{1,3}[0-9]+$", RegexOptions.CultureInvariant);

    // Identifier rewriter: substitutes whole-token identifiers from
    // <paramref name="subs" /> while leaving strings, sheet/workbook
    // qualifiers, and cell-shaped tokens alone. Cell refs in qualified
    // form (e.g. <c>Sheet1!A1</c>) keep their pieces — the lookbehind
    // class guards against renaming the <c>A1</c> tail of a sheet
    // qualifier.
    private static readonly Regex IdentifierTokenPattern = new(
        // Lookbehind matches the same identifier-boundary characters
        // CellRefExtractor uses, so we don't accidentally substitute the
        // tail of a sheet-qualified ref (`Sheet1!A1` keeps its `A1`) or
        // the row digits inside a numeric (`123` isn't an identifier
        // anyway, but the negative lookbehind on '.' also prevents
        // matching across decimal points).
        @"(?<![A-Za-z0-9_.!:'\]#?])[A-Za-z_][A-Za-z0-9_.?]*",
        RegexOptions.CultureInvariant);

    // Candidate-identifier walker used to find named-range references.
    // Same identifier shape as IdentifierTokenPattern but with a trailing
    // negative lookahead for '(' (function calls — SUM, MAX, etc.) and
    // '!' (sheet qualifiers — Sheet1! is the lead-in to a cell ref, not
    // a defined-name reference). The lookbehind class mirrors
    // CellRefExtractor's so we don't pick up the cell tail of a
    // sheet-qualified ref.
    private static readonly Regex CandidateIdentifierPattern = new(
        @"(?<![A-Za-z0-9_.!:'\]#?])[A-Za-z_][A-Za-z0-9_.?]*(?![A-Za-z0-9_.?(!])",
        RegexOptions.CultureInvariant);

    // Numeric-literal matcher (PR 4), anchored at the scan position via \G.
    // Accepts an optional integer/decimal mantissa with an optional
    // scientific exponent (the exponent carries its own sign — we never
    // capture a leading +/- because that's an operator in formula text, so
    // `A1*-5` correctly promotes `5` and keeps the `-` inline). The
    // lookbehind rejects digits sitting inside an identifier (`input1`); the
    // lookahead rejects a trailing identifier char so we don't truncate a
    // longer token.
    private static readonly Regex NumericLiteralPattern = new(
        @"\G(?<![A-Za-z0-9_.])(?:\d+(?:\.\d+)?|\.\d+)(?:[eE][+-]?\d+)?(?![A-Za-z0-9_.])",
        RegexOptions.CultureInvariant);

    // Boolean-literal matcher (PR 4). Case-insensitive TRUE / FALSE that
    // isn't part of a larger identifier and isn't a function call (`TRUE(`)
    // or sheet qualifier (`TRUE!`).
    private static readonly Regex BooleanLiteralPattern = new(
        @"\G(?<![A-Za-z0-9_.])(?:TRUE|FALSE)(?![A-Za-z0-9_.(!])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    ///     Runs the initial refactor over <paramref name="formula" />.
    ///     Existing LETs are parsed and merged/extracted per spec 0008;
    ///     non-LET formulas have their cell refs hoisted in first-seen
    ///     order. The optional <paramref name="context" /> supplies the
    ///     workbook-name catalogue for PR 3's promotable section; pass
    ///     null when only extracted-ref / existing-LET behaviour is
    ///     needed (e.g. unit tests for PR 1/2 paths).
    /// </summary>
    public static RefactorResult Refactor(
        string formula,
        string activeSheet,
        IWorkbookContext? context = null)
    {
        if (formula is null) throw new ArgumentNullException(nameof(formula));
        if (activeSheet is null) throw new ArgumentNullException(nameof(activeSheet));

        return RefactorInternal(formula, activeSheet, null, context);
    }

    /// <summary>
    ///     Re-runs the refactor with the dialog's per-row state.
    ///     <paramref name="rowStates" /> is the full set of rows in
    ///     user-chosen order; rows with <see cref="RefactorRowState.Include" />
    ///     = false are dropped. For non-LET formulas a dropped row leaves
    ///     its source cell ref inline (matching PR 1). For existing LETs a
    ///     dropped value binding is removed and its name is inlined back to
    ///     the binding's original RHS text wherever it appeared.
    ///     PR 3: row states whose <see cref="RefactorRowState.Key" /> matches
    ///     a default promotable (external ref or named range) are treated
    ///     as promotions — the row materialises as an input binding instead
    ///     of staying in the promotable section.
    /// </summary>
    public static RefactorResult Recompute(
        string formula,
        string activeSheet,
        IReadOnlyList<RefactorRowState> rowStates,
        IWorkbookContext? context = null)
    {
        if (formula is null) throw new ArgumentNullException(nameof(formula));
        if (activeSheet is null) throw new ArgumentNullException(nameof(activeSheet));
        if (rowStates is null) throw new ArgumentNullException(nameof(rowStates));

        return RefactorInternal(formula, activeSheet, rowStates, context);
    }

    private static RefactorResult RefactorInternal(
        string formula,
        string activeSheet,
        IReadOnlyList<RefactorRowState>? rowStates,
        IWorkbookContext? context)
    {
        // x1 is a cell to everything below, so a LET name spelled like one gets another for now (#628).
        var (hidden, names) = HideCellLikeNames(formula);
        if (hidden == null)
            return new RefactorResult(
                formula, Array.Empty<RefactorInputRow>(), Array.Empty<RefactorCalcBindingRow>(), formula,
                Array.Empty<RefactorPromotableRow>(),
                new RefactorDiagnostic(RefactorDiagnosticKind.MalformedLet,
                    $"'{names[0].Name}' is both a name and a cell in this formula. Rename it first."));
        if (names.Count == 0) return RefactorChecked(formula, activeSheet, rowStates, context);

        string Hide(string text) => names.Aggregate(text, (t, n) =>
            FormulaScopes.NameEquals(t, n.Name) ? n.Stand : t == "name:" + n.Name ? "name:" + n.Stand : t);
        string Show(string text) => names.Aggregate(text, (t, n) => t.Replace(n.Stand, n.Name));
        Dictionary<string, string> ShowAll(IReadOnlyDictionary<string, string> all) =>
            all.ToDictionary(k => Show(k.Key), k => Show(k.Value));

        var result = RefactorChecked(
            hidden, activeSheet,
            rowStates?.Select(r => r with { Key = Hide(r.Key), Name = Hide(r.Name) }).ToList(), context);
        return result with
        {
            OriginalFormula = formula,
            Inputs = result.Inputs.Select(i => i with
            {
                Key = Show(i.Key), Name = Show(i.Name), Rhs = Show(i.Rhs), MergedFrom = i.MergedFrom?.Select(Show).ToList()
            }).ToList(),
            CalcBindings = result.CalcBindings
                .Select(c => c with { Name = Show(c.Name), RewrittenRhs = Show(c.RewrittenRhs) }).ToList(),
            SynthesisedLet = result.SynthesisedLet == hidden ? formula : Show(result.SynthesisedLet),
            Kept = ShowAll(result.Kept),
            NameClashes = ShowAll(result.NameClashes)
        };
    }

    /// <summary>
    ///     The formula with each LET name or LAMBDA parameter that is spelled like a cell written as a
    ///     word of letters instead, and those words. No formula when it also reads that cell.
    /// </summary>
    private static (string? Formula, List<(string Name, string Stand)> Names) HideCellLikeNames(string formula)
    {
        var names = new List<(string Name, string Stand)>();
        var scopes = FormulaScopes.TryAnalyze(formula);
        if (scopes == null) return (formula, names);

        // Past the grid too: s0 is only ever a name, but the code that finds cells takes it for one.
        var bound = scopes.Bindings.Where(b => CellSpelling.IsMatch(b.Name)).ToList();
        if (bound.Count == 0) return (formula, names);

        var places = new HashSet<int>(bound.Select(b => b.NameStart));
        places.UnionWith(scopes.Uses.Where(u => u.Binding != null && bound.Contains(u.Binding)).Select(u => u.NameStart));
        var words = NameMarks.Words(formula).ToList();
        var stem = "celllike_";
        while (words.Any(w => w.StartsWith(stem, StringComparison.OrdinalIgnoreCase))) stem += "_";

        var hidden = new StringBuilder(formula);
        foreach (var spelling in bound.Select(b => b.Name).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // x1 is a name here and X1 a cell there: once inputs move, one could be read as the other.
            if (FormulaParser.Tokenize(formula).Any(t => !places.Contains(t.Start) && !places.Contains(t.Start + 1)
                                                         && FormulaScopes.NameEquals(t.Text.Replace("$", ""), spelling)))
                return (null, new List<(string, string)> { (spelling, "") });
            names.Add((spelling, stem + new string('x', names.Count + 1) + "_"));
        }

        foreach (var place in places.OrderByDescending(p => p))
        {
            var (name, stand) = names.First(n =>
                string.Compare(formula, place, n.Name, 0, n.Name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (place + n.Name.Length == formula.Length || !char.IsLetterOrDigit(formula[place + n.Name.Length])));
            hidden.Remove(place, name.Length).Insert(place, stand);
        }

        return (hidden.ToString(), names);
    }

    private static RefactorResult RefactorChecked(
        string formula,
        string activeSheet,
        IReadOnlyList<RefactorRowState>? rowStates,
        IWorkbookContext? context)
    {
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        var clashes = new Dictionary<string, string>(StringComparer.Ordinal);
        while (true)
        {
            var marks = new NameMarks(formula);
            var (result, rows) = LetParser.IsLetFormula(formula)
                ? RefactorExistingLet(formula, activeSheet, rowStates, context, marks)
                : RefactorNonLet(formula, activeSheet, rowStates, context, marks);
            if (result.Diagnostic != null) return result;

            // A step may read its own LET's steps; an input is marked wherever it's read.
            var steps = new HashSet<string>(result.CalcBindings.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            var taken = marks.FirstTaken(result.SynthesisedLet, steps.Contains);
            result = result with
            {
                SynthesisedLet = marks.Clean(result.SynthesisedLet),
                CalcBindings = result.CalcBindings
                    .Select(c => c with { RewrittenRhs = marks.Clean(c.RewrittenRhs) }).ToList(),
                Kept = kept,
                NameClashes = clashes
            };
            if (taken == null) return result;
            if (taken.Unread)
            {
                // As first shown, no input has a new name or place.
                if (rowStates == null) return result;
                var first = RefactorChecked(formula, activeSheet, null, context);
                if (rows.All(r => r.IsIncluded)
                    && result.Inputs.Select(i => (i.Key, i.Name)).SequenceEqual(first.Inputs.Select(i => (i.Key, i.Name))))
                    return result;
                return result with
                {
                    SynthesisedLet = formula,
                    NameClashes = new Dictionary<string, string> { [""] = NameMarks.UnreadReason }
                };
            }

            // An input whose text can't go where its name is stays an input; a new name that is
            // taken gives way to the old one. Then it's all done again (#621).
            var putBack = taken.PutBackBy != null;
            var row = rows.FirstOrDefault(r => putBack
                ? r.Row.Key == taken.PutBackBy
                : r.IsIncluded && FormulaScopes.NameEquals(r.Row.Name, taken.Name))?.Row;
            if (row == null || (putBack ? kept : clashes).ContainsKey(row.Key))
            {
                clashes[row?.Key ?? ""] = NameMarks.ClashReason(taken.Name);
                return result with { SynthesisedLet = formula };
            }

            if (putBack) kept[row.Key] = NameMarks.KeptReason(row.Name, taken);
            else clashes[row.Key] = NameMarks.ClashReason(row.Name);
            rowStates = rows
                .Select(r => r.Row.Key != row.Key ? new RefactorRowState(r.Row.Key, r.Row.Name, r.IsIncluded)
                    : new RefactorRowState(row.Key, putBack ? row.Name : "", true))
                .ToList();
        }
    }

    // ---------------- non-LET path ----------------

    private static (RefactorResult Result, IReadOnlyList<MaterialisedRow> Rows) RefactorNonLet(
        string formula,
        string activeSheet,
        IReadOnlyList<RefactorRowState>? rowStates,
        IWorkbookContext? context,
        NameMarks marks)
    {
        var extracted = CellRefExtractor.Extract(formula, activeSheet);
        var allRefs = CellRefExtractor.ExtractAll(formula, activeSheet);

        // Separate in-scope refs (always-input) from external refs (promotable).
        var inScopeRefs = new List<FormulaRef>();
        var externalRefs = new List<FormulaRef>();
        foreach (var fr in extracted)
            (fr.IsExternal ? externalRefs : inScopeRefs).Add(fr);

        var defaultInputRows = new List<RefactorInputRow>(inScopeRefs.Count);
        var nameIndex = 1;
        var words = new HashSet<string>(NameMarks.Words(formula), StringComparer.OrdinalIgnoreCase);
        foreach (var fr in inScopeRefs)
        {
            defaultInputRows.Add(new RefactorInputRow(
                BuildExtractedKey(fr, activeSheet),
                fr,
                AllocateAutoName(ref nameIndex, words),
                fr.DisplayAddress(activeSheet),
                RefactorRowOrigin.Extracted));
        }

        // Default promotables: external refs found anywhere in the
        // formula + workbook-named identifiers (non-LAMBDA) found in the
        // formula body.
        var defaultPromotables = BuildDefaultPromotables(
            new[] { formula },
            allRefs,
            activeSheet,
            context,
            ReadOnlyEmptySet<string>.Instance);

        var promotableLookup = BuildPromotableLookup(defaultPromotables, externalRefs, activeSheet);

        var (materialised, remainingPromotables) = MaterialiseRowStates(
            defaultInputRows,
            defaultPromotables,
            promotableLookup,
            rowStates,
            nameIndex,
            words);

        var keptRows = materialised.Where(r => r.IsIncluded).ToList();

        var rewrite = new Rewriting(
            activeSheet, marks, BuildFormulaRefLookup(keptRows, marks),
            new Dictionary<string, string>(),
            BuildPromotedNamedRangeSubstitutions(keptRows, marks),
            BuildPromotedLiteralSubstitutions(keptRows, marks));

        var synthesisedLet = BuildSynthesisedLet(
            formula, keptRows, Array.Empty<RefactorCalcBindingRow>(), null, rewrite, Array.Empty<string>());

        return (new RefactorResult(
            formula,
            keptRows.Select(r => r.Row).ToList(),
            Array.Empty<RefactorCalcBindingRow>(),
            synthesisedLet,
            remainingPromotables), materialised);
    }

    // ---------------- existing-LET path ----------------

    private static (RefactorResult Result, IReadOnlyList<MaterialisedRow> Rows) RefactorExistingLet(
        string formula,
        string activeSheet,
        IReadOnlyList<RefactorRowState>? rowStates,
        IWorkbookContext? context,
        NameMarks marks)
    {
        ParsedLet parsed;
        try
        {
            parsed = LetParser.Parse(formula);
        }
        catch (FormatException ex)
        {
            return (new RefactorResult(
                formula,
                Array.Empty<RefactorInputRow>(),
                Array.Empty<RefactorCalcBindingRow>(),
                formula,
                Array.Empty<RefactorPromotableRow>(),
                new RefactorDiagnostic(
                    RefactorDiagnosticKind.MalformedLet,
                    $"Refactor can't parse this LET: {ex.Message}")), Array.Empty<MaterialisedRow>());
        }

        var valueBindings = parsed.Bindings.Where(b => !b.IsCalculation).ToList();
        var calcBindings = parsed.Bindings.Where(b => b.IsCalculation).ToList();

        // Step 1 — merge duplicate value bindings (first occurrence wins).
        var merge = MergeValueBindings(parsed.Bindings, activeSheet);

        // Step 2 — walk calc binding RHSes and the body for new refs.
        //   Refs already represented by a kept value binding (matched via
        //   canonical FormulaRef) are skipped; everything else becomes an
        //   auto-named Extracted row. External refs are routed to the
        //   promotables list instead.
        var existingRefs = new HashSet<FormulaRef>();
        foreach (var survivor in merge.Survivors)
        {
            var fr = TryParseSingleRef(survivor.RhsText, activeSheet);
            if (fr != null) existingRefs.Add(fr);
        }

        var existingBindingNames = new HashSet<string>(
            parsed.Bindings.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);

        var usedNames = new HashSet<string>(existingBindingNames, StringComparer.OrdinalIgnoreCase);
        usedNames.UnionWith(NameMarks.Words(formula));

        var newRows = new List<RefactorInputRow>();
        var seenNew = new HashSet<FormulaRef>();
        var externalRefsFound = new List<FormulaRef>();
        var autoNameIndex = 1;

        foreach (var calc in calcBindings)
            ExtractNewRefs(
                calc.RhsText, activeSheet, existingRefs, seenNew, usedNames,
                ref autoNameIndex, newRows, externalRefsFound);
        ExtractNewRefs(
            parsed.Body, activeSheet, existingRefs, seenNew, usedNames,
            ref autoNameIndex, newRows, externalRefsFound);

        // For promotable counting we want EVERY occurrence (including
        // duplicates), so walk a second time without the dedupe filter.
        var allRefsInScope = new List<FormulaRef>();
        foreach (var calc in calcBindings)
            allRefsInScope.AddRange(CellRefExtractor.ExtractAll(calc.RhsText, activeSheet));
        allRefsInScope.AddRange(CellRefExtractor.ExtractAll(parsed.Body, activeSheet));

        var promotableScopes = new List<string>(calcBindings.Count + 1);
        foreach (var calc in calcBindings)
            promotableScopes.Add(calc.RhsText);
        promotableScopes.Add(parsed.Body);

        var defaultPromotables = BuildDefaultPromotables(
            promotableScopes, allRefsInScope, activeSheet, context, existingBindingNames);

        // Step 3 — build the existing-LET-value rows (in source order).
        var existingValueRows = new List<RefactorInputRow>(merge.Survivors.Count);
        foreach (var s in merge.Survivors)
        {
            merge.MergedFromBySurvivor.TryGetValue(s.Name, out var mergedFrom);
            existingValueRows.Add(new RefactorInputRow(
                BuildExistingLetKey(s.Name),
                TryParseSingleRef(s.RhsText, activeSheet),
                s.Name,
                s.RhsText,
                RefactorRowOrigin.ExistingLetValue,
                mergedFrom));
        }

        // Step 4 — combine defaults and apply rowStates (rename / include /
        // order / promote).
        var defaultRows = existingValueRows.Concat(newRows).ToList();

        var promotableLookup = BuildPromotableLookup(
            defaultPromotables, externalRefsFound, activeSheet);

        var (materialised, remainingPromotables) = MaterialiseRowStates(
            defaultRows,
            defaultPromotables,
            promotableLookup,
            rowStates,
            autoNameIndex,
            usedNames);

        // Step 5 — assemble the rewrite maps and synthesise.
        var keptRows = materialised.Where(r => r.IsIncluded).ToList();

        var inputText = new Dictionary<string, string>(StringComparer.Ordinal);
        var rewrite = new Rewriting(
            activeSheet, marks, BuildFormulaRefLookup(keptRows, marks),
            BuildIdentifierSubstitutions(parsed.Bindings, merge, materialised, marks, inputText),
            BuildPromotedNamedRangeSubstitutions(keptRows, marks),
            BuildPromotedLiteralSubstitutions(keptRows, marks));

        // Each step sees the names bound before it.
        var rewrittenCalcs = new List<RefactorCalcBindingRow>(calcBindings.Count);
        var before = new List<string>();
        foreach (var b in parsed.Bindings)
        {
            if (b.IsCalculation) rewrittenCalcs.Add(new RefactorCalcBindingRow(b.Name, rewrite.Text(b.RhsText, before)));
            before.Add(b.Name);
        }

        var synthesisedLet = BuildSynthesisedLet(
            formula, keptRows, rewrittenCalcs, parsed.Body, rewrite, before, inputText);

        return (new RefactorResult(
            formula,
            keptRows.Select(r => r.Row).ToList(),
            rewrittenCalcs,
            synthesisedLet,
            remainingPromotables), materialised);
    }

    private static MergeResult MergeValueBindings(
        IReadOnlyList<LetBinding> bindings,
        string activeSheet)
    {
        var survivors = new List<LetBinding>();
        var survivorByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var survivorByKey = new Dictionary<string, LetBinding>(StringComparer.Ordinal);
        var mergedFrom = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var vb in bindings)
        {
            // rate is the defined name until the LET binds a rate of its own.
            var canon = (before.Contains(vb.RhsText.Trim()) ? "own " : "") + CanonicalRhsKey(vb.RhsText, activeSheet);
            before.Add(vb.Name);
            if (vb.IsCalculation) continue;

            if (survivorByKey.TryGetValue(canon, out var existing))
            {
                survivorByName[vb.Name] = existing.Name;
                if (!mergedFrom.TryGetValue(existing.Name, out var list))
                {
                    list = [];
                    mergedFrom[existing.Name] = list;
                }

                list.Add(vb.Name);
            }
            else
            {
                survivors.Add(vb);
                survivorByName[vb.Name] = vb.Name;
                survivorByKey[canon] = vb;
            }
        }

        return new MergeResult(
            survivors,
            survivorByName,
            mergedFrom.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<string>)kv.Value,
                StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Canonical key for value-binding merge. A single-ref RHS canonicalises
    ///     to its <see cref="FormulaRef" />'s sheet-qualified display form
    ///     (so <c>A1</c> and <c>$A$1</c> and <c>Sheet1!A1</c> on Sheet1 all
    ///     collapse); anything else falls back to the trimmed literal text
    ///     (numeric / string / boolean / bare identifier RHSes compare by
    ///     value via string equality after trim).
    /// </summary>
    private static string CanonicalRhsKey(string rhsText, string activeSheet)
    {
        var fr = TryParseSingleRef(rhsText, activeSheet);
        if (fr != null)
            return "ref:" + BuildExtractedKey(fr, activeSheet);
        return "lit:" + rhsText.Trim();
    }

    // ---------------- identifier substitutions ----------------

    /// <summary>
    ///     Builds the <c>originalName → replacement</c> map applied to calc
    ///     bindings and the body. Three sources feed it:
    ///     <list type="bullet">
    ///         <item>
    ///             Merge survivors that were dropped by the user: the
    ///             original RHS text replaces every reference to the
    ///             survivor's original name (and to each merged-away
    ///             name).
    ///         </item>
    ///         <item>
    ///             Merge survivors that were kept but renamed: the new name
    ///             replaces every reference to the original name and to
    ///             each merged-away name.
    ///         </item>
    ///         <item>
    ///             Merge survivors that were kept with their original name:
    ///             references to merged-away names are rewritten to the
    ///             survivor's name; references to the survivor only get
    ///             their mark.
    ///         </item>
    ///     </list>
    ///     A binding's text may be an earlier one's name (<c>LET(a, 5, b, a, …)</c>), so it is
    ///     rewritten too: <paramref name="inputText" /> gets each row's, by key.
    /// </summary>
    private static Dictionary<string, string> BuildIdentifierSubstitutions(
        IReadOnlyList<LetBinding> bindings,
        MergeResult merge,
        IReadOnlyList<MaterialisedRow> finalRows,
        NameMarks marks,
        Dictionary<string, string> inputText)
    {
        var rowByKey = finalRows.ToDictionary(r => r.Row.Key, StringComparer.Ordinal);
        var subs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var before = new List<string>();
        foreach (var b in bindings)
        {
            if (!b.IsCalculation)
            {
                var survivor = rowByKey[BuildExistingLetKey(merge.SurvivorByOriginalName[b.Name])];
                var key = survivor.Row.Key;
                if (!inputText.ContainsKey(key))
                    inputText[key] = RewriteIdentifiers(
                        survivor.Row.Rhs, before, subs, null, marks, survivor.IsIncluded ? null : key, markAll: true);
                subs[b.Name] = survivor.IsIncluded ? marks.Add(survivor.Row.Name, isRow: true) : inputText[key];
            }

            before.Add(b.Name);
        }

        return subs;
    }

    /// <summary>
    ///     Builds the identifier → binding-name subs for promoted named
    ///     ranges among <paramref name="keptRows" />. Promoted external
    ///     refs aren't included here — they ride the FormulaRef rewrite
    ///     path via <see cref="BuildFormulaRefLookup" />.
    /// </summary>
    private static Dictionary<string, string> BuildPromotedNamedRangeSubstitutions(
        IReadOnlyList<MaterialisedRow> keptRows,
        NameMarks marks)
    {
        var subs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in keptRows)
        {
            if (r.Row.Origin != RefactorRowOrigin.PromotedNamedRange) continue;
            // RHS for a promoted named range is the identifier itself.
            subs[r.Row.Rhs] = marks.Add(r.Row.Name, isRow: true);
        }

        return subs;
    }

    /// <summary>
    ///     Builds the literal-value → binding-name subs for promoted literals
    ///     among <paramref name="keptRows" />. The key is the parsed-value
    ///     key (so every occurrence of the value rewrites, regardless of
    ///     spelling) — re-derived from the row's RHS (the original token
    ///     text) by re-tokenising it.
    /// </summary>
    private static Dictionary<string, string> BuildPromotedLiteralSubstitutions(
        IReadOnlyList<MaterialisedRow> keptRows,
        NameMarks marks)
    {
        var subs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in keptRows)
        {
            if (r.Row.Origin != RefactorRowOrigin.PromotedLiteral) continue;
            var key = LiteralValueKeyOf(r.Row.Rhs);
            if (key != null)
                subs[key] = marks.Add(r.Row.Name, isRow: true);
        }

        return subs;
    }

    // ---------------- ref extraction (calc bindings + body) ----------------

    private static void ExtractNewRefs(
        string text,
        string activeSheet,
        HashSet<FormulaRef> existingRefs,
        HashSet<FormulaRef> seenNew,
        HashSet<string> usedNames,
        ref int autoNameIndex,
        List<RefactorInputRow> sink,
        List<FormulaRef> externalSink)
    {
        foreach (var fr in CellRefExtractor.Extract(text, activeSheet))
        {
            if (fr.IsExternal)
            {
                externalSink.Add(fr);
                continue;
            }

            if (existingRefs.Contains(fr)) continue;
            if (!seenNew.Add(fr)) continue;

            string name;
            while (true)
            {
                name = "input" + autoNameIndex;
                autoNameIndex++;
                if (!usedNames.Contains(name))
                    break;
            }

            usedNames.Add(name);

            sink.Add(new RefactorInputRow(
                BuildExtractedKey(fr, activeSheet),
                fr,
                name,
                fr.DisplayAddress(activeSheet),
                RefactorRowOrigin.Extracted));
        }
    }

    // ---------------- promotable building & lookup ----------------

    /// <summary>
    ///     Builds the default-off promotable rows: external refs (deduped,
    ///     with occurrence counts) and workbook-name identifiers that
    ///     aren't LAMBDA names and aren't masked by an existing LET
    ///     binding name.
    /// </summary>
    private static List<RefactorPromotableRow> BuildDefaultPromotables(
        IReadOnlyList<string> identifierScopes,
        IReadOnlyList<FormulaRef> allRefs,
        string activeSheet,
        IWorkbookContext? context,
        ISet<string> excludeBindingNames)
    {
        var promotables = new List<RefactorPromotableRow>();

        // External refs — first-occurrence order, count all matches.
        var externalCounts = new Dictionary<string, (FormulaRef Ref, int Count)>(StringComparer.Ordinal);
        var externalOrder = new List<string>();
        foreach (var fr in allRefs)
        {
            if (!fr.IsExternal) continue;
            var key = BuildExternalRefKey(fr, activeSheet);
            if (externalCounts.TryGetValue(key, out var existing))
                externalCounts[key] = (existing.Ref, existing.Count + 1);
            else
            {
                externalCounts[key] = (fr, 1);
                externalOrder.Add(key);
            }
        }

        foreach (var key in externalOrder)
        {
            var (fr, count) = externalCounts[key];
            promotables.Add(new RefactorPromotableRow(
                key,
                RefactorPromotableKind.ExternalRef,
                fr.DisplayAddress(activeSheet),
                count));
        }

        // Named-range candidates — only when a workbook context supplies
        // names. First-occurrence-spelling wins for display; dedupe is
        // case-insensitive (Excel name resolution is case-insensitive).
        if (context is { WorkbookNames.Count: > 0 })
        {
            var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var nameOrder = new List<string>(); // canonical (first-found) spellings

            foreach (var scope in identifierScopes)
                foreach (var identifier in WalkCandidateIdentifiers(scope))
                {
                    if (excludeBindingNames.Contains(identifier)) continue;
                    if (!context.WorkbookNames.TryGetValue(identifier, out var refersTo)) continue;
                    if (LambdaSignatureParser.IsLambdaFormula(refersTo)) continue;

                    if (!nameCounts.ContainsKey(identifier))
                        nameOrder.Add(identifier);

                    nameCounts[identifier] = nameCounts.TryGetValue(identifier, out var c) ? c + 1 : 1;
                }

            foreach (var spelling in nameOrder)
                promotables.Add(new RefactorPromotableRow(
                    BuildNamedRangeKey(spelling),
                    RefactorPromotableKind.NamedRange,
                    spelling,
                    nameCounts[spelling]));
        }

        // Literals — numeric / string / boolean, deduped by parsed value
        // (not spelling, so `0.20` and `0.2` collapse). First occurrence's
        // text and position win for display + order. Independent of the
        // workbook context: literals are purely textual.
        var litCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var litFirstText = new Dictionary<string, string>(StringComparer.Ordinal);
        var litOrder = new List<string>(); // value keys, first-seen order
        foreach (var scope in identifierScopes)
            foreach (var tok in WalkLiterals(scope))
            {
                if (!litCounts.ContainsKey(tok.ValueKey))
                {
                    litOrder.Add(tok.ValueKey);
                    litFirstText[tok.ValueKey] = tok.Text;
                }

                litCounts[tok.ValueKey] = litCounts.TryGetValue(tok.ValueKey, out var c) ? c + 1 : 1;
            }

        foreach (var vk in litOrder)
            promotables.Add(new RefactorPromotableRow(
                BuildLiteralKey(vk),
                RefactorPromotableKind.Literal,
                litFirstText[vk],
                litCounts[vk]));

        return promotables;
    }

    /// <summary>
    ///     Walks <paramref name="text" /> for bare-identifier tokens that
    ///     aren't immediately followed by '(' (function call) or '!'
    ///     (sheet qualifier). String literals and single-quoted sheet/
    ///     workbook qualifiers are skipped wholesale.
    /// </summary>
    private static IEnumerable<string> WalkCandidateIdentifiers(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;

        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '"')
            {
                i = SkipString(text, i);
                continue;
            }

            if (text[i] == '\'')
            {
                i = SkipSingleQuoted(text, i);
                continue;
            }

            var nextQuote = IndexOfAny(text, i, '"', '\'');
            var segEnd = nextQuote < 0 ? text.Length : nextQuote;
            var segment = text.Substring(i, segEnd - i);

            foreach (Match m in CandidateIdentifierPattern.Matches(segment))
                yield return m.Value;

            i = segEnd;
        }
    }

    /// <summary>
    ///     Lookup the materialiser uses to turn a promoted promotable's
    ///     key into an input row. External refs carry their FormulaRef so
    ///     <see cref="BuildFormulaRefLookup" /> can register them for
    ///     cell-ref rewriting; named ranges carry only their identifier
    ///     text (the RHS).
    /// </summary>
    private static Dictionary<string, PromotedInfo> BuildPromotableLookup(
        IReadOnlyList<RefactorPromotableRow> defaultPromotables,
        IReadOnlyList<FormulaRef> externalRefs,
        string activeSheet)
    {
        var byKey = new Dictionary<string, PromotedInfo>(StringComparer.Ordinal);
        foreach (var p in defaultPromotables)
            switch (p.Kind)
            {
                case RefactorPromotableKind.NamedRange:
                case RefactorPromotableKind.Literal:
                    byKey[p.Key] = new PromotedInfo(p, null);
                    break;
                case RefactorPromotableKind.ExternalRef:
                    var fr = externalRefs.FirstOrDefault(r => BuildExternalRefKey(r, activeSheet) == p.Key);
                    if (fr != null)
                        byKey[p.Key] = new PromotedInfo(p, fr);
                    break;
            }

        return byKey;
    }

    // ---------------- materialisation (rowState → kept rows) ----------------

    /// <summary>
    ///     Combines the engine-derived <paramref name="defaultInputRows" />
    ///     and <paramref name="defaultPromotables" /> with the dialog's
    ///     per-row state. Recognises three Key shapes in
    ///     <paramref name="rowStates" />:
    ///     <list type="bullet">
    ///         <item>
    ///             <c>ref:</c> (extracted cell ref) or <c>name:</c>
    ///             (existing-LET value binding) — already an input row;
    ///             update Name + Include.
    ///         </item>
    ///         <item>
    ///             <c>extref:</c> (promotable external ref) or
    ///             <c>named:</c> (promotable named range) — promotion;
    ///             materialise as an input row and remove from the
    ///             promotables list.
    ///         </item>
    ///     </list>
    ///     Promotable rows whose Key wasn't mentioned in rowStates remain
    ///     in the result's <see cref="RefactorResult.Promotables" />.
    /// </summary>
    private static (List<MaterialisedRow> Rows, List<RefactorPromotableRow> Promotables)
        MaterialiseRowStates(
            IReadOnlyList<RefactorInputRow> defaultInputRows,
            IReadOnlyList<RefactorPromotableRow> defaultPromotables,
            IReadOnlyDictionary<string, PromotedInfo> promotableLookup,
            IReadOnlyList<RefactorRowState>? rowStates,
            int nextAutoNameIndex,
            ISet<string> existingBindingNames)
    {
        if (rowStates is null)
        {
            return (
                defaultInputRows.Select(r => new MaterialisedRow(r, true)).ToList(),
                defaultPromotables.ToList());
        }

        var byInputKey = defaultInputRows.ToDictionary(r => r.Key, StringComparer.Ordinal);
        var ordered = new List<MaterialisedRow>(rowStates.Count);
        var consumedInputs = new HashSet<string>(StringComparer.Ordinal);
        var promotedKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rs in rowStates)
        {
            if (byInputKey.TryGetValue(rs.Key, out var inputRow))
            {
                consumedInputs.Add(rs.Key);
                // An empty name asks for the default again.
                var name = string.IsNullOrEmpty(rs.Name) ? inputRow.Name : rs.Name;
                ordered.Add(new MaterialisedRow(inputRow with { Name = name }, rs.Include));
                continue;
            }

            if (promotableLookup.TryGetValue(rs.Key, out var promotable))
            {
                promotedKeys.Add(rs.Key);
                var name = string.IsNullOrEmpty(rs.Name)
                    ? AllocateAutoName(ref nextAutoNameIndex, existingBindingNames)
                    : rs.Name;
                ordered.Add(new MaterialisedRow(
                    BuildPromotedInputRow(promotable, name),
                    rs.Include));
            }
            // Unknown key (stale dialog state from a prior formula) — skip
            // silently rather than throwing; the dialog round-trips fresh
            // engine output on every change so stale keys shouldn't reach
            // here in practice.
        }

        foreach (var row in defaultInputRows)
            if (!consumedInputs.Contains(row.Key))
                ordered.Add(new MaterialisedRow(row, true));

        var remainingPromotables = defaultPromotables
            .Where(p => !promotedKeys.Contains(p.Key))
            .ToList();

        return (ordered, remainingPromotables);
    }

    private static RefactorInputRow BuildPromotedInputRow(PromotedInfo info, string name)
    {
        switch (info.Row.Kind)
        {
            case RefactorPromotableKind.NamedRange:
                return new RefactorInputRow(
                    info.Row.Key,
                    null,
                    name,
                    info.Row.Token,
                    RefactorRowOrigin.PromotedNamedRange);
            case RefactorPromotableKind.ExternalRef:
                return new RefactorInputRow(
                    info.Row.Key,
                    info.ExternalSource,
                    name,
                    info.Row.Token,
                    RefactorRowOrigin.PromotedExternalRef);
            case RefactorPromotableKind.Literal:
                return new RefactorInputRow(
                    info.Row.Key,
                    null,
                    name,
                    info.Row.Token,
                    RefactorRowOrigin.PromotedLiteral);
            default:
                throw new InvalidOperationException(
                    $"Unknown promotable kind: {info.Row.Kind}");
        }
    }

    private static string AllocateAutoName(ref int autoNameIndex, ISet<string> usedNames)
    {
        while (true)
        {
            var name = "input" + autoNameIndex;
            autoNameIndex++;
            if (!usedNames.Contains(name))
                return name;
        }
    }

    // ---------------- rewrite & synthesis ----------------

    private static IReadOnlyDictionary<FormulaRef, string> BuildFormulaRefLookup(
        IReadOnlyList<MaterialisedRow> keptRows,
        NameMarks marks)
    {
        var dict = new Dictionary<FormulaRef, string>();
        foreach (var r in keptRows)
            if (r.Row.Source is { } src)
                dict[src] = marks.Add(r.Row.Name, isRow: true);
        return dict;
    }

    /// <summary>What goes in place of what, in the steps and the body.</summary>
    /// <param name="Own">By the name of an input the LET already had.</param>
    /// <param name="Outside">By a promoted defined name.</param>
    /// <param name="Literals">By a promoted literal's value key.</param>
    private sealed record Rewriting(
        string ActiveSheet,
        NameMarks Marks,
        IReadOnlyDictionary<FormulaRef, string> Refs,
        IReadOnlyDictionary<string, string> Own,
        IReadOnlyDictionary<string, string> Outside,
        IReadOnlyDictionary<string, string> Literals)
    {
        /// <summary>
        ///     Runs, in order: the cell-ref rewrite (replacing in-scope
        ///     <see cref="FormulaRef" />s with their kept binding names), the
        ///     identifier rewrite (renaming merged-away binding names, inlining
        ///     the RHS of dropped existing-LET value bindings, or swapping a
        ///     promoted named range's identifier for its binding name), and
        ///     finally the literal rewrite (swapping promoted numeric / string /
        ///     boolean literals for their binding name). Literals run last so
        ///     the earlier passes — which skip string contents — never see a
        ///     promoted-string binding name as a candidate identifier.
        /// </summary>
        /// <param name="text">A step's value, or the body.</param>
        /// <param name="before">The LET's names it can read.</param>
        public string Text(string text, IReadOnlyCollection<string> before)
        {
            if (Refs.Count > 0) text = CellRefExtractor.Rewrite(text, ActiveSheet, Refs);
            if (Own.Count + Outside.Count > 0) text = RewriteIdentifiers(text, before, Own, Outside, Marks);
            return Literals.Count > 0 ? RewriteLiterals(text, Literals) : text;
        }
    }

    /// <summary>
    ///     Replaces the names in <paramref name="text" /> that read one of the LET's own inputs
    ///     (<paramref name="own" />) or a promoted defined name (<paramref name="outside" />). A
    ///     LAMBDA parameter or an inner LET's name of the same spelling is neither (#621), and a
    ///     name with a mark has been put there already.
    /// </summary>
    /// <param name="before">The LET's names in scope.</param>
    /// <param name="putBackBy">The dropped row whose text this is, for the marks.</param>
    /// <param name="markAll">Mark the names that stay as well: the text goes somewhere else.</param>
    private static string RewriteIdentifiers(
        string text,
        IReadOnlyCollection<string> before,
        IReadOnlyDictionary<string, string> own,
        IReadOnlyDictionary<string, string>? outside,
        NameMarks marks,
        string? putBackBy = null,
        bool markAll = false)
    {
        var plain = marks.Blank(text);
        var head = before.Count == 0 ? "" : "LET(" + string.Concat(before.Select(n => n + ",0,"));
        var scopes = FormulaScopes.TryAnalyze(head + plain + (head.Length == 0 ? "" : ")"));
        if (scopes == null) return RewriteWords(text, own, outside);

        var uses = scopes.Uses.ToDictionary(u => u.Token.Start - head.Length);
        var written = new HashSet<int>(scopes.Bindings.Select(b => b.NameStart - head.Length));
        var sb = new StringBuilder(text.Length);
        var copied = 0;
        foreach (var token in FormulaParser.Tokenize(plain))
        {
            if (token.Type != FormulaTokenType.Name || !FormulaScopes.IsPlainName(token.Text)
                || written.Contains(token.Start) || (token.Start > 0 && marks.IsMark(text[token.Start - 1])))
                continue;

            uses.TryGetValue(token.Start, out var use);
            var isOwn = use?.Binding != null && use.Binding.NameStart < head.Length;
            if (use?.Binding != null && !isOwn) continue;

            if (!(isOwn ? own : outside ?? own).TryGetValue(token.Text, out var replacement) || (!isOwn && outside == null))
            {
                if (!markAll) continue;
                replacement = marks.Add(token.Text, isOwn, putBackBy);
            }

            sb.Append(text, copied, token.Start - copied).Append(replacement);
            copied = token.End;
        }

        return sb.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>The same by spelling alone, for text that can't be parsed.</summary>
    private static string RewriteWords(
        string text,
        IReadOnlyDictionary<string, string> own,
        IReadOnlyDictionary<string, string>? outside)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '"' || text[i] == '\'')
            {
                // A string, or a quoted sheet name: copied as it is.
                var end = text[i] == '"' ? SkipString(text, i) : SkipSingleQuoted(text, i);
                sb.Append(text, i, end - i);
                i = end;
                continue;
            }

            var nextQuote = IndexOfAny(text, i, '"', '\'');
            var segEnd = nextQuote < 0 ? text.Length : nextQuote;
            sb.Append(IdentifierTokenPattern.Replace(text.Substring(i, segEnd - i), m =>
                own.TryGetValue(m.Value, out var replacement)
                || (outside != null && outside.TryGetValue(m.Value, out replacement)) ? replacement : m.Value));
            i = segEnd;
        }

        return sb.ToString();
    }

    /// <summary>
    ///     Walks <paramref name="text" /> left-to-right yielding every
    ///     numeric / string / boolean literal occurrence in source order.
    ///     Cell-ref tokens are pre-masked (via
    ///     <see cref="CellRefExtractor.MatchSpans" />) so the row digits of
    ///     <c>A1</c> aren't surfaced as a numeric literal; single-quoted
    ///     sheet / workbook qualifiers are skipped wholesale. String
    ///     literals are recognised directly (with embedded <c>""</c>
    ///     un-escaped for the value key).
    /// </summary>
    private static IEnumerable<LiteralToken> WalkLiterals(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;

        var masked = BuildCellRefMask(text);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];

            if (c == '"')
            {
                var end = SkipString(text, i);
                // Only a properly-closed string is a literal; an unterminated
                // quote (malformed formula) is skipped, not promoted.
                if (end - i >= 2 && text[end - 1] == '"')
                {
                    var original = text.Substring(i, end - i);
                    yield return new LiteralToken(
                        i, end - i, original, "str:" + UnescapeString(original));
                }

                i = end;
                continue;
            }

            if (c == '\'')
            {
                i = SkipSingleQuoted(text, i);
                continue;
            }

            if (masked[i])
            {
                i++;
                continue;
            }

            var numeric = NumericLiteralPattern.Match(text, i);
            if (numeric.Success && numeric.Index == i
                                && !SpanTouchesMask(masked, i, numeric.Length)
                                && double.TryParse(
                                    numeric.Value,
                                    NumberStyles.Float,
                                    CultureInfo.InvariantCulture,
                                    out var val))
            {
                yield return new LiteralToken(
                    i, numeric.Length, numeric.Value,
                    "num:" + val.ToString("R", CultureInfo.InvariantCulture));
                i += numeric.Length;
                continue;
            }

            var boolean = BooleanLiteralPattern.Match(text, i);
            if (boolean.Success && boolean.Index == i
                                && !SpanTouchesMask(masked, i, boolean.Length))
            {
                var isTrue = string.Equals(boolean.Value, "TRUE", StringComparison.OrdinalIgnoreCase);
                yield return new LiteralToken(
                    i, boolean.Length, boolean.Value, "bool:" + (isTrue ? "true" : "false"));
                i += boolean.Length;
                continue;
            }

            i++;
        }
    }

    /// <summary>
    ///     Rewrites promoted literals to their binding names. Each
    ///     occurrence whose value key is in <paramref name="subs" /> is
    ///     replaced; everything else (including un-promoted literals) is
    ///     left verbatim. Runs after the cell-ref and identifier passes;
    ///     it re-derives the cell-ref mask from the text it's handed, so
    ///     it's order-independent.
    /// </summary>
    private static string RewriteLiterals(
        string text, IReadOnlyDictionary<string, string> subs)
    {
        if (string.IsNullOrEmpty(text) || subs.Count == 0) return text;

        var sb = new StringBuilder(text.Length);
        var pos = 0;
        foreach (var tok in WalkLiterals(text))
        {
            if (!subs.TryGetValue(tok.ValueKey, out var name)) continue;
            sb.Append(text, pos, tok.Start - pos);
            sb.Append(name);
            pos = tok.Start + tok.Length;
        }

        sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
    }

    /// <summary>
    ///     Re-tokenises a promoted literal row's RHS (its original token
    ///     text) back to the value key used in the substitution map.
    ///     Returns null when the text isn't a recognisable literal (which
    ///     shouldn't happen for a row the engine itself materialised).
    /// </summary>
    private static string? LiteralValueKeyOf(string token)
    {
        foreach (var t in WalkLiterals(token))
            return t.ValueKey;
        return null;
    }

    private static bool[] BuildCellRefMask(string text)
    {
        var mask = new bool[text.Length];
        foreach (var (start, end) in CellRefExtractor.MatchSpans(text))
            for (var k = start; k < end && k < mask.Length; k++)
                mask[k] = true;
        return mask;
    }

    private static bool SpanTouchesMask(bool[] mask, int start, int length)
    {
        for (var k = start; k < start + length && k < mask.Length; k++)
            if (mask[k])
                return true;
        return false;
    }

    /// <summary>
    ///     Strips the surrounding double quotes from a string literal and
    ///     un-escapes embedded <c>""</c> to a single <c>"</c>, giving the
    ///     value used for dedupe.
    /// </summary>
    private static string UnescapeString(string quoted)
    {
        if (quoted.Length < 2) return quoted;
        return quoted.Substring(1, quoted.Length - 2).Replace("\"\"", "\"");
    }

    private static int IndexOfAny(string text, int start, char a, char b)
    {
        for (var i = start; i < text.Length; i++)
            if (text[i] == a || text[i] == b)
                return i;
        return -1;
    }

    private static int SkipString(string text, int openQuoteIndex)
    {
        var i = openQuoteIndex + 1;
        while (i < text.Length)
        {
            if (text[i] == '"')
            {
                if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        return text.Length;
    }

    private static int SkipSingleQuoted(string text, int openQuoteIndex)
    {
        var i = openQuoteIndex + 1;
        while (i < text.Length)
        {
            if (text[i] == '\'')
            {
                if (i + 1 < text.Length && text[i + 1] == '\'')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        return text.Length;
    }

    // ---------------- LET synthesis ----------------

    /// <param name="body">An existing LET's body; null when the formula isn't a LET and is itself the body.</param>
    /// <param name="before">The LET's names the body can read.</param>
    /// <param name="inputText">An existing input's rewritten text, by row key.</param>
    private static string BuildSynthesisedLet(
        string originalFormula,
        IReadOnlyList<MaterialisedRow> keptInputs,
        IReadOnlyList<RefactorCalcBindingRow> rewrittenCalcs,
        string? body,
        Rewriting rewrite,
        IReadOnlyCollection<string> before,
        IReadOnlyDictionary<string, string>? inputText = null)
    {
        // No work to do — nothing extracted, promoted or merged.
        if (body == null && keptInputs.Count == 0)
            return originalFormula;

        // What follows an existing LET goes back as written: the LET's names don't reach it,
        // and its references stay inline (#605).
        var after = body != null ? LetParser.TextAfterLet(originalFormula) : "";
        var bodyText = rewrite.Text(body ?? StripLeadingEquals(originalFormula), before);

        // An existing LET with zero kept inputs AND zero calc bindings
        // collapses to its body — the dialog still synthesises a valid
        // formula so the user can save (matches PR 1's "all dropped"
        // behaviour).
        if (keptInputs.Count == 0 && rewrittenCalcs.Count == 0)
            return after.Length == 0 ? "=" + bodyText : "=(" + bodyText + ")" + after;

        // Promoted names and references read what they say from outside the LET.
        string InputText(RefactorInputRow row) => inputText != null && inputText.TryGetValue(row.Key, out var text)
            ? text
            : row.Origin == RefactorRowOrigin.PromotedNamedRange ? rewrite.Marks.Add(row.Rhs, isRow: false) : row.Rhs;

        var bindings = keptInputs
            .Select(r => (r.Row.Name, Value: InputText(r.Row)))
            .Concat(rewrittenCalcs.Select(c => (c.Name, c.RewrittenRhs)))
            .ToList();

        var sb = new StringBuilder();
        sb.Append('=');
        FormulaFormatter.AppendLet(sb, 0, bindings, bodyText);
        return sb.Append(after).ToString();
    }

    // ---------------- keys & helpers ----------------

    private static string BuildExtractedKey(FormulaRef fr, string activeSheet)
    {
        // DisplayAddress with the active sheet as host is unique per
        // FormulaRef (spill suffix and range tail included), so it doubles
        // as a stable string key the dialog can echo back via RefactorRowState.
        return "ref:" + fr.DisplayAddress(activeSheet);
    }

    private static string BuildExistingLetKey(string bindingName)
    {
        return "name:" + bindingName;
    }

    private static string BuildExternalRefKey(FormulaRef fr, string activeSheet)
    {
        return "extref:" + fr.DisplayAddress(activeSheet);
    }

    private static string BuildNamedRangeKey(string identifier)
    {
        return "named:" + identifier;
    }

    private static string BuildLiteralKey(string valueKey)
    {
        return "lit:" + valueKey;
    }

    /// <summary>
    ///     If <paramref name="rhsText" /> consists of exactly one cell-shaped
    ///     ref (single cell, range, or spill — optionally sheet- or
    ///     workbook-qualified) and nothing else, returns that ref;
    ///     otherwise null. Used to decide whether a value binding's RHS
    ///     can be merged by canonical FormulaRef (vs literal-string fallback)
    ///     and to populate <see cref="RefactorInputRow.Source" />.
    /// </summary>
    private static FormulaRef? TryParseSingleRef(string rhsText, string activeSheet)
    {
        if (string.IsNullOrWhiteSpace(rhsText)) return null;
        var refs = CellRefExtractor.Extract(rhsText, activeSheet);
        if (refs.Count != 1) return null;
        // Verify the RHS is JUST that ref (no surrounding tokens or
        // operators) by rewriting it to a sentinel and checking the
        // remainder is whitespace.
        var sentinel = "";
        var probe = CellRefExtractor.Rewrite(
            rhsText, activeSheet, new Dictionary<FormulaRef, string> { [refs[0]] = sentinel });
        return probe.Trim() == sentinel ? refs[0] : null;
    }

    private static string StripLeadingEquals(string formula)
    {
        var trimmed = formula.TrimStart();
        return trimmed.StartsWith("=", StringComparison.Ordinal) ? trimmed[1..] : trimmed;
    }

    private sealed record PromotedInfo(RefactorPromotableRow Row, FormulaRef? ExternalSource);

    // ---------------- literal tokenizer & rewrite (PR 4) ----------------

    /// <summary>
    ///     One literal occurrence found by <see cref="WalkLiterals" />:
    ///     its <see cref="Start" /> / <see cref="Length" /> within the
    ///     scanned text, the original <see cref="Text" /> (preserving
    ///     spelling), and a value-based <see cref="ValueKey" /> used to
    ///     dedupe occurrences and to look up promotion substitutions
    ///     (so <c>0.20</c> and <c>0.2</c> share a key).
    /// </summary>
    private readonly record struct LiteralToken(
        int Start,
        int Length,
        string Text,
        string ValueKey);

    // ---------------- merge ----------------

    private record MergeResult(
        IReadOnlyList<LetBinding> Survivors,
        IReadOnlyDictionary<string, string> SurvivorByOriginalName,
        IReadOnlyDictionary<string, IReadOnlyList<string>> MergedFromBySurvivor);

    // ---------------- rowState materialisation ----------------

    /// <summary>
    ///     Pairs each engine-derived <see cref="RefactorInputRow" /> with
    ///     the dialog's user-edited state. Captures the row's "current"
    ///     Name and <see cref="IsIncluded" /> flag so the
    ///     rewrite + synthesis passes can read them without re-keying
    ///     against the input rowStates dictionary.
    /// </summary>
    private sealed record MaterialisedRow(RefactorInputRow Row, bool IsIncluded);

    /// <summary>
    ///     A tiny immutable empty-set sentinel used in the non-LET path
    ///     where there are no existing binding names to exclude. Saves an
    ///     allocation per call without changing semantics.
    /// </summary>
    private sealed class ReadOnlyEmptySet<T> : ISet<T>
    {
        public static readonly ReadOnlyEmptySet<T> Instance = new();

        public IEnumerator<T> GetEnumerator()
        {
            yield break;
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        public int Count => 0;
        public bool IsReadOnly => true;

        public bool Contains(T item)
        {
            return false;
        }

        public void CopyTo(T[] array, int arrayIndex)
        {
        }

        public bool Add(T item)
        {
            throw new NotSupportedException();
        }

        void ICollection<T>.Add(T item)
        {
            throw new NotSupportedException();
        }

        public void Clear()
        {
            throw new NotSupportedException();
        }

        public bool Remove(T item)
        {
            throw new NotSupportedException();
        }

        public void ExceptWith(IEnumerable<T> other)
        {
            throw new NotSupportedException();
        }

        public void IntersectWith(IEnumerable<T> other)
        {
            throw new NotSupportedException();
        }

        public bool IsProperSubsetOf(IEnumerable<T> other)
        {
            return other.Any();
        }

        public bool IsProperSupersetOf(IEnumerable<T> other)
        {
            return false;
        }

        public bool IsSubsetOf(IEnumerable<T> other)
        {
            return true;
        }

        public bool IsSupersetOf(IEnumerable<T> other)
        {
            return !other.Any();
        }

        public bool Overlaps(IEnumerable<T> other)
        {
            return false;
        }

        public bool SetEquals(IEnumerable<T> other)
        {
            return !other.Any();
        }

        public void SymmetricExceptWith(IEnumerable<T> other)
        {
            throw new NotSupportedException();
        }

        public void UnionWith(IEnumerable<T> other)
        {
            throw new NotSupportedException();
        }
    }
}