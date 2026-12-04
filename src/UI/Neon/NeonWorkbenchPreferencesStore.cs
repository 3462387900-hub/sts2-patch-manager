using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpirePatch;

internal static class NeonWorkbenchPreferencesStore
{
    internal const int DefaultModPageSizeLimit = 100;
    internal static IReadOnlyList<int> AllowedModPageSizeLimits { get; } =
        Array.AsReadOnly(new[] { 50, 100, 200, 300 });

    internal static int NormalizeModPageSizeLimit(int limit) =>
        AllowedModPageSizeLimits.Contains(limit) ? limit : DefaultModPageSizeLimit;

    const string FileName = "工作台偏好.json";
    const string PageSizeKey = "modPageSizeLimit";
    const int SchemaVersion = 1;

    internal static int LoadModPageSizeLimit(string dataRoot)
    {
        try
        {
            var data = Read(Path.Combine(dataRoot, FileName));
            return data?[PageSizeKey] is JsonValue value && value.TryGetValue<int>(out int limit)
                ? NormalizeModPageSizeLimit(limit) : DefaultModPageSizeLimit;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DefaultModPageSizeLimit;
        }
    }

    internal static void SaveModPageSizeLimit(string dataRoot, int limit)
    {
        var path = Path.Combine(dataRoot, FileName);
        var data = Read(path) ?? new JsonObject();
        data["schemaVersion"] ??= SchemaVersion;
        data[PageSizeKey] = NormalizeModPageSizeLimit(limit);

        Directory.CreateDirectory(dataRoot);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, data.ToJsonString());
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    static JsonObject? Read(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }
}
