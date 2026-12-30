using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FzuAttendance {
internal partial class Dashboard : Window {
 readonly Config config;
 public readonly UserControl Root;
 public Action<Account> CheckRequested,ProbeRequested,SmsLoginRequested;
 public Action<Account> AccountSaved;
 public Action UpdateRequested,UpdateSourceChanged,CancelUpdateRequested;
 internal Action<bool,string,string,string> SaveCloud;
 internal Action<string> SyncCloud;
 internal Func<bool,bool> SaveLabelSharing;
 internal Func<bool,bool,System.Threading.Tasks.Task<bool>> SaveDelivery;
 bool savingDelivery;
 bool shareLabels,canShareLabels;
 public Func<bool> IsBusy,ReadStartup;
 public Action<bool> WriteStartup;
 internal Action<Config> Persist=Store.Save;
 internal Action<Config,Account> Remove=Store.RemoveAccount;
 internal Func<Account,Dictionary<string,string>> ReadHistory=Store.History;
 internal Func<string,MessageBoxButton,MessageBoxResult> Ask;
 internal Func<string> PauseReason=()=>"";
 bool loading,newAccount,dirty;
 bool cloudEnabled,cloudHasToken,cloudDirty,cloudConflict,loadingCloud,restoringTab;
 string cloudUrl="",cloudDevice="school-pc";
 int cloudEditVersion,cloudStatusVersion;
 string editingId;
 readonly Dictionary<string,ListBoxItem> accountRows=new Dictionary<string,ListBoxItem>();
 readonly Dictionary<string,string> accountSuffixes=new Dictionary<string,string>();
 DateTime month,logDay,calendarDay;
 string selectedLogDate;
 bool showingPassword;
 readonly System.Windows.Threading.DispatcherTimer dayTimer=new System.Windows.Threading.DispatcherTimer();
 public T Find<T>(string name) where T:class{return Root.FindName(name) as T;}
 Account Selected {get{return config.Accounts.FirstOrDefault(a=>a.Id==editingId);}}
 static readonly CultureInfo Culture=CultureInfo.GetCultureInfo("zh-CN");
 public Dashboard(Config value){
  config=value;if(config.Accounts==null)config.Accounts=new List<Account>();
  using(var stream=typeof(Dashboard).Assembly.GetManifestResourceStream("FzuAttendance.Ui.xaml")){Root=(UserControl)XamlReader.Load(stream);}
  Content=Root;Title="晚点名助手";
  MinWidth=740;MinHeight=600;
  Width=config.WindowWidth>=MinWidth?config.WindowWidth:840;
  Height=config.WindowHeight>=MinHeight?config.WindowHeight:650;
  WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=Brushes.White;if(config.WindowMaximized)WindowState=WindowState.Maximized;
  var feedback=Find<TextBlock>("Feedback");
  var feedbackTip=(ToolTip)feedback.ToolTip;
  feedbackTip.PlacementTarget=feedback;
  feedback.GotKeyboardFocus+=delegate{feedbackTip.IsOpen=true;};
  feedback.LostKeyboardFocus+=delegate{feedbackTip.IsOpen=false;};
  Ask=Confirm;month=new DateTime(Store.Now().Year,Store.Now().Month,1);
  SetupAccountPicker();
  foreach(string name in new[]{"AccountLabel","LoginAccount","HourPicker","MinutePicker"})Find<TextBox>(name).TextChanged+=delegate{MarkDirty();};
  Find<RadioButton>("QishanCampus").Checked+=CampusChanged;
  Find<RadioButton>("TongpanCampus").Checked+=CampusChanged;
  Hook("EditCampusPositions",delegate{if(!Busy())CampusDialog().ShowDialog();});
  Find<PasswordBox>("LoginPassword").PasswordChanged+=delegate{
   if(loading)return;
   RefreshPasswordMask();
   MarkDirty();
  };
  Find<TextBox>("RevealedPassword").TextChanged+=delegate{
   if(loading||!showingPassword)return;
   loading=true;
   Find<PasswordBox>("LoginPassword").Password=Find<TextBox>("RevealedPassword").Text;
   loading=false;
   RefreshPasswordMask();
   MarkDirty();
  };
  Hook("TogglePassword",TogglePassword);
  var tabs=Find<TabControl>("MainTabs");
  tabs.SelectionChanged+=ChangeTab;
  foreach(string name in new[]{"CalendarNav","SettingsNav","LogsNav","CloudNav","OverviewNav"}){
   var button=Find<Button>(name);
   button.Click+=delegate{tabs.SelectedItem=button.CommandParameter;};
  }
  RefreshScope(tabs);
  SetupPlatform();
  SetupCloud();
  Deactivated+=delegate{HidePassword();};
  Find<CheckBox>("AutoEnabled").Click+=delegate{MarkDirty();};

  Hook("AddAccount",AddAccount);Hook("SaveAccount",delegate{SaveAccount();});Hook("DiscardEdits",DiscardEdits);Hook("RemoveAccount",RemoveAccount);
  Hook("CheckNow",delegate{Request(CheckRequested);});Hook("Probe",delegate{Request(ProbeRequested);});
  Hook("SmsLogin",delegate{
   if(Busy())return;
   if(dirty){RefreshStatus("请先保存或放弃当前修改，再使用验证码登录。");return;}
   Request(SmsLoginRequested);
  });
  Find<CheckBox>("SmsOnly").Click+=delegate{RefreshPasswordMask();MarkDirty();};
  Hook("PreviousMonth",delegate{ChangeMonth(-1);});Hook("NextMonth",delegate{ChangeMonth(1);});Hook("TodayMonth",delegate{month=new DateTime(Store.Now().Year,Store.Now().Month,1);RefreshCalendar();});
  Find<TextBox>("UpdateSourceInput").TextChanged+=delegate{RefreshUpdateSourceState();};
  Hook("SaveUpdateSource",delegate{SaveUpdateSource(Find<TextBox>("UpdateSourceInput").Text);});
  Hook("DefaultUpdateSource",delegate{SaveUpdateSource(UpdateClient.DefaultSource);});
  LoadUpdateSource();
  Hook("CheckUpdate",delegate{if(UpdateRequested!=null)UpdateRequested();});
  Hook("CancelUpdate",delegate{if(CancelUpdateRequested!=null)CancelUpdateRequested();});
  Hook("BrowserUpdate",delegate{
   try{
    var page=UpdateClient.ReleasePage(config.UpdateSource);
    using(System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page){UseShellExecute=true})){}
   }catch{RefreshStatus("无法打开浏览器，请手动访问已保存仓库的 GitHub 发布页。");}
  });
  SetupLogs();
  Hook("YearPicker",delegate{ToggleCalendarPanel("YearPanel");});Hook("MonthPicker",delegate{ToggleCalendarPanel("MonthPanel");});
  Find<CheckBox>("StartupToggle").Click+=delegate{
   bool wanted=Find<CheckBox>("StartupToggle").IsChecked==true;
   try{if(WriteStartup==null)throw new InvalidOperationException();WriteStartup(wanted);RefreshStatus(wanted?"已启用开机启动。":"已关闭开机启动。");}
   catch{Find<CheckBox>("StartupToggle").IsChecked=ReadStartupSafe();RefreshStatus("开机启动设置未完成，请检查系统权限后重试。");}
  };
  dayTimer.Interval=TimeSpan.FromSeconds(30);dayTimer.Tick+=delegate{if(Store.Now().Date!=calendarDay)RefreshCalendar();};
  Loaded+=delegate{Find<CheckBox>("StartupToggle").IsChecked=ReadStartupSafe();PopulateLogDates();RefreshCalendar();dayTimer.Start();};Closed+=delegate{dayTimer.Stop();HidePassword();};
  Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(!AllowLeave())e.Cancel=true;};
  SetupOverview();
  RebuildList(config.SelectedId);RefreshStatus(Selected==null?"首次使用请新增账号，登录凭据仅保存在本机。":"已载入本机设置和签到记录。");PopulateLogDates();
 }
 void RefreshScope(TabControl tabs){
  CloseAccountPicker();
  var page=tabs.SelectedItem as TabItem;
  if(page==null)return;
  bool logs=page==Find<TabItem>("LogsTab");
  bool overview=page==Find<TabItem>("OverviewTab");
  bool global=overview||logs||page==Find<TabItem>("CloudTab");
  Find<TextBlock>("PageTitle").Text=(string)page.Header;
  Find<StackPanel>("AccountContext").Visibility=Find<StackPanel>("AccountActions").Visibility=global?Visibility.Collapsed:Visibility.Visible;
  var label=Find<TextBlock>("ScopeLabel");
  label.Text=global?"全局":"当前账号";
  label.Foreground=new SolidColorBrush(global?Color.FromRgb(14,108,97):Color.FromRgb(33,83,176));
  Find<Border>("ScopeBadge").Background=new SolidColorBrush(global?Color.FromRgb(216,243,236):Color.FromRgb(226,237,255));
  var hint=Find<TextBlock>("GlobalHint");
  hint.Visibility=global?Visibility.Visible:Visibility.Collapsed;
  hint.Text=overview?"北京时间 · 点击统计筛选所有账号，拖动左侧手柄排序。":logs?"按北京时间汇总本机所有账号和助手的运行记录。":"本机所有账号共用一套同步设置，分别保留各自的签到计划。";
 }
 void ChangeTab(object sender,SelectionChangedEventArgs e){
  var tabs=(TabControl)sender;
  if(e.Source!=tabs||restoringTab)return;
  if(tabs.SelectedItem!=Find<TabItem>("SettingsTab"))HidePassword();
  var cloud=Find<TabItem>("CloudTab");
  if(e.RemovedItems.Count>0&&((tabs.SelectedItem==cloud&&dirty)||(e.RemovedItems[0]==cloud&&cloudDirty))&&!AllowLeave()){
   restoringTab=true;
   try{tabs.SelectedItem=e.RemovedItems[0];}finally{restoringTab=false;}
  }
  RefreshScope(tabs);
  RefreshOverview();
 }
 void SetupCloud(){
  var enabled=Find<CheckBox>("CloudEnabled");
  enabled.Checked+=delegate{RefreshCloudEditor();};
  enabled.Unchecked+=delegate{RefreshCloudEditor();};
  foreach(string name in new[]{"CloudUrl","CloudDevice"})Find<TextBox>(name).TextChanged+=delegate{
   if(loadingCloud)return;
   // 草稿密钥也只属于输入它时的服务和设备。
   Find<PasswordBox>("CloudToken").Clear();
   RefreshCloudEditor();
  };
  Find<PasswordBox>("CloudToken").PasswordChanged+=delegate{RefreshCloudEditor();};
  Hook("SaveCloudSettings",delegate{SaveCloudEditor();});
  Hook("DiscardCloudSettings",delegate{
   int version=cloudEditVersion;
   if(cloudDirty&&Ask("放弃未保存的云端设置？",MessageBoxButton.YesNo)==MessageBoxResult.Yes&&version==cloudEditVersion)RestoreCloudEditor();
  });
  var share=Find<CheckBox>("ShareLabels");
  share.Click+=delegate{
   bool requested=share.IsChecked==true;
   share.IsChecked=shareLabels;
   if(requested==shareLabels||!share.IsEnabled||HasEdits||Busy()||SaveLabelSharing==null)return;
   int version=cloudEditVersion;
   if(requested&&Ask("将本机所有账号的备注同步到当前设备？\n\n管理后台和 Agent 将能读取这些备注。请先确认其中没有学号、密码等隐私信息。今后修改备注会自动同步。",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
   if(version!=cloudEditVersion||HasEdits||!share.IsEnabled||Busy())return;
   if(SaveLabelSharing(requested)){shareLabels=requested;share.IsChecked=requested;}
  };
  Hook("SyncNow",delegate{RequestCloud("normal");});
  Find<CheckBox>("ReceiveAccounts").Click+=ChangeDelivery;
  Find<CheckBox>("ShareSuffix").Click+=ChangeDelivery;
  Hook("UseLocalPlan",delegate{RequestCloud("local");});
  Hook("UseRemotePlan",delegate{RequestCloud("remote");});
  LoadCloud(false,"","school-pc",false);
 }
 internal void LoadCloud(bool enabled,string url,string id,bool hasToken,bool managed=false,bool shared=false,bool locked=false){
  canShareLabels=enabled&&hasToken&&!locked;
  shareLabels=shared&&enabled;
  Find<CheckBox>("ShareLabels").IsChecked=shareLabels;
  Find<CheckBox>("CloudEnabled").IsEnabled=!managed;
  cloudEnabled=enabled;cloudUrl=url??"";cloudDevice=id??"";cloudHasToken=hasToken;
  LoadDelivery();LoadReports();
  RestoreCloudEditor();
  CloudStatus(enabled?"已启用，等待确认最新计划。":"未启用云端同步。",false);
 }
 void LoadDelivery(){
  var options=config.Cloud==null?null:config.Cloud.Delivery;
  Find<StackPanel>("DeliveryOptions").Visibility=cloudEnabled&&cloudHasToken?Visibility.Visible:Visibility.Collapsed;
  Find<CheckBox>("ReceiveAccounts").IsChecked=options!=null&&options.Enabled;
  Find<CheckBox>("ShareSuffix").IsChecked=options!=null&&options.ShareSuffix;
  DeliveryStatus(options==null?"后四位仅供管理员核对。接收的账号默认暂停自动签到。":options.Pending?"等待同步确认。":"");
 }
 internal void DeliveryStatus(string message){
  var options=config.Cloud==null?null:config.Cloud.Delivery;
  string fingerprint=options!=null&&options.Enabled?"公钥指纹 "+AccountDelivery.KeyId(options.N).Substring(0,16)+"  ":"";
  Find<TextBlock>("DeliveryMessage").Text=fingerprint+message;
 }
 internal void AccountReceived(){
  RebuildList(config.SelectedId);
  RefreshStatus("已接收云端账号。请在账号设置中核对位置并检查连接，自动签到默认关闭。");
 }
 async void ChangeDelivery(object sender,RoutedEventArgs e){
  var receive=Find<CheckBox>("ReceiveAccounts").IsChecked==true;
  var suffix=Find<CheckBox>("ShareSuffix").IsChecked==true;
  LoadDelivery();
  if(savingDelivery||SaveDelivery==null||!canShareLabels||HasEdits||Busy())return;
  bool key=sender==Find<CheckBox>("ReceiveAccounts");
  string prompt=key?(receive?"允许本设备的管理员加密发送完整登录账号和密码？电脑收到后会自动添加，自动签到默认关闭。请先核对服务地址与设备。":"关闭接收会删除本机接收密钥。同步后将清除未接收的账号。"):
   (suffix?"允许管理员查看本设备所有登录账号的后四位？完整账号和密码不会随计划上传。":"关闭后将在下次同步时清除云端账号后四位。");
  int version=cloudEditVersion;
  var original=config.Cloud;
  if(Ask(prompt,MessageBoxButton.YesNo)!=MessageBoxResult.Yes||version!=cloudEditVersion||original!=config.Cloud||HasEdits||Busy())return;
  savingDelivery=true;RefreshCloudActions();
  try{if(await SaveDelivery(receive,suffix))LoadDelivery();else DeliveryStatus("没有更改设置，请等同步结束后重试。");}
  catch{DeliveryStatus("设置未保存，请稍后重试。");}
  finally{savingDelivery=false;RefreshCloudActions();}
 }
 void RestoreCloudEditor(){
  loadingCloud=true;
  try{
   Find<CheckBox>("CloudEnabled").IsChecked=cloudEnabled;
   Find<TextBox>("CloudUrl").Text=cloudUrl;
   Find<TextBox>("CloudDevice").Text=cloudDevice;
   Find<PasswordBox>("CloudToken").Clear();
  }finally{loadingCloud=false;}
  RefreshCloudEditor();
 }
 bool SameCloudTarget(){
  return Find<TextBox>("CloudUrl").Text.Trim()==cloudUrl&&Find<TextBox>("CloudDevice").Text.Trim()==cloudDevice;
 }
 void RefreshCloudEditor(){
  if(loadingCloud)return;
  cloudEditVersion++;
  bool enabled=Find<CheckBox>("CloudEnabled").IsChecked==true,typed;
  using(var input=Find<PasswordBox>("CloudToken").SecurePassword)typed=input.Length>0;
  cloudDirty=enabled!=cloudEnabled||!SameCloudTarget()||typed;
  bool managed=!Find<CheckBox>("CloudEnabled").IsEnabled;
  Find<StackPanel>("CloudFields").IsEnabled=enabled&&!managed;
  Find<Button>("SaveCloudSettings").IsEnabled=cloudDirty;
  Find<Button>("DiscardCloudSettings").IsEnabled=cloudDirty;
  Find<TextBlock>("CloudEditState").Text=cloudDirty?"有未保存的修改":"";
  Find<TextBlock>("CloudTokenHint").Text=managed?"请在「设备与密钥」中管理密钥或解除绑定。":!enabled
   ?(cloudEnabled?"保存后解绑设备，删除本机服务地址和密钥，保留已应用的计划。":"首次使用请点击上方「设备与密钥」注册或绑定。")
   :cloudHasToken&&SameCloudTarget()?"密钥已保存，留空保留。更换服务地址或设备 ID 后需重新填写。"
   :"请填写当前设备的 64 位小写十六进制密钥。";
  RefreshCloudActions();
 }
 void RefreshCloudActions(){
  bool ready=cloudEnabled&&cloudHasToken&&!cloudDirty;
  Find<CheckBox>("ShareLabels").IsEnabled=canShareLabels&&ready;
  Find<StackPanel>("DeliveryOptions").IsEnabled=canShareLabels&&ready&&!savingDelivery;
  Find<Button>("SyncNow").IsEnabled=ready&&!previewing;
  Find<WrapPanel>("CloudConflict").IsEnabled=!previewing;
  Find<WrapPanel>("CloudConflict").Visibility=ready&&cloudConflict?Visibility.Visible:Visibility.Collapsed;
 }
 internal void CloudStatus(string message,bool conflict){
  if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(delegate{CloudStatus(message,conflict);}));return;}
  cloudStatusVersion++;cloudConflict=conflict;
  Find<TextBlock>("CloudMessage").Text=SafeLog(message);
  RefreshCloudActions();
 }
 bool CloudError(string message){RefreshStatus(message);return false;}
 bool SaveCloudEditor(){
  if(!cloudDirty)return true;
  if(dirty)return CloudError("请先保存或放弃账号修改。");
  bool enabled=Find<CheckBox>("CloudEnabled").IsChecked==true;
  string url=Find<TextBox>("CloudUrl").Text.Trim(),id=Find<TextBox>("CloudDevice").Text.Trim(),token="";
  if(enabled){
   try{url=CloudBinding.Endpoint(url);}
   catch(InvalidDataException){return CloudError("请填写 HTTPS 服务根地址，例如 https://sync.example.com。");}
   if(!Regex.IsMatch(id,@"\A[a-z0-9-]{1,48}\z"))return CloudError("设备 ID 仅限 1–48 位小写字母、数字或连字符。");
   token=Find<PasswordBox>("CloudToken").Password;
   if(token.Length==0&&(!cloudHasToken||!SameCloudTarget()))return CloudError("请为当前服务和设备填写密钥。");
   if(token.Length!=0&&!Regex.IsMatch(token,@"\A[a-f0-9]{64}\z"))return CloudError("设备密钥应为 64 位小写十六进制字符。");
  }else if(cloudEnabled){
   int version=cloudEditVersion;string before=Store.Json.Serialize(config);
   if(Ask("确认关闭云端同步并解绑设备？\n本机将删除服务地址和密钥。\n"+Store.DetachSummary(config),MessageBoxButton.YesNo)!=MessageBoxResult.Yes||version!=cloudEditVersion)return false;
   if(!Store.SameSnapshot(before,config))return CloudError("确认期间设备或计划已变化，请重新核对后解绑。");
  }else{RestoreCloudEditor();return true;}
  if(enabled&&cloudEnabled&&!SameCloudTarget()&&config.Cloud!=null){
   int version=cloudEditVersion;string before=Store.Json.Serialize(config);
   if(Ask("切换服务或设备将解除原绑定。\n"+Store.DetachSummary(config),MessageBoxButton.YesNo)!=MessageBoxResult.Yes||cloudEditVersion!=version)return false;
   if(!Store.SameSnapshot(before,config))return CloudError("确认期间设备或计划已变化，请重新核对后切换。");
  }
  if(SaveCloud==null)return CloudError("云端设置暂时无法保存。");
  try{SaveCloud(enabled,enabled?url:"",enabled?id:"school-pc",token);}
  catch{return CloudError("云端设置保存失败，请检查配置后重试。");}
  // 持久化成功后控制器会同步调用 LoadCloud。失败时保留草稿。
  return !cloudDirty;
 }
 bool AllowCloudLeave(){
  if(!cloudDirty)return true;
  int version=cloudEditVersion;
  var choice=Ask("云端设置尚未保存。\n选择“是”保存后继续，“否”放弃修改，“取消”留在当前页面。",MessageBoxButton.YesNoCancel);
  if(version!=cloudEditVersion)return false;
  if(choice==MessageBoxResult.Yes)return SaveCloudEditor();
  if(choice!=MessageBoxResult.No)return false;
  RestoreCloudEditor();return true;
 }
 bool HasSavedPassword {get{return Selected!=null&&!String.IsNullOrEmpty(Selected.ApiSecret);}}
 void RefreshPasswordMask(){
  bool empty=Find<PasswordBox>("LoginPassword").Password.Length==0;
  var sms=Find<CheckBox>("SmsOnly");
  sms.IsEnabled=empty;
  if(!empty)sms.IsChecked=false;
  Find<TextBlock>("SavedPasswordMask").Visibility=!showingPassword&&empty&&HasSavedPassword
   ?Visibility.Visible:Visibility.Collapsed;
  Find<TextBlock>("PasswordHint").Text=!HasSavedPassword
   ?(empty&&(sms.IsChecked==true||!newAccount)?"使用统一认证绑定的手机号登录。会话过期后需重新获取验证码。":"输入密码后加密保存在本机。")
   :empty?"密码已保存；留空保存会保留原密码，不会删除。点击右侧眼睛查看。"
   :"新密码尚未保存；保存后替换，清空后保存仍保留原密码。";
 }
 void SetPasswordEyeName(string text){
  var button=Find<Button>("TogglePassword");
  System.Windows.Automation.AutomationProperties.SetName(button,text);
  button.ToolTip=text;
 }
 void HidePassword(){
  showingPassword=false;
  bool before=loading;
  loading=true;
  var plain=Find<TextBox>("RevealedPassword");
  plain.Clear();
  loading=before;
  plain.Visibility=Visibility.Collapsed;
  Find<PasswordBox>("LoginPassword").Visibility=Visibility.Visible;
  SetPasswordEyeName("显示密码");
  RefreshPasswordMask();
 }
 void TogglePassword(){
  if(showingPassword){HidePassword();return;}
  string value=Find<PasswordBox>("LoginPassword").Password;
  if(value.Length==0&&HasSavedPassword){
   try{value=ApiBackend.Password(Selected);}
   catch{RefreshStatus("已保存密码暂时无法显示，请重新填写后保存。");return;}
  }
  bool before=loading;
  loading=true;
  var plain=Find<TextBox>("RevealedPassword");
  plain.Text=value;
  loading=before;
  showingPassword=true;
  Find<PasswordBox>("LoginPassword").Visibility=Visibility.Collapsed;
  Find<TextBlock>("SavedPasswordMask").Visibility=Visibility.Collapsed;
  plain.Visibility=Visibility.Visible;
  SetPasswordEyeName("隐藏密码");
 }
 void CloseCalendarPanels(){
  Find<Border>("YearPanel").Visibility=Visibility.Collapsed;
  Find<Border>("MonthPanel").Visibility=Visibility.Collapsed;
 }
 void ToggleCalendarPanel(string name){
  var panel=Find<Border>(name);
  bool open=panel.Visibility!=Visibility.Visible;
  CloseCalendarPanels();
  panel.Visibility=open?Visibility.Visible:Visibility.Collapsed;
 }
 void ChooseMonth(DateTime selected){
  DateTime now=Store.Now(),first=CalendarStart(now),last=new DateTime(now.Year,now.Month,1);
  month=selected<first?first:selected>last?last:selected;
  CloseCalendarPanels();
  RefreshCalendar();
 }
 void RefreshMonthChoices(DateTime first,DateTime last){
  var yearPicker=Find<Button>("YearPicker");
  var monthPicker=Find<Button>("MonthPicker");
  yearPicker.Content=month.Year.ToString(CultureInfo.InvariantCulture)+"年";
  monthPicker.Content=month.Month.ToString(CultureInfo.InvariantCulture)+"月";
  string current=month.ToString("yyyy年M月",CultureInfo.InvariantCulture);
  System.Windows.Automation.AutomationProperties.SetName(yearPicker,"选择年份，当前"+current);
  System.Windows.Automation.AutomationProperties.SetName(monthPicker,"选择月份，当前"+current);
  RefreshYearOptions(first.Year,last.Year);
  RefreshMonthOptions(first,last);
 }
 void RefreshYearOptions(int first,int last){
  var years=Find<System.Windows.Controls.Primitives.UniformGrid>("YearOptions");
  years.Children.Clear();
  for(int year=first;year<=last;year++){
   int chosen=year;
   var button=new Button{
    Content=year.ToString(CultureInfo.InvariantCulture)+"年",
    Padding=new Thickness(8),Margin=new Thickness(3),
    BorderThickness=new Thickness(year==month.Year?2:1)
   };
   button.Click+=delegate{ChooseMonth(new DateTime(chosen,month.Month,1));};
   years.Children.Add(button);
  }
 }
 void RefreshMonthOptions(DateTime first,DateTime last){
  var months=Find<System.Windows.Controls.Primitives.UniformGrid>("MonthOptions");
  months.Children.Clear();
  for(int number=1;number<=12;number++){
   int chosen=number;
   DateTime target=new DateTime(month.Year,number,1);
   var button=new Button{
    Content=number.ToString(CultureInfo.InvariantCulture)+"月",
    Padding=new Thickness(8),Margin=new Thickness(3),
    IsEnabled=target>=first&&target<=last,
    BorderThickness=new Thickness(number==month.Month?2:1)
   };
   button.Click+=delegate{ChooseMonth(new DateTime(month.Year,chosen,1));};
   months.Children.Add(button);
  }
 }
 static void ShowBadge(TextBlock badge,bool normal,string description){
  badge.Visibility=normal?Visibility.Visible:Visibility.Collapsed;
  badge.ToolTip=description;
  System.Windows.Automation.AutomationProperties.SetName(badge,description);
 }
 void RefreshAccountBadges(DateTime now){
  var current=Find<TextBlock>("CurrentAccountSuccess");
  current.Visibility=Visibility.Collapsed;
  foreach(var account in config.Accounts){
   ListBoxItem item;
   if(!accountRows.TryGetValue(account.Id,out item))continue;
   bool normal=false,unreadable=false;
   try{
    string state;
    var history=ReadHistory(account);
    normal=history!=null&&history.TryGetValue(now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out state)&&state=="success";
   }catch{unreadable=true;}
   var activity=unreadable?null:LocalActivity.Today(account);
   bool detailed=activity!=null&&activity.Code!="";
   if(detailed)normal=activity.Normal;
   string description=normal?"签到正常 · "+(detailed?activity.Text:"月历记为成功"):"";
   if(account.Id==editingId)ShowBadge(current,normal,description);
   var row=item.Content as Grid;
   if(row==null)continue;
   foreach(var badge in row.Children.OfType<TextBlock>().Where(block=>Convert.ToString(block.Tag)=="SuccessBadge"))
    ShowBadge(badge,normal,description);
  }
 }
 internal void UpdateControls(string message,bool failed){
  var text=Find<TextBlock>("UpdateProgress");text.Text=message??"";
  text.Visibility=message==null?Visibility.Collapsed:Visibility.Visible;
  Find<Button>("CancelUpdate").Visibility=!failed&&message!=null?Visibility.Visible:Visibility.Collapsed;
  Find<Button>("BrowserUpdate").Visibility=failed?Visibility.Visible:Visibility.Collapsed;
  var check=Find<Button>("CheckUpdate");check.Content=failed?"重新检查":"检查更新";check.IsEnabled=failed||message==null;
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
 internal bool PrepareExit(){bool allowed=AllowLeave();if(allowed)HidePassword();return allowed;}
 MessageBoxResult Confirm(string text,MessageBoxButton buttons){var fallback=buttons==MessageBoxButton.YesNo?MessageBoxResult.No:MessageBoxResult.Cancel;return IsVisible?MessageBox.Show(this,text,"晚点名助手",buttons,MessageBoxImage.Warning,fallback):MessageBox.Show(text,"晚点名助手",buttons,MessageBoxImage.Warning,fallback);}
 void Hook(string name,Action action){Find<Button>(name).Click+=delegate{action();};}
 bool Busy(){if(IsBusy!=null&&IsBusy()){RefreshStatus("正在处理签到，请等待本次操作结束后再修改账号。");return true;}return false;}
 void MarkDirty(){if(loading)return;dirty=true;Find<TextBlock>("EditState").Text="有未保存的修改";}
 Config Snapshot(){return Store.Json.Deserialize<Config>(Store.Json.Serialize(config));}
 void SetupAccountPicker(){
  var picker=Find<Button>("AccountPicker");
  var panel=Find<Border>("AccountDropdown");
  var list=Find<ListBox>("AccountsList");
  var search=Find<TextBox>("AccountSearch");
  Hook("AccountPicker",delegate{
   if(panel.Visibility==Visibility.Visible){CloseAccountPicker();return;}
   panel.Visibility=Visibility.Visible;
   FilterAccounts();
   search.Focus();
  });
  search.TextChanged+=delegate{if(panel.Visibility==Visibility.Visible)FilterAccounts();};
  // 搜索和键盘导航只改变高亮，点击或按回车才确认切换。
  list.SelectionChanged+=delegate{
   if(loading||panel.Visibility==Visibility.Visible)return;
   var item=list.SelectedItem as ListBoxItem;
   if(item!=null)SelectAccount((string)item.Tag);
  };
  panel.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
   if(e.Key==Key.Escape){e.Handled=true;CloseAccountPicker();picker.Focus();}
   else if(e.Key==Key.Enter){
    e.Handled=true;
    if(list.SelectedItem!=null)ChooseAccount((ListBoxItem)list.SelectedItem);
   }else if(e.Key==Key.Down||e.Key==Key.Up){
    e.Handled=true;
    if(list.Items.Count==0)return;
    list.SelectedIndex=Math.Max(0,Math.Min(list.Items.Count-1,list.SelectedIndex+(e.Key==Key.Down?1:-1)));
    list.ScrollIntoView(list.SelectedItem);
   }
  };
  PreviewMouseDown+=delegate{if(!panel.IsMouseOver&&!picker.IsMouseOver)CloseAccountPicker();};
  panel.LostKeyboardFocus+=delegate(object sender,KeyboardFocusChangedEventArgs e){
   if(!panel.IsKeyboardFocusWithin&&e.NewFocus!=picker)CloseAccountPicker();
  };
  Deactivated+=delegate{CloseAccountPicker();};
  IsVisibleChanged+=delegate{if(!IsVisible)CloseAccountPicker();};
 }
 void FilterAccounts(){
  var list=Find<ListBox>("AccountsList");
  var text=Find<TextBox>("AccountSearch").Text;
  Find<TextBlock>("AccountSearchHint").Visibility=text.Length==0?Visibility.Visible:Visibility.Collapsed;
  var query=text.Trim();
  if(query.Length==0)list.Items.Filter=null;
  else{
   var matches=new HashSet<string>(config.Accounts.Where(a=>
    (a.Label??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0||
    (a.ApiAccount??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).Select(a=>a.Id));
   list.Items.Filter=item=>matches.Contains((string)((ListBoxItem)item).Tag);
  }
  Find<TextBlock>("NoAccountResults").Visibility=list.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
  RestoreSelection();
  if(list.SelectedIndex<0&&list.Items.Count>0)list.SelectedIndex=0;
  if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);
 }
 void CloseAccountPicker(){
  var panel=Find<Border>("AccountDropdown");
  if(panel.Visibility!=Visibility.Visible)return;
  panel.Visibility=Visibility.Collapsed;
  Find<TextBox>("AccountSearch").Clear();
  loading=true;
  Find<ListBox>("AccountsList").Items.Filter=null;
  RestoreSelection();
 }
 void ChooseAccount(ListBoxItem item){
  CloseAccountPicker();
  Find<Button>("AccountPicker").Focus();
  SelectAccount((string)item.Tag);
 }
 void RebuildList(string selected){
  CloseAccountPicker();
  loading=true;var list=Find<ListBox>("AccountsList");list.Items.Clear();accountRows.Clear();accountSuffixes.Clear();
  var captions=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for(int i=0;i<config.Accounts.Count;i++){
   var account=config.Accounts[i];
   string name=AccountName(account,i),suffix=MaskedLogin(account);
   if(!captions.Add(name+" "+suffix))suffix+=" #"+(i+1);
   accountSuffixes.Add(account.Id,suffix);
   var item=AccountListItem(account,name,suffix);
   accountRows.Add(account.Id,item);list.Items.Add(item);
  }
  var chosen=config.Accounts.FirstOrDefault(a=>a.Id==selected)??config.Accounts.FirstOrDefault();
  if(chosen!=null)list.SelectedItem=accountRows[chosen.Id];
  loading=false;LoadEditor(chosen);
 }
 static string AccountName(Account account,int index){
  if(String.IsNullOrWhiteSpace(account.Label)||String.Equals(account.Label,account.ApiAccount,StringComparison.OrdinalIgnoreCase))return "账号 "+(index+1);
  if(String.IsNullOrEmpty(account.ApiAccount)||account.Label.IndexOf(account.ApiAccount,StringComparison.OrdinalIgnoreCase)<0)return account.Label;
  return Regex.Replace(account.Label,Regex.Escape(account.ApiAccount),"••••",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 }
 static string MaskedLogin(Account account){
  string login=account.ApiAccount??"";
  int length=Math.Min(4,login.Length/2);
  return login.Length==0?"":"•••• "+login.Substring(login.Length-length);
 }
 ListBoxItem AccountListItem(Account account,string name,string suffix){
  var row=new Grid();
  row.ColumnDefinitions.Add(new ColumnDefinition());
  row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
  row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
  row.Children.Add(new TextBlock{
   Text=name,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center
  });
  var badge=new TextBlock{
   Text="✓",Tag="SuccessBadge",Visibility=Visibility.Collapsed,
   Foreground=new SolidColorBrush(Color.FromRgb(16,132,88)),
   FontSize=18,Margin=new Thickness(8,0,0,0)
  };
  Grid.SetColumn(badge,1);
  row.Children.Add(badge);
  var tail=new TextBlock{Text=suffix,FontSize=12,Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
  Grid.SetColumn(tail,2);row.Children.Add(tail);
  var item=new ListBoxItem{Content=row,Tag=account.Id,ToolTip=name};
  System.Windows.Automation.AutomationProperties.SetName(item,name+" "+suffix);
  item.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){e.Handled=true;ChooseAccount((ListBoxItem)sender);};
  return item;
 }
 void RestoreSelection(){
  loading=true;
  var list=Find<ListBox>("AccountsList");
  ListBoxItem item;
  list.SelectedItem=editingId!=null&&accountRows.TryGetValue(editingId,out item)&&list.Items.Contains(item)?item:null;
  loading=false;
 }
 void SelectAccount(string id){
  if(id==editingId&&!newAccount)return;if(Busy()||!AllowLeave()){RestoreSelection();return;}
  try{var staged=Snapshot();staged.SelectedId=id;Persist(staged);config.SelectedId=id;RebuildList(id);}
  catch{RestoreSelection();RefreshStatus("切换账号未保存，仍停留在原账号，请重试。");}
 }
 internal string ApplyCampusPositions(string qishan,string tongpan){
  if(Busy())return "请等待当前操作完成后再保存。";
  var q=CampusPositions.Normalize(qishan);var t=CampusPositions.Normalize(tongpan);
  if(q==null||t==null)return (q==null?"旗山":"铜盘")+"坐标无效。请按经度（−180 至 180）、纬度（−90 至 90）填写，用英文逗号分隔。";
  if(q==t)return "两个校区的坐标不能相同。";
  if(q==config.Campuses.Qishan&&t==config.Campuses.Tongpan)return null;
  try{Store.SaveCampusPositions(config,q,t);}
  catch(InvalidOperationException){return "账号或计划已变更。请重新打开助手再修改。";}
  catch{return "坐标未保存，请检查配置文件和磁盘空间。";}
  RefreshStatus("本机校区坐标已更新。");return null;
 }
 internal Window CampusDialog(){
  var dialog=new Window{Title="修改校区坐标",Width=488,SizeToContent=SizeToContent.Height,
   ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
   Background=Brushes.White,FontFamily=Root.FontFamily,FontSize=14,Foreground=Ink("#21354D")};
  if(IsVisible)dialog.Owner=this;
  NameScope.SetNameScope(dialog,new NameScope());
  var panel=new StackPanel{Margin=new Thickness(24)};dialog.Content=panel;
  panel.Children.Add(new TextBlock{Text="本机校区坐标",FontSize=20,FontWeight=FontWeights.SemiBold});
  panel.Children.Add(new TextBlock{Text="经度在前，纬度在后，用英文逗号分隔。保存后应用于本机相应校区的所有账号，包括以后从后台新增的账号。",
   Margin=new Thickness(0,8,0,0),TextWrapping=TextWrapping.Wrap,Foreground=Ink("#52657D"),LineHeight=21});
  Func<string,string,string,string,string,TextBox> field=(id,name,title,value,initial)=>{
   int count=config.Accounts.Count(a=>CampusPositions.Identify(a.Campus,a.FixedPosition)==id);
   panel.Children.Add(new TextBlock{Text=title+"  ·  "+count+" 个账号",Margin=new Thickness(0,17,0,6),FontWeight=FontWeights.SemiBold});
   var row=new DockPanel();panel.Children.Add(row);
   var box=new TextBox{Text=value,FontSize=15,MaxLength=80,Padding=new Thickness(9,7,9,7),VerticalContentAlignment=VerticalAlignment.Center};
   System.Windows.Automation.AutomationProperties.SetName(box,title+"经度和纬度");
   var reset=new Button{Content="恢复默认",ToolTip=initial,Padding=new Thickness(12,6,12,6),Margin=new Thickness(10,0,0,0),Style=Root.TryFindResource(typeof(Button)) as Style};
   reset.Click+=delegate{box.Text=initial;};
   DockPanel.SetDock(reset,Dock.Right);row.Children.Add(reset);row.Children.Add(box);
   dialog.RegisterName(name+"Point",box);dialog.RegisterName("Reset"+name,reset);
   return box;
  };
  var q=field("qishan","Qishan","旗山校区",config.Campuses.Qishan,Account.DefaultPosition);
  var t=field("tongpan","Tongpan","铜盘校区",config.Campuses.Tongpan,Account.TongpanPosition);
  var error=new TextBlock{Foreground=Ink("#AA3822"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
  panel.Children.Add(error);
  var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
  var cancel=new Button{Content="取消",IsCancel=true,MinWidth=82,Style=Root.TryFindResource(typeof(Button)) as Style};
  var save=new Button{Content="保存坐标",MinWidth=108,Margin=new Thickness(10,0,0,0),Style=Root.FindResource("Primary") as Style};
  var before=Store.Json.Serialize(config.Accounts);
  save.Click+=delegate{
   if(!Store.SameSnapshot(before,config.Accounts)){error.Text="账号已变更，请重新打开坐标设置核对。";return;}
   string message=ApplyCampusPositions(q.Text,t.Text);
   if(message==null)dialog.DialogResult=true;else error.Text=message;
  };
  dialog.RegisterName("SavePositions",save);
  actions.Children.Add(cancel);actions.Children.Add(save);panel.Children.Add(actions);
  return dialog;
 }
 void LoadCampus(Account account){
  string campus=account==null?"qishan":CampusPositions.Identify(account.Campus,account.FixedPosition);
  Find<RadioButton>("QishanCampus").IsChecked=campus=="qishan";
  Find<RadioButton>("TongpanCampus").IsChecked=campus=="tongpan";
  var hint=Find<TextBlock>("CampusHint");
  hint.Visibility=campus==""?Visibility.Visible:Visibility.Collapsed;
  hint.Text=account!=null&&CampusPositions.Normalize(account.FixedPosition)==null?"原位置无效，请选择校区后保存。":"当前沿用原自定义位置。选择校区并保存后将替换原位置。";
 }
 void CampusChanged(object sender,RoutedEventArgs args){
  if(loading)return;
  MarkDirty();
  var hint=Find<TextBlock>("CampusHint");
  if(hint.Visibility==Visibility.Visible)hint.Text="保存后将用所选校区替换原位置。";
 }
 string EditedPosition(Account original,out string campus){
  campus=Find<RadioButton>("QishanCampus").IsChecked==true?"qishan":
   Find<RadioButton>("TongpanCampus").IsChecked==true?"tongpan":"";
  string chosen=config.Campuses.Position(campus);
  if(original==null)return chosen;
  string current=CampusPositions.Normalize(original.FixedPosition);
  // 仅修改其他字段时不改写原值，也不把无效位置当作有效的旧自定义值。
  if(current!=null&&(current==chosen||(chosen==null&&CampusPositions.Identify(original.Campus,current)=="")))
   return original.FixedPosition;
  return chosen;
 }
 void LoadEditor(Account account){
  HidePassword();loading=true;newAccount=account==null;editingId=account==null?null:account.Id;
  Find<CheckBox>("SmsOnly").Visibility=newAccount?Visibility.Visible:Visibility.Collapsed;
  Find<CheckBox>("SmsOnly").IsChecked=false;
  Find<DockPanel>("SmsActions").Visibility=newAccount?Visibility.Collapsed:Visibility.Visible;
  Find<TextBox>("AccountLabel").Text=account==null?"":account.Label;
  Find<TextBox>("LoginAccount").Text=account==null?"":account.ApiAccount;Find<PasswordBox>("LoginPassword").Clear();
  BeginPlanEdit(account);
  string time=account==null?"21:05":account.Time;string[] t=(time??"21:05").Split(':');Find<TextBox>("HourPicker").Text=t.Length==2?t[0]:"21";Find<TextBox>("MinutePicker").Text=t.Length==2?t[1]:"05";
  Find<CheckBox>("AutoEnabled").IsChecked=account!=null&&account.Enabled;
  LoadCampus(account);
  Find<TextBlock>("EditorTitle").Text=account==null?"新增账号":"登录信息";
  Find<TextBlock>("CurrentAccount").ToolTip=account==null?null:"计划 API 账号 ID · "+account.Id;
  string name=account==null?"尚未选择账号":AccountName(account,config.Accounts.IndexOf(account));
  string suffix=account==null?"":accountSuffixes[account.Id];
  Find<TextBlock>("CurrentAccount").Text=name;
  Find<TextBlock>("CurrentAccountSuffix").Text=suffix;
  var picker=Find<Button>("AccountPicker");
  picker.IsEnabled=config.Accounts.Count>0;
  System.Windows.Automation.AutomationProperties.SetName(picker,"切换账号，"+name+" "+suffix);
  Find<Button>("RemoveAccount").IsEnabled=account!=null;Find<Button>("CheckNow").IsEnabled=account!=null;Find<Button>("Probe").IsEnabled=account!=null;
  dirty=false;Find<TextBlock>("EditState").Text="";loading=false;RefreshPasswordMask();RefreshCalendar();
 }
 bool SameEditor(Account account,string id,bool adding){return editingId==id&&newAccount==adding&&Object.ReferenceEquals(Selected,account)&&(account==null||config.Accounts.Any(a=>Object.ReferenceEquals(a,account)&&a.Id==id));}
 void DiscardEdits(){
  if(Busy())return;var account=Selected;string id=editingId;bool adding=newAccount;
  if(dirty&&Ask("放弃当前尚未保存的修改？",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
  if(Busy()||!SameEditor(account,id,adding))return;LoadEditor(account);
 }
 bool AllowLeave(){
  if(!AllowCloudLeave())return false;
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
  if(config.Accounts.Any(a=>a.Id!=editingId&&String.Equals(a.ApiAccount,login,StringComparison.OrdinalIgnoreCase))){RefreshStatus("该登录账号已存在，请从上方选择并编辑。");return false;}
  string hour=Find<TextBox>("HourPicker").Text.Trim(),minute=Find<TextBox>("MinutePicker").Text.Trim();int h,m;
  if(!Int32.TryParse(hour,out h)||!Int32.TryParse(minute,out m)||h<21||h>23||m<0||m>59){RefreshStatus("请输入 21:00–23:59 内的签到时间。");return false;}
  string campus;
  string position=EditedPosition(original,out campus);
  if(position==null){RefreshStatus("请选择签到校区后保存。");return false;}
  var password=Find<PasswordBox>("LoginPassword");
  if(newAccount&&password.Password.Length==0&&Find<CheckBox>("SmsOnly").IsChecked!=true){RefreshStatus("请填写登录密码，或勾选免填密码使用验证码登录。");return false;}
  try{
   Account updated=original==null?new Account{Id=Guid.NewGuid().ToString("N")}:Store.Json.Deserialize<Account>(Store.Json.Serialize(original));
   updated.Label=label;updated.ApiAccount=login;if(password.Password.Length>0)updated.ApiSecret=ApiBackend.Protect(password.Password);
   updated.Time=h.ToString("00",CultureInfo.InvariantCulture)+":"+m.ToString("00",CultureInfo.InvariantCulture);updated.Campus=campus;updated.FixedPosition=position;updated.Enabled=Find<CheckBox>("AutoEnabled").IsChecked==true;
   if(!MergeEdits(original,updated))return false;
   var staged=Snapshot();int index=staged.Accounts.FindIndex(a=>a.Id==updated.Id);if(index<0)staged.Accounts.Add(updated);else staged.Accounts[index]=updated;staged.SelectedId=updated.Id;Persist(staged);
   bool scheduleChanged=original==null||original.Time!=updated.Time||original.Enabled!=updated.Enabled||original.ApiSecret!=updated.ApiSecret;
   if(original==null)config.Accounts.Add(updated);else{original.Label=updated.Label;original.ApiAccount=updated.ApiAccount;original.ApiSecret=updated.ApiSecret;original.Time=updated.Time;original.Campus=updated.Campus;original.FixedPosition=updated.FixedPosition;original.Enabled=updated.Enabled;original.HeldDates=updated.HeldDates;}
   config.SelectedId=updated.Id;password.Clear();RebuildList(updated.Id);RefreshStatus(String.IsNullOrEmpty(updated.ApiSecret)?"账号设置已保存。点击「验证码登录」可获取短信。":"账号设置已保存，密码已加密保存在本机。");
   if(scheduleChanged&&AccountSaved!=null) {
    try{AccountSaved(updated);}catch{RefreshStatus("账号设置已保存，刷新签到计划失败。");}
   }
   return true;
  }catch{RefreshStatus("账号设置保存失败，原配置仍保留。请检查存储空间和权限后重试。");return false;}
 }
 void RemoveAccount(){
  if(Busy())return;var account=Selected;if(account==null)return;string id=account.Id;
  if(Ask(RemovalSummary(account),MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
  // 模态确认会处理计时器消息；返回后在同一 dispatcher 调用栈内重新核实，再同步移除。
  if(Busy())return;
  if(!SameEditor(account,id,false)||config.SelectedId!=id){RefreshStatus("账号选择已变化，本次未移除，请重新选择账号后操作。");return;}
  try{Remove(config,account);ForgetOverviewAccount(id);RebuildList(config.SelectedId);RefreshStatus("账号及其本地凭据、登录会话和历史已移除。");}
  catch{bool gone=!config.Accounts.Any(a=>a.Id==account.Id);if(gone){ForgetOverviewAccount(id);RebuildList(config.SelectedId);RefreshStatus("账号已移除；部分本地残留数据清理未完成，请检查文件权限。");}else RefreshStatus("移除失败，账号与原设置仍保留，请重试。");}
 }
 void Request(Action<Account> action){if(dirty){RefreshStatus("请先保存或放弃当前修改，再检查连接或签到。");return;}var account=Selected;if(account==null){RefreshStatus("请先新增并保存账号。");return;}if(action!=null)action(account);}
 public void RefreshStatus(string message){
  if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(delegate{RefreshStatus(message);}));return;}
  var feedback=Find<TextBlock>("Feedback");
  string text=SafeLog(message);
  feedback.Text=Regex.Replace(text,@"[\r\n\u0085\u2028\u2029]+"," ");
  ((ToolTip)feedback.ToolTip).Content=text;
  System.Windows.Automation.AutomationProperties.SetName(feedback,text);
  RefreshCalendar();
 }
 public static DateTime CalendarStart(DateTime now){return Store.CalendarFirstMonth(now);}
 void ChangeMonth(int step){DateTime target=month.AddMonths(step),now=Store.Now();if(target>=CalendarStart(now)&&target<=new DateTime(now.Year,now.Month,1)){month=target;RefreshCalendar();}}
 static string StateText(string state){if(state=="success")return "成功";if(state=="failed")return "失败";if(state=="pending")return "无结果记录";return state==null?"无记录":"未识别状态";}
 static string StateColor(string state){return state=="attention"?"#FFF0CE":state=="success"?"#E5F5EA":state=="failed"?"#FBEAEA":"#F4F6F9";}
 internal bool HasEdits{get{return dirty||cloudDirty;}}
 internal void PlanChanged(){
  var account=Selected;
  if(account!=null&&!dirty){
   BeginPlanEdit(account);
   Find<CheckBox>("AutoEnabled").IsChecked=account.Enabled;
   if(Rules.ValidTime(account.Time)){
    loading=true;
    try{Find<TextBox>("HourPicker").Text=account.Time.Substring(0,2);Find<TextBox>("MinutePicker").Text=account.Time.Substring(3);}
    finally{loading=false;}
   }
  }
  RefreshStatus(dirty?"已应用最新计划，未保存的账号草稿仍保留。":"自动签到计划已更新。");
 }
 public void RefreshCalendar(){
  if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(RefreshCalendar));return;}
  var now=Store.Now();calendarDay=now.Date;if(logDay!=now.Date)PopulateLogDates();var end=new DateTime(now.Year,now.Month,1);var first=CalendarStart(now);if(month>end)month=end;if(month<first)month=first;RefreshMonthChoices(first,end);RefreshAccountBadges(now);
  Find<Button>("PreviousMonth").IsEnabled=month>first;Find<Button>("NextMonth").IsEnabled=month<end;
  Dictionary<string,string> history=new Dictionary<string,string>();bool unreadable=false;var account=Selected;
  if(account!=null)try{history=ReadHistory(account)??new Dictionary<string,string>();}catch{unreadable=true;}
  var grid=Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid");grid.Children.Clear();int offset=((int)month.DayOfWeek+6)%7;
  int cells=((offset+DateTime.DaysInMonth(month.Year,month.Month)+6)/7)*7;grid.Rows=cells/7;grid.Height=grid.Rows*40;
  for(int i=0;i<cells;i++){
   DateTime date=month.AddDays(i-offset);string state=null;history.TryGetValue(date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out state);
   bool isToday=date.Date==now.Date;
   string status=account==null?"未选账号":unreadable?"读取失败":date.Date>now.Date&&state==null?"未到日期":StateText(state);string visibleState=unreadable?null:state;
   var detail=account==null||unreadable?null:LocalActivity.On(account,date);
   if(detail!=null&&detail.Code!=""&&(isToday||state!=null||detail.At.Length>0)){
    status=DescribeResult(detail)+" · 月历原记录："+StateText(state);
    if(detail.CrossDay)status+=" · "+detail.Started+" 至 "+detail.Finished;
    visibleState=DetailColor(detail);
   }
   var cell=new Border{
    Child=new TextBlock{
     Text=date.Day.ToString(CultureInfo.InvariantCulture),FontSize=16,
     FontWeight=isToday?FontWeights.Bold:FontWeights.Normal,
     HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center
    },
    CornerRadius=new CornerRadius(isToday?6:8),BorderThickness=new Thickness(1),
    Background=(Brush)new BrushConverter().ConvertFromString(StateColor(visibleState)),
    BorderBrush=(Brush)new BrushConverter().ConvertFromString(visibleState=="success"?"#66A67D":visibleState=="failed"?"#CF7774":"#DFE5ED")
   };
   if(isToday)cell=new Border{
    Child=cell,Background=Brushes.White,BorderBrush=new SolidColorBrush(Color.FromRgb(35,104,199)),
    BorderThickness=new Thickness(2),Padding=new Thickness(1),CornerRadius=new CornerRadius(9)
   };
   cell.Width=36;cell.Height=36;cell.Margin=new Thickness(2);
   if(!isToday&&date.Month!=month.Month)cell.Opacity=0.35;
   System.Windows.Automation.AutomationProperties.SetName(cell,date.ToString("yyyy年M月d日",CultureInfo.InvariantCulture)+" "+status);cell.ToolTip=date.ToString("yyyy年M月d日",CultureInfo.InvariantCulture)+" · "+status;grid.Children.Add(cell);
  }
  string today=null;history.TryGetValue(now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out today);
  var details=LocalActivity.Today(account);
  var stateLabel=Find<TextBlock>("TodayState");
  bool normal=account!=null&&!unreadable&&(details!=null&&details.Code!=""?details.Normal:today=="success");
  stateLabel.Foreground=Ink(normal?"#16784C":"#21354D");
  stateLabel.Text=account==null?"先新增一个账号":unreadable?"记录读取失败":details!=null&&details.Code!=""?DescribeResult(details):"今日 · "+StateText(today);
  if(normal&&details!=null&&details.Normal&&!details.Confirmed)stateLabel.Text="签到正常 · "+stateLabel.Text;
  stateLabel.ToolTip=details!=null&&details.Started!=""?details.Started+" 至 "+details.Finished+" · 月历原记录："+StateText(today):stateLabel.Text;
  seenGeneration=LocalActivity.Generation;
  RefreshPlanSummary(now);
  RefreshOverview();
 }
 void PopulateLogDates(){
  if(logPaused)return;
  bool followToday=selectedLogDate==null||selectedLogDate==logDay.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
  logDay=Store.Now().Date;
  var dates=Enumerable.Range(0,logPreferences.Days).Select(i=>logDay.AddDays(-i).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)).ToArray();
  if(followToday||!dates.Contains(selectedLogDate))selectedLogDate=dates[0];
  var panel=Find<WrapPanel>("LogDates");
  panel.Children.Clear();
  foreach(string date in dates){
   string chosen=date;
   DateTime day=DateTime.ParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture);
   var button=new Button{
    Content=day==logDay?"今天":day.ToString("M/d",CultureInfo.InvariantCulture),
    Tag=date,ToolTip=date,Padding=new Thickness(7,6,7,6),Margin=new Thickness(0,0,6,7)
   };
   System.Windows.Automation.AutomationProperties.SetName(button,date+" 日志");
   button.Click+=delegate{selectedLogDate=chosen;RefreshLogButtons();ResetLogs();};
   panel.Children.Add(button);
  }
  RefreshLogButtons();
  ResetLogs();
 }
 void RefreshLogButtons(){
  foreach(Button button in Find<WrapPanel>("LogDates").Children){
   bool selected=String.Equals(button.Tag as string,selectedLogDate,StringComparison.Ordinal);
   button.BorderThickness=new Thickness(selected?2:1);
   button.Background=(Brush)new BrushConverter().ConvertFromString(selected?"#E5EDF8":"#FFFFFF");
  }
 }
 internal string SafeLog(string value){return LogRedactor()(value);}
 // 旧日志没有可靠的引号、转义和字段分隔规则。保留第一个敏感键之前的诊断，隐藏后续内容。
 static readonly Regex SensitiveLogField=new Regex(
  @"(account|username|password|passwd|token|secret|cookie|authorization|api[_-]?key|账号|用户名|密码|验证码|密钥)[\\'""\s]*[:=：][\s\S]*",
  RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
 // 在 UI 线程截取当前凭据，后台只做字符串处理，不访问控件和正在编辑的账号集合。
 Func<string,string> LogRedactor(){
  var masks=new Dictionary<string,string>();
  foreach(var account in config.Accounts){
   if(!String.IsNullOrEmpty(account.ApiAccount))masks[account.ApiAccount]="[账号已隐藏]";
   if(!String.IsNullOrEmpty(account.ApiSecret))masks[account.ApiSecret]="[凭据已隐藏]";
  }
  string password=Find<PasswordBox>("LoginPassword").Password;if(password.Length>0)masks[password]="[密码已隐藏]";
  string revealed=Find<TextBox>("RevealedPassword").Text;if(revealed.Length>0)masks[revealed]="[密码已隐藏]";
  if(config.Cloud!=null&&!String.IsNullOrEmpty(config.Cloud.ProtectedToken))masks[config.Cloud.ProtectedToken]="[凭据已隐藏]";
  var replacements=masks.OrderByDescending(pair=>pair.Key.Length).ToArray();
  return delegate(string value){
   // 先识别键，避免账号或密码恰好与字段名相同，替换后漏掉字段值。
   string text=SensitiveLogField.Replace(value??"","$1=[已隐藏]");
   text=Regex.Replace(text,@"(?i)[a-f0-9]{64,}","[密钥已隐藏]");
   foreach(var pair in replacements)text=text.Replace(pair.Key,pair.Value);
   return text;
  };
 }
 public static void Render(string dir,Config config){Directory.CreateDirectory(dir);var view=new Dashboard(config);view.Persist=delegate{};view.Width=1160;view.Height=820;for(int i=0;i<3;i++){view.Find<TabControl>("MainTabs").SelectedIndex=i;view.Root.Measure(new Size(1160,820));view.Root.Arrange(new Rect(0,0,1160,820));view.Root.UpdateLayout();var bitmap=new RenderTargetBitmap(1160,820,96,96,PixelFormats.Pbgra32);bitmap.Render(view.Root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(Path.Combine(dir,new[]{"calendar","accounts","logs"}[i]+".png")))encoder.Save(stream);}view.Close();}
}
}
