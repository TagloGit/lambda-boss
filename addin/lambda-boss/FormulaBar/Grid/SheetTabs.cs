using System.Runtime.InteropServices;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     Which sheet tab is under the pointer, from Microsoft Active Accessibility: Excel's own tabs
///     answer as page tabs (role 37) in a tab list (role 60). Excel's thread only.
/// </summary>
internal static class SheetTabs
{
    private const int RolePageTab = 37;
    private const int RolePageTabList = 60;

    /// <summary>The sheet's name, or null when the point isn't on a tab.</summary>
    public static string? NameAt(int x, int y)
    {
        object? item = null;
        object? list = null;
        try
        {
            if (AccessibleObjectFromPoint(new Point { X = x, Y = y }, out item, out var child) != 0 || item is not IAccessible tab)
                return null;
            if (tab.get_accRole(child) is not RolePageTab)
                return null;
            list = tab.accParent;
            if (list is not IAccessible parent || parent.get_accRole(0) is not RolePageTabList)
                return null;
            return tab.get_accName(child);
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/sheet tab", ex);
            return null;
        }
        finally
        {
            Evaluation.HiddenSheetEvaluator.Release(list);
            Evaluation.HiddenSheetEvaluator.Release(item);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromPoint(Point point,
        [MarshalAs(UnmanagedType.Interface)] out object? accessible, [MarshalAs(UnmanagedType.Struct)] out object child);

    /// <summary>The first members of oleacc's IAccessible, in its order.</summary>
    [ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessible
    {
        [DispId(-5000)]
        object? accParent { [return: MarshalAs(UnmanagedType.IDispatch)] get; }

        [DispId(-5001)]
        int accChildCount { get; }

        [DispId(-5002)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? get_accChild([MarshalAs(UnmanagedType.Struct)] object child);

        [DispId(-5003)]
        [return: MarshalAs(UnmanagedType.BStr)]
        string? get_accName([MarshalAs(UnmanagedType.Struct)] object child);

        [DispId(-5004)]
        [return: MarshalAs(UnmanagedType.BStr)]
        string? get_accValue([MarshalAs(UnmanagedType.Struct)] object child);

        [DispId(-5005)]
        [return: MarshalAs(UnmanagedType.BStr)]
        string? get_accDescription([MarshalAs(UnmanagedType.Struct)] object child);

        [DispId(-5006)]
        [return: MarshalAs(UnmanagedType.Struct)]
        object? get_accRole([MarshalAs(UnmanagedType.Struct)] object child);
    }
}
