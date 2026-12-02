using System.Text.Json;

namespace SpirePatch;

public partial class MainWindow
{
 string? coopComparison;
 JsonElement? coopPeer,coopLocal;
 List<CoopDifference>? coopRows;
 readonly HashSet<string> coopSelected=new(StringComparer.OrdinalIgnoreCase);
 CoopPlan? coopPlan;PreparedPackage? coopPlanPackage;CoopOutcome? coopOutcome;
 string coopStatus="";
 CoopAlignmentWorkflowService? coopWorkflow;
 CoopAlignmentWorkflowService CoopWorkflow=>coopWorkflow??=new CoopAlignmentWorkflowService(installer,
  new DomainCoopAlignmentWorkflowBackend(()=>UiThemes.IsNeon?NeonDataRoot:null));

 CoopAlignmentWorkflowContext CurrentCoopContext()
 {
  var catalog=sourceCurrent?onlineCatalog:null;
  return new(selectedInstallRoot,demo,report,states,catalog?.Patches??Catalog.Bundled,catalog?.Commit);
 }

 void PrepareUiForCoopScan()
 {
  if(demo)return;
  if(selectedInstallRoot==null)throw new InvalidOperationException("请先选择游戏目录。");
  if(UiThemes.IsNeon&&(!NeonRecoveryChecked(selectedInstallRoot)||NeonSnapshotRecoveryBlocked(selectedInstallRoot)))
   throw new InvalidOperationException("当前目录的 MOD 环境恢复尚未完成，请先刷新扫描。");
  // Invalidate the old snapshot before IO: failures must never reuse a previous success.
  report=null;states=[];ClearSelection();installPreview=null;lastInstallResult=null;modInventory=null;
 }

 NeonScanStamp? CaptureNeonCoopStamp()=>UiThemes.IsNeon&&!demo&&selectedInstallRoot is string root
  ?NeonCaptureScanStamp(root):null;

 void ApplyCoopFreshReport(CoopWorkflowFreshReport fresh,NeonScanStamp? stamp=null)
 {
  if(demo||fresh.Report is null||fresh.Inventory is null)return;
  if(UiThemes.IsNeon)
  {
   if(!stamp.HasValue){NeonRejectStaleScan();throw new InvalidOperationException("联机扫描缺少目录世代。");}
   if(!NeonTryPublishInventory(stamp.Value,fresh.Inventory,()=>
   {
    report=fresh.Report;states=fresh.Report.Patches;
    scannedCatalog=fresh.Definitions??Catalog.Bundled;
   }))throw new InvalidOperationException("联机扫描期间目录或文件监测世代已变化。");
   return;
  }
  report=fresh.Report;states=report.Patches;
  scannedCatalog=fresh.Definitions??Catalog.Bundled;
  modInventory=fresh.Inventory;
 }

 void ApplyCoopComparison(CoopWorkflowComparison comparison,NeonScanStamp? stamp=null)
 {
  ApplyCoopFreshReport(comparison.Fresh,stamp);
  coopComparison=comparison.Summary;
  coopRows=comparison.Rows?.ToList();
  coopPeer=comparison.Peer;
  coopLocal=comparison.Fresh.Snapshot;
 }

 void ClearCoop()
 {
  coopComparison=null;coopPeer=null;coopLocal=null;coopRows=null;
  coopSelected.Clear();coopPlan=null;coopPlanPackage=null;coopOutcome=null;coopStatus="";
 }

 async Task<JsonElement> FreshReportAsync()
 {
  ClearCoop();
  PrepareUiForCoopScan();
  var stamp=CaptureNeonCoopStamp();
  var fresh=await CoopWorkflow.CreateFreshReportAsync(CurrentCoopContext());
  ApplyCoopFreshReport(fresh,stamp);
  return fresh.Snapshot;
 }

 internal async Task ExportFreshReportAsync(string path)
 {
  ClearCoop();
  PrepareUiForCoopScan();
  var stamp=CaptureNeonCoopStamp();
  var fresh=await CoopWorkflow.ExportFreshReportAsync(path,CurrentCoopContext());
  ApplyCoopFreshReport(fresh,stamp);
 }

 internal async Task CompareFreshReportAsync(string path)
 {
  ClearCoop();
  PrepareUiForCoopScan();
  var stamp=CaptureNeonCoopStamp();
  var comparison=await CoopWorkflow.CompareReportFileAsync(path,CurrentCoopContext());
  ApplyCoopComparison(comparison,stamp);
 }

 async Task SetCoopComparisonAsync(JsonElement peer)
 {
  ClearCoop();
  PrepareUiForCoopScan();
  var stamp=CaptureNeonCoopStamp();
  var comparison=await CoopWorkflow.CompareAsync(peer,CurrentCoopContext());
  ApplyCoopComparison(comparison,stamp);
 }
}
