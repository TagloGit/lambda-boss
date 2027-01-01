using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace LambdaBoss.Gallery;

/// <summary>
///     lambda-boss.Gallery.exe &lt;out-dir&gt; [name,name...] [look ...]
///     One PNG per window per look, and report.txt with each window's size, opening time and faults.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        var outDir = args.Length > 0 ? args[0] : "gallery";
        var filter = args.Length > 1 ? args[1] : "";
        Directory.CreateDirectory(outDir);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            File.WriteAllText(Path.Combine(outDir, "crash.txt"), e.ExceptionObject.ToString());
        var report = new List<string>();
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        // Drawn by the processor: with the VM's graphics a screen copy can catch a window half painted.
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        var backdrop = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowState = WindowState.Maximized,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8A, 0x94, 0x9E)),
            ShowInTaskbar = false
        };
        backdrop.Show();

        foreach (var look in Shown.From(args.Skip(2)))
        {
            foreach (var shot in Samples.All.Where(s => filter.Split(',').Any(f => s.Name.IndexOf(f, StringComparison.Ordinal) >= 0)))
            {
                Window? window = null;
                try
                {
                    backdrop.Activate();
                    Settle(40);
                    look.Apply();
                    var clock = Stopwatch.StartNew();
                    window = shot.Open();
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    if (!window.IsVisible)
                        window.Show();
                    Settle(0);
                    var opened = clock.ElapsedMilliseconds;
                    window.Left = 40;
                    window.Top = 40;
                    window.Activate();
                    shot.Prepare?.Invoke(window);
                    look.Then?.Invoke();
                    Settle(250);
                    var file = look.Name.Length == 0 ? shot.Name : $"{shot.Name}.{look.Name}";
                    Photograph(window, Path.Combine(outDir, file + ".png"));
                    report.Add($"== {file} {window.ActualWidth:0}x{window.ActualHeight:0} opened {opened} ms");
                    report.AddRange(Walk.Faults(window).Distinct().Select(f => "   " + f));
                }
                catch (Exception ex)
                {
                    report.Add($"== {shot.Name} {look.Name} FAILED {(ex.InnerException ?? ex)}");
                }

                window?.Hide();
                try
                {
                    window?.Close();
                }
                catch (InvalidOperationException)
                {
                    // Already closing: it closes itself when it loses focus.
                }
            }
        }

        File.WriteAllLines(Path.Combine(outDir, "report.txt"), report);
        app.Shutdown();
        return 0;
    }

    /// <summary>Lets layout, bindings and timers run for at least <paramref name="ms" />.</summary>
    private static void Settle(int ms)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (ms > 0)
                Thread.Sleep(15);
        } while (clock.ElapsedMilliseconds < ms);
    }

    private static void Photograph(Window window, string path)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (DwmGetWindowAttribute(hwnd, 9, out var r, Marshal.SizeOf<Rect>()) != 0)
            throw new InvalidOperationException("no window bounds");
        using var picture = new Bitmap(r.Right - r.Left, r.Bottom - r.Top, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(picture))
            g.CopyFromScreen(r.Left, r.Top, 0, 0, picture.Size);
        picture.Save(path, ImageFormat.Png);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
}
