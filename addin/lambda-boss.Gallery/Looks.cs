namespace LambdaBoss.Gallery;

/// <summary>The looks to photograph, by name.</summary>
internal sealed record Looks(string Name, Action Apply)
{
    public static IEnumerable<Looks> From(IEnumerable<string> names) => new[] { new Looks("", () => { }) };
}
