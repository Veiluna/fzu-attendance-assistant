using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FzuAttendance {
internal partial class Dashboard {
 readonly DispatcherTimer logTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(600)};
 readonly Queue<LogRow> recentLogs=new Queue<LogRow>();
 readonly LogPreferences logPreferences=LogPreferences.Load();
 readonly Dictionary<string,string> logAccounts=new Dictionary<string,string>();
 LogRow[] operations=new LogRow[0];
 bool logPaused,changingAccounts;
 LogBatch deferredLogs;
 ObservableCollection<LogRow> shownLogs=new ObservableCollection<LogRow>();
 ListBox logList;
 LogCursor logCursor;
 bool readingLogs,followLogs=true,logReadError;
 int unseenLogs;
 internal Action<string> CopyLogText=Clipboard.SetText;

 void SetupLogs(){
  logList=Find<ListBox>("LogRows");
  logList.ItemsSource=shownLogs;
  logList.IsVisibleChanged+=delegate{
   if(logList.IsVisible){logTimer.Start();PopulateLogDates();}
   else{logTimer.Stop();SetLogPause(false);ResetLogs();}
  };
  Closed+=delegate{logTimer.Stop();if(logCursor!=null)logCursor.Cancelled=true;};
  logTimer.Tick+=delegate{
   if(logDay!=Store.Now().Date)PopulateLogDates();
   else ReadLogs();
  };
  logList.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(LogScrolled));
  logList.SelectionChanged+=delegate{UpdateLogSummary();};
  logList.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
   if(e.Key==Key.C&&Keyboard.Modifiers==ModifierKeys.Control){CopyLogs();e.Handled=true;}
  };
  Find<TextBox>("LogSearch").TextChanged+=delegate{FilterLogs();};
  var levels=Find<ListBox>("LogLevel");
  levels.SelectedItem=levels.Items.Cast<ListBoxItem>().First(item=>((string)item.Tag??"")==logPreferences.Level);
  levels.SelectionChanged+=delegate{
   var item=levels.SelectedItem as ListBoxItem;
   if(item==null)return;
   logPreferences.Level=(string)item.Tag??"";
   SaveLogPreferences();FilterLogs();
  };
  var days=Find<ComboBox>("LogRetention");
  days.SelectedIndex=Array.IndexOf(new[]{7,14,30},logPreferences.Days);
  days.SelectionChanged+=delegate{
   if(days.SelectedIndex<0)return;
   logPreferences.Days=new[]{7,14,30}[days.SelectedIndex];
   SaveLogPreferences();PopulateLogDates();
  };
  var issues=Find<CheckBox>("LogIssues");
  issues.IsChecked=logPreferences.Issues;
  RoutedEventHandler updateIssues=delegate{
   logPreferences.Issues=issues.IsChecked==true;SaveLogPreferences();FilterLogs();
  };
  issues.Checked+=updateIssues;issues.Unchecked+=updateIssues;
  var byAccount=Find<ComboBox>("LogAccount");
  byAccount.SelectionChanged+=delegate{
   if(changingAccounts||byAccount.SelectedItem==null)return;
   logPreferences.Account=((KeyValuePair<string,string>)byAccount.SelectedItem).Key;SaveLogPreferences();FilterLogs();
  };
  UpdateLogAccounts();
  Hook("RefreshLogs",PopulateLogDates);
  Hook("PauseLogs",delegate{SetLogPause(!logPaused);});
  Hook("ExportLogs",ExportLogs);
  Hook("CopyLogs",CopyLogs);
  Hook("FollowLogs",delegate{SetLogFollow(!followLogs);});
 }

 void SaveLogPreferences(){
  try{logPreferences.Save();}
  catch{RefreshStatus("日志偏好未保存。本次仅调整显示，文件仍按原设置保留。");}
 }
 void UpdateLogAccounts(){
  var box=Find<ComboBox>("LogAccount");
  string selected=box.SelectedValue as string??logPreferences.Account;
  var keys=operations.Select(row=>row.Key).Concat(logAccounts.Keys).Concat(new[]{selected})
   .Where(k=>k!=""&&k!="*").Distinct().OrderBy(k=>k,StringComparer.Ordinal);
  var choices=new List<KeyValuePair<string,string>>{new KeyValuePair<string,string>("*","全部账号")};
  foreach(string key in keys){
   string name;
   choices.Add(new KeyValuePair<string,string>(key,logAccounts.TryGetValue(key,out name)?name:key));
  }
  choices.Add(new KeyValuePair<string,string>("","无标识 / 系统"));
  if(box.Items.Cast<KeyValuePair<string,string>>().SequenceEqual(choices))return;
  changingAccounts=true;
  try{
   box.ItemsSource=choices;
   box.SelectedValue=selected;
  }finally{changingAccounts=false;}
 }
 async void ExportLogs(){
  var button=Find<Button>("ExportLogs");
  button.IsEnabled=false;
  try{
   var now=Store.Now();int days=logPreferences.Days;
   var dialog=new Microsoft.Win32.SaveFileDialog{
    Title="导出最近 "+days+" 天所有账号的匿名事件（请使用新文件名）",
    FileName="诊断-"+now.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+".zip",
    DefaultExt=".zip",Filter="ZIP 诊断包|*.zip",OverwritePrompt=false
   };
   if(dialog.ShowDialog(this)!=true)return;
   string target=dialog.FileName,source=Store.FilePath("运行日志.txt");
   int count=await Task.Run(()=>LogsDiagnostics.Export(source,target,now,days));
   RefreshStatus("已导出最近 "+days+" 天的 "+count+" 条匿名事件，不含账号、标识和日志正文。");
  }catch{RefreshStatus("诊断包未导出。请确认日志可读，并选择新的 ZIP 文件名。");}
  finally{button.IsEnabled=true;}
 }
 void SetLogPause(bool pause){
  logPaused=pause;
  Find<Button>("PauseLogs").Content=pause?"恢复刷新":"暂停刷新";
  Find<WrapPanel>("LogDates").IsEnabled=Find<Button>("RefreshLogs").IsEnabled=Find<ComboBox>("LogRetention").IsEnabled=!pause;
  if(pause)logTimer.Stop();
  else if(logList.IsVisible){
   logTimer.Start();
   if(logDay!=Store.Now().Date)PopulateLogDates();
   else{
    if(deferredLogs!=null)ApplyLogs(deferredLogs);
    deferredLogs=null;
    ReadLogs();
   }
  }
  UpdateLogSummary();
 }

 void ResetLogs(){
  if(logCursor!=null)logCursor.Cancelled=true;
  logCursor=logList.IsVisible?new LogCursor():null;
  readingLogs=logReadError=false;
  recentLogs.Clear();operations=new LogRow[0];shownLogs.Clear();deferredLogs=null;
  logAccounts.Clear();
  if(logList.IsVisible){
   for(int i=0;i<config.Accounts.Count;i++){
    string key=LocalActivity.Key(config.Accounts[i]);
    logAccounts[key]="序号 "+(i+1)+" · "+key;
   }
   UpdateLogAccounts();
  }
  followLogs=true;unseenLogs=0;
  ReadLogs();
  UpdateLogSummary();
 }
 void ReadLogs(){
  if(readingLogs||logPaused||logCursor==null)return;
  var cursor=logCursor;
  var date=selectedLogDate;
  var redact=LogRedactor();
  readingLogs=true;
  Task.Run(delegate{
   LogBatch batch=null;
   try{batch=cursor.Read(Store.FilePath("运行日志.txt"),date,redact);}
   catch(Exception){/* 保留上次成功的列表，下次轮询自动重试。 */}
   if(cursor.Cancelled)return;
   Dispatcher.BeginInvoke(new Action(delegate{
    if(cursor!=logCursor||cursor.Cancelled)return;
    readingLogs=false;logReadError=batch==null;
    if(batch!=null&&(batch.Reset||batch.Rows.Length>0)){
     // 暂停前发出的读取可能已推进游标。暂存这个批次，恢复时恰好消费一次。
     if(logPaused)deferredLogs=batch;
     else ApplyLogs(batch);
    }
    UpdateLogSummary();
   }));
  });
 }
 Func<LogRow,bool> LogFilter(){
  string query=Find<TextBox>("LogSearch").Text.Trim();
  var selected=Find<ListBox>("LogLevel").SelectedItem as ListBoxItem;
  string level=selected==null?null:(string)selected.Tag;
  var accounts=Find<ComboBox>("LogAccount");
  string key=accounts.SelectedItem==null?"*":((KeyValuePair<string,string>)accounts.SelectedItem).Key;
  bool issues=Find<CheckBox>("LogIssues").IsChecked==true;
  return row=>(key=="*"||row.Key==key)&&row.Steps.Any(step=>
   (level==null||step.Level==level)&&(!issues||step.Level=="WARN"||step.Level=="ERROR")&&
   step.Text.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
 }
 void FilterLogs(){
  shownLogs=new ObservableCollection<LogRow>(operations.Where(LogFilter()));
  logList.ItemsSource=shownLogs;
  SetLogFollow(true);
 }
 void ApplyLogs(LogBatch batch){
  if(batch.Reset)recentLogs.Clear();
  foreach(var row in batch.Rows){
   if(recentLogs.Count==LogCursor.Limit)recentLogs.Dequeue();
   recentLogs.Enqueue(row);
  }
  operations=LogRow.Group(recentLogs,operations);
  UpdateLogAccounts();
  if(batch.Reset){FilterLogs();return;}
  var desired=operations.Where(LogFilter()).ToArray();
  var keep=new HashSet<LogRow>(desired);
  var selected=new HashSet<string>(logList.SelectedItems.Cast<LogRow>().Where(r=>r.GroupKey!=null).Select(r=>r.GroupKey));
  // 未变的操作保留对象及相对顺序，增量到达时不重绑整张列表。
  for(int i=shownLogs.Count-1;i>=0;i--)if(!keep.Contains(shownLogs[i]))shownLogs.RemoveAt(i);
  var incoming=new HashSet<LogRow>(batch.Rows);
  int added=0;
  for(int i=0;i<desired.Length;i++){
   if(i<shownLogs.Count&&shownLogs[i]==desired[i])continue;
   shownLogs.Insert(i,desired[i]);
   if(selected.Contains(desired[i].GroupKey))logList.SelectedItems.Add(desired[i]);
   added+=desired[i].Steps.Count(incoming.Contains);
  }
  if(added==0)return;
  if(followLogs)SetLogFollow(true);
  else unseenLogs+=added;
 }

 void LogScrolled(object sender,ScrollChangedEventArgs e){
  if(e.VerticalChange==0||e.ExtentHeightChange!=0)return;
  bool bottom=e.VerticalOffset+e.ViewportHeight>=e.ExtentHeight;
  if(bottom==followLogs)return;
  if(bottom||e.VerticalChange<0)SetLogFollow(bottom);
 }
 void SetLogFollow(bool follow){
  followLogs=follow;unseenLogs=0;
  if(follow&&shownLogs.Count>0){
   logList.ApplyTemplate();
   var scroll=(ScrollViewer)logList.Template.FindName("LogScroll",logList);
   if(scroll!=null)scroll.ScrollToEnd();
  }
  UpdateLogSummary();
 }
 void UpdateLogSummary(){
  bool empty=shownLogs.Count==0;
  var placeholder=Find<TextBlock>("LogEmpty");
  placeholder.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
  placeholder.Text=logReadError?"暂时无法读取日志，正在重试。":recentLogs.Count>0?"没有符合条件的日志。":readingLogs?"正在读取日志…":"当日暂无运行记录。";
  Find<Button>("CopyLogs").IsEnabled=!empty;
  Find<Button>("CopyLogs").Content=logList.SelectedItems.Count==0?"复制结果":"复制选中";
  Find<Button>("FollowLogs").Content=followLogs?"暂停跟随":unseenLogs==0?"回到最新":"↓ "+unseenLogs+" 条新记录";
  string state=logPaused?"刷新已暂停":logReadError?"读取失败，正在重试":!followLogs?"跟随已暂停":selectedLogDate==logDay.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)?"实时跟随":"历史记录";
  Find<TextBlock>("LogSummary").Text=state+"   ·   "+shownLogs.Count+" / "+operations.Length+" 组"+(recentLogs.Count==LogCursor.Limit?"（最近 4000 条）":"");
 }
 void CopyLogs(){
  var selected=new HashSet<LogRow>(logList.SelectedItems.Cast<LogRow>());
  var included=new HashSet<LogRow>(shownLogs.Where(row=>selected.Count==0||selected.Contains(row)).SelectMany(row=>row.Steps));
  var lines=recentLogs.Where(included.Contains).Select(row=>row.Text).ToArray();
  if(lines.Length==0)return;
  try{CopyLogText(String.Join(Environment.NewLine,lines));RefreshStatus("已复制 "+lines.Length+" 条脱敏日志。");}
  catch{RefreshStatus("无法写入剪贴板，请稍后再试。");}
 }
}
}
