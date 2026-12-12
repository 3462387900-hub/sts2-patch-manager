using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace SpirePatch;

internal enum SnapshotChangeKind { Add, Replace, Remove }

internal sealed record SnapshotPathChange(string Tree, string RelativePath, SnapshotChangeKind Kind, string? ModId = null)
{
    public string DisplayPath => (Tree == "mods" ? "mods" : ModManager.StorageName) + "/" + RelativePath;
}

internal sealed record SnapshotModState(string Id, string Name, string Version, bool Enabled, string Folder);
internal sealed record SnapshotModChange(SnapshotModState? Before, SnapshotModState? After);

// A preview must not call ModManager.Scan: discovery may finalize interrupted transactions.
// Only the already verified file sets are used, never an Original path from a disabled record.
internal static class ModEnvironmentSnapshotImpact
{
    static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    sealed class Index
    {
        public readonly Dictionary<string, SnapshotModState> ById = new(IgnoreCase);
        public readonly HashSet<string> Ambiguous = new(IgnoreCase);
        readonly Dictionary<string, string?> owners = new(IgnoreCase);

        public void Add(SnapshotModState mod)
        {
            if (!ById.TryAdd(mod.Id, mod)) Ambiguous.Add(mod.Id);
            if (!owners.TryAdd(mod.Folder, mod.Id))
            {
                if (owners[mod.Folder] is { } previous) Ambiguous.Add(previous);
                Ambiguous.Add(mod.Id);
                owners[mod.Folder] = null;
            }
        }

        public string? Owner(string path)
        {
            if (path.StartsWith("disabled/", StringComparison.OrdinalIgnoreCase))
            {
                int slash = path.IndexOf('/', "disabled/".Length);
                if (slash < 0) return null;
                var tail = path[(slash + 1)..];
                if (!IgnoreCase.Equals(tail, "记录.json") && !tail.StartsWith("内容/", StringComparison.OrdinalIgnoreCase))
                    return null;
            }
            // Use the closest manifest directory. Files at the root of mods are not
            // automatically owned by a neighbouring manifest.
            for (int end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/', end - 1))
                if (owners.TryGetValue(path[..end], out var id)) return id;
            return null;
        }
    }

    static Index ReadIndex(string basePath, bool snapshot, IEnumerable<ModEnvironmentSnapshotFile> files)
    {
        var index = new Index();
        var disabledSlots = new Dictionary<string, string>(IgnoreCase);
        var disabledMods = new List<(string Slot, SnapshotModState Mod)>();
        foreach (var file in files)
        {
            // Large data files and unparseable JSON still appear in the exact path diff.
            if (file.Length is 0 or > 1_048_576 || !file.RelativePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            bool enabled = file.Tree == "mods";
            string relative = file.RelativePath;
            int firstSlash = relative.IndexOf('/');
            if (firstSlash < 1) continue;
            string slot = relative[..firstSlash];
            string tail = relative[(firstSlash + 1)..];
            bool record = !enabled && IgnoreCase.Equals(tail, "记录.json");
            if (!enabled && !record && !tail.StartsWith("内容/", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                string tree = enabled || snapshot ? file.Tree : ModManager.StorageName;
                string path = GameEnvironment.Child(basePath, tree + "/" + relative);
                using var stream = File.OpenRead(path);
                if (stream.Length != file.Length) continue;
                var bytes = new byte[(int)file.Length];
                stream.ReadExactly(bytes);
                if (!IgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(bytes)), file.Sha256)) continue;
                using var reader = new StreamReader(new MemoryStream(bytes));
                using var document = JsonDocument.Parse(reader.ReadToEnd());
                var json = document.RootElement;
                if (record)
                {
                    if (json.TryGetProperty("Status", out var status) && status.GetString() == "disabled" &&
                        json.TryGetProperty("ModId", out var id) && id.GetString() is { Length: > 0 } value)
                        disabledSlots[slot] = value;
                    continue;
                }
                var mod = ModManager.ParseManifest(json, path, enabled);
                if (mod == null) continue;
                string folder = enabled ? "mods/" + relative[..relative.LastIndexOf('/')] : "disabled/" + slot;
                var state = new SnapshotModState(mod.Id, mod.Name, mod.Version, enabled, folder);
                if (enabled) index.Add(state);
                else disabledMods.Add((slot, state));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or InvalidOperationException or JsonException or ArgumentException)
            {
                // Failure to identify a MOD cannot hide a file change or prevent restoring a valid snapshot.
            }
        }
        foreach (var (slot, mod) in disabledMods)
        {
            if (disabledSlots.TryGetValue(slot, out var id) && IgnoreCase.Equals(id, mod.Id)) index.Add(mod);
            else index.Ambiguous.Add(mod.Id);
        }
        return index;
    }

    internal static SnapshotModChange[] Describe(string root, string snapshotFolder,
        ModEnvironmentSnapshotFile[] current, ModEnvironmentSnapshotFile[] target, List<SnapshotPathChange> changes)
    {
        if (changes.Count == 0) return [];
        var before = ReadIndex(root, false, current);
        var after = ReadIndex(snapshotFolder, true, target);
        var affected = new HashSet<string>(IgnoreCase);
        for (int i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            string path = change.Tree + "/" + change.RelativePath;
            string? oldId = change.Kind == SnapshotChangeKind.Add ? null : before.Owner(path);
            string? newId = change.Kind == SnapshotChangeKind.Remove ? null : after.Owner(path);
            if (oldId != null) affected.Add(oldId);
            if (newId != null) affected.Add(newId);
            if (oldId != null && newId != null && !IgnoreCase.Equals(oldId, newId)) continue;
            string? id = newId ?? oldId;
            if (id != null && !before.Ambiguous.Contains(id) && !after.Ambiguous.Contains(id))
                changes[i] = change with { ModId = id };
        }
        affected.ExceptWith(before.Ambiguous);
        affected.ExceptWith(after.Ambiguous);
        return affected.Order(IgnoreCase)
            .Select(id => new SnapshotModChange(before.ById.GetValueOrDefault(id), after.ById.GetValueOrDefault(id)))
            .ToArray();
    }
}
