using System.Globalization;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>#579: a gathered row switched to the value it holds now.</summary>
public class GatherValueTests
{
    private readonly StubCellSource _source = new();
    private readonly Dictionary<string, object?[,]> _values = new();
    private readonly Dictionary<string, string> _lambdas = new(StringComparer.OrdinalIgnoreCase);

    private GatherValueTests Value(string a1, object? value) => Values(a1, new[,] { { value } });

    private GatherValueTests Values(string a1, object?[,] values)
    {
        _values[a1] = values;
        return this;
    }

    private GatherResult Gather(string sink, params (string Row, BindingRole Role)[] roles) =>
        Gather(sink, true, roles.Select(r => new RowState(Row(r.Row), RoleOverride: r.Role)).ToArray());

    private GatherResult Gather(string sink, bool next, params RowState[] rows)
    {
        var options = new GatherOptions(next, new TakenNames())
        {
            ReadValues = (c, _, _) => _values.TryGetValue(c.A1Address, out var v)
                ? new CellValues(v)
                : new CellValues(null, "Its value can't be read."),
            LambdaDefinition = n => _lambdas.TryGetValue(n, out var d) ? d : null
        };
        var at = _source.Ref(sink);
        return GatherEngine.Recompute(at, new[] { at }, _source, rows, options)!;
    }

    private FormulaRef Row(string a1)
    {
        if (a1.EndsWith("#")) return new FormulaRef(_source.Ref(a1[..^1]), IsSpilled: true);
        var ends = a1.Split(':');
        return new FormulaRef(_source.Ref(ends[0]), ends.Length > 1 ? _source.Ref(ends[1]) : null);
    }

    private static BindingRow RowOf(GatherResult r, string name) => r.Bindings.Single(b => b.Name == name);

    [Fact]
    public void Pattern_IsWrittenAsItsText_AndKeepsItsName()
    {
        _source.WithLabel("B1", "Pattern").WithLabel("B2", "x").WithLabel("A1", "Text").WithFormula("C2", "=REGEXEXTRACT(A2,B2,2)");
        Value("B2", "^(\\d+)\"x\"\\s");

        var r = Gather("C2", ("B2", BindingRole.Value));

        Assert.Empty(r.ValueProblems);
        Assert.Equal(BindingRole.Value, RowOf(r, "pattern").Role);
        Assert.Equal("\"^(\\d+)\"\"x\"\"\\s\"", RowOf(r, "pattern").Rhs);
        Assert.DoesNotContain("B2", r.SynthesisedLet);
    }

    [Fact]
    public void SavedAsALambda_TheValueIsInsideAndNotAParameter()
    {
        _source.WithLabel("A1", "Text").WithLabel("B1", "Pattern").WithFormula("C2", "=REGEXEXTRACT(A2,B2)");
        Value("B2", "\\d+");

        var r = Gather("C2", ("B2", BindingRole.Value));
        var lambda = GatherLambdaBuilder.Build("firstNumber", r.Bindings, r.Body!)!;

        Assert.Equal("=firstNumber(A2)", lambda.Call);
        Assert.Contains("pattern, \"\\d+\"", lambda.Formula);
        Assert.StartsWith("=LAMBDA(\n    text,", lambda.Formula);
    }

    [Fact]
    public void FormulaCell_TakesItsValue_AndWhatFedItGoes()
    {
        _source.WithLabel("A1", "Base").WithLabel("B1", "Total").WithFormula("B2", "=A2*2").WithFormula("C2", "=B2+1");
        Value("B2", 14.0);

        var r = Gather("C2", ("B2", BindingRole.Value));

        var row = Assert.Single(r.Bindings);
        Assert.Equal(("total", "14", true, true), (row.Name, row.Rhs, row.CanToggleRole, row.CanHardcode));
    }

    [Fact]
    public void BackToAReference_IsAsItWas()
    {
        _source.WithLabel("A1", "Base").WithFormula("B2", "=A2*2");
        Value("A2", 7.0);

        Assert.Equal(Gather("B2").SynthesisedLet, Gather("B2", ("A2", BindingRole.Input)).SynthesisedLet);
        Assert.Contains("base, 7", Gather("B2", ("A2", BindingRole.Value)).SynthesisedLet);
    }

    [Fact]
    public void Range_BecomesAnArrayConstant()
    {
        _source.WithLiteral("A2").WithLiteral("B2").WithLiteral("A3").WithLiteral("B3").WithFormula("D2", "=SUM(A2:B3)");
        Values("A2", new object?[,] { { 1.0, "a\"b" }, { true, -2.5 } });

        var r = Gather("D2", ("A2:B3", BindingRole.Value));

        Assert.Empty(r.ValueProblems);
        Assert.Equal("{1,\"a\"\"b\";TRUE,-2.5}", r.Bindings.Single().Rhs);
    }

    [Fact]
    public void Spill_BecomesAnArrayConstant_AndItsSlicesStillRead()
    {
        _source.WithLabel("A1", "Deal").WithFormula("A2", "=SEQUENCE(2)").WithSpill("A2", 2, 1).WithFormula("C2", "=A3+SUM(A2#)");
        Values("A2", new object?[,] { { 1.0 }, { 2.0 } });

        var r = Gather("C2", ("A2#", BindingRole.Value));

        Assert.Equal("{1;2}", RowOf(r, "deal").Rhs);
        Assert.Contains("INDEX(deal", r.SynthesisedLet);
    }

    [Fact]
    public void SwitchOff_NothingOffersAValue()
    {
        _source.WithLabel("A1", "Base").WithFormula("B2", "=A2*2");
        Value("A2", 7.0);

        var r = Gather("B2", false, new RowState(Row("A2"), RoleOverride: BindingRole.Value));

        Assert.All(r.Bindings, b => Assert.False(b.CanHardcode));
        Assert.Equal("A2", r.Bindings.Single().Rhs);
    }

    [Theory]
    [InlineData("=OFFSET(A2,1,0)", "OFFSET")]
    [InlineData("=ROW(A2)", "ROW")]
    [InlineData("=COUNTIF(A2,1)", "COUNTIF")]
    [InlineData("=SUMIFS(D1:D3,A2,1)", "SUMIFS")]
    [InlineData("=ABS(+A2)*0+COLUMN(A2)", "COLUMN")]
    [InlineData("=SUBTOTAL(9,A2)", "SUBTOTAL")]
    [InlineData("=AGGREGATE(9,6,A2)", "AGGREGATE")]
    [InlineData("=RANK(1,A2)", "RANK")]
    [InlineData("=CELL(\"address\",A2)", "CELL")]
    [InlineData("=LET(q,A2,ROW(q))", "ROW")]
    [InlineData("=LET(f,LAMBDA(r,ROW(r)),f(A2))", "ROW")]
    [InlineData("=ROW(IF(B2,A2,B2))", "ROW")]
    [InlineData("=OFFSET(INDEX(A2,1),1,0)", "OFFSET")]
    [InlineData("=SUM(MAP(A2,LAMBDA(c,ROW(c))))", "ROW")]
    [InlineData("=WHERE(1,A2)", "ROW")]
    [InlineData("=LAMBDA(r,ROW(r))(A2)", "ROW")]
    public void FunctionThatNeedsTheCell_IsRefusedByName(string formula, string function)
    {
        _source.WithFormula("F9", formula);
        _lambdas["WHERE"] = "=LAMBDA(n,r,n*ROW(r))";
        Value("A2", 5.0);

        var problem = Assert.Single(Gather("F9", ("A2", BindingRole.Value)).ValueProblems).Value;

        Assert.StartsWith(function + " ", problem);
    }

    [Theory]
    [InlineData("=COUNTIF(D1:D3,A2)")]
    [InlineData("=SUMIFS(D1:D3,E1:E3,A2)")]
    [InlineData("=OFFSET(D1,A2,0)")]
    [InlineData("=AGGREGATE(14,6,A2,1)")]
    [InlineData("=SUM(A2,1)")]
    [InlineData("=INDEX(D1:D3,A2)")]
    [InlineData("=ROW(D1)+A2")]
    [InlineData("=LET(f,LAMBDA(r,ROW(D1)+r),f(A2))")]
    [InlineData("=ROWS(A2)")]
    [InlineData("=LOOP(A2)")]
    [InlineData("=LAMBDA(r,r+1)(A2)")]
    [InlineData("=LAMBDA(a,b,a+b)(A2,D1)")]
    public void FunctionThatOnlyReadsTheValue_IsAllowed(string formula)
    {
        _source.WithFormula("F9", formula);
        _lambdas["LOOP"] = "=LAMBDA(n,IF(n<1,0,LOOP(n-1)+LOOP(n-2)))";
        Value("A2", 3.0);

        Assert.Empty(Gather("F9", ("A2", BindingRole.Value)).ValueProblems);
    }

    [Theory]
    [InlineData("5", "=SUM(A2,1)", true)]
    [InlineData(true, "=MAX(A2,1)", true)]
    [InlineData("5", "=A2+1", false)]
    [InlineData("5", "=OR(A2,TRUE)", true)]
    [InlineData(true, "=AND(A2,D1>3)", false)]
    [InlineData("2", "=LARGE(D1:D3,A2)", false)]
    [InlineData("5", "=SUMPRODUCT(--A2)", false)]
    [InlineData(5.0, "=SUM(A2,1)", false)]
    public void TextFedStraightToASum_IsRefused(object value, string formula, bool refused)
    {
        _source.WithFormula("F9", formula);
        Value("A2", value);

        Assert.Equal(refused, Gather("F9", ("A2", BindingRole.Value)).ValueProblems.Count == 1);
    }

    [Fact]
    public void Blank_TooManyCells_AndTooLong_AreRefusedWithAReason()
    {
        _source.WithFormula("F9", "=A2&\"\"").WithFormula("G9", "=SUM(B1:B2000)").WithFormula("H9", "=C2&\"\"");
        Value("A2", null).Value("C2", new string('a', 9000));

        Assert.Contains("blank", Gather("F9", ("A2", BindingRole.Value)).ValueProblems.Single().Value);
        Assert.Contains("2,000 cells", Gather("G9", ("B1:B2000", BindingRole.Value)).ValueProblems.Single().Value);
        Assert.Contains("8,192", Gather("H9", ("C2", BindingRole.Value)).ValueProblems.Single().Value);
    }

    [Theory]
    [InlineData(BindingRole.Step, true, "Input,Value,Step")]
    [InlineData(BindingRole.Input, true, "Step,Value,Input")]
    [InlineData(BindingRole.Input, false, "Value,Input")]
    public void AltI_FirstPressAsBefore_ThenTheValue_ThenBack(BindingRole first, bool hasFormula, string expected)
    {
        var seen = new List<BindingRole>();
        var role = first;
        do
        {
            role = GatherRoleCycle.Next(first, role, hasFormula, true);
            seen.Add(role);
        } while (role != first);

        Assert.Equal(expected, string.Join(",", seen));
    }

    [Fact]
    public void ResultCheck_ComparesShapeAndValues()
    {
        Assert.True(GatherResultCheck.Same(0.1 + 0.2, 0.3));
        Assert.True(GatherResultCheck.Same(new object?[,] { { 1.0, "a" } }, Array.CreateInstance(typeof(object), new[] { 1, 2 }, new[] { 1, 1 }) is var x && Fill((Array)x) ? x : x));
        Assert.False(GatherResultCheck.Same(1.0, "1"));
        Assert.False(GatherResultCheck.Same(1.0, 1.0001));
        Assert.False(GatherResultCheck.Same(new object?[,] { { 1.0 } }, 1.0));
        Assert.False(GatherResultCheck.Same(new object?[,] { { 1.0, 2.0 } }, new object?[,] { { 1.0 }, { 2.0 } }));

        static bool Fill(Array a)
        {
            a.SetValue(1.0, 1, 1);
            a.SetValue("a", 1, 2);
            return true;
        }
    }
}

public class ValueLiteralTests
{
    private static WrittenValue Write(object? v) => ValueLiteral.Write(new CellValues(new[,] { { v } }));

    [Theory]
    [InlineData("007", "\"007\"")]
    [InlineData("", "\"\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("C:\\d\\n", "\"C:\\d\\n\"")]
    [InlineData("a\nb", "\"a\nb\"")]
    [InlineData("=A1", "\"=A1\"")]
    [InlineData(true, "TRUE")]
    [InlineData(false, "FALSE")]
    [InlineData(0.0, "0")]
    [InlineData(-1.5, "-1.5")]
    [InlineData(1E+20, "1E+20")]
    [InlineData(46387.75, "46387.75")]
    [InlineData(unchecked((int)0x800A07FA), "#N/A")]
    [InlineData(unchecked((int)0x800A07D7), "#DIV/0!")]
    public void Scalars(object value, string expected) => Assert.Equal(expected, Write(value).Text);

    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    public void Numbers_ComeBackExactly_WhateverTheLocale(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            var random = new Random(579);
            var samples = new List<double> { 0.1 + 0.2, 1.0 / 3, -2.0 / 3, Math.PI, 1152921504606846976, 123456789.123456789, 1E-280 / 3 };
            for (var i = 0; i < 5000; i++)
                samples.Add((random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-200, 200)));
            foreach (var d in samples)
                Assert.Equal(d, ReadBack(Write(d).Text!));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // As Excel does: each literal to 15 significant digits, then one addition.
    private static double ReadBack(string text)
    {
        var parts = System.Text.RegularExpressions.Regex.Matches(text, @"[+-]?\d+(\.\d+)?(E[+-]\d+)?");
        Assert.Equal(text, string.Concat(parts.Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value)));
        var sum = 0.0;
        foreach (System.Text.RegularExpressions.Match m in parts)
        {
            Assert.True(m.Value.Split('E')[0].Trim('+', '-').Replace(".", "").TrimStart('0').Length <= 15);
            sum += double.Parse(m.Value, CultureInfo.InvariantCulture);
        }

        return sum;
    }

    [Theory]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(900)]
    public void LongText_IsSplitInto255AndJoined(int length)
    {
        var text = string.Concat(Enumerable.Range(0, length).Select(i => i % 7 == 0 ? "\"" : "é")).Substring(0, length - 1) + "z";
        var pieces = System.Text.RegularExpressions.Regex.Matches(Write(text).Text!, "\"((?:[^\"]|\"\")*)\"");

        Assert.All(pieces.Cast<System.Text.RegularExpressions.Match>(), m => Assert.True(m.Groups[1].Length <= 255));
        Assert.Equal(text, string.Concat(pieces.Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value.Replace("\"\"", "\""))));
    }

    [Fact]
    public void LongText_NeverSplitsAnEmoji()
    {
        var text = new string('a', 254) + "\U0001F600" + "b";

        Assert.Equal("\"" + new string('a', 254) + "\"&\"\U0001F600b\"", Write(text).Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(double.NaN)]
    [InlineData(1.7E+308)]
    [InlineData(unchecked((int)0x800A0802))] // #CALC!
    public void WhatExcelCantHold_IsRefused(object? value)
    {
        Assert.Null(Write(value).Text);
        Assert.NotNull(Write(value).Problem);
    }

    [Fact]
    public void Arrays()
    {
        Assert.Equal("{1,2;\"x\",#N/A}", Array(new object?[,] { { 1.0, 2.0 }, { "x", unchecked((int)0x800A07FA) } }).Text);
        Assert.Equal("{0.333333333333333,1}+{3.33066907387547E-16,0}", Array(new object?[,] { { 1.0 / 3, 1.0 } }).Text);
        Assert.NotNull(Array(new object?[,] { { 1.0 / 3, "x" } }).Problem);
        Assert.NotNull(Array(new object?[,] { { 1.0, null } }).Problem);
        Assert.NotNull(Array(new object?[,] { { 1.0, new string('a', 256) } }).Problem);

        static WrittenValue Array(object?[,] v) => ValueLiteral.Write(new CellValues(v));
    }
}
