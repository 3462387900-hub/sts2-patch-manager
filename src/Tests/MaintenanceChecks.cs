using System.IO;
using System.Text.Json;

namespace SpirePatch;
internal static class MaintenanceChecks
{
 // Real installer transaction on a marked, isolated fixture with installed payloads
 // and missing documentation. Never accepts a real game executable.
 internal static async Task RunAsync(string zip,string fixture,string output)
 {
  InstallerChecks.AssertFixture(fixture);Directory.CreateDirectory(output);var installer=new BundleInstaller(Path.Combine(output,"data"));
  var checks=new List<string>();void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add("PASS "+label);File.WriteAllLines(Path.Combine(output,"说明维护验证.txt"),checks);}
  Dictionary<string,string> Snapshot()=>Directory.EnumerateFiles(Path.Combine(fixture,"mods"),"*",SearchOption.AllDirectories).ToDictionary(f=>Path.GetRelativePath(fixture,f),Catalog.Hash);
  bool Equal(Dictionary<string,string> a,Dictionary<string,string> b)=>a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var value)&&value==x.Value);
  var before=Snapshot();var preparedPackage=await installer.PrepareAsync(zip);
  var installPreview=await installer.RunAsync(preparedPackage,fixture,"Preview");var initial=installPreview;var view=new PlanPresentation(initial);
  Check(initial.Changed==40&&view.Documents.Length==40&&view.Runtime.Length==0&&view.Legacy.Length==0,"actual plan contains exactly 40 documentation additions and no payload changes");
  Check(view.MatchedPatches==17&&view.Unchanged.Length==38,"all 17 runtime patches and 38 runtime files are explicitly skipped");
  Check(Equal(before,Snapshot()),"preview leaves every fixture file unchanged");
  var lastInstallResult=await installer.RunAsync(preparedPackage,fixture,"Install",installPreview.Token);Check(lastInstallResult?.Message=="Installed"&&new PlanPresentation(lastInstallResult).DocumentsOnly,"documentation confirmation performs the actual verified transaction");
  var after=Snapshot();Check(before.All(f=>after.TryGetValue(f.Key,out var hash)&&hash==f.Value)&&after.Count==before.Count+40,"all prior runtime files remain byte-identical after adding documentation");
  Check(Catalog.Scan(fixture).Patches.All(p=>p.Status=="已安装"),"documentation maintenance preserves all patch recommendations");
  using(var journal=JsonDocument.Parse(File.ReadAllText(Path.Combine(lastInstallResult!.Backup,"restore.json"))))
   Check(journal.RootElement.GetProperty("files").GetArrayLength()==40,"backup journal records only the 40 actual changes");
  installPreview=await installer.RunAsync(preparedPackage,fixture,"Preview");Check(installPreview?.Changed==0&&new PlanPresentation(installPreview).Unchanged.Length==78,"recheck skips every payload and documentation file without rewriting");
  installPreview=await installer.RunAsync(preparedPackage,fixture,"RollbackPreview");Check(installPreview?.Changed==40&&new PlanPresentation(installPreview).DocumentsOnly,"rollback identifies a documentation-only transaction");
  lastInstallResult=await installer.RunAsync(preparedPackage,fixture,"Rollback",installPreview!.Token);Check(lastInstallResult?.Message=="RolledBack"&&Equal(before,Snapshot()),"documentation rollback restores exact original fixture files and preserves fixes");
  // A runtime configuration is still a functional change even though it is JSON.
  var runtime=initial with{Files=[new("mods/Fix/runtime-baseline.json","write",true,"old","new")],Changed=1};
  Check(!new PlanPresentation(runtime).DocumentsOnly&&new PlanPresentation(runtime).Runtime.Length==1,"runtime JSON is never mistaken for a player document");
  var mixed=initial with{Files=initial.Files.Concat(runtime.Files).Append(new("mods/OldFix/OldFix.dll","remove",true,"old","")).ToArray(),Changed=42};
  var mixedView=new PlanPresentation(mixed);Check(!mixedView.DocumentsOnly&&mixedView.Runtime.Length==1&&mixedView.Legacy.Length==1,"mixed maintenance retains runtime and legacy removal warnings");
 }
}
