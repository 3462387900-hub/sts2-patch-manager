using System.IO;

namespace SpirePatch;

public partial class MainWindow
{
 readonly BundleInstaller installer=new(Path.Combine(AppContext.BaseDirectory,"数据"));
 PreparedPackage? preparedPackage;InstallResult? installPreview,lastInstallResult;
 string? selectedInstallRoot,localPackage;
 bool writingFiles;
 bool transactionWriting
 {
  get => writingFiles;
  set { writingFiles=value; if(!value) NeonSchedulePendingRescan(); }
 }
 CancellationTokenSource? preparationCancellation;
 async Task<PreparedPackage> GetPreparedPackageAsync(CancellationToken ct,Action<string>? showStatus, Action<string>? showProgress = null, BundleInstaller? packageInstaller = null)
 {
  if(preparedPackage is { } cached)
  {
   await Task.Run(()=>BundleInstaller.VerifyStage(cached),ct);
   return cached;
  }
  packageInstaller??=installer;
  string archive;
  if(localPackage!=null)archive=localPackage;
  else{
   Directory.CreateDirectory(packageInstaller.DataRoot);archive=BundleInstaller.Child(packageInstaller.DataRoot,"下载/"+BundleInstaller.SupportedBundle.FileName);Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
   if(!File.Exists(archive)||new FileInfo(archive).Length!=BundleInstaller.SupportedSize||Catalog.Hash(archive)!=BundleInstaller.SupportedHash){
    showStatus?.Invoke("正在下载本版已验证的修复包…");
    await onlineSource.DownloadAsync(BundleInstaller.SupportedBundle,archive,new Progress<long>(n=>(showProgress??showStatus)?.Invoke($"已下载 {n/1024} / {BundleInstaller.SupportedSize/1024} KB")),ct);
   }
  }
  showStatus?.Invoke("正在校验修复包和准备安装器…");
  return preparedPackage=await packageInstaller.PrepareAsync(archive,ct);
 }
}
