using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     What one of Excel's message boxes says, so the overlay can give Excel's own reason. Excel draws
///     its text itself, so it is read the way a screen reader does (MSAA). The dialog's own thread.
/// </summary>
internal static class DialogText
{
    private const uint ObjIdClient = 0xFFFFFFFC;
    private const int RoleStaticText = 41;
    private const int RoleText = 42;
    private const int RolePushButton = 43;
    private static readonly int[] Texts = { RoleStaticText, RoleText };
    private const int MaxDepth = 10;

    /// <summary>The text, without its question and its buttons, or null when it can't be read.</summary>
    public static string? Of(IntPtr dialog)
    {
        if (dialog == IntPtr.Zero)
            return null;
        try
        {
            var parts = new List<string>();
            var title = new StringBuilder(256);
            if (GetWindowText(dialog, title, title.Capacity) > 0
                && !title.ToString().StartsWith("Microsoft Excel", StringComparison.Ordinal))
                parts.Add(title.ToString());
            Collect(dialog, parts);
            EnumChildWindows(dialog, (h, _) =>
            {
                if (FormulaBarNative.ClassOf(h) is "NetUIHWND" or "NetUINativeHWNDHost" or "Static")
                    Collect(h, parts);
                return true;
            }, IntPtr.Zero);
            return Tidy(parts);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/dialog text", ex);
            return null;
        }
    }

    /// <summary>How many buttons it has to answer with, or null when that can't be read. The title bar's don't count.</summary>
    public static int? Buttons(IntPtr dialog)
    {
        try
        {
            var found = new List<string>();
            EnumChildWindows(dialog, (h, _) =>
            {
                if (FormulaBarNative.ClassOf(h) == "NetUIHWND")
                    Collect(h, found, RolePushButton);
                return true;
            }, IntPtr.Zero);
            Logger.Info($"FormulaBar: the dialog's buttons: {string.Join(" | ", found)}");
            return found.Count == 0 ? null : found.Count;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/dialog buttons", ex);
            return null;
        }
    }

    /// <summary>The parts once each, on one line, up to the first question or help offered. Pure.</summary>
    internal static string? Tidy(IEnumerable<string> parts)
    {
        var said = new List<string>();
        foreach (var part in parts)
            foreach (var line in part.Split('\n', '\r'))
            {
                var text = line.Trim();
                if (text.EndsWith("?", StringComparison.Ordinal))
                    break;
                if (text.Length > 3 && !said.Contains(text))
                    said.Add(text);
            }

        return said.Count == 0 ? null : string.Join(" ", said);
    }

    private static void Collect(IntPtr window, List<string> parts, params int[] roles)
    {
        var iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71"); // IAccessible
        if (AccessibleObjectFromWindow(window, ObjIdClient, ref iid, out var root) == 0 && root is not null)
            Collect(root, parts, 0, roles.Length == 0 ? Texts : roles);
    }

    private static void Collect(object node, List<string> parts, int depth, int[] roles)
    {
        if (depth > MaxDepth)
            return;
        Add(node, 0, parts, roles);
        var count = Get(node, "accChildCount") is int n ? Math.Min(n, 100) : 0;
        if (count == 0)
            return;
        var children = new object?[count];
        if (AccessibleChildren(node, 0, count, children, out var got) < 0)
            return;
        for (var i = 0; i < got; i++)
            if (children[i] is int id)
                Add(node, id, parts, roles);
            else if (children[i] is { } child && Marshal.IsComObject(child))
                Collect(child, parts, depth + 1, roles);
    }

    private static void Add(object node, int child, List<string> parts, int[] roles)
    {
        if (Get(node, "accRole", child) is int role && roles.Contains(role)
            && Get(node, "accName", child) is string name)
            parts.Add(name);
    }

    private static object? Get(object node, string property, params object[] args)
    {
        try
        {
            return node.GetType().InvokeMember(property, BindingFlags.GetProperty, null, node, args, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or NotImplementedException
                                       or ArgumentException or MissingMemberException)
        {
            return null;
        }
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(IntPtr window, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object? accessible);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren([MarshalAs(UnmanagedType.IDispatch)] object container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object?[] children, out int obtained);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
}
