using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;
using Wpf=System.Windows;

namespace FzuAttendance {
static class Rules {
 public static bool InWindow(DateTime now){return now.TimeOfDay>=TimeSpan.FromHours(21)&&now.TimeOfDay<TimeSpan.FromDays(1);}
 public static bool ValidTime(string text){TimeSpan t;return TimeSpan.TryParseExact(text,"hh\\:mm",CultureInfo.InvariantCulture,out t)&&t>=TimeSpan.FromHours(21)&&t<TimeSpan.FromDays(1);}
 public static string PlanTime(Account account,DateTime date){
  string value;
  if(!account.Plans.TryGetValue(date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out value))return account.Time;
  return value=="skip"?null:value;
 }
 public static bool Due(Account account,DateTime now){
  string time=PlanTime(account,now);TimeSpan at;
  return account.Enabled&&InWindow(now)&&ValidTime(time)&&TimeSpan.TryParse(time,CultureInfo.InvariantCulture,out at)&&now.TimeOfDay>=at;
 }
}
class Engine {
 readonly Config config;readonly Action<string> update;readonly object sync=new object();
 readonly Dictionary<string,DateTime> retry=new Dictionary<string,DateTime>();
 readonly Dictionary<string,DateTime> successDates=new Dictionary<string,DateTime>();
 sealed class Work {public readonly CancellationTokenSource Cancel=new CancellationTokenSource();public readonly TaskCompletionSource<bool> Done=new TaskCompletionSource<bool>();}
 readonly Dictionary<string,Work> active=new Dictionary<string,Work>();bool interruptRequested;
 public bool IsBusy{get{lock(sync)return active.Count>0;}}
 internal Func<bool> AutoAllowed=()=>true;
 internal Func<DateTime> Clock=Store.Now;
 internal Func<Account,Dictionary<string,string>> ReadHistory=Store.History;
 internal Action<Account,DateTime,string> WriteRecord=Store.Record;
 internal Func<Account,bool,bool,Action<string>,Task<ApiResult>> ApiCheck=ApiBackend.Check;
 public Engine(Config config,Action<string> update){this.config=config;this.update=update;}
 static void Cancel(Work work){try{work.Cancel.Cancel();}catch(ObjectDisposedException){}}
 public void CancelCurrent(Account account){Work work=null;lock(sync){if(account!=null)active.TryGetValue(Identity(account),out work);}if(work!=null)Cancel(work);}
 public async Task Interrupt(){
  Work[] running;lock(sync){interruptRequested=true;running=active.Values.ToArray();}
  foreach(var work in running)Cancel(work);
  try{await Task.WhenAll(running.Select(work=>work.Done.Task));}finally{lock(sync)interruptRequested=false;}
 }
 public void ResetRetry(){lock(sync)retry.Clear();}
 static string Identity(Account account){return (account.ApiAccount??"").Trim().ToLowerInvariant();}
 static Account Snapshot(Account a){return new Account{Id=a.Id,Label=a.Label,ApiAccount=a.ApiAccount,ApiSecret=a.ApiSecret,Time=a.Time,FixedPosition=a.FixedPosition,Enabled=a.Enabled,Plans=a.Plans};}
 bool Completed(Account account,DateTime now){
  lock(sync){DateTime date;if(successDates.TryGetValue(account.Id,out date)&&date==now.Date)return true;}
  try{
   string status;
   return ReadHistory(account).TryGetValue(now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out status)&&status=="success";
  }catch{return false;}
 }
 void RecordResult(Account account,DateTime date,bool success,RunLog log){
  if(success)lock(sync)successDates[account.Id]=date.Date;
  try{WriteRecord(account,date,success?"success":"failed");}
  catch{log.State("该账号的签到结果未能写入本地日历。","HISTORY_ERROR");}
 }
 public async Task Tick(){
  if(!AutoAllowed())return;
  var tasks=new List<Task>();var seen=new HashSet<string>();
  foreach(var source in config.Accounts.ToArray()){
   var account=Snapshot(source);
   if(!config.AutomationEnabled||!Rules.Due(account,Clock())||!seen.Add(Identity(account)))continue;
   tasks.Add(Run(account,false,false,false));
  }
  await Task.WhenAll(tasks);
 }
 public Task ScheduleSaved(Account account){
  if(account==null||!AutoAllowed())return Task.FromResult(false);
  account=Snapshot(account);
  DateTime now=Clock();
  if(!config.AutomationEnabled||!Rules.Due(account,now)||Completed(account,now))return Task.FromResult(false);
  lock(sync)retry.Remove(Identity(account));
  return Run(account,false,false,false);
 }
 public Task Check(Account account,bool dry,bool interactive){return account==null?Task.FromResult(false):Run(Snapshot(account),dry,interactive,true);}
 public Task SmsLogin(Account account){return Run(Snapshot(account),true,true,true,true);}
 async Task Run(Account account,bool dry,bool interactive,bool manual,bool smsLogin=false){
  string identity=Identity(account);
  Work work,previous;
  lock(sync){
   if(interruptRequested)return;
   active.TryGetValue(identity,out previous);
   if(smsLogin&&previous!=null)return;
   DateTime next;
   if(!manual&&(previous!=null||(retry.TryGetValue(identity,out next)&&Clock()<next)))return;
   work=new Work();active[identity]=work;
  }
  try{
   if(previous!=null){
    Cancel(previous);
    await previous.Done.Task;
   }
   if(smsLogin){
    var log=new RunLog(config,account,"验证码登录",update);
    using(Operation.Use(work.Cancel.Token,Clock()))try{
     var result=await ApiBackend.SmsLogin(account,log.Start);
     log.Finish(result,String.IsNullOrEmpty(result.Message)?"验证码登录未完成，请稍后重试。":result.Message);
    }catch(OperationCanceledException){log.Note("CANCELLED");}
    catch(LocalOperationException error){log.Local(error);}
    catch(Exception error){log.State("验证码登录未完成，请检查网络后重试。",error is TimeoutException?"TIMEOUT":"SMS_ERROR");}
   }else await CheckCore(account,dry,interactive,manual,work.Cancel);
  }finally{
   lock(sync){
    Work current;
    if(active.TryGetValue(identity,out current)&&current==work)active.Remove(identity);
    work.Cancel.Dispose();
   }
   work.Done.TrySetResult(true);
  }
 }
 async Task CheckCore(Account account,bool dry,bool interactive,bool manual,CancellationTokenSource cancellation){
  DateTime started=Clock();
  if(!manual&&(!AutoAllowed()||!config.AutomationEnabled||!Rules.Due(account,started)||Completed(account,started)))return;
  var log=new RunLog(config,account,dry?"检查连接":manual?"手动签到":"自动签到",update);
  using(Operation.Use(cancellation.Token,started))try{
   Operation.Throw();
   if(!dry&&!Rules.InWindow(started)){log.State("当前不在签到时段，可检查连接验证登录。","LOCAL_WINDOW");return;}
   var result=await ApiCheck(account,dry,interactive,log.Start);
   if(!dry)RecordResult(account,result.Success?Clock():started,result.Success,log);
   log.Finish(result,result.Message);
  }catch(LocalOperationException error){
   if(!dry)RecordResult(account,started,false,log);
   log.Local(error);
  }catch(OperationCanceledException){log.Note("CANCELLED");}
  catch(Exception error){
   log.State(error is TimeoutException?"接口响应超时，请稍后重试。":dry?"检查连接未完成，请检查该账号的设置和网络。":"接口连接失败，请稍后重试或检查账号设置。",error is TimeoutException?"TIMEOUT":"PIPE_ERROR");
  }finally{lock(sync)retry[Identity(account)]=Clock().AddMinutes(5);}
 }
}
// Dispatcher-owned update workflow. Every asynchronous or modal boundary rechecks
// both repository and generation, including a switch away and back to the same repo.
internal sealed class UpdateCoordinator {
 readonly Config config;long generation,activeGeneration,queuedGeneration;
 bool checking,manualRequested,queuedManual,installing,checkingVersion;
 CancellationTokenSource cancellation;
 IProgress<string> progress;
 internal Version Current=typeof(UpdateCoordinator).Assembly.GetName().Version;
 internal Func<string,Task<ReleaseUpdate>> Latest;
 internal Func<ReleaseUpdate,Task<string>> Download;
 internal Func<Version,string,DialogResult> Prompt;
 internal Func<Task> Interrupt;
 internal Func<bool> PrepareExit,IsQuit;
 internal Action<string,string> Install=UpdateClient.StartInstall;
 internal Action<string> Status,Log;
 internal Action Quit;
 internal Action<bool> SetUpdating;
 internal Func<bool> Busy=delegate{return false;};
 internal Action<string,bool> Controls=delegate{};
 internal Action<Config> Persist=Store.Save;
 internal UpdateCoordinator(Config value){
  config=value;
  Latest=source=>Task.Run(()=>UpdateClient.Latest(source,cancellation.Token,progress.Report));
  Download=release=>Task.Run(()=>UpdateClient.Download(release,cancellation.Token,progress.Report));
 }
 internal void SourceChanged(){
  generation++;manualRequested=false;queuedManual=false;Controls(null,false);
  if(cancellation!=null)cancellation.Cancel();
 }
 internal void Cancel(){
  if(!checking||installing)return;
  SourceChanged();Status("已取消本次更新。");
 }
 bool Valid(long epoch,string source){return epoch==generation&&!IsQuit()&&String.Equals(source,config.UpdateSource,StringComparison.OrdinalIgnoreCase);}
 internal async Task Check(bool automatic){
  if(checking){if(!automatic){
   if(activeGeneration==generation){
    manualRequested=true;
    if(checkingVersion){Controls("正在检查更新…",false);Status("正在连接 GitHub 检查更新（"+config.UpdateSource+"）…");}
    return;
   }
   queuedManual=true;queuedGeneration=generation;Status("正在连接 GitHub 检查更新（"+config.UpdateSource+"）…");
  }return;}
  checking=true;checkingVersion=true;activeGeneration=generation;cancellation=new CancellationTokenSource();
  try{await CheckCore(automatic,generation,config.UpdateSource);}
  finally{
   progress=null;cancellation.Dispose();cancellation=null;checking=false;manualRequested=false;
   if(installing){installing=false;SetUpdating(false);}
  }
  bool run=queuedManual&&queuedGeneration==generation&&!IsQuit();queuedManual=false;
  if(run)await Check(false);
 }
 async Task CheckCore(bool automatic,long epoch,string source){
  bool installRequested=false,failed=false;string installer=null;
  var operation=cancellation;
  progress=new Progress<string>(delegate(string message){
   if(operation==cancellation&&Valid(epoch,source)&&!installing&&(!automatic||manualRequested||installRequested))Controls(message,false);
  });
  try{
   source=UpdateClient.NormalizeSource(source);
   Controls(automatic?null:"正在检查更新…",false);
   if(!automatic)Status("正在连接 GitHub 检查更新（"+source+"）…");
   var release=await Latest(source);checkingVersion=false;if(!Valid(epoch,source))return;
   if(manualRequested)automatic=false;
   if(!UpdateClient.ShouldOffer(release.Version,Current,config.SkippedUpdateVersion,automatic)){if(!automatic)Status("当前来源 "+source+" 暂无更新，当前版本 v"+Current.ToString(3));return;}
   var choice=Prompt(release.Version,source);if(!Valid(epoch,source))return;
   if(choice==DialogResult.Ignore){
    var staged=Store.Json.Deserialize<Config>(Store.Json.Serialize(config));staged.SkippedUpdateVersion=release.Version.ToString(3);Persist(staged);
    if(!Valid(epoch,source))return;config.SkippedUpdateVersion=staged.SkippedUpdateVersion;
   }
   if(choice!=DialogResult.OK){if(!automatic)Status(choice==DialogResult.Ignore?"已跳过此版本（"+source+"）。":"已暂缓更新（"+source+"）。");return;}
   installRequested=true;Controls("正在下载安装包…",false);Status("正在从 "+source+" 下载新版安装包，请稍候…");
   installer=await Download(release);if(!Valid(epoch,source))return;
   // Only the final hand-off owns the attendance gate. Let existing work finish naturally.
   while(Busy()){
    Controls("校验通过，等待当前操作结束…",false);
    await Task.Delay(500,operation.Token);if(!Valid(epoch,source))return;
   }
   installing=true;SetUpdating(true);Controls(null,false);
   await Interrupt();if(!Valid(epoch,source))return;
   bool mayExit=PrepareExit();if(!Valid(epoch,source))return;
   if(!mayExit){Status("已取消更新安装。");return;}
   Status("校验通过，正在启动来自 "+source+" 的更新…");Install(installer,release.Hash);installer=null;Quit();
  }catch(Exception error){
   if(Valid(epoch,source)){
    if(!automatic||installRequested||manualRequested){
     failed=true;
     Controls(error is System.Net.WebException?"网络连接失败，可重试或打开发布页。":"更新未完成，请核对来源及校验信息。",true);
     Status("来源 "+source+" 的更新未完成。可重新检查或在浏览器中查看 GitHub 发布页。");
    }
    if(automatic)Log("自动更新检查或安装未完成。");
   }
  }finally{if(!failed)Controls(null,false);if(installer!=null)UpdateClient.ReleaseDownload(installer);}
 }
}
// The existing dispatcher timer is the only caller. Filesystem work stays on the pool.
internal sealed class CompletedUpdateMaintenance {
 static readonly Task Idle=Task.FromResult(false);
 DateTime nextScan=DateTime.MinValue;
 Task scan=Idle;
 internal Task Tick(DateTime utcNow){
  if(utcNow<nextScan||!scan.IsCompleted)return Idle;
  nextScan=utcNow.AddMinutes(5);
  scan=Task.Run((Action)UpdateClient.CleanCompletedWorkers);
  return scan;
 }
}
class MainController {
 readonly AgentServer server;
 readonly Config config;readonly Engine engine;readonly Dashboard ui;readonly NotifyIcon tray;
 readonly CompletedUpdateMaintenance updateMaintenance=new CompletedUpdateMaintenance();
 readonly DispatcherTimer timer,showRequests;readonly UpdateCoordinator updateFlow;bool quit,windowClosed,updating,preparingExit,managingDevice;
 public MainController(bool hidden){
  Store.MaintainLog();config=Store.Read();ui=new Dashboard(config);
  engine=new Engine(config,delegate(string message){ui.RefreshStatus(message);ui.RefreshCalendar();string text="晚点名助手 · "+message;tray.Text=text.Substring(0,Math.Min(63,text.Length));});
  ui.IsBusy=()=>managingDevice||engine.IsBusy||(updating&&!preparingExit);ui.ReadStartup=Startup.Enabled;ui.WriteStartup=Startup.Set;
  ui.CheckRequested=async account=>{if(!updating)await engine.Check(account,false,true);};
  ui.ProbeRequested=async account=>{if(!updating)await engine.Check(account,true,true);};
  ui.SmsLoginRequested=async account=>{if(!updating&&!managingDevice)await engine.SmsLogin(account);};
  var cloud=new CloudSync(config,()=>quit||updating||engine.IsBusy||ui.HasEdits,ui.PlanChanged,ui.CloudStatus);
  engine.AutoAllowed=()=>cloud.Ready;
  var delivery=new AccountDelivery(config,()=>quit||updating||engine.IsBusy||managingDevice||ui.HasEdits,ui.AccountReceived,ui.DeliveryStatus);
  delivery.CanSync=()=>cloud.Ready;
  ui.SaveDelivery=delivery.Configure;
  Action loadCloud=delegate{
   var binding=config.Cloud;
   ui.LoadCloud(binding!=null,binding==null?"":binding.Url,binding==null?"school-pc":binding.Device,binding!=null&&!String.IsNullOrEmpty(binding.ProtectedToken),binding!=null&&(binding.Enrolling||!String.IsNullOrEmpty(binding.ProtectedAgent)),
    binding!=null&&binding.ShareLabels==true,binding!=null&&(binding.Enrolling||binding.Rebind));
   if(binding!=null&&binding.Enrolling)ui.CloudStatus("请在「设备与密钥」中恢复未完成的操作。",false);
  };
  ui.Find<System.Windows.Controls.Button>("ManageDevice").Click+=delegate{
   if(!cloud.BeginManagement()){ui.RefreshStatus("请先保存或放弃修改，等待当前操作完成后再管理设备。");return;}
   managingDevice=true;
   try{new DeviceWindow(new DeviceManager(config)){Owner=ui}.ShowDialog();}
   finally{managingDevice=false;cloud.EndManagement();loadCloud();}
  };
  ui.SaveCloud=(enabled,url,id,key)=>{if(cloud.Configure(enabled,url,id,key))loadCloud();};
  ui.SaveLabelSharing=cloud.SetLabelSharing;
  ui.SyncCloud=async choice=>{await cloud.Poll(choice);await delivery.Tick(true);};
  loadCloud();
  ui.AccountSaved=async account=>{await engine.ScheduleSaved(account);};
  updateFlow=new UpdateCoordinator(config){Status=ui.RefreshStatus,Log=Store.Log,IsQuit=()=>quit,SetUpdating=value=>updating=value,Prompt=ShowUpdatePrompt,Interrupt=engine.Interrupt,Install=UpdateClient.StartInstall,Quit=Quit,
   PrepareExit=delegate{preparingExit=true;try{return ui.PrepareExit();}finally{preparingExit=false;}}};
  updateFlow.Busy=()=>engine.IsBusy||managingDevice;
  updateFlow.Controls=ui.UpdateControls;
  ui.UpdateSourceChanged=updateFlow.SourceChanged;ui.CancelUpdateRequested=updateFlow.Cancel;
  ui.UpdateRequested=async delegate{await CheckForUpdate(false);};
  var menu=new ContextMenuStrip();menu.Items.Add("打开助手",null,delegate{Show();});
  var agent=new AgentApi(config,()=>managingDevice||quit||updating||engine.IsBusy||ui.HasEdits,ui.PlanChanged);
  var automation=menu.Items.Add("自动签到总开关");
  menu.Opening+=delegate{automation.Text=config.AutomationEnabled?"暂停全部自动签到":"恢复自动签到总开关";};
  automation.Click+=delegate{
   var reply=agent.Handle("PUT","/v1/automation",config.AutomationEnabled?"{\"enabled\":false}":"{\"enabled\":true}");
   if(reply.Status!=200){Show();ui.RefreshStatus("总开关未更改，请确认账号已保存、没有进行中的操作且配置可写。");}
  };
  menu.Items.Add("检查连接",null,async delegate{Account a=config.Accounts.FirstOrDefault(x=>x.Id==config.SelectedId);if(a!=null&&!updating&&!managingDevice)await engine.Check(a,true,true);});
  menu.Items.Add("检查更新",null,async delegate{Show();await CheckForUpdate(false);});
  menu.Items.Add("退出助手",null,async delegate{if(managingDevice||updating)return;updateFlow.Cancel();updating=true;await engine.Interrupt();Quit();});
  tray=new NotifyIcon{Text="晚点名助手",Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath)??SystemIcons.Application,Visible=true,ContextMenuStrip=menu};tray.DoubleClick+=delegate{Show();};
  if(config.WindowWidth>0&&config.WindowHeight>0){ui.Width=Math.Max(ui.MinWidth,Math.Min(config.WindowWidth,Wpf.SystemParameters.WorkArea.Width));ui.Height=Math.Max(ui.MinHeight,Math.Min(config.WindowHeight,Wpf.SystemParameters.WorkArea.Height));}
  if(config.WindowMaximized)ui.WindowState=Wpf.WindowState.Maximized;
  ui.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(e.Cancel)return;SaveWindowGeometry();if(!quit){e.Cancel=true;ui.Dispatcher.BeginInvoke(new Action(delegate{if(!quit)ui.Hide();}));}};
  ui.Closed+=delegate{windowClosed=true;};
  ui.SizeChanged+=delegate{SaveWindowGeometry();};ui.StateChanged+=delegate{SaveWindowGeometry();};
  showRequests=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};showRequests.Tick+=delegate{if(Program.ShowRequest.WaitOne(0))Show();};showRequests.Start();
  timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
  timer.Tick+=async delegate{
   var cache=updateMaintenance.Tick(DateTime.UtcNow);
   if(Store.MaintainLog())ui.RefreshCalendar();
   if(!updating){
    await cloud.Tick();
    if(!updating&&!quit)await engine.Tick();
    if(!updating&&!quit)await delivery.Tick();
   }
   await cache;
  };timer.Start();
  try{server=AgentServer.StartConfigured(agent,ui.Dispatcher);}
  catch{Store.Log("计划 API 启动失败，请检查配置、端口和证书。");ui.RefreshStatus("计划 API 启动失败，请检查配置、端口和证书。");}
  if(!hidden)Show();
  Wpf.Application.Current.Dispatcher.BeginInvoke(new Action(async delegate{await CheckForUpdate(true);}));
  Wpf.Application.Current.Dispatcher.BeginInvoke(new Action(async delegate{if(!updating){await cloud.Tick();if(!updating&&!quit)await engine.Tick();}}));
 }
 void Show(){ui.Show();if(ui.WindowState==Wpf.WindowState.Minimized)ui.WindowState=Wpf.WindowState.Normal;ui.Activate();}
 void Quit(){quit=true;preparingExit=true;try{ui.Close();}finally{preparingExit=false;}if(!windowClosed){quit=false;updating=false;return;}if(server!=null)server.Dispose();timer.Stop();showRequests.Stop();tray.Visible=false;tray.Dispose();Wpf.Application.Current.Shutdown();}
 void SaveWindowGeometry(){
  if(ui.WindowState==Wpf.WindowState.Minimized)return;
  var bounds=ui.WindowState==Wpf.WindowState.Maximized?ui.RestoreBounds:new Wpf.Rect(0,0,ui.ActualWidth,ui.ActualHeight);
  if(bounds.Width<ui.MinWidth||bounds.Height<ui.MinHeight)return;
  int width=(int)Math.Round(bounds.Width),height=(int)Math.Round(bounds.Height);bool maximized=ui.WindowState==Wpf.WindowState.Maximized;
  if(config.WindowWidth==width&&config.WindowHeight==height&&config.WindowMaximized==maximized)return;
  config.WindowWidth=width;config.WindowHeight=height;config.WindowMaximized=maximized;try{Store.SaveWindowGeometry(config);}catch{}
 }
 Task CheckForUpdate(bool automatic){
  // Both page and tray share the attendance guard. An update already in flight
  // must still accept a manual request queued for a newly saved repository.
  if(managingDevice||updating)return Task.FromResult(false);
  if(engine.IsBusy){if(!automatic)ui.RefreshStatus("正在处理签到，请等待本次操作结束后再检查更新。");return Task.FromResult(false);}
  return updateFlow.Check(automatic);
 }
 DialogResult ShowUpdatePrompt(Version version,string source){
  using(var dialog=new Form{Text="晚点名助手更新",ClientSize=new Size(440,205),FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterScreen,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=true}){
   var message=new Label{Text="发现新版 v"+version.ToString(3)+"。\n来源："+source+"\n确认后下载并安装此仓库发布的安装包。",AutoSize=true,MaximumSize=new Size(400,0),Location=new Point(20,20)};
   var skip=new CheckBox{Text="暂不提醒此版本",Checked=true,AutoSize=true,Location=new Point(20,110)};
   var later=new Button{Text="暂不更新",Size=new Size(100,32),Location=new Point(209,155)};
   var install=new Button{Text="立即更新",DialogResult=DialogResult.OK,Size=new Size(100,32),Location=new Point(317,155)};
   later.Click+=delegate{dialog.DialogResult=skip.Checked?DialogResult.Ignore:DialogResult.Cancel;};
   dialog.Controls.AddRange(new Control[]{message,skip,later,install});dialog.AcceptButton=install;dialog.KeyPreview=true;
   dialog.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;dialog.DialogResult=DialogResult.Cancel;}};
   var choice=dialog.ShowDialog();if(choice==DialogResult.OK&&!ui.IsVisible)Show();return choice;
  }
 }
}
static class Startup {
 const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run";const string Name="FzuAttendanceAssistant";
 public static bool Enabled(){using(var k=Registry.CurrentUser.OpenSubKey(Key)){return k!=null&&k.GetValue(Name)!=null;}}
 public static void Set(bool enabled){using(var k=Registry.CurrentUser.CreateSubKey(Key)){if(enabled)k.SetValue(Name,"\""+Application.ExecutablePath+"\" --background");else k.DeleteValue(Name,false);}}
}
static class Program {
 internal static readonly EventWaitHandle ShowRequest=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\FzuAttendanceAssistant.ShowSettings.v1");
 [STAThread]static int Main(string[] args){try{
  if(args.Contains("--install-update"))return UpdateClient.Worker(args);
  if(args.Contains("--update-test")){UpdateClient.Tests();return 0;}
  if(args.Contains("--render-ui")){Dashboard.Render(Path.Combine(Store.Dir,"ui-preview"),Store.Read());return 0;}
  if(args.Contains("--update-probe")){string source=UpdateClient.NormalizeSource(Store.Read().UpdateSource);UpdateClient.Probe(UpdateClient.Latest(source),UpdateClient.Download);return 0;}
  if(args.Contains("--enable-startup")){Startup.Set(true);return 0;}if(args.Contains("--disable-startup")){Startup.Set(false);return 0;}
  if(!Standalone.CorrectSession(args))return 2;if(Standalone.HandOffIfNeeded(args))return 0;
  if(args.Contains("--lifetime-canary")){Standalone.Canary();return 0;}
  bool created;using(var mutex=new Mutex(true,@"Local\FzuAttendanceAssistant.v1",out created)){
   if(!created){if(!args.Contains("--background"))ShowRequest.Set();return 0;}
   Standalone.Record("runtime-lifetime.json");
   var app=new Wpf.Application{ShutdownMode=Wpf.ShutdownMode.OnExplicitShutdown};
   var controller=new MainController(args.Contains("--background"));app.Run();GC.KeepAlive(controller);
  }return 0;
 }catch(Exception e){Store.Log(Store.SafeError(e));MessageBox.Show(Store.SafeError(e),"晚点名助手",MessageBoxButtons.OK,MessageBoxIcon.Warning);return 1;}}
}
}
