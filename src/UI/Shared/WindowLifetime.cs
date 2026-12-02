using System.ComponentModel;
using System.Windows;

namespace SpirePatch;

public partial class MainWindow
{
 void GuardWindowClosing(object? sender, CancelEventArgs e)
 {
   if(transactionWriting)
   {
    if (NeonOffscreenCheck)
    {
     RecordNeonCaptureExit("closing with transactionWriting=True; retained transaction state");
     e.Cancel = !neonWindowClosing;
     return;
    }
    e.Cancel=true;
    MessageBox.Show(this,"文件操作尚未结束，请等待校验或恢复完成后关闭。","正在处理文件");
   }
   else if(neonPreviewPreparationCancellation is not null)
   {
    neonPreviewPreparationCancellation.Cancel();
    if (NeonOffscreenCheck)
    {
     RecordNeonCaptureExit("closing with preview preparation cancellation pending");
     e.Cancel = !neonWindowClosing;
     return;
    }
    e.Cancel=true;
    neonWorkbenchView?.ShowToast("正在取消预览并清理暂存，请完成后再次关闭窗口。",NeonTone.Amber);
   }
   else if(localZipOperationCancellation is not null)
   {
    localZipOperationCancellation.Cancel();
    if (NeonOffscreenCheck)
    {
     RecordNeonCaptureExit("closing with local ZIP cancellation pending");
     e.Cancel = !neonWindowClosing;
     return;
    }
    e.Cancel=true;
    MessageBox.Show(this,"正在取消本地 ZIP 操作并清理隔离暂存。清理完成后请再次关闭窗口。",
     "正在清理本地 ZIP 暂存",MessageBoxButton.OK,MessageBoxImage.Information);
   }
   else
   {
    try
    {
     DiscardLocalZipPreview();
     neonFixtureLocalZipSession?.DiscardPreview();
    }
    catch(Exception cleanupError)
    {
     if (NeonOffscreenCheck)
      RecordNeonCaptureExit("preview cleanup: " + cleanupError);
     else
     {
      e.Cancel=true;
      MessageBox.Show(this,"本地 ZIP 隔离暂存尚未清理，窗口保持打开以便处理：\n"+cleanupError.Message,
       "暂存清理未完成",MessageBoxButton.OK,MessageBoxImage.Warning);
      return;
     }
    }
    neonWindowClosing=true;
    NeonCancelOwnedPreview();
    preparationCancellation?.Cancel();
    managerUpdateCancellation?.Cancel();
    CancelModUpdateCheck();
   }
 }

 void ReleaseWindowResources()
 {
  neonWindowClosing=true;
  StopNeonGameMonitor();
  StopLegacyControls();
  CloseModWatch();
  neonWorkbenchView?.ReleaseWorkbenchResources();
  onlineCancellation?.Cancel();
  managerUpdateCancellation?.Cancel();
  CancelModUpdateCheck();
  githubModUpdates?.Dispose();
  githubModUpdates=null;
  githubDiscovery?.Dispose();
  githubDiscovery=null;
  onlineSource.Dispose();
  managerUpdates.Dispose();
 }
}
