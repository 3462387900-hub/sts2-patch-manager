namespace SpirePatch;

public partial class MainWindow
{
    async Task<PatchSelection> ResolvePatchSelectionAsync(string root, string[] requestedIds, CancellationToken token)
    {
        var currentScan = report is { InventoryComplete: true } &&
            report.Directory.Equals(root, StringComparison.OrdinalIgnoreCase) &&
            report.CatalogRevision == Catalog.Revision
            ? report
            : await Task.Run(() => Catalog.Scan(root), token);
        return await Task.Run(() => SelectionPlanner.Resolve(root, requestedIds, currentScan), token);
    }
}
