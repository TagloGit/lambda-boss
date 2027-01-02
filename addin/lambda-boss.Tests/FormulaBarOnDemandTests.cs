using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Results;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>What F9 evaluates, and what pressing it again widens to (spec 0023, results on demand).</summary>
public class TargetLadderTests
{
    // | is the caret, [ ] the selection.
    private static TargetLadder? Of(string marked)
    {
        var open = marked.IndexOf('[');
        if (open >= 0)
        {
            var close = marked.IndexOf(']') - 1;
            return TargetLadder.Of(marked.Replace("[", "").Replace("]", ""), open, close, close);
        }

        var caret = marked.IndexOf('|');
        return TargetLadder.Of(marked.Remove(caret, 1), caret, caret, caret);
    }

    [Theory]
    [InlineData("=SUM(A1,MA|X(B1:B3))+1", "MAX(B1:B3)")]
    [InlineData("=SUM(A1,MAX(B1:B3)|)+1", "MAX(B1:B3)")]
    [InlineData("=SUM(A1,MAX(B1:B3))+1|", "SUM(A1,MAX(B1:B3))+1")] // at the end: the whole
    [InlineData("=|SUM(A1)+1", "SUM(A1)+1")] // at the start
    [InlineData("=A|1+SUM(B1)", "A1+SUM(B1)")] // in no call
    [InlineData("=SUM([A1+B1],2)", "A1+B1")]
    [InlineData("=[SUM](A1)+2", "SUM(A1)")] // a name means its call
    [InlineData("=MAP(A1:A3,LAMBDA(x,x|+1))", "MAP(A1:A3,LAMBDA(x,x+1))")] // a LAMBDA has no value
    [InlineData("=SUM(A1,MAX(B1|:B3", "MAX(B1:B3)")] // brackets still open
    [InlineData("=LET(a,1,b,[a*2]", "a*2")]
    public void FirstPress(string marked, string expected) => Assert.Equal(expected, Of(marked)!.Target.Expression);

    [Fact]
    public void AgainWidens_ShiftNarrows_AndBothStopAtTheEnds()
    {
        var l = Of("=SUM(A1,MAX(B1|,2))+1")!;
        Assert.Equal("SUM(A1,MAX(B1,2))", l.Wider().Target.Expression);
        Assert.Equal("SUM(A1,MAX(B1,2))+1", l.Wider().Wider().Target.Expression);
        Assert.Equal("SUM(A1,MAX(B1,2))+1", l.Wider().Wider().Wider().Target.Expression);
        Assert.Equal("MAX(B1,2)", l.Wider().Narrower().Narrower().Target.Expression);
    }

    [Fact]
    public void AtTheEnd_ShiftGoesInward() =>
        Assert.Equal("SUM(B1)", Of("=A1+SUM(B1)|")!.Narrower().Target.Expression);

    [Fact]
    public void ATextThatIsntAPartOfTheFormula_IsEvaluatedAsTheTextItIs()
    {
        var l = Of("=A1+[B1+C1]")!;
        Assert.True(l.Target.IsText);
        Assert.Equal("B1+C1", l.Target.Expression);
        Assert.False(Of("=[A1+B1]+C1")!.Target.IsText);
    }

    [Theory]
    [InlineData("=|")]
    [InlineData("=SUM([A1,B]1)")]
    [InlineData("=1+\"ab|")]
    public void Unreadable_IsNull(string marked) => Assert.Null(Of(marked));
}

public class ValueTextTests
{
    // Seen in Excel (VM, 1 Jan 2027): General in a 40-wide cell.
    [Theory]
    [InlineData(0.1 + 0.2, "0.3")]
    [InlineData(1.0 / 3, "0.333333333")]
    [InlineData(2000.0 / 3, "666.6666667")]
    [InlineData(12345678901, "12345678901")]
    [InlineData(123456789012, "1.23457E+11")]
    [InlineData(100000000000, "1E+11")]
    [InlineData(99999999999.9, "1E+11")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(0.00001, "0.00001")]
    [InlineData(0.00001234, "0.00001234")]
    [InlineData(0.000099999999999, "1E-04")]
    [InlineData(1.5E-9, "1.5E-09")]
    [InlineData(0.00012345678, "0.000123457")]
    [InlineData(1234567.891234, "1234567.891")]
    [InlineData(-1.0 / 3, "-0.333333333")]
    [InlineData(1E20, "1E+20")]
    public void General_AsExcelShowsIt(double value, string expected) => Assert.Equal(expected, ValueText.General(value));

    private static EvalResult Result(object?[,] values) => EvalResult.FromValue2(values, null, 1);

    [Fact]
    public void Literal_IsWhatExcelReadsBack()
    {
        var r = Result(new object?[,] { { 1.5, "say \"hi\"", true }, { null, -2146826246, "12" } });
        Assert.Equal("{1.5,\"say \"\"hi\"\"\",TRUE;0,#N/A,\"12\"}", ValueText.Literal(r, out var why));
        Assert.Null(why);
        Assert.Equal("0.3", ValueText.Literal(EvalResult.FromValue2(0.1 + 0.2, null, 1), out _));
    }

    [Fact]
    public void Literal_RefusesWhatAFormulaCantHold()
    {
        Assert.Null(ValueText.Literal(EvalResult.Function(null), out var function));
        Assert.NotNull(function);
        Assert.Null(ValueText.Literal(EvalResult.FromValue2(new string('a', 256), null, 1), out var text));
        Assert.Contains("255", text);
        Assert.Null(ValueText.Literal(EvalResult.FromValue2(new object[,] { { 1.0 } }, null, 1, 5000, 1), out var cut));
        Assert.Contains("5000×1", cut);
        Assert.Null(ValueText.Literal(EvalResult.FromValue2(new EvalError("#CALC!"), null, 1), out var calc));
        Assert.Contains("#CALC!", calc);
    }

    [Fact]
    public void Line_HasTheSizeThenTheFirstValues()
    {
        Assert.Equal("3×1  {2;4;6}", ValueText.Line(Result(new object?[,] { { 2.0 }, { 4.0 }, { 6.0 } })));
        Assert.Equal("\"12\"", ValueText.Line(EvalResult.FromValue2("12", null, 1)));
        Assert.Equal("3×1  {2;4;…", ValueText.Line(Result(new object?[,] { { 2.0 }, { 4.0 }, { 6.0 } }), max: 10));
        Assert.Equal("1×2  {1 Jan 2027,7}",
            ValueText.Line(Result(new object?[,] { { 46388.0, 7.0 } }), new[] { DateKind.Date, DateKind.None }));
    }

    [Fact]
    public void Tabbed_QuotesWhatWouldBreakTheGrid() =>
        Assert.Equal("1\t\"a\tb\"\r\n0\tx", ValueText.Tabbed(Result(new object?[,] { { 1.0, "a\tb" }, { null, "x" } })));
}

public class DateSourcesTests
{
    [Theory]
    [InlineData("=Sheet1!$B$2", "Sheet1", "B2", true)]
    [InlineData("=FILTER('My ''x'' sheet'!A1:C9,Sheet1!C1:C9=1)", "My 'x' sheet", "A1:C9", true)]
    [InlineData("=LET(d,Sheet1!A1:B3,TAKE(SORT(d),1))", "Sheet1", "A1:B3", false)]
    [InlineData("=XLOOKUP(1,Sheet1!A1:A3,Sheet1!B1:B3)", "Sheet1", "B1:B3", true)]
    [InlineData("=SORT(Sheet1!A1:B3,1,1,TRUE)", "Sheet1", "A1:B3", false)] // sorts columns
    public void TheCellsTheValuesComeFrom(string formula, string sheet, string address, bool byColumn)
    {
        var s = DateSources.Of(formula)!;
        Assert.Equal((sheet, address, byColumn), (s.Sheet, s.Address, s.ByColumn));
    }

    [Theory]
    [InlineData("=Sheet1!B2-Sheet1!B1")]
    [InlineData("=1+Sheet1!B2")]
    [InlineData("=COUNT(Sheet1!B2)")]
    [InlineData("=SEQUENCE(3)")]
    [InlineData("=IF(Sheet1!A1>0,Sheet1!B1,Sheet1!C1)")] // may be another cell's number
    [InlineData("=IFERROR(Sheet1!B1,50000)")]
    [InlineData("=VSTACK(Sheet1!B1,50000)")]
    [InlineData("=MAX(Sheet1!B1,50000)")]
    [InlineData("=XLOOKUP(1,Sheet1!A1:A3,Sheet1!B1:B3,50000)")]
    [InlineData("=FILTER(Sheet1!B1:B3,Sheet1!A1:A3=1,50000)")]
    public void Computed_IsNone(string formula) => Assert.Null(DateSources.Of(formula));

    [Theory]
    [InlineData("dd/mm/yyyy", "Date")]
    [InlineData("[$-809]d mmmm yyyy;@", "Date")]
    [InlineData("hh:mm", "Time")]
    [InlineData("[h]:mm", "None")]
    [InlineData("General", "None")]
    [InlineData("0.00\" days\"", "None")]
    [InlineData("#,##0;[Red]-#,##0", "None")]
    public void KindOf(string format, string expected) => Assert.Equal(expected, DateSources.KindOf(format).ToString());

    [Fact]
    public void MixedColumns_OnlyWhenTheyLineUp()
    {
        var mixed = new[] { DateKind.Date, DateKind.None };
        Assert.Equal(mixed, DateSources.Match(mixed, true, 2));
        Assert.Null(DateSources.Match(mixed, false, 2));
        Assert.Null(DateSources.Match(mixed, true, 3));
        Assert.Equal(new[] { DateKind.Date }, DateSources.Match(new[] { DateKind.Date, DateKind.Date }, false, 5));
    }
}

public class EvalGateTests
{
    [Theory]
    [InlineData("ask", "Free", false, false)]
    [InlineData("always", "Free", true, false)] // the value at the caret never costs undo
    [InlineData("ask", "Automatic", false, null)]
    [InlineData("ask", "Asked", false, null)]
    [InlineData("ask", "Confirmed", false, true)]
    [InlineData("ask", "Automatic", true, true)] // follows from a yes
    [InlineData("never", "Confirmed", true, null)]
    public void OnlyAYesSettlesIt(string option, string ask, bool agreed, bool? expected) =>
        Assert.Equal(expected, EvalGate.MayClearUndo(option, (EvalAsk)Enum.Parse(typeof(EvalAsk), ask), agreed));
}

public class EvalGateQueueTests
{
    private static EvalResult Took(double ms) => EvalResult.FromValue2(1.0, null, ms);

    [Fact]
    public async Task Automatic_OneAtATime_AndOnlyTheNewestOfThoseWaiting()
    {
        var gate = new EvalGate();
        var first = new TaskCompletionSource<EvalResult>();
        var ran = new List<string>();
        var newest = 1;
        Task<EvalResult> Ask(string name, int number, Task<EvalResult> result) =>
            gate.Run(EvalAsk.Automatic, () => number == newest, _ => { ran.Add(name); return result; });

        var a = Ask("a", 1, first.Task);
        newest = 2;
        var b = Ask("b", 2, Task.FromResult(Took(1)));
        newest = 3;
        var c = Ask("c", 3, Task.FromResult(Took(1)));
        Assert.Equal(new[] { "a" }, ran);

        first.SetResult(Took(1));
        await Task.WhenAll(a, b, c);
        Assert.Equal(new[] { "a", "c" }, ran);
        Assert.Same(EvalGate.Superseded, await b);
    }

    [Fact]
    public async Task APause_EndsOnlyWithAQuickOneAskedFor()
    {
        var gate = new EvalGate();
        await gate.Run(EvalAsk.Automatic, null, _ => Task.FromResult(Took(400)));
        Assert.True(gate.IsSlow);
        await gate.Run(EvalAsk.Automatic, null, _ => Task.FromResult(Took(1)));
        Assert.True(gate.IsSlow);
        await gate.Run(EvalAsk.Asked, null, _ => Task.FromResult(Took(1)));
        Assert.False(gate.IsSlow);
    }

    [Fact]
    public async Task ExcelNotAnswering_IsSlow()
    {
        var gate = new EvalGate();
        await gate.Run(EvalAsk.Automatic, null, _ => Task.FromResult(EvalResult.Refused(FormulaEvaluator.BusyRefusal)));
        Assert.True(gate.IsSlow);
    }
}

public class ReplaceRefusalTests
{
    [Theory]
    [InlineData("=SUM(1,2|,3)+", true)] // doesn't read as a whole: the part read was cut short
    [InlineData("=SUM(1,2|", true)]
    [InlineData("=SCAN(0,A1:A3,LAMBDA(a,x,a+[x]))", true)] // another value at each step
    [InlineData("=SCAN(0,[A1:A3],LAMBDA(a,x,a+x))", false)]
    [InlineData("=SUM(1,2|,3)+1", false)]
    public void OnlyAPartThatIsOneValueOfTheTextItself(string marked, bool refused)
    {
        var text = marked.Replace("[", "").Replace("]", "").Replace("|", "");
        var start = marked.IndexOfAny(new[] { '[', '|' });
        var end = marked.Contains("]") ? marked.IndexOf(']') - 1 : start;
        var target = TargetLadder.Of(text, start, end, end)!.Target;
        Assert.Equal(refused, ResultTargets.ReplaceRefusal(text, target) is not null);
    }
}

public class NearPlacementTests
{
    private static readonly PixelRect Screen = new(0, 0, 1000, 800);

    [Theory]
    [InlineData(100, 20, 100, 43)] // under the line
    [InlineData(950, 20, 700, 43)] // moved left to fit
    [InlineData(100, 700, 100, 497)] // no room below: above it
    public void NeverCoversTheLine(int x, int y, int left, int top)
    {
        var at = OverlayGeometry.Near(new PixelRect(x, y, 1, 20), 300, 200, Screen, 3);
        Assert.Equal((left, top), (at.Left, at.Top));
    }
}
