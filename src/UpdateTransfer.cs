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
static partial class UpdateClient {
 sealed class HttpFailure : WebException {
  internal readonly int Code;
  internal readonly bool Throttled,PrimaryQuota,Cached;
  internal HttpFailure(HttpFailure original,double seconds):base(original.Message,WebExceptionStatus.ProtocolError){
   Code=original.Code;Throttled=original.Throttled;PrimaryQuota=original.PrimaryQuota;WaitSeconds=seconds;Cached=true;
  }
  internal readonly double WaitSeconds;
  internal HttpFailure(int code,WebHeaderCollection headers=null):base("更新服务返回 HTTP "+code,WebExceptionStatus.ProtocolError){
   Code=code;
   string retry=headers==null?null:headers["Retry-After"];
   bool exhausted=headers!=null&&headers["X-RateLimit-Remaining"]=="0";
   Throttled=code==429||code==403||retry!=null;
   if(!Throttled)return;
   // Missing or malformed rate-limit headers require a manual retry later.
   WaitSeconds=60;
   long seconds;DateTimeOffset date;
   if(retry!=null){
    if(Int64.TryParse(retry,NumberStyles.None,CultureInfo.InvariantCulture,out seconds))WaitSeconds=seconds;
    else if(DateTimeOffset.TryParseExact(retry,"R",CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out date))
     WaitSeconds=Math.Max(0,(date-DateTimeOffset.UtcNow).TotalSeconds);
    else WaitSeconds=60;
   }
   if(exhausted){
    if(!Int64.TryParse(headers["X-RateLimit-Reset"],NumberStyles.None,CultureInfo.InvariantCulture,out seconds)){
     if(retry==null)WaitSeconds=60;
     return;
    }
    double reset=seconds-(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;
    WaitSeconds=Math.Max(retry==null?0:WaitSeconds,reset);
    PrimaryQuota=code==403&&retry==null&&reset>0&&headers["X-RateLimit-Resource"]=="core";
   }
  }
 }
 // Keep the REST backoff independent of the decision to use the release
 // page. Reopening the update dialog must not reset a server's cooldown.
 sealed class ApiWindow {
  readonly Func<double> seconds;
  readonly object gate=new object();
  HttpFailure reason;
  double until;
  internal ApiWindow(Func<double> clock){seconds=clock;}
  internal bool Paused {get{lock(gate)return seconds()<until;}}
  internal HttpReply Execute(Func<HttpReply> send){
   lock(gate){
    double remaining=until-seconds();
    if(reason!=null&&remaining>0)throw new HttpFailure(reason,remaining);
   }
   try{return send();}
   catch(HttpFailure error){
    if(error.Throttled&&!error.Cached)lock(gate){
     double deadline=seconds()+error.WaitSeconds;
     if(deadline>until){until=deadline;reason=error;}
    }
    throw;
   }
  }
 }
 static readonly Stopwatch apiClock=Stopwatch.StartNew();
 static readonly ApiWindow apiWindow=new ApiWindow(()=>apiClock.Elapsed.TotalSeconds);
 static HttpReply RequestOnce(string url,long offset,CancellationToken token){
  if(url.StartsWith("https://api.github.com/",StringComparison.Ordinal))
   return apiWindow.Execute(()=>RequestNetwork(url,offset,token));
  return RequestNetwork(url,offset,token);
 }
 static HttpReply RequestNetwork(string url,long offset,CancellationToken token){
  // This .NET Framework executable can start with the legacy SSL3/TLS1
  // defaults. Do not include those protocols in the updater handshake.
  ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
  var request=(HttpWebRequest)WebRequest.Create(url);
  request.AllowAutoRedirect=false;request.KeepAlive=false;request.UserAgent="FzuAttendanceAssistant";request.Timeout=15000;request.ReadWriteTimeout=25000;
  if(offset>0)request.AddRange(checked((int)offset));
  if(url.StartsWith("https://api.github.com/",StringComparison.Ordinal)&&url.Contains("/releases/assets/"))request.Accept="application/octet-stream";
  var registration=token.Register(request.Abort);
  try{
   HttpWebResponse response;
   try{response=(HttpWebResponse)request.GetResponse();}
   catch(WebException error){
    var reply=error.Response as HttpWebResponse;
    try{
     token.ThrowIfCancellationRequested();
     Store.Log("更新连接失败："+request.RequestUri.Host+"；"+error.Status+"；HTTP="+(reply==null?"无":((int)reply.StatusCode).ToString()));
     if(reply!=null)throw new HttpFailure((int)reply.StatusCode,reply.Headers);
     throw;
    }finally{if(error.Response!=null)error.Response.Close();}
   }
   try{
    return new HttpReply{Status=(int)response.StatusCode,Headers=response.Headers,Location=response.Headers[HttpResponseHeader.Location],
     Range=response.Headers[HttpResponseHeader.ContentRange],Length=response.ContentLength,Body=response.GetResponseStream(),
     Close=delegate{try{response.Close();}finally{registration.Dispose();}}};
   }catch{response.Close();throw;}
  }catch{registration.Dispose();throw;}
 }
 static bool SecureTransferUri(string value,out Uri uri){
  uri=null;return value!=null&&Regex.IsMatch(value,@"\Ahttps://[A-Za-z0-9.-]+/",RegexOptions.IgnoreCase)&&
   value.IndexOf('\\')<0&&value.IndexOf('\r')<0&&value.IndexOf('\n')<0&&Uri.TryCreate(value,UriKind.Absolute,out uri)&&uri.Scheme==Uri.UriSchemeHttps&&uri.UserInfo==""&&uri.Fragment=="";
 }
 static bool AllowedInitialUri(string url,TransferKind kind){
  Uri uri;if(!SecureTransferUri(url,out uri))return false;
  if(uri.Query!=""){
   if(kind!=TransferKind.Metadata||uri.Host!="api.github.com")return false;
   var list=Regex.Match(url,@"\Ahttps://api\.github\.com/repos/([^/]+/[^/]+)/releases\?per_page=[0-9]+&page=([1-9][0-9]?)\z");
   if(!list.Success)return false;
   int page=Int32.Parse(list.Groups[2].Value,CultureInfo.InvariantCulture);
   try{return page<=MaxReleasePages&&url==ReleaseListUrl(NormalizeSource(list.Groups[1].Value),page);}
   catch(InvalidOperationException){return false;}
  }
  string path=uri.AbsolutePath,source;
  if(String.Equals(uri.Host,"api.github.com",StringComparison.OrdinalIgnoreCase)){
   if(kind==TransferKind.Page||!Regex.IsMatch(path,kind==TransferKind.Metadata?@"\A/repos/[^/]+/[^/]+/releases(?:/latest)?\z":@"\A/repos/[^/]+/[^/]+/releases/assets/[1-9][0-9]*\z"))return false;
   string[] parts=path.Split('/');source=parts[2]+"/"+parts[3];
  }
  else if(kind==TransferKind.Metadata)return false;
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
 static HttpReply Response(string url,TransferKind kind,Func<string,HttpReply> send,bool resume=false,Action<int> pause=null){
  if(!AllowedInitialUri(url,kind))throw new InvalidOperationException("更新请求来源无效。");string current=url;
  for(int redirects=0;;redirects++){
   HttpReply reply=send(current);if(reply.Status==200||(resume&&reply.Status==206)){reply.Url=current;return reply;}
   try{
    if(reply.Status==206)throw new InvalidOperationException("更新服务返回了未请求的分段数据。");
    if(reply.Status!=301&&reply.Status!=302&&reply.Status!=303&&reply.Status!=307&&reply.Status!=308)throw new HttpFailure(reply.Status,reply.Headers);
    Uri next;if(redirects>=3||String.IsNullOrEmpty(reply.Location)||Regex.IsMatch(reply.Location,@"[\x00-\x20\x7f]")||!Uri.TryCreate(new Uri(current),reply.Location,out next)||!AllowedRedirect(url,next.AbsoluteUri,kind))throw new InvalidOperationException("更新服务的重定向来源无效，已停止更新。");
    // Validate the original authority too: Uri otherwise erases explicit :443.
    Uri raw;if(Uri.TryCreate(reply.Location,UriKind.Absolute,out raw)){if(!SecureTransferUri(reply.Location,out raw))throw new InvalidOperationException("更新服务的重定向来源无效，已停止更新。");}
    else if(reply.Location.StartsWith("//",StringComparison.Ordinal)||reply.Location.IndexOf('\\')>=0||reply.Location.IndexOf(':')>=0)throw new InvalidOperationException("更新服务的重定向来源无效，已停止更新。");
    if(reply.Headers!=null&&reply.Headers["Retry-After"]!=null){
     var requestDelay=new HttpFailure(reply.Status,reply.Headers);
     if(requestDelay.WaitSeconds>10||pause==null)throw requestDelay;
     pause((int)Math.Ceiling(Math.Max(0,requestDelay.WaitSeconds)*1000));
    }
    current=next.AbsoluteUri;
   }finally{reply.Dispose();}
  }
 }
 sealed class Transfer {
  readonly CancellationToken token;
  readonly Action<string> report;
  internal Func<string,long,CancellationToken,HttpReply> Send=RequestOnce;
  internal Action<int> Delay;
  internal Transfer(CancellationToken cancellation,Action<string> progress){
   token=cancellation;report=progress??delegate{};
   Delay=delegate(int ms){if(token.CanBeCanceled)token.WaitHandle.WaitOne(ms);else Thread.Sleep(ms);};
  }
  static bool Transient(WebException error){
   var http=error as HttpFailure;
   if(http!=null)return http.Throttled||http.Code==408||(http.Code>=500&&http.Code<=599);
   switch(error.Status){
    case WebExceptionStatus.Timeout:case WebExceptionStatus.ConnectFailure:case WebExceptionStatus.NameResolutionFailure:
    case WebExceptionStatus.ProxyNameResolutionFailure:case WebExceptionStatus.ConnectionClosed:case WebExceptionStatus.KeepAliveFailure:
    case WebExceptionStatus.ReceiveFailure:case WebExceptionStatus.SendFailure:case WebExceptionStatus.PipelineFailure:return true;
    default:return false;
   }
  }
  T Retry<T>(int attempts,Func<int,T> run,Func<HttpFailure,bool> recover){
   for(int i=0;;i++){
    token.ThrowIfCancellationRequested();
    try{return run(i);}
    catch(WebException error){
     token.ThrowIfCancellationRequested();
     var http=error as HttpFailure;
     int limit=attempts;
     if(attempts>3&&(http!=null&&http.Throttled||error.Status==WebExceptionStatus.Timeout))limit=3;
     if((http!=null&&(http.PrimaryQuota||http.Cached))||i+1>=limit||(!Transient(error)&&(http==null||recover==null||!recover(http))))throw;
     int wait=600<<i;
     if(http!=null&&http.Throttled){
      if(http.WaitSeconds>10)throw;
      wait=Math.Max(wait,(int)Math.Ceiling(http.WaitSeconds*1000));
      report("服务限流，"+Math.Ceiling(wait/1000.0)+" 秒后重试（"+(i+2)+"/"+limit+"）");
     }else report("连接中断，即将重试（"+(i+2)+"/"+limit+"）");
     Delay(wait);
    }
   }
  }
  HttpReply Open(string url,TransferKind kind,long offset){
   bool reconnected=false;
   return Response(url,kind,delegate(string hop){
    token.ThrowIfCancellationRequested();
    try{return Send(hop,offset,token);}
    catch(WebException error){
     // One short reconnect on a previously validated attachment redirect.
     // HTTP errors, throttling and certificate errors are never retried here.
     if(reconnected||kind!=TransferKind.Asset||hop==url||error is HttpFailure||!Transient(error)||
        error.Status==WebExceptionStatus.Timeout)throw;
     reconnected=true;token.ThrowIfCancellationRequested();
     report("附件连接中断，正在重新连接…");Delay(750);token.ThrowIfCancellationRequested();
     return Send(hop,offset,token);
    }
   },offset>0,delegate(int ms){
    if(ms>0){report("服务器要求稍候，"+Math.Ceiling(ms/1000.0)+" 秒后继续");Delay(ms);}
    token.ThrowIfCancellationRequested();
   });
  }
  internal UpdateResponse ReadResponse(string url,int limit,bool redirectOnly){
   var kind=redirectOnly?TransferKind.Page:(url.StartsWith("https://api.github.com/",StringComparison.Ordinal)?TransferKind.Metadata:TransferKind.Asset);
   // Allow two further short failures on the public release site. Avoid
   // spending extra REST calls or extending repeated server timeouts.
   return Retry<UpdateResponse>(kind==TransferKind.Metadata?3:5,delegate{
    using(var response=Open(url,kind,0)){
     if(redirectOnly)return new UpdateResponse{Url=response.Url,Text=""};
     using(var memory=new MemoryStream()){
      Copy(response,memory,limit,response.Length,false);
      string links=response.Headers==null?null:response.Headers["Link"];
      return new UpdateResponse{Url=response.Url,Text=Encoding.UTF8.GetString(memory.ToArray()),
       HasNext=Regex.IsMatch(links??"",@"\brel\s*=\s*""?next\b",RegexOptions.IgnoreCase)};
     }
    }
   },null);
  }
  internal string Download(ReleaseUpdate release){
   return UpdateClient.Download(release,delegate(string url,Stream output){DownloadBody(release,url,output);});
  }
  internal string Cached(ReleaseUpdate release){
   return WithCache(release,token,report,DownloadBody);
  }
  void DownloadBody(ReleaseUpdate release,string url,Stream output){
    long total=release.Size>0?release.Size:-1;
    string alternate=release.AssetId>0?"https://api.github.com/repos/"+NormalizeSource(release.Source)+"/releases/assets/"+release.AssetId.ToString(CultureInfo.InvariantCulture):null;
    Retry<bool>(4,delegate(int attempt){
     long offset=output.Position;
     bool useApi=alternate!=null&&attempt%2==1&&!apiWindow.Paused;
     report((offset>0?"继续下载":"开始下载")+(useApi?"（GitHub API）":"（GitHub）"));
     using(var response=Open(useApi?alternate:url,TransferKind.Asset,offset)){
      if(response.Status==206){
       var match=Regex.Match(response.Range??"",@"\Abytes ([0-9]+)-([0-9]+)/([0-9]+)\z",RegexOptions.IgnoreCase);
       long start,end,size;
       if(!match.Success||!Int64.TryParse(match.Groups[1].Value,out start)||!Int64.TryParse(match.Groups[2].Value,out end)||
          !Int64.TryParse(match.Groups[3].Value,out size)||start!=offset||end<start||end!=size-1||size>InstallerLimit||
          (total>=0&&total!=size)||(response.Length>=0&&response.Length!=size-start))
        throw new InvalidOperationException("更新服务返回的续传范围与安装包不符。");
       total=size;
      }else{
       if(response.Range!=null||(response.Length>=0&&total>=0&&response.Length!=total))throw new InvalidOperationException("安装包长度与发布信息不符。");
       if(response.Length>=0)total=response.Length;
       // A server ignoring Range has returned the whole object. Never append it.
       if(offset>0){output.SetLength(0);output.Position=0;}
      }
      Copy(response,output,InstallerLimit,total,true);
      return true;
     }
    },delegate(HttpFailure failure){
     if(failure.Code==416&&output.Position>0){output.SetLength(0);output.Position=0;return true;}
     return alternate!=null&&(failure.Code==403||failure.Code==404);
    });
    token.ThrowIfCancellationRequested();report("正在校验安装包…");
  }
  void Copy(HttpReply response,Stream output,long limit,long expected,bool showProgress){
   if(expected>limit)throw new InvalidOperationException("更新文件超出允许大小。");
   var buffer=new byte[65536];long start=output.Position,next=0;
   var timer=Stopwatch.StartNew();
   while(true){
    token.ThrowIfCancellationRequested();int read;
    try{read=response.Body.Read(buffer,0,buffer.Length);}
    catch(IOException error){throw new WebException("读取更新中断。",error,WebExceptionStatus.ReceiveFailure,null);}
    if(read==0)break;
    long position=output.Position+read;
    if(position>limit||(expected>=0&&position>expected))throw new InvalidOperationException("更新文件超出允许大小。");
    output.Write(buffer,0,read);
    if(showProgress&&(position>=next||position==expected)){
     report(ProgressText(position,expected,position-start,timer.Elapsed.TotalSeconds));
     next=position+256*1024;
    }
   }
   if(expected>=0&&output.Position!=expected)throw new WebException("更新文件传输中断。",WebExceptionStatus.ConnectionClosed);
  }
 }
 static string ProgressText(long position,long expected,long received,double seconds){
  double speed=received/Math.Max(0.001,seconds);
  string rate=speed>=1048576?(speed/1048576).ToString("0.0")+" MB/s":(speed/1024).ToString("0.0")+" KB/s";
  string eta="剩余时间未知";
  if(expected>0&&speed>0){
   double left=Math.Ceiling((expected-position)/speed);
   eta="剩余约 "+(left>=60?Math.Ceiling(left/60)+" 分钟":left+" 秒");
  }
  return "已下载 "+(expected>0?(100*position/expected)+"% · ":"")+(position/1048576.0).ToString("0.0")+" MB · "+rate+" · "+eta;
 }
 internal static string FailureMessage(Exception error){
  if(error is NoPreviousRelease)return "该仓库没有更早的稳定版。";
  if(error is IncompleteReleaseList)return "发布列表未查完，无法确定上一稳定版。"+(error.InnerException==null?"":FailureMessage(error.InnerException));
  var http=error as HttpFailure;
  if(http!=null){
   if(http.Code==429||http.Code==403)return "GitHub 限流或拒绝访问，请稍后重试。";
   if(http.Code==404)return "未找到仓库、正式版本或安装包，请核对来源。";
   if(http.Code==408||http.Code==504)return "更新服务响应超时，请稍后重试。";
   return "更新服务返回 HTTP "+http.Code+"，请稍后重试。";
  }
  var web=error as WebException;
  if(web!=null)switch(web.Status){
   case WebExceptionStatus.NameResolutionFailure:case WebExceptionStatus.ProxyNameResolutionFailure:return "域名解析失败，请检查网络和代理。";
   case WebExceptionStatus.Timeout:return "连接超时，请检查网络后重试。";
   case WebExceptionStatus.TrustFailure:case WebExceptionStatus.SecureChannelFailure:return "安全连接失败，请检查系统时间和证书。";
   case WebExceptionStatus.ConnectionClosed:case WebExceptionStatus.ReceiveFailure:return "下载中断，可重新检查并继续下载。";
   default:return "无法连接 GitHub，请检查网络和代理。";
  }
  if(error is IOException||error is UnauthorizedAccessException)return "无法读写更新文件，请检查磁盘空间、权限和文件占用。";
  return "请核对发布来源、版本和安装包校验信息。";
 }
}
}
