using LambdaBoss.FormulaBar.Editor;
using Xunit;

namespace LambdaBoss.Tests;

public class ForwardedKeysTests
{
    [Fact]
    public void WithNothingBefore_AKeyRunsAtOnce()
    {
        var ran = "";
        new ForwardedKeys().Add(() => ran += "1", isBehind: false, _ => ran += "later");
        Assert.Equal("1", ran);
    }

    [Fact]
    public void BehindOlderKeys_ItWaitsForThem_AndTheNextOneBehindIt()
    {
        var ran = "";
        Action? later = null;
        var keys = new ForwardedKeys();
        keys.Add(() => ran += "1", isBehind: true, a => later = a);
        keys.Add(() => ran += "2", isBehind: false, _ => ran += "twice");
        Assert.Equal("", ran);
        later!();
        Assert.Equal("12", ran);
        keys.Add(() => ran += "3", isBehind: false, _ => { });
        Assert.Equal("123", ran);
    }
}
