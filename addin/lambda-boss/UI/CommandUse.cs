using System.IO;

using LambdaBoss.Common;

namespace LambdaBoss.UI;

/// <summary>
///     How often each popup command was run, and which last, in a file of its own: it is written at
///     every command, and the settings file must not be, or one Excel would put back what another
///     has just changed in it. See <see cref="CommandOrder" /> for the text.
/// </summary>
internal static class CommandUse
{
    private static string FilePath => Path.Combine(Path.GetDirectoryName(Settings.SettingsPath)!, "command-use.txt");

    public static string Read()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
        }
        catch (Exception ex)
        {
            Logger.Info($"CommandUse: not read ({ex.Message})");
            return "";
        }
    }

    public static void Add(string command)
    {
        try
        {
            File.WriteAllText(FilePath, CommandOrder.Used(Read(), command));
        }
        catch (Exception ex)
        {
            Logger.Info($"CommandUse: not written ({ex.Message})");
        }
    }
}
