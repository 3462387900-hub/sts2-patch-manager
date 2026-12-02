namespace SpirePatch;

public partial class MainWindow
{
 List<PatchState> states=Catalog.Demo(); ScanReport? report; bool demo=true,installed;
 IReadOnlyList<OnlinePatch> scannedCatalog=Catalog.Bundled;
}
