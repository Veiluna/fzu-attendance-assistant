using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FzuAttendance {
static class DashboardTests {
 static int checks;
 static void Require(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static void Click(Dashboard view,string name){view.Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
 public static void Run(){checks=0;string root=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"fzu-ui-"+Guid.NewGuid().ToString("N").Substring(0,8));System.IO.Directory.CreateDirectory(root);Store.SetTestRoot(root);Store.Clock=delegate{return new DateTime(2026,12,7,22,0,0);};try{UpdateSourceSettings();UpdateSourceRaces();UpdateInstallHash();UpdateButtonQueue();RunCore();CompactWindowAndCalendar();RedesignedControls();PasswordAndCalendarReview();CloudSettings();ScopeNavigation();AccountOverflow();Console.WriteLine("DashboardTests: "+checks+" checks passed");}finally{Store.SetTestRoot(null);Store.Clock=null;System.IO.Directory.Delete(root,true);}}
 static void PickerKey(TextBox search,Key key){
  search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(search),Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
 }
 static void AccountOverflow(){
  Store.Clock=delegate{return new DateTime(2027,5,7,22,0,0);};
  var accounts=Enumerable.Range(1,200).Select(i=>new Account{Label="测试账号"+i+new string('长',45),ApiAccount="offline-wide-"+i.ToString("D4")}).ToList();
  accounts[0].Label=accounts[1].Label="同名备注";
  accounts[2].ApiAccount="123";
  accounts[3].Label=accounts[4].Label="相同尾号";
  accounts[4].ApiAccount="different-login-0004";
  accounts[5].Label="备用 "+accounts[5].ApiAccount;
  var config=new Config{Accounts=accounts,SelectedId=accounts.Last().Id};
  var view=new Dashboard(config);
  int writes=0;view.Persist=delegate{writes++;};
  view.Ask=delegate{return MessageBoxResult.Cancel;};
  try{
   view.Width=view.MinWidth;view.Height=view.MinHeight;
   view.ShowActivated=false;view.ShowInTaskbar=false;view.Show();view.UpdateLayout();
   var list=view.Find<ListBox>("AccountsList");
   var search=view.Find<TextBox>("AccountSearch");
   var picker=view.Find<Button>("AccountPicker");
   Require(picker!=null&&picker.IsVisible&&!list.IsVisible&&view.Find<TextBlock>("CurrentAccount").Text==accounts.Last().Label,"收起时只显示当前账号");
   Require(!Descendants(view.Root).OfType<TextBlock>().Any(b=>b.Text=="各账号独立"||b.Text=="全局功能"),"去掉侧栏两组文字");
   Click(view,"AccountPicker");view.UpdateLayout();
   view.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(delegate{}));
   var selected=(ListBoxItem)list.SelectedItem;
   var top=selected.TranslatePoint(new Point(),list).Y;
   Require(list.IsVisible&&list.ActualHeight>0&&list.ActualHeight<=300&&ScrollViewer.GetVerticalScrollBarVisibility(list)==ScrollBarVisibility.Auto&&ScrollViewer.GetHorizontalScrollBarVisibility(list)==ScrollBarVisibility.Disabled,"下拉列表高度受限且仅纵向滚动");
   Require(top>=-1&&top+selected.ActualHeight<=list.ActualHeight+1,"打开时滚动至末尾的当前账号");
   RequireCalendarFits(view);
   search.Text=" 同名备 ";
   Require(list.Items.Count==2&&list.SelectedIndex==0,"按备注筛选并高亮首项");
   for(int i=0;i<2;i++){
    var text=String.Join(" ",Descendants((ListBoxItem)list.Items[i]).OfType<TextBlock>().Select(b=>b.Text));
    Require(text.Contains("同名备注")&&text.Contains((i+1).ToString("D4"))&&!text.Contains("offline"),"同名账号显示脱敏尾号");
   }
   PickerKey(search,Key.Down);Require(list.SelectedIndex==1&&config.SelectedId==accounts.Last().Id&&writes==0,"上下键仅移动高亮");
   PickerKey(search,Key.Up);Require(list.SelectedIndex==0,"上移高亮");
   search.Text="不存在";view.UpdateLayout();PickerKey(search,Key.Enter);
   Require(list.Items.Count==0&&view.Find<TextBlock>("NoAccountResults").IsVisible&&writes==0,"空结果不能误切换");
   search.Text="123";
   Require(!Descendants((ListBoxItem)list.Items[0]).OfType<TextBlock>().Any(b=>b.Text.Contains("123")),"短登录账号也不显示明文");
   search.Text="相同尾号";
   Require(list.Items.Count==2&&list.Items.Cast<ListBoxItem>().Select(item=>System.Windows.Automation.AutomationProperties.GetName(item)).Distinct().Count()==2,"同名且尾号相同也可区分");
   search.Text="备用";
   Require(!Convert.ToString(((ListBoxItem)list.Items[0]).ToolTip).Contains(accounts[5].ApiAccount),"备注中的完整登录账号在列表提示中同样隐藏");
   search.Text="OFFLINE-WIDE-0002";
   Require(list.Items.Count==1&&(string)((ListBoxItem)list.Items[0]).Tag==accounts[1].Id,"登录账号支持忽略大小写搜索");
   PickerKey(search,Key.Escape);
   Require(!list.IsVisible&&search.Text==""&&!search.CanUndo&&list.SelectedIndex==199&&writes==0,"Esc 取消并清除搜索历史");
   Click(view,"AccountPicker");search.Text="0002";PickerKey(search,Key.Enter);
   Require(!list.IsVisible&&config.SelectedId==accounts[1].Id&&writes==1&&view.Find<TextBlock>("CurrentAccountSuffix").Text.Contains("0002"),"回车切换一次并更新当前尾号");
   view.ReadHistory=a=>new Dictionary<string,string>{{"2027-05-07",a==accounts[1]?"success":"pending"}};
   Click(view,"AccountPicker");search.Text="0001";view.RefreshCalendar();PickerKey(search,Key.Escape);
   Require(view.Find<TextBlock>("CurrentAccountSuccess").IsVisible&&HasSuccessBadge((ListBoxItem)list.Items[1]),"过滤期间仍能更新当前账号绿勾");
   Click(view,"SettingsNav");view.UpdateLayout();
   var save=view.Find<Button>("SaveAccount");
   Require(save.IsVisible&&save.TranslatePoint(new Point(0,save.ActualHeight),view.Root).Y<view.Root.ActualHeight,"小窗口设置页无需滚动即可保存");
   view.Find<TextBox>("AccountLabel").Text="未保存备注";
   Click(view,"AccountPicker");search.Text="0001";PickerKey(search,Key.Enter);
   Require(view.HasEdits&&view.Find<TextBox>("AccountLabel").Text=="未保存备注"&&config.SelectedId==accounts[1].Id&&list.SelectedIndex==1&&writes==1,"取消确认后恢复原选择并保护草稿");
   view.Ask=delegate{return MessageBoxResult.No;};
   Click(view,"AccountPicker");search.Text="相同尾号";view.UpdateLayout();
   ((ListBoxItem)list.Items[1]).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent});
   Require(!list.IsVisible&&config.SelectedId==accounts[4].Id&&writes==2&&!view.HasEdits,"鼠标点选按账号 ID 切换且仅保存一次");
   Click(view,"AddAccount");view.UpdateLayout();
   Require(list.SelectedIndex==-1&&!view.Find<Button>("CheckNow").IsEnabled&&view.Find<TextBlock>("EditorTitle").Text=="新增账号","新增时取消旧选择并禁用签到");
  }finally{view.Ask=delegate{return MessageBoxResult.No;};view.Close();}
 }
 static void ScopeNavigation(){
  var a=new Account{Label="甲",ApiAccount="offline-nav-a"};
  var b=new Account{Label="乙",ApiAccount="offline-nav-b"};
  var config=new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id};
  var view=new Dashboard(config);view.Persist=delegate{};
  try{
   view.ShowActivated=false;view.ShowInTaskbar=false;view.Show();view.UpdateLayout();
   var tabs=view.Find<TabControl>("MainTabs");
   var list=view.Find<ListBox>("AccountsList");
   var pages=new[]{"CalendarNav","SettingsNav","LogsNav","CloudNav"};
   for(int i=0;i<pages.Length;i++){
    var nav=view.Find<Button>(pages[i]);
    Require(nav!=null&&nav.IsVisible&&nav.IsTabStop,"四个分组入口均可见并支持键盘");
    Click(view,pages[i]);view.UpdateLayout();
    Require(pages.Select(n=>view.Find<Button>(n)).Single(button=>((Border)button.Template.FindName("Indicator",button)).Visibility==Visibility.Visible)==nav,"只有活动页面的分组入口高亮");
    Require(tabs.SelectedIndex==i&&view.Find<TextBlock>("PageTitle").Text==(string)((TabItem)tabs.Items[i]).Header,"导航和标题一致");
    Require(view.Find<TextBlock>("ScopeLabel").Text==(i<2?"当前账号":"全局"),"页头显示作用范围");
    foreach(string name in new[]{"AccountPicker","AddAccount","CurrentAccount","PlanState","Probe","CheckNow"})
     Require(view.Find<FrameworkElement>(name).IsVisible==(i<2),"全局页隐藏账号选择、状态和操作 "+name);
    if(i==0)list.SelectedIndex=1;
    if(i==1){Require(view.Find<TextBlock>("CurrentAccount").Text==b.Label,"账号页共用所选账号");Click(view,"AccountPicker");}
    if(i>=2)Require(!list.IsVisible,"进入全局页关闭下拉列表");
    if(i>=2)Require(view.Find<TextBlock>("GlobalHint").Text.Contains("所有账号"),"全局页明确覆盖所有账号");
   }
   view.Find<CheckBox>("CloudEnabled").IsChecked=true;
   view.Ask=delegate{return MessageBoxResult.Cancel;};Click(view,"CalendarNav");view.UpdateLayout();
   Require(tabs.SelectedIndex==3&&!list.IsVisible&&view.Find<TextBlock>("ScopeLabel").Text=="全局","取消离开同步页后恢复全局标题和导航");
   view.Ask=delegate{return MessageBoxResult.No;};Click(view,"SettingsNav");view.UpdateLayout();
   Require(view.Find<Button>("AccountPicker").IsVisible&&list.SelectedIndex==1&&config.SelectedId==b.Id,"返回账号页仍是原账号");
   view.Find<TextBox>("AccountLabel").Text="编辑中";
   view.Ask=delegate{return MessageBoxResult.Cancel;};Click(view,"CloudNav");view.UpdateLayout();
   Require(tabs.SelectedIndex==1&&view.Find<Button>("AccountPicker").IsVisible&&view.Find<TextBlock>("ScopeLabel").Text=="当前账号"&&view.HasEdits,"取消切页保留账号视图和草稿");
  }finally{view.Ask=delegate{return MessageBoxResult.No;};view.Close();}
 }
 static void CloudSettings(){
  var a=new Account{Label="测试甲",ApiAccount="fake-cloud-a"};var b=new Account{Label="测试乙",ApiAccount="fake-cloud-b"};
  var config=new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id};
  var view=new Dashboard(config);view.Persist=delegate{};
  var tabs=view.Find<TabControl>("MainTabs");
  var enabled=view.Find<CheckBox>("CloudEnabled");var url=view.Find<TextBox>("CloudUrl");
  var id=view.Find<TextBox>("CloudDevice");var key=view.Find<PasswordBox>("CloudToken");
  var status=view.Find<TextBlock>("CloudMessage");var sync=view.Find<Button>("SyncNow");
  string token=new string('a',64),target="https://sync.example.test",sent=null;
  int saves=0;var modes=new List<string>();view.SyncCloud=modes.Add;
  view.SaveCloud=delegate(bool on,string address,string device,string secret){
   saves++;sent=secret;view.LoadCloud(on,on?address:"",on?device:"school-pc",on);
  };
  try{
   Require(tabs.Items.Cast<TabItem>().Select(tab=>tab.Header as string).SequenceEqual(new[]{"签到月历","账号设置","最近七天日志","云端同步"}),"云端同步追加到原页面之后");
   tabs.SelectedIndex=3;
   view.LoadCloud(true,"https://sync.example.test","school-pc",true,true);
   var share=view.Find<CheckBox>("ShareLabels");
   int updates=0;
   view.SaveLabelSharing=on=>{updates++;return true;};
   Require(share.IsEnabled&&share.IsChecked==false,"双钥绑定后可单独授权同步备注，默认关闭");
   view.Ask=delegate{return MessageBoxResult.No;};
   share.IsChecked=true;share.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Require(!share.IsChecked.Value&&updates==0,"拒绝确认不发送备注");
   view.Ask=delegate{return MessageBoxResult.Yes;};
   share.IsChecked=true;share.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Require(share.IsChecked.Value&&updates==1&&!view.HasEdits,"选择同步备注后立即保存");
   share.IsChecked=false;share.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Require(!share.IsChecked.Value&&updates==2,"撤销授权");
   Require(view.Find<Button>("ManageDevice").IsEnabled&&!enabled.IsEnabled&&!url.IsEnabled&&sync.IsEnabled,"双钥由设备管理维护，仍可立即同步");
   view.LoadCloud(false,"","school-pc",false);
   Require(!share.IsEnabled,"未绑定禁止同步备注");
   Require(enabled.IsEnabled&&view.Find<Button>("ManageDevice").IsEnabled,"未绑定时可注册或使用旧入口");
   Require(!view.HasEdits&&enabled.IsChecked==false&&!sync.IsEnabled&&id.Text=="school-pc","初始禁用且没有草稿");
   view.ShowActivated=false;view.ShowInTaskbar=false;view.Show();view.UpdateLayout();
   var scroll=view.Find<ScrollViewer>("CloudScroll");
   Require(scroll.ScrollableHeight==0&&scroll.ScrollableWidth==0,"默认窗口可直接看到保存按钮");
   enabled.IsChecked=true;url.Text="http://sync.example.test";key.Password=token;Click(view,"SaveCloudSettings");
   Require(saves==0&&view.HasEdits&&!sync.IsEnabled,"拒绝明文地址，草稿不能用于同步");
   foreach(string address in new[]{"https://sync.example.test:0","https://sync.example.test/path","https://u@sync.example.test","https://sync.example.test?query"}){
    url.Text=address;key.Password=token;Click(view,"SaveCloudSettings");
    Require(saves==0,"拒绝错误端口、非根路径、账号信息和查询参数");
   }
   url.Text=target;Require(key.Password=="","变更地址后清理已输入的设备密钥");
   key.Password="bad";Click(view,"SaveCloudSettings");Require(saves==0,"拒绝无效密钥");
   key.Password=token;Click(view,"SaveCloudSettings");
   Require(saves==1&&sent==token&&!view.HasEdits&&key.Password==""&&sync.IsEnabled,"保存成功后清空密钥输入框，允许同步");
   Require(view.Find<TextBlock>("CloudTokenHint").Text.Contains("留空"),"已保存密钥不回填，提示留空保留");
   Click(view,"SyncNow");Click(view,"UseLocalPlan");Require(modes.SequenceEqual(new[]{"normal"}),"无冲突时只允许普通同步");
   view.CloudStatus("Authorization: Bearer "+token+" "+a.ApiAccount,true);
   Require(!status.Text.Contains(token)&&!status.Text.Contains(a.ApiAccount)&&!view.SafeLog("token="+token).Contains(token),"同步状态和日志隐藏账号与令牌");
   Require(view.Find<WrapPanel>("CloudConflict").Visibility==Visibility.Visible,"冲突时展示两种处理选项");
   view.CloudStatus("本机和云端都修改了计划，请选择要保留的版本。",true);view.UpdateLayout();
   Require(scroll.ScrollableHeight==0,"默认窗口的冲突操作和保存按钮均完整显示");
   view.Width=view.MinWidth;view.Height=view.MinHeight;view.UpdateLayout();
   Require(scroll.ScrollableWidth==0&&scroll.VerticalScrollBarVisibility==ScrollBarVisibility.Auto&&
    view.Find<Button>("UseRemotePlan").ActualWidth>0&&view.Find<Button>("SaveCloudSettings").ActualWidth>0,"最小窗口支持纵向滚动，操作无需水平滚动");
   view.Ask=delegate{return MessageBoxResult.No;};Click(view,"UseRemotePlan");Require(modes.Count==1,"冲突处理可放弃");
   view.Ask=delegate{view.CloudStatus("冲突已变化",true);return MessageBoxResult.Yes;};Click(view,"UseLocalPlan");
   Require(modes.Count==1,"确认期间冲突已更新，不再执行旧请求");
   view.Ask=delegate{return MessageBoxResult.Yes;};Click(view,"UseLocalPlan");view.CloudStatus("再次冲突",true);Click(view,"UseRemotePlan");
   Require(modes.SequenceEqual(new[]{"normal","local","remote"}),"二次确认后分别使用本机和云端计划");
   view.CloudStatus("同步完成",false);id.Text="other-pc";Click(view,"SaveCloudSettings");Click(view,"SyncNow");
   Require(saves==1&&modes.Count==3&&view.HasEdits,"设备 ID 变更时不复用旧密钥");
   id.Text="school-pc";url.Text="https://other.example.test";Click(view,"SaveCloudSettings");
   Require(saves==1,"更换地址不能复用旧密钥");
   key.Password=token;view.Ask=delegate{return MessageBoxResult.Cancel;};tabs.SelectedIndex=0;view.Find<ListBox>("AccountsList").SelectedIndex=1;
   Require(tabs.SelectedIndex==3&&config.SelectedId==a.Id&&!view.PrepareExit()&&key.Password==token,"取消离开时保留设置草稿、页面和当前账号");
   view.Ask=delegate{return MessageBoxResult.No;};tabs.SelectedIndex=1;
   Require(!view.HasEdits&&tabs.SelectedIndex==1&&url.Text==target&&key.Password=="","放弃云端草稿恢复保存值并清除密钥");
   view.Find<TextBox>("AccountLabel").Text="账号草稿";view.Ask=delegate{return MessageBoxResult.Cancel;};tabs.SelectedIndex=3;
   Require(tabs.SelectedIndex==1&&view.HasEdits&&view.Find<TextBox>("AccountLabel").Text=="账号草稿","进入云端同步前保护账号草稿");
   view.Ask=delegate{return MessageBoxResult.No;};tabs.SelectedIndex=3;
   enabled.IsChecked=false;Click(view,"SaveCloudSettings");Require(saves==1&&view.HasEdits,"取消解绑保留已保存设置");
   view.Ask=delegate{return MessageBoxResult.Yes;};Click(view,"SaveCloudSettings");
   Require(saves==2&&sent==""&&!view.HasEdits&&url.Text==""&&!sync.IsEnabled,"确认解绑时不重发密钥");
   enabled.IsChecked=true;url.Text=target;key.Password=token;
   view.SaveCloud=delegate{throw new InvalidOperationException(token);};
   Require(!view.PrepareExit()&&view.HasEdits&&!status.Text.Contains(token),"保存异常不丢失草稿、不显示异常详情");
  }finally{view.Ask=delegate{return MessageBoxResult.No;};view.Close();}
 }
 static void UpdateSourceSettings(){
  string settings=Store.FilePath("settings.json");System.IO.File.WriteAllText(settings,"{\"Accounts\":[],\"SkippedUpdateVersion\":\"8.0.0\"}");
  var compatible=Store.Read();Require(compatible.UpdateSource==UpdateClient.DefaultSource&&compatible.SkippedUpdateVersion=="8.0.0","既有多账号配置缺少来源时采用自己的仓库");
  compatible.UpdateSource="other/persisted";Store.Save(compatible);Require(Store.Read().UpdateSource=="other/persisted","更新来源持久化往返");
  var config=new Config{SkippedUpdateVersion="9.0.0"};var view=new Dashboard(config);int changes=0;view.UpdateSourceChanged=delegate{changes++;};
  Require(config.UpdateSource==UpdateClient.DefaultSource&&view.Find<TextBlock>("CurrentUpdateSource").Text.Contains(UpdateClient.DefaultSource),"默认来源显示自己的仓库");
  view.Find<TextBox>("UpdateSourceInput").Text="other/project";
  Require(config.UpdateSource==UpdateClient.DefaultSource&&view.Find<TextBlock>("UpdateSourceState").Text.Contains("未保存"),"来源草稿不提前生效且明确标示");
  view.Persist=delegate{throw new System.IO.IOException("private-error");};Click(view,"SaveUpdateSource");
  Require(config.UpdateSource==UpdateClient.DefaultSource&&config.SkippedUpdateVersion=="9.0.0"&&changes==0,"来源保存失败不切源、不清跳过版本、不发通知");
  Config saved=null;view.Persist=delegate(Config staged){saved=Store.Json.Deserialize<Config>(Store.Json.Serialize(staged));};Click(view,"SaveUpdateSource");
  Require(config.UpdateSource=="other/project"&&saved.UpdateSource=="other/project"&&saved.SkippedUpdateVersion==""&&config.SkippedUpdateVersion==""&&changes==1,"持久化成功后切源并清理旧跳过版本");
  config.SkippedUpdateVersion="10.0.0";Click(view,"SaveUpdateSource");Require(config.SkippedUpdateVersion=="10.0.0"&&changes==1,"同源保存保留跳过版本");
  view.Find<TextBox>("UpdateSourceInput").Text="https://evil.test/a/b";Click(view,"SaveUpdateSource");Require(config.UpdateSource=="other/project"&&changes==1,"非法来源不能覆盖生效来源");
  Click(view,"DefaultUpdateSource");Require(config.UpdateSource==UpdateClient.DefaultSource&&changes==2&&saved.UpdateSource==UpdateClient.DefaultSource,"恢复默认也先保存再生效");
  view.Close();
 }
 static UpdateCoordinator FakeUpdate(Config config,Action<string> status){
  var flow=new UpdateCoordinator(config);flow.Current=new Version(1,0,0);flow.Status=status;flow.Log=delegate{};flow.IsQuit=delegate{return false;};flow.SetUpdating=delegate{};flow.Persist=delegate{};flow.Prompt=delegate{return System.Windows.Forms.DialogResult.OK;};flow.Interrupt=delegate{return System.Threading.Tasks.Task.FromResult(true);};flow.PrepareExit=delegate{return true;};flow.Install=delegate{};flow.Quit=delegate{};return flow;
 }
 static ReleaseUpdate FakeRelease(){return new ReleaseUpdate{Version=new Version(9,0,0)};}
 static void UpdateSourceRaces(){
  var config=new Config();int prompts=0,downloads=0,installs=0;string status="";
  var pending=new System.Threading.Tasks.TaskCompletionSource<ReleaseUpdate>();var flow=FakeUpdate(config,delegate(string value){status=value;});flow.Latest=delegate{return pending.Task;};flow.Prompt=delegate{prompts++;return System.Windows.Forms.DialogResult.OK;};flow.Download=delegate{downloads++;return System.Threading.Tasks.Task.FromResult("fake.exe");};flow.Install=delegate{installs++;};
  var task=flow.Check(true);config.UpdateSource="other/project";flow.SourceChanged();config.UpdateSource=UpdateClient.DefaultSource;flow.SourceChanged();pending.SetResult(FakeRelease());task.GetAwaiter().GetResult();Require(prompts==0&&downloads==0&&installs==0,"切源再切回也使旧后台响应失效");
  flow.Latest=delegate{return System.Threading.Tasks.Task.FromResult(FakeRelease());};flow.Prompt=delegate{config.UpdateSource="other/project";flow.SourceChanged();return System.Windows.Forms.DialogResult.Ignore;};task=flow.Check(false);task.GetAwaiter().GetResult();Require(config.SkippedUpdateVersion==""&&downloads==0,"模态期间切源不能把旧源版本写入新源或下载");
  flow.Prompt=delegate{return System.Windows.Forms.DialogResult.OK;};var download=new System.Threading.Tasks.TaskCompletionSource<string>();flow.Download=delegate{downloads++;return download.Task;};task=flow.Check(false);config.UpdateSource=UpdateClient.DefaultSource;flow.SourceChanged();download.SetResult("fake.exe");task.GetAwaiter().GetResult();Require(installs==0,"下载期间切源不能安装旧来源");
  flow.Download=delegate{return System.Threading.Tasks.Task.FromResult("fake.exe");};flow.PrepareExit=delegate{config.UpdateSource="other/project";flow.SourceChanged();return true;};task=flow.Check(false);task.GetAwaiter().GetResult();Require(installs==0,"退出保存模态后再次验证来源");
  flow.PrepareExit=delegate{return true;};var interrupted=new System.Threading.Tasks.TaskCompletionSource<bool>();flow.Interrupt=delegate{return interrupted.Task;};task=flow.Check(false);config.UpdateSource=UpdateClient.DefaultSource;flow.SourceChanged();interrupted.SetResult(true);task.GetAwaiter().GetResult();Require(installs==0,"中断签到等待结束后也重新核实来源");
  flow=FakeUpdate(config,delegate(string value){status=value;});flow.Latest=delegate{return System.Threading.Tasks.Task.FromResult(FakeRelease());};flow.Prompt=delegate{return System.Windows.Forms.DialogResult.Ignore;};flow.Persist=delegate{throw new System.IO.IOException();};config.SkippedUpdateVersion="8.0.0";flow.Check(false).GetAwaiter().GetResult();Require(config.SkippedUpdateVersion=="8.0.0"&&status.Contains("更新未完成"),"跳过版本保存失败保留原值并提示");config.SkippedUpdateVersion="";
  var first=new System.Threading.Tasks.TaskCompletionSource<ReleaseUpdate>();var sources=new List<string>();string promptedSource=null;flow=FakeUpdate(config,delegate(string value){status=value;});flow.Latest=delegate(string source){sources.Add(source);return sources.Count==1?first.Task:System.Threading.Tasks.Task.FromResult(FakeRelease());};flow.Prompt=delegate(Version version,string source){prompts++;promptedSource=source;return System.Windows.Forms.DialogResult.Cancel;};task=flow.Check(true);config.UpdateSource=UpdateClient.DefaultSource;flow.SourceChanged();flow.Check(false).GetAwaiter().GetResult();first.SetResult(FakeRelease());task.GetAwaiter().GetResult();Require(sources.Count==2&&sources[1]==UpdateClient.DefaultSource,"旧请求中托盘或手动检查排队绑定新源");Require(promptedSource==UpdateClient.DefaultSource,"新检查提示绑定新源");
 }
 static ReleaseUpdate ParsedRelease(string source,string hash){
  string json="{\"draft\":false,\"prerelease\":false,\"tag_name\":\"v9.0.0\",\"assets\":[{\"name\":\"FzuAttendanceAssistant-Setup-9.0.0.exe\",\"state\":\"uploaded\",\"browser_download_url\":\"https://github.com/"+source+"/releases/download/v9.0.0/FzuAttendanceAssistant-Setup-9.0.0.exe\",\"digest\":\"sha256:"+hash+"\"}]}";
  return UpdateClient.Parse(json,source);
 }
 static void UpdateInstallHash(){
  UpdateCacheOwnership();
  var config=new Config();string status="",downloadedSource=null,installedHash=null,installedPath=null;int installs=0;
  var flow=FakeUpdate(config,delegate(string value){status=value;});
  string originalHash=new string('A',64),otherHash=new string('b',64);
  flow.Latest=delegate(string source){return System.Threading.Tasks.Task.FromResult(ParsedRelease(source,source==UpdateClient.DefaultSource?originalHash:otherHash));};
  flow.Download=delegate(ReleaseUpdate release){downloadedSource=release.Source;return System.Threading.Tasks.Task.FromResult("same-version.exe");};
  flow.Install=delegate(string path,string hash){installedPath=path;installedHash=hash;installs++;};
  flow.Check(false).GetAwaiter().GetResult();Require(installs==1&&downloadedSource==UpdateClient.DefaultSource&&installedHash==originalHash&&installedPath=="same-version.exe","安装交接原样传递默认来源真实发布解析所得的预期哈希");
  config.UpdateSource="other/project";flow.SourceChanged();flow.Check(false).GetAwaiter().GetResult();Require(installs==2&&downloadedSource=="other/project"&&installedHash==otherHash&&installedHash!=originalHash,"同版本同文件名切源后交接新来源预期哈希，不沿用旧来源哈希");
 }
 static void UpdateCacheOwnership(){
  var config=new Config();var flow=FakeUpdate(config,delegate{});
  flow.Latest=delegate{return System.Threading.Tasks.Task.FromResult(FakeRelease());};
  string installer=null;
  flow.Download=delegate{
   string dir=System.IO.Path.Combine(Store.FilePath("updates"),"download-"+Guid.NewGuid().ToString("N"));
   System.IO.Directory.CreateDirectory(dir);installer=System.IO.Path.Combine(dir,"FzuAttendanceAssistant-Setup-9.0.0.exe");System.IO.File.WriteAllText(installer,"offline fixture");
   return System.Threading.Tasks.Task.FromResult(installer);
  };
  flow.PrepareExit=delegate{return false;};flow.Check(false).GetAwaiter().GetResult();
  Require(!System.IO.Directory.Exists(System.IO.Path.GetDirectoryName(installer)),"取消安装应释放已下载的包和目录");
  flow.PrepareExit=delegate{config.UpdateSource="other/project";flow.SourceChanged();return true;};flow.Check(false).GetAwaiter().GetResult();
  Require(!System.IO.File.Exists(installer),"切源使旧结果失效后应释放旧包");
  flow.PrepareExit=delegate{return true;};flow.Install=delegate{throw new System.IO.IOException();};flow.Check(false).GetAwaiter().GetResult();
  Require(!System.IO.File.Exists(installer),"交接失败应释放当前下载");
  flow.Install=delegate{};flow.Quit=delegate{throw new System.IO.IOException();};flow.Check(false).GetAwaiter().GetResult();
  Require(System.IO.File.Exists(installer),"成功交接后 UI 不得删除 Worker 所持有的包");
 }
 static void UpdateButtonQueue(){
  var config=new Config();var view=new Dashboard(config);bool updating=false;int downloads=0,installs=0;string installedPath=null,installedHash=null;var sources=new List<string>();
  view.Persist=delegate{};view.IsBusy=delegate{return updating;};
  var pending=new System.Threading.Tasks.TaskCompletionSource<string>();var flow=FakeUpdate(config,delegate{});flow.SetUpdating=delegate(bool value){updating=value;};
  flow.Latest=delegate(string source){sources.Add(source);return System.Threading.Tasks.Task.FromResult(ParsedRelease(source,new string(source==UpdateClient.DefaultSource?'a':'b',64)));};
  flow.Download=delegate{downloads++;return downloads==1?pending.Task:System.Threading.Tasks.Task.FromResult("source-b.exe");};
  flow.Install=delegate(string path,string hash){installs++;installedPath=path;installedHash=hash;};
  view.UpdateSourceChanged=flow.SourceChanged;System.Threading.Tasks.Task first=null;
  view.UpdateRequested=delegate{var request=flow.Check(false);if(first==null)first=request;};
  Click(view,"CheckUpdate");Require(updating&&sources.Count==1&&sources[0]==UpdateClient.DefaultSource,"实际页面按钮开始A来源下载");
  view.Find<TextBox>("UpdateSourceInput").Text="other/project";Click(view,"SaveUpdateSource");Click(view,"CheckUpdate");
  pending.SetResult("source-a.exe");first.GetAwaiter().GetResult();
  Require(sources.Count==2&&sources[1]=="other/project"&&installs==1,"A下载期间保存B并点击页面按钮，应像托盘一样排队请求B仓库");Require(installedPath=="source-b.exe"&&installedHash==new string('b',64),"页面跨源排队只交接B安装包与B预期哈希");
  view.Close();
 }
 static void RunCore(){
  var a=new Account{Id=Guid.NewGuid().ToString("N"),Label="甲",ApiAccount="10001",ApiSecret="cipher-a",Enabled=false,Time="21:05",FixedPosition=Account.DefaultPosition};
  var b=new Account{Id=Guid.NewGuid().ToString("N"),Label="乙",ApiAccount="10002",ApiSecret="cipher-b",Enabled=true,Time="22:05",FixedPosition=Account.DefaultPosition};
  var config=new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id};
  var view=new Dashboard(config);int writes=0;view.Persist=delegate{writes++;};view.Ask=delegate{return MessageBoxResult.No;};
  var scheduleChanges=new List<string>();view.AccountSaved=account=>scheduleChanges.Add(account.Id);
  Require(!view.Find<TextBlock>("Feedback").Text.Contains("请选择账号"),"已有选中账号时应准确反馈");
  view.Find<TextBox>("AccountLabel").Text="甲改";view.Find<ListBox>("AccountsList").SelectedIndex=1;
  Require(config.SelectedId==b.Id&&a.Label=="甲","放弃草稿后切换不能覆盖旧账号");
  view.Find<TextBox>("AccountLabel").Text="乙改";Click(view,"SaveAccount");
  Require(b.Label=="乙改"&&b.ApiSecret=="cipher-b"&&a.Time=="21:05","密码空白应保留，账号设置应隔离");
  Require(scheduleChanges.Count==0,"切换显示账号和改名都不会重置签到重试计时");
  view.Find<TextBox>("Longitude").Text="118";Click(view,"SaveAccount");
  Require(scheduleChanges.Count==0&&b.FixedPosition.StartsWith("118,"),"单独保存位置沿用上游冷却");
  view.Find<TextBox>("MinutePicker").Text="42";Click(view,"SaveAccount");
  Require(scheduleChanges.SequenceEqual(new[]{b.Id}),"保存签到时间仅通知该账号");
  view.Find<TextBox>("AccountLabel").Text="乙再改";view.Ask=delegate{return MessageBoxResult.Yes;};view.Find<ListBox>("AccountsList").SelectedIndex=0;
  Require(config.SelectedId==a.Id&&(string)((ListBoxItem)view.Find<ListBox>("AccountsList").SelectedItem).Tag==a.Id&&b.Label=="乙再改","保存后切换必须同步列表选中项和编辑目标");
  view.Find<ListBox>("AccountsList").SelectedIndex=1;view.Find<TextBox>("AccountLabel").Text="乙改";Click(view,"SaveAccount");
  view.Find<TextBox>("LoginAccount").Text="10003";Click(view,"SaveAccount");Require(b.ApiAccount=="10002","禁止复用账号ID更换登录身份");
  view.Find<TextBox>("LoginAccount").Text="10002";view.Find<TextBox>("AccountLabel").Text="未保存";
  view.Persist=delegate{throw new System.IO.IOException("sensitive-credential");};Click(view,"SaveAccount");
  Require(b.Label=="乙改"&&!view.Find<TextBlock>("Feedback").Text.Contains("sensitive"),"保存失败必须保留原配置且隐藏异常详情");
  view.Persist=delegate{writes++;};view.Ask=delegate{return MessageBoxResult.Cancel;};view.Find<ListBox>("AccountsList").SelectedIndex=0;Require(config.SelectedId==b.Id,"取消切换应保留账号和草稿");
  view.Ask=delegate{return MessageBoxResult.No;};Click(view,"AddAccount");view.Find<TextBox>("AccountLabel").Text="丙";view.Find<TextBox>("LoginAccount").Text="10003";view.Find<PasswordBox>("LoginPassword").Password="temporary-password";Click(view,"SaveAccount");
  Require(config.Accounts.Count==3&&config.SelectedId!=a.Id&&config.SelectedId!=b.Id,"新增应独立分配ID");Require(view.Find<PasswordBox>("LoginPassword").Password==""&&view.Find<TextBlock>("SavedPasswordMask").Visibility==Visibility.Visible,"保存后清空明文并显示已填写状态");
  var added=config.Accounts.Single(account=>account.Id==config.SelectedId);Require(added.ApiSecret!="temporary-password"&&ApiBackend.Password(added)=="temporary-password","新增密码应加密且可由当前Windows用户解密");
  view.Ask=delegate{return MessageBoxResult.No;};Click(view,"AddAccount");view.Find<TextBox>("AccountLabel").Text="重复账号";view.Find<TextBox>("LoginAccount").Text="10001";view.Find<PasswordBox>("LoginPassword").Password="other";Click(view,"SaveAccount");Require(config.Accounts.Count==3,"不能新增重复登录身份导致重复消费");view.Find<ListBox>("AccountsList").SelectedIndex=2;
  int removes=0;view.Remove=delegate{removes++;};view.Ask=delegate{return MessageBoxResult.No;};Click(view,"RemoveAccount");Require(removes==0,"移除必须确认");
  view.Ask=delegate{return MessageBoxResult.Yes;};view.Remove=delegate{throw new System.IO.IOException();};Click(view,"RemoveAccount");Require(config.Accounts.Count==3,"移除失败不能直接丢失配置");
  view.ReadHistory=delegate{return new Dictionary<string,string>{{Store.Now().ToString("yyyy-MM-dd"),"mystery"}};};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("未识别"),"未知状态不能冒充成功或无记录");
  view.ReadHistory=delegate{return new Dictionary<string,string>{{Store.Now().ToString("yyyy-MM-dd"),"pending"}};};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("无结果记录"),"旧版未完成记录没有成功或失败结果");
  view.ReadHistory=delegate(Account account){return new Dictionary<string,string>{{"2026-12-01",account.Id==a.Id?"success":"failed"},{"2026-12-02","pending"}};};view.Find<ListBox>("AccountsList").SelectedIndex=0;var calendar=view.Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid");Require(calendar.Children.Cast<Border>().Any(cell=>Convert.ToString(cell.ToolTip)=="2026年12月1日 · 成功"),"月历成功状态");view.Find<ListBox>("AccountsList").SelectedIndex=1;Require(calendar.Children.Cast<Border>().Any(cell=>Convert.ToString(cell.ToolTip)=="2026年12月1日 · 失败"),"切换账号必须读取独立历史和失败状态");view.ReadHistory=delegate{throw new System.IO.IOException();};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("读取失败"),"历史损坏不能显示成无记录");view.ReadHistory=delegate{return new Dictionary<string,string>();};view.RefreshCalendar();
  Click(view,"YearPicker");var years=view.Find<System.Windows.Controls.Primitives.UniformGrid>("YearOptions");Require(years.Children.Count==2026-Store.CalendarFirstMonth(Store.Now()).Year+1,"年份独立选择面板包含可用年份");((Button)years.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Click(view,"MonthPicker");((Button)view.Find<System.Windows.Controls.Primitives.UniformGrid>("MonthOptions").Children[11]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Require(view.Find<Button>("YearPicker").Content.ToString()==Store.CalendarFirstMonth(Store.Now()).Year.ToString()+"年","年份选择后独立选择月份");Click(view,"TodayMonth");Require(view.Find<Button>("YearPicker").Content.ToString()=="2026年"&&view.Find<Button>("MonthPicker").Content.ToString()=="12月","返回当前月份");
  var cells=view.Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid").Children.Cast<System.Windows.Controls.Border>();Require(cells.Any(cell=>Convert.ToString(cell.ToolTip).Contains("未到日期")),"未来无记录日期应与过去无记录区分");
  Require(Dashboard.CalendarStart(new DateTime(2026,12,7))==Store.CalendarFirstMonth(new DateTime(2026,12,7)),"月历下限应含近四年");
  bool startupRead=false,startupWritten=false;view.ReadStartup=delegate{startupRead=true;return true;};view.WriteStartup=delegate(bool enabled){startupWritten=!enabled;};view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));Require(startupRead&&view.Find<CheckBox>("StartupToggle").IsChecked==true,"首次显示后读取开机设置");view.Find<CheckBox>("StartupToggle").IsChecked=false;view.Find<CheckBox>("StartupToggle").RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Require(startupWritten,"开机设置应交给主控写入");
  int checks=0,probes=0;view.CheckRequested=delegate(Account selected){if(selected.Id==config.SelectedId)checks++;};view.ProbeRequested=delegate(Account selected){if(selected.Id==config.SelectedId)probes++;};
  view.IsBusy=delegate{return true;};Click(view,"CheckNow");Click(view,"Probe");Require(checks==1&&probes==1,"手动签到与检查连接在后台任务运行时交给调度器");
  string secret="private-password";view.Find<PasswordBox>("LoginPassword").Password=secret;Require(!view.SafeLog("account=10001 password="+secret).Contains(secret)&&!view.SafeLog("10001").Contains("10001"),"日志应遮蔽已知账户和输入密码");
  view.IsBusy=delegate{return true;};int count=config.Accounts.Count;Click(view,"AddAccount");Require(config.Accounts.Count==count,"运行中不能修改账户");
  var savedCulture=System.Threading.Thread.CurrentThread.CurrentCulture;try{
   System.Threading.Thread.CurrentThread.CurrentCulture=new System.Globalization.CultureInfo("th-TH");
   view.ReadHistory=delegate{return new Dictionary<string,string>{{"2026-12-07","success"}};};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("成功"),"非公历区域月历按公历键读取");Require(view.Find<Button>("YearPicker").Content.ToString()=="2026年","月份选择采用公历");
   var lines=Enumerable.Range(0,4005).Select(i=>"2026-12-07 22:00:00 event-"+i.ToString("D4")).ToArray();System.IO.File.WriteAllLines(Store.FilePath("运行日志.txt"),lines);Click(view,"RefreshLogs");string log=view.Find<TextBox>("LogsText").Text;Require(!log.Contains("event-0004")&&log.Contains("event-4004")&&log.Split(new[]{Environment.NewLine},StringSplitOptions.None).Length==4000,"日志显示最新4000条");
   Store.Clock=delegate{return new DateTime(2026,12,8,0,0,1);};view.RefreshCalendar();Require((string)((Button)view.Find<WrapPanel>("LogDates").Children[0]).Tag=="2026-12-08"&&view.Find<WrapPanel>("LogDates").Children.Count==7,"跨日刷新七日日志日期");
   Store.Clock=delegate{return new DateTime(2026,12,9,0,0,1);};Click(view,"RefreshLogs");Require((string)((Button)view.Find<WrapPanel>("LogDates").Children[0]).Tag=="2026-12-09","手动刷新更新七日日期");
  }finally{System.Threading.Thread.CurrentThread.CurrentCulture=savedCulture;}
  ConfirmationRaces();
  Require(writes>=3,"应持久化账号编辑和选择");view.IsBusy=delegate{return false;};view.Ask=delegate{return MessageBoxResult.No;};view.PrepareExit();view.Close();
 }
 static IEnumerable<DependencyObject> Descendants(DependencyObject root){yield return root;foreach(object child in LogicalTreeHelper.GetChildren(root)){var dependency=child as DependencyObject;if(dependency!=null)foreach(var descendant in Descendants(dependency))yield return descendant;}}
 static bool HasSuccessBadge(ListBoxItem item){return ((Grid)item.Content).Children.Cast<UIElement>().OfType<TextBlock>().Any(block=>Convert.ToString(block.Tag)=="SuccessBadge"&&block.Visibility==Visibility.Visible);}
 static void RedesignedControls(){
  Store.Clock=delegate{return new DateTime(2026,12,7,22,0,0);};
  var a=new Account{Id=Guid.NewGuid().ToString("N"),Label="界面甲",ApiAccount="fake-ui-a",ApiSecret=ApiBackend.Protect("offline-only-password"),Time="21:05"};var b=new Account{Id=Guid.NewGuid().ToString("N"),Label="界面乙",ApiAccount="fake-ui-b",ApiSecret=ApiBackend.Protect("offline-other-password"),Time="22:05"};
  var view=new Dashboard(new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id});view.Persist=delegate{};view.Ask=delegate{return MessageBoxResult.No;};
  Require(!Descendants(view.Root).OfType<ComboBox>().Any(),"全界面彻底移除ComboBox");Require(view.Find<TextBox>("HourPicker")!=null&&view.Find<TextBox>("MinutePicker")!=null,"签到时分支持直接输入");
  var hour=view.Find<TextBox>("HourPicker");var minute=view.Find<TextBox>("MinutePicker");
  Require(new[]{"HourDown","HourUp","MinuteDown","MinuteUp"}.All(name=>view.Root.FindName(name)==null),"时间输入只显示小时和分钟输入框");
  hour.Text="24";Require(!view.SaveAccount()&&a.Time=="21:05","非法小时不能保存");
  hour.Text="23";minute.Text="60";Require(!view.SaveAccount()&&a.Time=="21:05","非法分钟不能保存");
  minute.Text="7";Require(view.SaveAccount()&&a.Time=="23:07","输入的有效时分保存为两位数");
  Require(view.Find<TextBlock>("SavedPasswordMask").Visibility==Visibility.Visible&&view.Find<TextBox>("RevealedPassword").Visibility==Visibility.Collapsed,"已存密码默认隐藏且有填写状态");Click(view,"TogglePassword");Require(view.Find<TextBox>("RevealedPassword").Text=="offline-only-password","眼睛可查看当前账号已存密码");view.Find<TextBox>("RevealedPassword").Text="offline-new-password";Click(view,"SaveAccount");Require(ApiBackend.Password(a)=="offline-new-password"&&view.Find<TextBlock>("SavedPasswordMask").Visibility==Visibility.Visible&&view.Find<TextBox>("RevealedPassword").Text=="","可见编辑保存后隐藏并显示填写状态");
  Click(view,"TogglePassword");view.Find<TabControl>("MainTabs").SelectedIndex=1;view.Find<TabControl>("MainTabs").SelectedIndex=0;Require(view.Find<TextBox>("RevealedPassword").Visibility==Visibility.Collapsed&&view.Find<TextBox>("RevealedPassword").Text=="","离开设置隐藏明文");
  view.Find<PasswordBox>("LoginPassword").Password="draft-private";Click(view,"TogglePassword");Require(!view.SafeLog("draft-private").Contains("draft-private"),"当前输入及显示密码不泄漏到日志");view.Find<ListBox>("AccountsList").SelectedIndex=1;Require(view.Find<TextBox>("RevealedPassword").Text==""&&view.Find<TextBox>("RevealedPassword").Visibility==Visibility.Collapsed,"切换账号隐藏旧明文");
  view.ReadHistory=delegate(Account account){return new Dictionary<string,string>{{"2026-12-07",account==a?"success":"pending"},{"2026-12-06","failed"}};};view.Find<TextBox>("AccountLabel").Text="保留草稿";view.RefreshCalendar();var list=view.Find<ListBox>("AccountsList");Require(HasSuccessBadge((ListBoxItem)list.Items[0])&&!HasSuccessBadge((ListBoxItem)list.Items[1]),"侧栏仅当天成功显示绿勾");Require(view.Find<TextBox>("AccountLabel").Text=="保留草稿"&&list.SelectedIndex==1,"刷新成功勾不影响草稿和选中");
  var cells=view.Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid").Children.Cast<Border>().ToList();
  Require(cells.All(cell=>cell.Width==cell.Height&&cell.Width<=36),"紧凑方形日期格");
  var pending=cells.Single(cell=>Convert.ToString(cell.ToolTip).StartsWith("2026年12月7日"));
  Require(Convert.ToString(pending.ToolTip).EndsWith("无结果记录"),"旧版未完成记录保持普通日期样式");
  RequireCalendarColor((Border)pending.Child,"#FFF4F6F9","#FFDFE5ED");
  Store.Clock=delegate{return new DateTime(2026,12,8,0,0,1);};view.RefreshCalendar();Require(!HasSuccessBadge((ListBoxItem)list.Items[0])&&view.Find<TextBox>("AccountLabel").Text=="保留草稿","跨天清除旧成功勾并保护编辑草稿");
  var dates=view.Find<WrapPanel>("LogDates");Require(dates.Children.Count==7,"日志直接呈现七个日期按钮");((Button)dates.Children[6]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Click(view,"RefreshLogs");Require(dates.Children.Cast<Button>().Single(button=>button.BorderThickness.Left==2).Tag.ToString()=="2026-12-02","手动刷新保留所选日志日期");
  Require(view.Find<CheckBox>("AutoEnabled").Focusable&&view.Find<CheckBox>("AutoEnabled").MinHeight>=40,"自动签到大开关支持键盘焦点");view.PrepareExit();view.Close();
 }
 static void RequireCalendarColor(Border cell,string fill,string stroke){
  Require(cell.Background.ToString()==fill&&cell.BorderBrush.ToString()==stroke,"日期格保留对应状态的底色与描边");
 }
 static void RequireCalendarFits(Dashboard view){
  view.UpdateLayout();
  var grid=view.Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid");
  var scroll=view.Find<ScrollViewer>("CalendarScroll");
  Require(grid.Rows==6&&grid.Children.Count==42,"验收月份有完整六周");
  Require(scroll.ScrollableHeight<0.5,"六周月历完整显示，无垂直滚动");
  Require(view.Root.ActualWidth<view.ActualWidth&&view.Root.ActualHeight<view.ActualHeight,"用扣除窗口边框和标题栏后的客户区验收");
  var previous=view.Find<Button>("PreviousMonth");var next=view.Find<Button>("NextMonth");
  var cardContent=(StackPanel)((Grid)grid.Parent).Parent;
  Point dates=grid.TranslatePoint(new Point(0,grid.ActualHeight/2),cardContent);
  Point first=previous.TranslatePoint(new Point(0,previous.ActualHeight/2),cardContent);
  Point last=next.TranslatePoint(new Point(next.ActualWidth,next.ActualHeight/2),cardContent);
  Require(Math.Abs(dates.X+grid.ActualWidth/2-cardContent.ActualWidth/2)<1,"日期表格按卡片内容宽度居中");
  Require(Math.Abs(first.X)<1&&Math.Abs(last.X-cardContent.ActualWidth)<1,"翻月按钮分别对齐月历卡片的内容边缘");
  Require(dates.X-first.X-previous.ActualWidth>16&&last.X-next.ActualWidth-dates.X-grid.ActualWidth>16,"两侧翻月按钮与日期格之间留有间距");
  Require(Math.Abs(first.Y-dates.Y)<1&&Math.Abs(last.Y-dates.Y)<1,"两侧翻月按钮与日期表格垂直居中");
  RequireMonthNavigation(previous,"上个月",true);
  RequireMonthNavigation(next,"下个月",false);
 }
 static void RequireMonthNavigation(Button button,string name,bool left){
  var hitArea=VisualTreeHelper.GetChild(button,0) as Grid;
  var arrow=button.Template.FindName("Arrow",button) as Path;
  Require(hitArea!=null&&arrow!=null&&arrow.Data!=null&&hitArea.Children.Count==1&&hitArea.Children[0]==arrow,"翻月按钮只绘制箭头");
  var background=hitArea.Background as SolidColorBrush;
  Require(background!=null&&background.Color==Colors.Transparent&&button.BorderThickness==new Thickness(0)&&button.FocusVisualStyle==null,"翻月按钮无底色、边框和默认焦点轮廓");
  double edge=left?arrow.TranslatePoint(new Point(0,0),button).X:arrow.TranslatePoint(new Point(arrow.ActualWidth,0),button).X;
  Require(Math.Abs(edge-(left?0:button.ActualWidth))<1,"箭头对齐按钮的外侧边缘");
  Require(button.ActualWidth>=44&&button.ActualHeight>=44&&button.Focusable&&button.IsTabStop,"翻月按钮保留可用的点击区域和键盘焦点");
  if(button.IsEnabled){
   var point=new Point(left?button.ActualWidth-2:2,2);
   Require(button.InputHitTest(point)==hitArea,"透明点击区能够命中按钮");
  }
  var peer=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(button);
  Require(peer.GetName()==name,"读屏区分上一月和下一月");
 }
 static string SaveLongUpdateSource(Dashboard view){
  string source=new string('W',39)+"/"+new string('W',100);
  view.Persist=delegate{};
  view.Find<TextBox>("UpdateSourceInput").Text=source;
  Click(view,"SaveUpdateSource");
  return source;
 }
 static void CompactWindowAndCalendar(){
  Store.Clock=delegate{return new DateTime(2027,5,7,22,0,0);};
  var saved=new Dashboard(new Config{WindowWidth=1010,WindowHeight=760,WindowMaximized=true});
  Require(saved.Width==1010&&saved.Height==760&&saved.WindowState==WindowState.Maximized,"已保存的窗口大小和最大化可恢复");
  saved.Close();
  var account=new Account{Label="离线界面",ApiAccount="fake-compact-ui"};
  var view=new Dashboard(new Config{Accounts=new List<Account>{account},SelectedId=account.Id});
  try{
   Require(view.Width==840&&view.Height==650&&view.MinWidth<view.Width&&view.MinHeight<view.Height,"未保存窗口尺寸时使用紧凑默认尺寸 840×650");
   view.ShowActivated=false;view.ShowInTaskbar=false;view.Show();
   RequireCalendarFits(view);
   view.Width=view.MinWidth;view.Height=view.MinHeight;
   RequireCalendarFits(view);
   var feedback=view.Find<TextBlock>("Feedback");
   double feedbackHeight=feedback.ActualHeight;
   string source=SaveLongUpdateSource(view);
   Require(feedback.Text.Contains(source),"真实保存更新来源显示完整长反馈");
   Require(view.Find<Border>("YearPanel").Visibility==Visibility.Collapsed&&view.Find<Border>("MonthPanel").Visibility==Visibility.Collapsed,"布局验收时年月选择面板处于收起状态");
   RequireCalendarFits(view);
   Require(Math.Abs(feedback.ActualHeight-feedbackHeight)<0.5&&feedback.TextTrimming==TextTrimming.CharacterEllipsis,"长反馈与普通反馈同高，超出的文本显示省略号");
   Require(feedback.Focusable&&KeyboardNavigation.GetIsTabStop(feedback),"反馈可从键盘 Tab 顺序访问");
   var peer=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(feedback);
   Require(peer.GetName().Contains(source),"读屏读取完整反馈");
   var detail=feedback.ToolTip as ToolTip;
   Require(detail!=null&&ToolTipService.GetIsEnabled(feedback)&&Convert.ToString(detail.Content)==feedback.Text,"鼠标提示包含完整长反馈");
   feedback.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice,Environment.TickCount,null,feedback){RoutedEvent=Keyboard.GotKeyboardFocusEvent});
   Require(detail.IsOpen,"键盘聚焦打开完整反馈提示");
   feedback.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice,Environment.TickCount,feedback,null){RoutedEvent=Keyboard.LostKeyboardFocusEvent});
   Require(!detail.IsOpen,"键盘移出反馈时关闭提示");
   var grid=view.Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid");
   foreach(var state in new[]{"success","failed",null}){
    view.ReadHistory=delegate{return state==null?new Dictionary<string,string>():new Dictionary<string,string>{{"2027-05-07",state}};};
    view.RefreshCalendar();
    string date="2027年5月7日";
    var today=grid.Children.Cast<Border>().Single(cell=>Convert.ToString(cell.ToolTip).StartsWith(date));
    var status=today.Child as Border;
    Require(today.BorderBrush.ToString()=="#FF2368C7"&&today.BorderThickness.Left>=2&&today.Padding.Left>=1&&status!=null,"今天始终用清楚的蓝色外描边标示");
    RequireCalendarColor(status,state=="success"?"#FFE5F5EA":state=="failed"?"#FFFBEAEA":"#FFF4F6F9",state=="success"?"#FF66A67D":state=="failed"?"#FFCF7774":"#FFDFE5ED");
    Require(((TextBlock)status.Child).Text=="7"&&((TextBlock)status.Child).FontWeight==FontWeights.Bold,"今天的日期仍然清楚可读");
    Require(grid.Children.Cast<Border>().Count(cell=>cell.BorderBrush.ToString()=="#FF2368C7")==1,"蓝色外描边只用于今天");
   }
   var previous=view.Find<Button>("PreviousMonth");var next=view.Find<Button>("NextMonth");
   Require(previous.IsEnabled&&!next.IsEnabled,"当前月份禁用向后翻月");
   var nextArrow=(Path)next.Template.FindName("Arrow",next);
   var disabledStroke=nextArrow.Stroke;
   var previousArrow=(Path)previous.Template.FindName("Arrow",previous);
   Require(previousArrow.Stroke.ToString()!=disabledStroke.ToString(),"当前月份的可用和禁用箭头可区分");
   var interactionTriggers=previous.Template.Triggers.OfType<Trigger>().Where(trigger=>trigger.Property==UIElement.IsMouseOverProperty||trigger.Property==UIElement.IsKeyboardFocusedProperty).ToList();
   Require(interactionTriggers.Count==2&&interactionTriggers.All(trigger=>trigger.Setters.Count>0&&trigger.Setters.OfType<Setter>().All(setter=>setter.TargetName=="Arrow")),"指针悬停和键盘焦点的视觉反馈只作用于箭头");
   Click(view,"PreviousMonth");Require(next.IsEnabled&&view.Find<Button>("MonthPicker").Content.ToString()=="4月","可向前翻一个月");
   RequireMonthNavigation(next,"下个月",false);
   Require(nextArrow.Stroke.ToString()!=disabledStroke.ToString(),"禁用只改变箭头显示");
   Click(view,"NextMonth");Require(!next.IsEnabled&&view.Find<Button>("MonthPicker").Content.ToString()=="5月","可返回当前月份");
   var firstMonth=Dashboard.CalendarStart(Store.Now());
   for(var current=new DateTime(2027,5,1);current>firstMonth;current=current.AddMonths(-1))Click(view,"PreviousMonth");
   Click(view,"PreviousMonth");
   Require(!previous.IsEnabled&&next.IsEnabled&&view.Find<Button>("MonthPicker").Content.ToString()==firstMonth.Month+"月"&&view.Find<Button>("YearPicker").Content.ToString()==firstMonth.Year+"年","最早月份边界保留");
  }finally{view.Close();}
 }
 static void PasswordAndCalendarReview(){
  Store.Clock=delegate{return new DateTime(2026,12,7,22,0,0);};
  var a=new Account{Label="离线密码甲",ApiAccount="fake-review-a",ApiSecret=ApiBackend.Protect("offline-saved-a")};
  var b=new Account{Label="离线密码乙",ApiAccount="fake-review-b",ApiSecret=ApiBackend.Protect("offline-saved-b")};
  var view=new Dashboard(new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id});
  view.Persist=delegate{};view.Ask=delegate{return MessageBoxResult.No;};
  var plain=view.Find<TextBox>("RevealedPassword");
  Require(!plain.IsUndoEnabled,"密码明文框禁用撤销历史");
  Click(view,"TogglePassword");plain.Clear();
  Require(view.Find<TextBlock>("PasswordHint").Text.Contains("留空")&&view.Find<TextBlock>("PasswordHint").Text.Contains("保留原密码"),"清空已存密码的显示内容时即时解释保留语义");
  Click(view,"SaveAccount");
  Require(ApiBackend.Password(a)=="offline-saved-a"&&view.Find<TextBlock>("PasswordHint").Text.Contains("保留原密码"),"留空保存保留原密码并保持清晰提示");
  Click(view,"TogglePassword");plain.Text="offline-replaced";Click(view,"TogglePassword");plain.Undo();
  Require(plain.Text==""&&!plain.CanUndo,"关眼清空明文且不能撤销恢复");
  Click(view,"TogglePassword");view.Find<ListBox>("AccountsList").SelectedIndex=1;plain.Undo();
  Require(plain.Text==""&&!plain.CanUndo,"切换账号后不能撤销恢复旧账号明文");
  string yearName=System.Windows.Automation.AutomationProperties.GetName(view.Find<Button>("YearPicker"));
  string monthName=System.Windows.Automation.AutomationProperties.GetName(view.Find<Button>("MonthPicker"));
  Require(yearName.Contains("2026年12月")&&monthName.Contains("2026年12月"),"年月选择按钮的自动化名称含当前年月");
  Store.Clock=delegate{return new DateTime(2027,1,7,22,0,0);};Click(view,"TodayMonth");
  Require(System.Windows.Automation.AutomationProperties.GetName(view.Find<Button>("YearPicker")).Contains("2027年1月")&&System.Windows.Automation.AutomationProperties.GetName(view.Find<Button>("MonthPicker")).Contains("2027年1月"),"切换月份同步更新自动化名称");
  view.PrepareExit();view.Close();
 }
 internal static void RenderPreview(string dir){
  string root=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"fzu-preview-"+Guid.NewGuid().ToString("N"));
  System.IO.Directory.CreateDirectory(root);Store.SetTestRoot(root);
  try{
   System.IO.Directory.CreateDirectory(dir);
   Store.CalendarFirstMonth(new DateTime(2027,4,1));
   Store.Clock=delegate{return new DateTime(2027,5,7,22,0,0);};
   var a=new Account{Label="离线演示甲",ApiAccount="fake-ui-a",ApiSecret=ApiBackend.Protect("offline-preview-only"),Enabled=true,Time="21:05"};
   var b=new Account{Label="离线演示乙",ApiAccount="fake-ui-b",ApiSecret=ApiBackend.Protect("offline-preview-b"),Time="22:15"};
   var view=new Dashboard(new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id});
   try{
    view.Persist=delegate{};view.ShowInTaskbar=false;view.ShowActivated=false;view.Show();
    foreach(string state in new[]{"success","failed","empty"}){
     view.ReadHistory=delegate{
      var history=new Dictionary<string,string>{{"2027-05-04","success"},{"2027-05-05","pending"},{"2027-05-06","failed"}};
      if(state!="empty")history.Add("2027-05-07",state);
      return history;
     };
     view.RefreshCalendar();RequireCalendarFits(view);RenderClient(view,dir,"calendar-"+state);
    }
    var tabs=view.Find<TabControl>("MainTabs");
    tabs.SelectedIndex=1;RenderClient(view,dir,"accounts");
    tabs.SelectedIndex=2;RenderClient(view,dir,"logs");
    tabs.SelectedIndex=3;view.LoadCloud(true,"https://sync.example.test","school-pc",true);
    view.CloudStatus("本机和云端都修改了计划，请选择要保留的版本。",true);RenderClient(view,dir,"cloud");
    view.Width=view.MinWidth;view.Height=view.MinHeight;RenderClient(view,dir,"minimum-cloud");tabs.SelectedIndex=0;
    RequireCalendarFits(view);RenderClient(view,dir,"minimum-calendar");
    SaveLongUpdateSource(view);
    RequireCalendarFits(view);RenderClient(view,dir,"minimum-calendar-long-feedback");
   }finally{view.Close();}
   view=new Dashboard(new Config());
   try{
    view.Persist=delegate{};view.ShowInTaskbar=false;view.ShowActivated=false;view.Show();
    RenderClient(view,dir,"first-run");
    Click(view,"AddAccount");RenderClient(view,dir,"new-account");
   }finally{view.Close();}
  }finally{Store.SetTestRoot(null);Store.Clock=null;System.IO.Directory.Delete(root,true);}
 }
 static void RenderClient(Dashboard view,string dir,string name){
  view.UpdateLayout();
  var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(view.Root);
  int width=(int)Math.Ceiling(view.Root.ActualWidth*dpi.DpiScaleX),height=(int)Math.Ceiling(view.Root.ActualHeight*dpi.DpiScaleY);
  var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,System.Windows.Media.PixelFormats.Pbgra32);
  bitmap.Render(view.Root);
  var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
  encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
  using(var stream=System.IO.File.Create(System.IO.Path.Combine(dir,name+".png")))encoder.Save(stream);
 }
 static void ConfirmationRaces(){
  var a=new Account{Id=Guid.NewGuid().ToString("N"),Label="竞态甲",ApiAccount="offline-a",ApiSecret="cipher-a"};
  var b=new Account{Id=Guid.NewGuid().ToString("N"),Label="竞态乙",ApiAccount="offline-b",ApiSecret="cipher-b"};
  var config=new Config{Accounts=new List<Account>{a,b},SelectedId=a.Id};var view=new Dashboard(config);view.Persist=delegate{};int removed=0;bool busy=false;view.IsBusy=()=>busy;view.Remove=delegate{removed++;};
  view.Ask=delegate{busy=true;return MessageBoxResult.Yes;};Click(view,"RemoveAccount");Require(removed==0&&config.Accounts.Count==2,"移除确认期间开始签到则保留账号");busy=false;
  view.Ask=delegate{view.Find<ListBox>("AccountsList").SelectedIndex=1;return MessageBoxResult.Yes;};Click(view,"RemoveAccount");Require(removed==0&&config.SelectedId==b.Id,"移除确认期间切换选择则取消旧目标移除");
  view.Find<ListBox>("AccountsList").SelectedIndex=0;var replacement=new Account{Id=a.Id,Label="替代实例",ApiAccount="offline-a",ApiSecret="replacement"};
  view.Ask=delegate{config.Accounts[0]=replacement;return MessageBoxResult.Yes;};Click(view,"RemoveAccount");Require(removed==0&&Object.ReferenceEquals(config.Accounts[0],replacement),"移除确认后同Id替代实例不能冒充原账号");config.Accounts[0]=a;
  string originalId=a.Id;view.Ask=delegate{a.Id=Guid.NewGuid().ToString("N");return MessageBoxResult.Yes;};Click(view,"RemoveAccount");Require(removed==0,"移除确认后原实例Id变化则取消");a.Id=originalId;
  view.Ask=delegate{config.Accounts.Remove(a);return MessageBoxResult.Yes;};Click(view,"RemoveAccount");Require(removed==0,"移除确认后原账号已不存在则取消");config.Accounts.Insert(0,a);
  view.Ask=delegate{return MessageBoxResult.Yes;};Click(view,"RemoveAccount");Require(removed==1,"账号身份和空闲状态未变时可同步移除");
  view.Find<TextBox>("AccountLabel").Text="保留草稿";view.Ask=delegate{busy=true;return MessageBoxResult.No;};Click(view,"AddAccount");Require(view.Find<TextBox>("AccountLabel").Text=="保留草稿"&&config.Accounts.Count==2,"离开草稿确认期间变忙不能继续新增或丢弃");busy=false;
  view.Ask=delegate{busy=true;return MessageBoxResult.Yes;};Click(view,"DiscardEdits");Require(view.Find<TextBox>("AccountLabel").Text=="保留草稿","放弃草稿确认期间变忙则保留草稿");busy=false;
  view.Ask=delegate{view.Ask=delegate{return MessageBoxResult.No;};view.Find<ListBox>("AccountsList").SelectedIndex=1;view.Find<TextBox>("AccountLabel").Text="乙的新草稿";return MessageBoxResult.Yes;};Click(view,"DiscardEdits");Require(config.SelectedId==b.Id&&view.Find<TextBox>("AccountLabel").Text=="乙的新草稿","放弃确认后选择变化不能丢弃新账号草稿");
  view.Ask=delegate{view.Ask=delegate{return MessageBoxResult.No;};view.Find<ListBox>("AccountsList").SelectedIndex=0;view.Find<TextBox>("AccountLabel").Text="甲的新草稿";return MessageBoxResult.No;};Click(view,"AddAccount");Require(config.SelectedId==a.Id&&view.Find<TextBox>("AccountLabel").Text=="甲的新草稿","离开确认后选择变化不能丢弃新目标草稿并继续新增");
  view.Ask=delegate{return MessageBoxResult.No;};view.PrepareExit();view.Close();
 }

}
#if DASHBOARD_TESTS
public class DashboardOfflineEntry {
 [STAThread] public static void Main(string[] args){try{DashboardTests.Run();if(args.Length>0)DashboardTests.RenderPreview(args[0]);System.Console.WriteLine("Dashboard offline tests passed");}catch(Exception error){for(var current=error;current!=null;current=current.InnerException)System.Console.WriteLine(current.GetType().Name+": "+current.Message+"\n"+current.StackTrace);Environment.ExitCode=1;}}
}
#endif
}
