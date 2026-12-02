using System.IO;

namespace SpirePatch;

public partial class MainWindow
{
 PatchLifecycleReport? lifecycleReport;
 bool lifecycleStale,lifecycleScanning;
 int lifecycleEpoch;
 bool HasValidLifecycleReport=>lifecycleReport!=null&&selectedInstallRoot!=null&&
  lifecycleReport.Root.Equals(selectedInstallRoot,StringComparison.OrdinalIgnoreCase);
 string LifecycleTag(string id)
 {
  if(lifecycleScanning)return "检查中";
  if(!HasValidLifecycleReport)return lifecycleStale?"需重新检查":"未检查";
  var item=lifecycleReport!.Patches.FirstOrDefault(x=>x.Patch.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
  return item==null?"未收录":LifecycleLabel(item.State);
 }
 void InvalidateLifecycle(string reason="游戏环境已变化，请重新扫描补丁健康状态。")
 {
  lifecycleEpoch++;lifecycleStale=true;
  lifecycleReport=null;
  lifecycleEvidence=LifecycleEvidenceSource.Empty;
  retirePreview=null;
  retiringItem=null;
  lifecycleStatus=reason;
  NotifyNeonHealthInvalidated();
 }
 LifecycleRegistry lifecycleEvidence=LifecycleEvidenceSource.Empty;
 string lifecycleStatus="首次扫描将建立当前环境基线；之后可识别 MOD 文件变化。";
 ModTogglePlan? retirePreview;

}
