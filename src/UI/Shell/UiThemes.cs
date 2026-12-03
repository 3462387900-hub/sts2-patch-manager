using System.IO;

namespace SpirePatch;

internal static class UiThemes
{
    internal const string Neon = "neon";

    // Neon is the only UI. The historical preference is never read or written
    // at startup so an earlier build can still use the original file.
    internal static string SettingsPath(string root) => Path.Combine(root, "界面主题.json");
}
