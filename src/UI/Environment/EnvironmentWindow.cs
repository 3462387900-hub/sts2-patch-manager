using System.IO;
using System.Windows;

namespace SpirePatch;
public partial class MainWindow
{
 async void LocateGame()=>await LocateGameAsync();
 void ShowLocations()
 {
  var root=V(Header("FIND YOUR GAME","定位游戏目录","路径供模组管理、补丁安装和启动游戏共同使用。"));Space(root,20);
  root.Children.Add(T(locateStatus,14,muted));Space(root,16);
  var search=Btn("重新自动查找",LocateGame,"Primary");search.IsEnabled=!busy;
  root.Children.Add(H(search,Btn("手动选择目录",ChooseFolder,"Ghost")));Space(root,20);
  foreach(var candidate in gameCandidates){var item=V(T(candidate.Directory,16,ink,true),T(candidate.Source,12,muted));Space(item,12);item.Children.Add(Btn("使用此目录",()=>{if(busy)return;try{UseGameRoot(candidate.Directory);ShowMods();RefreshMods();}catch(Exception e){toast.Text=e.Message;}},"Primary"));root.Children.Add(Card(item));Space(root,10);}
  if(selectedInstallRoot!=null){root.Children.Add(T("当前目录："+selectedInstallRoot,13,gold));Space(root,14);root.Children.Add(H(Btn("管理此目录的模组",()=>{ShowMods();RefreshMods();},"Primary"),Btn("打开游戏目录",()=>OpenUrl(selectedInstallRoot),"Ghost")));}
  SetPage("游戏目录",root,restore:ShowLocations);toast.Text="自动定位不会修改游戏文件；切换目录会清除旧的扫描和操作预览。";
 }
 void PublishLegacyGameRoot(GameEnvironmentSessionResult result)
 {
  if(result.PreferenceError is not null)toast.Text="目录已选择，但未能记住路径："+result.PreferenceError;
  folderLabel.Text=result.Root;
  UpdateGlobalControls();
 }

 void PublishLegacyGameDiscovery(bool startup)
 {
  UpdateGlobalControls();
  if(!startup||gameCandidates.Count>1)ShowLocations();
  else{folderLabel.Text=selectedInstallRoot??"尚未选择游戏目录";toast.Text=locateStatus;}
 }

 void LaunchGame()
 {
  if(busy||transactionWriting)return;
  if(selectedInstallRoot==null){LocateGame();return;}
  try
  {
   toast.Text=GameEnvironment.Launch(selectedInstallRoot)?"已启动《杀戮尖塔 2》。":"此目录的游戏已经在运行。";
  }
  catch(Exception e){MessageBox.Show(this,e.Message,"无法启动游戏");}
 }
}
