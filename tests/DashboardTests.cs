using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace FzuAttendance {
static class DashboardTests {
 static int checks;
 static void Require(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static void Click(Dashboard view,string name){view.Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
 public static void Run(){checks=0;string root=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"fzu-ui-"+Guid.NewGuid().ToString("N").Substring(0,8));System.IO.Directory.CreateDirectory(root);Store.SetTestRoot(root);Store.Clock=delegate{return new DateTime(2026,12,7,22,0,0);};try{UpdateSourceSettings();UpdateSourceRaces();UpdateInstallHash();UpdateButtonQueue();RunCore();Console.WriteLine("DashboardTests: "+checks+" checks passed");}finally{Store.SetTestRoot(null);Store.Clock=null;System.IO.Directory.Delete(root,true);}}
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
  Require(!view.Find<TextBlock>("Feedback").Text.Contains("请选择账号"),"已有选中账号时应准确反馈");
  view.Find<TextBox>("AccountLabel").Text="甲改";view.Find<ListBox>("AccountsList").SelectedIndex=1;
  Require(config.SelectedId==b.Id&&a.Label=="甲","放弃草稿后切换不能覆盖旧账号");
  view.Find<TextBox>("AccountLabel").Text="乙改";Click(view,"SaveAccount");
  Require(b.Label=="乙改"&&b.ApiSecret=="cipher-b"&&a.Time=="21:05","密码空白应保留，账号设置应隔离");
  view.Find<TextBox>("AccountLabel").Text="乙再改";view.Ask=delegate{return MessageBoxResult.Yes;};view.Find<ListBox>("AccountsList").SelectedIndex=0;
  Require(config.SelectedId==a.Id&&(string)((ListBoxItem)view.Find<ListBox>("AccountsList").SelectedItem).Tag==a.Id&&b.Label=="乙再改","保存后切换必须同步列表选中项和编辑目标");
  view.Find<ListBox>("AccountsList").SelectedIndex=1;view.Find<TextBox>("AccountLabel").Text="乙改";Click(view,"SaveAccount");
  view.Find<TextBox>("LoginAccount").Text="10003";Click(view,"SaveAccount");Require(b.ApiAccount=="10002","禁止复用账号ID更换登录身份");
  view.Find<TextBox>("LoginAccount").Text="10002";view.Find<TextBox>("AccountLabel").Text="未保存";
  view.Persist=delegate{throw new System.IO.IOException("sensitive-credential");};Click(view,"SaveAccount");
  Require(b.Label=="乙改"&&!view.Find<TextBlock>("Feedback").Text.Contains("sensitive"),"保存失败必须保留原配置且隐藏异常详情");
  view.Persist=delegate{writes++;};view.Ask=delegate{return MessageBoxResult.Cancel;};view.Find<ListBox>("AccountsList").SelectedIndex=0;Require(config.SelectedId==b.Id,"取消切换应保留账号和草稿");
  view.Ask=delegate{return MessageBoxResult.No;};Click(view,"AddAccount");view.Find<TextBox>("AccountLabel").Text="丙";view.Find<TextBox>("LoginAccount").Text="10003";view.Find<PasswordBox>("LoginPassword").Password="temporary-password";Click(view,"SaveAccount");
  Require(config.Accounts.Count==3&&config.SelectedId!=a.Id&&config.SelectedId!=b.Id,"新增应独立分配ID");Require(view.Find<PasswordBox>("LoginPassword").Password=="","保存后必须清空明文密码");
  var added=config.Accounts.Single(account=>account.Id==config.SelectedId);Require(added.ApiSecret!="temporary-password"&&ApiBackend.Password(added)=="temporary-password","新增密码应加密且可由当前Windows用户解密");
  view.Ask=delegate{return MessageBoxResult.No;};Click(view,"AddAccount");view.Find<TextBox>("AccountLabel").Text="重复账号";view.Find<TextBox>("LoginAccount").Text="10001";view.Find<PasswordBox>("LoginPassword").Password="other";Click(view,"SaveAccount");Require(config.Accounts.Count==3,"不能新增重复登录身份导致重复消费");view.Find<ListBox>("AccountsList").SelectedIndex=2;
  int removes=0;view.Remove=delegate{removes++;};view.Ask=delegate{return MessageBoxResult.No;};Click(view,"RemoveAccount");Require(removes==0,"移除必须确认");
  view.Ask=delegate{return MessageBoxResult.Yes;};view.Remove=delegate{throw new System.IO.IOException();};Click(view,"RemoveAccount");Require(config.Accounts.Count==3,"移除失败不能直接丢失配置");
  view.ReadHistory=delegate{return new Dictionary<string,string>{{Store.Now().ToString("yyyy-MM-dd"),"mystery"}};};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("未识别"),"未知状态不能冒充成功或无记录");
  view.ReadHistory=delegate{return new Dictionary<string,string>{{Store.Now().ToString("yyyy-MM-dd"),"pending"}};};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("处理中"),"处理中不能冒充成功");
  view.ReadHistory=delegate(Account account){return new Dictionary<string,string>{{"2026-12-01",account.Id==a.Id?"success":"failed"},{"2026-12-02","pending"}};};view.Find<ListBox>("AccountsList").SelectedIndex=0;var calendar=view.Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid");Require(calendar.Children.Cast<Border>().Any(cell=>Convert.ToString(cell.ToolTip)=="2026年12月1日 · 成功"),"月历成功状态");view.Find<ListBox>("AccountsList").SelectedIndex=1;Require(calendar.Children.Cast<Border>().Any(cell=>Convert.ToString(cell.ToolTip)=="2026年12月1日 · 失败"),"切换账号必须读取独立历史和失败状态");view.ReadHistory=delegate{throw new System.IO.IOException();};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("读取失败"),"历史损坏不能显示成无记录");view.ReadHistory=delegate{return new Dictionary<string,string>();};view.RefreshCalendar();
  Require(view.Find<ComboBox>("MonthJump").Items.Count==49,"应能直接跳转近四年月历");view.Find<ComboBox>("MonthJump").SelectedIndex=48;Require(view.Find<TextBlock>("MonthTitle").Text.Contains("2022年 12月"),"跳转四年前月份");Click(view,"TodayMonth");Require(view.Find<TextBlock>("MonthTitle").Text.Contains("2026年 12月"),"返回当前月份");
  var cells=view.Find<System.Windows.Controls.Primitives.UniformGrid>("CalendarGrid").Children.Cast<System.Windows.Controls.Border>();Require(cells.Any(cell=>Convert.ToString(cell.ToolTip).Contains("未到日期")),"未来无记录日期应与过去无记录区分");
  Require(Dashboard.CalendarStart(new DateTime(2026,12,7))==new DateTime(2022,12,1),"月历下限应含近四年");
  bool startupRead=false,startupWritten=false;view.ReadStartup=delegate{startupRead=true;return true;};view.WriteStartup=delegate(bool enabled){startupWritten=!enabled;};view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));Require(startupRead&&view.Find<CheckBox>("StartupToggle").IsChecked==true,"首次显示后读取开机设置");view.Find<CheckBox>("StartupToggle").IsChecked=false;view.Find<CheckBox>("StartupToggle").RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Require(startupWritten,"开机设置应交给主控写入");
  string secret="private-password";view.Find<PasswordBox>("LoginPassword").Password=secret;Require(!view.SafeLog("account=10001 password="+secret).Contains(secret)&&!view.SafeLog("10001").Contains("10001"),"日志应遮蔽已知账户和输入密码");
  view.IsBusy=delegate{return true;};int count=config.Accounts.Count;Click(view,"AddAccount");Require(config.Accounts.Count==count,"运行中不能修改账户");
  var savedCulture=System.Threading.Thread.CurrentThread.CurrentCulture;try{
   System.Threading.Thread.CurrentThread.CurrentCulture=new System.Globalization.CultureInfo("th-TH");
   view.ReadHistory=delegate{return new Dictionary<string,string>{{"2026-12-07","success"}};};view.RefreshCalendar();Require(view.Find<TextBlock>("TodayState").Text.Contains("成功"),"非公历区域月历按公历键读取");Require((string)view.Find<ComboBox>("MonthJump").Items[0]=="2026-12","月份跳转公历键");
   var lines=Enumerable.Range(0,4005).Select(i=>"2026-12-07 22:00:00 event-"+i.ToString("D4")).ToArray();System.IO.File.WriteAllLines(Store.FilePath("运行日志.txt"),lines);Click(view,"RefreshLogs");string log=view.Find<TextBox>("LogsText").Text;Require(!log.Contains("event-0004")&&log.Contains("event-4004")&&log.Split(new[]{Environment.NewLine},StringSplitOptions.None).Length==4000,"日志显示最新4000条");
   Store.Clock=delegate{return new DateTime(2026,12,8,0,0,1);};view.RefreshCalendar();Require((string)view.Find<ComboBox>("LogDate").Items[0]=="2026-12-08"&&view.Find<ComboBox>("LogDate").Items.Count==7,"跨日刷新七日日志日期");
   Store.Clock=delegate{return new DateTime(2026,12,9,0,0,1);};Click(view,"RefreshLogs");Require((string)view.Find<ComboBox>("LogDate").Items[0]=="2026-12-09","手动刷新更新七日日期");
  }finally{System.Threading.Thread.CurrentThread.CurrentCulture=savedCulture;}
  ConfirmationRaces();
  Require(writes>=3,"应持久化账号编辑和选择");view.IsBusy=delegate{return false;};view.Ask=delegate{return MessageBoxResult.No;};view.PrepareExit();view.Close();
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
 [STAThread] public static void Main(string[] args){DashboardTests.Run();if(args.Length>0){var a=new Account{Label="离线演示账号",ApiAccount="fake-offline",Time="21:05",Enabled=true};Dashboard.Render(args[0],new Config{Accounts=new List<Account>{a},SelectedId=a.Id});}System.Console.WriteLine("Dashboard offline tests passed");}
}
#endif
}
