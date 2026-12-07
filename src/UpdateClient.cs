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
namespace FzuAttendance {
sealed class ReleaseUpdate {public Version Version;public string Name,Url,Hash,Source;}
static class UpdateClient {
 internal const string DefaultSource="Veiluna/fzu-attendance-assistant";
 sealed class UpdateResponse {public string Url,Text;}
 enum TransferKind {Metadata,Page,Asset}
 sealed class HttpReply : IDisposable {
  public int Status;public string Location,Url;public Stream Body;public Action Close;bool disposed;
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
 const string Repository="https://github.com/"+DefaultSource+"/";
 static HttpReply RequestOnce(string url){ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;var request=(HttpWebRequest)WebRequest.Create(url);request.AllowAutoRedirect=false;request.UserAgent="FzuAttendanceAssistant";request.Timeout=30000;request.ReadWriteTimeout=60000;
  try{var response=(HttpWebResponse)request.GetResponse();try{return new HttpReply{Status=(int)response.StatusCode,Location=response.Headers[HttpResponseHeader.Location],Body=response.GetResponseStream(),Close=response.Close};}catch{response.Close();throw;}}
  catch(WebException error){var reply=error.Response as HttpWebResponse;try{Store.Log("更新连接失败："+new Uri(url).Host+"；"+error.Status+"；HTTP="+(reply==null?"无":((int)reply.StatusCode).ToString()));}finally{if(error.Response!=null)error.Response.Close();}throw;}
 }
 static bool SecureTransferUri(string value,out Uri uri){
  uri=null;return value!=null&&Regex.IsMatch(value,@"\Ahttps://[A-Za-z0-9.-]+/",RegexOptions.IgnoreCase)&&
   value.IndexOf('\\')<0&&value.IndexOf('\r')<0&&value.IndexOf('\n')<0&&Uri.TryCreate(value,UriKind.Absolute,out uri)&&uri.Scheme==Uri.UriSchemeHttps&&uri.UserInfo==""&&uri.Fragment=="";
 }
 static bool AllowedInitialUri(string url,TransferKind kind){
  Uri uri;if(!SecureTransferUri(url,out uri)||uri.Query!="")return false;
  string path=uri.AbsolutePath,source;
  if(kind==TransferKind.Metadata){if(!String.Equals(uri.Host,"api.github.com",StringComparison.OrdinalIgnoreCase)||!Regex.IsMatch(path,@"\A/repos/[^/]+/[^/]+/releases/latest\z"))return false;string[] parts=path.Split('/');source=parts[2]+"/"+parts[3];}
  else{if(!String.Equals(uri.Host,"github.com",StringComparison.OrdinalIgnoreCase))return false;string[] parts=path.Split('/');if(parts.Length<4)return false;source=parts[1]+"/"+parts[2];
   if(kind==TransferKind.Page){if(!String.Equals(url,RepositoryUrl(source)+"releases/latest",StringComparison.OrdinalIgnoreCase))return false;}
   else if(!Regex.IsMatch(path,@"\A/[^/]+/[^/]+/releases/download/v[0-9]+\.[0-9]+\.[0-9]+/(?:FzuAttendanceAssistant-Setup-[0-9]+\.[0-9]+\.[0-9]+\.exe|SHA256SUMS\.txt)\z"))return false;
  }
  try{return NormalizeSource(source)==source;}catch(InvalidOperationException){return false;}
 }
 static bool AllowedRedirect(string initial,string target,TransferKind kind){
  Uri uri;if(kind==TransferKind.Metadata||!SecureTransferUri(target,out uri))return false;
  if(kind==TransferKind.Asset)return String.Equals(uri.Host,"release-assets.githubusercontent.com",StringComparison.OrdinalIgnoreCase);
  if(uri.Query!="")return false;
  string prefix=initial.Substring(0,initial.Length-"releases/latest".Length)+"releases/tag/";
  return target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&Regex.IsMatch(target.Substring(prefix.Length),@"\Av[0-9]+\.[0-9]+\.[0-9]+\z");
 }
 static HttpReply Response(string url,TransferKind kind){return Response(url,kind,RequestOnce);}
 static HttpReply Response(string url,TransferKind kind,Func<string,HttpReply> send){
  if(!AllowedInitialUri(url,kind))throw new InvalidOperationException("更新请求来源无效。");string current=url;
  for(int redirects=0;;redirects++){
   HttpReply reply=send(current);if(reply.Status==200){reply.Url=current;return reply;}
   try{
    if(reply.Status!=301&&reply.Status!=302&&reply.Status!=303&&reply.Status!=307&&reply.Status!=308)throw new WebException("更新服务返回了无效状态。");
    Uri next;if(redirects>=3||String.IsNullOrEmpty(reply.Location)||Regex.IsMatch(reply.Location,@"[\x00-\x20\x7f]")||!Uri.TryCreate(new Uri(current),reply.Location,out next)||!AllowedRedirect(url,next.AbsoluteUri,kind))throw new InvalidOperationException("更新服务的重定向来源无效，已停止更新。");
    // Validate the original authority too: Uri otherwise erases explicit :443.
    Uri raw;if(Uri.TryCreate(reply.Location,UriKind.Absolute,out raw)){if(!SecureTransferUri(reply.Location,out raw))throw new InvalidOperationException("更新服务的重定向来源无效，已停止更新。");}
    else if(reply.Location.StartsWith("//",StringComparison.Ordinal)||reply.Location.IndexOf('\\')>=0||reply.Location.IndexOf(':')>=0)throw new InvalidOperationException("更新服务的重定向来源无效，已停止更新。");
    current=next.AbsoluteUri;
   }finally{reply.Dispose();}
  }
 }
 public static ReleaseUpdate Parse(string json){return Parse(json,DefaultSource);}
 public static ReleaseUpdate Parse(string json,string source){
  source=NormalizeSource(source);
  var data=Store.Json.Deserialize<Dictionary<string,object>>(json);if(Convert.ToBoolean(data["draft"])||Convert.ToBoolean(data["prerelease"]))throw new InvalidOperationException("此版本尚未正式发布。");
  string tag=Convert.ToString(data["tag_name"]);if(!Regex.IsMatch(tag,@"\Av[0-9]+\.[0-9]+\.[0-9]+\z"))throw new InvalidOperationException("更新版本号无效。");
  string name="FzuAttendanceAssistant-Setup-"+tag.Substring(1)+".exe";
  foreach(var value in (IEnumerable)data["assets"]){var asset=(Dictionary<string,object>)value;if(Convert.ToString(asset["name"])!=name||Convert.ToString(asset["state"])!="uploaded")continue;
   string url=Convert.ToString(asset["browser_download_url"]),hash=asset.ContainsKey("digest")?Convert.ToString(asset["digest"]):"";
   if(!MatchesAsset(url,source,tag,name)||!Regex.IsMatch(hash,@"\Asha256:[a-fA-F0-9]{64}\z"))throw new InvalidOperationException("安装包来源或校验信息无效，未进行更新。");
   return new ReleaseUpdate{Version=new Version(tag.Substring(1)),Name=name,Url=url,Hash=hash.Substring(7),Source=source};
  }throw new InvalidOperationException("最新版安装包尚未上传完成，请稍后再试。");
 }
 static UpdateResponse ReadResponse(string url,int limit,bool redirectOnly){using(var response=Response(url,redirectOnly?TransferKind.Page:(url.StartsWith("https://api.github.com/",StringComparison.Ordinal)?TransferKind.Metadata:TransferKind.Asset))){
  if(redirectOnly)return new UpdateResponse{Url=response.Url,Text=""};
  using(var memory=new MemoryStream()){CopyBounded(response.Body,memory,limit);return new UpdateResponse{Url=response.Url,Text=Encoding.UTF8.GetString(memory.ToArray())};}
 }}
 public static ReleaseUpdate Latest(){return Latest(DefaultSource);}
 public static ReleaseUpdate Latest(string source){return Latest(source,ReadResponse);}
 static ReleaseUpdate Latest(string source,Func<string,int,bool,UpdateResponse> fetch){source=NormalizeSource(source);string repository=RepositoryUrl(source);
  try{return Parse(fetch("https://api.github.com/repos/"+source+"/releases/latest",2*1024*1024,false).Text,source);}catch(WebException){
  // Public releases also work when GitHub's anonymous API quota is exhausted.
  string url=fetch(repository+"releases/latest",0,true).Url,prefix=repository+"releases/tag/";
  if(url==null||!url.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("尚未找到正式发布版本。");string tag=url.Substring(prefix.Length);
  if(!Regex.IsMatch(tag,@"\Av[0-9]+\.[0-9]+\.[0-9]+\z"))throw new InvalidOperationException("更新版本号无效。");string name="FzuAttendanceAssistant-Setup-"+tag.Substring(1)+".exe";
  string checksum=fetch(repository+"releases/download/"+tag+"/SHA256SUMS.txt",65536,false).Text;var match=Regex.Match(checksum,@"^([a-fA-F0-9]{64})[ \t]+\*?"+Regex.Escape(name)+@"[ \t]*\r?$",RegexOptions.Multiline);if(!match.Success)throw new InvalidOperationException("缺少安装包校验信息。");return new ReleaseUpdate{Version=new Version(tag.Substring(1)),Name=name,Url=repository+"releases/download/"+tag+"/"+name,Hash=match.Groups[1].Value,Source=source};
 }}
 static void CopyBounded(Stream input,Stream output,long limit){var buffer=new byte[65536];long total=0;int read;while((read=input.Read(buffer,0,buffer.Length))>0){total+=read;if(total>limit)throw new InvalidOperationException("更新文件超出允许大小。");output.Write(buffer,0,read);}}
 static bool Verify(Stream input,string expected){using(var sha=SHA256.Create()){return String.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-",""),expected,StringComparison.OrdinalIgnoreCase);}}
 public static bool Verify(string path,string expected){using(var input=File.OpenRead(path)){return Verify(input,expected);}}
 public static string Download(ReleaseUpdate release){return Download(release,delegate(string url,Stream output){using(var response=Response(url,TransferKind.Asset))CopyBounded(response.Body,output,64*1024*1024);});}
 static string Download(ReleaseUpdate release,Action<string,Stream> transfer){
  if(release==null||release.Version==null||release.Version.Build<0||release.Version.Revision>0||
     release.Name!="FzuAttendanceAssistant-Setup-"+release.Version.ToString(3)+".exe"||
     !MatchesAsset(release.Url,release.Source,"v"+release.Version.ToString(3),release.Name)||
     !Regex.IsMatch(release.Hash??"",@"\A[a-fA-F0-9]{64}\z"))throw new InvalidOperationException("安装包来源或校验信息无效，未进行更新。");
  string root=Store.FilePath("updates"),dir=Path.Combine(root,"download-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(root);CheckDirectory(root);Directory.CreateDirectory(dir);
  string file=Path.Combine(dir,release.Name),temp=file+".partial";
  ValidateInstallerPath(file,root);
  bool ownPartial=false;
  try{using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){ownPartial=true;transfer(release.Url,output);}
   if(!Verify(temp,release.Hash))throw new InvalidOperationException("安装包校验失败，未启动安装，请重新检查更新。");File.Move(temp,file);return file;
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
  try{if(!Verify(input,expectedHash))throw new InvalidOperationException("安装包在交接后发生变化，未启动安装，请重新检查更新。");return input;}catch{input.Dispose();throw;}
 }
 static void ValidateRunnerPath(string installer,string runner){
  string expected=Path.Combine(Path.GetDirectoryName(installer),"UpdateRunner.exe");
  if(!String.Equals(Path.GetFullPath(runner),expected,StringComparison.OrdinalIgnoreCase)||(File.GetAttributes(expected)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("更新程序位置无效。");
 }
 public static void StartInstall(string installer,string expectedHash){StartInstall(installer,expectedHash,Broker,System.Windows.Forms.Application.ExecutablePath,Startup.Enabled());}
 static void StartInstall(string installer,string expectedHash,Action<string,string,string> broker,string executable,bool startup){
  installer=ValidateInstallerPath(installer,Store.FilePath("updates"));
  using(var verified=OpenVerifiedInstaller(installer,expectedHash)){
   string runner=Path.Combine(Path.GetDirectoryName(installer),"UpdateRunner.exe");File.Copy(executable,runner,false);
   try{string args="--install-update "+Quote(installer)+" "+Quote(Store.Dir)+" "+Process.GetCurrentProcess().Id+" "+(startup?"1":"0")+" "+expectedHash;broker(runner,args,Path.GetDirectoryName(runner));}
   catch{TryCleanup(delegate{ValidateInstallerPath(installer,Store.FilePath("updates"));DeleteRegularFile(runner);});throw;}
  }
 }
 public static int Worker(string[] args){
  if(args.Length!=6||args[0]!="--install-update"||(args[4]!="0"&&args[4]!="1")||!Regex.IsMatch(args[5]??"",@"\A[a-fA-F0-9]{64}\z"))throw new InvalidOperationException("更新参数无效。");
  string directory=FullDirectory(args[2]),data=File.Exists(Path.Combine(directory,"installed.flag"))?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FzuAttendanceAssistant"):directory;
  string installer=ValidateInstallerPath(args[1],Path.Combine(data,"updates"));
  ValidateRunnerPath(installer,System.Windows.Forms.Application.ExecutablePath);
  int pid;if(!Int32.TryParse(args[3],out pid)||pid<=0)throw new InvalidOperationException("更新进程参数无效。");string original=Path.Combine(directory,"晚点名助手.exe");
  return RunInstallWorker(installer,args[5],delegate{
   try{using(var source=Process.GetProcessById(pid)){if(!String.Equals(source.MainModule.FileName,original,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("源程序不匹配。");if(!source.WaitForExit(45000))throw new InvalidOperationException("助手尚未退出，未开始安装。");}}catch(ArgumentException){}
  },delegate(string file){
   using(var setup=Process.Start(new ProcessStartInfo(file,"/SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR="+Quote(directory)+" /TASKS="+Quote(args[4]=="1"?"desktopicon,startup":"desktopicon")){UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden})){if(setup==null)throw new InvalidOperationException("未能启动安装程序。");if(!setup.WaitForExit(300000))throw new InvalidOperationException("安装仍在进行，请等待安装完成。");if(setup.ExitCode!=0)throw new InvalidOperationException("更新未完成，安装返回代码 "+setup.ExitCode);}
  },delegate{Broker(original,"--background",directory);},delegate{FinishWorkerFiles(installer,Path.Combine(data,"updates"));});
 }
 static int RunInstallWorker(string installer,string expectedHash,Action waitForSource,Action<string> execute,Action restore,Action finish){
  bool stopped=false;try{waitForSource();stopped=true;using(var verified=OpenVerifiedInstaller(installer,expectedHash)){execute(installer);}return 0;}
  finally{try{finish();}finally{if(stopped)restore();}}
 }
 public static void Tests(){
  InstallSafetyTests();RedirectSafetyTests();
  string[] accepted={"Other-Owner/assistant.update","https://github.com/Other-Owner/assistant.update","https://github.com/Other-Owner/assistant.update.git/","  Other-Owner/assistant.update  "};
  foreach(string input in accepted)if(NormalizeSource(input)!="Other-Owner/assistant.update"||NormalizeSource(NormalizeSource(input))!=NormalizeSource(input))throw new Exception("仓库输入规范化或幂等性失败");
  string[] invalid={null,"","owner","owner/repo/extra","owner/repo/","https://example.com/owner/repo","http://github.com/owner/repo","https://user@github.com/owner/repo","https://github.com:443/owner/repo","https://github.com/owner/repo?x=1","https://github.com/owner/repo#x","https://github.com/owner/./repo","https://github.com/owner/%72epo","https://github.com/owner/repo/releases","https://github.com/owner/repo//","https://github.com\\owner\\repo","-owner/repo","owner--name/repo","owner/..","owner/.git","owner/repo name","owner/repo\nname",new string('a',40)+"/repo"};
  foreach(string input in invalid){bool denied=false;try{NormalizeSource(input);}catch(InvalidOperationException){denied=true;}if(!denied)throw new Exception("无效仓库未拒绝："+input);}
  foreach(string input in new[]{"owner/repo.git.git","https://github.com/owner/repo.git.git/","owner/repo.GIT.git"}){bool denied=false;try{NormalizeSource(input);}catch(InvalidOperationException){denied=true;}if(!denied)throw new Exception("重复 .git 后缀未拒绝");}
  var installed=new Version(2,0,0,0);var next=new Version(2,1,0);var newer=new Version(2,2,0);
  var settings=Store.Json.Deserialize<Config>(Store.Json.Serialize(new Config{SkippedUpdateVersion=next.ToString(3)}));
  if(!ShouldOffer(next,installed,"",true)||ShouldOffer(next,installed,settings.SkippedUpdateVersion,true)||
     !ShouldOffer(newer,installed,settings.SkippedUpdateVersion,true)||!ShouldOffer(next,installed,settings.SkippedUpdateVersion,false)||
     ShouldOffer(new Version(2,0,0),installed,"",false))throw new Exception("跳过版本或更新提醒判断失败");
  string hash=new string('a',64);string json="{\"draft\":false,\"prerelease\":false,\"tag_name\":\"v9.8.7\",\"assets\":[{\"name\":\"FzuAttendanceAssistant-Setup-9.8.7.exe\",\"state\":\"uploaded\",\"browser_download_url\":\""+Repository+"releases/download/v9.8.7/FzuAttendanceAssistant-Setup-9.8.7.exe\",\"digest\":\"sha256:"+hash+"\"}]}";
  if(Parse(json).Version!=new Version("9.8.7"))throw new Exception("版本解析失败");bool rejected=false;try{Parse(json.Replace("https://github.com/","https://example.com/"));}catch(InvalidOperationException){rejected=true;}if(!rejected)throw new Exception("外部安装包未被拒绝");
  rejected=false;try{Parse(json.Replace("sha256:"+hash,""));}catch(InvalidOperationException){rejected=true;}if(!rejected)throw new Exception("缺少校验信息未被拒绝");
  string selected="Other-Owner/assistant.update",root=RepositoryUrl(selected),selectedJson=json.Replace(Repository,root);
  ReleaseUpdate selectedRelease=Parse(selectedJson,"https://github.com/"+selected+".git/");
  if(selectedRelease.Source!=selected||selectedRelease.Url!=root+"releases/download/v9.8.7/"+selectedRelease.Name)throw new Exception("更新未绑定所选仓库");
  if(Parse(selectedJson.Replace("Other-Owner","other-owner"),selected).Version!=new Version("9.8.7"))throw new Exception("GitHub 仓库大小写兼容失败");
  foreach(string wrong in new[]{json,selectedJson.Replace(root,root+"extra/"),selectedJson.Replace("sha256:"+hash,"sha256:"+hash+"\\n"),selectedJson.Replace("\"draft\":false","\"draft\":true"),selectedJson.Replace("\"prerelease\":false","\"prerelease\":true"),selectedJson.Replace("v9.8.7","v9.8.7-beta")}){
   rejected=false;try{Parse(wrong,selected);}catch(InvalidOperationException){rejected=true;}if(!rejected)throw new Exception("无效或其它仓库版本未拒绝");
  }
  int calls=0;
  ReleaseUpdate apiRelease=Latest("https://github.com/"+selected+".git/",delegate(string request,int limit,bool redirectOnly){calls++;if(request!="https://api.github.com/repos/"+selected+"/releases/latest"||limit!=2*1024*1024||redirectOnly)throw new Exception("API 未使用所选仓库");return new UpdateResponse{Text=selectedJson};});
  if(calls!=1||apiRelease.Source!=selected)throw new Exception("所选仓库 API 更新失败");
  calls=0;
  ReleaseUpdate fallback=Latest(selected,delegate(string request,int limit,bool redirectOnly){calls++;
   if(calls==1){if(request!="https://api.github.com/repos/"+selected+"/releases/latest")throw new Exception("API 仓库不一致");throw new WebException("offline API quota fixture");}
   if(calls==2){if(request!=root+"releases/latest"||!redirectOnly)throw new Exception("网页回退仓库不一致");return new UpdateResponse{Url=root+"releases/tag/v9.8.7"};}
   if(calls!=3||request!=root+"releases/download/v9.8.7/SHA256SUMS.txt"||limit!=65536||redirectOnly)throw new Exception("校验文件仓库不一致");return new UpdateResponse{Text=hash+" *FzuAttendanceAssistant-Setup-9.8.7.exe\r\n"};
  });
  if(calls!=3||fallback.Source!=selected||fallback.Url!=selectedRelease.Url||fallback.Hash!=hash)throw new Exception("网页回退更新结果错误");
  foreach(string landing in new[]{Repository+"releases/tag/v9.8.7",root+"releases/tag/v9.8.7?x=1",root+"releases/tag/v9.8.7-beta",root+"releases/tag/v9.8.7\n"}){
   calls=0;rejected=false;try{Latest(selected,delegate(string request,int limit,bool redirectOnly){if(++calls==1)throw new WebException("offline fixture");return new UpdateResponse{Url=landing,Text=hash+" *FzuAttendanceAssistant-Setup-9.8.7.exe"};});}catch(InvalidOperationException){rejected=true;}
   if(!rejected||calls!=2)throw new Exception("其它仓库或无效回退页面未拒绝");
  }
  calls=0;rejected=false;try{Latest(selected,delegate(string request,int limit,bool redirectOnly){calls++;return new UpdateResponse{Text=selectedJson.Replace("\"prerelease\":false","\"prerelease\":true")};});}catch(InvalidOperationException){rejected=true;}if(!rejected||calls!=1)throw new Exception("预发布版本绕过过滤");
  calls=0;rejected=false;try{Latest(selected,delegate(string request,int limit,bool redirectOnly){if(++calls==1)throw new WebException("offline fixture");if(calls==2)return new UpdateResponse{Url=root+"releases/tag/v9.8.7"};return new UpdateResponse{Text=hash+" *other.exe"};});}catch(InvalidOperationException){rejected=true;}if(!rejected)throw new Exception("网页回退缺少校验未拒绝");
  selectedRelease.Url="https://example.com/installer.exe";rejected=false;try{Download(selectedRelease);}catch(InvalidOperationException){rejected=true;}if(!rejected)throw new Exception("下载入口未重新检查来源");
  string file=Store.FilePath("update-integrity-test.bin");File.WriteAllText(file,"test");try{if(Verify(file,hash))throw new Exception("损坏内容未被拒绝");}finally{File.Delete(file);}
  File.WriteAllText(Store.FilePath("更新检查.txt"),"通过：仓库输入与幂等校验、所选仓库 API 与网页回退、跨仓库资源拒绝、正式版过滤、独占下载路径、安装交接哈希复核及防写锁、Worker 失败恢复、逐跳重定向限制与响应释放。全部使用离线桩，未安装更新。");
 }
 static void InstallSafetyTests(){
  byte[] first=Encoding.UTF8.GetBytes("offline source A"),second=Encoding.UTF8.GetBytes("offline source B");string firstHash,secondHash;
  using(var sha=SHA256.Create()){firstHash=BitConverter.ToString(sha.ComputeHash(first)).Replace("-","");secondHash=BitConverter.ToString(sha.ComputeHash(second)).Replace("-","");}
  string name="FzuAttendanceAssistant-Setup-9.8.7.exe";
  var a=new ReleaseUpdate{Version=new Version(9,8,7),Name=name,Source=DefaultSource,Url=Repository+"releases/download/v9.8.7/"+name,Hash=firstHash};
  var b=new ReleaseUpdate{Version=new Version(9,8,7),Name=name,Source="Other/assistant",Url="https://github.com/Other/assistant/releases/download/v9.8.7/"+name,Hash=secondHash};
  string aPath=null,bPath=null,latePath=null,collisionPath=null;
  try{
   aPath=Download(a,delegate(string url,Stream output){bPath=Download(b,delegate(string ignored,Stream other){other.Write(second,0,second.Length);});output.Write(first,0,first.Length);});
   latePath=Download(a,delegate(string ignored,Stream output){output.Write(first,0,first.Length);});
   if(aPath==bPath||aPath==latePath||bPath==latePath||!Verify(aPath,firstHash)||!Verify(bPath,secondHash)||!Verify(latePath,firstHash))throw new Exception("重叠或晚到下载覆盖了另一仓库安装包");
   bool collision=false;try{Download(a,delegate(string url,Stream output){string partial=((FileStream)output).Name;collisionPath=partial.Substring(0,partial.Length-".partial".Length);File.WriteAllBytes(collisionPath,second);output.Write(first,0,first.Length);});}catch(IOException){collision=true;}
   if(!collision||!Verify(collisionPath,secondHash)||File.Exists(collisionPath+".partial"))throw new Exception("已存在的最终文件被覆盖或临时文件未清理");
   ValidateInstallerPath(aPath,Store.FilePath("updates"));bool denied=false;
   try{ValidateInstallerPath(Path.Combine(Store.FilePath("updates"),name),Store.FilePath("updates"));}catch(InvalidOperationException){denied=true;}if(!denied)throw new Exception("安装包目录限制失效");
   foreach(string wrong in new[]{Path.Combine(Path.GetDirectoryName(aPath),"other.exe"),aPath+":stream",Path.Combine(Path.GetDirectoryName(aPath),"nested",name)}){denied=false;try{ValidateInstallerPath(wrong,Store.FilePath("updates"));}catch(InvalidOperationException){denied=true;}catch(NotSupportedException){denied=true;}if(!denied)throw new Exception("安装包名称或子目录限制失效");}
   string failedDir=null;denied=false;
   try{Download(a,delegate(string url,Stream output){failedDir=Path.GetDirectoryName(((FileStream)output).Name);output.Write(second,0,second.Length);});}catch(InvalidOperationException){denied=true;}
   if(!denied||Directory.Exists(failedDir))throw new Exception("校验失败后遗留了下载目录");
   int launches=0,resumes=0,finished=0;Action finish=delegate{finished++;};
   RunInstallWorker(aPath,firstHash,delegate{},delegate(string path){launches++;bool blocked=false;try{File.WriteAllText(path,"overwritten");}catch(IOException){blocked=true;}if(!blocked)throw new Exception("启动子进程前安装包仍可覆写");},delegate{resumes++;},finish);
   if(launches!=1||resumes!=1||finished!=1)throw new Exception("正常安装交接未释放缓存或恢复界面");
   File.WriteAllText(aPath,"damaged after handoff");denied=false;
   try{RunInstallWorker(aPath,firstHash,delegate{},delegate(string path){launches++;},delegate{resumes++;},finish);}catch(InvalidOperationException){denied=true;}
   if(!denied||launches!=1||resumes!=2||finished!=2)throw new Exception("交接后磁盘损坏未阻止执行、释放缓存或恢复界面");
   denied=false;try{RunInstallWorker(bPath,secondHash,delegate{},delegate(string path){throw new IOException("offline launch failure");},delegate{resumes++;},finish);}catch(IOException){denied=true;}
   if(!denied||resumes!=3||finished!=3)throw new Exception("Worker 启动失败后未释放缓存或恢复界面");
   denied=false;try{RunInstallWorker(bPath,secondHash,delegate{throw new InvalidOperationException("offline original still running");},delegate(string path){launches++;},delegate{resumes++;},finish);}catch(InvalidOperationException){denied=true;}if(!denied||resumes!=3||launches!=1||finished!=4)throw new Exception("源程序未退出时执行安装、重复恢复界面或遗留缓存");
   denied=false;try{StartInstall(bPath,secondHash,delegate{throw new IOException("offline broker failure");},System.Windows.Forms.Application.ExecutablePath,false);}catch(IOException){denied=true;}
   if(!denied||File.Exists(Path.Combine(Path.GetDirectoryName(bPath),"UpdateRunner.exe")))throw new Exception("交接失败后遗留了新复制的 Runner");
   string args=null;StartInstall(bPath,secondHash,delegate(string exe,string arguments,string directory){args=arguments;if(Path.GetDirectoryName(exe)!=Path.GetDirectoryName(bPath)||!File.Exists(exe))throw new Exception("Runner 未绑定独占下载目录");},System.Windows.Forms.Application.ExecutablePath,false);
   if(args==null||!args.EndsWith(" "+secondHash,StringComparison.Ordinal))throw new Exception("原始可信哈希未传给 Worker");
   ValidateRunnerPath(bPath,Path.Combine(Path.GetDirectoryName(bPath),"UpdateRunner.exe"));denied=false;try{ValidateRunnerPath(bPath,Path.Combine(Path.GetDirectoryName(aPath),"UpdateRunner.exe"));}catch(InvalidOperationException){denied=true;}if(!denied)throw new Exception("Worker 未限制在对应安装包目录");
  }finally{foreach(string path in new[]{aPath,bPath,latePath,collisionPath})if(path!=null){string dir=Path.GetDirectoryName(path);foreach(string child in Directory.GetFiles(dir))File.Delete(child);Directory.Delete(dir);}}
 }
 static void RedirectSafetyTests(){
  string asset=Repository+"releases/download/v9.8.7/FzuAttendanceAssistant-Setup-9.8.7.exe",cdn="https://release-assets.githubusercontent.com/fixture/asset?signature=offline";
  int requests=0,closed=0;
  using(var response=Response(asset,TransferKind.Asset,delegate(string url){requests++;if(requests==1)return new HttpReply{Status=302,Location=cdn,Close=delegate{closed++;}};if(url!=cdn)throw new Exception("未请求允许的发布 CDN");return new HttpReply{Status=200,Body=new MemoryStream(),Close=delegate{closed++;}};})){}
  if(requests!=2||closed!=2)throw new Exception("发布 CDN 跳转或响应释放错误");
  foreach(string target in new[]{"https://example.com/asset","http://release-assets.githubusercontent.com/asset","https://release-assets.githubusercontent.com.evil.test/asset","https://user@release-assets.githubusercontent.com/asset","https://release-assets.githubusercontent.com:443/asset"," https://release-assets.githubusercontent.com:443/asset","https://release-assets.githubusercontent.com/asset#fragment","//release-assets.githubusercontent.com/asset",Repository.Replace("Veiluna/","Other/")+"releases/download/v9.8.7/FzuAttendanceAssistant-Setup-9.8.7.exe"}){
   requests=0;closed=0;bool denied=false;try{using(var response=Response(asset,TransferKind.Asset,delegate(string url){requests++;return new HttpReply{Status=302,Location=target,Close=delegate{closed++;}};})){}}catch(InvalidOperationException){denied=true;}if(!denied||requests!=1||closed!=1)throw new Exception("不可信发布跳转未在请求前拒绝");
  }
  requests=0;bool rejected=false;try{using(var response=Response("https://api.github.com/repos/"+DefaultSource+"/releases/latest",TransferKind.Metadata,delegate(string url){requests++;return new HttpReply{Status=301,Location="https://api.github.com/repositories/123/releases/latest"};})){}}catch(InvalidOperationException){rejected=true;}if(!rejected||requests!=1)throw new Exception("API 仓库重定向未拒绝");
  requests=0;using(var response=Response(Repository+"releases/latest",TransferKind.Page,delegate(string url){if(++requests==1)return new HttpReply{Status=302,Location="/"+DefaultSource+"/releases/tag/v9.8.7"};return new HttpReply{Status=200};})){}if(requests!=2)throw new Exception("同仓库正式版页面跳转失败");
  foreach(string target in new[]{"https://github.com/Other/assistant/releases/tag/v9.8.7",Repository+"releases/tag/v9.8.7-beta",Repository+"releases/tag/v9.8.7?query=1","https://example.com/releases/tag/v9.8.7"}){
   requests=0;closed=0;rejected=false;try{using(var response=Response(Repository+"releases/latest",TransferKind.Page,delegate(string url){requests++;return new HttpReply{Status=302,Location=target,Close=delegate{closed++;}};})){}}catch(InvalidOperationException){rejected=true;}if(!rejected||requests!=1||closed!=1)throw new Exception("网页跳转绕过所选正式版仓库");
  }
  foreach(string target in new[]{"https://example.com/second-hop",Repository+"releases/download/v9.8.7/FzuAttendanceAssistant-Setup-9.8.7.exe"}){
   requests=0;closed=0;rejected=false;try{using(var response=Response(asset,TransferKind.Asset,delegate(string url){requests++;return new HttpReply{Status=302,Location=requests==1?cdn:target,Close=delegate{closed++;}};})){}}catch(InvalidOperationException){rejected=true;}if(!rejected||requests!=2||closed!=2)throw new Exception("发布 CDN 二次跳转绕过来源限制");
  }
  requests=0;using(var response=Response(Repository+"releases/download/v9.8.7/SHA256SUMS.txt",TransferKind.Asset,delegate(string url){if(++requests==1)return new HttpReply{Status=302,Location=cdn};return new HttpReply{Status=200};})){}if(requests!=2)throw new Exception("校验文件的发布 CDN 跳转失败");
  requests=0;closed=0;rejected=false;try{using(var response=Response(asset,TransferKind.Asset,delegate(string url){requests++;return new HttpReply{Status=302,Location=cdn,Close=delegate{closed++;}};})){}}catch(InvalidOperationException){rejected=true;}if(!rejected||requests>4||closed!=requests)throw new Exception("重定向次数或逐跳释放限制失败");
 }
}
}
