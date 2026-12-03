using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpirePatch;
public static class UpdateChecks
{
 internal sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler
 {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(respond(request));}}
 internal static readonly byte[] Payload=Encoding.UTF8.GetBytes("isolated updater download test; never executed");
 internal static ManagerRelease Sample(string version="0.9.0")=>new(version,"新增：模组批量查看。\n改进：更新说明展示。\n修复：示例问题。\n\n此页面为隔离测试，不是已发布版本。",DateTimeOffset.Parse("2026-11-02T00:00:00Z"),$"SpirePatch-v{version}-win-x64.zip",Payload.Length,Convert.ToHexString(SHA256.HashData(Payload)),ManagerUpdates.RepositoryUrl+$"/releases/download/v{version}/SpirePatch-v{version}-win-x64.zip",ManagerUpdates.Api+"/releases/assets/1",ManagerUpdates.RepositoryUrl+"/releases/tag/v"+version);
 internal static string Json(ManagerRelease release,bool draft=false,bool prerelease=false,string? digest=null)=>JsonSerializer.Serialize(new{draft,prerelease,tag_name="v"+release.Version,body=release.Notes,published_at=release.PublishedAt,html_url=release.ReleaseUrl,assets=new[]{new{name=release.FileName,state="uploaded",size=release.Size,digest=digest??"sha256:"+release.Sha256,browser_download_url=release.DownloadUrl,url=release.AssetApiUrl}}});
 internal static HttpResponseMessage Reply(string json)=>new(HttpStatusCode.OK){Content=new StringContent(json)};
 public static async Task RunAsync(string output)
 {
  Directory.CreateDirectory(Path.GetDirectoryName(output)!);var lines=new List<string>();void Check(bool yes,string text){if(!yes)throw new InvalidOperationException(text);lines.Add("PASS "+text);File.WriteAllLines(output,lines);}
  var sample=Sample();var parsed=ManagerUpdates.ParseRelease(Json(sample));Check(parsed==sample,"release metadata retains version, Chinese notes, date and checksum");
  Check(ManagerUpdates.ParseRelease("\uFEFF"+Json(sample))==sample,"public index accepts UTF-8 BOM from Windows PowerShell");
  Check(ManagerUpdates.IsNewer(Sample("0.10.0"),"0.9.0"),"version comparison is numeric rather than lexical");
  Check(!ManagerUpdates.IsNewer(sample,sample.Version)&&!ManagerUpdates.IsNewer(sample,"1.0.0"),"equal and older releases never request downgrade");
  foreach(var version in new[]{"0.8.0-beta","0.8","../0.8.0","v0.8.0","00.8.0"}){try{ManagerUpdates.StableVersion(version);throw new Exception("bad version accepted");}catch(InvalidDataException){}}
  Check(true,"invalid, prerelease and path-like versions rejected");
  foreach(var json in new[]{Json(sample,true),Json(sample,false,true),Json(sample,digest:""),Json(sample with{Notes=""})}){try{ManagerUpdates.ParseRelease(json);throw new Exception("bad release accepted");}catch(InvalidDataException){}}
  Check(true,"draft, prerelease, missing checksum and missing release notes rejected");
  var betaOne=Sample("0.14.0-beta.1");
  var betaTwo=Sample("0.14.1-beta.1");
  var latestBeta=Sample("0.14.2-beta.1");
  Check(ManagerUpdates.ParseRelease(Json(betaOne,prerelease:true),ManagerUpdateChannel.Beta)==betaOne,
   "Beta prereleases are accepted only when explicitly selecting the Beta channel");
  foreach(var badBeta in new[]{Json(betaOne),Json(betaOne,draft:true,prerelease:true)})
  {try{ManagerUpdates.ParseRelease(badBeta,ManagerUpdateChannel.Beta);throw new Exception("invalid beta accepted");}catch(InvalidDataException){}}
  Check(true,"Beta channel rejects stable releases and drafts");
  Check(ManagerUpdates.CompareVersions(betaTwo.Version,betaOne.Version)>0&&
   ManagerUpdates.CompareVersions("0.14.1","0.14.1-beta.1")>0&&
   ManagerUpdates.CompareVersions("0.14.0-beta.2",betaOne.Version)>0&&
   ManagerUpdates.CompareVersions("0.13.1",betaOne.Version)<0,
   "beta/stable ordering follows numeric core and beta sequence");
  Check(ManagerUpdates.CoreVersion(betaTwo.Version)=="0.14.1"&&
   ManagerUpdates.IsBeta(betaTwo.Version)&&!ManagerUpdates.IsBeta("0.14.1"),
   "Beta labels have a trusted three-part assembly core");
  string betaList="["+Json(betaTwo,prerelease:true)+","+Json(sample)+","+
   Json(latestBeta,prerelease:true)+","+Json(betaOne,prerelease:true)+"]";
  int betaRequests=0;
  using(var betaSource=new ManagerUpdates(new Handler(request=>{
   betaRequests++;
   Check(request.RequestUri!.Host=="raw.githubusercontent.com"&&
    request.RequestUri.AbsolutePath.EndsWith("/manager-beta-update.json",StringComparison.Ordinal)&&
    request.Headers.Authorization==null,
    "Beta discovery uses anonymous, cacheable static feed instead of GitHub Releases API");
   return Reply(Json(latestBeta,prerelease:true));
  })))
  {
   Check(await betaSource.CheckAsync(ManagerUpdateChannel.Beta)==latestBeta&&betaRequests==1,
    "Beta source succeeds from one static metadata request without hitting rate-limited API");
  }
  int betaFallbackRequests=0;
  using(var betaFallback=new ManagerUpdates(new Handler(request=>{
   betaFallbackRequests++;
   if(request.RequestUri!.AbsolutePath.EndsWith("/manager-beta-update.json",StringComparison.Ordinal))
    return new(HttpStatusCode.Forbidden);
   Check(request.RequestUri.AbsolutePath.EndsWith("/releases")&&
    request.RequestUri.Query.Contains("per_page=",StringComparison.Ordinal),
    "only a failed static feed triggers official GitHub API fallback");
   return Reply(betaList);
  })))
  {
   Check(await betaFallback.CheckAsync(ManagerUpdateChannel.Beta)==latestBeta&&betaFallbackRequests==2,
    "Beta fallback still picks numerically latest verified release when static feed is inaccessible");
  }
  int unsafeFeedRequests=0;
  using(var unsafeFeed=new ManagerUpdates(new Handler(request=>{
   unsafeFeedRequests++;
   if(request.RequestUri!.AbsolutePath.EndsWith("/manager-beta-update.json",StringComparison.Ordinal))
    return Reply(Json(latestBeta with{Sha256="not-a-sha"},prerelease:true));
   throw new InvalidOperationException("invalid public index must not cause API fallback");
  })))
  {
   try{await unsafeFeed.CheckAsync(ManagerUpdateChannel.Beta);throw new Exception("bad beta feed accepted");}
   catch(InvalidDataException){}
   Check(unsafeFeedRequests==1,
    "invalid Beta metadata is rejected rather than silently replaced or trusted");
  }
  string preferenceRoot=Path.Combine(Path.GetDirectoryName(output)!,"channel-fixture-"+Guid.NewGuid().ToString("N"));
  Check(ManagerUpdates.LoadChannel(preferenceRoot)==ManagerUpdateChannel.Stable,
   "fresh manager uses stable update channel by default");
  ManagerUpdates.SaveChannel(preferenceRoot,ManagerUpdateChannel.Beta);
  Check(ManagerUpdates.LoadChannel(preferenceRoot)==ManagerUpdateChannel.Beta,
   "Beta update channel persists independently from game and MOD files");
  ManagerUpdates.SaveChannel(preferenceRoot,ManagerUpdateChannel.Stable);
  Check(ManagerUpdates.LoadChannel(preferenceRoot)==ManagerUpdateChannel.Stable,
   "switching back to stable saves the preferred channel");
  foreach(var bad in new[]{"0.14.1-beta.0","0.14.1-beta.01","0.14.1-rc.1","0.14.1-beta.99999999999999999"})
  {try{ManagerUpdates.CoreVersion(bad);throw new Exception("bad Beta tag accepted");}catch(InvalidDataException){}}
  Check(true,"invalid prerelease labels and oversized numeric segments are rejected");
  foreach(var bad in new[]{sample with{ReleaseUrl="https://example.com/release"},sample with{AssetApiUrl=ManagerUpdates.Api+"/../assets/1"},sample with{DownloadUrl="https://example.com/other.zip"},sample with{FileName="../bad.zip"},sample with{Size=300_000_000},sample with{Sha256="bad"}}){try{ManagerUpdates.Validate(bad);throw new Exception("bad source accepted");}catch(InvalidDataException){}}
  Check(true,"foreign sources, changed filenames, invalid hashes and oversized assets rejected");
  int checks=0,downloads=0;bool anonymous=true;
  using(var source=new ManagerUpdates(new Handler(r=>{anonymous&=r.Headers.Authorization==null;if((r.RequestUri!.AbsolutePath.EndsWith("/latest")||r.RequestUri.AbsolutePath.EndsWith("/manager-update.json"))){checks++;return Reply(Json(sample));}downloads++;return new(HttpStatusCode.OK){Content=new ByteArrayContent(Payload)};}))){await source.CheckAsync();Check(checks==1&&downloads==0&&anonymous,"checking is anonymous and never downloads the update package");}
  foreach(var code in new[]{HttpStatusCode.NotFound,HttpStatusCode.Forbidden,HttpStatusCode.TooManyRequests}){using var source=new ManagerUpdates(new Handler(_=>new(code)));try{await source.CheckAsync();throw new Exception("HTTP error accepted");}catch(HttpRequestException){}}
  Check(true,"no release and GitHub rate limits are errors rather than latest-version claims");
  using(var source=new ManagerUpdates(new Handler(_=>Reply(new string('x',1024*1024+1))))){try{await source.CheckAsync();throw new Exception("oversized response accepted");}catch(InvalidDataException){}}
  Check(true,"oversized metadata rejected before parsing");
  using(var source=new ManagerUpdates(new Handler(r=>r.RequestUri!.AbsolutePath.EndsWith("/manager-update.json")?new(HttpStatusCode.NotFound):Reply(Json(sample))))){Check(await source.CheckAsync()==sample,"unavailable public index falls back to official release API");}
  int fallbackRequests=0;using(var source=new ManagerUpdates(new Handler(_=>{fallbackRequests++;return Reply(Json(sample with{Sha256="invalid"}));}))){try{await source.CheckAsync();throw new Exception("invalid feed accepted");}catch(InvalidDataException){}Check(fallbackRequests==1,"invalid public index is rejected rather than masked by another source");}
  string directory=Path.Combine(Path.GetDirectoryName(output)!,"更新隔离测试-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);string destination=Path.Combine(directory,"更新包.zip");
  using(var source=new ManagerUpdates(new Handler(r=>{anonymous&=r.Headers.Authorization==null;return new(HttpStatusCode.OK){Content=new ByteArrayContent(Payload)};}))){await source.DownloadAsync(sample,destination);Check(File.ReadAllBytes(destination).SequenceEqual(Payload)&&anonymous,"explicit download saves exact bytes after checksum verification without login");}
  int downloadRequests=0;using(var source=new ManagerUpdates(new Handler(r=>{downloadRequests++;return r.RequestUri!.Host=="github.com"?new(HttpStatusCode.Forbidden):new(HttpStatusCode.OK){Content=new ByteArrayContent(Payload)};}))){await source.DownloadAsync(sample,destination);Check(downloadRequests==2&&File.ReadAllBytes(destination).SequenceEqual(Payload),"unavailable direct download falls back to asset API and verifies bytes");}
  var downloadHosts=new List<string>();
  using(var alternate=new ManagerUpdates(new Handler(r=>{
   downloadHosts.Add(r.RequestUri!.Host);
   return new(HttpStatusCode.OK){Content=new ByteArrayContent(Payload)};
  })))
  {
   await alternate.DownloadAsync(sample,destination,ct:default,preferAssetApi:true);
   Check(downloadHosts.SequenceEqual(["api.github.com"])&&File.ReadAllBytes(destination).SequenceEqual(Payload),
    "manual alternate channel starts with official asset API and verifies the same SHA256");
  }
  File.WriteAllText(destination,"keep existing file");var corrupt=(byte[])Payload.Clone();corrupt[0]^=1;
  foreach(var bytes in new[]{corrupt,Payload[..^1],Payload.Concat(new byte[]{0}).ToArray()}){using var source=new ManagerUpdates(new Handler(_=>new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)}));try{await source.DownloadAsync(sample,destination);throw new Exception("bad download accepted");}catch(InvalidDataException){}Check(File.ReadAllText(destination)=="keep existing file"&&!Directory.EnumerateFiles(directory,"*.part").Any(),"corrupt or wrong-length download preserves existing destination and removes partial data");}
  using(var source=new ManagerUpdates(new Handler(_=>new(HttpStatusCode.OK){Content=new ByteArrayContent(Payload)}))){using var cancellation=new CancellationTokenSource();cancellation.Cancel();try{await source.DownloadAsync(sample,destination,ct:cancellation.Token);throw new Exception("cancel ignored");}catch(OperationCanceledException){}Check(File.ReadAllText(destination)=="keep existing file"&&!Directory.EnumerateFiles(directory,"*.part").Any(),"cancellation preserves existing file and removes temporary download");}
  using(var source=new ManagerUpdates(new Handler(_=>new(HttpStatusCode.OK){Content=new ByteArrayContent(Payload)}))){try{await source.DownloadAsync(sample,Path.Combine(directory,"program.exe"));throw new Exception("non-zip accepted");}catch(InvalidDataException){}Check(!File.Exists(Path.Combine(directory,"program.exe")),"download cannot be saved as an executable");}
 }
}
