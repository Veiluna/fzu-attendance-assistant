using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FzuAttendance {
public sealed class CloudBinding {
 public DeliverySettings Delivery;
 public Dictionary<string,string[]> Scope;
 public bool? ShareReports;
 public bool ReportsPending,ReportConsentRequired;
 public bool PendingRange;
 public string[] ScopeEnabled;
 public bool ReportInFlight;
 public long ReportSerial;
 public string Url="",Device="",ProtectedToken="",Digest="";
 public long Revision;
 public long PendingRevision,ConflictRevision;
 public bool Rebind;
 // null keeps the legacy protocol until the user explicitly opts in on this binding.
 public bool? ShareLabels;
 public string LabelDigest="";
 public string ProtectedAgent="",ProtectedEnrollment="";
 internal bool Enrolling{get{return !String.IsNullOrEmpty(ProtectedEnrollment);}}
 internal string Seal(string role,string text){
  byte[] purpose=Encoding.UTF8.GetBytes("FzuCloud/v2/"+role+"/"+Url+"/"+Device);
  return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text),purpose,DataProtectionScope.CurrentUser));
 }
 internal string Open(string role,string value){
  byte[] purpose=Encoding.UTF8.GetBytes("FzuCloud/v2/"+role+"/"+Url+"/"+Device);
  return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value),purpose,DataProtectionScope.CurrentUser));
 }
 internal static string Endpoint(string address){
  Uri uri;
  if(!Uri.TryCreate(address,UriKind.Absolute,out uri)||uri.Port<=0||
     !Regex.IsMatch(address,@"\Ahttps://[a-zA-Z0-9][a-zA-Z0-9.-]*(?::[0-9]{1,5})?/?\z"))throw new InvalidDataException();
  return uri.GetLeftPart(UriPartial.Authority);
 }
 internal static void Validate(string id,string key){
  if(!Regex.IsMatch(id,@"\A[a-z0-9-]{1,48}\z")||!Regex.IsMatch(key,@"\A[a-f0-9]{64}\z"))throw new InvalidDataException();
 }
 byte[] Context(){return Encoding.UTF8.GetBytes("FzuCloud/v1/"+Url+"/"+Device);}
 internal void SetToken(string value){
  Validate(Device,value);
  if(!String.IsNullOrEmpty(ProtectedToken)){
   bool same=false;
   try{same=Token()==value;}catch{}
   if(!same){Delivery=null;ShareReports=null;ReportsPending=false;ReportConsentRequired=false;ReportInFlight=false;ReportSerial=0;}
  }
  ProtectedAgent="";
  ProtectedToken=Convert.ToBase64String(ProtectedData.Protect(Encoding.ASCII.GetBytes(value),Context(),DataProtectionScope.CurrentUser));
 }
 internal string Token(){
  if(Endpoint(Url)!=Url)throw new InvalidDataException();
  string key=Encoding.ASCII.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedToken),Context(),DataProtectionScope.CurrentUser));
  Validate(Device,key);return key;
 }
 internal CloudBinding Copy(){return (CloudBinding)MemberwiseClone();}
}
internal sealed class CloudResponse {
 internal readonly int Code;
 internal readonly string Body;
 internal CloudResponse(int code,string body){Code=code;Body=body;}
 internal static Task<CloudResponse> Post(CloudBinding cloud,string body){
  return Task.Run(()=>Request(cloud.Url,cloud.Device,"sync",cloud.Token(),body));
 }
 internal static Task<CloudResponse> DeviceRequest(string url,string device,string action,string token,string body){
  return Task.Run(()=>Request(url,device,action,token,body));
 }
 static CloudResponse Request(string url,string device,string action,string token,string body){
   CloudBinding.Validate(device,token);
   if(CloudBinding.Endpoint(url)!=url)throw new InvalidDataException();
   ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
   var request=(HttpWebRequest)WebRequest.Create(url+"/v1/devices/"+device+"/"+action);
   request.Method="POST";request.AllowAutoRedirect=false;request.ContentType="application/json";
   request.Timeout=8000;request.ReadWriteTimeout=8000;request.UserAgent="FzuAttendanceAssistant/2.0";
   request.Headers["Authorization"]="Bearer "+token;
   if(action=="delivery")request.Headers["X-Fzu-Delivery"]="2";
   if(action=="sync"){request.Headers["X-Fzu-Plan-Time"]="1";request.Headers["X-Fzu-Features"]="2";}
   byte[] bytes=Encoding.UTF8.GetBytes(body);
   if(bytes.Length>131072)throw new InvalidDataException();
   request.ContentLength=bytes.Length;
   HttpWebResponse response;
   try{
    using(var output=request.GetRequestStream())output.Write(bytes,0,bytes.Length);
    response=(HttpWebResponse)request.GetResponse();
   }
   catch(WebException error){response=error.Response as HttpWebResponse;if(response==null)throw;}
   using(response)using(var input=response.GetResponseStream())using(var data=new MemoryStream()){
    byte[] buffer=new byte[4096];int count;
    while((count=input.Read(buffer,0,buffer.Length))>0){
     if(data.Length+count>131072)throw new InvalidDataException();
     data.Write(buffer,0,count);
    }
    return new CloudResponse((int)response.StatusCode,new UTF8Encoding(false,true).GetString(data.ToArray()));
   }
 }
}
internal sealed partial class CloudSync {
 readonly Config config;
 readonly Func<bool> blocked;
 readonly Action changed;
 readonly Action<string,bool> status;
 internal Func<CloudBinding,string,Task<CloudResponse>> Send=CloudResponse.Post;
 DateTime next,verified;
 bool running,confirmed,managing;
 internal bool BeginManagement(){
  if(running||managing||blocked())return false;
  managing=true;return true;
 }
 internal void EndManagement(){
  managing=false;confirmed=false;next=DateTime.MinValue;conflict=0;failures=0;DeliveryStamp=null;lastError="";
 }
 long conflict;
 int failures;
 string confirmedDigest;
 static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
 internal CloudSync(Config config,Func<bool> blocked,Action changed,Action<string,bool> status){
  this.config=config;this.blocked=blocked;this.changed=changed;this.status=status;
 }
 // A fresh poll is mandatory after launch, a long sleep or crossing a due minute.
 internal bool Ready{
  get{
   if(managing)return false;
   if(config.Cloud==null)return true;
   if(config.Cloud.Enrolling)return false;
   var now=Store.Now();
   return confirmed&&!running&&now>=verified&&now<next&&now.Ticks/TimeSpan.TicksPerMinute==verified.Ticks/TimeSpan.TicksPerMinute
    &&confirmedDigest==Digest(config);
  }
 }
 internal bool Configure(bool enabled,string url,string id,string token){
  try{
   if(managing||(config.Cloud!=null&&config.Cloud.Enrolling)){
    status("请先在设备与密钥中处理未完成的操作。",false);return false;
   }
   var bound=config.Cloud;
   if(bound!=null&&!String.IsNullOrEmpty(bound.ProtectedAgent)){
    if(enabled&&bound.Url==CloudBinding.Endpoint(url.Trim())&&bound.Device==id.Trim()&&
       (token.Length==0||bound.Token()==token))return true;
    status("请在「设备与密钥」中管理或解除当前绑定。",false);return false;
   }
   CloudBinding nextBinding=null;
   if(enabled){
    string address=CloudBinding.Endpoint(url.Trim());id=id.Trim();
    var old=config.Cloud;
    bool same=old!=null&&old.Url==address&&old.Device==id;
    if(same&&old.Rebind){status("请先解绑已重置的设备，再重新绑定。",false);return false;}
    nextBinding=same?old.Copy():new CloudBinding{Url=address,Device=id};
    if(!same||token.Length>0)nextBinding.SetToken(token);
    else nextBinding.Token();
   }
   Store.SaveCloud(config,nextBinding,null);
   next=DateTime.MinValue;confirmed=false;conflict=0;failures=0;DeliveryStamp=null;lastError="";
   return true;
  }catch{status("保存失败，请检查 HTTPS 地址、设备 ID、密钥和本地配置。",conflict>0);return false;}
 }
 internal bool SetLabelSharing(bool enabled){
  var old=config.Cloud;
  if(running||managing||blocked()||old==null||old.Enrolling||old.Rebind||String.IsNullOrEmpty(old.ProtectedToken)){
   status("请等待同步完成并确认设备已绑定，再更改备注同步。",conflict>0);return false;
  }
  var updated=old.Copy();updated.ShareLabels=enabled;
  try{Store.SaveCloud(config,updated,null);}
  catch{status("同步选项未保存，请检查本机配置。",conflict>0);return false;}
  next=DateTime.MinValue;confirmed=false;failures=0;
  status(conflict>0?"解决计划冲突后将更新云端备注。":enabled?"已开启，等待同步账号备注。":"已关闭，等待清除云端备注。",conflict>0);
  return true;
 }
 static Dictionary<string,string> Labels(Config c,bool share,out string notice){
  notice="";
  var labels=new Dictionary<string,string>();
  if(!share)return labels;
  var logins=c.Accounts.Select(a=>(a.ApiAccount??"").Trim()).Where(s=>s.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
  var strict=new UTF8Encoding(false,true);
  foreach(var a in c.Accounts){
   string value=(a.Label??"").Trim();
   while(value.Length>0&&(value[0]=='\uFEFF'||value[value.Length-1]=='\uFEFF'))value=value.Trim('\uFEFF').Trim();
   if(value.Length==0)continue;
   bool safe=value.Length<=80&&!Regex.IsMatch(value,@"[\x00-\x1f\x7f-\x9f\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069]|[0-9A-Fa-f]{64}")&&
    !logins.Any(login=>value.IndexOf(login,StringComparison.OrdinalIgnoreCase)>=0);
   try{if(safe)strict.GetByteCount(value);}catch(EncoderFallbackException){safe=false;}
   if(safe)labels.Add(a.Id,value);
   else notice=" · 已略过包含登录名、疑似密钥或格式无效的备注";
  }
  if(Encoding.UTF8.GetByteCount(Store.Json.Serialize(labels))>30*1024){
   labels.Clear();notice=" · 备注总量超限，仅同步计划并清空云端备注";
  }
  return labels;
 }
 static string Day(DateTime day){return day.ToString("yyyy-MM-dd",Inv);}
 static object Plan(Config c,string cutoff){
  return new{enabled=c.AutomationEnabled,accounts=c.Accounts.Select(a=>new{
   id=a.Id,enabled=a.Enabled,time=a.Time,
   plans=a.Plans.Where(p=>String.CompareOrdinal(p.Key,cutoff)>=0).OrderBy(p=>p.Key,StringComparer.Ordinal).ToDictionary(p=>p.Key,p=>p.Value)
  }).ToArray()};
 }
 internal static bool PendingPlan(Config c){
  return c.Cloud!=null&&c.Cloud.Revision>0&&(c.Cloud.PendingRevision>0||c.Cloud.Digest!=Digest(c));
 }
 static string Digest(Config c){
  using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(Store.Json.Serialize(Plan(c,"")))));
 }
 static Dictionary<string,object> Fields(object raw,params string[] keys){
  var map=raw as Dictionary<string,object>;
  if(map==null||map.Count!=keys.Length||keys.Any(k=>!map.ContainsKey(k)))throw new InvalidDataException();
  return map;
 }
 static long Version(object value){
  if(!(value is int||value is long)||Convert.ToInt64(value)<=0)throw new InvalidDataException();
  return Convert.ToInt64(value);
 }
 static Config ParsePlan(Config current,object raw,string cutoff){
  var plan=Fields(raw,"enabled","accounts");
  var rows=plan["accounts"] as object[];
  if(rows==null||rows.Length!=current.Accounts.Count)throw new InvalidDataException();
  var parsed=new Config{AutomationEnabled=(bool)plan["enabled"]};
  foreach(var row in rows){
   var data=Fields(row,"id","enabled","time","plans");
   var original=current.Accounts[parsed.Accounts.Count];
   var time=data["time"] as string;
   if((string)data["id"]!=original.Id||!Rules.ValidTime(time))throw new InvalidDataException();
   var account=new Account{Id=original.Id,Time=time,Enabled=(bool)data["enabled"]};
   foreach(var pair in (Dictionary<string,object>)data["plans"]){
    string value=pair.Value as string;DateTime date;
    if(!DateTime.TryParseExact(pair.Key,"yyyy-MM-dd",Inv,DateTimeStyles.None,out date)||
       (value!="skip"&&!Rules.ValidTime(value)))throw new InvalidDataException();
    if(String.CompareOrdinal(pair.Key,cutoff)>=0)account.Plans.Add(pair.Key,value);
   }
   parsed.Accounts.Add(account);
  }
  return parsed;
 }
 internal Task Tick(){
  if(config.Cloud==null||running||managing||conflict!=0||config.Cloud.Enrolling)return Task.FromResult(false);
  var now=Store.Now();
  if(now<next&&(!confirmed||Ready)&&now>=verified)return Task.FromResult(false);
  return Poll("normal");
 }
 void Wait(string message){
  confirmed=false;var now=Store.Now();verified=now;
  next=now.AddSeconds(Math.Min(120,5*(1<<Math.Min(failures++,5))));
  lastError=message;
  status(message+" 自动签到暂缓。"+(conflict==0&&!config.Cloud.Rebind?" 下次核对 "+next.ToString("HH:mm:ss",Inv):""),conflict>0);
 }
 void Conflict(CloudBinding binding,long rev,string message){
  var saved=binding.Copy();saved.ConflictRevision=rev;
  Store.SaveCloud(config,saved,null);conflict=rev;Wait(message);
 }
 void RequireRebind(CloudBinding previous){
  conflict=0;confirmed=false;
  var marked=previous.Copy();marked.Rebind=true;marked.ConflictRevision=0;
  Store.SaveCloud(config,marked,null);
  Wait("设备记录已重建或版本回退，请核实服务并重新绑定。");
 }
 internal async Task Poll(string choice){
  if(config.Cloud==null||running||managing)return;
  if(config.Cloud.Enrolling){status("请在设备与密钥中恢复未完成的操作。",false);return;}
  if(config.Cloud.Rebind){Wait("请核实云端并重新绑定设备，无法继续同步。");return;}
  conflict=config.Cloud.ConflictRevision;
  if(choice=="normal"&&conflict>0){Wait("计划冲突。要保留本机账号并合并云端安排，请点「使用云端计划」核对。");return;}
  if(choice!="normal"&&conflict==0)return;
  if(blocked()){confirmed=false;next=Store.Now().AddSeconds(3);verified=Store.Now();status("请先保存本地编辑或等待当前操作完成，自动签到暂缓。",conflict>0);return;}
  running=true;confirmed=false;
  var binding=config.Cloud;
  try{
   long proposed=choice=="normal"?Math.Max(binding.PendingRevision,binding.Revision):conflict;
   var merge=choice=="remote"?previewMerge:null;
   previewMerge=null;
   for(int attempt=0;attempt<(binding.ShareLabels.HasValue?3:2);attempt++){
    var sent=Store.Now();
    string before=Digest(config),today=Day(sent);
    if(merge!=null&&(binding!=merge.Binding||today!=merge.Day||before!=merge.Digest)){
     Wait("计划或日期已变化，请重新核对。");return;
    }
    bool dirty=merge!=null||choice=="local"||(choice=="normal"&&(binding.PendingRevision>0||(binding.Revision>0&&binding.Digest!=before)));
    // A lost reply must not turn a subsequent local undo into a clean pull.
    // For a merge the local plan isn't the outgoing plan. On interruption
    // leave ConflictRevision intact so restart requires a fresh preview.
    if(dirty&&merge==null&&(binding.PendingRevision!=proposed||binding.ConflictRevision!=0)){
     var pending=binding.Copy();pending.PendingRevision=proposed;pending.ConflictRevision=0;
     pending.PendingRange=choice=="local"?binding.Scope!=null:binding.PendingRange;
     Store.SaveCloud(config,pending,null);binding=pending;conflict=0;
    }else if(!Store.SaveAutomation(config,null,config.AutomationEnabled,null,false)){
     Wait("本地配置已被其他程序修改，请重新打开助手。");return;
    }
    string notice="",body,labelDigest=null;
    bool writingLabels=false;
    Dictionary<string,string[]> desired=merge==null?null:merge.Plan.Cloud.Scope;
    var outgoing=Plan(merge!=null?merge.Plan:dirty&&binding.PendingRange?LocalChoice(config,today,out desired):config,today);
    var request=new Dictionary<string,object>{{"revision",proposed},{"dirty",dirty},{"plan",outgoing}};
    if(desired!=null)request["scope"]=desired;
    // A label write can advance the exact revision the user is accepting,
    // especially after a lost merge reply. Send it on the following poll.
    bool deferLabels=choice=="remote"&&merge==null&&binding.ShareLabels.HasValue;
    if(binding.ShareLabels.HasValue&&!deferLabels){
     var labels=Labels(config,binding.ShareLabels.Value,out notice);
     using(var sha=SHA256.Create())labelDigest=Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(Store.Json.Serialize(labels))));
     writingLabels=binding.LabelDigest!=labelDigest;
     // Persist uncertainty before sending. An undo must fence off late writes even after restart.
     if(writingLabels&&binding.LabelDigest!="pending"){
      var pending=binding.Copy();pending.LabelDigest="pending";
      Store.SaveCloud(config,pending,null);binding=pending;
     }
     request["labels"]=labels;request["labelsDirty"]=writingLabels;
    }
    body=Store.Json.Serialize(request);
    var response=await Send(binding,body);
    if(config.Cloud!=binding)return;
    var received=Store.Now();
    var expiry=sent.AddSeconds(Rules.InWindow(sent)?10:60);
    if(received<sent||received>=expiry||sent.Ticks/TimeSpan.TicksPerMinute!=received.Ticks/TimeSpan.TicksPerMinute){
     next=DateTime.MinValue;verified=received;status("上一响应已过期，正在重新核对计划。",conflict>0);return;
    }
    if(blocked()||before!=Digest(config)){Wait("本地状态已变化，稍后重新同步。");return;}
    if(response.Code==409){
     var raw=Store.Json.DeserializeObject(response.Body) as Dictionary<string,object>;
     if(raw!=null&&raw.Count==1&&raw.ContainsKey("error")&&(string)raw["error"]=="rebind_required"){
      RequireRebind(binding);return;
     }
     var error=Fields(raw,"error","revision");
     if((string)error["error"]!="conflict")throw new InvalidDataException();
     long latest=Version(error["revision"]);
     if(latest<binding.Revision||latest<proposed){RequireRebind(binding);return;}
     Conflict(binding,latest,"计划冲突。要保留本机账号并合并云端安排，请点「使用云端计划」核对。");return;
    }
    if(response.Code!=200){Wait("同步请求失败（HTTP "+response.Code+"），请检查服务与设备密钥。");return;}
    var rawData=Store.Json.DeserializeObject(response.Body) as Dictionary<string,object>;
    bool extended=rawData!=null&&rawData.ContainsKey("scope");
    var data=extended?Fields(rawData,"revision","plan","scope","deliveryStamp"):Fields(rawData,"revision","plan");
    long rev=Version(data["revision"]);
    if(rev<binding.Revision||rev<proposed){RequireRebind(binding);return;}
    if(choice=="remote"&&rev!=(merge==null?proposed:proposed+1)){Conflict(binding,rev,"云端在确认期间已更新，请重新核对。");return;}
    Config plan;
    try{plan=ParsePlan(config,data["plan"],today);}
    catch(InvalidDataException){
     if(rev==binding.Revision&&!dirty){RequireRebind(binding);return;}
     Conflict(binding,rev,"账号列表或计划不匹配。请点「使用云端计划」核对账号和安排。");return;
    }
    var scope=extended?ReadScope(data["scope"],plan,today):null;
    string stamp=extended?data["deliveryStamp"] as string:null;
    if(extended&&(stamp==null||!Regex.IsMatch(stamp,@"\A[a-f0-9]{32}\.[0-9]{1,16}\z")||
       !stamp.EndsWith("."+rev.ToString(Inv),StringComparison.Ordinal)))throw new InvalidDataException();
    if(desired!=null&&!SameRanges(desired,scope)){
     Conflict(binding,rev,"未确认本机的日期限制，请核对云端计划。");return;
    }
    bool pendingProjection=scope!=null&&plan.Accounts.Any(a=>scope.ContainsKey(a.Id)&&scope[a.Id].Contains(today)!=a.Enabled);
    // An old-style, dirty acknowledgement can briefly retain yesterday's
    // bit until the clean poll. Never mark the transient projection ready.
    if(pendingProjection&&(!dirty||desired!=null)){
     Wait("日期范围与当前开关不一致，等待云端重新确认。");return;
    }
    bool scopeChanged=!SameRanges(binding.Scope,scope);
    string digest=Digest(plan);
    bool differs=Store.Json.Serialize(Plan(plan,today))!=Store.Json.Serialize(outgoing);
    if(choice=="normal"&&rev==binding.Revision&&differs&&!dirty){RequireRebind(binding);return;}
    if(dirty&&differs){
     Conflict(binding,rev,"本机修改未获确认，请核对两端计划。");return;
    }
    bool acknowledged=!deferLabels&&!pendingProjection&&!writingLabels&&proposed==rev&&before==digest;
    if(choice!="remote"&&config.Accounts.Where((a,i)=>a.HeldDates!=null&&plan.Accounts[i].Enabled&&
       (scope==null||!scope.ContainsKey(a.Id))).Any()){
     Conflict(binding,rev,"有待确认的日期计划将改为每日启用，请先核对。");return;
    }
    if(scopeChanged||binding.ConflictRevision>0||binding.PendingRevision>0||binding.Revision!=rev||before!=digest||binding.Digest!=digest){
     var updated=binding.Copy();updated.Scope=scope;
     updated.ScopeEnabled=scope==null?null:plan.Accounts.Where(a=>scope.ContainsKey(a.Id)&&a.Enabled).Select(a=>a.Id).ToArray();
     updated.PendingRange=false;updated.Revision=rev;updated.Digest=digest;updated.PendingRevision=0;updated.ConflictRevision=0;
     if(writingLabels&&rev>proposed)updated.LabelDigest=labelDigest;
     Store.SaveCloud(config,updated,plan);binding=updated;
     if(before!=digest||scopeChanged)changed();
    }
    conflict=0;proposed=rev;choice="normal";merge=null;
    if(acknowledged){
     verified=sent;confirmed=true;confirmedDigest=digest;failures=0;DeliveryStamp=stamp;lastError="";
     next=expiry;
     status("已同步 · 版本 "+rev+" · 北京时间 "+verified.ToString("HH:mm:ss",Inv)+notice,false);return;
    }
   }
   Wait("计划已保存，正在等待下一次确认。");
  }catch{if(config.Cloud==binding)Wait("同步未完成，请检查网络、密钥及本地存储。");}
  finally{running=false;}
 }
}
}
