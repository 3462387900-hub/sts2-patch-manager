namespace SpirePatch;

public partial class MainWindow
{
 bool selectionMode;
 PatchSelection? activeSelection;
 ScanReport? selectionReport;
 readonly HashSet<string> requestedPatches=new(StringComparer.OrdinalIgnoreCase);
 string selectionStatus="";
 string? preferredSelection;
 void ClearSelection(){selectionMode=false;activeSelection=null;selectionReport=null;requestedPatches.Clear();preferredSelection=null;}
}
