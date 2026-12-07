using System;
using System.Collections.Generic;
using System.Globalization;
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
  engine.ApiCheck=async delegate(Account x,bool dry,bool interactive,bool verify,Action<string> state){
   await Task.Yield();Assert(!interactive,"定时不弹短信");lock(calls)calls.Add(x.Id+":"+x.FixedPosition+":"+verify);
   if(x.Id=="a")throw new Exception("失败账号");return new ApiResult{Status="success",Message="confirmed"};
  };
  await engine.Tick();
  Assert(calls.Count==2&&calls[1].StartsWith("c:"),"失败隔离并继续其他账号");
  Assert(engine.ReadHistory(c)["2026-12-07"]=="success","单账号历史");
  Assert(!history.ContainsKey("b"),"各自时间");
  await engine.Tick();Assert(calls.Count==2,"失败冷却与成功去重");
  now=now.AddMinutes(5);await engine.Tick();
  Assert(calls.Exists(x=>x=="a:119,26:False"),"桌面待确认不误当提交意图，bridge持久账本负责去重");
  Assert(calls.Exists(x=>x.StartsWith("b:120,27:")),"后续时间账号执行");
  int before=records;
  engine.ApiCheck=(x,dry,interactive,verify,state)=>Task.FromResult(new ApiResult{Status="success",Message="read only"});
  await engine.Check(c,true,true);Assert(records==before,"dry不写历史");
  await engine.Check(c,false,true);Assert(records==before,"手动不重复提交成功账号");
  var gate=new TaskCompletionSource<ApiResult>();
  engine.ApiCheck=(x,dry,interactive,verify,state)=>gate.Task;
  var pending=engine.Check(a,true,true);await engine.Check(a,true,true);
  Assert(engine.IsBusy,"并发互斥");gate.SetResult(new ApiResult{Status="unknown"});await pending;Assert(!engine.IsBusy,"释放互斥");
  history.Clear();engine.ResetRetry();calls.Clear();now=new DateTime(2026,12,7,21,10,0);
  var duplicate=new Account{Id="duplicate",ApiAccount=" 1001 ",Time="21:05",Enabled=true};
  config.Accounts=new List<Account>{a,duplicate};
  engine.ApiCheck=(x,dry,interactive,verify,state)=>{calls.Add(x.Id);return Task.FromResult(new ApiResult{Status="failed"});};
  await engine.Tick();Assert(calls.Count==1,"相同认证账号不同本地ID不会在同轮重复消费");
  history.Clear();engine.ResetRetry();now=new DateTime(2026,12,7,23,59,59);
  engine.ApiCheck=(x,dry,interactive,verify,state)=>{now=now.AddSeconds(2);return Task.FromResult(new ApiResult{Status="success"});};
  await engine.Check(a,false,false);
  Assert(engine.ReadHistory(a)["2026-12-07"]=="success"&&!engine.ReadHistory(a).ContainsKey("2026-12-08"),"已核实跨午夜回包保留启动日成功");
  int midnightRecords=records;await engine.Tick();Assert(records==midnightRecords,"午夜后不提交");
  now=new DateTime(2026,12,8,21,10,0);history.Clear();engine.ResetRetry();calls.Clear();config.Accounts=new List<Account>{a,b};
  var interrupted=new TaskCompletionSource<ApiResult>();
  engine.ApiCheck=(x,dry,interactive,verify,state)=>{calls.Add(x.Id);return interrupted.Task;};
  var round=engine.Tick();Assert(calls.Count==2,"不同身份不受慢请求阻塞");var stopping=engine.Interrupt();interrupted.SetResult(new ApiResult{Status="pending"});await round;await stopping;
  Assert(!engine.IsBusy,"退出等待所有身份请求结束");
  history.Clear();engine.ResetRetry();calls.Clear();now=new DateTime(2026,12,8,23,58,0);b.Time="23:59";
  var slow=new TaskCompletionSource<ApiResult>();
  engine.ApiCheck=(x,dry,interactive,verify,state)=>{calls.Add(x.Id);return x.Id==a.Id?slow.Task:Task.FromResult(new ApiResult{Status="success"});};
  var slowRound=engine.Tick();now=now.AddMinutes(1);await engine.Tick();
  Assert(calls.Count==2&&engine.ReadHistory(b)["2026-12-08"]=="success","临近午夜另一身份准时执行");slow.SetResult(new ApiResult{Status="pending"});await slowRound;
  history.Clear();engine.ResetRetry();now=new DateTime(2026,12,9,21,10,0);b.Time="21:05";
  var cancelReady=new TaskCompletionSource<bool>();var otherReady=new TaskCompletionSource<bool>();
  var otherRelease=new TaskCompletionSource<bool>();int cancelled=0,finished=0;
  engine.ApiCheck=async (x,dry,interactive,verify,state)=>{
   if(x.Id==a.Id){cancelReady.SetResult(true);try{await Operation.Delay(60000);}catch(OperationCanceledException){cancelled++;throw;}}
   else{otherReady.SetResult(true);await otherRelease.Task;Operation.Throw();finished++;}
   return new ApiResult{Status="success"};
  };
  var first=engine.Check(a,true,true);var second=engine.Check(b,true,true);await Task.WhenAll(cancelReady.Task,otherReady.Task);
  engine.CancelCurrent(a);await first;Assert(cancelled==1&&engine.IsBusy,"按身份取消且其他操作继续");otherRelease.SetResult(true);await second;Assert(finished==1&&!engine.IsBusy,"AsyncLocal取消隔离");
  int stopped=0;engine.ApiCheck=async (x,dry,interactive,verify,state)=>{try{await Operation.Delay(60000);}catch(OperationCanceledException){Interlocked.Increment(ref stopped);throw;}return new ApiResult{Status="success"};};
  var exitA=engine.Check(a,true,true);var exitB=engine.Check(b,true,true);await engine.Interrupt();await Task.WhenAll(exitA,exitB);Assert(stopped==2&&!engine.IsBusy,"退出取消全部运行身份并等待释放");
  var messages=new List<string>();var privateEngine=new Engine(config,messages.Add){Clock=()=>now,ReadHistory=engine.ReadHistory,WriteRecord=engine.WriteRecord};a.Label="student-123456-private";
  privateEngine.ApiCheck=(x,dry,interactive,verify,state)=>{state("固定事件");return Task.FromResult(new ApiResult{Status="failed",Message="固定结果"});};await privateEngine.Check(a,true,true);
  Assert(!String.Join("\n",messages).Contains(a.Label)&&!System.IO.File.ReadAllText(Store.FilePath("运行日志.txt")).Contains(a.Label),"原始状态日志与托盘消息不带备注");
  privateEngine.ApiCheck=ApiBackend.Check;a.ApiSecret="not-dpapi";await privateEngine.Check(a,false,true);
  Assert(engine.ReadHistory(a)["2026-12-09"]=="failed"&&messages.Exists(x=>x.Contains("重新输入")),"解密失败为本地失败并提示恢复");
  engine.ReadHistory(a)["2026-12-09"]="pending";await privateEngine.Check(a,false,true);Assert(engine.ReadHistory(a)["2026-12-09"]=="pending","本地失败不覆盖前次真实未决");
  history.Clear();a.ApiSecret=ApiBackend.Protect("offline-password");var previousLaunch=ApiBackend.Launch;try{ApiBackend.Launch=start=>{throw new System.ComponentModel.Win32Exception("private-detail");};await privateEngine.Check(a,false,true);Assert(engine.ReadHistory(a)["2026-12-09"]=="failed"&&messages.Exists(x=>x.Contains("未能启动"))&&!String.Join("\n",messages).Contains("private-detail"),"启动前失败无未决且使用固定提示");}finally{ApiBackend.Launch=previousLaunch;}
  var quietMessages=new List<string>();var quiet=new Engine(new Config{Accounts=new List<Account>{a}},quietMessages.Add){Clock=()=>now,ReadHistory=engine.ReadHistory,WriteRecord=engine.WriteRecord};engine.ReadHistory(a)["2026-12-09"]="success";int quietCalls=0;quiet.ApiCheck=(x,dry,interactive,verify,state)=>{quietCalls++;return Task.FromResult(new ApiResult{Status="success"});};
  string logBefore=System.IO.File.ReadAllText(Store.FilePath("运行日志.txt"));await quiet.Tick();now=now.AddMinutes(6);await quiet.Tick();now=now.AddMinutes(6);await quiet.Tick();Assert(quietCalls==0&&quietMessages.Count==0&&System.IO.File.ReadAllText(Store.FilePath("运行日志.txt"))==logBefore,"定时已成功账号重复Tick无调用日志或托盘更新");await quiet.Check(a,false,true);Assert(quietCalls==0&&quietMessages.Count==1&&quietMessages[0].Contains("未重复提交"),"手动已成功账号仍反馈去重");
  var oldCulture=Thread.CurrentThread.CurrentCulture;try{Thread.CurrentThread.CurrentCulture=new CultureInfo("th-TH");
   history.Clear();engine.ResetRetry();engine.ReadHistory(a)["2026-12-09"]="success";int invoked=0;engine.ApiCheck=(x,dry,interactive,verify,state)=>{invoked++;return Task.FromResult(new ApiResult{Status="success"});};await engine.Check(a,false,true);Assert(invoked==0,"非公历区域按公历键去重");
  }finally{Thread.CurrentThread.CurrentCulture=oldCulture;}
  await LedgerMaintenanceTests();
  Assert(Rules.ValidTime("21:00")&&Rules.ValidTime("23:59")&&!Rules.ValidTime("20:59")&&!Rules.ValidTime("24:00"),"时段边界");
  Assert(!Rules.InWindow(new DateTime(2026,12,8,0,0,0)),"跨日守卫");
 }
 static async Task LedgerMaintenanceTests(){
  DateTime now=new DateTime(2026,12,10,10,0,0);int runs=0,failures=0,pruneThread=0,callerThread=Thread.CurrentThread.ManagedThreadId;var release=new TaskCompletionSource<bool>();var entered=new TaskCompletionSource<bool>();
  var maintenance=new LocalLedgerMaintenance{Clock=()=>now,Prune=async ()=>{pruneThread=Thread.CurrentThread.ManagedThreadId;Interlocked.Increment(ref runs);entered.TrySetResult(true);return await release.Task;},ReportFailure=()=>Interlocked.Increment(ref failures)};
  var first=maintenance.Tick();await entered.Task;await maintenance.Tick();Assert(runs==1&&!first.IsCompleted&&pruneThread!=callerThread,"启动清理后台执行且不并行重复");release.SetResult(true);await first;await maintenance.Tick();Assert(runs==1,"当天清理成功后不重复");
  now=now.AddDays(1);await maintenance.Tick();Assert(runs==2,"北京时间跨日再次清理且不依赖账号列表");
  maintenance.Prune=()=>{Interlocked.Increment(ref runs);throw new System.IO.IOException("private-root-detail");};now=now.AddDays(1);await maintenance.Tick();Assert(runs==3&&failures==1,"失败转为固定本地维护提示");await maintenance.Tick();now=now.AddMinutes(4);await maintenance.Tick();Assert(runs==3,"失败后五分钟内不重试");
  now=now.AddMinutes(1);maintenance.Prune=()=>{Interlocked.Increment(ref runs);return Task.FromResult(true);};await maintenance.Tick();Assert(runs==4,"退避到期恢复清理");await maintenance.Tick();Assert(runs==4,"恢复后当天不再重试");
  var originalCulture=Thread.CurrentThread.CurrentCulture;try{Thread.CurrentThread.CurrentCulture=new CultureInfo("th-TH");now=now.AddDays(1);await maintenance.Tick();Assert(runs==5,"清理日期不受非公历区域影响");}finally{Thread.CurrentThread.CurrentCulture=originalCulture;}
   var quiet=new LocalLedgerMaintenance{Clock=()=>now,Prune=()=>{runs++;return Task.FromResult(true);}};
   int priorRuns=runs;
   foreach(var time in new[]{"20:59:00","21:00:00","23:58:00","23:59:59"}){
    now=new DateTime(2026,12,20).Add(TimeSpan.Parse(time,CultureInfo.InvariantCulture));await quiet.Tick();
    Assert(runs==priorRuns,"启动或唤醒后，维护不得在签到时段及提前一分钟的缓冲期抢占账号");
   }
   now=now.Date.AddDays(1);await quiet.Tick();Assert(runs==priorRuns+1,"午夜自动补做延后的本地维护");
   var day=now.Date;int samples=0,queuedRuns=0;
   var queued=new LocalLedgerMaintenance{
    Clock=()=>day.AddHours(21).AddMinutes(Interlocked.Increment(ref samples)==1?-2:0),
    Prune=()=>{queuedRuns++;return Task.FromResult(true);}
   };
   await queued.Tick();Assert(queuedRuns==0,"进入线程池时已到窗口则不启动维护");
   queued.Clock=()=>day.AddHours(10);await queued.Tick();Assert(queuedRuns==1,"延后启动不能冒充当日维护完成");
   var midnightEntered=new TaskCompletionSource<bool>();var midnightRelease=new TaskCompletionSource<bool>();now=new DateTime(2026,12,20,20,58,59);int midnightRuns=0;
  var midnight=new LocalLedgerMaintenance{Clock=()=>now,Prune=async ()=>{Interlocked.Increment(ref midnightRuns);midnightEntered.TrySetResult(true);return await midnightRelease.Task;},ReportFailure=()=>{throw new Exception("不应失败");}};
   var crossing=midnight.Tick();await midnightEntered.Task;now=now.Date.AddDays(1);await midnight.Tick();Assert(midnightRuns==1,"午夜期间未结束的清理不重入");midnightRelease.SetResult(true);await crossing;await midnight.Tick();Assert(midnightRuns==2,"前日清理跨午夜完成不吞掉新一天清理");

 }

}
static class SchedulerTestRunner {
 [STAThread]static int Main(){try{SchedulerTests.Run().GetAwaiter().GetResult();Console.WriteLine("通过多账号调度检查。");return 0;}catch(Exception e){Console.WriteLine(e);return 1;}}
}
}
