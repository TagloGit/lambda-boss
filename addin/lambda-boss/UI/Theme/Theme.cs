using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

using LambdaBoss.Common;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     Which family a window belongs to. The classic look gives each its own colours; every other
///     look treats them alike.
/// </summary>
public enum ThemeSurface
{
    /// <summary>The popup, the dialogs and Settings.</summary>
    Dialog,

    /// <summary>The windows that speak up beside the sheet: Check Formula, the example check, Names.</summary>
    Note,

    /// <summary>The formula bar (#543).</summary>
    Editor
}

/// <summary>
///     The one source of Lambda Boss's colours, type and spacing.
///     A window calls <see cref="Attach" /> in its constructor; from then on <c>{DynamicResource Lb.…}</c>
///     resolves in it, and it restyles itself when the look changes. Code that paints without
///     resources reads <see cref="Brush" /> and the others each time it paints, and listens to
///     <see cref="Changed" />. Everything here is safe on any thread.
/// </summary>
public static class Theme
{
    private static readonly object Gate = new();
    private static readonly List<WeakReference<FrameworkElement>> Attached = new();
    private static readonly ConditionalWeakTable<FrameworkElement, Attachment> Attachments = new();
    private static volatile ThemeValues[] _values = ThemeValues.Classic();
    private static volatile LookOptions _options = LookOptions.Classic;

    private sealed class Attachment
    {
        public ThemeSurface Surface;
        public ResourceDictionary? Dictionary;
        public Action? Changed;
    }

    /// <summary>
    ///     The look, text size, density or font changed. Raised on the thread that changed it: a
    ///     listener with its own windows goes through their dispatcher. Attached elements restyle
    ///     by themselves.
    /// </summary>
    public static event Action? Changed;

    /// <summary>
    ///     Gives <paramref name="root" /> the theme's resources, now and whenever they change. Call
    ///     it on the element's own thread, before or after its content is built.
    ///     <paramref name="onChanged" /> runs there after each later change, for whatever the
    ///     resources can't express (brushes set from code, a different arrangement).
    /// </summary>
    public static void Attach(FrameworkElement root, ThemeSurface surface = ThemeSurface.Dialog, Action? onChanged = null)
    {
        var attachment = new Attachment { Surface = surface, Changed = onChanged };
        lock (Gate)
        {
            Attachments.Remove(root);
            Attachments.Add(root, attachment);
            Attached.RemoveAll(w => !w.TryGetTarget(out var e) || ReferenceEquals(e, root));
            Attached.Add(new WeakReference<FrameworkElement>(root));
        }

        Apply(root, attachment);
    }

    public static Brush Brush(string key, ThemeSurface surface = ThemeSurface.Dialog) =>
        (Brush)_values[(int)surface].Resources[key];

    public static double Size(string key, ThemeSurface surface = ThemeSurface.Dialog) =>
        (double)_values[(int)surface].Resources[key];

    public static Thickness Space(string key, ThemeSurface surface = ThemeSurface.Dialog) =>
        (Thickness)_values[(int)surface].Resources[key];

    public static FontFamily CodeFont => (FontFamily)_values[0].Resources[ThemeKeys.CodeFont];

    public static bool IsDark(ThemeSurface surface = ThemeSurface.Dialog) => _values[(int)surface].IsDark;

    /// <summary>Wording for the classic look, and plainer wording for the others.</summary>
    internal static string Words(string classic, string plain) =>
        _options.On && !_options.Look.IsClassic ? plain : classic;

    /// <summary>The look in force.</summary>
    internal static LookOptions Options => _options;

    /// <summary>
    ///     Reads the look from the settings (and Windows' light or dark) and puts it in force if it
    ///     changed. Cheap: called each time a window is about to open.
    /// </summary>
    internal static void Refresh()
    {
        try
        {
            var options = LookOptions.From(Settings.Current);
            if (options != _options)
                Use(options);
        }
        catch (Exception ex)
        {
            Logger.Error("Theme.Refresh", ex);
        }
    }

    internal static void Use(LookOptions options)
    {
        _options = options;
        Use(ThemeValues.For(options));
    }

    /// <summary>Adds work to do after <paramref name="root" /> restyles, before its own onChanged.</summary>
    internal static void OnRestyle(FrameworkElement root, Action first)
    {
        if (!Attachments.TryGetValue(root, out var attachment))
            throw new InvalidOperationException("Attach first");
        var own = attachment.Changed;
        attachment.Changed = own == null ? first : () =>
        {
            first();
            own();
        };
    }

    private static void Apply(FrameworkElement root, Attachment attachment)
    {
        var dictionary = new ResourceDictionary();
        foreach (var pair in _values[(int)attachment.Surface].Resources)
            dictionary[pair.Key] = pair.Value;

        var merged = root.Resources.MergedDictionaries;
        var at = attachment.Dictionary == null ? -1 : merged.IndexOf(attachment.Dictionary);
        if (at >= 0)
            merged[at] = dictionary;
        else
            merged.Insert(0, dictionary);
        attachment.Dictionary = dictionary;
    }

    /// <summary>Puts new values in force and restyles every attached element, each on its own thread.</summary>
    internal static void Use(ThemeValues[] values)
    {
        List<FrameworkElement> roots = new();
        _values = values;
        lock (Gate)
        {
            Attached.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var weak in Attached)
                if (weak.TryGetTarget(out var root))
                    roots.Add(root);
        }

        foreach (var root in roots)
        {
            if (root.Dispatcher.CheckAccess())
                Restyle(root);
            else if (!root.Dispatcher.HasShutdownStarted)
                root.Dispatcher.BeginInvoke(new Action(() => Restyle(root)));
        }

        Changed?.Invoke();
    }

    private static void Restyle(FrameworkElement root)
    {
        try
        {
            if (!Attachments.TryGetValue(root, out var attachment))
                return;
            Apply(root, attachment);
            attachment.Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Logger.Error("Theme.Restyle", ex);
        }
    }
}
