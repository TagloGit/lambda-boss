using LambdaBoss.FormulaBar.Text;
using Xunit;

namespace LambdaBoss.Tests;

public class FunctionSignaturesTests
{
    [Fact]
    public void Table_CoversTheCommonFunctions_AllNative()
    {
        var names = FunctionSignatures.Names.ToList();
        Assert.True(names.Count >= 60, $"only {names.Count} signatures");
        Assert.All(names, n => Assert.True(ExcelFunctions.IsNative(n), n));
    }

    [Fact]
    public void Signature_ReadsOptionalAndRepeating()
    {
        var sig = FunctionSignatures.Signature("textjoin")!;
        Assert.Equal("TEXTJOIN", sig.Name);
        Assert.Equal(new[] { "delimiter", "ignore_empty", "text1", "[text2]" }, sig.Parameters.Select(p => p.Display));
        Assert.Equal(1, sig.RepeatingTail);
        Assert.Equal(new FunctionParameter("text3", true), sig.ParameterAt(4));
    }

    [Fact]
    public void ParameterAt_RepeatsPairs()
    {
        var ifs = FunctionSignatures.Signature("_xlfn.IFS")!;
        Assert.Equal(2, ifs.RepeatingTail);
        Assert.Equal("logical_test3", ifs.ParameterAt(4)!.Name);
        Assert.Equal("value_if_true3", ifs.ParameterAt(5)!.Name);
        Assert.Equal("logical_test4", ifs.ParameterAt(6)!.Name);
    }

    [Fact]
    public void ParameterAt_PastTheEndOfAFixedSignature_IsNull()
    {
        var filter = FunctionSignatures.Signature("FILTER")!;
        Assert.Equal(new FunctionParameter("if_empty", true), filter.ParameterAt(2));
        Assert.Null(filter.ParameterAt(3));
        Assert.Null(filter.ParameterAt(-1));
    }

    [Fact]
    public void UnknownFunction_HasNoSignature()
    {
        Assert.Null(FunctionSignatures.Signature("NOSUCHFUNCTION"));
    }
}
