using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
namespace FzuAttendance {
internal static class DashboardPlatformTests {
 static int checks;
 static void Check(bool value,string message){if(!value)throw new Exception("联动界面："+message);checks++;}
 static void Click(Dashboard view,string name){view.Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
 internal static void Run(string root){
  checks=0;
  var previous=Store.Clock;
  Store.SetTestRoot(root);
  var now=new DateTime(2026,12,26,23,58,0);
  Store.Clock=()=>now;
  var a=new Account{Label="虚构一",ApiAccount="fixture-0001",Enabled=true};
  var b=new Account{Label="虚构二",ApiAccount="fixture-0002",HeldDates=new[]{"2026-12-27"}};
  var c=new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id};
  Store.Save(c);
  var view=new Dashboard(c);
  try{
   view.Persist=Store.Save;
   view.Ask=delegate{return MessageBoxResult.Yes;};
   view.Find<TextBox>("AccountLabel").Text="草稿";
   a.Time="22:50";Store.Save(c);view.PlanChanged();
   Check(view.HasEdits&&view.Find<TextBox>("AccountLabel").Text=="草稿","同步期间保留草稿");
   Click(view,"SaveAccount");
   Check(!view.HasEdits&&a.Label=="草稿"&&a.Time=="22:50","只改备注时不覆盖已同步的时间");
   view.Find<TextBox>("MinutePicker").Text="42";
   a.Time="22:49";Store.Save(c);view.PlanChanged();
   view.Ask=delegate{return MessageBoxResult.No;};Click(view,"SaveAccount");
   Check(a.Time=="22:49"&&view.HasEdits,"同字段冲突拒绝覆盖，保留草稿");
   view.Ask=delegate{return MessageBoxResult.Yes;};Click(view,"SaveAccount");
   Check(a.Time=="22:42"&&!view.HasEdits,"确认后明确保存时间");
   view.Find<ListBox>("AccountsList").SelectedIndex=1;
   var enabled=view.Find<CheckBox>("AutoEnabled");
   enabled.IsChecked=true;enabled.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
   string prompt="";
   view.Ask=(message,style)=>{prompt=message;return MessageBoxResult.No;};Click(view,"SaveAccount");
   Check(!b.Enabled&&b.HeldDates!=null&&prompt.Contains("每天")&&prompt.Contains("2026-12-27"),"日期保护需要明确确认");
   view.Ask=delegate{return MessageBoxResult.Yes;};Click(view,"SaveAccount");
   Check(b.Enabled&&Store.Read().Accounts[1].HeldDates==null,"确认每日后清除保留状态");
   Store.Record(b,now,"success");
   LocalActivity.Observe(LocalActivity.Key(b),"手动签到",now,"SUBMIT_PENDING");view.RefreshCalendar();
   Check(view.Find<TextBlock>("CurrentAccountSuccess").Visibility!=Visibility.Visible&&view.Find<TextBlock>("TodayState").Text.Contains("处理中"),"处理中不能冒充已签到");
   now=now.AddMinutes(-1);LocalActivity.Reload();view.RefreshCalendar();
   Check(view.Find<TextBlock>("CurrentAccountSuccess").Visibility!=Visibility.Visible&&view.Find<TextBlock>("TodayState").Text.Contains("待核对"),"时间回拨后未知状态不能被成功账本覆盖");
   now=now.AddMinutes(1);LocalActivity.Reload();view.RefreshCalendar();
   Check(view.Find<TextBlock>("TodayState").Text.Contains("处理中"),"时间恢复后保留此前的处理中状态");
   LocalActivity.Reload();
   using(var held=new FileStream(Store.FilePath("activity.json"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    view.RefreshCalendar();
    Check(view.Find<TextBlock>("CurrentAccountSuccess").Visibility!=Visibility.Visible&&view.Find<TextBlock>("TodayState").Text.Contains("待核对"),"本机结果无法读取不能采用成功账本");
    Check(new ActivityAlerts().Notices(c,now.AddMinutes(1),"").Any(x=>x.Contains("已确认 0")),"本机结果无法读取不计为已确认");
   }
   view.RefreshCalendar();
   Check(view.Find<TextBlock>("TodayState").Text.Contains("处理中"),"读取恢复后重新展示真实结果");
   LocalActivity.Remove(b.Id);LocalActivity.Reload();
   using(var held=new FileStream(Store.FilePath("activity.json"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    LocalActivity.Observe(LocalActivity.Key(b),"手动签到",now,"SUBMIT_PENDING");
   }
   view.RefreshCalendar();
   Check(view.Find<TextBlock>("CurrentAccountSuccess").Visibility!=Visibility.Visible&&view.Find<TextBlock>("TodayState").Text.Contains("处理中"),"收到响应时被锁不能丢失待确认状态");
   var started=now;now=now.AddMinutes(-1);
   LocalActivity.Observe(LocalActivity.Key(b),"手动签到",started,"SUBMIT_PENDING");view.RefreshCalendar();
   Check(view.Find<TextBlock>("CurrentAccountSuccess").Visibility!=Visibility.Visible&&view.Find<TextBlock>("TodayState").Text.Contains("待核对"),"请求过程中回拨时钟不采用成功账本");
   now=started;LocalActivity.Reload();view.RefreshCalendar();
   Check(view.Find<TextBlock>("CurrentAccountSuccess").Visibility!=Visibility.Visible&&view.Find<TextBlock>("TodayState").Text.Contains("待核对"),"倒序结果在时钟恢复和重载后仍待核对");
   LocalActivity.Observe(LocalActivity.Key(b),"检查连接",now,"PROBE_OK");view.RefreshCalendar();
   Check(view.Find<TextBlock>("PlanState").Text.Contains("冷却")&&view.Find<TextBlock>("PlanState").Text.Contains("00:03"),"检查连接冷却与跨日提示");
   now=now.AddSeconds(7);view.RefreshCalendar();
   Check(view.Find<TextBlock>("PlanState").Text.Contains("04:53")&&view.Find<TextBlock>("CalendarNotice").Text.Contains("次日"),"冷却按秒倒数，跨午夜不可承诺今晚再次执行");
   now=now.AddMinutes(3);LocalActivity.Observe(LocalActivity.Key(b),"手动签到",now.AddMinutes(-3),"SUBMITTED");view.RefreshCalendar();
   Check(view.Find<TextBlock>("TodayState").Text.Contains("跨日")&&view.Find<TextBlock>("CurrentAccountSuccess").Visibility!=Visibility.Visible,"跨日需要核对");
   view.LoadCloud(true,"https://service.invalid","test",true);
   view.CloudStatus("计划冲突",true);string sent="";
   view.SyncCloud=s=>sent=s;
   view.PreviewCloud=choice=>Task.FromResult("云端默认时间 22:25");
   view.Ask=(message,style)=>MessageBoxResult.No;
   Click(view,"UseRemotePlan");
   Check(sent=="","取消云端计划预览不执行同步");
   view.Ask=(message,style)=>{prompt=message;return MessageBoxResult.Yes;};
   Click(view,"UseRemotePlan");
   Check(sent=="remote"&&prompt.Contains("22:25"),"要求预览后再应用");
   view.PreviewCloud=choice=>Task.FromResult<string>(null);Click(view,"UseLocalPlan");
   Check(sent=="remote","没有预览时不覆盖");
   Check(view.Find<CheckBox>("NoticeToggle").IsChecked==true,"系统通知默认启用");
   view.Find<CheckBox>("NoticeToggle").IsChecked=false;
   view.Find<CheckBox>("NoticeToggle").RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
   Check(!view.NotificationsEnabled&&!ActivityAlerts.LoadEnabled(),"关闭提醒并保留选择");
   var scoped=new Account{Label="指定日期",ApiAccount="demo-0003",Enabled=true};
   scoped.Plans["2026-12-29"]="22:12";
   var planned=new Config{Accounts=new List<Account>{scoped},SelectedId=scoped.Id,
    Cloud=new CloudBinding{Revision=1,Url="https://service.invalid",Device="test",Scope=new Dictionary<string,string[]>{{scoped.Id,new[]{"2026-12-29"}}}}};
   now=new DateTime(2026,12,27,23,46,0);
   var pending=new Dashboard(planned);
   try{
    Check(pending.Find<TextBlock>("PlanState").Text.Contains("等待云端"),"月历不预告范围未确认的执行");
    Check(new ActivityAlerts().Notices(planned,now,"").Count==0,"没有已确认安排时不催签");
    var known=planned.Cloud.Scope;planned.Cloud.Scope=null;pending.RefreshCalendar();
    Check(pending.Find<TextBlock>("PlanState").Text.Contains("范围未知")&&new ActivityAlerts().Notices(planned,now,"").Count==0,"旧后台缺少范围时月历和提醒不猜测");
    planned.Cloud.Scope=known;
    int unbound=0;
    pending.LoadCloud(true,planned.Cloud.Url,planned.Cloud.Device,true);
    pending.SaveCloud=delegate{unbound++;};
    pending.Ask=delegate{planned.Cloud.Scope.Clear();pending.PlanChanged();return MessageBoxResult.Yes;};
    pending.Find<CheckBox>("CloudEnabled").IsChecked=false;Click(pending,"SaveCloudSettings");
    Check(unbound==0,"解绑确认期间计划范围变化，旧确认不能执行");
   }finally{pending.Ask=delegate{return MessageBoxResult.No;};pending.Close();}
   Console.WriteLine("DashboardPlatformTests: "+checks+" checks passed");
  }finally{view.Ask=delegate{return MessageBoxResult.No;};view.Close();Store.Clock=previous;Store.SetTestRoot(null);}
 }
}
}
