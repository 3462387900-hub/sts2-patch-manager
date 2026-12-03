using System.IO;

namespace SpirePatch;

public partial class MainWindow
{
 PatchLifecycleReport? lifecycleReport;
 bool lifecycleStale,lifecycleScanning;
 int lifecycleEpoch;
 bool HasValidLifecycleReport=>lifecycleReport!=null&&selectedInstallRoot!=null&&
  lifecycleReport.Root.Equals(selectedInstallRoot,StringComparison.OrdinalIgnoreCase);
 void InvalidateLifecycle(string reason="游戏环境已变化，请重新扫描补丁健康状态。")
 {
  lifecycleEpoch++;lifecycleStale=true;
  lifecycleReport=null;
  lifecycleEvidence=LifecycleEvidenceSource.Empty;
  retirePreview=null;
  lifecycleStatus=reason;
  NotifyNeonHealthInvalidated();
 }
 LifecycleRegistry lifecycleEvidence=LifecycleEvidenceSource.Empty;
 string lifecycleStatus="首次扫描将建立当前环境基线；之后可识别 MOD 文件变化。";
 ModTogglePlan? retirePreview;

}
