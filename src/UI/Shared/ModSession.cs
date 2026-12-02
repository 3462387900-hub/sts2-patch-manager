using System.IO;

namespace SpirePatch;

public partial class MainWindow
{
 ModInventory? modInventory;
 string? orphanPatchNotice;
 ModInventoryRefreshWorkflowService? modInventoryRefresh;
 ModInventoryRefreshWorkflowService ModInventoryRefresh=>
  modInventoryRefresh??=new ModInventoryRefreshWorkflowService(NeonDataRoot);
 ModToggleWorkflowService? modToggleWorkflow;
 ModToggleWorkflowService ModToggleWorkflow=>
  modToggleWorkflow??=new ModToggleWorkflowService();
 ModDependencyDiagnosticsService? modDependencyDiagnostics;
 ModDependencyDiagnosticsService ModDependencyDiagnostics=>
  modDependencyDiagnostics??=new ModDependencyDiagnosticsService();
 bool modInventoryRefreshRunning;
 string? activeModInventoryRefreshRoot,pendingModInventoryRefreshRoot;
 ModTogglePlan? modTogglePreview;
 LocalZipUiWorkflowSession? localZipSession;
 string? localZipSessionRoot;
 CancellationTokenSource? localZipOperationCancellation;
 string? localZipRecoveryNotice;
 bool localZipRecoveryBlocked;
 string modStatus="读取模组清单，管理本地模组的启用和停用。";
 string? selectedModDetailFolder;
 ModSourceCheckWorkflowService? modSourceCheckWorkflow;
 string? modSourceCheckRoot;
 ModSourceCheckWorkflowService ModSourceChecks()
 {
  if(selectedInstallRoot==null)throw new InvalidOperationException("请先选择游戏目录。");
  if(modSourceCheckWorkflow!=null&&
   !string.Equals(modSourceCheckRoot,selectedInstallRoot,StringComparison.OrdinalIgnoreCase))
   modSourceCheckWorkflow.CancelAll();
  if(modSourceCheckWorkflow==null||
   !string.Equals(modSourceCheckRoot,selectedInstallRoot,StringComparison.OrdinalIgnoreCase))
  {
   modSourceCheckWorkflow=new ModSourceCheckWorkflowService(
    selectedInstallRoot,
    new InfrastructureModSourceCheckBackend(
     GitHubUpdates(),Discovery(),WorkshopSources(),WorkshopUpdates()));
   modSourceCheckRoot=selectedInstallRoot;
  }
  return modSourceCheckWorkflow;
 }
 LocalZipUiWorkflowSession LocalZipSession()
 {
  if(selectedInstallRoot==null)throw new InvalidOperationException("请先选择游戏目录。");
  if(localZipSession!=null&&
   !string.Equals(localZipSessionRoot,selectedInstallRoot,StringComparison.OrdinalIgnoreCase))
  {
   localZipSession.ChangeRoot(selectedInstallRoot);
   localZipSession=null;
   localZipSessionRoot=null;
  }
  if(localZipSession==null)
  {
   var cacheProbe=new ModSourceWorkflowLocalZipCacheProbe(ModSourceChecks);
   var archiveBackend=new LocalModZipArchiveBackend(cacheProbe.Inspect);
   var previewWorkflow=new LocalModZipImportWorkflowService(
    installer.DataRoot,archiveBackend,gameRunning:GameEnvironment.Running);
   localZipSession=new LocalZipUiWorkflowSession(previewWorkflow,installer.DataRoot);
   localZipSessionRoot=selectedInstallRoot;
  }
  return localZipSession;
 }
 void DiscardLocalZipPreview()
 {
  localZipSession?.DiscardPreview();
  if(!UiThemes.IsNeon)ResetLegacyLocalZipControls();
 }
 void InvalidateLocalZipCaches(string root)
 {
  if(!root.Equals(selectedInstallRoot,StringComparison.OrdinalIgnoreCase))return;
  if(modSourceCheckRoot!=null&&modSourceCheckRoot.Equals(root,StringComparison.OrdinalIgnoreCase))
  {
   modSourceCheckWorkflow?.CancelAll();
   modSourceCheckWorkflow=null;
   modSourceCheckRoot=null;
  }
  githubDiscovery?.ClearCache();
  if(githubRoot!=null&&githubRoot.Equals(root,StringComparison.OrdinalIgnoreCase))
  {
   githubModUpdates?.Dispose();
   githubModUpdates=null;
   githubRoot=null;
  }
  if(workshopSourceRoot!=null&&workshopSourceRoot.Equals(root,StringComparison.OrdinalIgnoreCase))
  {
   workshopModSources=null;
   workshopSourceRoot=null;
  }
  if(workshopUpdatesRoot!=null&&workshopUpdatesRoot.Equals(root,StringComparison.OrdinalIgnoreCase))
  {
   workshopModUpdates=null;
   workshopUpdatesRoot=null;
  }
 }
 LocalZipUiInvalidationPlan HandleLocalZipRecoveryReport(
  string root,LocalZipInstallRecoveryReport recovery,string transactionLogDirectory,Action<string>? notify=null)
 {
  var plan=LocalZipUiInvalidationPlan.ForRecovery(recovery);
  if(!root.Equals(selectedInstallRoot,StringComparison.OrdinalIgnoreCase))return plan;
  string? summary=LocalZipUiResultPresenter.FormatRecoveryReport(
   recovery,transactionLogDirectory);
  localZipRecoveryBlocked=recovery.HasPendingRecovery;
  localZipRecoveryNotice=recovery.HasPendingRecovery?summary:null;
  if((recovery.HasPendingRecovery||recovery.CompletedCount>0)&&
   localZipSessionRoot!=null&&
   localZipSessionRoot.Equals(root,StringComparison.OrdinalIgnoreCase)&&
   localZipSession?.CurrentPreview!=null)
  {
   try{DiscardLocalZipPreview();}
   catch(Exception cleanupError)
   {
    localZipRecoveryBlocked=true;
    localZipRecoveryNotice="恢复检查已发现事务状态变化，但旧预览暂存清理失败："+cleanupError.Message;
   }
  }
  if((summary??localZipRecoveryNotice) is { } message)notify?.Invoke(message);
  return plan;
 }
 void ApplyLocalZipInvalidationPlan(
  string root,LocalZipUiInvalidationPlan plan)
 {
  if(!root.Equals(selectedInstallRoot,StringComparison.OrdinalIgnoreCase))return;
  if(plan.InvalidateSourceCache)InvalidateLocalZipCaches(root);
  if(plan.InvalidatePatchLifecycle)
   InvalidateLifecycle("本地 ZIP MOD 已完成安装或安全恢复，现有修复补丁健康结果需要重新检查。");
  if(plan.RefreshInventory)
  {
   report=null;states=[];ClearCoop();ClearSelection();
   installPreview=null;lastInstallResult=null;modTogglePreview=null;
   modInventoryDirty=true;
  }
 }
 bool IsCurrentModSourceInventory(string root,ModInventory inventory)=>
  !modInventoryDirty&&
  root.Equals(selectedInstallRoot,StringComparison.OrdinalIgnoreCase)&&
  ReferenceEquals(inventory,modInventory);
 bool IsCurrentModSourceScope(string root,ModInventory inventory,ManagedMod mod)=>
  IsCurrentModSourceInventory(root,inventory)&&
  modInventory?.Mods.Any(item=>
   item.Folder.Equals(mod.Folder,StringComparison.OrdinalIgnoreCase)&&
   item.Id.Equals(mod.Id,StringComparison.OrdinalIgnoreCase)&&
   item.Version.Equals(mod.Version,StringComparison.Ordinal))==true;

 GitHubModUpdates? githubModUpdates;
 GitHubModDiscovery? githubDiscovery;
 GitHubModDiscovery Discovery()=>githubDiscovery??=new GitHubModDiscovery();
 string? githubRoot;
 WorkshopModSources? workshopModSources;
 string? workshopSourceRoot;
 WorkshopModUpdates? workshopModUpdates;
 string? workshopUpdatesRoot;
 WorkshopModUpdates WorkshopUpdates()
 {
  if(selectedInstallRoot==null)throw new InvalidOperationException("请先选择游戏目录。");
  if(workshopModUpdates==null||!string.Equals(workshopUpdatesRoot,selectedInstallRoot,StringComparison.OrdinalIgnoreCase))
  {
   workshopModUpdates=neonFixtureDataRoot==null?new WorkshopModUpdates():
    new WorkshopModUpdates(()=>new SpireSupplyStationClient(new UpdateChecks.Handler(_=>throw new InvalidOperationException("隔离测试禁止未预置的 Workshop HTTP 请求。"))));
   workshopUpdatesRoot=selectedInstallRoot;
  }
  return workshopModUpdates;
 }
 WorkshopModSources WorkshopSources()
 {
  if(selectedInstallRoot==null)throw new InvalidOperationException("请先选择游戏目录。");
  if(workshopModSources==null||!string.Equals(workshopSourceRoot,selectedInstallRoot,StringComparison.OrdinalIgnoreCase))
  {
   workshopModSources=new WorkshopModSources(NeonDataRoot,selectedInstallRoot);
   workshopSourceRoot=selectedInstallRoot;
  }
  return workshopModSources;
 }
 GitHubModUpdates GitHubUpdates()
 {
  if(selectedInstallRoot==null)throw new InvalidOperationException("请先选择游戏目录。");
  if(githubModUpdates==null||!string.Equals(githubRoot,selectedInstallRoot,StringComparison.OrdinalIgnoreCase))
  {
   githubModUpdates?.Dispose();githubModUpdates=neonFixtureDataRoot==null?new GitHubModUpdates(NeonDataRoot,selectedInstallRoot):
    new GitHubModUpdates(NeonDataRoot,selectedInstallRoot,new UpdateChecks.Handler(_=>throw new InvalidOperationException("隔离测试禁止未预置的 GitHub HTTP 请求。")));
   githubRoot=selectedInstallRoot;
  }
  return githubModUpdates;
 }
 bool modUpdateCheckRunning;
 CancellationTokenSource? modUpdateCheckCancellation;

 void CancelModUpdateCheck()
 {
  modUpdateCheckCancellation?.Cancel();
  modSourceCheckWorkflow?.CancelAll();
 }

}
