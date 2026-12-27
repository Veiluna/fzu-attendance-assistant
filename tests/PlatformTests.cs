using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FzuAttendance {
internal static class PlatformTests {
 static int count;
 static void Check(bool ok,string label){
  if(!ok)throw new Exception("平台联动："+label);
  count++;
 }
 static CloudResponse Ok(object value){return new CloudResponse(200,Store.Json.Serialize(value));}
 static Dictionary<string,object> Decode(string text){return (Dictionary<string,object>)Store.Json.DeserializeObject(text);}
 static readonly string stamp=new string('b',32)+".1";
 static string today="2026-12-26";
 static async Task Reports(Config c,Account a){
  int calls=0;
  bool ready=true;
  string sent="";
  var upload=new ReportSync(c,()=>false,()=>ready,s=>{});
  upload.Send=(binding,body)=>{calls++;sent=body;return Task.FromResult(Ok(new{ok=true}));};
  LocalActivity.Observe(LocalActivity.Key(a),"自动签到",Store.Now(),"SUBMITTED");
  await upload.Tick();
  Check(calls==0,"未授权不发送");
  Check(upload.Configure(true)&&Store.Read().Cloud.ShareReports==true,"单独授权持久化");
  ready=false;await upload.Tick();Check(calls==0,"未经确认不发送结果");
  ready=true;await upload.Tick();
  var first=Decode(sent);
  long serial=Convert.ToInt64(first["serial"]);
  var items=(object[])first["items"];var item=(Dictionary<string,object>)items[0];
  Check(serial==1,"序号不依赖本机墙上时间");
  Check(first.Count==3&&serial>0&&(string)first["day"]==today&&items.Length==1&&item.Count==3&&
   (string)item["id"]==a.Id.ToLowerInvariant()&&(string)item["code"]=="SUBMITTED"&&(string)item["at"]=="21:30:00","仅允许当天状态三字段");
  Check(!sent.Contains("local-secret")&&!sent.Contains("private")&&!sent.Contains("119.")&&!sent.Contains("token")&&!sent.Contains("invalid"),"不泄露信息");
  await upload.Tick();Check(calls==1,"无变化不重复发送");
  LocalActivity.Observe(LocalActivity.Key(a),"手动签到",Store.Now().AddDays(-1),"ALREADY_TODAY");
  await upload.Tick();
  Check(calls==2&&sent.Contains("UNKNOWN")&&!sent.Contains("ALREADY_TODAY"),"跨日不冒充当日确认");
  LocalActivity.Observe(LocalActivity.Key(a),"自动签到",Store.Now(),"NOT_OPEN");
  await upload.Tick();
  Check(sent.Contains("NOT_OPEN")&&!sent.Contains(a.ApiAccount),"最低必要失败原因");
  var consentSnapshot=c.Cloud.Copy();
  var late=new TaskCompletionSource<CloudResponse>();
  upload.Send=(binding,body)=>{sent=body;return late.Task;};
  LocalActivity.Observe(LocalActivity.Key(a),"自动签到",Store.Now(),"SUBMIT_PENDING");
  Task waiting=upload.Tick();
  Check(!waiting.IsCompleted&&sent.Contains("SUBMIT_PENDING"),"上报延迟模拟");
  long previous=Convert.ToInt64(Decode(sent)["serial"]);
  Check(upload.Configure(false)&&Store.Read().Cloud.ReportsPending&&Store.Read().Cloud.ShareReports==false,"请求中撤回立即落盘");
  late.SetResult(Ok(new{ok=true}));await waiting;
  Check(c.Cloud.ReportsPending&&c.Cloud.ShareReports==false,"迟到的成功响应不抹去撤回");
  ready=false;
  upload.Send=(binding,body)=>{sent=body;return Task.FromResult(new CloudResponse(503,"{}"));};
  await upload.Tick(true);
  var clear=Decode(sent);
  Check(clear.Count==2&&(bool)clear["clear"]&&Convert.ToInt64(clear["serial"])>previous&&Store.Read().Cloud.ReportsPending,"即使计划冲突也撤回，断网保留待清理");
  c.Cloud=Store.Read().Cloud;
  var after=new ReportSync(c,()=>false,()=>false,s=>{});
  after.Send=(binding,body)=>{sent=body;calls++;return Task.FromResult(Ok(new{ok=true}));};
  var success=after.Send;long previousSerial=0;
  after.Send=(binding,body)=>{
   previousSerial=Convert.ToInt64(Decode(body)["serial"])+1000;
   return Task.FromResult(new CloudResponse(409,Store.Json.Serialize(new{error="report_conflict",serial=previousSerial})));
  };
  await after.Tick();
  Check(c.Cloud.ReportsPending&&Store.Read().Cloud.ReportSerial==previousSerial,"旧配置恢复可接续上报序号");
  after.Send=success;await after.Tick(true);int done=calls;await after.Tick(true);
  Check(Convert.ToInt64(Decode(sent)["serial"])>previousSerial,"撤回使用更高序号");
  Check(done==4&&done==calls&&!Store.Read().Cloud.ReportsPending&&c.Cloud.ShareReports==false&&sent.Contains("clear"),"重启可重试撤回且成功后保持关闭");
  long cleared=c.Cloud.ReportSerial;
  Store.SaveCloud(c,consentSnapshot,null);
  var restored=new ReportSync(c,()=>false,()=>true,s=>{});
  long outstanding=0;
  restored.Send=(binding,body)=>{outstanding=Convert.ToInt64(Decode(body)["serial"]);throw new IOException("lost conflict");};
  await restored.Tick();
  c.Cloud=Store.Read().Cloud;restored=new ReportSync(c,()=>false,()=>true,s=>{});
  int sentCount=0;long retrySerial=0;
  restored.Send=(binding,body)=>{sentCount++;retrySerial=Convert.ToInt64(Decode(body)["serial"]);return Task.FromResult(new CloudResponse(409,Store.Json.Serialize(new{error="report_conflict",serial=cleared})));};
  await restored.Tick();await restored.Tick(true);
  Check(outstanding==retrySerial,"撤回后的冲突回执丢失不能逐次递增序号越过撤回");
  Check(sentCount==1&&c.Cloud.ShareReports!=true&&Store.Read().Cloud.ShareReports!=true,"恢复旧配置不自动越过已撤回的授权");
  Check(restored.Configure(true),"恢复后手动重新授权");
  restored.Send=success;await restored.Tick();
  Check(Convert.ToInt64(Decode(sent)["serial"])>cleared,"仅用户重新授权后允许接续");
  restored.Configure(false);await restored.Tick();
 }
 static async Task Inbox(Config c){
  int requests=0;
  string mark=stamp;
  var client=new AccountDelivery(c,()=>false,()=>{},s=>{});
  client.Stamp=()=>mark;
  var options=c.Cloud.Copy();options.Delivery=new DeliverySettings{ShareSuffix=true};Store.SaveCloud(c,options,null);
  client.Send=(binding,body)=>{
   requests++;
   return Task.FromResult(Ok(new{stamp=mark,item=(object)null,cleanup=false,kid="",suffixes=c.Accounts.ToDictionary(a=>a.Id,a=>a.ApiAccount.Substring(a.ApiAccount.Length-4))}));
  };
  await client.Tick();
  await client.Tick();
  Check(requests==1,"不重复轮询空收件箱");
  mark=new string('c',32)+".1";
  await client.Tick();Check(requests==2,"状态戳变化立即检查收件箱");
  await client.Tick(true);Check(requests==3,"手动检查跳过缓存");
 }
 internal static void Run(string root){RunAsync(root).GetAwaiter().GetResult();}
 static async Task RunAsync(string root){
  var sampleJson="{\"a\":[{\"enabled\":true,\"time\":\"22:10\"},null],\"b\":1}";
  var reordered=Decode("{\"b\":1,\"a\":[{\"time\":\"22:10\",\"enabled\":true},null]}");
  Check(Store.SameSnapshot(sampleJson,reordered),"键顺序变化不应取消确认");
  Check(!Store.SameSnapshot(sampleJson,Decode("{\"b\":1,\"a\":[null,{\"enabled\":true,\"time\":\"22:10\"}]}")),"账号顺序有意义");
  Check(!Store.SameSnapshot(sampleJson,Decode("{\"b\":1,\"a\":[{\"time\":\"22:11\",\"enabled\":true},null]}")),"计划变化必须重新确认");
  Check(!Store.SameSnapshot(sampleJson,Decode("{\"b\":\"1\",\"a\":[{\"time\":\"22:10\",\"enabled\":true},null]}")),"数值和字符串不能混淆");
  Check(!Store.SameSnapshot(sampleJson,Decode("{\"b\":1,\"a\":[{\"time\":\"22:10\",\"enabled\":true},null],\"unknown\":null}")),"不得忽略新增字段");
  Store.SetTestRoot(root);
  var clock=Store.Clock;Store.Clock=()=>new DateTime(2026,12,26,21,30,0);
  try{
   var c=new Config();
   var a=new Account{ApiAccount="private-0123",Label="private-label",ApiSecret="local-secret",Time="21:15",Enabled=true};
   var b=new Account{ApiAccount="private-5678",Time="21:20",Enabled=true};
   a.Plans[today]="21:22";a.Plans["2026-12-28"]="21:30";
   c.Accounts.Add(a);c.Accounts.Add(b);Store.Save(c);
   var sync=new CloudSync(c,()=>false,()=>{},(m,k)=>{});
   Check(sync.Configure(true,"https://invalid.example","school",new string('a',64)),"设备绑定");
   var scope=new Dictionary<string,string[]>{{a.Id,new[]{today,"2026-12-28"}}};
   object original=null;
   sync.Send=(binding,body)=>{
    original=Decode(body)["plan"];
    return Task.FromResult(Ok(new{revision=1,plan=original,scope=scope,deliveryStamp=stamp}));
   };
   await sync.Poll("normal");
   Check(sync.Ready&&sync.DeliveryStamp==stamp&&Store.Read().Cloud.Scope[a.Id].Length==2,"同步计划、收件标识和日期范围");
   await Reports(c,a);
   await Inbox(c);
   scope[a.Id]=new[]{"2026-12-28"};
   await sync.Poll("normal");
   Check(!sync.Ready&&c.Cloud.Scope[a.Id].Length==2,"仅未来日期不能授权今日");
   scope[a.Id]=new[]{"2026-12-27"};
   await sync.Poll("normal");
   Check(!sync.Ready&&c.Cloud.Scope[a.Id].Length==2,"不属于计划的范围不可应用");
   scope[a.Id]=new[]{today,"2026-12-28"};
   await sync.Poll("normal");
   Check(sync.Ready,"无副作用恢复同步");
   sync.Send=(binding,body)=>Task.FromResult(new CloudResponse(409,"{\"error\":\"conflict\",\"revision\":2}"));
   await sync.Poll("normal");
   Check(!sync.Ready&&sync.PauseReason.Contains("冲突"),"冲突原因可见");
   var cloudPlan=Decode(Store.Json.Serialize(original));cloudPlan["enabled"]=false;
   var remote=(Dictionary<string,object>)((object[])cloudPlan["accounts"])[0];
   remote["time"]="22:10";((Dictionary<string,object>)remote["plans"])[today]="21:44";
   sync.FetchSnapshot=binding=>Task.FromResult(Ok(new{revision=2,plan=cloudPlan,scope=scope}));
   string preview=await sync.Preview("remote");
   Check(preview.Contains("21:15")&&preview.Contains("22:10")&&preview.Contains("21:44")&&preview.Contains("总开关")&&!preview.Contains(a.ApiAccount),"只读差异预览含默认时间、特例和总开关");
   Check(a.Time=="21:15"&&c.AutomationEnabled&&c.Cloud.ConflictRevision==2,"预览不改变本机计划");
   sync.FetchSnapshot=binding=>Task.FromResult(Ok(new{revision=3,plan=cloudPlan,scope=scope}));
   Check(await sync.Preview("local")==null&&c.Cloud.ConflictRevision==3,"预览遇更新版本必须重新确认");
   sync.FetchSnapshot=binding=>Task.FromResult(Ok(new{revision=3,plan=cloudPlan,scope=new{}}));
   var keep=await sync.Preview("local");
   Check(keep.Contains("指定日期"),"预览明确恢复本机指定日期");
   string request=null;
   sync.Send=(binding,body)=>{request=body;return Task.FromResult(new CloudResponse(503,"{}"));};
   await sync.Poll("local");
   Check(request!=null&&request.Contains("\"scope\"")&&request.Contains("2026-12-28"),"保留本机必须携带范围，不能改成每日");
   c.Cloud=Store.Read().Cloud;
   var recoveredSync=new CloudSync(c,()=>false,()=>{},(m,k)=>{});
   bool replay=false;
   recoveredSync.Send=(binding,body)=>{
    var sent=Decode(body);
    if((bool)sent["dirty"])replay=sent.ContainsKey("scope");
    return Task.FromResult(Ok(new{revision=4,plan=sent["plan"],scope=scope,deliveryStamp=new string('b',32)+".4"}));
   };
   await recoveredSync.Poll("normal");
   Check(replay&&recoveredSync.Ready&&Store.Read().Cloud.Scope.ContainsKey(a.Id),"重启重放未决写入保留日期范围");
   var active=c.Cloud.Copy();
   a.Time="21:16";Store.Save(c);
   int replies=0;
   var future=new Dictionary<string,string[]>{{a.Id,new[]{"2026-12-28"}}};
   recoveredSync.Send=(binding,body)=>Task.FromResult(++replies==1?
    Ok(new{revision=5,plan=Decode(body)["plan"],scope=future,deliveryStamp=new string('a',32)+".5"}):
    new CloudResponse(409,"{\"error\":\"conflict\",\"revision\":6}"));
   await recoveredSync.Poll("normal");
   Check(!recoveredSync.Ready&&c.Cloud.ConflictRevision==6,"已暂缓等待跨日确认");
   recoveredSync.Send=(binding,body)=>{request=body;return Task.FromResult(new CloudResponse(503,"{}"));};
   await recoveredSync.Poll("local");
   var retryScope=Decode(request)["scope"] as Dictionary<string,object>;
   Check(retryScope!=null&&retryScope.ContainsKey(a.Id)&&!((bool)((Dictionary<string,object>)((object[])((Dictionary<string,object>)Decode(request)["plan"])["accounts"])[0])["enabled"]),
    "暂态回执不算作主动修改开关，覆盖后保留未来日期");
   Store.SaveCloud(c,active,null);
   Check(sync.Configure(false,"","","")&&c.Cloud==null,"解除绑定");
   var disk=Store.Read();
   Check(!a.Enabled&&a.HeldDates.SequenceEqual(scope[a.Id])&&b.Enabled&&disk.Accounts[0].HeldDates.Length==2&&!disk.Accounts[0].Enabled&&disk.Accounts[1].Enabled,"解绑暂停限日期并保留每日");
   Check(!Store.SaveAutomation(c,a,true,null,true),"本机 API 不能把待确认计划直接转为每日");
   var legacy=new CloudBinding{Url="https://invalid.example",Device="school",Revision=5};legacy.SetToken(new string('c',64));
   Store.SaveCloud(c,legacy,null);
   Store.SaveCloud(c,null,null);
   Check(!b.Enabled&&b.HeldDates!=null&&a.HeldDates.Length==2,"旧版缺失范围时保护并保留已有待确认日期");
   Store.RemoveAccount(c,a);LocalActivity.Reload();
   Check(LocalActivity.Today(a)==null,"账号删除完成时清理脱敏结果");
   Console.WriteLine("PlatformTests: "+count+" checks passed");
  }finally{Store.Clock=clock;Store.SetTestRoot(null);}
 }
}
}
