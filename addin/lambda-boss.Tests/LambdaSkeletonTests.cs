using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     The LAMBDA skeleton (spec 0021): the signature read from a parameter's header text, and the
///     edit for the caret's place in a formula, against the real library headers.
/// </summary>
public class LambdaSkeletonTests
{
    private static readonly Lazy<LambdaHintCatalog> Catalog = new(() =>
    {
        var root = FindRepoRoot();
        var catalog = new LambdaHintCatalog();
        var lambdas = new List<LambdaInfo>();
        foreach (var (folder, name) in new[]
                 {
                     ("maps", "MAZE"), ("maps", "WALK"), ("maps", "CLUSTERAGG"), ("maps", "LABELCLUSTERS"),
                     ("functional", "EXPANDFRONTIER"), ("maps", "MOVECELL")
                 })
        {
            var content = File.ReadAllText(Path.Combine(root, "lambdas", folder, name + ".lambda"));
            lambdas.Add(new LambdaInfo { Name = name, Doc = LambdaDocParser.Parse(content) });
        }

        catalog.AddLibraryLambdas(lambdas);
        catalog.AddLoadedNames("maps", new[] { "maps.MAZE" });
        return catalog;
    });

    private static LambdaSkeletonEdit? Build(string prefix) => LambdaSkeleton.TryBuild(prefix, Catalog.Value.TryGetDoc);

    [Theory]
    [InlineData("LAMBDA(costFrom, costTo, cellFrom) returning step costs.", "costFrom,costTo,cellFrom")]
    [InlineData("Custom step rule: LAMBDA(cell, prevDir) returning a move", "cell,prevDir")]
    [InlineData("LAMBDA(v, ...) returning TRUE", "v")]
    [InlineData("LAMBDA(self, state, ...)", "self,state")]
    [InlineData("A LAMBDA(a, b)", "a,b")]
    // An example with a body is skipped for the signature after it.
    [InlineData("e.g. LAMBDA(c, c*2), or any LAMBDA(x, y)", "x,y")]
    [InlineData("e.g. LAMBDA(v, NOT(ISNUMBER(v))). Or LAMBDA(v)", "v")]
    public void SignatureFrom_ReadsTheNames(string description, string expected)
    {
        Assert.Equal(expected, string.Join(",", LambdaSkeleton.SignatureFrom(description)!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Per-cell step cost.")]
    [InlineData("e.g. LAMBDA(c, c*2)")]
    [InlineData("LAMBDA()")]
    [InlineData("LAMBDA(...)")]
    public void SignatureFrom_NoSignature_IsNull(string? description)
    {
        Assert.Null(LambdaSkeleton.SignatureFrom(description));
    }

    [Theory]
    // MAZE's Mazelam is its 8th argument.
    [InlineData("=MAZE(\"A1\", costs, , , , , , ", "Mazelam",
        "LAMBDA(costFrom, costTo, cellFrom, cellTo, distFrom, dirDelta, prevDir, )")]
    // WALK's Walklam, the 7th.
    [InlineData("=WALK(\"C3\", costs, mask, , , , ", "Walklam",
        "LAMBDA(cell, prevDir, distSoFar, stepNum, dirOK, dirCost, dirs, )")]
    [InlineData("=EXPANDFRONTIER(A1, ", "getNext", "LAMBDA(node, )")]
    [InlineData("=CLUSTERAGG(grid, ", "predicate", "LAMBDA(v, )")]
    [InlineData("=CLUSTERAGG(grid, , ", "link_fn", "LAMBDA(a, b, )")]
    [InlineData("=CLUSTERAGG(grid, , , ", "value_fn", "LAMBDA(v, )")]
    [InlineData("=CLUSTERAGG(grid, , , , ", "agg_fn", "LAMBDA(values, )")]
    [InlineData("=LABELCLUSTERS(cells, vals, ", "link_fn", "LAMBDA(a, b, )")]
    public void TryBuild_OnALambdaArgument_GivesTheSkeleton(string prefix, string parameter, string text)
    {
        var edit = Build(prefix);

        Assert.NotNull(edit);
        Assert.Equal(parameter, edit!.ParameterName);
        Assert.Equal(text, edit.Text);
        Assert.Equal(0, edit.Backspaces);
        Assert.Equal(1, edit.CaretFromEnd);
    }

    [Theory]
    // After a line break, the last line of a LET.
    [InlineData("=LET(\n  g, A1:E5,\n  WALK(\"A1\", g, , , , ,\n    ")]
    [InlineData("=LET(\r\n  g, A1:E5,\r\n  WALK(\"A1\", g, , , , , ")]
    // Nested brackets in earlier arguments, and inside a wrapping call.
    [InlineData("=WALK(INDEX(TOCOL(s), 1), IF(m = \"#\", 0, 1), (m <> \"#\") * (m <> \"x\"), , {\"D\",\"R\"}, , ")]
    [InlineData("=SUM(TAKE(WALK(\"A1\", MAP(g, LAMBDA(c, c * 2)), , , , , ")]
    // A string holding commas and brackets.
    [InlineData("=WALK(\"A1\", g, , \"x,(y\", , , ")]
    public void TryBuild_FindsWalklam_WhateverComesBefore(string prefix)
    {
        Assert.Equal("Walklam", Build(prefix)?.ParameterName);
    }

    [Fact]
    public void TryBuild_PrefixedName()
    {
        Assert.Equal("Mazelam", Build("=maps.MAZE(\"A1\", c, , , , , , ")?.ParameterName);
        Assert.Equal("Mazelam", Build("=maze(\"A1\", c, , , , , , ")?.ParameterName);
    }

    [Theory]
    [InlineData("=EXPANDFRONTIER(A1, L", 1)]
    [InlineData("=EXPANDFRONTIER(A1, LAM", 3)]
    [InlineData("=EXPANDFRONTIER(A1, lambda", 6)]
    [InlineData("=EXPANDFRONTIER(A1,\n  LAMB", 4)]
    public void TryBuild_PartlyTypedLambda_IsReplaced(string prefix, int backspaces)
    {
        var edit = Build(prefix);
        Assert.Equal(backspaces, edit?.Backspaces);
        Assert.Equal("LAMBDA(node, )", edit?.Text);
    }

    [Theory]
    // Not a LAMBDA argument.
    [InlineData("=MAZE(")]
    [InlineData("=MAZE(\"A1\", ")]
    [InlineData("=WALK(\"C3\", costs, mask, , , , , ")]
    [InlineData("=MOVECELL(\"A1\", ")]
    // Past the last parameter.
    [InlineData("=EXPANDFRONTIER(A1, x, , , , , , ")]
    // Native and unknown functions.
    [InlineData("=MAP(A1:A3, ")]
    [InlineData("=NOTALIB(A1, ")]
    // The argument already holds something.
    [InlineData("=EXPANDFRONTIER(A1, MYNEXT")]
    [InlineData("=EXPANDFRONTIER(A1, LAMBDA(")]
    [InlineData("=EXPANDFRONTIER(A1, LAM ")]
    // Not a formula, or outside any call.
    [InlineData("EXPANDFRONTIER(A1, ")]
    [InlineData("=1+")]
    [InlineData("")]
    public void TryBuild_ElsewhereIsNull(string prefix)
    {
        Assert.Null(Build(prefix));
    }

    [Fact]
    public void TryBuild_EveryLibraryLambdaArgument_HasASkeleton()
    {
        // Every parameter whose header text opens with a LAMBDA signature gets one: the action is
        // generic, read from the metadata.
        var root = FindRepoRoot();
        var found = 0;
        foreach (var file in Directory.GetFiles(Path.Combine(root, "lambdas"), "*.lambda", SearchOption.AllDirectories))
        {
            LambdaDoc doc;
            try
            {
                doc = LambdaDocParser.Parse(File.ReadAllText(file));
            }
            catch (FormatException)
            {
                continue;
            }

            foreach (var p in doc.Parameters)
                if (System.Text.RegularExpressions.Regex.IsMatch(p.Description, @"^(A |A predicate |Custom step rule: )?LAMBDA\([A-Za-z_]"))
                {
                    Assert.NotNull(LambdaSkeleton.SignatureFrom(p.Description));
                    found++;
                }
        }

        Assert.True(found >= 15, $"only {found} LAMBDA parameters found");
    }

    private static string FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable("LAMBDA_BOSS_ROOT") ?? "" })
        {
            var dir = start.Length == 0 ? null : new DirectoryInfo(start);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "lambdas")))
                dir = dir.Parent;
            if (dir != null) return dir.FullName;
        }

        throw new DirectoryNotFoundException("repo root");
    }
}
