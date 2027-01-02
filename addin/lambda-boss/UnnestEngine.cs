using System.Globalization;
using System.Text;

namespace LambdaBoss;

/// <summary>
///     Spec 0009 — the <c>/Unnest</c> decomposition engine (non-LET path). Takes
///     a nested formula, parses it into an expression tree via
///     <see cref="FormulaParser" />, and explodes each function-call and binary-
///     operator node (other than the root) into a named, leaf-first <c>=LET(...)</c>
///     step. The root stays as the LET body with its child references rewritten
///     to step names.
///
///     <para>
///     When the active cell's formula is <em>already</em> a <c>=LET(...)</c>
///     (issue #273), the engine takes a second path: <see cref="LetParser" />
///     splits the top-level bindings, and each <em>calculation</em> binding
///     itself becomes a toggleable step row keyed by its existing name
///     (issue #285) — so a fully-unnested LET is decomposed in <em>reverse</em>:
///     un-including a binding inlines its RHS into every downstream reference
///     (the cross-scope analogue of node-identity inlining, see
///     <see cref="Render" />), and toggling them all off collapses the LET back
///     into a single nested expression. Any <em>further</em> nesting inside a
///     calc binding's RHS (or the body) still explodes into its own sub-step,
///     inserted immediately before the binding (or body) it came from. Existing
///     <em>value</em> bindings are left untouched (they're already inputs —
///     hoisting their leaves is <c>/Refactor</c>'s job), and every existing
///     binding name is reserved so an auto-named sub-step never collides with
///     one. While a binding is included it stays a single <em>shared</em>
///     binding; only deliberately un-including it duplicates its RHS at each use
///     site (no CSE, matching the non-LET path). The default state (all bindings
///     included, nothing further to explode, no renames) returns the LET
///     verbatim — a true no-op. A malformed LET (<see cref="LetParser" /> throws)
///     is refused via <see cref="UnnestDiagnosticKind.MalformedLet" />; a calc
///     binding or body that the expression parser can't read is kept verbatim
///     (no steps).
///     </para>
///
///     Reference operators (range <c>:</c> and intersection
///     <c>space</c>) are treated as leaves, never steps — matching the parser's
///     "ranges are non-steps" rule. Unary expressions and postfix <c>%</c>/<c>#</c>
///     also stay inline. A name-binding construct (a <c>LAMBDA(...)</c> or a
///     nested <c>LET(...)</c>) is <em>opaque</em>: its body binds names that
///     exist only inside it, so the engine never descends into it nor emits it
///     as a step — hoisting a sub-expression out of that scope would leave the
///     bound names unbound (issue #278). Decomposing inside a lambda via a
///     scoped nested LET is a future enhancement (issue #279).
///
///     <para>
///     The decomposition is maximally granular by default; the dialog's per-row
///     Include toggle collapses a step back into its parent. Inlining and child
///     re-parenting fall out of the recursive renderer for free: a node renders
///     to its step name only when it is an <em>included</em> step and not the
///     node currently being rendered as its own RHS — so un-including a step
///     causes its parent to render through it, and that node's own included
///     children surface as names one level up.
///     </para>
///
///     <para>
///     Re-spacing is canonical (<c>, </c> between arguments, spaces around
///     arithmetic / concat / comparison operators, none around <c>:</c>) but no
///     parentheses are ever synthesised: all source grouping survives as
///     <see cref="ParenNode" />s in the tree, and substituting an atomic step
///     name for a subtree never lowers precedence, so the rewrite is always
///     structurally safe. A successful synthesis round-trips through
///     <see cref="LetParser" />.
///     </para>
/// </summary>
public static class UnnestEngine
{
    /// <summary>
    ///     Runs the initial decomposition over <paramref name="formula" />. Every
    ///     step is auto-named and included. <paramref name="definedNames" /> is
    ///     the workbook's defined-name catalogue the auto-namer avoids colliding
    ///     with (pass null when there are none to consider, e.g. unit tests).
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="formula" /> is null.</exception>
    public static UnnestResult Unnest(
        string formula,
        IReadOnlyCollection<string>? definedNames = null)
    {
        if (formula is null) throw new ArgumentNullException(nameof(formula));
        return Decompose(formula, null, definedNames);
    }

    /// <summary>
    ///     Re-runs the decomposition with the dialog's per-row state
    ///     (<paramref name="rowStates" />). Each step takes its name and Include
    ///     flag from the matching state by <see cref="UnnestRowState.Key" />;
    ///     rows with no state default to an auto name and included. Explicit
    ///     names are reserved before auto-naming the rest, so a user rename never
    ///     collides with an auto-allocated suffix.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="formula" /> or <paramref name="rowStates" /> is null.</exception>
    public static UnnestResult Recompute(
        string formula,
        IReadOnlyList<UnnestRowState> rowStates,
        IReadOnlyCollection<string>? definedNames = null)
    {
        if (formula is null) throw new ArgumentNullException(nameof(formula));
        if (rowStates is null) throw new ArgumentNullException(nameof(rowStates));
        return Decompose(formula, rowStates, definedNames);
    }

    private static UnnestResult Decompose(
        string formula,
        IReadOnlyList<UnnestRowState>? rowStates,
        IReadOnlyCollection<string>? definedNames)
    {
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        var clashes = new Dictionary<string, string>(StringComparer.Ordinal);
        while (true)
        {
            var result = DecomposeOnce(formula, rowStates, definedNames, out var taken);
            if (taken == null) return result with { Kept = kept, NameClashes = clashes };
            if (taken.Unread)
            {
                // As first shown, every step keeps its name and its place.
                var first = DecomposeOnce(formula, null, definedNames, out _);
                if (result.Steps.Select(s => (s.Key, s.Name, s.Include))
                    .SequenceEqual(first.Steps.Select(s => (s.Key, s.Name, s.Include))))
                    return result;
                return result with
                {
                    SynthesisedLet = formula, Body = null,
                    NameClashes = new Dictionary<string, string> { [""] = NameMarks.UnreadReason }
                };
            }

            // A step whose text can't go where its name is stays a step; a new name that is
            // taken gives way to the old one. Then it's all read again (#621).
            var step = result.Steps.FirstOrDefault(s => taken.PutBackBy != null
                ? s.Key == taken.PutBackBy
                : s.Include && FormulaScopes.NameEquals(s.Name, taken.Name));
            if (step == null || (taken.PutBackBy != null ? kept : clashes).ContainsKey(step.Key))
            {
                clashes[step?.Key ?? ""] = NameMarks.ClashReason(taken.Name);
                return result with { SynthesisedLet = formula, Body = null, Kept = kept, NameClashes = clashes };
            }

            if (taken.PutBackBy != null) kept[step.Key] = NameMarks.KeptReason(step.Name, taken);
            else clashes[step.Key] = NameMarks.ClashReason(step.Name);
            rowStates = result.Steps
                .Select(s => s.Key != step.Key ? new UnnestRowState(s.Key, s.Name, s.Include)
                    : new UnnestRowState(s.Key, taken.PutBackBy != null ? s.Name : "", true))
                .ToList();
        }
    }

    private static UnnestResult DecomposeOnce(
        string formula,
        IReadOnlyList<UnnestRowState>? rowStates,
        IReadOnlyCollection<string>? definedNames,
        out TakenName? taken)
    {
        // An existing =LET(...) is exploded binding-by-binding (issue #273);
        // everything else is a single nested expression.
        return LetParser.IsLetFormula(formula)
            ? DecomposeExistingLet(formula, rowStates, definedNames, out taken)
            : DecomposeNonLet(formula, rowStates, definedNames, out taken);
    }

    // ---------------- non-LET path ----------------

    private static UnnestResult DecomposeNonLet(
        string formula,
        IReadOnlyList<UnnestRowState>? rowStates,
        IReadOnlyCollection<string>? definedNames,
        out TakenName? taken)
    {
        taken = null;
        FormulaAst ast;
        try
        {
            ast = FormulaParser.Parse(formula);
        }
        catch (FormatException ex)
        {
            return new UnnestResult(
                formula,
                Array.Empty<UnnestStepRow>(),
                formula,
                new UnnestDiagnostic(
                    UnnestDiagnosticKind.MalformedFormula,
                    $"Unnest can't parse this formula: {ex.Message}"));
        }

        // Collect the step-candidate nodes leaf-first (post-order, root excluded).
        var candidates = new List<FormulaNode>();
        CollectSteps(ast.Root, isRoot: true, candidates);

        var used = new HashSet<string>(
            definedNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        used.UnionWith(NameMarks.Words(formula));
        var names = new LetNames(formula);
        names.Read(formula, ast.Root, Array.Empty<string>());
        var (nameOf, included, rows) = AssignAndRender(candidates, rowStates, used, names);

        var includedRows = rows.Where(r => r.Include).ToList();
        var body = Render(ast.Root, nameOf, included, isRoot: true, names);
        var synthesised = BuildLet(includedRows, body);
        rows = rows.Select(r => r with { Rhs = names.Marks.Clean(r.Rhs) }).ToList();
        if (includedRows.Count == 0) // No steps (or all inlined): a no-op rewrite.
            return new UnnestResult(formula, rows, formula, Body: formula.TrimStart().TrimStart('='));

        taken = names.Marks.FirstTaken(synthesised);
        return new UnnestResult(formula, rows, names.Marks.Clean(synthesised), Body: names.Marks.Clean(body));
    }

    // ---------------- existing-LET path (issue #273) ----------------

    /// <summary>
    ///     Decomposes an existing <c>=LET(...)</c> bidirectionally (issues #273,
    ///     #285). The LET is split into top-level bindings by
    ///     <see cref="LetParser" /> (a <see cref="FormatException" /> there is
    ///     refused via <see cref="UnnestDiagnosticKind.MalformedLet" />). Every
    ///     <em>calculation</em> binding becomes a toggleable step row under its
    ///     existing name, and any further nesting inside its RHS (or the body)
    ///     explodes into extra sub-step rows inserted just before it. Value
    ///     bindings, binding names, and binding order are preserved. The combined
    ///     step order — for each calc binding, its sub-steps leaf-first then the
    ///     binding itself, then the body's sub-steps — is fixed by the source, so
    ///     each step's key is stable across <see cref="Recompute" />.
    ///
    ///     <para>
    ///     Including a binding emits it (and a reference to it renders to its
    ///     name); un-including it inlines its RHS at every downstream reference
    ///     (see <see cref="Render" />'s cross-scope branch), and un-including all
    ///     of them collapses the LET to a single nested expression. When nothing
    ///     further is exploded and every binding is included with its original
    ///     name, the LET is returned verbatim — a true no-op (no cosmetic
    ///     re-spacing). A calc binding or body the expression parser can't read
    ///     is kept verbatim and contributes no steps.
    ///     </para>
    /// </summary>
    private static UnnestResult DecomposeExistingLet(
        string formula,
        IReadOnlyList<UnnestRowState>? rowStates,
        IReadOnlyCollection<string>? definedNames,
        out TakenName? taken)
    {
        taken = null;
        ParsedLet parsed;
        try
        {
            parsed = LetParser.Parse(formula);
        }
        catch (FormatException ex)
        {
            return new UnnestResult(
                formula,
                Array.Empty<UnnestStepRow>(),
                formula,
                new UnnestDiagnostic(
                    UnnestDiagnosticKind.MalformedLet,
                    $"Could not parse LET formula: {ex.Message}"));
        }

        var bindings = parsed.Bindings;

        // Build the ordered step list. EVERY binding becomes a toggleable
        // binding-step under its name — value bindings (inputs) too, so an input
        // can be inlined like any other step (issue #285 follow-up): for each
        // binding, its nested sub-steps (calc bindings only — leaf-first)
        // followed by the binding-step itself; then the body's sub-steps. An
        // unparseable binding contributes none and is kept verbatim. The order
        // is fully determined by the source, so step keys are stable.
        var rootByIndex = new Dictionary<int, FormulaNode>();
        var subsByIndex = new Dictionary<int, List<FormulaNode>>();
        var descs = new List<StepDesc>();
        var names = new LetNames(formula);
        var before = new List<string>(); // the LET's names a value can read

        for (var i = 0; i < bindings.Count; i++)
        {
            var root = TryParseScope(bindings[i].RhsText);
            if (root is not null) names.Read(bindings[i].RhsText, root, before);
            before.Add(bindings[i].Name);
            if (root is null) continue; // Unparseable RHS — kept verbatim, no step.

            var subs = new List<FormulaNode>();
            if (bindings[i].IsCalculation)
                CollectSteps(root, isRoot: true, subs); // a value binding's leaf RHS nests nothing
            rootByIndex[i] = root;
            subsByIndex[i] = subs;
            foreach (var s in subs) descs.Add(new StepDesc(s, -1));
            descs.Add(new StepDesc(root, i)); // the binding itself (value or calc)
        }

        var bodyRoot = TryParseScope(parsed.Body);
        var bodySubs = new List<FormulaNode>();
        if (bodyRoot is not null)
        {
            names.Read(parsed.Body, bodyRoot, before);
            CollectSteps(bodyRoot, isRoot: true, bodySubs);
        }

        foreach (var s in bodySubs) descs.Add(new StepDesc(s, -1));

        // Reserve defined names, every name in the formula, and any explicit
        // user rename so an auto-named sub-step never shadows one.
        var stateByKey = BuildStateLookup(rowStates);
        var used = new HashSet<string>(
            definedNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        used.UnionWith(NameMarks.Words(formula));
        for (var i = 0; i < descs.Count; i++)
            if (stateByKey.TryGetValue(KeyOf(i), out var st) && !string.IsNullOrWhiteSpace(st.Name))
                used.Add(st.Name);

        // Assign each step a name + Include flag, recording sub-steps by node
        // identity and binding-steps by their existing name for the renderer.
        var subNameOf = new Dictionary<FormulaNode, string>();
        var subIncluded = new HashSet<FormulaNode>();
        var rows = new List<UnnestStepRow>(descs.Count);

        for (var i = 0; i < descs.Count; i++)
        {
            var d = descs[i];
            var key = KeyOf(i);
            stateByKey.TryGetValue(key, out var state);
            var include = state?.Include ?? true;
            var renamed = state is { } s && !string.IsNullOrWhiteSpace(s.Name) ? s.Name : null;

            string name;
            UnnestStepOrigin origin;
            string originLabel;
            if (d.IsBinding)
            {
                // Preserve the existing binding name (the author's choice) unless
                // the dialog explicitly renamed it.
                name = renamed ?? bindings[d.BindingIndex].Name;
                names.Steps[bindings[d.BindingIndex].Name] = new BindingStep(key, name, include, d.Node);

                // A value binding is an input — badge it as such rather than by
                // its leaf node's (function/operator) shape.
                if (bindings[d.BindingIndex].IsCalculation)
                {
                    origin = OriginOf(d.Node);
                    originLabel = OriginLabelOf(d.Node);
                }
                else
                {
                    origin = UnnestStepOrigin.Value;
                    originLabel = "";
                }
            }
            else
            {
                name = renamed ?? AllocateName(BaseNameOf(d.Node), used);
                subNameOf[d.Node] = name;
                if (include) subIncluded.Add(d.Node);
                origin = OriginOf(d.Node);
                originLabel = OriginLabelOf(d.Node);
            }

            rows.Add(new UnnestStepRow(key, name, Rhs: "", origin, originLabel, include));
        }

        // Fill each row's RHS now that every name + binding mapping is known.
        for (var i = 0; i < descs.Count; i++)
            rows[i] = rows[i] with
            {
                Rhs = Render(descs[i].Node, subNameOf, subIncluded, isRoot: true, names)
            };

        rows = rows.Select(r => r with { Rhs = names.Marks.Clean(r.Rhs) }).ToList();

        // No structural change — return the LET verbatim (preserve the no-op
        // contract). A change is any exploded sub-step, any un-included binding,
        // or any rename away from an original binding name.
        var changed = descs.Any(d => !d.IsBinding) || rows.Any(r => !r.Include);
        for (var i = 0; !changed && i < descs.Count; i++)
            if (descs[i].IsBinding && rows[i].Name != bindings[descs[i].BindingIndex].Name)
                changed = true;

        // A binding that can't be parsed has no row, and nor has anything after the LET: then the rows
        // and the body aren't the whole formula.
        var allRowed = rootByIndex.Count == bindings.Count && parsed.Trailing.Length == 0;
        if (!changed)
            return new UnnestResult(formula, rows, formula, Body: allRowed ? parsed.Body.Trim() : null);

        // Emit each binding's included sub-steps then the binding itself (skipped
        // when inlined — including value bindings, so an inlined input folds its
        // leaf into every use site); then the body's included sub-steps; then the
        // body. When every binding is inlined, no binding survives and the LET
        // collapses to a bare nested formula (fully nested → no LET); the LET
        // reappears the moment one step is kept. An unparseable binding can't be
        // toggled, so it's emitted verbatim and keeps the LET alive.
        var letBindings = new List<(string Name, string Value)>();
        for (var i = 0; i < bindings.Count; i++)
        {
            var b = bindings[i];
            if (!rootByIndex.TryGetValue(i, out var root))
            {
                letBindings.Add((b.Name, b.RhsText)); // unparseable — kept verbatim
                continue;
            }

            foreach (var sub in subsByIndex[i])
                if (subIncluded.Contains(sub))
                    letBindings.Add((subNameOf[sub], Render(sub, subNameOf, subIncluded, isRoot: true, names)));

            var bs = names.Steps[b.Name];
            if (bs.Include)
                letBindings.Add((bs.Name, Render(root, subNameOf, subIncluded, isRoot: true, names)));
        }

        foreach (var sub in bodySubs)
            if (subIncluded.Contains(sub))
                letBindings.Add((subNameOf[sub], Render(sub, subNameOf, subIncluded, isRoot: true, names)));

        var bodyText = bodyRoot is not null
            ? Render(bodyRoot, subNameOf, subIncluded, isRoot: true, names)
            : parsed.Body;

        // Every binding (calc and value) inlined → a bare nested formula
        // (a LET with no bindings would be malformed). What follows the LET goes back
        // as written: the LET's names don't reach it, so no rename or inlining does (#605).
        var after = LetParser.TextAfterLet(formula);
        var synthesised = letBindings.Count > 0
            ? BuildLetFromBindings(letBindings, bodyText) + after
            : after.Length == 0 ? "=" + bodyText : "=(" + bodyText + ")" + after;

        taken = names.Called is { } called
            ? new TakenName(called.Name, called.Key, Called: true)
            : names.Marks.FirstTaken(synthesised);
        return new UnnestResult(
            formula, rows, names.Marks.Clean(synthesised), Body: allRowed ? names.Marks.Clean(bodyText) : null);
    }

    /// <summary>
    ///     Parses a calc-binding RHS or LET body (expression text, no leading
    ///     <c>=</c>) into its root node, or returns null when the expression
    ///     parser can't read it — in which case the caller keeps the text
    ///     verbatim rather than failing the whole explosion.
    /// </summary>
    private static FormulaNode? TryParseScope(string text)
    {
        try
        {
            return FormulaParser.Parse(text).Root;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Assigns a name and Include flag to each step candidate (honouring any
    ///     dialog <paramref name="rowStates" />), then renders each candidate's
    ///     RHS with its included children collapsed to names. <paramref name="used" />
    ///     is the pre-seeded set of reserved names (defined names, plus existing
    ///     binding names on the existing-LET path) the auto-namer avoids; explicit
    ///     user names are reserved on top before auto-allocation so a rename never
    ///     collides with an auto suffix. Candidate order is the engine's leaf-first
    ///     order, so <c>step</c><i>N</i> keys stay stable across Recompute.
    /// </summary>
    private static (Dictionary<FormulaNode, string> NameOf,
        HashSet<FormulaNode> Included,
        List<UnnestStepRow> Rows) AssignAndRender(
            IReadOnlyList<FormulaNode> candidates,
            IReadOnlyList<UnnestRowState>? rowStates,
            HashSet<string> used,
            LetNames names)
    {
        var stateByKey = BuildStateLookup(rowStates);

        // Reserve every explicit user name first so auto-allocation skips them.
        for (var i = 0; i < candidates.Count; i++)
            if (stateByKey.TryGetValue(KeyOf(i), out var st) && !string.IsNullOrWhiteSpace(st.Name))
                used.Add(st.Name);

        var nameOf = new Dictionary<FormulaNode, string>();
        var included = new HashSet<FormulaNode>();
        var rows = new List<UnnestStepRow>(candidates.Count);

        for (var i = 0; i < candidates.Count; i++)
        {
            var node = candidates[i];
            var key = KeyOf(i);
            stateByKey.TryGetValue(key, out var state);

            var name = state is { } s && !string.IsNullOrWhiteSpace(s.Name)
                ? s.Name
                : AllocateName(BaseNameOf(node), used);
            var include = state?.Include ?? true;

            nameOf[node] = name;
            if (include) included.Add(node);

            // Rhs is filled in below once every step's name is known, so a
            // child reference resolves regardless of emission order.
            rows.Add(new UnnestStepRow(
                key, name, Rhs: "", OriginOf(node), OriginLabelOf(node), include));
        }

        for (var i = 0; i < candidates.Count; i++)
            rows[i] = rows[i] with { Rhs = Render(candidates[i], nameOf, included, isRoot: true, names) };

        return (nameOf, included, rows);
    }

    // ---------------- step collection ----------------

    /// <summary>
    ///     A node is a step candidate iff it is a function call or a binary
    ///     operator that isn't a reference operator (range <c>:</c> or the
    ///     space intersection). Unary / postfix nodes, parens, and leaves never
    ///     qualify.
    /// </summary>
    private static bool IsStepCandidate(FormulaNode node)
    {
        return node switch
        {
            FunctionCallNode => true,
            BinaryNode b => b.Operator != ":" && b.Operator != " ",
            _ => false
        };
    }

    /// <summary>
    ///     True when <paramref name="node" /> is a name-binding construct — a
    ///     <c>LAMBDA(...)</c> or a (nested) <c>LET(...)</c>. Both bind names
    ///     scoped to their own body: a <c>LAMBDA</c>'s parameters and a
    ///     <c>LET</c>'s bindings exist only inside the construct. Hoisting any
    ///     sub-expression out of that scope into the top-level LET would leave
    ///     those names unbound and break the formula, so the engine treats the
    ///     whole construct as opaque — it is never descended into and never
    ///     emitted as a step, staying inline in its parent's RHS verbatim.
    ///     (Top-level LET is refused earlier, so only nested LETs reach here.
    ///     Decomposing inside a lambda via a scoped nested LET is issue #279.)
    /// </summary>
    private static bool IsScopeIntroducing(FormulaNode node)
    {
        if (node is not FunctionCallNode fc) return false;
        var name = FunctionBaseName(fc.Name);
        return name is "lambda" or "let";
    }

    /// <summary>
    ///     Post-order walk appending step candidates leaf-first. The root is
    ///     never a step (it becomes the LET body), so <paramref name="isRoot" />
    ///     suppresses its own emission while still descending into its children.
    ///     A scope-introducing node (<see cref="IsScopeIntroducing" />) is opaque
    ///     — neither descended into nor emitted — so nothing escapes its scope.
    /// </summary>
    private static void CollectSteps(FormulaNode node, bool isRoot, List<FormulaNode> sink)
    {
        if (IsScopeIntroducing(node))
            return;

        foreach (var child in Children(node))
            CollectSteps(child, isRoot: false, sink);

        if (!isRoot && IsStepCandidate(node))
            sink.Add(node);
    }

    private static IEnumerable<FormulaNode> Children(FormulaNode node)
    {
        switch (node)
        {
            case FunctionCallNode fc:
                return fc.Arguments;
            case BinaryNode b:
                return new[] { b.Left, b.Right };
            case UnaryNode u:
                return new[] { u.Operand };
            case PostfixNode p:
                return new[] { p.Operand };
            case ParenNode pn:
                return pn.Items;
            default:
                return Array.Empty<FormulaNode>();
        }
    }

    // ---------------- rendering ----------------

    /// <summary>
    ///     Renders <paramref name="node" /> to expression text. A node renders to
    ///     its step name only when it is an <em>included</em> step and it isn't
    ///     the node being rendered as its own RHS (<paramref name="isRoot" />) —
    ///     so a step's RHS shows its own structure while its included children
    ///     collapse to names, and an un-included step renders through to its
    ///     structure (re-parenting its children one level up).
    ///
    ///     <para>
    ///     On the existing-LET path <paramref name="names" /> tells which existing
    ///     binding a name reads, so a <em>reference</em> to that binding resolves
    ///     <em>across scopes</em>: it renders to the binding's current name when
    ///     the binding-step is included, or inlines (renders through) the
    ///     binding's RHS when it isn't — the cross-scope analogue of the
    ///     node-identity inlining above. A parameter of the same name isn't a
    ///     reference to it. Every name is marked for <see cref="NameMarks" />.
    ///     </para>
    /// </summary>
    private static string Render(
        FormulaNode node,
        IReadOnlyDictionary<FormulaNode, string> nameOf,
        ISet<FormulaNode> included,
        bool isRoot,
        LetNames names)
    {
        if (!isRoot && included.Contains(node))
            return names.Write(nameOf[node], isRow: true);

        switch (node)
        {
            case LeafNode leaf:
                // A reference to an existing LET binding: keep its name when the
                // binding-step is included, else inline its RHS (cross-scope).
                if (names.StepOf(leaf) is not { } step)
                    return names.Write(leaf, leaf.Text);
                if (step.Include)
                    return names.Write(step.Name, isRow: true);

                var outer = names.PuttingBack;
                names.PuttingBack = step.Key;
                var putBack = Render(step.Root, nameOf, included, isRoot: true, names);
                names.PuttingBack = outer;
                return putBack;

            case EmptyArgNode:
                return "";

            case FunctionCallNode fc:
            {
                var sb = new StringBuilder();
                var called = names.StepOf(fc);
                if (called is { Include: false }) names.Called ??= called;
                sb.Append(called != null ? names.Write(called.Name, isRow: true) : names.Write(fc, fc.Name)).Append('(');
                for (var i = 0; i < fc.Arguments.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(Render(fc.Arguments[i], nameOf, included, isRoot: false, names));
                }

                sb.Append(')');
                return sb.ToString();
            }

            case BinaryNode b:
            {
                var left = Operand(b.Left, s => s < LeftNeeds(b.Operator) || (b.Operator == "^" && s == Sign));
                var right = Operand(b.Right, s => s < RightNeeds(b.Operator) || (b.Operator == "^" && s == Sign));
                if (b.Operator == ":")
                    return left + b.OperatorToken!.Text + right; // range, trim dots included — no spaces
                if (b.Operator == " ")
                    return left + " " + right;       // intersection — the space is the operator
                return left + " " + b.Operator + " " + right;
            }

            case UnaryNode u:
                return u.Operator + Operand(u.Operand, s => s < (u.Operator == "@" ? Range : Percent));

            case PostfixNode p:
                return Operand(p.Operand, s => s < (p.Operator == "#" ? Atom : Percent)) + p.Operator;

            case ParenNode pn:
            {
                var sb = new StringBuilder();
                sb.Append('(');
                for (var i = 0; i < pn.Items.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(Render(pn.Items[i], nameOf, included, isRoot: false, names));
                }

                sb.Append(')');
                return sb.ToString();
            }

            default:
                // Defensive: any node type renders to its verbatim source.
                return node.ToFormula().TrimStart();
        }

        // An operand put back from an un-included binding was whole under its name, so it
        // gets brackets where the operator around it would split it (#610).
        string Operand(FormulaNode operand, Func<int, bool> splits)
        {
            var text = Render(operand, nameOf, included, isRoot: false, names);
            return PutBack(operand, names) is { } root && splits(Strength(root, names))
                ? "(" + text + ")"
                : text;
        }
    }

    // How tightly Excel holds an expression together, loosest first. A sign binds tighter than
    // % and ^: -3^2 is 9. Most people read that as -9, so a sign put back next to ^ gets brackets.
    private const int Compare = 1, Concat = 2, Add = 3, Multiply = 4, Power = 5, Percent = 6, Sign = 7,
        Intersect = 8, Range = 9, Atom = 10;

    private static int StrengthOf(string binaryOperator) => binaryOperator switch
    {
        "&" => Concat,
        "+" or "-" => Add,
        "*" or "/" => Multiply,
        "^" => Power,
        " " => Intersect,
        ":" => Range,
        _ => Compare
    };

    // Operators of one strength run left to right, so an equal one is safe on the left.
    // Two powers get brackets all the same: (2 ^ 3) ^ 2 is easier to read than 2 ^ 3 ^ 2.
    private static int LeftNeeds(string op) => op == "^" ? Percent : StrengthOf(op);

    // On the right an equal one is split, even in a + (b + c), where the last digit can differ.
    // Only joining text is the same either way.
    private static int RightNeeds(string op) => op == "&" ? Concat : StrengthOf(op) + 1;

    /// <summary>The expression that takes the place of <paramref name="node" />, when it's the name of an un-included binding.</summary>
    private static FormulaNode? PutBack(FormulaNode node, LetNames names) =>
        node is LeafNode && names.StepOf(node) is { Include: false } step ? step.Root : null;

    /// <summary>The strength of <paramref name="node" /> as it will be rendered: a name or a call is <see cref="Atom" />.</summary>
    private static int Strength(FormulaNode node, LetNames names)
    {
        switch (node)
        {
            case LeafNode:
                return PutBack(node, names) is { } root ? Strength(root, names) : Atom;
            case BinaryNode b:
                return StrengthOf(b.Operator);
            case PostfixNode p:
                return p.Operator == "#" ? Range : Percent;
            case UnaryNode:
                return Sign;
            default:
                return Atom;
        }
    }

    private static string BuildLet(List<UnnestStepRow> steps, string body)
    {
        var bindings = new List<(string Name, string Value)>(steps.Count);
        foreach (var s in steps)
            bindings.Add((s.Name, s.Rhs));
        return BuildLetFromBindings(bindings, body);
    }

    private static string BuildLetFromBindings(
        IReadOnlyList<(string Name, string Value)> bindings, string body)
    {
        var sb = new StringBuilder();
        sb.Append('=');
        FormulaFormatter.AppendLet(sb, 0, bindings, body);
        return sb.ToString();
    }

    // ---------------- naming ----------------

    private static UnnestStepOrigin OriginOf(FormulaNode node)
    {
        return node is FunctionCallNode ? UnnestStepOrigin.Function : UnnestStepOrigin.Operator;
    }

    private static string OriginLabelOf(FormulaNode node)
    {
        return node switch
        {
            FunctionCallNode fc => fc.Name,
            BinaryNode b => b.Operator,
            _ => ""
        };
    }

    /// <summary>
    ///     The base name a step auto-names from: the lowercased function name for
    ///     a call (with any <c>_xlfn.</c>/<c>_xlws.</c> prefix and sheet qualifier
    ///     stripped), or the generic <c>calc</c> for an operator.
    /// </summary>
    private static string BaseNameOf(FormulaNode node)
    {
        if (node is FunctionCallNode fc)
            return FunctionBaseName(fc.Name);
        return "calc";
    }

    private static string FunctionBaseName(string fnName)
    {
        var s = fnName;

        // Drop a sheet / workbook qualifier on a scoped LAMBDA call.
        var bang = s.LastIndexOf('!');
        if (bang >= 0) s = s[(bang + 1)..];

        // Strip the future-function / worksheet-function compatibility prefixes.
        if (s.StartsWith("_xlfn._xlws.", StringComparison.OrdinalIgnoreCase))
            s = s["_xlfn._xlws.".Length..];
        else if (s.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase))
            s = s["_xlfn.".Length..];
        else if (s.StartsWith("_xlws.", StringComparison.OrdinalIgnoreCase))
            s = s["_xlws.".Length..];

        s = s.ToLowerInvariant();
        if (s.Length == 0)
            return "fn";

        // A valid Excel name starts with a letter or underscore.
        if (!char.IsLetter(s[0]) && s[0] != '_')
            s = "_" + s;
        return s;
    }

    /// <summary>
    ///     Allocates the smallest <c>base + N</c> (N ≥ 1) not already in
    ///     <paramref name="used" />, and records it. A base used once still gets
    ///     its <c>1</c> suffix, so renumbering never shifts as the formula grows.
    ///
    ///     <para>
    ///     A short base (1–3 letters) followed by digits looks like a cell
    ///     reference — <c>SUM1</c>, <c>LOG2</c>, <c>ABS1</c> are all valid cell
    ///     addresses (the column letters are ≤ <c>XFD</c>), so Excel refuses
    ///     them as defined names and the dialog would flag the auto-name as
    ///     invalid. When <c>base + N</c> fails <see cref="ExcelNameValidator" />
    ///     for that (or any other) reason, an underscore separator is inserted
    ///     (<c>sum_1</c>) so the auto-name is always a legal name. Longer bases
    ///     (<c>sumsq1</c>, <c>sqrt1</c>, <c>calc1</c>) are unaffected.
    ///     </para>
    /// </summary>
    private static string AllocateName(string baseName, HashSet<string> used)
    {
        var n = 1;
        while (true)
        {
            var suffix = n.ToString(CultureInfo.InvariantCulture);
            var plain = baseName + suffix;
            var candidate = ExcelNameValidator.Validate(plain).IsValid
                ? plain
                : baseName + "_" + suffix;
            if (used.Add(candidate))
                return candidate;
            n++;
        }
    }

    // ---------------- keys ----------------

    private static string KeyOf(int leafFirstIndex)
    {
        return "step" + leafFirstIndex.ToString(CultureInfo.InvariantCulture);
    }

    private static Dictionary<string, UnnestRowState> BuildStateLookup(
        IReadOnlyList<UnnestRowState>? rowStates)
    {
        var map = new Dictionary<string, UnnestRowState>(StringComparer.Ordinal);
        if (rowStates is null) return map;
        foreach (var rs in rowStates)
            map[rs.Key] = rs;
        return map;
    }

    // ---------------- existing-LET step model (issue #285) ----------------

    /// <summary>
    ///     One entry in the existing-LET step list: either a sub-step exploded
    ///     from inside a binding (or the body), identified by its
    ///     <see cref="Node" />, or an existing calc binding promoted to a step
    ///     (<see cref="BindingIndex" /> &gt;= 0), whose <see cref="Node" /> is the
    ///     binding's RHS root.
    /// </summary>
    private readonly struct StepDesc
    {
        public StepDesc(FormulaNode node, int bindingIndex)
        {
            Node = node;
            BindingIndex = bindingIndex;
        }

        public FormulaNode Node { get; }
        public int BindingIndex { get; }
        public bool IsBinding => BindingIndex >= 0;
    }

    /// <summary>
    ///     A promoted existing-LET binding for the renderer's cross-scope lookup:
    ///     its row's <see cref="Key" />, its current (possibly renamed)
    ///     <see cref="Name" />, whether it is <see cref="Include" />d (kept as a
    ///     binding) or inlined at use sites, and its RHS as a parsed
    ///     <see cref="Root" /> (rendered when inlining).
    /// </summary>
    private sealed record BindingStep(string Key, string Name, bool Include, FormulaNode Root);

    /// <summary>What the names in a formula read, and the marks they get when they're written again.</summary>
    private sealed class LetNames
    {
        // By the node that holds the name. A name bound inside the text (a LAMBDA's parameter) is in neither.
        private readonly Dictionary<FormulaNode, string> _own = new();
        private readonly HashSet<FormulaNode> _outside = new();

        public LetNames(string formula)
        {
            Marks = new NameMarks(formula);
        }

        public NameMarks Marks { get; }

        /// <summary>The LET's steps by their name in the source.</summary>
        public Dictionary<string, BindingStep> Steps { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The row whose text is being written in place of its name.</summary>
        public string? PuttingBack { get; set; }

        /// <summary>An un-included step that is called by name.</summary>
        public BindingStep? Called { get; set; }

        /// <summary>Notes what each name in <paramref name="text" /> reads, with <paramref name="before" /> in scope.</summary>
        public void Read(string text, FormulaNode root, IReadOnlyCollection<string> before)
        {
            var head = before.Count == 0 ? "" : "LET(" + string.Concat(before.Select(n => n + ",0,"));
            var scopes = FormulaScopes.TryAnalyze(head + text + (head.Length == 0 ? "" : ")"));
            if (scopes == null) return;

            var uses = scopes.Uses.ToDictionary(u => u.Token.Start - head.Length);
            var written = new HashSet<int>(scopes.Bindings.Select(b => b.NameStart - head.Length));
            Visit(root);

            void Visit(FormulaNode node)
            {
                var name = node switch
                {
                    LeafNode { TokenType: FormulaTokenType.Name } leaf => leaf.Token,
                    FunctionCallNode call when FormulaScopes.Keyword(call.Name) == null => call.NameToken,
                    _ => null
                };
                if (name != null && !written.Contains(name.Start) && FormulaScopes.IsPlainName(name.Text))
                {
                    uses.TryGetValue(name.Start, out var use);
                    if (use?.Binding == null) _outside.Add(node);
                    else if (use.Binding.NameStart < head.Length) _own[node] = use.Binding.Name;
                }

                foreach (var child in Children(node)) Visit(child);
            }
        }

        public BindingStep? StepOf(FormulaNode node) =>
            _own.TryGetValue(node, out var name) && Steps.TryGetValue(name, out var step) ? step : null;

        public string Write(string name, bool isRow) => Marks.Add(name, isRow, PuttingBack);

        /// <summary>A name as it stands in the source.</summary>
        public string Write(FormulaNode node, string text) =>
            _outside.Contains(node) ? Write(text, isRow: false)
            : _own.ContainsKey(node) ? Write(text, isRow: true)
            : text;
    }
}
