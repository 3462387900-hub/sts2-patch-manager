using System.Diagnostics;
using System.Windows;

namespace SpirePatch;

public partial class MainWindow
{
 readonly OnlineSource onlineSource=new();
 OnlineCatalog? onlineCatalog;bool onlineBusy,sourceCurrent;
 string onlineStatus="正在连接公开补丁仓库…";
 CancellationTokenSource? onlineCancellation;
 void OpenUrl(string url){try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}catch(Exception e){MessageBox.Show(this,e.Message,"无法打开链接");}}
}
