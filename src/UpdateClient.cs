using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
namespace FzuAttendance {
sealed class ReleaseUpdate {public Version Version;public string Name,Url,Hash,Source,Notes;public long AssetId,Size;}
static partial class UpdateClient {
 internal const string DefaultSource="Veiluna/fzu-attendance-assistant";
 const long InstallerLimit=64*1024*1024;
 sealed class UpdateResponse {public string Url,Text;public bool HasNext;}
 enum TransferKind {Metadata,Page,Asset}
 sealed class HttpReply : IDisposable {
  public WebHeaderCollection Headers;
  public int Status;public string Location,Url,Range;public long Length=-1;public Stream Body;public Action Close;bool disposed;
  public void Dispose(){if(disposed)return;disposed=true;try{if(Body!=null)Body.Dispose();}finally{if(Close!=null)Close();}}
 }
 public static string NormalizeSource(string input){
  string value=(input??"").Trim();
  if(value.StartsWith("https://",StringComparison.OrdinalIgnoreCase)){
   // Check the original spelling as Uri canonicalization can remove dot segments
   // and default ports before the caller has a chance to reject them.
   Uri uri;
   if(!Regex.IsMatch(value,@"\Ahttps://github\.com/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/?\z",RegexOptions.IgnoreCase)||
      !Uri.TryCreate(value,UriKind.Absolute,out uri)||uri.Scheme!=Uri.UriSchemeHttps||
      !String.Equals(uri.Host,"github.com",StringComparison.OrdinalIgnoreCase)||uri.UserInfo!=""||uri.Query!=""||uri.Fragment!="")throw new InvalidOperationException("请输入 GitHub 仓库 owner/repo 或其 HTTPS 地址。");
   value=uri.AbsolutePath.Trim('/');
  }
  if(value.EndsWith(".git",StringComparison.OrdinalIgnoreCase))value=value.Substring(0,value.Length-4);
  if(value.EndsWith(".git",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("GitHub 仓库名称不能包含重复的 .git 后缀。");
  string[] parts=value.Split('/');
  if(parts.Length!=2||parts[0].Length>39||!Regex.IsMatch(parts[0],@"\A[A-Za-z0-9]+(?:-[A-Za-z0-9]+)*\z")||
     !Regex.IsMatch(parts[1],@"\A[A-Za-z0-9_.-]{1,100}\z")||parts[1]=="."||parts[1]=="..")throw new InvalidOperationException("GitHub 仓库名称无效，请使用 owner/repo。");
  return value;
 }
 static string RepositoryUrl(string source){return "https://github.com/"+NormalizeSource(source)+"/";}
 static bool MatchesAsset(string url,string source,string tag,string name){string repository=RepositoryUrl(source);return url!=null&&url.StartsWith(repository,StringComparison.OrdinalIgnoreCase)&&url.Substring(repository.Length)=="releases/download/"+tag+"/"+name;}
 public static bool ShouldOffer(Version latest,Version installed,string skippedVersion,bool automatic){
  if(latest<=installed)return false;
  Version skipped;
  return !automatic||!Version.TryParse(skippedVersion,out skipped)||latest>skipped;
 }
 internal static string ReleasePage(string source){return RepositoryUrl(source)+"releases/latest";}
 public static ReleaseUpdate Parse(string json){return Parse(json,DefaultSource);}
 public static ReleaseUpdate Parse(string json,string source){
  source=NormalizeSource(source);
  return ParseRelease(Store.Json.Deserialize<Dictionary<string,object>>(json),source);
 }
 static ReleaseUpdate ParseRelease(Dictionary<string,object> data,string source){
  if(!Stable(data))throw new InvalidOperationException("此版本尚未正式发布。");
  string tag=Convert.ToString(data["tag_name"]);if(!Regex.IsMatch(tag,@"\Av[0-9]+\.[0-9]+\.[0-9]+\z"))throw new InvalidOperationException("更新版本号无效。");
  string name="FzuAttendanceAssistant-Setup-"+tag.Substring(1)+".exe";
  foreach(var value in (IEnumerable)data["assets"]){var asset=(Dictionary<string,object>)value;if(Convert.ToString(asset["name"])!=name||Convert.ToString(asset["state"])!="uploaded")continue;
   string url=Convert.ToString(asset["browser_download_url"]),hash=asset.ContainsKey("digest")?Convert.ToString(asset["digest"]):"";
   if(!MatchesAsset(url,source,tag,name)||!Regex.IsMatch(hash,@"\Asha256:[a-fA-F0-9]{64}\z"))throw new InvalidOperationException("安装包来源或校验信息无效，未进行更新。");
   long id,size;
   if(!asset.ContainsKey("id")||!Int64.TryParse(Convert.ToString(asset["id"],CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out id))id=0;
   if(!asset.ContainsKey("size")||!Int64.TryParse(Convert.ToString(asset["size"],CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out size))size=0;
   object body;string notes=data.TryGetValue("body",out body)?body as string:null;
   if(size>InstallerLimit)throw new InvalidOperationException("更新文件超出允许大小。");
   return new ReleaseUpdate{Version=new Version(tag.Substring(1)),Name=name,Url=url,Hash=hash.Substring(7),Source=source,AssetId=id,Size=size,Notes=notes};
  }throw new InvalidOperationException("最新版安装包尚未上传完成，请稍后再试。");
 }
 sealed class NoPreviousRelease : InvalidOperationException {}
 sealed class IncompleteReleaseList : InvalidOperationException {
  internal IncompleteReleaseList(Exception cause=null):base("无法确定上一稳定版。",cause){}
 }
 const int ReleasePageSize=30,MaxReleasePages=50;
 static string ReleaseListUrl(string source,int page){
  return "https://api.github.com/repos/"+source+"/releases?per_page="+ReleasePageSize.ToString(CultureInfo.InvariantCulture)+"&page="+page.ToString(CultureInfo.InvariantCulture);
 }
 static bool Stable(Dictionary<string,object> data){
  object draft,preview;
  return data!=null&&data.TryGetValue("draft",out draft)&&Object.Equals(draft,false)&&data.TryGetValue("prerelease",out preview)&&Object.Equals(preview,false);
 }
 internal static ReleaseUpdate Previous(string source,Version current,CancellationToken token,Action<string> report){
  return Previous(source,current,new Transfer(token,report).ReadResponse);
 }
 // Only the user-initiated recovery path may select an older release.
 static ReleaseUpdate Previous(string source,Version current,Func<string,int,bool,UpdateResponse> fetch){
  source=NormalizeSource(source);
  var installed=new Version(current.ToString(3));
  Dictionary<string,object> chosen=null;Version best=null;
  for(int page=1;;page++){
   if(page>MaxReleasePages)throw new IncompleteReleaseList();
   UpdateResponse response;List<Dictionary<string,object>> items;
   try{
    response=fetch(ReleaseListUrl(source,page),2*1024*1024,false);
    items=Store.Json.Deserialize<List<Dictionary<string,object>>>(response.Text);
   }catch(OperationCanceledException){throw;}
   catch(Exception error){throw new IncompleteReleaseList(error);}
   if(items==null||items.Count>ReleasePageSize)throw new IncompleteReleaseList();
   foreach(var item in items){
    object value;if(!Stable(item)||!item.TryGetValue("tag_name",out value))continue;
    string tag=value as string;Version version;
    if(!Regex.IsMatch(tag??"",@"\Av[0-9]+\.[0-9]+\.[0-9]+\z")||!Version.TryParse(tag.Substring(1),out version)||version>=installed||(best!=null&&version<=best))continue;
    best=version;chosen=item;
   }
   // Never follow a URL supplied by Link. Rebuild the next page for this repository.
   if(items.Count<ReleasePageSize&&!response.HasNext)break;
  }
  if(chosen==null)throw new NoPreviousRelease();
  return ParseRelease(chosen,source);
 }
 public static ReleaseUpdate Latest(){return Latest(DefaultSource);}
 public static ReleaseUpdate Latest(string source){return Latest(source,CancellationToken.None,null);}
 internal static ReleaseUpdate Latest(string source,CancellationToken token,Action<string> report){return Latest(source,new Transfer(token,report).ReadResponse);}
 static ReleaseUpdate Latest(string source,Func<string,int,bool,UpdateResponse> fetch){source=NormalizeSource(source);string repository=RepositoryUrl(source);
  try{return Parse(fetch("https://api.github.com/repos/"+source+"/releases/latest",2*1024*1024,false).Text,source);}catch(WebException error){
  if(error.Status==WebExceptionStatus.TrustFailure||error.Status==WebExceptionStatus.SecureChannelFailure)throw;
  var http=error as HttpFailure;if(http!=null&&http.Throttled&&!http.PrimaryQuota)throw;
  // Exhausted anonymous REST quota: use the same repository's public release
  // page and checksum. No API calls, tokens or third-party mirrors on this path.
  string url=fetch(repository+"releases/latest",0,true).Url,prefix=repository+"releases/tag/";
  if(url==null||!url.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("尚未找到正式发布版本。");string tag=url.Substring(prefix.Length);
  if(!Regex.IsMatch(tag,@"\Av[0-9]+\.[0-9]+\.[0-9]+\z"))throw new InvalidOperationException("更新版本号无效。");string name="FzuAttendanceAssistant-Setup-"+tag.Substring(1)+".exe";
  string checksum=fetch(repository+"releases/download/"+tag+"/SHA256SUMS.txt",65536,false).Text;var match=Regex.Match(checksum,@"^([a-fA-F0-9]{64})[ \t]+\*?"+Regex.Escape(name)+@"[ \t]*\r?$",RegexOptions.Multiline);if(!match.Success)throw new InvalidOperationException("缺少安装包校验信息。");return new ReleaseUpdate{Version=new Version(tag.Substring(1)),Name=name,Url=repository+"releases/download/"+tag+"/"+name,Hash=match.Groups[1].Value,Source=source};
 }}
 static bool Verify(Stream input,string expected){using(var sha=SHA256.Create()){return String.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-",""),expected,StringComparison.OrdinalIgnoreCase);}}
 public static bool Verify(string path,string expected){using(var input=File.OpenRead(path)){return Verify(input,expected);}}
 // The diagnostic probe does not populate or consume the persistent cache.
 public static string Download(ReleaseUpdate release){return new Transfer(CancellationToken.None,null).Download(release);}
 internal static string Download(ReleaseUpdate release,CancellationToken token,Action<string> report){return new Transfer(token,report).Cached(release);}
 static string Download(ReleaseUpdate release,Action<string,Stream> transfer){
  if(release==null||release.Size<0||release.Size>InstallerLimit||release.Version==null||release.Version.Build<0||release.Version.Revision>0||
     release.Name!="FzuAttendanceAssistant-Setup-"+release.Version.ToString(3)+".exe"||
     !MatchesAsset(release.Url,release.Source,"v"+release.Version.ToString(3),release.Name)||
     !Regex.IsMatch(release.Hash??"",@"\A[a-fA-F0-9]{64}\z"))throw new InvalidOperationException("安装包来源或校验信息无效，未进行更新。");
  string root=Store.FilePath("updates"),dir=Path.Combine(root,"download-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(root);CheckDirectory(root);Directory.CreateDirectory(dir);
  string file=Path.Combine(dir,release.Name),temp=file+".partial";
  ValidateInstallerPath(file,root);
  bool ownPartial=false;
  try{using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){ownPartial=true;transfer(release.Url,output);}
   if((release.Size>0&&new FileInfo(temp).Length!=release.Size)||!Verify(temp,release.Hash))throw new InvalidOperationException("安装包校验失败，未启动安装，请重新检查更新。");File.Move(temp,file);return file;
  }catch{
   TryCleanup(delegate{ValidateInstallerPath(file,root);if(ownPartial)DeleteRegularFile(temp);Directory.Delete(dir);});
   throw;
  }
 }
 public static void ReleaseDownload(string installer){
  TryCleanup(delegate{
   string file=ValidateInstallerPath(installer,Store.FilePath("updates"));DeleteRegularFile(file);Directory.Delete(Path.GetDirectoryName(file));
  });
 }
 internal static void Probe(ReleaseUpdate release,Func<ReleaseUpdate,string> download){
  string file=download(release);
  try{File.WriteAllText(Store.FilePath("更新下载检查.txt"),"已从 GitHub 仓库 "+release.Source+" 获取 v"+release.Version+" 并验证安装包 SHA256。未启动安装。\nSHA256 "+release.Hash);}
  finally{ReleaseDownload(file);}
 }
 static string Quote(string value){if(value.Contains("\"")||value.Contains("\r")||value.Contains("\n"))throw new InvalidOperationException("更新路径无效。");return "\""+value.TrimEnd('\\')+"\"";}
 public static void Broker(string exe,string args,string directory){dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));dynamic windows=shell.Windows();int hwnd;dynamic desktop=windows.FindWindowSW(0,0,8,out hwnd,1);if(desktop==null)throw new InvalidOperationException("无法启动更新程序，请稍后重试。");desktop.Document.Application.ShellExecute(exe,args,directory,"open",0);}
 static string FullDirectory(string path){string full=Path.GetFullPath(path);return full.Length==Path.GetPathRoot(full).Length?full:full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);}
 static void CheckDirectory(string dir){
  if((File.GetAttributes(dir)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)throw new InvalidOperationException("更新目录无效。");
 }
 static void TryCleanup(Action cleanup){
  try{cleanup();}catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}
 }
 static void DeleteRegularFile(string path){
  FileAttributes attributes;try{attributes=File.GetAttributes(path);}catch(FileNotFoundException){return;}
  if((attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new InvalidOperationException("更新文件位置无效。");
  // Require exclusive access even if a reader allows deleting its open file.
  using(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None,1,FileOptions.DeleteOnClose)){}
 }
 const string WorkerMarker=".worker-finished-v1";
 internal static void FinishWorkerFiles(string installer,string root){
  TryCleanup(delegate{
   string file=ValidateInstallerPath(installer,root),dir=Path.GetDirectoryName(file);
   // Only the worker that validated its own runner publishes this receipt.
   using(var stream=new FileStream(Path.Combine(dir,WorkerMarker),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    byte[] receipt=Encoding.ASCII.GetBytes("finished "+Path.GetFileName(file));stream.Write(receipt,0,receipt.Length);
   }
   CleanWorkerDirectory(dir,root);
  });
 }
 internal static void CleanCompletedWorkers(){
  TryCleanup(delegate{
   string root=Store.FilePath("updates");CheckDirectory(root);
   DateTime cutoff=DateTime.UtcNow.AddDays(-30);
   foreach(string dir in Directory.EnumerateDirectories(root,"cache-*")){
    if(Regex.IsMatch(Path.GetFileName(dir),@"\Acache-[a-f0-9]{64}\z"))TryCleanup(delegate{CleanExpiredCache(dir,cutoff);});
   }
   foreach(string dir in Directory.EnumerateDirectories(root,"download-*")){
    if(Regex.IsMatch(Path.GetFileName(dir),@"\Adownload-[a-f0-9]{32}\z"))TryCleanup(delegate{CleanWorkerDirectory(dir,root);});
   }
  });
 }
 static void CleanWorkerDirectory(string dir,string root){
  CheckDirectory(dir);
  string marker=Path.Combine(dir,WorkerMarker);
  if(!File.Exists(marker)||(File.GetAttributes(marker)&FileAttributes.ReparsePoint)!=0)return;
  using(var receipt=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.None)){
   if(receipt.Length>128)return;
   string record;using(var reader=new StreamReader(receipt,Encoding.ASCII,false,128,true)){record=reader.ReadToEnd();}
   if(!Regex.IsMatch(record,@"\Afinished FzuAttendanceAssistant-Setup-[0-9]+\.[0-9]+\.[0-9]+\.exe\z"))return;
   DeleteRegularFile(ValidateInstallerPath(Path.Combine(dir,record.Substring("finished ".Length)),root));
   DeleteRegularFile(Path.Combine(dir,"UpdateRunner.exe"));
  }
  DeleteRegularFile(marker);Directory.Delete(dir);
 }
 static string ValidateInstallerPath(string installer,string updatesRoot){
  string path=Path.GetFullPath(installer),dir=Path.GetDirectoryName(path),root=FullDirectory(updatesRoot);
  if(!String.Equals(Path.GetDirectoryName(dir),root,StringComparison.OrdinalIgnoreCase)||
     !Regex.IsMatch(Path.GetFileName(dir),@"\Adownload-[a-f0-9]{32}\z")||
     !Regex.IsMatch(Path.GetFileName(path),@"\AFzuAttendanceAssistant-Setup-[0-9]+\.[0-9]+\.[0-9]+\.exe\z")||
     (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0||
     (File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0))throw new InvalidOperationException("更新文件位置无效。");
  return path;
 }
 static FileStream OpenVerifiedInstaller(string installer,string expectedHash){
  if(!Regex.IsMatch(expectedHash??"",@"\A[a-fA-F0-9]{64}\z"))throw new InvalidOperationException("安装包校验信息无效。");
  var input=new FileStream(installer,FileMode.Open,FileAccess.Read,FileShare.Read);
  try{if(input.Length>InstallerLimit||!Verify(input,expectedHash))throw new InvalidOperationException("安装包在交接后发生变化，未启动安装，请重新检查更新。");return input;}catch{input.Dispose();throw;}
 }
 static void ValidateRunnerPath(string installer,string runner){
  string expected=Path.Combine(Path.GetDirectoryName(installer),"UpdateRunner.exe");
  if(!String.Equals(Path.GetFullPath(runner),expected,StringComparison.OrdinalIgnoreCase)||(File.GetAttributes(expected)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("更新程序位置无效。");
 }
 public static void StartInstall(string installer,string expectedHash){StartInstall(installer,expectedHash,Broker,System.Windows.Forms.Application.ExecutablePath);}
 static void StartInstall(string installer,string expectedHash,Action<string,string,string> broker,string executable){
  installer=ValidateInstallerPath(installer,Store.FilePath("updates"));
  using(var verified=OpenVerifiedInstaller(installer,expectedHash)){
   string runner=Path.Combine(Path.GetDirectoryName(installer),"UpdateRunner.exe");File.Copy(executable,runner,false);
   try{string args="--install-update "+Quote(installer)+" "+Quote(Store.Dir)+" "+Process.GetCurrentProcess().Id+" "+expectedHash;broker(runner,args,Path.GetDirectoryName(runner));}
   catch{TryCleanup(delegate{ValidateInstallerPath(installer,Store.FilePath("updates"));DeleteRegularFile(runner);});throw;}
  }
 }
 public static int Worker(string[] args){
  if(args.Length!=5||args[0]!="--install-update"||!Regex.IsMatch(args[4]??"",@"\A[a-fA-F0-9]{64}\z"))throw new InvalidOperationException("更新参数无效。");
  string directory=FullDirectory(args[2]),data=File.Exists(Path.Combine(directory,"installed.flag"))?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FzuAttendanceAssistant"):directory;
  string installer=ValidateInstallerPath(args[1],Path.Combine(data,"updates"));
  ValidateRunnerPath(installer,System.Windows.Forms.Application.ExecutablePath);
  int pid;if(!Int32.TryParse(args[3],out pid)||pid<=0)throw new InvalidOperationException("更新进程参数无效。");string original=Path.Combine(directory,"晚点名助手.exe");
  return RunInstallWorker(installer,args[4],delegate{
   try{using(var source=Process.GetProcessById(pid)){if(!String.Equals(source.MainModule.FileName,original,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("源程序不匹配。");if(!source.WaitForExit(45000))throw new InvalidOperationException("助手尚未退出，未开始安装。");}}catch(ArgumentException){}
  },delegate(string file){
   using(var setup=Process.Start(new ProcessStartInfo(file,"/SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR="+Quote(directory)){UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden})){if(setup==null)throw new InvalidOperationException("未能启动安装程序。");if(!setup.WaitForExit(300000))throw new InvalidOperationException("安装仍在进行，请等待安装完成。");if(setup.ExitCode!=0)throw new InvalidOperationException("更新未完成，安装返回代码 "+setup.ExitCode);}
  },delegate{Broker(original,"--background",directory);},delegate{FinishWorkerFiles(installer,Path.Combine(data,"updates"));});
 }
 static int RunInstallWorker(string installer,string expectedHash,Action waitForSource,Action<string> execute,Action restore,Action finish){
  bool stopped=false;try{waitForSource();stopped=true;using(var verified=OpenVerifiedInstaller(installer,expectedHash)){execute(installer);}return 0;}
  finally{try{finish();}finally{if(stopped)restore();}}
 }
}
}
