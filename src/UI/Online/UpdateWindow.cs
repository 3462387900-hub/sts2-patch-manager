using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SpirePatch;
public partial class MainWindow
{
 Button? managerUpdateButton;
 TextBlock? managerProgress;
 void ShowManagerUpdates()
 {
  var root=V(Header("MANAGER UPDATES","检查更新","自行选择正式发布或 Beta 预发布，下载前核对版本内容。"));Space(root,16);
  var channelTabs=new StackPanel{Orientation=Orientation.Horizontal};
  foreach(var (name,channel) in new[]{("稳定版",ManagerUpdateChannel.Stable),("测试版 Beta",ManagerUpdateChannel.Beta)})
  {
   var selected=channel==managerUpdateChannel;
   var tab=Btn(name,()=>SelectManagerUpdateChannel(channel),
    selected?"ModSegmentActive":"ModSegment");
   tab.Margin=new Thickness(0,0,4,0);tab.IsEnabled=!managerUpdateBusy&&!managerCleanupBusy&&!busy&&!transactionWriting;
   channelTabs.Children.Add(tab);
  }
  root.Children.Add(new Border{Child=channelTabs,HorizontalAlignment=HorizontalAlignment.Left,
   Padding=new Thickness(4),CornerRadius=new CornerRadius(9),Background=B("#68304760")});
  Space(root,8);
  root.Children.Add(T(managerUpdateChannel==ManagerUpdateChannel.Stable?
   "稳定版：仅检查正式 Release，推荐日常使用。":
   "测试版：检查 GitHub Beta 预发布；可能包含未经过完整实机验证的改动。",12,muted));
  Space(root,12);
  var summary=V(Badge("当前已安装  v"+ManagerUpdates.CurrentReleaseVersion,gold),
   T(managerUpdateStatus,15,ink,true));Space(summary,13);
  var check=Btn(managerUpdateBusy?"正在处理…":"检查更新",()=>_=CheckManagerUpdatesAsync(true),"Primary");check.IsEnabled=!managerUpdateBusy&&!managerCleanupBusy;
  summary.Children.Add(H(check,Btn("打开发布页",()=>OpenUrl(ManagerUpdates.RepositoryUrl+(managerUpdateChannel==ManagerUpdateChannel.Stable?"/releases/latest":"/releases")),"Ghost")));
  if(managerUpdateBusy&&managerUpdateCancellation!=null){Space(summary,10);summary.Children.Add(Btn("取消",()=>managerUpdateCancellation?.Cancel(),"Ghost"));}
  root.Children.Add(Card(summary));Space(root,20);
  if(managerRelease is { } release){
   bool newer=ManagerUpdates.IsNewer(release);
   bool canInstall=CanInstallManagerRelease(release);
   var details=V(T((managerUpdateChannel==ManagerUpdateChannel.Beta?"Beta 测试版  ":"稳定版本  ")+release.Version,22,ink,true),T("发布于 "+release.PublishedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")+" · Windows x64 · "+(release.Size/1024d/1024).ToString("F1")+" MB",12,muted));Space(details,18);
   if(newer){
    var download=Btn("下载并更新",DownloadAndApplyManagerUpdate,"Primary");
    download.IsEnabled=CanUpdateManager&&canInstall;
    var alternate=Btn("备用官方通道更新",DownloadAndApplyManagerUpdateViaApi,"Ghost");
    alternate.IsEnabled=CanUpdateManager&&canInstall;
    var manual=Btn("仅下载 ZIP",DownloadManagerUpdate,"Ghost");manual.IsEnabled=!managerUpdateBusy&&!managerCleanupBusy;
    var later=Btn("暂不更新",DeferManagerUpdate,"Ghost");later.IsEnabled=!managerUpdateBusy&&!managerCleanupBusy;
    if(canInstall)details.Children.Add(H(download,alternate,manual,later));
    else
    {
     details.Children.Add(T("此版本与当前安装的程序主版本相同。为保护更新事务，不能自动覆盖；可仅下载 ZIP 并手动另行解压。",12,gold));
     details.Children.Add(H(manual,later));
    }
    details.Children.Add(T("备用通道使用 GitHub 官方附件 API；可能仍走相同的下载网络，不保证提速。两种方式均验证 SHA-256。",11,muted));
   }
   Space(details,18);details.Children.Add(T("更新内容",17,ink,true));Space(details,8);details.Children.Add(T(release.Notes,13,muted));Space(details,12);
   details.Children.Add(Btn("查看此版本发布页",()=>OpenUrl(release.ReleaseUrl),"Ghost"));root.Children.Add(Card(details));Space(root,18);
  }
  managerProgress=T("",12,gold);root.Children.Add(managerProgress);
  if(managerDownload!=null){var apply=Btn("安装此更新并重启",()=>_=InstallDownloadedManagerAsync(false),"Primary");apply.IsEnabled=CanUpdateManager&&managerRelease!=null&&CanInstallManagerRelease(managerRelease);root.Children.Add(Card(V(T("更新包已下载并通过 SHA256 校验",17,green,true),T(managerDownload,12,muted),H(apply,Btn("打开下载文件夹",()=>OpenUrl(Path.GetDirectoryName(managerDownload)!),"Ghost")))));Space(root,18);}
  root.Children.Add(T("如何更新",17,ink,true));Space(root,8);
  root.Children.Add(T("选择“下载并更新”并确认后，下载、校验、备份、替换与重新打开会自动完成。安装路径、快捷方式、设置和缓存继续使用；游戏与模组文件不受影响。文件替换失败时会尝试恢复上一版。",13,muted));
  Space(root,10);root.Children.Add(Btn("查看管理器更新记录",()=>{string folder=Path.Combine(installer.DataRoot,"管理器更新");if(Directory.Exists(folder))OpenUrl(folder);else toast.Text="还没有管理器更新记录。";},"Ghost"));
  Space(root,18);
  var cleanup=Btn(managerCleanupBusy?"正在扫描旧版本…":"清理旧版本文件",CleanupOldManagerFiles,"Ghost");
  cleanup.IsEnabled=CanUpdateManager&&!managerCleanupBusy;
  root.Children.Add(Card(V(T("旧版本文件清理",17,ink,true),
   T("仅检查管理器生成的历史更新任务和旧版 ZIP。自动保留最近一次成功更新的回滚记录；失败、未完成、来源不明或含用户文件的目录不会清理。",13,muted),
   T(managerCleanupStatus,12,gold),cleanup)));
  string resultPath=Path.Combine(installer.DataRoot,"管理器更新","最近结果.json");if(File.Exists(resultPath)){try{using var result=System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath));Space(root,12);root.Children.Add(T("最近一次："+result.RootElement.GetProperty("message").GetString(),13,muted));}catch{}}
  SetPage("检查更新",root,restore:ShowManagerUpdates);toast.Text="更新由你确认；会保留程序备份和个人数据。";
 }
 void DeferManagerUpdate(){if(managerUpdateBusy||managerCleanupBusy)return;if(backHistory.Count>0)GoBack();else ShowOverview();}
 async void DownloadAndApplyManagerUpdate()=>await DownloadAndApplyManagerUpdateCoreAsync(false);
 async void DownloadAndApplyManagerUpdateViaApi()=>await DownloadAndApplyManagerUpdateCoreAsync(true);
 void RefreshLegacyManagerUpdates()
 {
  if(currentVisit?.Key=="检查更新")ShowManagerUpdates();
 }
 void SetLegacyManagerUpdateButton(string label)
 {
  if(managerUpdateButton!=null)managerUpdateButton.Content=label;
 }
 void SetLegacyManagerProgress(string message)
 {
  if(currentVisit?.Key=="检查更新"&&managerProgress!=null)managerProgress.Text=message;
 }
}
