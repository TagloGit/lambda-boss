using System.Text.RegularExpressions;

namespace LambdaBoss;

/// <summary>What a piece of formula text is, for colouring it.</summary>
internal enum InkKind
{
    /// <summary>Spaces and line breaks.</summary>
    Plain,
    Function,
    Reference,

    /// <summary>A name the workbook defines.</summary>
    DefinedName,

    /// <summary>A name this formula's own LET or LAMBDA gives.</summary>
    LetName,
    Text,
    Number,
    Error,
    Punctuation
}

/// <summary>
///     Splits formula text into pieces to colour (#584), for showing only. Joined together the pieces
///     are always the text exactly; text that can't be read as a formula is one plain piece.
/// </summary>
internal static class FormulaInk
{
    private static readonly Regex Reference = new(
        @"!|\[|^\$?[A-Za-z]{1,3}\$?[0-9]{1,7}$|^\$[A-Za-z]{1,3}$", RegexOptions.CultureInvariant);

    /// <param name="names">Names given by the rest of the formula, when <paramref name="text" /> is a part of one.</param>
    public static IReadOnlyList<(string Text, InkKind Kind)> Split(string text, IEnumerable<string>? names = null)
    {
        IReadOnlyList<FormulaToken> tokens;
        try
        {
            tokens = FormulaParser.Tokenize(text);
        }
        catch (FormatException)
        {
            return new[] { (text, InkKind.Plain) };
        }

        var own = OwnNames(tokens);
        if (names != null)
            own.UnionWith(names);
        var pieces = new List<(string, InkKind)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Lead.Length > 0)
                pieces.Add((token.Lead, InkKind.Plain));
            if (token.Text.Length > 0)
                pieces.Add((token.Text, KindOf(token, i + 1 < tokens.Count ? tokens[i + 1] : null, own)));
        }

        return pieces;
    }

    private static InkKind KindOf(FormulaToken token, FormulaToken? next, HashSet<string> own)
    {
        switch (token.Type)
        {
            case FormulaTokenType.String:
                return InkKind.Text;
            case FormulaTokenType.Number or FormulaTokenType.Array:
                return InkKind.Number;
            case FormulaTokenType.Error:
                return InkKind.Error;
            case FormulaTokenType.Name when own.Contains(Bare(token.Text)):
                return InkKind.LetName;
            case FormulaTokenType.Name when next?.Type == FormulaTokenType.LParen && next.Lead.Length == 0:
                return InkKind.Function;
            case FormulaTokenType.Name when token.Text.ToUpperInvariant() is "TRUE" or "FALSE":
                return InkKind.Number;
            case FormulaTokenType.Name:
                return Reference.IsMatch(token.Text) ? InkKind.Reference : InkKind.DefinedName;
            default:
                return InkKind.Punctuation;
        }
    }

    /// <summary>The names every LET and LAMBDA in the text gives: those in a name's place, before a comma.</summary>
    private static HashSet<string> OwnNames(IReadOnlyList<FormulaToken> tokens)
    {
        var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Stack<(string Function, int Argument)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            switch (token.Type)
            {
                case FormulaTokenType.LParen:
                    open.Push((i > 0 && tokens[i - 1].Type == FormulaTokenType.Name ? tokens[i - 1].Text.ToUpperInvariant() : "", 0));
                    break;
                case FormulaTokenType.RParen when open.Count > 0:
                    open.Pop();
                    break;
                case FormulaTokenType.Comma when open.Count > 0:
                    var (function, argument) = open.Pop();
                    open.Push((function, argument + 1));
                    break;
                case FormulaTokenType.Name when open.Count > 0 && i + 1 < tokens.Count
                                                && tokens[i + 1].Type == FormulaTokenType.Comma
                                                && tokens[i - 1].Type is FormulaTokenType.LParen or FormulaTokenType.Comma:
                    var at = open.Peek();
                    if (at.Function == "LAMBDA" || (at.Function == "LET" && at.Argument % 2 == 0))
                        own.Add(Bare(token.Text));
                    break;
            }
        }

        return own;
    }

    /// <summary>An optional parameter without its brackets.</summary>
    private static string Bare(string name) =>
        name.Length > 2 && name[0] == '[' && name[name.Length - 1] == ']' ? name.Substring(1, name.Length - 2) : name;
}
