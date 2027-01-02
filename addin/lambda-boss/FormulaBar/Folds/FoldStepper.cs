using System.Globalization;
using System.Text;

using LambdaBoss.FormulaBar.Evaluation;

namespace LambdaBoss.FormulaBar.Folds;

/// <summary>A fold and the step it's at (1-based).</summary>
internal sealed record FoldStep(Fold Fold, int K);

/// <summary>
///     Where a stepped evaluation happens: the cell's formula, its sheet (and, for position-dependent
///     functions, address and workbook), and the folds' chosen steps from the outermost to the
///     innermost. Each fold's <see cref="Fold.Parent" /> should come before it.
/// </summary>
internal sealed record FoldContext(
    string Formula,
    string SheetName,
    IReadOnlyList<FoldStep> Steps,
    string? SourceAddress = null,
    string? WorkbookName = null)
{
    /// <summary>The innermost fold stepped, or null when none is.</summary>
    public Fold? Innermost => Steps.Count == 0 ? null : Steps[Steps.Count - 1].Fold;

    /// <summary>
    ///     This context with <paramref name="fold" /> at step <paramref name="k" />: its ancestors keep
    ///     their steps (step 1 when they had none), and folds that aren't its ancestors are dropped.
    /// </summary>
    public FoldContext At(Fold fold, int k)
    {
        var steps = fold.Chain()
            .Select(f => f == fold ? new FoldStep(f, k) : Steps.FirstOrDefault(s => s.Fold == f) ?? new FoldStep(f, 1))
            .ToList();
        return this with { Steps = steps };
    }
}

/// <summary>A breakpoint's condition: the step's result is an error, or an Excel boolean over the parameters and <c>result</c>.</summary>
internal sealed record StepCondition(bool IsError, string? Expression)
{
    public static StepCondition Error { get; } = new(true, null);
    public static StepCondition Where(string expression) => new(false, expression);
}

/// <summary>
///     The debugger's Steps table (#15): one row per step, each parameter's value and the body's
///     result. A value that is an array shows as <c>ARRAYTOTEXT</c> text. At most
///     <see cref="FoldStepper.MaxSteps" /> rows.
/// </summary>
internal sealed record StepsTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    EvalResult Result)
{
    public string? Refusal => Result.Refusal ?? (Result.IsError ? "The steps table is " + Result.ErrorText : null);

    /// <summary>The table stops at <see cref="FoldStepper.MaxSteps" />: the fold may have more steps.</summary>
    public bool IsCapped => Rows.Count >= FoldStepper.MaxSteps;
}

/// <summary>
///     The fold stepper engine (spec 0023, #7–#10, #15, #16): binds a fold's LAMBDA parameters to
///     their values at step k as Excel formula text, so any part of the body can be evaluated at
///     that step with <see cref="SubExpressionBuilder" /> and the hidden-sheet evaluator. Also the
///     step count, the Steps table, the first step where a condition holds, and watches. The text
///     builders are pure; the <c>…Async</c> methods evaluate through the injected evaluator.
///     <para>
///         Order: REDUCE, SCAN and MAP visit an array row by row (row-major), so step k's element
///         is <c>INDEX(arr, INT((k-1)/COLUMNS(arr))+1, MOD(k-1,COLUMNS(arr))+1)</c>. Over a range
///         the folds pass cell references (VM, 14 Dec: ISREF is TRUE in MAP, REDUCE, SCAN and
///         BYROW), and INDEX on the argument keeps them, so ISBLANK, ROW and OFFSET see the cell;
///         TOCOL/CHOOSEROWS would turn them into values. The replayed accumulator indexes the
///         argument the same way.
///     </para>
///     <para>
///         The binding texts use the fold's own argument texts as written, so LET names and outer
///         LAMBDA parameters in them resolve through the scope the builder wraps around them; they
///         are bound by parameter position, so an inner LAMBDA reusing an outer parameter's name
///         gets its own value.
///     </para>
/// </summary>
internal sealed class FoldStepper
{
    /// <summary>Most rows in a Steps table.</summary>
    public const int MaxSteps = 1000;

    /// <summary>Excel's longest formula.</summary>
    public const int MaxFormulaLength = 8192;

    /// <summary>The header of the body's column in a Steps table, and its name in a condition.</summary>
    public const string ResultName = "result";

    private const string TooLong = "The stepped formula would be longer than Excel allows (8192 characters).";

    // Shows a value in one cell: itself when it is one cell, else its ARRAYTOTEXT.
    internal const string CellFn =
        "LAMBDA(_fbV,LET(_fbW,VSTACK(_fbV),IF(ROWS(_fbW)*COLUMNS(_fbW)=1,INDEX(_fbW,1,1),ARRAYTOTEXT(_fbW))))";

    /// <summary>Evaluates a ready formula: <see cref="FormulaEvaluator.EvaluateFormulaAsync" /> unless a test swaps it.</summary>
    public delegate Task<EvalResult> EvaluateFormula(string formula, string? sourceAddress, string? workbookName, string? sheetName);

    private readonly EvaluateFormula _evaluate;

    public FoldStepper(EvaluateFormula? evaluate = null) =>
        _evaluate = evaluate ?? ((f, a, w, s) => FormulaEvaluator.EvaluateFormulaAsync(f, a, w, sheetName: s));

    // ================================================================ bindings (pure)

    /// <summary>
    ///     The values of <paramref name="fold" />'s LAMBDA parameters at step <paramref name="k" />,
    ///     as formula text in the fold's scope, in parameter order. REDUCE/SCAN's <c>acc</c> is the
    ///     value going <em>into</em> step k (the fold of the first k-1 elements); the step's own
    ///     result is the body's value.
    ///     <para>
    ///         Elements are taken with INDEX on the argument as written, so over a range they are
    ///         cell references, as the folds pass them (ISBLANK, ROW, OFFSET see the cell), and over
    ///         an array they are values.
    ///     </para>
    /// </summary>
    public static IReadOnlyList<(FoldParameter Parameter, string Text)> BindingsAt(Fold fold, int k)
    {
        if (fold is null) throw new ArgumentNullException(nameof(fold));
        if (k < 1) throw new ArgumentOutOfRangeException(nameof(k), "Steps count from 1.");

        var list = new List<(FoldParameter, string)>();
        for (var i = 0; i < fold.Parameters.Count; i++)
            if (ParameterAt(fold, i, k) is { } text)
                list.Add((fold.Parameters[i], text));
        return list;
    }

    /// <summary>Parameter <paramref name="index" />'s value at step <paramref name="k" />, or null when the fold has no such parameter.</summary>
    private static string? ParameterAt(Fold fold, int index, int k)
    {
        var k1 = (k - 1).ToString(CultureInfo.InvariantCulture);
        var ks = k.ToString(CultureInfo.InvariantCulture);
        switch (fold.Kind)
        {
            case FoldKind.Reduce:
            case FoldKind.Scan:
            {
                var arr = fold.Arrays[0].Text;
                if (index == 0)
                    return k == 1
                        // An omitted initial value stays omitted: LET(acc,,…) is what the fold sees.
                        ? fold.Initial!.Text
                        // The accumulator going into step k: the fold replayed over elements 1..k-1,
                        // each taken by INDEX so a range's cells stay references.
                        : $"LET(_fbA,{arr},_fbC,COLUMNS(_fbA),_fbFn,{fold.LambdaText},"
                          + $"REDUCE({fold.Initial!.Text},SEQUENCE({k1}),LAMBDA(_fbAcc,_fbI,"
                          + "_fbFn(_fbAcc,INDEX(_fbA,INT((_fbI-1)/_fbC)+1,MOD(_fbI-1,_fbC)+1)))))";
                return index == 1 ? ElementAt(arr, k1) : null;
            }
            case FoldKind.Map:
                return index < fold.Arrays.Count ? ElementAt(fold.Arrays[index].Text, k1) : null;
            case FoldKind.ByRow:
                return index == 0 ? $"INDEX({fold.Arrays[0].Text},{ks},0)" : null;
            case FoldKind.ByCol:
                return index == 0 ? $"INDEX({fold.Arrays[0].Text},0,{ks})" : null;
            case FoldKind.MakeArray:
            {
                var cols = fold.ColumnsArgument!.Text;
                return index switch
                {
                    0 => $"INT({k1}/({cols}))+1",
                    1 => $"MOD({k1},{cols})+1",
                    _ => null
                };
            }
            default:
                return null;
        }
    }

    /// <summary>
    ///     Element k of <paramref name="arr" /> in the folds' row-major order, by INDEX on the
    ///     argument itself (a reference for a range).
    /// </summary>
    private static string ElementAt(string arr, string k1) =>
        $"LET(_fbA,{arr},INDEX(_fbA,INT({k1}/COLUMNS(_fbA))+1,MOD({k1},COLUMNS(_fbA))+1))";

    /// <summary>
    ///     REDUCE/SCAN's initial value as shown in a Steps table cell: an omitted one shows as
    ///     <c>""</c> (the stepped <c>acc</c> binds it omitted, as the fold does).
    /// </summary>
    private static string InitialShown(Fold fold) =>
        fold.Initial is { IsEmpty: false } init ? init.Text : "\"\"";

    /// <summary>
    ///     The step count as formula text in the fold's scope: <c>ROWS(TOCOL(arr))</c> for REDUCE,
    ///     SCAN and a one-array MAP, <c>ROWS(arr)</c> / <c>COLUMNS(arr)</c> for BYROW / BYCOL,
    ///     <c>(rows)*(cols)</c> for MAKEARRAY. A MAP over several arrays counts only when they all
    ///     have the first's shape, else #N/A: Excel broadcasts arrays of other shapes, which the
    ///     stepper doesn't follow (<see cref="ShapesDiffer" />).
    /// </summary>
    public static string CountExpression(Fold fold) => fold.Kind switch
    {
        FoldKind.Map when fold.Arrays.Count > 1 => ShapeGuarded(fold, "ROWS(_fbA1)*COLUMNS(_fbA1)"),
        FoldKind.Reduce or FoldKind.Scan or FoldKind.Map => $"ROWS(TOCOL({fold.Arrays[0].Text}))",
        FoldKind.ByRow => $"ROWS({fold.Arrays[0].Text})",
        FoldKind.ByCol => $"COLUMNS({fold.Arrays[0].Text})",
        FoldKind.MakeArray => $"({fold.RowsArgument!.Text})*({fold.ColumnsArgument!.Text})",
        _ => throw new ArgumentOutOfRangeException(nameof(fold))
    };

    /// <summary>The refusal for a MAP whose arrays differ in shape.</summary>
    public const string ShapesDiffer =
        "MAP's arrays have different shapes (Excel broadcasts them): the stepper can't step it.";

    /// <summary><c>LET(_fbA1,arr1,_fbA2,arr2,…,IF(same shapes, value, NA()))</c>.</summary>
    private static string ShapeGuarded(Fold fold, string value)
    {
        var sb = new StringBuilder("LET(");
        var checks = new List<string>();
        for (var i = 0; i < fold.Arrays.Count; i++)
        {
            var a = "_fbA" + (i + 1).ToString(CultureInfo.InvariantCulture);
            sb.Append(a).Append(',').Append(fold.Arrays[i].Text).Append(',');
            if (i > 0)
                checks.Add($"ROWS({a})=ROWS(_fbA1),COLUMNS({a})=COLUMNS(_fbA1)");
        }

        return sb.Append("IF(AND(").Append(string.Join(",", checks)).Append("),").Append(value).Append(",NA()))")
            .ToString();
    }

    /// <summary>
    ///     The bindings for every fold in <paramref name="ctx" />, by parameter position (outer folds
    ///     first), or a refusal.
    /// </summary>
    public static IReadOnlyDictionary<int, string> ContextBindings(FoldContext ctx, out string? refusal)
    {
        refusal = null;
        var bindings = new Dictionary<int, string>();
        foreach (var step in ctx.Steps)
        {
            if (step.Fold.StepRefusal is { } why)
            {
                refusal = why;
                return bindings;
            }

            if (step.K < 1)
            {
                refusal = "Steps count from 1.";
                return bindings;
            }

            foreach (var (parameter, text) in BindingsAt(step.Fold, step.K))
                bindings[parameter.Span.Start] = text;
        }

        return bindings;
    }

    /// <summary>
    ///     The same bindings by parameter name (inner folds win), for
    ///     <see cref="FormulaEvaluator.EvaluateAsync" />'s <c>extraBindings</c>. Prefer the positional
    ///     ones: a name reused by an inner LAMBDA gets one value here.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ExtraBindings(FoldContext ctx)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in ctx.Steps)
            foreach (var (parameter, text) in BindingsAt(step.Fold, Math.Max(1, step.K)))
                map[parameter.Name] = text;
        return map;
    }

    // ================================================================ evaluable formulas (pure)

    /// <summary>The evaluable formula for the selection <c>[start, end)</c> at the steps in <paramref name="ctx" />.</summary>
    public static SubExpression BuildAtStep(string formula, int start, int end, FoldContext ctx)
    {
        var bindings = ContextBindings(ctx, out var refusal);
        if (refusal is not null)
            return SubExpression.Refuse(refusal, start, end);
        return Checked(SubExpressionBuilder.Build(formula, start, end, ctx.SheetName, null, bindings));
    }

    /// <summary>The evaluable formula for <paramref name="fold" />'s step count, its outer folds at the steps in <paramref name="ctx" />.</summary>
    public static SubExpression BuildCount(Fold fold, FoldContext ctx) => InFoldScope(fold, ctx, CountExpression(fold));

    /// <summary>The evaluable formula for <paramref name="fold" />'s Steps table (see <see cref="StepsTableExpression" />).</summary>
    public static SubExpression BuildSteps(Fold fold, FoldContext ctx) => InFoldScope(fold, ctx, StepsTableExpression(fold));

    /// <summary>The evaluable formula for the first step where <paramref name="condition" /> holds (#N/A when none does).</summary>
    public static SubExpression BuildFirstStepWhere(Fold fold, StepCondition condition, FoldContext ctx)
    {
        if (!condition.IsError && string.IsNullOrWhiteSpace(condition.Expression))
            return SubExpression.Refuse("Write a condition, e.g. result>100.");
        if (!condition.IsError && ConditionRefusal(fold, condition.Expression!) is { } why)
            return SubExpression.Refuse(why);
        return InFoldScope(fold, ctx, FirstStepWhereExpression(fold, condition));
    }

    /// <summary>
    ///     Why a breakpoint condition can't be used: it doesn't parse, or it reads a name that isn't
    ///     a parameter or <c>result</c> (a LET name in the body isn't in the Steps table, and would
    ///     make every step false rather than fail). Cell references and TRUE/FALSE are fine. Null
    ///     when it's usable.
    /// </summary>
    internal static string? ConditionRefusal(Fold fold, string expression)
    {
        FormulaNode root;
        try
        {
            root = FormulaParser.Parse(expression.Trim().TrimStart('=')).Root;
        }
        catch (FormatException ex)
        {
            return "The condition isn't complete (check its brackets and quotes): " + ex.Message;
        }

        var headers = StepsHeaders(fold);
        var allowed = new HashSet<string>(headers, StringComparer.OrdinalIgnoreCase) { "TRUE", "FALSE" };
        var reads = SubExpressionBuilder.FreeReads(root);
        var unknown = reads.Names
            .Where(n => !allowed.Contains(n) && !LetToLambdaBuilder.IsGridCell(n) && !n.Contains('!'))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return unknown is null
            ? null
            : $"The condition reads `{unknown}`: a breakpoint can use {string.Join(", ", headers)} "
              + "(acc is the value going into the step; result is the step's own value).";
    }

    /// <summary>
    ///     The evaluable formula for a watch: <paramref name="expression" /> read inside the innermost
    ///     stepped fold's body (after the body's own LET names, so they can be watched), or at
    ///     <paramref name="scope" />, at the steps in <paramref name="ctx" />.
    /// </summary>
    public static SubExpression BuildWatch(string expression, FoldContext ctx, TextSpan? scope = null)
    {
        var bindings = ContextBindings(ctx, out var refusal);
        if (refusal is not null)
            return SubExpression.Refuse(refusal);
        var at = scope ?? (ctx.Innermost is { } fold ? WatchScope(ctx.Formula, fold) : (TextSpan?)null);
        if (at is null)
            return SubExpression.Refuse("Step a fold to watch expressions in it.");
        return Checked(SubExpressionBuilder.BuildExpression(ctx.Formula, at.Value.Start, at.Value.End, expression,
            ctx.SheetName, null, bindings));
    }

    /// <summary>
    ///     Where a watch is read: the fold's body, and through a LET body to its last expression, so
    ///     every LET name in the body is in scope.
    /// </summary>
    public static TextSpan WatchScope(string formula, Fold fold) => WatchScope(formula, fold.Body);

    /// <summary>The same for any part of the formula: for the whole, the outer LET's last expression.</summary>
    public static TextSpan WatchScope(string formula, TextSpan part)
    {
        try
        {
            var ast = FormulaParser.Parse(formula);
            var node = SubExpressionBuilder.Resolve(ast, formula, part.Start, part.End);
            while (true)
            {
                if (node is ParenNode { Items.Count: 1 } paren)
                    node = paren.Items[0];
                else if (node is FunctionCallNode call && StateStepParser.IsNamed(call.Name, "LET")
                                                     && call.Arguments.Count % 2 == 1)
                    node = call.Arguments[call.Arguments.Count - 1];
                else
                    break;
            }

            return node is null || node is EmptyArgNode ? part : new TextSpan(node.Start, node.End);
        }
        catch (FormatException)
        {
            return part;
        }
    }

    private static SubExpression InFoldScope(Fold fold, FoldContext ctx, string expression)
    {
        // Only the folds around this one: its own parameters aren't in scope at its LAMBDA.
        var outer = ctx with { Steps = ctx.Steps.Where(s => s.Fold != fold && IsAncestor(s.Fold, fold)).ToList() };
        var bindings = ContextBindings(outer, out var refusal);
        if (refusal is not null)
            return SubExpression.Refuse(refusal);
        return Checked(SubExpressionBuilder.BuildExpression(ctx.Formula, fold.Lambda.Start, fold.Lambda.End,
            expression, ctx.SheetName, null, bindings));
    }

    private static bool IsAncestor(Fold candidate, Fold fold)
    {
        for (var f = fold.Parent; f is not null; f = f.Parent)
            if (f == candidate)
                return true;
        return false;
    }

    private static SubExpression Checked(SubExpression sub) =>
        sub.Formula is { Length: > MaxFormulaLength } ? SubExpression.Refuse(TooLong, sub.NodeStart, sub.NodeEnd) : sub;

    /// <summary>The Steps table's column headers: the parameters, then <see cref="ResultName" />.</summary>
    public static IReadOnlyList<string> StepsHeaders(Fold fold)
    {
        var names = Enumerable.Range(0, ColumnCount(fold))
            .Select(i => i < fold.Parameters.Count ? fold.Parameters[i].Name : "arg" + (i + 1).ToString(CultureInfo.InvariantCulture))
            .ToList();
        names.Add(ResultName);
        return names;
    }

    /// <summary>How many parameter columns the Steps table has.</summary>
    private static int ColumnCount(Fold fold) => fold.Kind switch
    {
        FoldKind.Reduce or FoldKind.Scan or FoldKind.MakeArray => 2,
        FoldKind.Map => fold.Arrays.Count,
        _ => 1
    };

    /// <summary>
    ///     The Steps table as one formula in the fold's scope: n × (parameters + 1), at most
    ///     <see cref="MaxSteps" /> rows, each cell one value (an array shows as its ARRAYTOTEXT).
    ///     Elements are taken by INDEX on the argument as written, as <see cref="BindingsAt" /> takes
    ///     them, so over a range the LAMBDA sees cell references.
    ///     <list type="bullet">
    ///         <item>
    ///             REDUCE/SCAN: one SCAN over the argument gives every step's result; the
    ///             accumulator column is the initial value then the results shifted down. SCAN can't
    ///             carry an array (#CALC! under calc v2; under v3 a nested array, for which Excel
    ///             also puts a warning bar over the sheet), so a REDUCE first checks that every
    ///             step's value is one cell and no error. Otherwise each row replays the fold over
    ///             its first k elements (n² work, but right; a genuine error shows at its own step).
    ///         </item>
    ///         <item>
    ///             MAP, BYROW, BYCOL, MAKEARRAY: the LAMBDA is called on each step's parameter values,
    ///             so a body returning an array shows as text rather than #CALC!. BYROW's row and
    ///             BYCOL's column show as ARRAYTOTEXT (<c>1, 2, 3</c>), or the value when it is one
    ///             cell. A MAP over arrays of different shapes is #N/A (<see cref="ShapesDiffer" />).
    ///         </item>
    ///     </list>
    /// </summary>
    public static string StepsTableExpression(Fold fold)
    {
        var max = MaxSteps.ToString(CultureInfo.InvariantCulture);
        var fn = fold.LambdaText;
        var sb = new StringBuilder("LET(_fbCell,").Append(CellFn).Append(",_fbFn,").Append(fn).Append(',');

        if (fold.Kind is FoldKind.Reduce or FoldKind.Scan)
        {
            var init = fold.Initial!.Text;
            var shown = InitialShown(fold);
            sb.Append($"_fbArr,{fold.Arrays[0].Text},_fbC,COLUMNS(_fbArr),_fbN,MIN(ROWS(TOCOL(_fbArr)),{max}),")
                .Append("_fbAt,LAMBDA(_fbI,INDEX(_fbArr,INT((_fbI-1)/_fbC)+1,MOD(_fbI-1,_fbC)+1)),")
                .Append($"_fbRun,LAMBDA(_fbJ,REDUCE({init},SEQUENCE(_fbJ),LAMBDA(_fbAcc,_fbI,_fbFn(_fbAcc,_fbAt(_fbI))))),")
                .Append($"_fbFirst,VSTACK({shown}),")
                .Append("_fbOne,IF(ROWS(_fbFirst)*COLUMNS(_fbFirst)=1,")
                .Append($"NOT(ISERROR(REDUCE({init},SEQUENCE(_fbN),LAMBDA(_fbAcc,_fbI,IF(ISERROR(_fbAcc),_fbAcc,")
                .Append("LET(_fbW,VSTACK(_fbFn(_fbAcc,_fbAt(_fbI))),IF(ROWS(_fbW)*COLUMNS(_fbW)=1,INDEX(_fbW,1,1),NA()))))))),FALSE),")
                .Append($"_fbScan,IF(_fbOne,TAKE(TOCOL(SCAN({init},_fbArr,_fbFn)),_fbN),0),")
                .Append($"IF(_fbOne,HSTACK(TAKE(VSTACK({shown},_fbScan),_fbN),MAP(SEQUENCE(_fbN),LAMBDA(_fbK,_fbCell(_fbAt(_fbK)))),_fbScan),")
                .Append("MAKEARRAY(_fbN,3,LAMBDA(_fbK,_fbCol,_fbCell(CHOOSE(_fbCol,")
                .Append($"IF(_fbK=1,{shown},_fbRun(_fbK-1)),_fbAt(_fbK),_fbRun(_fbK)))))))");
            return sb.ToString();
        }

        // The arguments once, then the parameters at step _fbK from them.
        var parameters = new List<string>();
        string count;
        switch (fold.Kind)
        {
            case FoldKind.Map:
                var checks = new List<string>();
                for (var i = 0; i < fold.Arrays.Count; i++)
                {
                    var a = "_fbA" + (i + 1).ToString(CultureInfo.InvariantCulture);
                    sb.Append(a).Append(',').Append(fold.Arrays[i].Text).Append(',');
                    parameters.Add($"INDEX({a},INT((_fbK-1)/_fbC)+1,MOD(_fbK-1,_fbC)+1)");
                    if (i > 0)
                        checks.Add($"ROWS({a})=ROWS(_fbA1),COLUMNS({a})=COLUMNS(_fbA1)");
                }

                sb.Append("_fbC,COLUMNS(_fbA1),");
                count = checks.Count == 0
                    ? "ROWS(TOCOL(_fbA1))"
                    : $"IF(AND({string.Join(",", checks)}),ROWS(_fbA1)*COLUMNS(_fbA1),NA())";
                break;
            case FoldKind.ByRow:
                sb.Append("_fbA1,").Append(fold.Arrays[0].Text).Append(',');
                parameters.Add("INDEX(_fbA1,_fbK,0)");
                count = "ROWS(_fbA1)";
                break;
            case FoldKind.ByCol:
                sb.Append("_fbA1,").Append(fold.Arrays[0].Text).Append(',');
                parameters.Add("INDEX(_fbA1,0,_fbK)");
                count = "COLUMNS(_fbA1)";
                break;
            case FoldKind.MakeArray:
                sb.Append("_fbRows,").Append(fold.RowsArgument!.Text).Append(",_fbCols,")
                    .Append(fold.ColumnsArgument!.Text).Append(',');
                parameters.Add("INT((_fbK-1)/_fbCols)+1");
                parameters.Add("MOD(_fbK-1,_fbCols)+1");
                count = "_fbRows*_fbCols";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fold));
        }

        var columns = (parameters.Count + 1).ToString(CultureInfo.InvariantCulture);
        sb.Append($"_fbN,MIN({count},{max}),")
            .Append($"MAKEARRAY(_fbN,{columns},LAMBDA(_fbK,_fbCol,_fbCell(CHOOSE(_fbCol,")
            .Append(string.Join(",", parameters))
            .Append(",_fbFn(").Append(string.Join(",", parameters)).Append("))))))");
        return sb.ToString();
    }

    /// <summary>
    ///     The first step where <paramref name="condition" /> holds, over the Steps table: the
    ///     condition sees each parameter by its name and the body's value as <c>result</c> (an array
    ///     value as its ARRAYTOTEXT text), and a condition that errors counts as false. #N/A when no
    ///     step matches.
    /// </summary>
    public static string FirstStepWhereExpression(Fold fold, StepCondition condition)
    {
        var table = StepsTableExpression(fold);
        var headers = StepsHeaders(fold);
        if (condition.IsError)
            return $"LET(_fbT,{table},XMATCH(TRUE,ISERROR(TAKE(_fbT,,-1))))";

        var sb = new StringBuilder($"LET(_fbT,{table},XMATCH(TRUE,MAP(SEQUENCE(ROWS(_fbT)),LAMBDA(_fbK,LET(");
        var bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < headers.Count; i++)
        {
            if (!bound.Add(headers[i]))
                continue; // a parameter called "result" keeps the name
            sb.Append(headers[i]).Append(",INDEX(_fbT,_fbK,").Append((i + 1).ToString(CultureInfo.InvariantCulture))
                .Append("),");
        }

        var expression = condition.Expression!.Trim().TrimStart('=');
        sb.Append("IFERROR(AND(").Append(expression).Append("),FALSE))))))");
        return sb.ToString();
    }

    // ================================================================ evaluation

    /// <summary>The fold's step count at its outer folds' steps in <paramref name="ctx" />, or null when it can't be had.</summary>
    public async Task<int?> CountAsync(Fold fold, FoldContext ctx) =>
        AsInt(await CountResultAsync(fold, ctx).ConfigureAwait(false));

    /// <summary>The evaluation <see cref="CountAsync" /> reads the count from, for why there is none.</summary>
    public Task<EvalResult> CountResultAsync(Fold fold, FoldContext ctx) => EvaluateAsync(BuildCount(fold, ctx), ctx);

    /// <summary>Evaluates any span of <paramref name="formula" /> (typically inside the innermost fold's body) at the steps in <paramref name="ctx" />.</summary>
    public Task<EvalResult> EvaluateAtStepAsync(string formula, int start, int end, FoldContext ctx)
    {
        var sub = BuildAtStep(formula, start, end, ctx);
        return EvaluateAsync(sub, ctx);
    }

    /// <summary>The Steps table (#15) for <paramref name="fold" />, its outer folds at their steps in <paramref name="ctx" />.</summary>
    public async Task<StepsTable> StepsAsync(Fold fold, FoldContext ctx)
    {
        var result = await EvaluateAsync(BuildSteps(fold, ctx), ctx).ConfigureAwait(false);
        var rows = new List<IReadOnlyList<object?>>();
        if (!result.IsRefused && !result.IsError)
            for (var r = 0; r < result.Values.GetLength(0); r++)
            {
                var row = new object?[result.Values.GetLength(1)];
                for (var c = 0; c < row.Length; c++)
                    row[c] = result.Values[r, c];
                rows.Add(row);
            }

        // A MAP over arrays of different shapes is #N/A by design (CountExpression): say why.
        if (fold.Kind == FoldKind.Map && fold.Arrays.Count > 1 && result.ErrorText == "#N/A")
            result = EvalResult.Refused(ShapesDiffer, result.Formula, result.NodeStart, result.NodeEnd);
        return new StepsTable(StepsHeaders(fold), rows, result);
    }

    /// <summary>The first step (1-based) where <paramref name="condition" /> holds, or null when none does or it can't be evaluated.</summary>
    public async Task<int?> FirstStepWhereAsync(Fold fold, StepCondition condition, FoldContext ctx) =>
        AsInt(await FirstStepResultAsync(fold, condition, ctx).ConfigureAwait(false));

    /// <summary>The evaluation <see cref="FirstStepWhereAsync" /> reads the step from: #N/A when no step matches.</summary>
    public Task<EvalResult> FirstStepResultAsync(Fold fold, StepCondition condition, FoldContext ctx) =>
        EvaluateAsync(BuildFirstStepWhere(fold, condition, ctx), ctx);

    /// <summary>Evaluates each watch expression (#16) at the steps in <paramref name="ctx" />; see <see cref="BuildWatch" />.</summary>
    public async Task<IReadOnlyList<EvalResult>> WatchAsync(IReadOnlyList<string> expressions, FoldContext ctx,
        TextSpan? scope = null)
    {
        var results = new List<EvalResult>();
        foreach (var expression in expressions)
            results.Add(await EvaluateAsync(BuildWatch(expression, ctx, scope), ctx).ConfigureAwait(false));
        return results;
    }

    private Task<EvalResult> EvaluateAsync(SubExpression sub, FoldContext ctx)
    {
        if (sub.IsRefused)
            return Task.FromResult(EvalResult.Refused(sub.Refusal!, null, sub.NodeStart, sub.NodeEnd));
        if (sub.IsFunctionValued)
            return Task.FromResult(EvalResult.Function(sub.Formula, sub.NodeStart, sub.NodeEnd));
        return Continue(_evaluate(sub.Formula!, ctx.SourceAddress, ctx.WorkbookName, ctx.SheetName), sub);

        static async Task<EvalResult> Continue(Task<EvalResult> task, SubExpression sub) =>
            (await task.ConfigureAwait(false)) with { NodeStart = sub.NodeStart, NodeEnd = sub.NodeEnd };
    }

    /// <summary>A count or step number, or null when the result isn't one.</summary>
    internal static int? AsInt(EvalResult result) =>
        !result.IsRefused && result.Rows >= 1 && result.Cols >= 1 && result.Values.Length > 0
        && result.Values[0, 0] is double d && d >= 0 && d <= int.MaxValue
            ? (int)d
            : null;
}
