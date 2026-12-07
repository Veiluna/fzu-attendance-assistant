using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FzuAttendance {
internal class Dashboard : Window {
 readonly Config config;
 public readonly UserControl Root;
 public Action<Account> CheckRequested,ProbeRequested;
 public Action Saved,UpdateRequested,UpdateSourceChanged;
 public Func<bool> IsBusy,ReadStartup;
 public Action<bool> WriteStartup;
 internal Action<Config> Persist=Store.Save;
 internal Action<Config,Account> Remove=Store.RemoveAccount;
 internal Func<Account,Dictionary<string,string>> ReadHistory=Store.History;
 internal Func<string,MessageBoxButton,MessageBoxResult> Ask;
 bool loading,newAccount,dirty;
 string editingId;
 DateTime month;DateTime logDay;
 public T Find<T>(string name) where T:class{return Root.FindName(name) as T;}
 Account Selected {get{return config.Accounts.FirstOrDefault(a=>a.Id==editingId);}}
 static readonly CultureInfo Culture=CultureInfo.GetCultureInfo("zh-CN");
 public Dashboard(Config value){
  config=value;if(config.Accounts==null)config.Accounts=new List<Account>();
  using(var stream=typeof(Dashboard).Assembly.GetManifestResourceStream("FzuAttendance.Ui.xaml")){Root=(UserControl)XamlReader.Load(stream);}
  Content=Root;Title="晚点名助手";MinWidth=920;MinHeight=690;Width=config.WindowWidth>=920?config.WindowWidth:1160;Height=config.WindowHeight>=690?config.WindowHeight:820;
  WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=Brushes.White;if(config.WindowMaximized)WindowState=WindowState.Maximized;
  Ask=Confirm;month=new DateTime(Store.Now().Year,Store.Now().Month,1);
  Find<ComboBox>("HourPicker").ItemsSource=new[]{"21","22","23"};Find<ComboBox>("MinutePicker").ItemsSource=Enumerable.Range(0,60).Select(n=>n.ToString("00")).ToArray();
  Find<ListBox>("AccountsList").SelectionChanged+=delegate{SelectFromList();};
  foreach(string name in new[]{"AccountLabel","LoginAccount","Longitude","Latitude"})Find<TextBox>(name).TextChanged+=delegate{MarkDirty();};
  Find<PasswordBox>("LoginPassword").PasswordChanged+=delegate{MarkDirty();};
  Find<CheckBox>("AutoEnabled").Click+=delegate{MarkDirty();};
  Find<ComboBox>("HourPicker").SelectionChanged+=delegate{MarkDirty();};Find<ComboBox>("MinutePicker").SelectionChanged+=delegate{MarkDirty();};
  Hook("AddAccount",AddAccount);Hook("SaveAccount",delegate{SaveAccount();});Hook("DiscardEdits",DiscardEdits);Hook("RemoveAccount",RemoveAccount);
  Hook("CheckNow",delegate{Request(CheckRequested);});Hook("Probe",delegate{Request(ProbeRequested);});
  Hook("PreviousMonth",delegate{ChangeMonth(-1);});Hook("NextMonth",delegate{ChangeMonth(1);});Hook("TodayMonth",delegate{month=new DateTime(Store.Now().Year,Store.Now().Month,1);RefreshCalendar();});
  Find<TextBox>("UpdateSourceInput").TextChanged+=delegate{RefreshUpdateSourceState();};
  Hook("SaveUpdateSource",delegate{SaveUpdateSource(Find<TextBox>("UpdateSourceInput").Text);});
  Hook("DefaultUpdateSource",delegate{SaveUpdateSource(UpdateClient.DefaultSource);});
  LoadUpdateSource();
  Hook("CheckUpdate",delegate{if(UpdateRequested!=null)UpdateRequested();});
  Hook("DefaultPosition",delegate{string[] p=Account.DefaultPosition.Split(',');Find<TextBox>("Longitude").Text=p[0];Find<TextBox>("Latitude").Text=p[1];});
  Hook("RefreshLogs",delegate{PopulateLogDates();});Find<ComboBox>("LogDate").SelectionChanged+=delegate{if(!loading)LoadLogs();};
  Find<ComboBox>("MonthJump").SelectionChanged+=delegate{if(!loading&&Find<ComboBox>("MonthJump").SelectedItem!=null){DateTime chosen;if(DateTime.TryParseExact((string)Find<ComboBox>("MonthJump").SelectedItem,"yyyy-MM",CultureInfo.InvariantCulture,DateTimeStyles.None,out chosen)){month=chosen;RefreshCalendar();}}};
  Find<CheckBox>("StartupToggle").Click+=delegate{
   bool wanted=Find<CheckBox>("StartupToggle").IsChecked==true;
   try{if(WriteStartup==null)throw new InvalidOperationException();WriteStartup(wanted);RefreshStatus(wanted?"已启用开机启动。":"已关闭开机启动。");}
   catch{Find<CheckBox>("StartupToggle").IsChecked=ReadStartupSafe();RefreshStatus("开机启动设置未完成，请检查系统权限后重试。");}
  };
  Loaded+=delegate{Find<CheckBox>("StartupToggle").IsChecked=ReadStartupSafe();PopulateLogDates();RefreshCalendar();};
  Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(!AllowLeave())e.Cancel=true;};
  RebuildList(config.SelectedId);RefreshStatus(Selected==null?"首次使用请新增账号，设置仅保存在本机。":"已载入当前账号的设置与本地签到记录。");PopulateLogDates();
 }
 void LoadUpdateSource(){Find<TextBox>("UpdateSourceInput").Text=config.UpdateSource;Find<TextBlock>("CurrentUpdateSource").Text="当前来源："+config.UpdateSource;RefreshUpdateSourceState();}
 void RefreshUpdateSourceState(){
  var input=Find<TextBox>("UpdateSourceInput");var state=Find<TextBlock>("UpdateSourceState");if(input==null||state==null)return;
  bool changed=!String.Equals(input.Text,config.UpdateSource,StringComparison.Ordinal);
  state.Text=changed?"未保存；检查更新仍使用当前来源。":"GitHub 仓库 · 保存后生效";
 }
 internal bool SaveUpdateSource(string input){
  string source;try{source=UpdateClient.NormalizeSource(input);}catch(InvalidOperationException){RefreshStatus("更新来源无效。请输入 owner/repo 或 GitHub 仓库网址。");return false;}
  bool changed=!String.Equals(source,config.UpdateSource,StringComparison.OrdinalIgnoreCase);
  try{var staged=Snapshot();staged.UpdateSource=source;if(changed)staged.SkippedUpdateVersion="";Persist(staged);}
  catch{RefreshStatus("更新来源保存失败，检查更新仍使用原来源。请检查存储空间和权限后重试。");return false;}
  config.UpdateSource=source;if(changed)config.SkippedUpdateVersion="";LoadUpdateSource();
  if(changed&&UpdateSourceChanged!=null)UpdateSourceChanged();
  RefreshStatus("更新来源已保存："+source+"。仅安装你信任的仓库发布的安装包。");return true;
 }
 bool ReadStartupSafe(){try{return ReadStartup!=null&&ReadStartup();}catch{return false;}}
 internal bool PrepareExit(){return AllowLeave();}
 void NotifySaved(){try{if(Saved!=null)Saved();}catch{RefreshStatus("设置已保存；刷新运行计划未完成，请重新打开窗口。");}}
 MessageBoxResult Confirm(string text,MessageBoxButton buttons){var fallback=buttons==MessageBoxButton.YesNo?MessageBoxResult.No:MessageBoxResult.Cancel;return IsVisible?MessageBox.Show(this,text,"晚点名助手",buttons,MessageBoxImage.Warning,fallback):MessageBox.Show(text,"晚点名助手",buttons,MessageBoxImage.Warning,fallback);}
 void Hook(string name,Action action){Find<Button>(name).Click+=delegate{action();};}
 bool Busy(){if(IsBusy!=null&&IsBusy()){RefreshStatus("正在处理签到，请等待本次操作结束后再修改账号。");return true;}return false;}
 void MarkDirty(){if(loading)return;dirty=true;Find<TextBlock>("EditState").Text="有未保存的修改";}
 Config Snapshot(){return Store.Json.Deserialize<Config>(Store.Json.Serialize(config));}
 void RebuildList(string selected){
  loading=true;var list=Find<ListBox>("AccountsList");list.Items.Clear();
  for(int i=0;i<config.Accounts.Count;i++){var account=config.Accounts[i];list.Items.Add(new ListBoxItem{Content=String.IsNullOrWhiteSpace(account.Label)?"账号 "+(i+1):account.Label,Tag=account.Id,Padding=new Thickness(12,12,12,12)});}
  var chosen=config.Accounts.FirstOrDefault(a=>a.Id==selected)??config.Accounts.FirstOrDefault();
  if(chosen!=null)list.SelectedIndex=config.Accounts.IndexOf(chosen);loading=false;LoadEditor(chosen);
 }
 void RestoreSelection(){loading=true;var list=Find<ListBox>("AccountsList");list.SelectedIndex=-1;foreach(ListBoxItem item in list.Items)if((string)item.Tag==editingId){list.SelectedItem=item;break;}loading=false;}
 void SelectFromList(){
  if(loading)return;var item=Find<ListBox>("AccountsList").SelectedItem as ListBoxItem;if(item==null)return;string id=(string)item.Tag;
  if(id==editingId&&!newAccount)return;if(Busy()||!AllowLeave()){RestoreSelection();return;}
  try{var staged=Snapshot();staged.SelectedId=id;Persist(staged);config.SelectedId=id;RebuildList(id);NotifySaved();}
  catch{RestoreSelection();RefreshStatus("切换账号未保存，仍停留在原账号，请重试。");}
 }
 void LoadEditor(Account account){
  loading=true;newAccount=account==null;editingId=account==null?null:account.Id;
  Find<TextBox>("AccountLabel").Text=account==null?"":account.Label;
  Find<TextBox>("LoginAccount").Text=account==null?"":account.ApiAccount;Find<PasswordBox>("LoginPassword").Clear();
  string time=account==null?"21:05":account.Time;string[] t=(time??"21:05").Split(':');Find<ComboBox>("HourPicker").SelectedItem=t.Length==2?t[0]:"21";Find<ComboBox>("MinutePicker").SelectedItem=t.Length==2?t[1]:"05";
  Find<CheckBox>("AutoEnabled").IsChecked=account!=null&&account.Enabled;string[] point=(account==null?Account.DefaultPosition:account.FixedPosition??Account.DefaultPosition).Split(',');
  Find<TextBox>("Longitude").Text=point.Length==2?point[0]:"";Find<TextBox>("Latitude").Text=point.Length==2?point[1]:"";
  Find<TextBlock>("EditorTitle").Text=account==null?"新增账号":"账号设置";
  Find<TextBlock>("PasswordHint").Text=account==null?"输入密码后加密保存在本机。":"留空保留已保存的密码；填写后替换。";
  Find<TextBlock>("CurrentAccount").Text=account==null?"尚未选择账号":String.IsNullOrWhiteSpace(account.Label)?"当前账号":account.Label;
  Find<Button>("RemoveAccount").IsEnabled=account!=null;Find<Button>("CheckNow").IsEnabled=account!=null;Find<Button>("Probe").IsEnabled=account!=null;
  dirty=false;Find<TextBlock>("EditState").Text="";loading=false;RefreshCalendar();
 }
 bool SameEditor(Account account,string id,bool adding){return editingId==id&&newAccount==adding&&Object.ReferenceEquals(Selected,account)&&(account==null||config.Accounts.Any(a=>Object.ReferenceEquals(a,account)&&a.Id==id));}
 void DiscardEdits(){
  if(Busy())return;var account=Selected;string id=editingId;bool adding=newAccount;
  if(dirty&&Ask("放弃当前尚未保存的修改？",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
  if(Busy()||!SameEditor(account,id,adding))return;LoadEditor(account);
 }
 bool AllowLeave(){
  if(!dirty)return true;var account=Selected;string id=editingId;bool adding=newAccount;
  var choice=Ask("当前账号有未保存的修改。\n选择“是”保存后继续；“否”放弃修改；“取消”留在当前编辑。",MessageBoxButton.YesNoCancel);
  if(choice==MessageBoxResult.Cancel||Busy()||!SameEditor(account,id,adding))return false;
  if(choice==MessageBoxResult.Yes)return SaveAccount();if(choice==MessageBoxResult.No){LoadEditor(account);return true;}return false;
 }
 void AddAccount(){if(Busy()||!AllowLeave())return;loading=true;Find<ListBox>("AccountsList").SelectedIndex=-1;loading=false;LoadEditor(null);Find<TabControl>("MainTabs").SelectedIndex=1;Find<TextBox>("AccountLabel").Focus();RefreshStatus("填写账号后点击保存；每个账号有独立的签到设置和记录。");}
 internal bool SaveAccount(){
  if(Busy())return false;string label=Find<TextBox>("AccountLabel").Text.Trim(),login=Find<TextBox>("LoginAccount").Text.Trim();
  if(label.Length==0||label.Length>80||login.Length==0||login.Length>120){RefreshStatus("请填写账号名称（1–80字）和登录账号（1–120字）。");return false;}
  var original=Selected;if(!newAccount&&(original==null||!String.Equals(original.ApiAccount,login,StringComparison.Ordinal))){RefreshStatus("登录账号不能在原账号上更换。请新增独立账号，以免混用历史和登录会话。");return false;}
  if(config.Accounts.Any(a=>a.Id!=editingId&&String.Equals(a.ApiAccount,login,StringComparison.OrdinalIgnoreCase))){RefreshStatus("该登录账号已存在，请从左侧选择并编辑。");return false;}
  string hour=Find<ComboBox>("HourPicker").SelectedItem as string,minute=Find<ComboBox>("MinutePicker").SelectedItem as string;int h,m;
  if(!Int32.TryParse(hour,out h)||!Int32.TryParse(minute,out m)||h<21||h>23||m<0||m>59){RefreshStatus("请选择 21:00–23:59 内的签到时间。");return false;}
  string lng=Find<TextBox>("Longitude").Text.Trim(),lat=Find<TextBox>("Latitude").Text.Trim();double x,y;
  if(!Double.TryParse(lng,NumberStyles.Float,CultureInfo.InvariantCulture,out x)||!Double.TryParse(lat,NumberStyles.Float,CultureInfo.InvariantCulture,out y)||Double.IsNaN(x)||Double.IsNaN(y)||Double.IsInfinity(x)||Double.IsInfinity(y)||x < -180||x>180||y < -90||y>90){RefreshStatus("请填写有效位置：经度 −180 至 180，纬度 −90 至 90。");return false;}
  var password=Find<PasswordBox>("LoginPassword");if((newAccount||String.IsNullOrEmpty(original.ApiSecret))&&password.Password.Length==0){RefreshStatus("请填写登录密码。");return false;}
  try{
   Account updated=original==null?new Account{Id=Guid.NewGuid().ToString("N")}:Store.Json.Deserialize<Account>(Store.Json.Serialize(original));
   updated.Label=label;updated.ApiAccount=login;if(password.Password.Length>0)updated.ApiSecret=ApiBackend.Protect(password.Password);
   updated.Time=hour+":"+minute;updated.FixedPosition=x.ToString("R",CultureInfo.InvariantCulture)+","+y.ToString("R",CultureInfo.InvariantCulture);updated.Enabled=Find<CheckBox>("AutoEnabled").IsChecked==true;
   var staged=Snapshot();int index=staged.Accounts.FindIndex(a=>a.Id==updated.Id);if(index<0)staged.Accounts.Add(updated);else staged.Accounts[index]=updated;staged.SelectedId=updated.Id;Persist(staged);
   if(original==null)config.Accounts.Add(updated);else{original.Label=updated.Label;original.ApiAccount=updated.ApiAccount;original.ApiSecret=updated.ApiSecret;original.Time=updated.Time;original.FixedPosition=updated.FixedPosition;original.Enabled=updated.Enabled;}
   config.SelectedId=updated.Id;password.Clear();RebuildList(updated.Id);NotifySaved();RefreshStatus("账号设置已保存，密码已加密保存在本机。");return true;
  }catch{RefreshStatus("账号设置保存失败，原配置仍保留。请检查存储空间和权限后重试。");return false;}
 }
 void RemoveAccount(){
  if(Busy())return;var account=Selected;if(account==null)return;string id=account.Id;
  if(Ask("移除当前账号将删除它的已保存密码、登录会话和本地签到历史，无法恢复。\n其他账号不受影响。确认移除当前账号？",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
  // 模态确认会处理计时器消息；返回后在同一 dispatcher 调用栈内重新核实，再同步移除。
  if(Busy())return;
  if(!SameEditor(account,id,false)||config.SelectedId!=id){RefreshStatus("账号选择已变化，本次未移除，请重新选择账号后操作。");return;}
  try{Remove(config,account);RebuildList(config.SelectedId);NotifySaved();RefreshStatus("账号及其本地凭据、登录会话和历史已移除。");}
  catch{bool gone=!config.Accounts.Any(a=>a.Id==account.Id);if(gone){RebuildList(config.SelectedId);NotifySaved();RefreshStatus("账号已移除；部分本地残留数据清理未完成，请检查文件权限。");}else RefreshStatus("移除失败，账号与原设置仍保留，请重试。");}
 }
 void Request(Action<Account> action){if(Busy())return;if(dirty){RefreshStatus("请先保存或放弃当前修改，再检查连接或签到。");return;}var account=Selected;if(account==null){RefreshStatus("请先新增并保存账号。");return;}if(action!=null)action(account);}
 public void RefreshStatus(string message){if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(delegate{RefreshStatus(message);}));return;}Find<TextBlock>("Feedback").Text=SafeLog(message??"");RefreshCalendar();}
 public static DateTime CalendarStart(DateTime now){return new DateTime(now.Year,now.Month,1).AddYears(-4);}
 void ChangeMonth(int step){DateTime target=month.AddMonths(step),now=Store.Now();if(target>=CalendarStart(now)&&target<=new DateTime(now.Year,now.Month,1)){month=target;RefreshCalendar();}}
 static string StateText(string state){if(state=="success")return "成功";if(state=="pending")return "处理中";if(state=="failed")return "失败";return state==null?"无记录":"未识别状态";}
 static string StateColor(string state){return state=="success"?"#DCF3E7":state=="pending"?"#FFF0C8":state=="failed"?"#FBE4E3":state==null?"#F4F6F9":"#E8E2F4";}
 public void RefreshCalendar(){
  if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(RefreshCalendar));return;}
  var now=Store.Now();if(logDay!=now.Date)PopulateLogDates();var end=new DateTime(now.Year,now.Month,1);if(month>end)month=end;if(month<CalendarStart(now))month=CalendarStart(now);
  bool wasLoading=loading;loading=true;var jump=Find<ComboBox>("MonthJump");string[] months=Enumerable.Range(0,49).Select(i=>end.AddMonths(-i).ToString("yyyy-MM",CultureInfo.InvariantCulture)).ToArray();if(jump.Items.Count!=49||!String.Equals(jump.Items[0] as string,months[0],StringComparison.Ordinal))jump.ItemsSource=months;jump.SelectedItem=month.ToString("yyyy-MM",CultureInfo.InvariantCulture);loading=wasLoading;
  Find<TextBlock>("MonthTitle").Text=month.ToString("yyyy年 M月",Culture);Find<TextBlock>("CalendarRange").Text=CalendarStart(now).ToString("yyyy.MM",CultureInfo.InvariantCulture)+" — "+end.ToString("yyyy.MM",CultureInfo.InvariantCulture)+" · 当前账号的本地记录";
  Find<Button>("PreviousMonth").IsEnabled=month>CalendarStart(now);Find<Button>("NextMonth").IsEnabled=month<end;
  Dictionary<string,string> history=new Dictionary<string,string>();bool unreadable=false;var account=Selected;
  if(account!=null)try{history=ReadHistory(account)??new Dictionary<string,string>();}catch{unreadable=true;}
  var grid=Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid");grid.Children.Clear();int offset=((int)month.DayOfWeek+6)%7;
  int cells=((offset+DateTime.DaysInMonth(month.Year,month.Month)+6)/7)*7;grid.Rows=cells/7;
  for(int i=0;i<cells;i++){
   DateTime date=month.AddDays(i-offset);string state=null;history.TryGetValue(date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out state);bool inMonth=date.Month==month.Month;
   var stack=new StackPanel();stack.Children.Add(new TextBlock{Text=date.Day.ToString(),FontSize=17,FontWeight=date.Date==now.Date?FontWeights.Bold:FontWeights.Normal});
   string status=account==null?"未选账号":unreadable?"读取失败":date.Date>now.Date&&state==null?"未到日期":StateText(state);stack.Children.Add(new TextBlock{Text=status,FontSize=11,Margin=new Thickness(0,3,0,0),TextWrapping=TextWrapping.Wrap});
   var cell=new Border{Child=stack,Padding=new Thickness(9,4,7,4),Margin=new Thickness(2),MinHeight=44,CornerRadius=new CornerRadius(8),Opacity=inMonth?1:0.38,Background=(Brush)new BrushConverter().ConvertFromString(unreadable?"#F4F6F9":StateColor(state)),BorderBrush=date.Date==now.Date?new SolidColorBrush(Color.FromRgb(43,86,151)):Brushes.Transparent,BorderThickness=new Thickness(date.Date==now.Date?2:0)};
   System.Windows.Automation.AutomationProperties.SetName(cell,date.ToString("yyyy年M月d日",CultureInfo.InvariantCulture)+" "+status);cell.ToolTip=date.ToString("yyyy年M月d日",CultureInfo.InvariantCulture)+" · "+status;grid.Children.Add(cell);
  }
  string today=null;history.TryGetValue(now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out today);Find<TextBlock>("TodayState").Text=account==null?"先新增一个账号":unreadable?"记录读取失败":"今日 · "+StateText(today);
  Find<TextBlock>("PlanState").Text=account==null?"账号设置相互独立":(account.Enabled?"自动签到 · ":"自动签到已暂停 · ")+account.Time;
 }
 void PopulateLogDates(){
  bool previous=loading;loading=true;var combo=Find<ComboBox>("LogDate");string selected=combo.SelectedItem as string;bool followToday=selected==null||selected==logDay.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
  logDay=Store.Now().Date;var dates=Enumerable.Range(0,7).Select(i=>logDay.AddDays(-i).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)).ToArray();combo.ItemsSource=dates;combo.SelectedItem=!followToday&&dates.Contains(selected)?selected:dates[0];loading=previous;LoadLogs();
 }
 internal string SafeLog(string value){
  string text=value??"";foreach(var account in config.Accounts){if(!String.IsNullOrEmpty(account.ApiAccount))text=text.Replace(account.ApiAccount,"[账号已隐藏]");if(!String.IsNullOrEmpty(account.ApiSecret))text=text.Replace(account.ApiSecret,"[凭据已隐藏]");}
  string password=Find<PasswordBox>("LoginPassword").Password;if(password.Length>0)text=text.Replace(password,"[密码已隐藏]");
  return Regex.Replace(text,@"(?i)(password|passwd|token|cookie|authorization|secret|密码|验证码)\s*[:=：]\s*[^\s,;]+","$1=[已隐藏]");
 }
 void LoadLogs(){try{
  string date=Find<ComboBox>("LogDate").SelectedItem as string;if(date==null)return;string path=Store.FilePath("运行日志.txt");var recent=new Queue<string>(4000);
  if(File.Exists(path))foreach(string line in File.ReadLines(path))if(line.StartsWith(date+" ",StringComparison.Ordinal)){if(recent.Count==4000)recent.Dequeue();recent.Enqueue(line);}
  Find<TextBox>("LogsText").Text=recent.Count==0?"当日暂无运行记录。":String.Join(Environment.NewLine,recent.Select(SafeLog));Find<TextBox>("LogsText").ScrollToEnd();
 }catch{Find<TextBox>("LogsText").Text="日志读取失败，请检查文件权限后刷新。";}}
 public static void Render(string dir,Config config){Directory.CreateDirectory(dir);var view=new Dashboard(config);view.Persist=delegate{};view.Width=1160;view.Height=820;for(int i=0;i<3;i++){view.Find<TabControl>("MainTabs").SelectedIndex=i;view.Root.Measure(new Size(1160,820));view.Root.Arrange(new Rect(0,0,1160,820));view.Root.UpdateLayout();var bitmap=new RenderTargetBitmap(1160,820,96,96,PixelFormats.Pbgra32);bitmap.Render(view.Root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(Path.Combine(dir,new[]{"calendar","accounts","logs"}[i]+".png")))encoder.Save(stream);}view.Close();}
}
}
