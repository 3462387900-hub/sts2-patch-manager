using System.IO;

namespace SpirePatch;

public partial class MainWindow
{
 bool rememberEnvironment;
 string SettingsPath=>Path.Combine(NeonDataRoot,"偏好.json");
 List<GameCandidate> gameCandidates=[];
 string locateStatus="检查 Steam 库、上次使用的目录和常用安装位置。";
 GameEnvironmentSessionService? environmentSession;
 GameEnvironmentSessionService EnvironmentSession
 {
  get
  {
   if(environmentSession!=null)return environmentSession;
   EnsureModWatcherEvents();
   environmentSession=new GameEnvironmentSessionService(SettingsPath,modFileWatcher,selectedInstallRoot);
   environmentSession.DirectoryChanging+=(_,e)=>
   {
    Interlocked.Increment(ref neonRootEpoch);
    InvalidateNeonRecoveryCache();
    neonPreviewPreparationCancellation?.Cancel();
    NeonCancelOwnedPreview();
    CancelModUpdateCheck();
    modInventoryRefresh?.Cancel();
    localZipOperationCancellation?.Cancel();
    DiscardLocalZipPreview();
    try { neonFixtureLocalZipSession?.DiscardPreview(); } catch { }
    neonFixtureLocalZipSession=null;
    neonFixtureLocalZipRoot=null;
    localZipSession=null;
    localZipSessionRoot=null;
    localZipRecoveryBlocked=false;
    localZipRecoveryNotice=null;
   };
   environmentSession.DirectoryChanged+=(_,e)=>
   {
    selectedInstallRoot=e.CurrentRoot;
    pendingNeonRequest=null;
    neonWorkbenchView?.ResetDirectoryVisuals(null);
    neonRecoveryStates.Remove(e.CurrentRoot);
    watchedGameRoot=modFileWatcher.CurrentRoot;
    if(!UiThemes.IsNeon&&modInventoryRefreshRunning)pendingModInventoryRefreshRoot=e.CurrentRoot;
    modInventoryDirty=UiThemes.IsNeon;modWatchOverflow=false;modWatchTreeChanged=false;modChangeVersion=modFileWatcher.ChangeVersion;
    modInventoryCleanVersion=0;
    report=null;states=[];ClearCoop();demo=false;ClearSelection();installPreview=null;lastInstallResult=null;
    modInventory=null;modTogglePreview=null;orphanPatchNotice=null;
    modStatus="目录已切换，请刷新模组列表。";
    InvalidateLifecycle("已切换游戏目录，请重新扫描补丁健康状态。");
    PollNeonGame();
   };
   return environmentSession;
  }
 }
 void UseGameRoot(string path)
 {
  var result=EnvironmentSession.SelectRoot(path,rememberEnvironment);
  watchedGameRoot=modFileWatcher.CurrentRoot;
  if(UiThemes.IsNeon)
  {
   if(result.PreferenceError is not null)
    neonWorkbenchView?.ShowToast("目录已选择，但未能记住路径："+result.PreferenceError,NeonTone.Amber);
  }
  else PublishLegacyGameRoot(result);
 }
 async Task LocateGameAsync(bool startup=false)
 {
  if(busy||transactionWriting)return;
  busy=true;locateStatus="正在查找游戏目录…";if(!startup&&!UiThemes.IsNeon)ShowLocations();
  try{
   string? saved=EnvironmentSession.LoadRememberedRoot();
   if(startup&&saved!=null){UseGameRoot(saved);locateStatus="已恢复上次使用的目录。";return;}
   gameCandidates=await EnvironmentSession.DiscoverAsync(saved);
   if(neonWindowClosing)return;
   if(gameCandidates.Count==1){UseGameRoot(gameCandidates[0].Directory);locateStatus="已定位游戏目录："+gameCandidates[0].Directory;}
   else locateStatus=gameCandidates.Count==0?"没有找到可用安装，请手动选择游戏目录。":"发现多个安装目录，请选择本次使用的一个。";
  }catch(Exception e){locateStatus="自动查找未完成："+e.Message;}
  finally
  {
   busy=false;
   if(!neonWindowClosing&&UiThemes.IsNeon&&neonWorkbenchView!=null)
   {
    RefreshNeonWorkbench(preserveViewport:true);
    if(gameCandidates.Count>1)ShowNeonGameRootPickerModal(gameCandidates);
    else if(gameCandidates.Count==0&&selectedInstallRoot==null)neonWorkbenchView.ShowToast(locateStatus,NeonTone.Amber);
   }
   else if(!neonWindowClosing&&!UiThemes.IsNeon)PublishLegacyGameDiscovery(startup);
  }
 }
}
