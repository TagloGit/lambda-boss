using LambdaBoss.UI.Theming;

namespace LambdaBoss.Common;

internal static class WindowPositioner
{
    /// <summary>
    ///     Centers the WPF window over the Excel window using Win32 SetWindowPos.
    ///     Works entirely in physical pixels to avoid DPI context mismatches
    ///     between monitors with different scaling.
    /// </summary>
    public static void CenterOnExcel(IntPtr excelHwnd, IntPtr wpfHwnd)
    {
        // Look and feel (Labs, #584): the look or the settings may say where.
        if (LookFrame.TryPlace(excelHwnd, wpfHwnd))
        {
            return;
        }

        if (!NativeMethods.GetWindowRect(excelHwnd, out var excelRect))
        {
            return;
        }

        if (!NativeMethods.GetWindowRect(wpfHwnd, out var wpfRect))
        {
            return;
        }

        var wpfWidth = wpfRect.Width;
        var wpfHeight = wpfRect.Height;

        var left = excelRect.Left + ((excelRect.Width - wpfWidth) / 2);
        var top = excelRect.Top + ((excelRect.Height - wpfHeight) / 2);

        var monitor = NativeMethods.MonitorFromWindow(excelHwnd, NativeMethods.MonitorDefaultToNearest);
        var monitorInfo = NativeMethods.Monitorinfo.Create();
        NativeMethods.GetMonitorInfo(monitor, ref monitorInfo);
        var workArea = monitorInfo.rcWork;

        left = Math.Max(workArea.Left, Math.Min(left, workArea.Right - wpfWidth));
        top = Math.Max(workArea.Top, Math.Min(top, workArea.Bottom - wpfHeight));

        NativeMethods.SetWindowPos(wpfHwnd, IntPtr.Zero, left, top, 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    /// <summary>
    ///     Places the WPF window just below <paramref name="cell" /> (screen pixels), left edges
    ///     aligned, or above it when there's no room below; kept on the monitor's work area.
    /// </summary>
    public static void PlaceAtCell(IntPtr excelHwnd, IntPtr wpfHwnd, NativeMethods.Rect cell)
    {
        if (!NativeMethods.GetWindowRect(wpfHwnd, out var wpfRect))
        {
            return;
        }

        var monitor = NativeMethods.MonitorFromWindow(excelHwnd, NativeMethods.MonitorDefaultToNearest);
        var monitorInfo = NativeMethods.Monitorinfo.Create();
        NativeMethods.GetMonitorInfo(monitor, ref monitorInfo);
        var workArea = monitorInfo.rcWork;

        var left = cell.Left;
        var top = cell.Bottom + 2;
        if (top + wpfRect.Height > workArea.Bottom)
            top = cell.Top - wpfRect.Height - 2;

        left = Math.Max(workArea.Left, Math.Min(left, workArea.Right - wpfRect.Width));
        top = Math.Max(workArea.Top, Math.Min(top, workArea.Bottom - wpfRect.Height));

        NativeMethods.SetWindowPos(wpfHwnd, IntPtr.Zero, left, top, 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }
}
