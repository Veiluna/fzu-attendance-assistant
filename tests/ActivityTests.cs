using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace FzuAttendance {
static class ActivityTests {
 static int checks;
 static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 internal static void Run(string root){
  Store.SetTestRoot(root);
  DateTime now=new DateTime(2026,12,18,21,0,1);
  Store.Clock=()=>now;
  var a=new Account{ApiAccount="offline-1234",Label="甲组",ApiSecret="cipher-example",Enabled=true};
  var b=new Account{ApiAccount="offline-5678",Label="乙组",Enabled=true};
  var config=new Config{Accounts=new List<Account>{a,b}};
  try{
   var key=LocalActivity.Key(a);
   Check(key.Length==12&&key!=LocalActivity.Key(b),"匿名编号独立");
   string text=null;
   var run=new RunLog(config,a,"自动签到",s=>text=s);
   run.Start("开始");
   Check(LocalActivity.Today(a).Code=="RUNNING","只在内存中标记进行中");
   now=now.AddSeconds(12);run.Finish(new ApiResult{Success=true,Diagnostic="SUBMIT_PENDING submit=200"},"已提交");
   Check(text=="已提交"&&LocalActivity.Today(a).Text.Contains("处理")&&!LocalActivity.Today(a).NeedsAttention&&
    !LocalActivity.Today(a).Confirmed,"已提交处理中显示正常，保留原反馈和待确认语义");
   Check(LocalActivity.Today(a).NextRetry=="","成功路径不暗示会自动重试");
   var auth=new RunLog(config,b,"检查连接",null);
   auth.Finish(new ApiResult{Diagnostic="NO_SESSION"},"需要登录");
   Check(LocalActivity.Today(b).Login.Contains("登录")&&LocalActivity.Today(b).Code==""&&LocalActivity.Today(b).NextRetry=="21:05:13","连接检查独立于签到，冷却可见");
   config.Accounts.Reverse();a.Label="已更名";
   Check(LocalActivity.Key(a)==key,"重排或更名保留编号");
   string log=File.ReadAllText(Store.FilePath("运行日志.txt"));
   string json=File.ReadAllText(Store.FilePath("activity.json"));
   Check(log.Contains(key)&&!json.Contains(a.ApiAccount)&&!json.Contains(a.Label)&&!json.Contains(a.ApiSecret)&&!json.Contains(a.Id),"只持久化匿名编号及状态");
   LocalActivity.Reload();
   Check(LocalActivity.Today(a).Code=="SUBMIT_PENDING"&&LocalActivity.Today(b).NextRetry=="","重启保留状态，不虚构重试");
   var alert=new ActivityAlerts();
   Check(alert.Notices(config,now,"同步失败").Count>0&&alert.Notices(config,now,"同步失败").Count==0,"合并同一状态通知");
   now=new DateTime(2026,12,18,23,59,59);
   var end=new RunLog(config,a,"手动签到",null);
   now=now.AddSeconds(2);end.Finish(new ApiResult{Success=true,Diagnostic="SUBMITTED"},"成功");
   var today=LocalActivity.Today(a);
   Check(today.CrossDay&&today.Text.Contains("跨日")&&today.NeedsAttention,"跨日标注核对，不更改历史");
   Check(LocalActivity.On(a,now.AddDays(-1)).CrossDay&&LocalActivity.On(a,now.AddDays(-1)).Text.Contains("跨日"),"两端均提示跨日");
   Check(!File.Exists(Path.Combine(Store.DataDir,"history",a.Id+".json")),"展示模型不得写入签到历史");
   now=now.Date.AddHours(21);
   Check(alert.Notices(config,now,"").Any(s=>s.Contains("跨日")),"跨日核对提醒");
   var retry=new RunLog(config,b,"自动签到",null);
   retry.State("超时","TIMEOUT");
   Check(LocalActivity.Today(b).NextRetry=="21:05:00"&&LocalActivity.Today(b).Code=="TIMEOUT","失败冷却可见");
   now=now.AddMinutes(5);
   Check(LocalActivity.Today(b).NextRetry=="","到期清除冷却");
   now=now.Date.AddHours(23).AddMinutes(46);
   Check(alert.Notices(config,now,"").Any(s=>s.Contains("结束")),"结束前提醒");
   now=now.AddMinutes(13);
   Check(alert.Notices(config,now,"").Any(s=>s.Contains("汇总")),"当日汇总");
   LocalActivity.Remove(a.Id);
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)==null&&!File.ReadAllText(Store.FilePath("activity.json")).Contains(key),"删除账号同时移除独立状态");
   now=now.Date.AddDays(1).AddHours(20);
   LocalActivity.Observe(key,"检查连接",now,"NO_SESSION");
   LocalActivity.Observe(key,"手动签到",now,"AMBIGUOUS");
   Check(LocalActivity.Today(a).Login.Contains("需登录"),"不明确的响应不能证明重新登录");
   LocalActivity.Observe(key,"手动签到",now,"SUBMITTED");
   var file=Store.FilePath("activity.json");
   var good=File.ReadAllText(file);
   foreach(var altered in new[]{good.Replace("2026-12-20 20:00:00","2026-12-19 20:00:00"),good.Replace("2026-12-20 20:00:00","2026-12-20 21:00:00"),
    good.Replace("\"At\":\"20:00:00\"","\"At\":\"19:55:00\""),good.Replace("\"Started\":\"2026-12-20 20:00:00\"","\"Started\":\"2026-12-20 20:01:00\"")}){
    File.WriteAllText(file,altered);LocalActivity.Reload();var value=LocalActivity.Today(a);
    Check(altered!=good&&(value==null||!value.Confirmed),"日期键、起止时间和结果时间必须吻合");
   }
   File.WriteAllText(file,good);LocalActivity.Reload();
   Check(LocalActivity.Today(a).Confirmed,"正确结果保留");
   bool noticed=false;
   using(var held=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
    try{LocalActivity.Remove(a.Id);}catch(IOException){noticed=true;}catch(UnauthorizedAccessException){noticed=true;}
   }
   Check(noticed,"磁盘删除失败应由清理队列重试");
   LocalActivity.Remove(a.Id);LocalActivity.Reload();
   Check(LocalActivity.Today(a)==null,"重试成功后不能读回残留结果");
   LocalActivity.Observe(key,"自动签到",now,"SUBMITTED");
   LocalActivity.Observe(LocalActivity.Key(b),"自动签到",now,"ALREADY_TODAY");
   LocalActivity.Reload();noticed=false;
   using(var held=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    try{LocalActivity.Remove(a.Id);}catch(IOException){noticed=true;}catch(UnauthorizedAccessException){noticed=true;}
   }
   LocalActivity.Remove(a.Id);LocalActivity.Reload();
   Check(noticed&&LocalActivity.Today(a)==null&&LocalActivity.Today(b)!=null&&LocalActivity.Today(b).Confirmed,"首次读取被独占时也不能误删其他账号的结果");
   LocalActivity.Reload();
   using(var held=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    LocalActivity.Observe(key,"手动签到",now,"SUBMIT_PENDING");
    Check(LocalActivity.Today(a).Code=="UNKNOWN","暂不可读时不猜测结果");
   }
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="SUBMIT_PENDING"&&LocalActivity.Today(b).Confirmed,"收到结果时首次读取被锁，重载合并未决记录且保留其他账号");
   LocalActivity.Reload();
   Check(LocalActivity.Today(a).Code=="SUBMIT_PENDING","合并后的未决结果已经持久化");
   var prior=File.ReadAllText(file);
   File.WriteAllText(file,prior.Replace("SUBMIT_PENDING","FUTURE_STATUS"));LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="UNKNOWN"&&LocalActivity.Today(a).NeedsAttention,"未知结果不能回到成功账本");
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&!LocalActivity.Today(a).Confirmed&&LocalActivity.Today(b).Confirmed,"未知占位持久化且不影响其他账号");
   using(var held=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
    LocalActivity.Observe(key,"自动签到",now,"PROCESSING");
   }
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="PROCESSING"&&LocalActivity.Today(b).Confirmed,"写入期间被锁也能从未决记录恢复");
   LocalActivity.Remove(a.Id);LocalActivity.Reload();
   Check(LocalActivity.Today(a)==null&&LocalActivity.Today(b).Confirmed,"清理任务不会复活未决结果");
   var recovery=Store.FilePath("activity-pending.json");
   LocalActivity.Reload();
   using(var held=new FileStream(recovery,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    LocalActivity.Observe(key,"自动签到",now,"SUBMIT_PENDING");
   }
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="SUBMIT_PENDING","只有暂存被锁时主文件可写，立即重启保留回执");
   LocalActivity.Reload();
   Check(LocalActivity.Today(a).Code=="SUBMIT_PENDING"&&LocalActivity.Today(b).Confirmed,"暂存文件恢复后合并且不影响其他账号");
   LocalActivity.Remove(a.Id);
   LocalActivity.Reload();
   using(var held=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    LocalActivity.Observe(key,"自动签到",now,"SUBMITTED");
   }
   LocalActivity.Reload();
   using(var held=new FileStream(recovery,FileMode.Open,FileAccess.Read,FileShare.Read)){
    LocalActivity.Observe(key,"自动签到",now,"SUBMIT_PENDING");
   }
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="SUBMIT_PENDING"&&LocalActivity.Today(b).Confirmed,"清空暂存失败时重启不能用旧成功覆盖新回执");
   LocalActivity.Remove(a.Id);LocalActivity.Reload();
   Check(LocalActivity.Today(a)==null,"清理已经消费的残留暂存");
   LocalActivity.Reload();
   using(var held=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    LocalActivity.Observe(key,"自动签到",now,"SUBMITTED");
   }
   LocalActivity.Reload();
   using(var held=new FileStream(recovery,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    LocalActivity.Observe(key,"自动签到",now,"PROCESSING");
   }
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&!LocalActivity.Today(a).Confirmed&&LocalActivity.Today(b).Confirmed,"交替独占两个文件不能把旧暂存当成最新成功");
   LocalActivity.Remove(a.Id);LocalActivity.Reload();
   foreach(bool damaged in new[]{false,true}){
    using(var held=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
     LocalActivity.Observe(key,"自动签到",now,"SUBMITTED");
    }
    LocalActivity.Reload();
    using(var held=new FileStream(recovery,FileMode.Open,FileAccess.Read,FileShare.Read)){
     if(!damaged){
      using(var main=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
       LocalActivity.Observe(key,"自动签到",now,"SUBMIT_PENDING");
      }
     }
     LocalActivity.Observe(key,"自动签到",now,"PROCESSING");
    }
    var saved=File.ReadAllText(file);
    Check(saved.Contains("PROCESSING"),"主文件已写入新回执");
    if(damaged)File.WriteAllText(file,saved.Replace("PROCESSING","FUTURE_STATUS"));
    for(int round=0;round<2;round++){
     LocalActivity.Reload();
     var result=LocalActivity.Today(a);
     Check(result!=null&&result.Code==(damaged?"UNKNOWN":"PROCESSING")&&LocalActivity.Today(b).Confirmed,
      damaged?"未知新状态不得重放已消费的陈旧成功":"写入暂存失败后不能提前标记新收据");
    }
    LocalActivity.Remove(a.Id);LocalActivity.Reload();
   }
   LocalActivity.Observe(key,"自动签到",now,"SUBMIT_PENDING");
   using(var held=new FileStream(recovery,FileMode.Open,FileAccess.Read,FileShare.Read)){
    using(var main=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
     LocalActivity.Observe(key,"自动签到",now,"SUBMITTED");
    }
    LocalActivity.Observe(key,"自动签到",now,"PROCESSING");
   }
   using(var main=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
    LocalActivity.Observe(LocalActivity.Key(b),"自动签到",now,"SUBMIT_PENDING");
   }
   LocalActivity.Reload();
   Check(LocalActivity.Today(a).Code=="PROCESSING"&&LocalActivity.Today(b).Code=="SUBMIT_PENDING","暂存其他账号不能写回此前未成功暂存的旧回执");
   LocalActivity.Remove(a.Id);LocalActivity.Reload();
   foreach(var readMode in new[]{FileShare.Read,FileShare.None}){
    using(var main=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
     LocalActivity.Observe(key,"自动签到",now,"SUBMITTED");
    }
    LocalActivity.Reload();
    using(var main=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    using(var held=new FileStream(recovery,FileMode.Open,FileAccess.Read,readMode)){
     LocalActivity.Observe(key,"自动签到",now,"SUBMIT_PENDING");
    }
    using(var held=new FileStream(recovery,FileMode.Open,FileAccess.Read,FileShare.Read)){
     LocalActivity.Observe(key,"自动签到",now,"PROCESSING");
    }
    LocalActivity.Reload();
    Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="PROCESSING","冷启动后未写入的结果不可占用已消费的磁盘收据 "+readMode);
    LocalActivity.Remove(a.Id);LocalActivity.Reload();
   }
   var future=now.AddDays(1);
   LocalActivity.Observe(key,"手动签到",future,"SUBMITTED");
   LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="UNKNOWN"&&!LocalActivity.Today(a).Confirmed&&LocalActivity.Today(a).Text.Contains("核对"),"跨日期回拨时保留未知记录");
   now=future;LocalActivity.Reload();
   Check(LocalActivity.Today(a)!=null&&LocalActivity.Today(a).Code=="UNKNOWN"&&!LocalActivity.Today(a).Confirmed,"发起日期也要保留未知记录");
   Console.WriteLine("ActivityTests: "+checks+" checks passed");
  }finally{Store.Clock=null;LocalActivity.Reload();}
 }
}
}
