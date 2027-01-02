using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar;

/// <summary>
///     Compiles code before its first use. .NET compiles each method when it's first called, and for the
///     first edit of a session that came to tens of milliseconds between a key and its letter.
/// </summary>
internal static class Precompile
{
    /// <summary>On a thread of its own, below the others: each method of the types and of the types in them.</summary>
    public static void Start(params Type[] types) =>
        new Thread(() => Run(types)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Formula bar precompile" }.Start();

    /// <summary>How many methods were compiled, or (Windows' own) looked up. One that can't be is left for its first call.</summary>
    internal static int Run(IEnumerable<Type> types)
    {
        const BindingFlags own = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var watch = Stopwatch.StartNew();
        var done = 0;
        var waiting = new Stack<Type>(types);
        while (waiting.Count > 0)
        {
            var type = waiting.Pop();
            foreach (var nested in type.GetNestedTypes(own))
                waiting.Push(nested);
            if (type.ContainsGenericParameters)
                continue;
            foreach (var method in type.GetMethods(own).Cast<MethodBase>().Concat(type.GetConstructors(own)))
            {
                var windows = (method.Attributes & MethodAttributes.PinvokeImpl) != 0;
                if (!windows && (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() is null))
                    continue;
                try
                {
                    if (windows)
                        Marshal.Prelink((MethodInfo)method); // finds it, doesn't call it
                    else
                        RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    done++;
                }
                catch (Exception ex)
                {
                    Logger.Info($"FormulaBar: {type.Name}.{method.Name} not compiled early ({ex.Message})");
                }
            }
        }

        Logger.Info($"FormulaBar: {done} methods compiled early in {watch.ElapsedMilliseconds} ms");
        return done;
    }
}
