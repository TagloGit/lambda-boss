using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     A name for a dispatcher operation that says whose it is. WPF's own says "timer" for every timer, and the
///     same for everything posted through one method or going on after an <c>await</c>. Reads WPF's private
///     fields: what isn't found leaves a poorer name. Slow, so only for work that was slower.
/// </summary>
internal static class WorkName
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static string Of(DispatcherOperation operation)
    {
        try
        {
            return $"{Of(Read(operation, "_method") as Delegate, Read(operation, "_args"))} ({operation.Priority})";
        }
        catch (Exception ex)
        {
            return $"unnamed: {ex.GetType().Name} ({operation.Priority})";
        }
    }

    private static string Of(Delegate? method, object? args)
    {
        if (method is null)
            return "unknown";
        if (method.Target is DispatcherTimer timer)
            return Read(timer, "Tick") is Delegate tick ? OfTimer(timer, tick) : "a timer";
        var inner = Inner(args, 0) ?? Inner(method, 0) ?? method;
        // A lambda can hold an action that isn't what it runs: so both, unless the outer one is the framework's.
        return ReferenceEquals(inner, method) || method.Method.DeclaringType?.Assembly != typeof(WorkName).Assembly && !IsGenerated(method.Method.DeclaringType!)
            ? Of(inner)
            : $"{Of(inner)} through {Of(method)}";
    }

    /// <summary>By the field that holds it, which says more than a lambda's number.</summary>
    private static string OfTimer(DispatcherTimer timer, Delegate tick)
    {
        var field = tick.Target?.GetType().GetFields(Fields).FirstOrDefault(f => typeof(DispatcherTimer).IsAssignableFrom(f.FieldType) && ReferenceEquals(f.GetValue(tick.Target), timer));
        return field is null ? Of(Inner(tick, 0) ?? tick) : $"{Owner(field.DeclaringType!)}.{field.Name}";
    }

    /// <summary>What a wrapper runs in the end: an action kept by a lambda, or the method that goes on after its await.</summary>
    private static object? Inner(object? wrapper, int depth)
    {
        if (wrapper is null || depth > 6)
            return null;
        if (wrapper is IAsyncStateMachine)
            return wrapper;
        var holder = wrapper is Delegate d ? d.Target : wrapper;
        if (holder is IAsyncStateMachine)
            return holder;
        if (holder is null || !(IsGenerated(holder.GetType()) || holder.GetType().Assembly == typeof(Action).Assembly))
            return wrapper as Delegate;
        foreach (var field in holder.GetType().GetFields(Fields))
            if ((typeof(Delegate).IsAssignableFrom(field.FieldType) || field.FieldType == typeof(IAsyncStateMachine))
                && Inner(field.GetValue(holder), depth + 1) is { } inner)
                return inner;
        return wrapper as Delegate;
    }

    private static string Of(object work) => work is Delegate d
        ? $"{(d.Method.DeclaringType is { } type ? Owner(type) : "?")}.{Plain(d.Method.Name)}"
        : $"{Owner(work.GetType())}.{Plain(work.GetType().Name)} after an await";

    private static string Owner(Type type)
    {
        while (IsGenerated(type) && type.DeclaringType is { } outer)
            type = outer;
        return type.Name;
    }

    private static bool IsGenerated(Type type) => type.Name.StartsWith("<", StringComparison.Ordinal);

    /// <summary>The compiler's <c>&lt;Post&gt;b__3_1</c> as <c>Post#3_1</c>.</summary>
    private static string Plain(string name)
    {
        var end = name.IndexOf('>');
        if (end < 1 || name[0] != '<')
            return name;
        var number = name.Substring(end + 1).TrimStart('b', 'd', '_');
        return name.Substring(1, end - 1) + (number.Length > 0 ? "#" + number : "");
    }

    private static object? Read(object from, string field) => from.GetType().GetField(field, Fields)?.GetValue(from);
}
