using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Options;

/// <summary>
///     Changes one part of settings.json and leaves the rest as it is there: another Excel may have
///     saved since this one read it. A file that can't be read is never written over.
/// </summary>
internal static class SettingsFile
{
    /// <summary>False, with the file untouched, when it couldn't be read or written.</summary>
    public static bool Change(string path, Action<JsonObject> change)
    {
        string? temporary = null;
        try
        {
            var exists = File.Exists(path);
            // A new file says its popup key is settled, or the next start would move it.
            var root = exists
                ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("not an object")
                : new JsonObject { [nameof(Settings.PopupShortcutMoved)] = Settings.Current.PopupShortcutMoved };
            change(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            if (exists)
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/settings file", ex);
            try
            {
                if (temporary is not null)
                    File.Delete(temporary);
            }
            catch (Exception)
            {
                // Left behind: it does no harm.
            }

            return false;
        }
    }
}
