using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace FzuAttendance {
static class SchedulerTests {
 static void Assert(bool condition,string name){if(!condition)throw new Exception(name);}
 public static async Task Run(){
  var now=new DateTime(2026,12,7,21,5,0);
  var a=new Account{Id="a",ApiAccount="1001",Enabled=true,Time="21:05",ApiSecret="protected",FixedPosition="119,26"};
  var b=new Account{Id="b",ApiAccount="1002",Enabled=true,Time="21:06",ApiSecret="protected",FixedPosition="120,27"};
  var c=new Account{Id="c",ApiAccount="1003",Enabled=true,Time="21:05",ApiSecret="protected",FixedPosition="121,28"};
  var config=new Config{Accounts=new List<Account>{a,b,c}};
  var history=new Dictionary<string,Dictionary<string,string>>();
  var calls=new List<string>();int records=0;var historySync=new object();
  var engine=new Engine(config,null);
  engine.Clock=()=>now;
  engine.ReadHistory=x=>{lock(historySync){if(!history.ContainsKey(x.Id))history[x.Id]=new Dictionary<string,string>();return history[x.Id];}};
  engine.WriteRecord=(x,date,status)=>{lock(historySync){engine.ReadHistory(x)[date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)]=status;records++;}};
  engine.ApiCheck=async delegate(Account x,bool dry,bool interactive,Action<string> state){
   await Task.Yield();Assert(!interactive,"定时不弹短信");lock(calls)calls.Add(x.Id+":"+x.FixedPosition);
   if(x.Id=="a")throw new Exception("失败账号");return new ApiResult{Success=true,Message="接口流程完成"};
  };
  await engine.Tick();
  Assert(calls.Count==2&&calls.Exists(x=>x.StartsWith("c:")),"失败隔离并继续其他账号");
  Assert(engine.ReadHistory(c)["2026-12-07"]=="success","单账号历史");
  Assert(!history.ContainsKey("b"),"各自时间");
  await engine.Tick();Assert(calls.Count==2,"失败冷却与成功去重");
  now=now.AddMinutes(5);await engine.Tick();
  Assert(calls.FindAll(x=>x.StartsWith("a:")).Count==2,"异常后按上游五分钟重试");
  Assert(calls.Contains("b:120,27"),"后续时间账号执行");
  int before=records;
  engine.ApiCheck=(x,dry,interactive,state)=>Task.FromResult(new ApiResult{Success=true,Message="read only"});
  await engine.Check(c,true,true);Assert(records==before,"dry不写历史");
  await engine.Check(c,false,true);Assert(records==before+1,"上游手动操作独立于自动成功跳过");
  var released=new TaskCompletionSource<bool>();int manualCalls=0;
  engine.ApiCheck=async (x,dry,interactive,state)=>{
   if(++manualCalls==1){try{await Operation.Delay(60000);}catch(OperationCanceledException){}await released.Task;Operation.Throw();}
   return new ApiResult();
  };
  var pending=engine.Check(a,true,true);var superseded=engine.Check(a,true,true);var replacement=engine.Check(a,true,true);
  Assert(engine.IsBusy&&manualCalls==1,"同身份手动操作等待取消完成");
  released.SetResult(true);await Task.WhenAll(pending,superseded,replacement);
  Assert(!engine.IsBusy&&manualCalls==2,"同身份多个手动操作只启动最后一个");
  history.Clear();engine.ResetRetry();calls.Clear();now=new DateTime(2026,12,7,21,10,0);
  var duplicate=new Account{Id="duplicate",ApiAccount=" 1001 ",Time="21:05",Enabled=true};
  config.Accounts=new List<Account>{a,duplicate};
  engine.ApiCheck=(x,dry,interactive,state)=>{calls.Add(x.Id);return Task.FromResult(new ApiResult());};
  await engine.Tick();Assert(calls.Count==1,"相同认证账号不同本地ID不会在同轮重复消费");
  history.Clear();engine.ResetRetry();now=new DateTime(2026,12,7,23,59,59);
  engine.ApiCheck=(x,dry,interactive,state)=>{now=now.AddSeconds(2);return Task.FromResult(new ApiResult{Success=true});};
  await engine.Check(c,false,false);
  Assert(engine.ReadHistory(c)["2026-12-08"]=="success"&&!engine.ReadHistory(c).ContainsKey("2026-12-07"),"跨午夜回包按原版用完成日期记成功");
  int midnightRecords=records;await engine.Tick();Assert(records==midnightRecords,"午夜后不提交");
  now=new DateTime(2026,12,8,21,10,0);history.Clear();engine.ResetRetry();calls.Clear();config.Accounts=new List<Account>{a,b};
  var interrupted=new TaskCompletionSource<ApiResult>();
  engine.ApiCheck=(x,dry,interactive,state)=>{calls.Add(x.Id);return interrupted.Task;};
  var round=engine.Tick();Assert(calls.Count==2,"不同身份不受慢请求阻塞");var stopping=engine.Interrupt();interrupted.SetCanceled();await round;await stopping;
  Assert(!engine.IsBusy,"退出等待所有身份请求结束");
  history.Clear();engine.ResetRetry();calls.Clear();now=new DateTime(2026,12,8,23,58,0);b.Time="23:59";
  var slow=new TaskCompletionSource<ApiResult>();
  engine.ApiCheck=(x,dry,interactive,state)=>{calls.Add(x.Id);return x.Id==a.Id?slow.Task:Task.FromResult(new ApiResult{Success=true});};
  var slowRound=engine.Tick();now=now.AddMinutes(1);await engine.Tick();
  Assert(calls.Count==2&&engine.ReadHistory(b)["2026-12-08"]=="success","临近午夜另一身份准时执行");slow.SetResult(new ApiResult());await slowRound;
  history.Clear();engine.ResetRetry();now=new DateTime(2026,12,9,21,10,0);b.Time="21:05";
  var cancelReady=new TaskCompletionSource<bool>();var otherReady=new TaskCompletionSource<bool>();
  var otherRelease=new TaskCompletionSource<bool>();int cancelled=0,finished=0;
  engine.ApiCheck=async (x,dry,interactive,state)=>{
   if(x.Id==a.Id){cancelReady.SetResult(true);try{await Operation.Delay(60000);}catch(OperationCanceledException){cancelled++;throw;}}
   else{otherReady.SetResult(true);await otherRelease.Task;Operation.Throw();finished++;}
   return new ApiResult{Success=true};
  };
  var first=engine.Check(a,true,true);var second=engine.Check(b,true,true);await Task.WhenAll(cancelReady.Task,otherReady.Task);
  engine.CancelCurrent(a);await first;Assert(cancelled==1&&engine.IsBusy,"按身份取消且其他操作继续");otherRelease.SetResult(true);await second;Assert(finished==1&&!engine.IsBusy,"AsyncLocal取消隔离");
  int stopped=0;engine.ApiCheck=async (x,dry,interactive,state)=>{try{await Operation.Delay(60000);}catch(OperationCanceledException){Interlocked.Increment(ref stopped);throw;}return new ApiResult{Success=true};};
  var exitA=engine.Check(a,true,true);var exitB=engine.Check(b,true,true);await engine.Interrupt();await Task.WhenAll(exitA,exitB);Assert(stopped==2&&!engine.IsBusy,"退出取消全部运行身份并等待释放");
  var messages=new List<string>();var privateEngine=new Engine(config,messages.Add){Clock=()=>now,ReadHistory=engine.ReadHistory,WriteRecord=engine.WriteRecord};a.Label="student-123456-private";
  privateEngine.ApiCheck=(x,dry,interactive,state)=>{state("固定事件");return Task.FromResult(new ApiResult{Message="固定结果"});};await privateEngine.Check(a,true,true);
  Assert(!String.Join("\n",messages).Contains(a.Label)&&!System.IO.File.ReadAllText(Store.FilePath("运行日志.txt")).Contains(a.Label),"原始状态日志与托盘消息不带备注");
  privateEngine.ApiCheck=ApiBackend.Check;a.ApiSecret="not-dpapi";await privateEngine.Check(a,false,true);
  Assert(engine.ReadHistory(a)["2026-12-09"]=="failed"&&messages.Exists(x=>x.Contains("重新输入")),"解密失败为本地失败并提示恢复");
  history.Clear();a.ApiSecret=ApiBackend.Protect("offline-password");var previousLaunch=ApiBackend.Launch;try{ApiBackend.Launch=start=>{throw new System.ComponentModel.Win32Exception("private-detail");};await privateEngine.Check(a,false,true);Assert(engine.ReadHistory(a)["2026-12-09"]=="failed"&&messages.Exists(x=>x.Contains("未能启动"))&&!String.Join("\n",messages).Contains("private-detail"),"启动前失败无未决且使用固定提示");}finally{ApiBackend.Launch=previousLaunch;}
  var quietMessages=new List<string>();var quiet=new Engine(new Config{Accounts=new List<Account>{a}},quietMessages.Add){Clock=()=>now,ReadHistory=engine.ReadHistory,WriteRecord=engine.WriteRecord};engine.ReadHistory(a)["2026-12-09"]="success";int quietCalls=0;quiet.ApiCheck=(x,dry,interactive,state)=>{quietCalls++;return Task.FromResult(new ApiResult{Success=true,Message="手动运行结束"});};
  string logBefore=System.IO.File.ReadAllText(Store.FilePath("运行日志.txt"));await quiet.Tick();now=now.AddMinutes(6);await quiet.Tick();now=now.AddMinutes(6);await quiet.Tick();Assert(quietCalls==0&&quietMessages.Count==0&&System.IO.File.ReadAllText(Store.FilePath("运行日志.txt"))==logBefore,"定时已成功账号重复Tick无调用日志或托盘更新");await quiet.Check(a,false,true);Assert(quietCalls==1&&quietMessages.Count==1&&quietMessages[0]=="手动运行结束","已成功账号手动运行保留原版入口且结果只显示一次");
  var oldCulture=Thread.CurrentThread.CurrentCulture;try{Thread.CurrentThread.CurrentCulture=new CultureInfo("th-TH");
   history.Clear();engine.ResetRetry();engine.ReadHistory(a)["2026-12-09"]="success";int invoked=0;var single=new Engine(new Config{Accounts=new List<Account>{a}},null){Clock=()=>now,ReadHistory=engine.ReadHistory,ApiCheck=(x,dry,interactive,state)=>{invoked++;return Task.FromResult(new ApiResult{Success=true});}};await single.Tick();Assert(invoked==0,"非公历区域自动任务按公历键跳过已成功账号");
  }finally{Thread.CurrentThread.CurrentCulture=oldCulture;}
  await UpstreamSchedulingTests();
  await DesktopBridgePipeTests();
  Assert(Rules.ValidTime("21:00")&&Rules.ValidTime("23:59")&&!Rules.ValidTime("20:59")&&!Rules.ValidTime("24:00"),"时段边界");
  Assert(!Rules.InWindow(new DateTime(2026,12,8,0,0,0)),"跨日守卫");
 }
 static async Task UpstreamSchedulingTests(){
  DateTime now=new DateTime(2026,12,21,21,5,0);
  const string day="2026-12-21";
  var timeout=new Account{ApiAccount="offline-timeout",Enabled=true};
  var failed=new Account{ApiAccount="offline-failed",Enabled=true};
  var legacy=new Account{ApiAccount="offline-legacy",Enabled=true};
  var config=new Config{Accounts=new List<Account>{timeout,failed,legacy},SelectedId=failed.Id};
  Store.Record(legacy,now,"pending");
  int timeoutCalls=0,failedCalls=0,legacyCalls=0,dryCalls=0;
  var messages=new List<string>();
  Func<Account,bool,bool,Action<string>,Task<ApiResult>> check=(account,dry,interactive,state)=>{
   if(dry){dryCalls++;return Task.FromResult(new ApiResult{Message="离线检查连接"});}
   if(account.Id==timeout.Id){timeoutCalls++;throw new TimeoutException();}
   if(account.Id==legacy.Id)legacyCalls++;
   if(account.Id==failed.Id&&++failedCalls==2)return Task.FromResult(new ApiResult{Success=true,Message="原项目接口流程返回签到成功。"});
   return Task.FromResult(new ApiResult{Message="接口未完成签到。"});
  };
  Func<Engine> start=()=>new Engine(config,messages.Add){Clock=()=>now,ApiCheck=check};
  var engine=start();
  await engine.Tick();
  Assert(timeoutCalls==1&&!Store.History(timeout).ContainsKey(day),"超时按上游失败路径且没有预写历史");
  Assert(failedCalls==1&&Store.History(failed)[day]=="failed"&&legacyCalls==1,"旧待确认不改变调度，其他账号独立运行");
  now=now.AddMinutes(4).AddSeconds(59);await engine.Tick();
  Assert(failedCalls==1&&timeoutCalls==1&&legacyCalls==1,"未完成任务在五分钟内不自动重试");
  now=now.AddSeconds(1);await engine.Tick();
  Assert(failedCalls==2&&Store.History(failed)[day]=="success"&&timeoutCalls==2&&legacyCalls==2,"未完成任务五分钟后重试，上游成功写入日历");
  Assert(messages.FindAll(x=>x=="原项目接口流程返回签到成功。").Count==1,"上游完成消息只记一次");
  now=now.AddMinutes(5);await engine.Tick();
  Assert(timeoutCalls==3&&legacyCalls==3&&failedCalls==2,"第十分钟重试未完成账号，自动跳过已成功账号");
  engine=start();await engine.Tick();
  Assert(timeoutCalls==4&&legacyCalls==4&&failedCalls==2,"重启清空重试间隔并保留当天自动成功跳过");
  config.SelectedId=timeout.Id;await engine.Tick();
  Assert(timeoutCalls==4&&legacyCalls==4,"仅切换选中账号不改变重试间隔");
  timeout.Time="21:10";timeout.FixedPosition="119.1,26.1";
  await engine.ScheduleSaved(timeout);await engine.Tick();
  Assert(timeoutCalls==5&&legacyCalls==4&&failedCalls==2,"保存设置只重置该账号的间隔并立即执行");
  await engine.Check(legacy,false,true);await engine.Check(failed,false,true);
  Assert(legacyCalls==5&&failedCalls==3&&Store.History(failed)[day]=="success","手动签到绕过自动限制，失败保留当天已有成功");
  now=now.AddMinutes(4);
  await engine.Check(timeout,true,true);
  Assert(dryCalls==1&&!Store.History(timeout).ContainsKey(day),"手动连接检查只读");
  now=now.AddMinutes(1);await engine.Tick();
  Assert(timeoutCalls==5&&legacyCalls==6&&failedCalls==3,"连接检查结束也为同账号设五分钟冷却");
  now=now.AddMinutes(4);await engine.Tick();
  Assert(timeoutCalls==6,"连接检查后的冷却结束，自动调度恢复");
  now=now.AddDays(1);await engine.Tick();
  Assert(timeoutCalls==7&&failedCalls==4,"当天自动成功跳过不影响次日运行");

  int calendarErrorCalls=0;
  var calendarError=new Engine(new Config{Accounts=new List<Account>{timeout}},null){
   Clock=()=>now,
   ReadHistory=account=>{throw new System.IO.IOException();},
   WriteRecord=(account,date,status)=>{throw new System.IO.IOException();},
   ApiCheck=(account,dry,interactive,state)=>{calendarErrorCalls++;return Task.FromResult(new ApiResult{Success=true});}
  };
  timeout.Time="21:00";
  await calendarError.Tick();now=now.AddMinutes(6);calendarError.ResetRetry();await calendarError.Tick();
  Assert(calendarErrorCalls==1,"日历读写失败时成功仍按上游保留在内存");
 }
 static async Task DesktopBridgePipeTests(){
  DateTime now=Store.Now().Date.AddHours(21);
  const string login="offline-pipe-account",password="offline-pipe-password",stderr="offline-pipe-stderr";
  var account=new Account{ApiAccount=login,ApiSecret=ApiBackend.Protect(password),FixedPosition="119.25,26.125"};
  var messages=new List<string>();
  var engine=new Engine(new Config(),messages.Add){Clock=()=>now};
  var previousLaunch=ApiBackend.Launch;
  int launches=0;bool expectedDry=false;
  string reply="";
  try{
   ApiBackend.Launch=start=>{
    launches++;
    // 仅替换进程入口。生产代码负责序列化、管道收发、解密及归档。
    string template=@"
$ErrorActionPreference='Stop'
try {{
 $request=ConvertFrom-Json -InputObject ([Console]::ReadLine())
 if($request.account -ne '{0}' -or $request.password -ne '{1}' -or
    $request.lng -ne 119.25 -or $request.lat -ne 26.125 -or
    $request.dry -ne {2} -or $request.interactive -ne $false -or
    $request.dataDir -cne [Environment]::GetEnvironmentVariable('FZU_FIXTURE_EXPECTED_DIR')) {{
  throw 'unexpected request'
 }}
 [Console]::Error.WriteLine('{3} {0} {1}')
 {4}
}} catch {{
 [Console]::WriteLine('{{""success"":false,""message"":""offline-pipe-fixture-error""}}')
 exit 2
}}
";
    string body=String.Format(CultureInfo.InvariantCulture,template,login,password,expectedDry?"$true":"$false",stderr,reply);
    start.FileName=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
    start.EnvironmentVariables["FZU_FIXTURE_EXPECTED_DIR"]=Store.SessionDir(account);
    start.Arguments="-NoLogo -NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(body));
    return Process.Start(start);
   };

   using(Operation.Use(CancellationToken.None,now.AddSeconds(-1))){
    var closed=await ApiBackend.Check(account,false,false,messages.Add);
    Assert(!closed.Success&&launches==0,"桌面 API 按模拟起始时刻拒绝时段外的普通签到");
   }
   using(Operation.Use(CancellationToken.None,now.AddHours(3))){
    var closed=await ApiBackend.Check(account,false,false,messages.Add);
    Assert(!closed.Success&&launches==0,"午夜后桌面 API 不启动普通签到");
   }

   reply=@"[Console]::WriteLine('{""success"":true,""message"":""offline-pipe-success""}')";
   account.FixedPosition="119.25,26.125,unused";
   await engine.Check(account,false,false);
   Assert(launches==1&&messages.FindAll(message=>message=="offline-pipe-success").Count==1,"以原版规则取前两个坐标字段，读取真实布尔成功并反馈一次");
   Assert(Store.History(account)[now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)]=="success","真实管道成功写入日历");

   account.Id=Guid.NewGuid().ToString("N");
   reply=@"[Console]::WriteLine('{""success"":false,""message"":""offline-pipe-false""}')";
   await engine.Check(account,false,false);
   Assert(launches==2&&messages.Contains("offline-pipe-false"),"真实管道传回布尔 false");
   Assert(Store.History(account)[now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)]=="failed","真实管道 false 写入未完成");

   account.Id=Guid.NewGuid().ToString("N");
   int before=messages.Count;
   reply="exit 0";
   await engine.Check(account,false,false);
   Assert(launches==3&&messages.Count==before+1&&Store.History(account)[now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)]=="failed","正常空 EOF 对应未完成，没有接口异常提示");

   account.Id=Guid.NewGuid().ToString("N");
   reply=@"
 [Console]::WriteLine('{""sms"":true}')
 $response=ConvertFrom-Json -InputObject ([Console]::ReadLine())
 if($response.code -ne ''){ throw 'unexpected sms response' }
 [Console]::WriteLine('{""success"":false,""message"":""offline-pipe-sms""}')";
   await engine.Check(account,false,false);
   Assert(launches==4&&messages.Contains("offline-pipe-sms"),"后台真实管道回复短信空码");

   now=now.AddSeconds(-1);
   expectedDry=true;
   reply=@"[Console]::WriteLine('{""success"":false,""message"":""offline-pipe-probe""}')";
   account.Id=Guid.NewGuid().ToString("N");
   await engine.Check(account,true,false);
   Assert(launches==5&&messages.Contains("offline-pipe-probe")&&Store.History(account).Count==0,"时段外检查连接仍按 dry 启动且不写日历");

   string log=File.ReadAllText(Store.FilePath("运行日志.txt"));
   Assert(Array.FindAll(log.Split('\n'),line=>line.Contains("offline-pipe-success")).Length==1,"接口成功结果只写一条运行日志");
   string presented=String.Join("\n",messages)+log;
   Assert(!presented.Contains(stderr)&&!presented.Contains(login)&&!presented.Contains(password)&&!presented.Contains("offline-pipe-fixture-error"),"stderr、账号和密码未进入界面或运行日志");
  }finally{ApiBackend.Launch=previousLaunch;}
 }
}
static class SchedulerTestRunner {
 [STAThread]static int Main(){try{SchedulerTests.Run().GetAwaiter().GetResult();Console.WriteLine("通过多账号调度检查。");return 0;}catch(Exception e){Console.WriteLine(e);return 1;}}
}
}
