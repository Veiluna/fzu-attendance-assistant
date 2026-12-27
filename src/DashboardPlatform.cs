using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FzuAttendance {
internal partial class Dashboard {
 internal Func<string,Task<string>> PreviewCloud;
 internal Func<bool,bool> SaveReports;
 internal bool NotificationsEnabled {get;private set;}
 bool previewing;
 bool editedEnabled;
 string editedTime;
 string lastNotice,lastPause;
 int seenGeneration=-1;
 DateTime nextView;
 sealed class HistoryView {
  internal DateTime Changed,Until;
  internal long Size;
  internal Dictionary<string,string> History;
 }
 readonly Dictionary<string,HistoryView> historyCache=new Dictionary<string,HistoryView>();
 // UI only. The engine continues to use the original Store.History for every decision.
 Dictionary<string,string> ReadView(Account a){
  var path=Store.ViewHistoryFile(a);
  var file=new FileInfo(path);
  var now=DateTime.UtcNow;
  var changed=file.Exists?file.LastWriteTimeUtc:DateTime.MinValue;
  long length=file.Exists?file.Length:-1;
  HistoryView cached;
  if(historyCache.TryGetValue(path,out cached)&&cached.Size==length&&cached.Changed==changed&&
     now<cached.Until&&cached.Until<=now.AddMinutes(1))return cached.History;
  var data=Store.History(a);
  if(historyCache.Count>Math.Max(100,config.Accounts.Count*2))historyCache.Clear();
  historyCache[path]=new HistoryView{Size=length,Changed=changed,Until=now.AddSeconds(30),History=data};
  return data;
 }
 void SetupPlatform(){
  ReadHistory=ReadView;
  var alerts=Find<CheckBox>("NoticeToggle");
  alerts.IsChecked=NotificationsEnabled=ActivityAlerts.LoadEnabled();
  alerts.Click+=delegate{
   bool enabled=alerts.IsChecked==true;
   try{
    ActivityAlerts.SaveEnabled(enabled);NotificationsEnabled=enabled;
    RefreshStatus(enabled?"已开启 Windows 提醒。":"已关闭 Windows 提醒。");
   }catch{alerts.IsChecked=NotificationsEnabled;RefreshStatus("提醒设置未保存，请检查文件权限。");}
  };
  var reports=Find<CheckBox>("ShareReports");
  reports.Click+=delegate{
   bool enabled=reports.IsChecked==true;
   var old=config.Cloud;
   reports.IsChecked=old!=null&&old.ShareReports==true;
   if(old==null||!canShareLabels||SaveReports==null||HasEdits||enabled==reports.IsChecked)return;
   if(enabled&&Ask("允许本设备的后台管理员查看今天的签到结果？\n\n将发送云端已知的账号标识、北京时间及结果类别，不发送完整账号、密码、位置或日志。旧结果跨日失效。关闭后将请求清除。",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
   if(config.Cloud!=old||HasEdits||!canShareLabels){ReportStatus("设置已变化，请重新核对。");return;}
   if(SaveReports(enabled))reports.IsChecked=enabled;
   else ReportStatus("未保存结果共享设置，请检查设备和本机配置。");
  };
 }
 internal void ReportStatus(string message){
  var label=Find<TextBlock>("ReportMessage");
  if(config.Cloud!=null)Find<CheckBox>("ShareReports").IsChecked=config.Cloud.ShareReports==true;
  label.Text=message;label.Visibility=String.IsNullOrEmpty(message)?Visibility.Collapsed:Visibility.Visible;
 }
 void LoadReports(){
  var binding=config.Cloud;
  bool enabled=binding!=null&&binding.ShareReports==true;
  Find<CheckBox>("ShareReports").IsChecked=enabled;
  ReportStatus(binding!=null&&binding.ReportConsentRequired?"共享记录已变化，已停止上报。如需继续请重新授权。":
   binding!=null&&binding.ReportsPending?(enabled?"等待同步今天的结果。":"已停止共享，云端旧结果待清除。"):enabled?"已授权共享今天的结果。":"");
 }
 void PlanHint(Account a){
  var hint=Find<TextBlock>("ScheduleHint");
  string[] dates;
  if(a==null)hint.Text="每个账号独立设置，暂停后仍可手动签到。";
  else if(a.HeldDates!=null)
   hint.Text="已暂停，原日期范围待确认。"+(a.HeldDates.Length>0?"保留 "+String.Join("、",a.HeldDates.Take(3))+(a.HeldDates.Length>3?" 等 "+a.HeldDates.Length+" 天。":"。"):"")+"在本机开启将改为每天执行。";
  else if(config.Cloud!=null&&config.Cloud.Scope!=null&&config.Cloud.Scope.TryGetValue(a.Id,out dates))
   hint.Text="仅在指定日期启用，共 "+dates.Length+" 天。开关显示今天的状态，修改将取消日期限制。";
  else if(config.Cloud!=null&&config.Cloud.Scope==null&&config.Cloud.Revision>0)
   hint.Text="后台未提供日期范围，修改开关前请先核对云端计划。";
  else hint.Text="每个账号独立设置，暂停后仍可手动签到。";
 }
 void BeginPlanEdit(Account a){
  editedTime=a==null?"21:05":a.Time;
  editedEnabled=a!=null&&a.Enabled;
  PlanHint(a);
 }
 bool MergeEdits(Account original,Account updated){
  if(original==null)return true;
  var warnings=new List<string>();
  // Do not let an unrelated field edit undo the latest committed schedule.
  if(updated.Time==editedTime)updated.Time=original.Time;
  else if(original.Time!=editedTime&&original.Time!=updated.Time)
   warnings.Add("默认时间已从 "+editedTime+" 更新为 "+original.Time+"。确定用草稿中的 "+updated.Time+" 覆盖？");
  if(updated.Enabled==editedEnabled)updated.Enabled=original.Enabled;
  string[] dates;
  if(updated.Enabled&&original.HeldDates!=null){
   var held=original.HeldDates;
   warnings.Add("原安排"+(held.Length==0?"的日期范围未知":"仅限 "+String.Join("、",held.Take(8))+(held.Length>8?" 等 "+held.Length+" 天":""))+
    "。现在开启将改成每天自动签到，日期例外仍生效。确定继续？");
   updated.HeldDates=null;
  }else if(updated.Enabled!=original.Enabled&&config.Cloud!=null&&config.Cloud.Revision>0&&
     (config.Cloud.Scope==null||config.Cloud.Scope.TryGetValue(original.Id,out dates))){
   warnings.Add("本次切换会取消可能存在的指定日期限制，改为"+(updated.Enabled?"每天自动签到":"完全暂停")+"。要保留限制请到云端修改。确定继续？");
  }
  if(warnings.Count==0)return true;
  var version=Store.Json.Serialize(config);
  if(Ask(String.Join("\n\n",warnings),MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return false;
  if(Busy()||Selected!=original||!Store.SameSnapshot(version,config)){
   RefreshStatus("确认期间计划已变化，草稿仍保留，请再核对一次。");return false;
  }
  return true;
 }
 internal void RefreshActivity(){
  var now=Store.Now();
  string pause=PauseReason();
  if(!IsVisible)return;
  if(seenGeneration!=LocalActivity.Generation||now.Date!=calendarDay){
   RefreshCalendar();return;
  }
  UpdateCountdowns(now);
  if(now<nextView&&nextView<=now.AddSeconds(10)&&pause==lastPause){
   if(Find<TextBlock>("PlanState").Text.StartsWith("冷却",StringComparison.Ordinal))RefreshPlanSummary(now);
   return;
  }
  lastPause=pause;nextView=now.AddSeconds(5);
  RefreshPlanSummary(now);
  RefreshOverview();
 }
 void RefreshPlanSummary(DateTime now){
  var a=Selected;
  var detail=LocalActivity.Today(a);
  string at=a==null?null:Rules.PlanTime(a,now);
  string message=!config.AutomationEnabled?"全部自动签到已暂停":a==null?"账号设置相互独立":
   a.HeldDates!=null?"暂停 · 待确认日期":!a.Enabled?"自动签到已暂停 · "+a.Time:
   at==null?"今日跳过自动签到":"今日自动签到 · "+at;
  string pause=PauseReason();
  bool awaiting=CloudSync.ScopeUnconfirmed(config,a,now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),CloudSync.PendingPlan(config));
  bool unknown=a!=null&&a.HeldDates==null&&BackupEntry.NeedsReview(config,a);
  if(unknown){message="日期范围未知";pause="请先确认设备已同步到支持指定日期的后台。";}
  else if(awaiting&&config.AutomationEnabled){message="等待云端确认日期";pause="已保存的日期和当前开关仍需云端确认，暂不能确定下一次执行时间。";}
  if(!unknown&&!awaiting&&a!=null&&a.Enabled&&config.AutomationEnabled&&pause.Length>0)message="自动暂缓 · 请核对云端";
  if(!unknown&&!awaiting&&detail!=null&&detail.NextRetry.Length>0)message="冷却 "+ActivityInfo.Remaining(detail.RetryAt,now)+" · 至 "+detail.NextRetry;
  var plan=Find<TextBlock>("PlanState");plan.Text=message;plan.ToolTip=pause.Length>0?pause:message;
  bool close=now.Hour==23&&now.Minute>=55;
  string risk=close?"临近午夜。跨日返回可能影响次日记录，请核对两天状态。":"";
  if(detail!=null&&detail.CrossDay)risk="上次操作跨日返回。请核对发起日和返回日的记录，次日自动执行可能受影响。";
  if(detail!=null&&detail.NextRetry.Length>0){
   DateTime until=detail.RetryAt;
   if(risk.Length>0)risk+=" ";
   if(until.Date>now.Date)risk+="冷却持续到次日 "+detail.NextRetry+"，今晚没有后续自动尝试时段。";
   else if(config.AutomationEnabled&&a.Enabled&&Rules.ValidTime(at)&&!detail.Confirmed&&pause.Length==0){
    var due=now.Date.Add(TimeSpan.ParseExact(at,"hh\\:mm",CultureInfo.InvariantCulture));
    if(due<until)due=until;
    risk+="预计最早 "+due.ToString("HH:mm:ss",CultureInfo.InvariantCulture)+" 再次自动检查，仍需满足当日执行条件。";
   }else risk+="本次冷却到 "+detail.NextRetry+"。";
  }
  if(pause.Length>0&&config.AutomationEnabled&&a!=null&&(a.Enabled||awaiting))risk+=(risk.Length==0?"":" ")+pause;
  var notice=Find<TextBlock>("CalendarNotice");
  if(risk!=lastNotice){notice.Text=risk;notice.Visibility=risk.Length==0?Visibility.Collapsed:Visibility.Visible;lastNotice=risk;}
  Find<Button>("Probe").ToolTip="检查连接会让该账号的下一次自动尝试至少推迟 5 分钟。"+(close?"临近午夜，今天可能没有再次尝试的机会。":"");
 }
 static string DetailColor(ActivityInfo info){
  if(info.Confirmed)return "success";
  if(!info.CrossDay&&(info.Code=="FAILED"||info.Code=="AUTH_REQUIRED"||info.Code=="ENDED"||info.Code=="CHECK_FAILED"||info.Code=="PREPARE_ERROR"))return "failed";
  return "attention";
 }
 static string DescribeResult(ActivityInfo info){
  return info.Text+(info.At.Length==0||info.Code=="RUNNING"?"":" · "+info.At);
 }
 MessageBoxResult PlanDialog(string prompt){
  if(!IsVisible||Ask!=Confirm)return Ask(prompt,MessageBoxButton.YesNo);
  var window=new Window{Owner=this,Title="核对两端计划",Width=Math.Min(650,Math.Max(380,ActualWidth-80)),
   Height=Math.Min(580,Math.Max(350,ActualHeight-60)),WindowStartupLocation=WindowStartupLocation.CenterOwner,
   MinWidth=340,MinHeight=290,ShowInTaskbar=false,Background=Brushes.White};
  var content=new DockPanel{Margin=new Thickness(20)};
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};
  var cancel=new Button{Content="取消",IsCancel=true,MinWidth=86,Padding=new Thickness(12,7,12,7)};
  var confirm=new Button{Content="确认覆盖",MinWidth=104,Margin=new Thickness(10,0,0,0),Padding=cancel.Padding};
  confirm.Click+=delegate{window.DialogResult=true;};
  buttons.Children.Add(cancel);buttons.Children.Add(confirm);
  DockPanel.SetDock(buttons,Dock.Bottom);content.Children.Add(buttons);
  content.Children.Add(new TextBox{Text=prompt,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
   Background=Brushes.White,Foreground=Brushes.DarkSlateGray,FontSize=15,Padding=new Thickness(12),IsUndoEnabled=false});
  window.Content=content;window.Loaded+=delegate{cancel.Focus();};
  return window.ShowDialog()==true?MessageBoxResult.Yes:MessageBoxResult.No;
 }
 async void RequestCloud(string mode){
  if(!cloudEnabled||!cloudHasToken||HasEdits||SyncCloud==null||Busy()||previewing)return;
  if(mode!="normal"){
   if(!cloudConflict)return;
   int version=cloudStatusVersion,editor=cloudEditVersion;
   string before=Store.Json.Serialize(config);
   var today=Store.Now().Date;
   previewing=true;RefreshCloudActions();
   try{
    var prompt=PreviewCloud==null?(mode=="local"?"使用本机计划覆盖云端计划？":"使用云端计划覆盖本机计划？")+
     "\n会替换开关、默认时间和日期安排，保留本机账号及凭据。":await PreviewCloud(mode);
    if(String.IsNullOrEmpty(prompt)||version!=cloudStatusVersion||editor!=cloudEditVersion||HasEdits||Busy())return;
    if(PlanDialog(prompt)!=MessageBoxResult.Yes)return;
    if(version!=cloudStatusVersion||editor!=cloudEditVersion||HasEdits||Busy()||today!=Store.Now().Date||!Store.SameSnapshot(before,config)){
     RefreshStatus("计划或设置已变化，未覆盖任何一方，请重新核对。");return;
    }
   }catch{CloudStatus("预览未完成，未覆盖任何一方。请检查网络和后台版本。",true);return;}
   finally{previewing=false;RefreshCloudActions();}
  }
  try{SyncCloud(mode);}catch{CloudStatus("同步失败，请稍后重试。",cloudConflict);}
 }
}
internal static partial class Store {
 internal static string ViewHistoryFile(Account a){return HistoryPath(a);}
}
}
