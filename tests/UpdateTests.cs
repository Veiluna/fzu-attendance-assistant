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
using System.Threading.Tasks;
using System.Windows.Forms;
static partial class UpdateClient {
 const string Repository="https://github.com/"+DefaultSource+"/";
 static string StableJson(string version){
  string name="FzuAttendanceAssistant-Setup-"+version+".exe";
  return Store.Json.Serialize(new{draft=false,prerelease=false,tag_name="v"+version,body="第一行\n第二行 <script>",assets=new[]{new{id=31,size=6,name=name,state="uploaded",browser_download_url=Repository+"releases/download/v"+version+"/"+name,digest="sha256:bef57ec7f53a6d40beb640a780a639c83bc29ac8a9816f1fc6c5c6dcd93c4721"}}});
 }
 static void AssertUpdate(bool ok,string message){if(!ok)throw new Exception(message);}
 static void PageTests(){
  var current=new Version(2,0,0);
  string root="https://api.github.com/repos/"+DefaultSource+"/releases";
  string first="["+String.Join(",",new List<string>(System.Linq.Enumerable.Repeat(StableJson("1.2.0"),30)))+"]";
  int page=0;
  var transfer=new Transfer(CancellationToken.None,null){Send=delegate(string url,long offset,CancellationToken token){
   AssertUpdate(url==root+"?per_page=30&page="+(++page)&&page<=3,"按相同仓库翻页，不跟随 Link 地址");
   byte[] bytes=Encoding.UTF8.GetBytes(page==1?first:page==2?"["+StableJson("1.5.1")+"]":"["+StableJson("1.9.3")+"]");
   var headers=new WebHeaderCollection();
   if(page==2)headers["Link"]="<https://example.com/bad>; rel=\"next\"";
   return new HttpReply{Status=200,Length=bytes.Length,Body=new MemoryStream(bytes),Headers=headers};
  }};
  AssertUpdate(Previous(DefaultSource,current,transfer.ReadResponse).Version==new Version(1,9,3)&&page==3,"须完整翻页比较，不能返回补发低版本");
  foreach(string query in new[]{"?page=1","?per_page=31&page=1","?per_page=30&page=01","?per_page=30&page=0","?per_page=30&page=1&other=yes","?per_page=30&page=1&page=2","?per_page=30&page=1000","/latest?per_page=30&page=1"}){
   AssertUpdate(!AllowedInitialUri(root+query,TransferKind.Metadata),"错误的分页参数被接受");
  }
  foreach(bool fail in new[]{false,true}){
   page=0;bool refused=false;
   try{Previous(DefaultSource,current,delegate{
    page++;if(page>60)throw new Exception("分页未设上限");
    if(fail&&page==2)throw new WebException("secret",WebExceptionStatus.Timeout);
    return new UpdateResponse{Text=first};
   });}catch(InvalidOperationException e){refused=FailureMessage(e).Contains("无法确定")&&!FailureMessage(e).Contains("secret");}
   AssertUpdate(refused&&page>1,"后续请求失败或达到分页上限不得报告已知的次优版本");
  }
 }
 static void RateTests(){
  string url="https://api.github.com/repos/"+DefaultSource+"/releases/latest";
  foreach(int code in new[]{429,403}){
   foreach(string value in new[]{"60","not-a-time",DateTime.UtcNow.AddMinutes(5).ToString("R",CultureInfo.InvariantCulture),null}){
    var headers=new WebHeaderCollection();
    if(value!=null)headers["Retry-After"]=value;
    else{headers["X-RateLimit-Remaining"]="0";headers["X-RateLimit-Reset"]="4102444800";}
    int calls=0;bool blocked=false;
    var client=new Transfer(CancellationToken.None,null){Send=delegate{calls++;return new HttpReply{Status=code,Headers=headers};},Delay=delegate{throw new Exception("长限流不能快速重试");}};
    try{Latest(DefaultSource,client.ReadResponse);}catch(WebException e){blocked=FailureMessage(e).Contains("稍后重试");}
    AssertUpdate(blocked&&calls==1,"长限流不能立刻重试或换通道");
   }
   AssertUpdate(new HttpFailure(code).WaitSeconds>=60,"缺少限流响应头不能按普通网络错误重试");
   var conflicting=new WebHeaderCollection{{"Retry-After","1"},{"X-RateLimit-Remaining","0"},{"X-RateLimit-Reset","4102444800"}};
   AssertUpdate(new HttpFailure(code,conflicting).WaitSeconds>10,"配额耗尽应同时遵循较晚的重置时间");
   foreach(bool cancel in new[]{true,false})using(var stop=new CancellationTokenSource()){
    int calls=0,delay=0;bool cancelled=false;
    var client=new Transfer(stop.Token,null){Send=delegate{
     if(++calls>1)return Fixture(200,"{}",2,null);
     return new HttpReply{Status=code,Headers=new WebHeaderCollection{{"Retry-After","3"}}};
    },Delay=ms=>{delay=ms;if(cancel)stop.Cancel();}};
    try{client.ReadResponse(url,100,false);}catch(OperationCanceledException){cancelled=true;}
    AssertUpdate(delay>=3000&&calls==(cancel?1:2)&&cancelled==cancel,"短限流必须遵循响应头并允许取消");
   }
  }
 }
 static void NetworkGuardTests(){
  foreach(var status in new[]{WebExceptionStatus.TrustFailure,WebExceptionStatus.SecureChannelFailure}){
   int contacts=0;bool refused=false;
   try{Latest(DefaultSource,delegate{contacts++;throw new WebException("fixture",status);});}
   catch(WebException e){refused=e.Status==status;}
   AssertUpdate(refused&&contacts==1,"证书或安全通道错误不尝试其他来源");
  }
  foreach(int status in new[]{403,429}){
   foreach(bool explicitWait in new[]{false,true}){
    double elapsed=0;
    var window=new ApiWindow(()=>elapsed);
    var headers=new WebHeaderCollection{{"X-RateLimit-Resource","core"},{"X-RateLimit-Remaining","0"},
     {"X-RateLimit-Reset",((long)(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds+120).ToString(CultureInfo.InvariantCulture)}};
    if(explicitWait)headers["Retry-After"]="60";
    int calls=0,pages=0;
    var transfer=new Transfer(CancellationToken.None,null){Delay=ms=>{throw new Exception("冷却期间不能反复等待");}};
    transfer.Send=delegate(string url,long start,CancellationToken token){
     if(url.StartsWith("https://api.github.com/",StringComparison.Ordinal))return window.Execute(delegate{
      if(++calls==1)throw new HttpFailure(status,headers);
      var text=StableJson("2.0.0");return Fixture(200,text,text.Length,null);
     });
     pages++;throw new WebException("no public page in fixture",WebExceptionStatus.ProtocolError);
    };
    foreach(double at in new[]{0d,5d,65d}){
     elapsed=at;
     try{Latest(DefaultSource,transfer.ReadResponse);}catch(WebException){}
    }
    AssertUpdate(calls==1&&pages==(status==403&&!explicitWait?3:0),"冷却跨越多次检查，只有明确的普通 API 配额耗尽可读取公开页");
    elapsed=121;
    AssertUpdate(Latest(DefaultSource,transfer.ReadResponse).Version==new Version(2,0,0)&&calls==2,"重置后重新使用 API");
   }
  }
 }
 static void NetworkPathTests(){
  const string digest="bef57ec7f53a6d40beb640a780a639c83bc29ac8a9816f1fc6c5c6dcd93c4721";
  string root=Repository+"releases/",name="FzuAttendanceAssistant-Setup-9.8.7.exe";
  string target="https://release-assets.githubusercontent.com/path?signature=private";
  int api=0,official=0,cdn=0;
  var reports=new List<string>();
  var transfer=new Transfer(CancellationToken.None,reports.Add){Delay=ms=>{}};
  transfer.Send=delegate(string url,long start,CancellationToken token){
   if(url=="https://api.github.com/repos/"+DefaultSource+"/releases/latest"){
    api++;
    return new HttpReply{Status=403,Headers=new WebHeaderCollection{{"X-RateLimit-Resource","core"},{"X-RateLimit-Remaining","0"},{"X-RateLimit-Reset","4102444800"}}};
   }
   if(url==root+"latest"){official++;return new HttpReply{Status=302,Location=root+"tag/v9.8.7"};}
   if(url==root+"tag/v9.8.7")return Fixture(200,"",0,null);
   if(url==root+"download/v9.8.7/SHA256SUMS.txt"){
    var data=digest+"  "+name+"\n";return Fixture(200,data,data.Length,null);
   }
   throw new Exception("unexpected metadata endpoint");
  };
  var release=Latest(DefaultSource,transfer.ReadResponse);
  AssertUpdate(api==1&&official==1&&release.Hash==digest&&release.AssetId==0&&release.Source==DefaultSource,
   "匿名 API 额度耗尽时应只读同仓库公开发布页及校验清单");
  foreach(bool cancel in new[]{false,true})using(var stop=new CancellationTokenSource()){
   official=cdn=0;
   var asset=new Transfer(stop.Token,reports.Add){Delay=ms=>{if(cancel)stop.Cancel();}};
   asset.Send=delegate(string url,long start,CancellationToken token){
    if(url==release.Url){official++;return new HttpReply{Status=302,Location=target};}
    AssertUpdate(url==target&&start==0,"重连不能改变来源或偏移");
    if(++cdn==1)throw new WebException("private",WebExceptionStatus.SendFailure);
    return Fixture(200,"abcdef",6,null);
   };
   bool stopped=false;
   try{ReleaseDownload(asset.Download(release));}catch(OperationCanceledException){stopped=true;}
   AssertUpdate(stopped==cancel&&official==1&&cdn==(cancel?1:2)&&!reports.Exists(s=>s.Contains("private")),"已验证的附件地址短断流需原地重连且允许撤销");
  }
  int connects=0;
  transfer.Send=delegate(string url,long start,CancellationToken token){
   if(++connects<=3)throw new WebException("offline",WebExceptionStatus.SendFailure);
   return Fixture(200,"",0,null);
  };
  transfer.ReadResponse(root+"latest",0,true);
  AssertUpdate(connects==4,"连续三次短暂握手中断后应仍能打开公开发布页");
  int denied=0;
  transfer.Send=delegate(string url,long start,CancellationToken token){
   if(url==release.Url)return new HttpReply{Status=302,Location=target};
   denied++;throw new WebException("private",WebExceptionStatus.TrustFailure);
  };
  bool refused=false;try{transfer.Download(release);}catch(WebException){refused=true;}
  AssertUpdate(refused&&denied==1,"证书错误不能切换来源或重连");
 }
 static void RecoveryTests(){
  PageTests();RateTests();NetworkPathTests();NetworkGuardTests();
  var list="["+String.Join(",",StableJson("2.0.0"),StableJson("2.1.1"),StableJson("1.2.0"),StableJson("1.9.1").Replace("\"prerelease\":false","\"prerelease\":true"),StableJson("1.8.1"),StableJson("1.8.2").Replace("\"draft\":false","\"draft\":true"))+"]";
  var metadata=new Transfer(CancellationToken.None,null){Send=delegate(string url,long offset,CancellationToken token){
   AssertUpdate(url=="https://api.github.com/repos/"+DefaultSource+"/releases?per_page=30&page=1"&&offset==0,"恢复请求来源不符");
   byte[] bytes=Encoding.UTF8.GetBytes(list);
   return new HttpReply{Status=200,Body=new MemoryStream(bytes),Length=bytes.Length};
  }};
  var previous=Previous(DefaultSource,new Version(2,0,0,0),metadata.ReadResponse);
  AssertUpdate(previous.Version==new Version(1,8,1)&&previous.Notes=="第一行\n第二行 <script>","须过滤当前、未来和非稳定版，并按版本号选择上一版");
  bool refused=false;
  try{Previous(DefaultSource,new Version(2,0,0,0),delegate{return new UpdateResponse{Text=list.Replace(Repository,"https://github.com/other/app/")};});}
  catch(InvalidOperationException){refused=true;}
  AssertUpdate(refused,"不允许恢复跨仓库资源");
  var release=Parse(StableJson("2.4.1"));int requests=0;
  var reports=new List<string>();
  using(var abort=new CancellationTokenSource()){
   var first=new Transfer(abort.Token,reports.Add){Delay=delegate{abort.Cancel();},Send=delegate{requests++;return Fixture(200,"abc",6,null);}};
   bool cancelled=false;try{first.Cached(release);}catch(OperationCanceledException){cancelled=true;}
   AssertUpdate(cancelled&&requests==1,"取消时应留下仅供续传的前缀");
  }
  var next=new Transfer(CancellationToken.None,reports.Add){Send=delegate(string url,long offset,CancellationToken token){
   AssertUpdate(offset==3&&url==release.Url,"重新打开下载器时必须续传");requests++;return Fixture(206,"def",3,"bytes 3-5/6");
  }};
  string path=next.Cached(release),again=next.Cached(release);
  AssertUpdate(path!=again&&Verify(path,release.Hash)&&Verify(again,release.Hash)&&requests==2,"复用须重新验证并保留独立交接目录");
  AssertUpdate(reports.Exists(s=>s.Contains("/s")&&s.Contains("剩余")),"缺少速度和剩余时间");
  ReleaseDownload(path);ReleaseDownload(again);
  string cache=CacheDirectory(release);
  string entry=Directory.GetFiles(cache,"*.part")[0];
  File.WriteAllText(entry,"BROKEN");
  refused=false;try{StageCached(release);}catch(InvalidOperationException){refused=true;}
  AssertUpdate(refused,"退出安装不能信任已损坏的缓存");
  next.Send=delegate(string url,long offset,CancellationToken token){AssertUpdate(offset==0,"损坏完整包必须重下");requests++;return Fixture(200,"abcdef",6,null);};
  ReleaseDownload(next.Cached(release));
  var other=Parse(StableJson("2.4.1").Replace(Repository,"https://github.com/other/app/"),"other/app");
  ReleaseDownload(next.Cached(other));
  AssertUpdate(requests==4,"相同文件不同仓库不得共享缓存");
  AssertUpdate(FailureMessage(new WebException("private",WebExceptionStatus.Timeout)).Contains("超时")&&FailureMessage(new WebException("private",WebExceptionStatus.NameResolutionFailure)).Contains("解析")&&FailureMessage(new HttpFailure(429)).Contains("限流")&&!FailureMessage(new IOException("private")).Contains("private"),"网络错误须区分且不泄露明文");
  PendingTests(release);
  RevokeWhileBusy(release);
  CacheSafetyTests(release);
  DialogTests(previous);
 }
 static void RevokeWhileBusy(ReleaseUpdate release){
  foreach(bool alreadyVerified in new[]{false,true}){
   int installs=0,quits=0;bool busy=true,waiting=false;
   var slow=new TaskCompletionSource<string>();
   var flow=new UpdateCoordinator(new Config()){Current=new Version(2,0,0),Status=delegate{},Log=delegate{},IsQuit=()=>false,SetUpdating=delegate{},
    PrepareExit=()=>true,Interrupt=()=>Task.FromResult(false),Busy=()=>busy,Controls=(s,f)=>{if(s!=null&&s.Contains("等待当前操作"))waiting=true;},
    Latest=source=>Task.FromResult(release),Review=delegate{return DialogResult.Yes;},Download=item=>slow.Task,Stage=item=>Task.FromResult(StageCached(item)),
    Quit=delegate{quits++;},Install=delegate{installs++;}};
   var check=flow.Check(false);
   if(alreadyVerified)slow.SetResult(StageCached(release));
   var exit=flow.InstallOnExit();
   if(!alreadyVerified)slow.SetResult(StageCached(release));
   AssertUpdate(waiting&&(alreadyVerified?!exit.IsCompleted:!check.IsCompleted),"应等候当前操作结束");
   bool visible=flow.PendingVersion==release.Version;
   flow.CancelPending();busy=false;
   check.GetAwaiter().GetResult();exit.GetAwaiter().GetResult();
   AssertUpdate(installs==0&&quits==0&&visible&&flow.PendingVersion==null,"Busy 期间撤销必须阻止退出和安装");
   flow.Download=item=>Task.FromResult(StageCached(item));
   flow.Check(false).GetAwaiter().GetResult();
   bool revoked=false;
   flow.Status=message=>{if(message.StartsWith("校验通过，正在启动")){revoked=true;flow.CancelPending();}};
   flow.InstallOnExit().GetAwaiter().GetResult();
   AssertUpdate(revoked&&installs==0&&quits==0&&flow.PendingVersion==null,"不可逆交接前最后一次撤销应生效");
  }
 }
 static void PendingTests(ReleaseUpdate release){
  var config=new Config();int installs=0,quits=0;
  var flow=new UpdateCoordinator(config){Current=new Version(2,0,0,0),Status=delegate{},Log=delegate{},IsQuit=()=>false,SetUpdating=delegate{},PrepareExit=()=>true,Interrupt=()=>Task.FromResult(false),
   Latest=source=>Task.FromResult(release),Download=item=>Task.FromResult(StageCached(item)),Stage=item=>Task.FromResult(StageCached(item)),
   Quit=delegate{quits++;},Install=delegate(string path,string hash){AssertUpdate(hash==release.Hash&&Verify(path,hash),"退出时交接错误");installs++;ReleaseDownload(path);}};
  flow.Prompt=delegate{return DialogResult.No;};
  flow.Check(false).GetAwaiter().GetResult();
  AssertUpdate(flow.PendingVersion==null&&installs==0,"稍后安装不能自动安装");
  flow.Prompt=delegate{return DialogResult.Yes;};
  flow.Check(false).GetAwaiter().GetResult();
  AssertUpdate(flow.PendingVersion==release.Version&&installs==0&&quits==0,"退出安装不能提前交接");
  config.UpdateSource="other/app";flow.SourceChanged();config.UpdateSource=DefaultSource;flow.SourceChanged();
  AssertUpdate(flow.PendingVersion==null&&installs==0,"切换仓库后再切回不能复活退出计划");
  flow.Check(false).GetAwaiter().GetResult();
  flow.CancelPending();
  AssertUpdate(flow.PendingVersion==null&&installs==0,"撤销退出安装");
  flow.Check(false).GetAwaiter().GetResult();
  flow.PrepareExit=delegate{flow.SourceChanged();return true;};
  flow.InstallOnExit().GetAwaiter().GetResult();
  AssertUpdate(installs==0&&flow.PendingVersion==null,"保存时更新来源失效");
  flow.PrepareExit=()=>true;flow.Check(false).GetAwaiter().GetResult();
  var staging=new TaskCompletionSource<string>();
  var stage=flow.Stage;flow.Stage=item=>staging.Task;
  var handoff=flow.InstallOnExit();flow.Cancel();
  string late=StageCached(release);staging.SetResult(late);handoff.GetAwaiter().GetResult();
  AssertUpdate(!File.Exists(late)&&installs==0&&quits==0,"取消退出安装后不能接收晚到的交接文件");
  flow.Stage=stage;flow.Check(false).GetAwaiter().GetResult();
  flow.InstallOnExit().GetAwaiter().GetResult();
  flow.InstallOnExit().GetAwaiter().GetResult();
  AssertUpdate(installs==1&&quits==1&&flow.PendingVersion==null,"退出时仅交接一次");
  int offers=0;flow.Current=new Version(3,0,0,0);flow.Previous=flow.Latest;
  flow.Review=delegate(ReleaseUpdate shown,bool restore){if(restore)offers++;return DialogResult.OK;};
  flow.Check(false).GetAwaiter().GetResult();
  AssertUpdate(installs==1&&offers==0,"普通检查不允许降级");
  flow.Check(false,true).GetAwaiter().GetResult();
  AssertUpdate(installs==2&&offers==1,"手动恢复需确认目标版本");
  var slow=new TaskCompletionSource<string>();
  flow.Download=item=>slow.Task;flow.Review=delegate{return DialogResult.Yes;};
  var active=flow.Check(false,true);
  AssertUpdate(flow.PendingVersion==release.Version,"退出安装选择在下载阶段不可见");
  flow.InstallOnExit().GetAwaiter().GetResult();
  AssertUpdate(installs==2,"不能在下载完成前交接");
  slow.SetResult(StageCached(release));active.GetAwaiter().GetResult();
  AssertUpdate(installs==3&&flow.PendingVersion==null,"下载期间请求退出应在校验完成后安装");
  slow=new TaskCompletionSource<string>();
  active=flow.Check(false,true);
  flow.InstallOnExit().GetAwaiter().GetResult();flow.CancelPending();
  slow.SetResult(StageCached(release));active.GetAwaiter().GetResult();
  AssertUpdate(installs==3&&flow.PendingVersion==null,"等待退出期间撤销不能在下载完成时安装");
  slow=new TaskCompletionSource<string>();
  active=flow.Check(false,true);var oldPlan=flow.ExitToken;int savedQuits=quits;
  AssertUpdate(oldPlan!=null&&flow.CanUseExitMenu(oldPlan),"打开菜单时捕获退出计划");
  slow.SetException(new InvalidDataException("fixture"));active.GetAwaiter().GetResult();
  AssertUpdate(!flow.CanUseExitMenu(oldPlan)&&flow.PendingVersion==null&&quits==savedQuits,"下载失败后旧菜单不能降为普通退出");
  slow=new TaskCompletionSource<string>();active=flow.Check(false,true);
  AssertUpdate(!flow.CanUseExitMenu(oldPlan)&&!flow.CanUseExitMenu(null),"重新建立同版计划时旧菜单不可用");
  flow.CancelPending();slow.SetResult(StageCached(release));active.GetAwaiter().GetResult();
  AssertUpdate(flow.CanUseExitMenu(null)&&installs==3&&quits==savedQuits,"撤销后重开菜单可正常退出");
  flow.Review=delegate(ReleaseUpdate shown,bool restore){if(restore)offers++;return DialogResult.OK;};
  flow.Previous=source=>Task.FromResult(Parse(StableJson("3.0.0")));
  flow.Check(false,true).GetAwaiter().GetResult();
  AssertUpdate(installs==3&&offers==1,"当前版本不能作为上一稳定版");
 }
 static void CacheSafetyTests(ReleaseUpdate release){
  string cache=CacheDirectory(release),entry=Directory.GetFiles(cache,"*.part")[0];
  string unknown=Path.Combine(cache,"keep.txt");File.WriteAllText(unknown,"untouched");
  File.SetLastWriteTimeUtc(entry,DateTime.UtcNow.AddDays(-31));
  using(AcquireCache(cache)){
   bool blocked=false;
   try{StageCached(release);}catch(IOException){blocked=true;}catch(UnauthorizedAccessException){blocked=true;}
   AssertUpdate(blocked,"并发下载不得争用同一前缀");
   CleanCompletedWorkers();
   AssertUpdate(File.Exists(entry),"清理不能删除活动缓存");
  }
  CleanCompletedWorkers();
  AssertUpdate(!File.Exists(entry)&&File.ReadAllText(unknown)=="untouched","仅应清理过期安装包，不删除未知文件");
  var redirected=Parse(StableJson("7.7.7"));
  string target=Store.FilePath("cache-target"),link=CacheDirectory(redirected);
  Directory.CreateDirectory(target);
  string foreign=Path.Combine(target,Guid.NewGuid().ToString("N")+".part");
  File.WriteAllText(foreign,"abcdef");File.SetLastWriteTimeUtc(foreign,DateTime.UtcNow.AddDays(-31));
  var info=new ProcessStartInfo("cmd.exe",@"/d /c mklink /J updates\"+Path.GetFileName(link)+" cache-target"){
   WorkingDirectory=Store.DataDir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
  using(var process=Process.Start(info)){process.WaitForExit();AssertUpdate(process.ExitCode==0,"无法创建缓存目录联接夹具");}
  try{
   bool rejected=false;
   try{StageCached(redirected);}catch(InvalidOperationException){rejected=true;}
   CleanCompletedWorkers();
   AssertUpdate(rejected&&Directory.GetFiles(target).Length==1&&File.ReadAllText(foreign)=="abcdef","不得跟随缓存目录联接");
  }finally{Directory.Delete(link);}
 }
 static void DialogTests(ReleaseUpdate release){
  var context=SynchronizationContext.Current;
  try{
   foreach(bool restore in new[]{false,true}){
    using(var view=new UpdateDialog(new Version(2,0,0),release,restore)){
     view.PerformLayout();
     var layout=(TableLayoutPanel)view.Controls[0];
     var text=(TextBox)layout.GetControlFromPosition(0,3);
     AssertUpdate(text.ReadOnly&&text.Text.Contains("<script>")&&text.Text.Contains("第二行"),"发布说明须作为只读纯文本显示");
     var actions=(FlowLayoutPanel)layout.GetControlFromPosition(0,5);
     var choices=new List<DialogResult>();
     foreach(Button button in actions.Controls)choices.Add(button.DialogResult);
     AssertUpdate(choices.Contains(DialogResult.OK)&&choices.Contains(DialogResult.Yes)&&choices.Contains(DialogResult.No)&&
      choices.Contains(DialogResult.Cancel)&&choices.Contains(DialogResult.Ignore)!=restore&&view.CancelButton.DialogResult==DialogResult.Cancel,
      "更新或恢复缺少安装选项，或取消时误跳过版本");
    }
   }
  }finally{SynchronizationContext.SetSynchronizationContext(context);}
 }
 public static void Tests(){
  RecoveryTests();
  InstallSafetyTests();RedirectSafetyTests();TransferTests();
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
 static HttpReply Fixture(int status,string data,long length,string range){
  return new HttpReply{Status=status,Body=new MemoryStream(Encoding.ASCII.GetBytes(data)),Length=length,Range=range};
 }
 static void TransferTests(){
  string name="FzuAttendanceAssistant-Setup-9.8.7.exe",url=Repository+"releases/download/v9.8.7/"+name;
  string hash="bef57ec7f53a6d40beb640a780a639c83bc29ac8a9816f1fc6c5c6dcd93c4721";
  string json="{\"draft\":false,\"prerelease\":false,\"tag_name\":\"v9.8.7\",\"assets\":[{\"id\":723,\"size\":6,\"name\":\""+name+"\",\"state\":\"uploaded\",\"browser_download_url\":\""+url+"\",\"digest\":\"sha256:"+hash+"\"}]}";
  var delays=new List<int>();var reports=new List<string>();int calls=0;
  var transfer=new Transfer(System.Threading.CancellationToken.None,reports.Add){Delay=delays.Add};
  transfer.Send=delegate{if(++calls==1)throw new WebException("fixture",WebExceptionStatus.Timeout);if(calls==2)return Fixture(503,"",0,null);return Fixture(200,json,json.Length,null);};
  var release=Latest(DefaultSource,transfer.ReadResponse);
  if(calls!=3||delays.Count!=2||delays[0]<=0||delays[1]<=delays[0])throw new Exception("元数据请求未限次退避");
  foreach(bool ignoreRange in new[]{false,true}){
   calls=0;reports.Clear();
   transfer.Send=delegate(string request,long offset,System.Threading.CancellationToken token){
    if(++calls==1){if(request!=url||offset!=0)throw new Exception("初次请求地址错误");return Fixture(200,"abc",6,null);}
    if(offset!=3)throw new Exception("未从已下载处续传");
    if(calls==2){if(request!="https://api.github.com/repos/"+DefaultSource+"/releases/assets/723")throw new Exception("未使用同源官方备用附件");return new HttpReply{Status=302,Location="https://release-assets.githubusercontent.com/test?signature=secret"};}
    return ignoreRange?Fixture(200,"abcdef",6,null):Fixture(206,"def",3,"bytes 3-5/6");
   };
   string file=transfer.Download(release);
   try{if(calls!=3||!Verify(file,hash)||!reports.Exists(s=>s.Contains("100%"))||reports.Exists(s=>s.Contains("secret")))throw new Exception("续传或忽略 Range 重下失败");}
   finally{ReleaseDownload(file);}
  }
  foreach(string range in new[]{null,"bytes 2-4/6","bytes 3-6/7","bytes 3-5/7","bytes 3-5/*","bytes 3-5/67108865"}){
   calls=0;transfer.Send=delegate{return ++calls==1?Fixture(200,"abc",6,null):Fixture(206,"def",3,range);};
   bool denied=false;try{transfer.Download(release);}catch(InvalidOperationException){denied=true;}
   if(!denied||calls!=2)throw new Exception("错误的续传范围未拒绝");
  }
  calls=0;transfer.Send=delegate{calls++;return Fixture(503,"",0,null);};
  bool failed=false;try{transfer.Download(release);}catch(WebException){failed=true;}
  if(!failed||calls!=4)throw new Exception("安装包请求次数未限制");
  calls=0;
  transfer.Send=delegate(string request,long offset,CancellationToken token){
   if(++calls==1)return Fixture(200,"abc",6,null);
   if(calls==2&&offset==3)return Fixture(416,"",0,null);
   if(calls==3&&offset==0&&request==url)return Fixture(200,"abcdef",6,null);
   throw new Exception("Range 被拒绝时未从零重下");
  };
  ReleaseDownload(transfer.Download(release));
  calls=0;transfer.Send=delegate{calls++;return new HttpReply{Status=302,Location="https://example.org/other"};};
  bool refused=false;try{transfer.Download(release);}catch(InvalidOperationException){refused=true;}
  if(!refused||calls!=1)throw new Exception("不安全重定向仍通过备用渠道重试");
  calls=0;transfer.Send=delegate{calls++;return Fixture(200,"abcdef",InstallerLimit+1,null);};
  refused=false;try{transfer.Download(release);}catch(InvalidOperationException){refused=true;}
  if(!refused||calls!=1)throw new Exception("安装包声明长度异常仍被接受或重试");
  using(var stop=new System.Threading.CancellationTokenSource()){
   calls=0;transfer=new Transfer(stop.Token,reports.Add){Delay=delegate{stop.Cancel();},Send=delegate{calls++;return Fixture(200,"abc",6,null);}};
   bool cancelled=false;try{transfer.Download(release);}catch(OperationCanceledException){cancelled=true;}
   if(!cancelled||calls!=1)throw new Exception("取消后仍然重试");
  }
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
   denied=false;try{StartInstall(bPath,secondHash,delegate{throw new IOException("offline broker failure");},System.Windows.Forms.Application.ExecutablePath);}catch(IOException){denied=true;}
   if(!denied||File.Exists(Path.Combine(Path.GetDirectoryName(bPath),"UpdateRunner.exe")))throw new Exception("交接失败后遗留了新复制的 Runner");
   string args=null;StartInstall(bPath,secondHash,delegate(string exe,string arguments,string directory){args=arguments;if(Path.GetDirectoryName(exe)!=Path.GetDirectoryName(bPath)||!File.Exists(exe))throw new Exception("Runner 未绑定独占下载目录");},System.Windows.Forms.Application.ExecutablePath);
   if(args==null||!args.EndsWith(" "+Process.GetCurrentProcess().Id+" "+secondHash,StringComparison.Ordinal))throw new Exception("未按 Worker 协议传入源进程和原始可信哈希");
   ValidateRunnerPath(bPath,Path.Combine(Path.GetDirectoryName(bPath),"UpdateRunner.exe"));denied=false;try{ValidateRunnerPath(bPath,Path.Combine(Path.GetDirectoryName(aPath),"UpdateRunner.exe"));}catch(InvalidOperationException){denied=true;}if(!denied)throw new Exception("Worker 未限制在对应安装包目录");
  }finally{foreach(string path in new[]{aPath,bPath,latePath,collisionPath})if(path!=null){string dir=Path.GetDirectoryName(path);foreach(string child in Directory.GetFiles(dir))File.Delete(child);Directory.Delete(dir);}}
 }
 static void RedirectSafetyTests(){
  string asset=Repository+"releases/download/v9.8.7/FzuAttendanceAssistant-Setup-9.8.7.exe",cdn="https://release-assets.githubusercontent.com/fixture/asset?signature=offline";
  int requests=0,closed=0;
  using(var response=Response(asset,TransferKind.Asset,delegate(string url){requests++;if(requests==1)return new HttpReply{Status=302,Location=cdn,Close=delegate{closed++;}};if(url!=cdn)throw new Exception("未请求允许的发布 CDN");return new HttpReply{Status=200,Body=new MemoryStream(),Close=delegate{closed++;}};})){}
  if(requests!=2||closed!=2)throw new Exception("发布 CDN 跳转或响应释放错误");
  var delays=new List<int>();requests=0;
  var redirected=new Transfer(System.Threading.CancellationToken.None,delegate{}){Delay=delays.Add,
   Send=delegate{if(++requests==1)return new HttpReply{Status=302,Location=cdn,Headers=new WebHeaderCollection{{"Retry-After","3"}}};return Fixture(200,"x",1,null);}};
  redirected.ReadResponse(asset,16,false);
  AssertUpdate(requests==2&&delays.Count==1&&delays[0]==3000,"CDN 跳转遵守服务端的等待时间");
  using(var stop=new System.Threading.CancellationTokenSource()){
   requests=0;
   var halted=new Transfer(stop.Token,delegate{}){Delay=delegate{stop.Cancel();},Send=delegate{
    requests++;return new HttpReply{Status=302,Location=cdn,Headers=new WebHeaderCollection{{"Retry-After","2"}}};}};
   bool aborted=false;
   try{halted.ReadResponse(asset,16,false);}catch(OperationCanceledException){aborted=true;}
   AssertUpdate(aborted&&requests==1,"跳转等待时取消不发出下一次请求");
  }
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
