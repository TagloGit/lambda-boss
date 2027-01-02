using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     Spec 0009 / issues #271, #273 — <see cref="UnnestEngine" /> tests. The
///     non-LET path (#271) covers the worked example, function-only and
///     operator-only formulas, the single-root no-op, function-derived + calcN
///     naming with collision suffixing, Include-toggle inlining + re-parenting,
///     and round-trip safety through <see cref="LetParser" />. The existing-LET
///     path (#273) covers calc-binding + body explosion with value bindings and
///     binding order preserved, new-step insertion before each owning binding,
///     auto-naming around existing binding names, the already-decomposed no-op,
///     inner-lambda opacity, Include-toggle inlining, round-trip, and the
///     malformed-LET refusal. The bidirectional path (#285) covers promoting
///     existing calc bindings to toggleable binding-steps, re-nesting by
///     un-including them (single and all, with and without value bindings),
///     shared-binding sharing-vs-duplication, and name preservation.
/// </summary>
public class UnnestEngineTests
{
    private const string WorkedExample =
        "=ROUND(SQRT(SUMSQ(XLOOKUP(H94, t[City], t[[X-Coordinates]:[Y-Coordinates]]) - $I$92:$J$92)) * 100, 0)";

    // ---------------- bidirectional: re-nesting an unnested LET (#285) ----------------

    // A fully-unnested LET: every binding is a single call/operator referencing
    // earlier ones — exactly what /Unnest produces. The worked-example output.
    private const string UnnestedLet =
        "=LET(\n" +
        "    xlookup1, XLOOKUP(H94, t[City], t[[X-Coordinates]:[Y-Coordinates]]),\n" +
        "    calc1, xlookup1 - $I$92:$J$92,\n" +
        "    sumsq1, SUMSQ(calc1),\n" +
        "    sqrt1, SQRT(sumsq1),\n" +
        "    calc2, sqrt1 * 100,\n" +
        "    ROUND(calc2, 0)\n" +
        ")";

    // ---------------- worked example ----------------

    [Fact]
    public void Unnest_WorkedExample_ProducesSpecLeafFirstSteps()
    {
        var result = UnnestEngine.Unnest(WorkedExample);

        Assert.Null(result.Diagnostic);
        Assert.Collection(result.Steps,
            s => AssertStep(s, "xlookup1",
                "XLOOKUP(H94, t[City], t[[X-Coordinates]:[Y-Coordinates]])", UnnestStepOrigin.Function),
            s => AssertStep(s, "calc1", "xlookup1 - $I$92:$J$92", UnnestStepOrigin.Operator),
            s => AssertStep(s, "sumsq1", "SUMSQ(calc1)", UnnestStepOrigin.Function),
            s => AssertStep(s, "sqrt1", "SQRT(sumsq1)", UnnestStepOrigin.Function),
            s => AssertStep(s, "calc2", "sqrt1 * 100", UnnestStepOrigin.Operator));
    }

    [Fact]
    public void Unnest_WorkedExample_SynthesisesExpectedLet()
    {
        var result = UnnestEngine.Unnest(WorkedExample);

        const string expected =
            "=LET(\n" +
            "    xlookup1, XLOOKUP(H94, t[City], t[[X-Coordinates]:[Y-Coordinates]]),\n" +
            "    calc1, xlookup1 - $I$92:$J$92,\n" +
            "    sumsq1, SUMSQ(calc1),\n" +
            "    sqrt1, SQRT(sumsq1),\n" +
            "    calc2, sqrt1 * 100,\n" +
            "    ROUND(calc2, 0)\n" +
            ")";

        Assert.Equal(expected, result.SynthesisedLet);
    }

    // ---------------- function-only / operator-only ----------------

    [Fact]
    public void Unnest_FunctionOnlyFormula_NamesEachNestedCall()
    {
        var result = UnnestEngine.Unnest("=ROUND(SQRT(SUM(A1:A10)), 2)");

        // SUM is a 1–3 letter base, so the plain "sum1" looks like a cell
        // reference (Excel rejects it as a name); the namer separates it as
        // "sum_1". SQRT is longer, so "sqrt1" stands.
        Assert.Collection(result.Steps,
            s => AssertStep(s, "sum_1", "SUM(A1:A10)", UnnestStepOrigin.Function),
            s => AssertStep(s, "sqrt1", "SQRT(sum_1)", UnnestStepOrigin.Function));
        Assert.Contains("ROUND(sqrt1, 2)", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ShortFunctionNames_ProduceValidExcelNames()
    {
        // Every 1–3 letter function base + digits collides with the cell-ref
        // pattern; the namer must separate each so the dialog never flags an
        // auto-name as invalid.
        var result = UnnestEngine.Unnest("=ABS(MAX(LOG(A1), MIN(B1, C1)))");

        foreach (var step in result.Steps)
            Assert.True(
                ExcelNameValidator.Validate(step.Name).IsValid,
                $"Auto-name '{step.Name}' is not a valid Excel defined name.");
    }

    [Fact]
    public void Unnest_OperatorOnlyFormula_NamesEachOperatorCalcN()
    {
        var result = UnnestEngine.Unnest("=A1+B1*C1-D1");

        // ((A1 + (B1*C1)) - D1): the '-' is root (body); '*' then '+' are steps.
        Assert.Collection(result.Steps,
            s => AssertStep(s, "calc1", "B1 * C1", UnnestStepOrigin.Operator),
            s => AssertStep(s, "calc2", "A1 + calc1", UnnestStepOrigin.Operator));
        Assert.Contains("calc2 - D1", result.SynthesisedLet);
    }

    // ---------------- single-leaf / single-root no-op ----------------

    [Fact]
    public void Unnest_SingleRootOperator_ZeroStepsNoOp()
    {
        var result = UnnestEngine.Unnest("=A1+B1");

        Assert.Empty(result.Steps);
        Assert.Equal("=A1+B1", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_SingleLeaf_ZeroStepsNoOp()
    {
        var result = UnnestEngine.Unnest("=A1");

        Assert.Empty(result.Steps);
        Assert.Equal("=A1", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_LoneFunctionWithLeafArgs_ZeroSteps()
    {
        // The function IS the root → body; its leaf args nest nothing.
        var result = UnnestEngine.Unnest("=SUM(A1, B1)");

        Assert.Empty(result.Steps);
        Assert.Equal("=SUM(A1, B1)", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_BareRange_IsLeafNotStep()
    {
        // ':' is a reference operator — never a step.
        var result = UnnestEngine.Unnest("=A1:B5");

        Assert.Empty(result.Steps);
        Assert.Equal("=A1:B5", result.SynthesisedLet);
    }

    // ---------------- naming: function-derived, calcN, collision suffixing ----------------

    [Fact]
    public void Unnest_RepeatedFunction_EachGetsOwnSuffix()
    {
        var result = UnnestEngine.Unnest("=SQRT(A1) + SQRT(B1)");

        Assert.Collection(result.Steps,
            s => Assert.Equal("sqrt1", s.Name),
            s => Assert.Equal("sqrt2", s.Name));
        Assert.Contains("sqrt1 + sqrt2", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_NameCollidesWithWorkbookDefinedName_SuffixSkipsAhead()
    {
        var defined = new[] { "sumsq1", "calc1" };
        var result = UnnestEngine.Unnest(WorkedExample, defined);

        var sumsq = Assert.Single(result.Steps, s => s.Origin == UnnestStepOrigin.Function && s.OriginLabel == "SUMSQ");
        Assert.Equal("sumsq2", sumsq.Name);

        // Both operator steps must avoid the reserved 'calc1'.
        var calcs = result.Steps.Where(s => s.Origin == UnnestStepOrigin.Operator).Select(s => s.Name).ToList();
        Assert.Equal(new[] { "calc2", "calc3" }, calcs);
    }

    [Fact]
    public void Unnest_FunctionName_StripsXlfnPrefix()
    {
        var result = UnnestEngine.Unnest("=SUM(_xlfn.SEQUENCE(3))");

        var step = Assert.Single(result.Steps);
        Assert.Equal("sequence1", step.Name);
        Assert.Equal("_xlfn.SEQUENCE", step.OriginLabel);
    }

    // ---------------- include-toggle inlining + re-parenting ----------------

    [Fact]
    public void Recompute_UnIncludeOperatorStep_InlinesIntoParentAndReParentsChildren()
    {
        var initial = UnnestEngine.Unnest(WorkedExample);

        // Flip calc1 (the '-' operator) off; keep everything else.
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name != "calc1"))
            .ToList();

        var result = UnnestEngine.Recompute(WorkedExample, states);

        // calc1 row is still reported but excluded.
        var calc1 = Assert.Single(result.Steps, s => s.Name == "calc1");
        Assert.False(calc1.Include);

        // sumsq1 now inlines calc1's RHS — xlookup1 re-parents up into it.
        var sumsq = Assert.Single(result.Steps, s => s.Name == "sumsq1");
        Assert.Equal("SUMSQ(xlookup1 - $I$92:$J$92)", sumsq.Rhs);

        const string expected =
            "=LET(\n" +
            "    xlookup1, XLOOKUP(H94, t[City], t[[X-Coordinates]:[Y-Coordinates]]),\n" +
            "    sumsq1, SUMSQ(xlookup1 - $I$92:$J$92),\n" +
            "    sqrt1, SQRT(sumsq1),\n" +
            "    calc2, sqrt1 * 100,\n" +
            "    ROUND(calc2, 0)\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_UnIncludeAllSteps_NoOpRewrite()
    {
        var initial = UnnestEngine.Unnest(WorkedExample);
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, false))
            .ToList();

        var result = UnnestEngine.Recompute(WorkedExample, states);

        Assert.Equal(WorkedExample, result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_RenameStep_UsesCustomNameAndBodyReferencesIt()
    {
        var initial = UnnestEngine.Unnest(WorkedExample);
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name == "calc2" ? "dist" : s.Name))
            .ToList();

        var result = UnnestEngine.Recompute(WorkedExample, states);

        Assert.Single(result.Steps, s => s.Name == "dist");
        Assert.Contains("dist, sqrt1 * 100,", result.SynthesisedLet);
        Assert.Contains("ROUND(dist, 0)", result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_RenameClashesWithAutoSuffix_AutoNamesAvoidIt()
    {
        // Rename the first SQRT step to 'sqrt2'; the second must not also
        // auto-name to 'sqrt2'.
        var initial = UnnestEngine.Unnest("=SQRT(A1) + SQRT(B1)");
        var states = new List<UnnestRowState>
        {
            new(initial.Steps[0].Key, "sqrt2"),
            new(initial.Steps[1].Key, "") // empty → re-auto-name
        };

        var result = UnnestEngine.Recompute("=SQRT(A1) + SQRT(B1)", states);

        Assert.Equal("sqrt2", result.Steps[0].Name);
        Assert.NotEqual("sqrt2", result.Steps[1].Name);
    }

    // ---------------- round-trip through LetParser ----------------

    [Fact]
    public void Unnest_WorkedExample_RoundTripsThroughLetParser()
    {
        var result = UnnestEngine.Unnest(WorkedExample);

        var parsed = LetParser.Parse(result.SynthesisedLet);

        Assert.Equal(
            new[] { "xlookup1", "calc1", "sumsq1", "sqrt1", "calc2" },
            parsed.Bindings.Select(b => b.Name).ToArray());
        Assert.Equal("ROUND(calc2, 0)", parsed.Body);
        // Every binding RHS classifies as a calculation (function or operator).
        Assert.All(parsed.Bindings, b => Assert.True(b.IsCalculation));
    }

    // ---------------- scope: opaque LAMBDA / nested LET (#278) ----------------

    [Fact]
    public void Unnest_InnerLambda_KeptIntactAndNotDecomposed()
    {
        // BYROW's lambda binds 'r'; SUM(r) / MAX(r) inside it must NOT be
        // hoisted (they'd reference an unbound 'r' at the top level). The whole
        // lambda stays inline in byrow1's RHS.
        var result = UnnestEngine.Unnest("=ROUND(BYROW(A1:B3, LAMBDA(r, SUM(r) + MAX(r))), 2)");

        var step = Assert.Single(result.Steps);
        Assert.Equal("byrow1", step.Name);
        Assert.Equal("BYROW(A1:B3, LAMBDA(r, SUM(r) + MAX(r)))", step.Rhs);
        Assert.Contains("ROUND(byrow1, 2)", result.SynthesisedLet);

        // Round-trips, and no binding ever references the bound param 'r'.
        var parsed = LetParser.Parse(result.SynthesisedLet);
        Assert.Equal(new[] { "byrow1" }, parsed.Bindings.Select(b => b.Name).ToArray());
    }

    [Fact]
    public void Unnest_StructureAroundLambda_DecomposesButLeavesLambdaIntact()
    {
        // SQRT(A1:B3) (BYROW's first arg) is outside the lambda → a step;
        // AVERAGE / BYROW outside too → steps. SUM(r) inside the lambda stays.
        var result = UnnestEngine.Unnest(
            "=ROUND(AVERAGE(BYROW(SQRT(A1:B3), LAMBDA(r, SUM(r)))), 2)");

        Assert.Equal(
            new[] { "sqrt1", "byrow1", "average1" },
            result.Steps.Select(s => s.Name).ToArray());
        Assert.Equal("BYROW(sqrt1, LAMBDA(r, SUM(r)))",
            Assert.Single(result.Steps, s => s.Name == "byrow1").Rhs);

        // SUM(r) was never extracted as its own step.
        Assert.DoesNotContain(result.Steps, s => s.Rhs == "SUM(r)");
    }

    [Fact]
    public void Unnest_NestedDoubleLambda_AllParamDependentNodesStayInline()
    {
        // Mirrors the reported case: two nested lambdas (binds r, then a/b).
        // Everything inside either lambda must stay inline.
        const string formula =
            "=ROUND(BYROW(A1:B3, LAMBDA(r, SUM(PAIROP(r, LAMBDA(a, b, SQRT(SUMSQ(VSTACK(a, b)))), , 1)))), 2)";
        var result = UnnestEngine.Unnest(formula);

        var step = Assert.Single(result.Steps);
        Assert.Equal("byrow1", step.Name);
        // The full nested-lambda payload survives verbatim in the RHS.
        Assert.Contains("LAMBDA(a, b, SQRT(SUMSQ(VSTACK(a, b))))", step.Rhs);
        // None of the lambda-interior nodes leaked out as their own step
        // (a node "leaks" only if it became a step, i.e. carries that
        // OriginLabel — its appearance inside the kept lambda's RHS is fine).
        Assert.DoesNotContain(result.Steps,
            s => s.OriginLabel is "VSTACK" or "SUMSQ" or "PAIROP" or "SQRT" or "SUM");
    }

    [Fact]
    public void Unnest_NestedLetSubExpression_IsOpaque()
    {
        // A nested LET binds 'x' inside itself; the engine treats it as opaque
        // (it is never the root here, so the top-level refusal doesn't apply).
        var result = UnnestEngine.Unnest("=ROUND(LET(x, A1, x + 1), 2)");

        Assert.Null(result.Diagnostic);
        Assert.Empty(result.Steps);
        Assert.Equal("=ROUND(LET(x, A1, x + 1), 2)", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_RootLambda_ZeroStepsNoOp()
    {
        var result = UnnestEngine.Unnest("=LAMBDA(x, x + 1)");

        Assert.Null(result.Diagnostic);
        Assert.Empty(result.Steps);
        Assert.Equal("=LAMBDA(x, x + 1)", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ReportedFormula_DecomposesOuterNestKeepsLambdasIntact()
    {
        const string formula =
            "=ROUND(MIN(BIROW(HSTACK(IFS(SEQUENCE(6), \"Vienna\"), " +
            "PERMUTATIONS(XLOOKUP(G141:I141,t[Concat], t[City]),3)), " +
            "LAMBDA(r, SUM(PAIROP(r, LAMBDA(a,b, SQRT(SUMSQ(PAIROP(XV(VSTACK(a,b), " +
            "t[[City]:[Y-Coordinates]], {2,3}),,1)))*100),,1)))))+45,)";

        var result = UnnestEngine.Unnest(formula);

        Assert.Null(result.Diagnostic);

        // Outer (non-lambda) structure decomposes — e.g. the XLOOKUP inside HSTACK
        // becomes its own step.
        Assert.Contains(result.Steps, s => s.OriginLabel == "XLOOKUP");

        // Nothing from inside the lambdas leaks out as its own step.
        Assert.DoesNotContain(result.Steps,
            s => s.OriginLabel is "VSTACK" or "SUMSQ" or "XV" or "PAIROP" or "SQRT" or "SUM");
        // The param-dependent expression stays inline within the kept lambda.
        Assert.Contains("VSTACK(a, b)", result.SynthesisedLet);

        // The whole thing still round-trips through LetParser.
        var parsed = LetParser.Parse(result.SynthesisedLet);
        Assert.NotEmpty(parsed.Bindings);
    }

    // ---------------- existing-LET explosion (#273) ----------------

    [Fact]
    public void Unnest_ExistingLet_ExplodesCalcBindingsAndBodyPreservesValueBindings()
    {
        // a, A1 is a value binding → a toggleable input row (badged Value). b is
        // a calc binding → a binding-step under its own name; its RHS nests SQRT
        // (→ sqrt1 inserted before b); the body nests b * 2 (→ calc1 before body).
        var result = UnnestEngine.Unnest("=LET(a, A1, b, ROUND(SQRT(A2), 2), a + b * 2)");

        Assert.Null(result.Diagnostic);
        Assert.Collection(result.Steps,
            s => AssertStep(s, "a", "A1", UnnestStepOrigin.Value),
            s => AssertStep(s, "sqrt1", "SQRT(A2)", UnnestStepOrigin.Function),
            s => AssertStep(s, "b", "ROUND(sqrt1, 2)", UnnestStepOrigin.Function),
            s => AssertStep(s, "calc1", "b * 2", UnnestStepOrigin.Operator));

        const string expected =
            "=LET(\n" +
            "    a, A1,\n" +
            "    sqrt1, SQRT(A2),\n" +
            "    b, ROUND(sqrt1, 2),\n" +
            "    calc1, b * 2,\n" +
            "    a + calc1\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ExistingLet_NewStepsInsertedBeforeEachOwningBinding()
    {
        // Two calc bindings each nest a SQRT; each new step lands just before
        // its own binding and existing binding order is preserved.
        var result = UnnestEngine.Unnest("=LET(p, SQRT(A1) + 1, q, SQRT(B1) * 2, p + q)");

        // Each binding-step (p, q) sits just after the sub-step it owns.
        Assert.Collection(result.Steps,
            s => Assert.Equal("sqrt1", s.Name),
            s => Assert.Equal("p", s.Name),
            s => Assert.Equal("sqrt2", s.Name),
            s => Assert.Equal("q", s.Name));

        const string expected =
            "=LET(\n" +
            "    sqrt1, SQRT(A1),\n" +
            "    p, sqrt1 + 1,\n" +
            "    sqrt2, SQRT(B1),\n" +
            "    q, sqrt2 * 2,\n" +
            "    p + q\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ExistingLet_AutoNameAvoidsExistingBindingNames()
    {
        // 'sqrt1' is already a (value) binding name, so the SQRT step extracted
        // from r's RHS must skip ahead to 'sqrt2'.
        var result = UnnestEngine.Unnest("=LET(sqrt1, X1, r, SQRT(A2) + 1, r)");

        // sqrt1 is the value-binding input row; the SQRT sub-step skips ahead to
        // sqrt2 (avoiding the reserved sqrt1); r is the calc binding-step itself.
        Assert.Collection(result.Steps,
            s => Assert.Equal("sqrt1", s.Name),
            s => Assert.Equal("sqrt2", s.Name),
            s => Assert.Equal("r", s.Name));

        const string expected =
            "=LET(\n" +
            "    sqrt1, X1,\n" +
            "    sqrt2, SQRT(A2),\n" +
            "    r, sqrt2 + 1,\n" +
            "    r\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ExistingLet_AlreadyDecomposed_ShowsBindingStepsButIsNoOp()
    {
        // No calc binding RHS or body nests anything further, so there's nothing
        // to change: the LET is returned verbatim (no cosmetic re-spacing). Both
        // bindings are surfaced as toggleable rows — a as a Value input, b as a
        // function binding-step — so either can be inlined/re-nested.
        const string formula = "=LET(a, A1, b, SUM(a), a + b)";
        var result = UnnestEngine.Unnest(formula);

        Assert.Null(result.Diagnostic);
        Assert.Collection(result.Steps,
            s => AssertStep(s, "a", "A1", UnnestStepOrigin.Value),
            s =>
            {
                AssertStep(s, "b", "SUM(a)", UnnestStepOrigin.Function);
                Assert.Equal("SUM", s.OriginLabel);
            });
        Assert.Equal(formula, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ExistingLet_InnerLambdaStaysOpaque()
    {
        // ROUND wraps a BYROW whose lambda binds 'r'; BYROW becomes its own step
        // but the lambda interior (SUM(r) + MAX(r)) is never hoisted out.
        var result = UnnestEngine.Unnest(
            "=LET(a, A1, b, ROUND(BYROW(A1:B3, LAMBDA(r, SUM(r) + MAX(r))), 2), a + b)");

        // a is the value-binding input row; byrow1 is the exploded sub-step; b is
        // the calc binding-step itself.
        Assert.Collection(result.Steps,
            s => Assert.Equal("a", s.Name),
            // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
            s =>
            {
                Assert.Equal("byrow1", s.Name);
                Assert.Equal("BYROW(A1:B3, LAMBDA(r, SUM(r) + MAX(r)))", s.Rhs);
            },
            // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
            s =>
            {
                Assert.Equal("b", s.Name);
                Assert.Equal("ROUND(byrow1, 2)", s.Rhs);
            });
        Assert.DoesNotContain(result.Steps, s => s.OriginLabel is "SUM" or "MAX");

        const string expected =
            "=LET(\n" +
            "    a, A1,\n" +
            "    byrow1, BYROW(A1:B3, LAMBDA(r, SUM(r) + MAX(r))),\n" +
            "    b, ROUND(byrow1, 2),\n" +
            "    a + b\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_ExistingLet_UnIncludeNewStep_InlinesItBackIntoBody()
    {
        const string formula = "=LET(a, A1, b, ROUND(SQRT(A2), 2), a + b * 2)";
        var initial = UnnestEngine.Unnest(formula);

        // Drop calc1 (the body's 'b * 2'); keep sqrt1.
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name != "calc1"))
            .ToList();

        var result = UnnestEngine.Recompute(formula, states);

        var calc1 = Assert.Single(result.Steps, s => s.Name == "calc1");
        Assert.False(calc1.Include);

        const string expected =
            "=LET(\n" +
            "    a, A1,\n" +
            "    sqrt1, SQRT(A2),\n" +
            "    b, ROUND(sqrt1, 2),\n" +
            "    a + b * 2\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ExistingLet_SynthesisedLetRoundTripsThroughLetParser()
    {
        var result = UnnestEngine.Unnest("=LET(a, A1, b, ROUND(SQRT(A2), 2), a + b * 2)");

        var parsed = LetParser.Parse(result.SynthesisedLet);

        Assert.Equal(
            new[] { "a", "sqrt1", "b", "calc1" },
            parsed.Bindings.Select(b => b.Name).ToArray());
        Assert.Equal("a + calc1", parsed.Body);
        // 'a' is the only non-calculation (value) binding; the rest are steps.
        var a = Assert.Single(parsed.Bindings, b => b.Name == "a");
        Assert.False(a.IsCalculation);
    }

    [Fact]
    public void Unnest_MalformedLet_RefusesWithDiagnosticNoDialog()
    {
        // Even arg count → LetParser rejects it as a malformed LET.
        const string formula = "=LET(a, A1, b, B1)";
        var result = UnnestEngine.Unnest(formula);

        Assert.NotNull(result.Diagnostic);
        Assert.Equal(UnnestDiagnosticKind.MalformedLet, result.Diagnostic!.Kind);
        Assert.StartsWith("Could not parse LET formula:", result.Diagnostic.Message);
        Assert.Empty(result.Steps);
        Assert.Equal(formula, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_FullyUnnestedLet_ShowsEveryBindingAsToggleableStepNoOp()
    {
        // The reverse-direction entry point: a fully-unnested LET has no further
        // nesting to explode, but every calc binding is now surfaced as a
        // toggleable binding-step (under its own name), so the author can inline
        // (re-nest) any of them. With nothing toggled, the LET is a verbatim no-op.
        var result = UnnestEngine.Unnest(UnnestedLet);

        Assert.Null(result.Diagnostic);
        Assert.Equal(
            new[] { "xlookup1", "calc1", "sumsq1", "sqrt1", "calc2" },
            result.Steps.Select(s => s.Name).ToArray());
        Assert.All(result.Steps, s => Assert.True(s.Include));
        Assert.Equal(UnnestedLet, result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_UnnestedLet_UnIncludeOneBinding_NestsItIntoItsParent()
    {
        var initial = UnnestEngine.Unnest(UnnestedLet);

        // Inline calc2 (sqrt1 * 100); it folds into the body's ROUND.
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name != "calc2"))
            .ToList();

        var result = UnnestEngine.Recompute(UnnestedLet, states);

        const string expected =
            "=LET(\n" +
            "    xlookup1, XLOOKUP(H94, t[City], t[[X-Coordinates]:[Y-Coordinates]]),\n" +
            "    calc1, xlookup1 - $I$92:$J$92,\n" +
            "    sumsq1, SUMSQ(calc1),\n" +
            "    sqrt1, SQRT(sumsq1),\n" +
            "    ROUND(sqrt1 * 100, 0)\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);

        // The kept bindings retain their author-given names.
        Assert.Equal(
            new[] { "xlookup1", "calc1", "sumsq1", "sqrt1" },
            LetParser.Parse(result.SynthesisedLet).Bindings.Select(b => b.Name).ToArray());
    }

    [Fact]
    public void Recompute_UnnestedLet_UnIncludeAll_CollapsesToBareNestedFormula()
    {
        // Deselect-all on a LET with no value bindings collapses every step back
        // into one nested expression — the exact inverse of unnesting, recovering
        // the original worked-example formula byte-for-byte.
        var initial = UnnestEngine.Unnest(UnnestedLet);
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, false))
            .ToList();

        var result = UnnestEngine.Recompute(UnnestedLet, states);

        Assert.Equal(WorkedExample, result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_UnnestedLet_UnIncludeAll_InlinesValueBindingsToBareFormula()
    {
        // Fully nested means no LET at all: deselect-all inlines the value binding
        // (input) too, so even a LET with inputs round-trips to a bare formula.
        const string formula =
            "=LET(rate, 0.05, base1, A1 * rate, total, base1 + 10, total)";
        var initial = UnnestEngine.Unnest(formula);
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, false))
            .ToList();

        var result = UnnestEngine.Recompute(formula, states);

        Assert.Equal("=A1 * 0.05 + 10", result.SynthesisedLet);
        Assert.False(LetParser.IsLetFormula(result.SynthesisedLet));
    }

    // #610: a binding was whole under its name, so what goes in its place has to stay whole.
    [Theory]
    [InlineData("=LET(a, B1+1, b, a*3, b)", "=(B1 + 1) * 3")]
    [InlineData("=LET(a, B1-1, 500-a)", "=500 - (B1 - 1)")]
    [InlineData("=LET(a, B1*2, 500/a)", "=500 / (B1 * 2)")]
    [InlineData("=LET(a, B1+1, a^2)", "=(B1 + 1) ^ 2")]
    [InlineData("=LET(a, 2^3, 3^a)", "=3 ^ (2 ^ 3)")]
    [InlineData("=LET(a, B1^2, -a)", "=-(B1 ^ 2)")]
    [InlineData("=LET(a, B1^2, -a^3)", "=-(B1 ^ 2) ^ 3")]
    [InlineData("=LET(a, B1+1, a%)", "=(B1 + 1)%")]
    [InlineData("=LET(a, B1=102, a&\"!\")", "=(B1 = 102) & \"!\"")]
    [InlineData("=LET(a, B1=2, C1=a)", "=C1 = (B1 = 2)")]
    [InlineData("=LET(n, -5, n^2)", "=(-5) ^ 2")]
    [InlineData("=LET(n, -5, 2^n)", "=2 ^ (-5)")]
    [InlineData("=LET(a, -B1^2, 2^a)", "=2 ^ (-B1 ^ 2)")]
    [InlineData("=LET(a, B1+1, b, a, c, b, c*2)", "=(B1 + 1) * 2")]
    [InlineData("=LET(a, B1+1, LAMBDA(x, x*a))", "=LAMBDA(x, x * (B1 + 1))")]
    [InlineData("=LET(a, A1:C1 B:B, a:D4)", "=(A1:C1 B:B):D4")]
    public void Recompute_UnIncludedBinding_KeepsItsValueWithBrackets(string formula, string expected) =>
        Assert.Equal(expected, CollapseAll(formula));

    [Theory]
    [InlineData("=LET(a, B1*2, a+1)", "=B1 * 2 + 1")]
    [InlineData("=LET(a, B1+2, a-1)", "=B1 + 2 - 1")]
    [InlineData("=LET(a, B1*2, 1+a)", "=1 + B1 * 2")]
    [InlineData("=LET(a, B1+1, (a)*3)", "=(B1 + 1) * 3")]
    [InlineData("=LET(a, B1+1, MAX(a, 3))", "=MAX(B1 + 1, 3)")]
    [InlineData("=LET(a, SUM(B1:B3), a*3)", "=SUM(B1:B3) * 3")]
    [InlineData("=LET(a, (B1+1), a*3)", "=(B1 + 1) * 3")]
    [InlineData("=LET(a, \"x\"&B1, \"y\"&a)", "=\"y\" & \"x\" & B1")]
    [InlineData("=LET(a, B1&\"x\", a=\"102x\")", "=B1 & \"x\" = \"102x\"")]
    [InlineData("=LET(n, -5, 2*n)", "=2 * -5")]
    [InlineData("=LET(a, B1%, -a)", "=-B1%")]
    [InlineData("=LET(a, B1, a^2)", "=B1 ^ 2")]
    [InlineData("=LET(a, B1:B3, a C1:C3)", "=B1:B3 C1:C3")]
    public void Recompute_UnIncludedBinding_AddsNoBracketsItDoesNotNeed(string formula, string expected) =>
        Assert.Equal(expected, CollapseAll(formula));

    [Fact]
    public void Recompute_UnIncludedBinding_BracketsInTheStepsThatStay()
    {
        const string formula = "=LET(a, B1+1, b, a*3, b)";
        var states = UnnestEngine.Unnest(formula).Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name != "a")).ToList();

        var result = UnnestEngine.Recompute(formula, states);

        Assert.Equal("=LET(\n    b, (B1 + 1) * 3,\n    b\n)", result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_TrimmedRangesAndRangesToAt_AreKept() =>
        Assert.Equal("=(SUM(A1:.B9, $A.:.$B) + SUM(B1:@C9)) * 2",
            CollapseAll("=LET(a, SUM(A1:.B9, $A.:.$B) + SUM(B1:@C9), a*2)"));

    // #620: in Excel the sign comes before the power, so -B1^2 is (-B1)^2.
    [Theory]
    [InlineData("=-B1^2+1", "calc1, -B1 ^ 2,\n    calc1 + 1")]
    [InlineData("=LET(aa, B1, MAX(-aa^2, 3))", "calc1, -aa ^ 2,\n    MAX(calc1, 3)")]
    [InlineData("=0-B1^2", "calc1, B1 ^ 2,\n    0 - calc1")]
    [InlineData("=-(B1^2)", "calc1, B1 ^ 2,\n    -(calc1)")]
    [InlineData("=1+2^-B1", "calc1, 2 ^ -B1,\n    1 + calc1")]
    public void Unnest_SignBeforePower_StaysWithItsNumber(string formula, string expected) =>
        Assert.Contains(expected, UnnestEngine.Unnest(formula).SynthesisedLet);

    // #622: a negative exponent couldn't be read, so the name inside it was left behind.
    [Fact]
    public void Recompute_NegativeExponent_IsRead()
    {
        const string formula = "=LET(n, B1+1, k, 2^-n, k*3)";
        Assert.Equal("=2 ^ -(B1 + 1) * 3", CollapseAll(formula));

        var renamed = UnnestEngine.Unnest(formula).Steps
            .Select(s => new UnnestRowState(s.Key, s.Name == "n" ? "years" : s.Name)).ToList();
        Assert.Contains("k, 2 ^ -years,", UnnestEngine.Recompute(formula, renamed).SynthesisedLet);
    }

    // A part that stays a step is a name where the binding goes back, and a name needs no brackets.
    [Fact]
    public void Recompute_UnIncludedBinding_WithAKeptStepInside()
    {
        const string formula = "=LET(a, SUM(B1:B3)+1, a*3)";
        var states = UnnestEngine.Unnest(formula).Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name != "a")).ToList();

        Assert.Contains("(" + states[0].Name + " + 1) * 3", UnnestEngine.Recompute(formula, states).SynthesisedLet);
    }

    private static string CollapseAll(string formula)
    {
        var states = UnnestEngine.Unnest(formula).Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, false)).ToList();
        return UnnestEngine.Recompute(formula, states).SynthesisedLet;
    }

    [Fact]
    public void Recompute_LetWithInput_OneStepKept_KeepsLetWithInput()
    {
        // The LET reappears as soon as one step is kept. Keep the rate input and
        // base1, inline total — rate stays a named input feeding base1.
        const string formula =
            "=LET(rate, 0.05, base1, A1 * rate, total, base1 + 10, total)";
        var initial = UnnestEngine.Unnest(formula);

        // Keep rate (the input) and base1; inline total.
        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name is "rate" or "base1"))
            .ToList();

        var result = UnnestEngine.Recompute(formula, states);

        const string expected =
            "=LET(\n" +
            "    rate, 0.05,\n" +
            "    base1, A1 * rate,\n" +
            "    base1 + 10\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_SharedBinding_StaysSharedWhileIncluded()
    {
        // 'a' is referenced twice (in calc1 and c). While included it stays a
        // single shared binding — no duplication.
        var result = UnnestEngine.Unnest("=LET(a, SQRT(B1), c, a + a * 2, c + 1)");

        const string expected =
            "=LET(\n" +
            "    a, SQRT(B1),\n" +
            "    calc1, a * 2,\n" +
            "    c, a + calc1,\n" +
            "    c + 1\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_SharedBinding_UnIncluded_DuplicatesAtEachUseSite()
    {
        // Deliberately inlining a shared binding duplicates its RHS at every use
        // site (no CSE in v1) — the documented consequence of un-including it.
        const string formula = "=LET(a, SQRT(B1), c, a + a * 2, c + 1)";
        var initial = UnnestEngine.Unnest(formula);

        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name != "a"))
            .ToList();

        var result = UnnestEngine.Recompute(formula, states);

        const string expected =
            "=LET(\n" +
            "    calc1, SQRT(B1) * 2,\n" +
            "    c, SQRT(B1) + calc1,\n" +
            "    c + 1\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Unnest_ExistingLet_ValueBindingIsToggleableInputRow()
    {
        // The value binding 'in' is now surfaced as a toggleable input row
        // (badged Value), so it can be inlined like any other step.
        var result = UnnestEngine.Unnest(
            "=LET(in, E5#, ave, AVERAGE(in), BYROW(in, LAMBDA(r, IF(MAX(r) > ave, MAX(r), MIN(r)))))");

        Assert.Null(result.Diagnostic);
        Assert.Collection(result.Steps,
            s => AssertStep(s, "in", "E5#", UnnestStepOrigin.Value),
            s => AssertStep(s, "ave", "AVERAGE(in)", UnnestStepOrigin.Function));
    }

    [Fact]
    public void Recompute_InlineInputKeepCalcStep_InlinesInputEverywhereKeepsStep()
    {
        // Tim's case: inline the input 'in' (E5#) but keep the calc step 'ave'.
        // E5# folds into every use site (ave's RHS and the body), ave stays a
        // named binding referenced inside the lambda.
        const string formula =
            "=LET(in, E5#, ave, AVERAGE(in), BYROW(in, LAMBDA(r, IF(MAX(r) > ave, MAX(r), MIN(r)))))";
        var initial = UnnestEngine.Unnest(formula);

        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, s.Name != "in"))
            .ToList();

        var result = UnnestEngine.Recompute(formula, states);

        const string expected =
            "=LET(\n" +
            "    ave, AVERAGE(E5#),\n" +
            "    BYROW(E5#, LAMBDA(r, IF(MAX(r) > ave, MAX(r), MIN(r))))\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    [Fact]
    public void Recompute_InlineInputAndStep_CollapsesToBareFormula()
    {
        // Inlining both the input and the calc step fully nests it — no LET. The
        // calc step's AVERAGE(E5#) lands inside the lambda body (where /Unnest
        // can't currently re-extract it — that's the param-invariant hoisting of
        // issue #287).
        const string formula =
            "=LET(in, E5#, ave, AVERAGE(in), BYROW(in, LAMBDA(r, IF(MAX(r) > ave, MAX(r), MIN(r)))))";
        var initial = UnnestEngine.Unnest(formula);

        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name, false))
            .ToList();

        var result = UnnestEngine.Recompute(formula, states);

        Assert.Equal(
            "=BYROW(E5#, LAMBDA(r, IF(MAX(r) > AVERAGE(E5#), MAX(r), MIN(r))))",
            result.SynthesisedLet);
        Assert.False(LetParser.IsLetFormula(result.SynthesisedLet));
    }

    [Fact]
    public void Recompute_BindingStep_Rename_PropagatesToDownstreamReferences()
    {
        // Renaming a binding-step updates every downstream reference to it.
        const string formula = "=LET(a, SQRT(B1), b, a + 1, b * 2)";
        var initial = UnnestEngine.Unnest(formula);

        var states = initial.Steps
            .Select(s => new UnnestRowState(s.Key, s.Name == "a" ? "root" : s.Name))
            .ToList();

        var result = UnnestEngine.Recompute(formula, states);

        const string expected =
            "=LET(\n" +
            "    root, SQRT(B1),\n" +
            "    b, root + 1,\n" +
            "    b * 2\n" +
            ")";
        Assert.Equal(expected, result.SynthesisedLet);
    }

    // ---------------- guards ----------------

    [Fact]
    public void Unnest_MalformedFormula_RefusesWithDiagnostic()
    {
        var result = UnnestEngine.Unnest("=SUM(A1,");

        Assert.NotNull(result.Diagnostic);
        Assert.Equal(UnnestDiagnosticKind.MalformedFormula, result.Diagnostic!.Kind);
    }

    [Fact]
    public void Unnest_NullFormula_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => UnnestEngine.Unnest(null!));
    }

    private static void AssertStep(
        UnnestStepRow step, string name, string rhs, UnnestStepOrigin origin)
    {
        Assert.Equal(name, step.Name);
        Assert.Equal(rhs, step.Rhs);
        Assert.Equal(origin, step.Origin);
        Assert.True(step.Include);
    }

    [Theory]
    [InlineData("=LET(a, A1, LAMBDA(x, x+a))(5)")]
    [InlineData("=LET(a, A1, a*2)+1")]
    public void NoBodyWhenTheLetIsntTheWholeFormula(string formula) =>
        Assert.Null(UnnestEngine.Unnest(formula).Body);

    /// <summary>#584: a dialog that shows the rows and the body as the formula shows what Save writes.</summary>
    [Theory]
    [InlineData("=ROUND(SQRT(SUM(A1:A10)), 2)")]
    [InlineData("=ABS(MAX(LOG(A1), MIN(B1, C1)))")]
    [InlineData("=LET(a, SUM(A1:A3)*2, b, MAX(a, MIN(B1, B2)), ROUND(a+SQRT(b), 1))")]
    [InlineData("=LET(a, A1, b, a+1, b*2)")]
    public void RowsAndBodyAreTheFormula(string formula)
    {
        static string Bare(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
        static void Same(UnnestResult r)
        {
            var kept = r.Steps.Where(s => s.Include).ToList();
            var shown = kept.Count == 0
                ? "=" + r.Body
                : "=LET(" + string.Concat(kept.Select(s => $"{s.Name},{s.Rhs},")) + r.Body + ")";
            Assert.Equal(Bare(r.SynthesisedLet), Bare(shown));
        }

        var first = UnnestEngine.Unnest(formula);
        Same(first);
        for (var skip = 0; skip <= first.Steps.Count; skip++)
            Same(UnnestEngine.Recompute(formula, first.Steps.Select((s, i) => new UnnestRowState(s.Key, s.Name, i != skip && skip < first.Steps.Count)).ToList()));
    }
}
