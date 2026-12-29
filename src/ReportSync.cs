using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
namespace FzuAttendance {
// A report is an optional snapshot of the local view. Plan acknowledgement,
// reporting consent and the account inbox have separate lifetimes.
internal sealed class ReportSync {
 readonly Config config;
 readonly Func<bool> blocked,ready;
 readonly Action<string> status;
 bool sending;
 string lastDevice,lastPayload;
 int lastGeneration=-1;
 long lastSerial;
 DateTime next,day;
 static readonly HashSet<string> codes=new HashSet<string>(new[]{"ALREADY_TODAY","ALREADY","PROCESSING","SUBMIT_PENDING",
   "SUBMITTED","SUBMIT_UNCONFIRMED","AMBIGUOUS","FAILED","TIMEOUT","AUTH_REQUIRED","UNKNOWN","NOT_OPEN","ENDED","NO_PLAN","CHECK_FAILED","PREPARE_ERROR"});
 internal Func<CloudBinding,string,Task<CloudResponse>> Send=(b,s)=>CloudResponse.DeviceRequest(b.Url,b.Device,"reports",b.Token(),s);
 internal ReportSync(Config config,Func<bool> blocked,Func<bool> ready,Action<string> status){
  this.config=config;this.blocked=blocked;this.ready=ready;this.status=status;
 }
 static bool Bound(CloudBinding b){
  return b!=null&&!b.Enrolling&&!b.Rebind&&!String.IsNullOrEmpty(b.ProtectedToken);
 }
 internal bool Configure(bool enabled){
  var old=config.Cloud;
  if(!Bound(old))return false;
  if(enabled==old.ShareReports)return true;
  var change=old.Copy();change.ShareReports=enabled;change.ReportsPending=true;change.ReportConsentRequired=false;change.ReportInFlight=false;
  try{Store.SaveCloud(config,change,null);}
  catch{status("结果共享选项未保存，请检查配置。");return false;}
  lastPayload=null;next=DateTime.MinValue;lastGeneration=-1;
  status(enabled?"等待同步今天的结果。":"已停止共享，云端旧结果待清除。");
  return true;
 }
 static long Serial(long previous){
  if(previous<0||previous>=9007199254740991L)throw new InvalidOperationException();
  return previous+1;
 }
 static bool Current(CloudBinding current,CloudBinding sent){
  return Bound(current)&&current.Device==sent.Device&&current.Url==sent.Url&&current.ProtectedToken==sent.ProtectedToken&&
   current.ShareReports==sent.ShareReports&&current.ReportSerial==sent.ReportSerial;
 }
 internal async Task Tick(bool force=false){
  var binding=config.Cloud;
  if(sending||!Bound(binding)||!binding.ShareReports.HasValue||binding.Revision<1||blocked())return;
  bool clear=binding.ShareReports==false;
  if(clear?!binding.ReportsPending:!ready())return;
  var now=Store.Now();
  if(!force&&now<next&&next<=now.AddMinutes(2))return;
  int generation=LocalActivity.Generation;
  if(!clear&&!binding.ReportsPending&&day==now.Date&&lastDevice==binding.ProtectedToken&&lastSerial==binding.ReportSerial&&generation==lastGeneration)return;
  sending=true;
  try{
   string date=now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
   var rows=new List<object>();
   if(!clear){
    foreach(var account in config.Accounts){
     var result=LocalActivity.On(account,now);
     if(result==null||String.IsNullOrEmpty(result.At))continue;
     // RESULT_OK retains its existing wire value even when the desktop shows it in green.
     string code=result.Code=="RESULT_OK"?"UNKNOWN":result.Code;
     if(!codes.Contains(code))continue;
     rows.Add(new{id=account.Id.ToLowerInvariant(),at=result.At,code=result.CrossDay?"UNKNOWN":code});
    }
   }
   string payload=clear?null:Store.Json.Serialize(new{day=date,items=rows});
   if(!clear&&!binding.ReportsPending&&lastDevice==binding.ProtectedToken&&lastSerial==binding.ReportSerial&&lastPayload==payload){
    lastGeneration=generation;return;
   }
   // Write the sequence before dispatch. Consent can be withdrawn while a request is in flight.
   // Retries, including a restart after a lost conflict, must reuse the
   // reserved serial. Incrementing on every retry could overtake a withdrawal.
   if(!binding.ReportInFlight){
    var reserved=binding.Copy();reserved.ReportSerial=Serial(binding.ReportSerial);
    reserved.ReportInFlight=true;reserved.ReportsPending=true;
    Store.SaveCloud(config,reserved,null);binding=reserved;
   }
   var saved=binding;
   string body=clear?Store.Json.Serialize(new{clear=true,serial=saved.ReportSerial}):
    Store.Json.Serialize(new{day=date,items=rows,serial=saved.ReportSerial});
   var response=await Send(binding,body);
   if(!Current(config.Cloud,binding))return;
   var resultMap=Store.Json.DeserializeObject(response.Body) as Dictionary<string,object>;
   if(response.Code==409&&resultMap!=null&&resultMap.Count==2&&resultMap.ContainsKey("error")&&
      Object.Equals(resultMap["error"],"report_conflict")&&resultMap.ContainsKey("serial")&&
      (resultMap["serial"] is int||resultMap["serial"] is long)){
    long watermark=Convert.ToInt64(resultMap["serial"]);
    if(watermark>=binding.ReportSerial&&watermark<9007199254740991L){
     var recovered=config.Cloud.Copy();recovered.ReportSerial=watermark;recovered.ReportInFlight=false;
     // A restored configuration may predate a completed withdrawal. Never
     // resume an older opt-in automatically past the server's watermark.
     if(!clear){
      recovered.ShareReports=false;recovered.ReportsPending=false;recovered.ReportConsentRequired=true;
     }
     Store.SaveCloud(config,recovered,null);
     next=Store.Now().AddSeconds(3);status(clear?"正在重新确认清除云端结果。":"共享记录已变化，已停止上报。如需继续请重新授权。");return;
    }
   }
   if(response.Code!=200||resultMap==null||resultMap.Count!=1||!resultMap.ContainsKey("ok")||!Object.Equals(resultMap["ok"],true))
    throw new InvalidOperationException();
   var done=config.Cloud.Copy();done.ReportsPending=false;done.ReportInFlight=false;Store.SaveCloud(config,done,null);
   day=now.Date;lastPayload=payload;lastDevice=done.ProtectedToken;lastSerial=done.ReportSerial;lastGeneration=generation;
   next=DateTime.MinValue;
   status(clear?"已关闭，云端结果已清除。":"已同步 · "+date+" "+now.ToString("HH:mm:ss",CultureInfo.InvariantCulture));
  }catch{
   if(Current(config.Cloud,binding)){
    next=Store.Now().AddSeconds(30);
    status(clear?"已停止共享，云端清除未确认，将自动重试。":"结果同步未确认，稍后重试。请检查网络及后台版本。");
   }
  }finally{sending=false;}
 }
}
}
