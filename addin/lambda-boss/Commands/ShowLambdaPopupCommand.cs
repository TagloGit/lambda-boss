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
internal static class T534 // TEMPORARY test switches for #534
{
    internal static readonly string Arms = Environment.GetEnvironmentVariable("LB534") ?? "";
    internal static bool Closing;
    internal static bool On(string arm) => Arms.Split(',').Contains(arm);
}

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

    public static void Cleanup()
    {
        if (_windowThread != null)
            Logger.Info($"T534 [{T534.Arms}] cleanup, window thread alive {_windowThread.IsAlive}");
        if (T534.On("nocleanup")) return;
        if (T534.On("close"))
            _windowDispatcher?.Invoke(() => { T534.Closing = true; _window?.Close(); _settingsWindow?.Close(); });
        _windowDispatcher?.InvokeShutdown();

        if (_windowThread is { IsAlive: true })
        {
            _windowThread.Join(TimeSpan.FromSeconds(T534.On("longjoin") ? 15 : 2));
            Logger.Info($"T534 after join alive {_windowThread.IsAlive}");
        }
        if (T534.On("gc")) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        if (T534.On("wait") && _windowThread != null) Thread.Sleep(4000);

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
        try
        {
            dynamic app = ExcelDnaUtil.Application;
            var excelHwnd = new IntPtr(app.Hwnd);

            // Scan Name Manager on the Excel main thread (COM-safe)
            var loaded = ScanLoadedLibraries();

            EnsureWindowThread();
            RefreshLook();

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
        if (_windowDispatcher != null)
            action(_windowDispatcher);
    }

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

        var readyEvent = new ManualResetEventSlim(false);

        _windowThread = new Thread(() =>
        {
            NativeMethods.SetThreadDpiAwarenessContext(
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2);

            if (T534.On("nostylus")) AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.DisableStylusAndTouchSupport", true);
            if (T534.On("soft")) System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            _window = new LambdaPopup();
            _window.LibraryLoadRequested += OnLibraryLoadRequested;

            _settingsWindow = new SettingsWindow();
            _settingsWindow.SettingsChanged += OnSettingsChanged;

            _windowDispatcher = Dispatcher.CurrentDispatcher;

            _windowDispatcher.UnhandledException += (_, e) =>
            {
                Logger.Error("WPF dispatcher", e.Exception);
                e.Handled = true;
            };

            readyEvent.Set();

            Dispatcher.Run();
            Logger.Info("T534 window thread's dispatcher ended");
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
