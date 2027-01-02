using System.Windows.Interop;
using System.Windows.Threading;

using ExcelDna.Integration;

using LambdaBoss.UI;
using LambdaBoss.UI.Theming;

using LambdaBoss.Common;

namespace LambdaBoss.Commands;

/// <summary>
///     Command handler for showing the Lambda popup and settings window.
///     Triggered by keyboard shortcut or ribbon buttons.
/// </summary>
public static class ShowLambdaPopupCommand
{
    private static LambdaPopup? _window;
    private static SettingsWindow? _settingsWindow;
    private static Dispatcher? _windowDispatcher;
    private static Thread? _windowThread;
    private static bool _hasBeenPositioned;
    private static bool _placedByLook;
    private static LibraryProvider? _provider;
    private static bool _dataLoaded;

    /// <summary>
    ///     Raised on the window thread after the settings window saves a change.
    /// </summary>
    public static event Action? SettingsSaved;

    private static readonly object ClosedGate = new();
    private static bool _closed;

    /// <summary>The add-in loads: windows may be opened (again).</summary>
    internal static void Open()
    {
        lock (ClosedGate)
            _closed = false;
    }

    public static void Cleanup()
    {
        // The formula bar starts the window thread from the thread pool, so it can still be starting here.
        Dispatcher? running;
        lock (ClosedGate)
        {
            _closed = true;
            running = _windowDispatcher;
        }

        // Not InvokeShutdown: it waits for a busy thread without a limit. The 2 s below are the limit.
        running?.BeginInvokeShutdown(DispatcherPriority.Send);

        if (_windowThread is { IsAlive: true })
        {
            if (!_windowThread.Join(TimeSpan.FromSeconds(2)))
                Logger.Info("The windows' thread hasn't ended after 2 s");
        }

        TypeAhead.Forget();
        _windowDispatcher = null;
        _windowThread = null;
        _window = null;
        _settingsWindow = null;
        _hasBeenPositioned = false;
        _provider = null;
        _dataLoaded = false;
    }

    [ExcelCommand]
    public static void ShowLambdaPopup()
    {
        var turn = 0;
        try
        {
            dynamic app = ExcelDnaUtil.Application;
            var excelHwnd = new IntPtr(app.Hwnd);

            _excelHwnd = excelHwnd;
            turn = HoldKeys(excelHwnd);

            // Scan Name Manager on the Excel main thread (COM-safe)
            var loaded = ScanLoadedLibraries();

            EnsureWindowThread();
            RefreshLook();
            TypeAhead.Opening();

            _windowDispatcher?.Invoke(() =>
            {
                if (_window == null)
                {
                    return;
                }

                if (_window.IsVisible)
                {
                    _window.Hide();
                }
                else
                {
                    // A look has its own place for the popup, so it goes there each time (#584).
                    // With the looks switched off again it goes back to the middle once.
                    if (!_hasBeenPositioned || Theme.Options.On || _placedByLook)
                    {
                        var wpfHwnd = new WindowInteropHelper(_window).EnsureHandle();
                        WindowPositioner.CenterOnExcel(excelHwnd, wpfHwnd);
                        _hasBeenPositioned = true;
                        _placedByLook = Theme.Options.On;
                    }

                    // Always refresh loaded state from Name Manager
                    _window.UpdateLoaded(loaded);
                    _window.ResetAndShow();

                    if (!_dataLoaded)
                    {
                        LoadDataAsync(loaded);
                    }
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Error("ShowLambdaPopup", ex);
        }
        finally
        {
            KeysOver(turn);
        }
    }

    /// <summary>
    ///     Opens the settings window. Called from the ribbon Settings button.
    /// </summary>
    public static void ShowSettings()
    {
        try
        {
            dynamic app = ExcelDnaUtil.Application;
            var excelHwnd = new IntPtr(app.Hwnd);

            EnsureWindowThread();
            RefreshLook();

            _windowDispatcher?.Invoke(() =>
            {
                if (_settingsWindow == null)
                    return;

                if (_settingsWindow.IsVisible)
                {
                    _settingsWindow.Activate();
                }
                else
                {
                    var wpfHwnd = new WindowInteropHelper(_settingsWindow).EnsureHandle();
                    WindowPositioner.CenterOnExcel(excelHwnd, wpfHwnd);
                    _settingsWindow.Show();
                    _settingsWindow.Activate();
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Error("ShowSettings", ex);
        }
    }

    /// <summary>
    ///     Clears cached data and re-fetches from all repos. Called from the ribbon Refresh button.
    /// </summary>
    public static void RefreshData()
    {
        _provider = null;
        _dataLoaded = false;

        try
        {
            EnsureWindowThread();

            _windowDispatcher?.Invoke(() =>
            {
                _window?.SetStatus("Refreshing libraries...");
            });

            LoadDataAsync(null, invalidateCache: true);
        }
        catch (Exception ex)
        {
            Logger.Error("RefreshData", ex);
        }
    }

    /// <summary>
    ///     Ensures the WPF STA thread is running and invokes <paramref name="action"/>
    ///     with its Dispatcher. Used by commands that need to show their own windows.
    /// </summary>
    public static void InvokeOnWindowThread(Action<Dispatcher> action)
    {
        EnsureWindowThread();
        RefreshLook();
        TypeAhead.Opening();
        if (_windowDispatcher != null)
            action(_windowDispatcher);
    }

    /// <summary>
    ///     From Excel's thread, first thing in a command that opens a window: what is typed from here
    ///     on is for that window. <see cref="KeysOver" /> ends it.
    /// </summary>
    /// <returns>What <see cref="KeysOver" /> needs to end it.</returns>
    internal static int HoldKeys(IntPtr excelHwnd)
    {
        if (!Theme.Options.On)
            return 0;
        TypeAhead.ReturnTo(excelHwnd);
        // The first time, the thread takes the keyboard before it builds its windows.
        _holdFirst = excelHwnd;
        EnsureWindowThread();
        var turn = TypeAhead.Turn;
        if (_holdFirst != IntPtr.Zero)
            _windowDispatcher?.Invoke(() =>
            {
                // The shortcut closes an open popup.
                if (_window is { IsVisible: true })
                    return;
                TypeAhead.Hold(excelHwnd);
                turn = TypeAhead.Turn;
            });
        _holdFirst = IntPtr.Zero;
        return turn;
    }

    /// <summary>From Excel's thread, last thing in such a command, whether or not a window came.</summary>
    internal static void KeysOver(int turn) => TypeAhead.Over(_windowDispatcher, turn);

    /// <summary>From Excel's thread, before a message box: it opens over Excel, with the keyboard.</summary>
    internal static void KeysBeforeMessage() => TypeAhead.BeforeMessage(_windowDispatcher);

    private static IntPtr _holdFirst;

    /// <summary>
    ///     From the popup: closes it and runs a command that opens a window of its own on Excel's
    ///     thread. What is typed meanwhile waits for that window.
    /// </summary>
    internal static void RunFromPopup(System.Windows.Window popup, Action command)
    {
        TypeAhead.Hold(_excelHwnd);
        var turn = TypeAhead.Turn;
        popup.Hide();
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            try
            {
                if (Theme.Options.On)
                    TypeAhead.ReturnTo(new IntPtr(((Microsoft.Office.Interop.Excel.Application)ExcelDnaUtil.Application).Hwnd));
                command();
            }
            finally
            {
                KeysOver(turn);
            }
        });
    }

    private static IntPtr _excelHwnd;

    /// <summary>
    ///     Before a window opens: the look may follow Windows' light or dark, and may place windows
    ///     beside the active cell, which only Excel's thread can find (#584).
    /// </summary>
    private static void RefreshLook()
    {
        Theme.Refresh();
        LookFrame.ActiveCell = null;
        if (!Theme.Options.On || Environment.CurrentManagedThreadId != ExcelDnaUtil.MainManagedThreadId)
            return;
        try
        {
            var app = (Microsoft.Office.Interop.Excel.Application)ExcelDnaUtil.Application;
            if (app.ActiveCell is { } cell)
                LookFrame.ActiveCell = NameSelectionReader.ScreenRect(app, cell);
        }
        catch (Exception ex)
        {
            Logger.Info($"Look: no active cell to open beside ({ex.GetBaseException().Message})");
        }
    }

    private static readonly object WindowThreadGate = new();

    private static void EnsureWindowThread()
    {
        // Check Formula can call this from the thread pool while Excel's thread calls it too.
        lock (WindowThreadGate)
            EnsureWindowThreadLocked();
    }

    private static void EnsureWindowThreadLocked()
    {
        if (_windowThread != null && _windowThread.IsAlive)
        {
            return;
        }

        lock (ClosedGate)
        {
            if (_closed)
                return;
        }

        var readyEvent = new ManualResetEventSlim(false);

        _windowThread = new Thread(() =>
        {
            NativeMethods.SetThreadDpiAwarenessContext(
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2);

            if (_holdFirst != IntPtr.Zero)
            {
                TypeAhead.Hold(_holdFirst);
                _holdFirst = IntPtr.Zero;
            }

            _window = new LambdaPopup();
            _window.LibraryLoadRequested += OnLibraryLoadRequested;

            _settingsWindow = new SettingsWindow();
            _settingsWindow.SettingsChanged += OnSettingsChanged;

            var dispatcher = Dispatcher.CurrentDispatcher; // the field can be empty again by the next line
            // Either Cleanup finds the dispatcher and stops it, or this thread finds the add-in closed and ends.
            lock (ClosedGate)
            {
                if (_closed)
                {
                    readyEvent.Set();
                    return;
                }

                _windowDispatcher = dispatcher;
            }

            dispatcher.UnhandledException += (_, e) =>
            {
                Logger.Error("WPF dispatcher", e.Exception);
                e.Handled = true;
            };

            readyEvent.Set();

            Dispatcher.Run();
        });

        _windowThread.SetApartmentState(ApartmentState.STA);
        _windowThread.IsBackground = true;
        _windowThread.Start();

        readyEvent.Wait();
    }

    private static async void LoadDataAsync(IReadOnlyList<ScannedLibrary>? loaded, bool invalidateCache = false)
    {
        try
        {
            _windowDispatcher?.Invoke(() => _window?.SetStatus("Loading libraries..."));

            _provider ??= CreateProvider();

            // Ribbon Refresh: drop the disk cache too, otherwise the rebuilt provider
            // just reads the same stale libraries back (#374).
            if (invalidateCache)
                await _provider.RefreshAsync(invalidateCache: true);

            var libraries = await _provider.GetLibrariesAsync();
            var lambdas = await _provider.GetAllLambdasAsync();

            _dataLoaded = true;
            var note = _provider.FallbackNote;

            _windowDispatcher?.Invoke(() =>
            {
                _window?.SetData(libraries, lambdas, loaded);
                _window?.ShowIdleStatus(note);
                // Refilter around whatever is typed; never clear it (#452 / popup race)
                _window?.OnDataArrived();
            });
        }
        catch (Exception ex)
        {
            Logger.Error("LoadDataAsync", ex);
            _windowDispatcher?.Invoke(() =>
                _window?.SetStatus("Failed to load libraries — check network"));
        }
    }

    /// <summary>
    ///     Builds a provider over the current settings, with a disk cache that honours CacheTtlMinutes.
    /// </summary>
    internal static LibraryProvider CreateProvider()
    {
        return new LibraryProvider(
            Settings.Current.EnabledRepos,
            cache: new SourceCache(ttl: Settings.Current.CacheTtl),
            localSources: Settings.Current.EnabledLocalSources);
    }

    private static void OnSettingsChanged(object? sender, EventArgs e)
    {
        // Invalidate cached data so next popup open re-fetches with updated repos
        _provider = null;
        _dataLoaded = false;
        SettingsSaved?.Invoke();
    }

    /// <summary>
    ///     Scans Name Manager comments on the Excel main thread: each library the workbook holds, with
    ///     its names and definitions, so the popup can mark a copy that's out of date (#452).
    /// </summary>
    private static IReadOnlyList<ScannedLibrary> ScanLoadedLibraries()
    {
        try
        {
            return LambdaLoader.ScanLoadedLibraries();
        }
        catch (Exception ex)
        {
            Logger.Error("ScanLoadedLibraries", ex);
            return Array.Empty<ScannedLibrary>();
        }
    }

    private static void OnLibraryLoadRequested(object? sender, LibraryLoadRequest request)
    {
        // Fetch and inject on a background thread, then inject via QueueAsMacro
        Task.Run(async () =>
        {
            try
            {
                _windowDispatcher?.Invoke(() =>
                    _window?.SetStatus($"Loading {request.DisplayName}..."));

                _provider ??= CreateProvider();

                IReadOnlyList<(string Name, string Formula)> lambdas;

                if (request.IsLocal)
                {
                    // Local sources always read fresh from disk — no cache
                    lambdas = _provider.LoadLocalLibrary(
                        request.LocalSourceConfig!, request.LibraryName, request.Prefix);
                }
                else
                {
                    // Always from GitHub when it answers; otherwise the newer saved copy (#452).
                    lambdas = await _provider.LoadLibraryAsync(
                        request.RepoConfig!, request.LibraryName, request.Prefix);
                }
                var loadNote = request.IsLocal ? null : _provider.FallbackNoteFor(request.LibraryName);

                ExcelAsyncUtil.QueueAsMacro(() =>
                {
                    try
                    {
                        // Scan existing names before injecting (for diff summary)
                        ScannedLibrary? existing = null;
                        try
                        {
                            var allScanned = LambdaLoader.ScanLoadedLibraries();
                            var sourceKey = request.IsLocal
                                ? request.LocalSourceConfig!.Path
                                : request.RepoConfig!.Url;
                            existing = allScanned.FirstOrDefault(s =>
                                string.Equals(s.LibraryName, request.LibraryName, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(
                                    s.RepoUrl.TrimEnd('/', '\\'),
                                    sourceKey.TrimEnd('/', '\\'),
                                    StringComparison.OrdinalIgnoreCase));
                        }
                        catch
                        {
                            // If scan fails, proceed without diff
                        }

                        var sourceLabel = request.IsLocal
                            ? request.LocalSourceConfig!.Path
                            : request.RepoConfig!.Url;
                        var comment = LambdaLoader.BuildComment(
                            sourceLabel, request.LibraryName, request.Prefix);

                        var added = 0;
                        var updated = 0;
                        var unchanged = 0;

                        foreach (var (name, formula) in lambdas)
                        {
                            // Classify change
                            if (existing != null && existing.Lambdas.TryGetValue(name, out var oldFormula))
                            {
                                if (string.Equals(formula, oldFormula, StringComparison.Ordinal))
                                    unchanged++;
                                else
                                    updated++;
                            }
                            else
                            {
                                added++;
                            }

                            LambdaLoader.InjectLambda(name, formula, comment);
                        }

                        Logger.Info($"Loaded {lambdas.Count} lambdas from '{request.DisplayName}' with prefix '{request.Prefix}'");
                        LambdaHints.OnLibraryLoaded(request.Prefix, lambdas.Select(l => l.Name));

                        // Build summary
                        var parts = new List<string>();
                        if (added > 0) parts.Add($"{added} new");
                        if (updated > 0) parts.Add($"{updated} updated");
                        if (unchanged > 0) parts.Add($"{unchanged} unchanged");
                        var summary = parts.Count > 0 ? string.Join(", ", parts) : $"{lambdas.Count} loaded";

                        // The popup has closed by now, so Excel's status bar says it too, with the name to type.
                        if (UI.Theming.Theme.Options.On)
                        {
                            var picked = request.Lambda is { } one
                                ? lambdas.Select(l => l.Name).FirstOrDefault(n =>
                                    n.Equals(one, StringComparison.OrdinalIgnoreCase)
                                    || n.EndsWith("." + one, StringComparison.OrdinalIgnoreCase))
                                : null;
                            StatusNote.Show((picked is null
                                ? $"{request.DisplayName} loaded: {summary}"
                                : $"{picked} is ready ({request.DisplayName}: {summary})")
                                + (loadNote is null ? "" : $". {loadNote}"), loadNote is null ? 6 : 15);
                        }

                        _windowDispatcher?.Invoke(() =>
                            _window?.SetStatus(loadNote is null
                                ? $"{request.DisplayName}: {summary}"
                                : $"{request.DisplayName}: {summary}. {loadNote}"));
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("OnLibraryLoadRequested/Inject", ex);
                        _windowDispatcher?.Invoke(() =>
                            _window?.SetStatus($"Error loading {request.DisplayName}"));
                    }
                });
            }
            catch (Exception ex)
            {
                Logger.Error("OnLibraryLoadRequested/Fetch", ex);
                _windowDispatcher?.Invoke(() =>
                    _window?.SetStatus($"Error fetching {request.DisplayName}"));
            }
        });
    }
}
