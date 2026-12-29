using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FzuAttendance {
internal static class LogTests {
 static readonly DateTime today=new DateTime(2026,12,7,22,0,0);
 const string first="2026-12-07 22:00:00 [INFO] [自动签到] [账号序号 2] [操作 deadbeef] [START] 开始处理 · 标识 abc123abc123";
 const string second="2026-12-07 22:00:01 [ERROR] [自动签到] [账号序号 2] [操作 deadbeef] [TIMEOUT] 结果未知 · 标识 abc123abc123 · 冷却至 22:05:01";
 const string legacy="2026-12-07 22:00:01 [WARN] [自动签到] [账号序号 2] [操作 deadbeef] [AMBIGUOUS] 旧版";
 static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
 internal static void Run(string root){
  var clock=Store.Clock;
  Store.SetTestRoot(root);Store.Clock=delegate{return today;};
  try{
   string path=Store.FilePath("运行日志.txt");
   var geoSteps=Levels(path);
   Preferences(path);Diagnostics(path);Interaction(path,geoSteps);
   Console.WriteLine("LogTests 通过");
  }finally{Store.Clock=clock;Store.SetTestRoot(null);}
 }
 static string[] Levels(string path){
  var a=new Account{ApiAccount="offline-log-level",Label="private-label"};
  var config=new Config();config.Accounts.Add(a);
  Action<string,bool,string> finish=(action,success,frame)=>{
   var run=new RunLog(config,a,action,null);
   run.Start("开始");
   run.Finish(new ApiResult{Success=success,Diagnostic=RunLog.ReadDiagnostic("FZU1 "+frame)},"完成");
  };
  finish("自动签到",true,"SUBMIT_PENDING check=200 geo=ERROR submit=200 init=200");
  var rows=File.ReadAllLines(path).Select(line=>new LogRow(line)).ToArray();
  var group=LogRow.Group(rows,new LogRow[0]).Single();
  Check(group.Level=="INFO"&&group.Result=="SUBMIT_PENDING"&&group.Detail.Contains("仍在处理"),"提交后处理中应为 INFO");
  Check(group.Steps.Length==3&&rows[1].Level=="WARN"&&rows[1].Result=="GEO_ERROR"&&
   rows[1].Key==LocalActivity.Key(a)&&group.StepLabel.Contains("含异常"),"围栏异常归入同一操作，不覆盖最后的提交结果");
  Check(group.Detail.Contains("HTTP 提交=200")&&!group.Detail.Contains("围栏校验异常"),"围栏警告单列，保留请求状态");
  var info=LocalActivity.Today(a);
  Check(info.Code=="SUBMIT_PENDING"&&info.Normal&&!info.Confirmed&&info.Failures==1&&info.NextRetry=="","围栏警告不能改变最终 INFO 的颜色、多记回执或改变冷却");
  finish("手动签到",true,"ALREADY init=200");
  finish("检查连接",false,"PROBE_EXISTING init=200");
  rows=File.ReadAllLines(path).Select(line=>new LogRow(line)).ToArray();
  foreach(var code in new[]{"ALREADY","PROBE_EXISTING"}){
   var result=rows.Single(r=>r.Result==code);
   Check(result.Level=="INFO"&&result.Detail.Contains("日期未确认为今天"),code+" 保留日期提示");
  }
  info=LocalActivity.Today(a);
  Check(info.Code=="ALREADY"&&info.Normal&&!info.Confirmed&&info.NextRetry=="22:05:00","检查连接不覆盖正常签到标记或确认日期，仍有五分钟冷却");
  finish("自动签到",true,"SUBMITTED geo=MISS submit=200");
  finish("自动签到",false,"SUBMIT_FAILED geo=ERROR geo=ERROR submit=500");
  Store.Log("更新连接失败：example.invalid；HTTP=403");
  rows=File.ReadAllLines(path).Select(line=>new LogRow(line)).ToArray();
  Check(rows.Count(r=>r.Result=="GEO_ERROR")==2&&rows.Single(r=>r.Result=="SUBMITTED").Detail.Contains("围栏未匹配"),"异常每次操作只记一次，未匹配不算异常");
  Check(rows.Single(r=>r.Result=="SUBMIT_FAILED").Level=="ERROR"&&rows.Last().Level=="WARN","提交失败与系统更新日志等级");
  string zip=Store.FilePath("levels.zip");
  LogsDiagnostics.Export(path,zip,today,7);
  using(var file=File.OpenRead(zip))
  using(var archive=new ZipArchive(file,ZipArchiveMode.Read))
  using(var reader=new StreamReader(archive.Entries.Single().Open())){
   string csv=reader.ReadToEnd();
   Check(csv.Contains(",WARN,自动签到,GEO_ERROR")&&csv.Contains(",INFO,自动签到,SUBMIT_PENDING")&&!csv.Contains(a.ApiAccount),"诊断包保留脱敏围栏事件及结果");
  }
  return group.Steps.Select(step=>step.Text).ToArray();
 }
 static void Preferences(string path){
  foreach(int days in new[]{7,14,30}){
   new LogPreferences{Days=days,Level="ERROR"}.Save();
   var loaded=LogPreferences.Load();
   Check(loaded.Days==days&&loaded.Level=="ERROR","日志偏好单独持久化");
   File.WriteAllLines(path,Enumerable.Range(-1,33).Select(i=>today.AddDays(-i).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" 17:00:00 记录"));
   Store.PruneLog(path,today);
   var kept=File.ReadAllLines(path);
   Check(kept.Length==days&&kept[0].StartsWith("2026-12-07")&&kept.Last().StartsWith(today.AddDays(1-days).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)),"按自然日保留并去掉未来日期");
  }
  foreach(var bad in new[]{"{","null","{\"Days\":99,\"Level\":\"SECRET\"}"}){
   File.WriteAllText(Store.FilePath("log-preferences.json"),bad);
   Check(LogPreferences.Load().Days==7&&LogPreferences.Load().Level=="","损坏偏好回退");
  }
 }
 static void Diagnostics(string path){
  string zip=Store.FilePath("test.zip");
  const string secret="alice password='secret' 备注 设备 https://example.invalid/?token=xxx 119.2123,26.444";
  File.WriteAllLines(path,new[]{first.Replace("12-07","12-01"),legacy.Replace("12-07","11-30"),second+" "+secret,legacy.Replace("自动签到",secret).Replace("AMBIGUOUS","SECRET_FIELD"),
   "2026-12-07 21:00:00 "+secret}.Concat(Enumerable.Repeat(legacy,4001)));
  File.AppendAllText(path,first);
  LogsDiagnostics.Export(path,zip,today,7);
  using(var file=File.OpenRead(zip))
  using(var archive=new ZipArchive(file,ZipArchiveMode.Read)){
   var item=archive.Entries.Single();
   Check(item.FullName=="events.csv","诊断包只含匿名事件");
   using(var reader=new StreamReader(item.Open())){
    string text=reader.ReadToEnd();
    Check(text.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries).Length==4006&&text.Contains("2026-12-01")&&text.Contains("TIMEOUT")&&text.Contains("AMBIGUOUS"),"完整保留期内导出，不受 4000 条上限影响；跳过残行");
    foreach(string value in new[]{"11-30","deadbeef","abc123abc123","账号序号","SECRET","alice","secret","备注","设备","https","token","119.","26.","旧版","结果未知","冷却至"})
     Check(!text.Contains(value),"诊断包泄漏自由文本、编号或未知字段 "+value);
   }
  }
  bool rejected=false;
  try{LogsDiagnostics.Export(path,zip,today,7);}catch(IOException){rejected=true;}
  Check(rejected&&File.ReadLines(path).First().Contains("START"),"导出不覆盖已有文件");
 }
 static void Click(Dashboard view,string name){view.Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
 static void Pump(Dashboard view,Func<bool> ready,string reason){
  var watch=System.Diagnostics.Stopwatch.StartNew();
  do{
   view.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));view.UpdateLayout();
   if(ready())return;
   System.Threading.Thread.Sleep(12);
  }while(watch.ElapsedMilliseconds<6000);
  throw new Exception(reason);
 }
 static void Interaction(string path,string[] geoSteps){
  File.WriteAllLines(path,new[]{first,legacy,first.Replace("abc123abc123","fff123fff123"),"2026-12-07 22:00:01 旧版普通记录"});
  var view=new Dashboard(new Config());
  try{
   view.ShowInTaskbar=false;view.ShowActivated=false;view.Show();Click(view,"LogsNav");
   var rows=view.Find<ListBox>("LogRows");
   Pump(view,()=>rows.Items.Count==4,"同序号或同操作号的不同标识及旧匿名记录不混合");
   var filter=view.Find<ComboBox>("LogAccount");
   foreach(var box in new[]{filter,view.Find<ComboBox>("LogRetention")}){
    var frame=box.Template.FindName("DropFrame",box) as Border;
    Check(frame!=null&&frame.CornerRadius.TopLeft==8,"下拉框沿用按钮圆角 "+box.Name);
    var toggle=(System.Windows.Controls.Primitives.ToggleButton)box.Template.FindName("DropToggle",box);
    box.IsDropDownOpen=true;
    Pump(view,()=>box.IsDropDownOpen&&box.ItemContainerGenerator.ContainerFromIndex(box.SelectedIndex)!=null,"打开下拉菜单 "+box.Name);
    var item=(ComboBoxItem)box.ItemContainerGenerator.ContainerFromIndex(box.SelectedIndex);
    item.ApplyTemplate();
    var mark=item.Template.FindName("SelectedMark",item) as FrameworkElement;
    Check(toggle.IsChecked==true&&mark!=null&&mark.Visibility==Visibility.Visible,"列表标明已选项 "+box.Name);
    box.IsDropDownOpen=false;
    Check(toggle.IsChecked==false,"关闭菜单后箭头状态同步");
   }
   filter.SelectedValue="abc123abc123";
   Check(rows.Items.Count==1&&((LogRow)rows.Items[0]).Result=="START","稳定编号筛选");
   Check(LogPreferences.Load().Account=="abc123abc123","按账号保存匿名筛选");
   rows.SelectedIndex=0;
   Click(view,"PauseLogs");
   var retention=view.Find<ComboBox>("LogRetention");
   Check(!retention.IsEnabled&&((Grid)retention.Template.FindName("DropRoot",retention)).Opacity<1,"暂停时下拉框显示为禁用");
   File.AppendAllText(path,second+Environment.NewLine);
   var wait=System.Diagnostics.Stopwatch.StartNew();
   Pump(view,()=>wait.ElapsedMilliseconds>=1300,"暂停刷新");
   Check(((LogRow)rows.Items[0]).Result=="START","暂停刷新期间冻结内容");
   Click(view,"PauseLogs");
   Pump(view,()=>rows.Items.Count==1&&((LogRow)rows.Items[0]).Result=="TIMEOUT","恢复刷新读取新增步骤");
   var log=(LogRow)rows.Items[0];
   Check(log.Steps.Length==2&&log.Steps[0].Result=="START"&&log.Retry=="22:05:01"&&!log.Expanded,"操作折叠，过程按序，冷却来自日志");
   Check(rows.SelectedItem==log,"增量更新保留选中的操作，防止复制范围扩大");
   string copied=null;view.CopyLogText=text=>copied=text;
   Click(view,"CopyLogs");Check(copied==first+Environment.NewLine+second,"选中操作复制完整脱敏过程");
   var dates=view.Find<WrapPanel>("LogDates");
   ((Button)dates.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Pump(view,()=>view.Find<TextBlock>("LogEmpty").Text.Contains("当日暂无"),"空日读取完成");
   Check((string)filter.SelectedValue=="abc123abc123","换日后保留选中的标识，即使该日没有匹配的行");
   ((Button)dates.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Pump(view,()=>rows.Items.Count==1,"返回今日仍按标识筛选");
   filter.SelectedIndex=0;
   view.Find<CheckBox>("LogIssues").IsChecked=true;
   Check(rows.Items.Count==2,"仅异常保留警告和错误，匿名普通文本不猜测");
   view.Find<ListBox>("LogLevel").SelectedIndex=2;
   view.Find<TextBox>("LogSearch").Text="GEO_ERROR";
   Check(rows.Items.Count==0,"历史记录无围栏异常");
   File.AppendAllLines(path,geoSteps);
   Pump(view,()=>rows.Items.Count==1,"警告筛选能找到含围栏异常的操作");
   var grouped=(LogRow)rows.Items[0];
   Check(grouped.Level=="INFO"&&grouped.Result=="SUBMIT_PENDING"&&grouped.Steps.Length==3,"筛选警告不丢失最终结果");
   view.Find<TextBox>("LogSearch").Text="";
   view.Find<ListBox>("LogLevel").SelectedIndex=3;
   Check(rows.Items.Count==1&&LogPreferences.Load().Level=="ERROR"&&LogPreferences.Load().Issues,"等级与异常交集及保存");
   var reopened=new Dashboard(new Config());
   try{
    Check(reopened.Find<CheckBox>("LogIssues").IsChecked==true&&reopened.Find<TextBox>("LogSearch").Text==""&&
     (string)reopened.Find<ComboBox>("LogAccount").SelectedValue=="*","重开记住筛选但不保存搜索文本");
   }finally{reopened.Close();}
   view.Find<ComboBox>("LogRetention").SelectedIndex=2;
   Pump(view,()=>rows.Items.Count==1&&view.Find<WrapPanel>("LogDates").Children.Count==30,"日期与偏好一致");
   foreach(int width in new[]{740,1160}){
    view.Width=width;view.Height=width==740?600:820;view.UpdateLayout();
    Check(rows.ActualHeight>=100&&view.Find<TextBox>("LogSearch").ActualWidth>72,"窗口可用空间 "+width);
    foreach(var name in new[]{"LogAccount","LogRetention","PauseLogs","ExportLogs","FollowLogs","CopyLogs"}){
     var element=view.Find<FrameworkElement>(name);
     var edge=element.TranslatePoint(new Point(element.ActualWidth,element.ActualHeight),view.Root);
     Check(element.IsVisible&&edge.X<=view.Root.ActualWidth+1&&edge.Y<=view.Root.ActualHeight+1,"控件越界 "+name+" "+width);
    }
   }
  }finally{view.Close();}
 }
}
}
