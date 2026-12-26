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
   else{logTimer.Stop();ResetLogs();}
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
  Find<ListBox>("LogLevel").SelectionChanged+=delegate{FilterLogs();};
  Hook("RefreshLogs",PopulateLogDates);
  Hook("CopyLogs",CopyLogs);
  Hook("FollowLogs",delegate{SetLogFollow(!followLogs);});
 }

 void ResetLogs(){
  if(logCursor!=null)logCursor.Cancelled=true;
  logCursor=logList.IsVisible?new LogCursor():null;
  readingLogs=logReadError=false;
  recentLogs.Clear();shownLogs.Clear();
  followLogs=true;unseenLogs=0;
  ReadLogs();
  UpdateLogSummary();
 }
 void ReadLogs(){
  if(readingLogs||logCursor==null)return;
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
    if(batch!=null&&(batch.Reset||batch.Rows.Length>0))ApplyLogs(batch);
    UpdateLogSummary();
   }));
  });
 }
 Func<LogRow,bool> LogFilter(){
  string query=Find<TextBox>("LogSearch").Text.Trim();
  var selected=Find<ListBox>("LogLevel").SelectedItem as ListBoxItem;
  string level=selected==null?null:(string)selected.Tag;
  return row=>(level==null||row.Level==level)&&row.Text.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
 }
 void FilterLogs(){
  shownLogs=new ObservableCollection<LogRow>(recentLogs.Where(LogFilter()));
  logList.ItemsSource=shownLogs;
  SetLogFollow(true);
 }
 void ApplyLogs(LogBatch batch){
  if(batch.Reset){
   recentLogs.Clear();
   foreach(var row in batch.Rows)recentLogs.Enqueue(row);
   FilterLogs();return;
  }
  var matches=LogFilter();
  int added=0;
  foreach(var row in batch.Rows){
   if(recentLogs.Count==LogCursor.Limit){
    var expired=recentLogs.Dequeue();
    if(shownLogs.Count>0&&shownLogs[0]==expired)shownLogs.RemoveAt(0);
   }
   recentLogs.Enqueue(row);
   if(matches(row)){shownLogs.Add(row);added++;}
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
  string state=logReadError?"读取失败，正在重试":!followLogs?"跟随已暂停":selectedLogDate==logDay.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)?"实时跟随":"历史记录";
  Find<TextBlock>("LogSummary").Text=state+"   ·   "+shownLogs.Count+" / "+recentLogs.Count+" 条"+(recentLogs.Count==LogCursor.Limit?"（最近 4000 条）":"");
 }
 void CopyLogs(){
  var selected=new HashSet<LogRow>(logList.SelectedItems.Cast<LogRow>());
  var lines=shownLogs.Where(row=>selected.Count==0||selected.Contains(row)).Select(row=>row.Text).ToArray();
  if(lines.Length==0)return;
  try{CopyLogText(String.Join(Environment.NewLine,lines));RefreshStatus("已复制 "+lines.Length+" 条脱敏日志。");}
  catch{RefreshStatus("无法写入剪贴板，请稍后再试。");}
 }
}
}
