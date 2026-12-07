using System;
using System.Collections.Generic;
using System.Diagnostics;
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
 public static bool Due(Account account,DateTime now){TimeSpan at;return account.Enabled&&InWindow(now)&&ValidTime(account.Time)&&TimeSpan.TryParse(account.Time,CultureInfo.InvariantCulture,out at)&&now.TimeOfDay>=at;}
 public static DateTime NextPlan(Account account,DateTime now){TimeSpan at;if(!TimeSpan.TryParse(account.Time,CultureInfo.InvariantCulture,out at))at=TimeSpan.FromHours(21)+TimeSpan.FromMinutes(5);DateTime next=now.Date+at;return next>now?next:next.AddDays(1);}
}
class Engine {
 readonly Config config;readonly Action<string> update;readonly object sync=new object();
 readonly Dictionary<string,DateTime> retry=new Dictionary<string,DateTime>();
 sealed class Work {public readonly CancellationTokenSource Cancel=new CancellationTokenSource();public readonly TaskCompletionSource<bool> Done=new TaskCompletionSource<bool>();}
 readonly Dictionary<string,Work> active=new Dictionary<string,Work>();bool interruptRequested;
 public bool IsBusy{get{lock(sync)return active.Count>0;}}
 internal Func<DateTime> Clock=Store.Now;
 internal Func<Account,Dictionary<string,string>> ReadHistory=Store.History;
 internal Action<Account,DateTime,string> WriteRecord=Store.Record;
 internal Func<Account,bool,bool,bool,Action<string>,Task<ApiResult>> ApiCheck=ApiBackend.Check;
 public Engine(Config config,Action<string> update){this.config=config;this.update=update;}
 static void Cancel(Work work){try{work.Cancel.Cancel();}catch(ObjectDisposedException){}}
 public void CancelCurrent(Account account){Work work=null;lock(sync){if(account!=null)active.TryGetValue(Identity(account),out work);}if(work!=null)Cancel(work);}
 public async Task Interrupt(){
  Work[] running;lock(sync){interruptRequested=true;running=active.Values.ToArray();}
  foreach(var work in running)Cancel(work);
  try{await Task.WhenAll(running.Select(work=>work.Done.Task));}finally{lock(sync)interruptRequested=false;}
 }
 public void ResetRetry(){lock(sync)retry.Clear();}
 void State(string text){try{Store.Log(text);}catch{}if(update!=null)update(text);}
 static string Identity(Account account){return (account.ApiAccount??"").Trim().ToLowerInvariant();}
 static Account Snapshot(Account a){return new Account{Id=a.Id,Label=a.Label,ApiAccount=a.ApiAccount,ApiSecret=a.ApiSecret,Time=a.Time,FixedPosition=a.FixedPosition,Enabled=a.Enabled};}
 bool Completed(Account account,DateTime now){string status;return ReadHistory(account).TryGetValue(now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out status)&&status=="success";}
 public async Task Tick(){
  var tasks=new List<Task>();var seen=new HashSet<string>();
  foreach(var source in config.Accounts.ToArray()){
   var account=Snapshot(source);DateTime now=Clock();if(!Rules.Due(account,now)||!seen.Add(Identity(account)))continue;
   lock(sync){DateTime next;if(interruptRequested)break;if(retry.TryGetValue(Identity(account),out next)&&now<next)continue;}
   tasks.Add(Run(account,false,false,false));
  }
  await Task.WhenAll(tasks);
 }
 public Task Check(Account account,bool dry,bool interactive){return account==null?Task.FromResult(false):Run(Snapshot(account),dry,interactive,true);}
 async Task Run(Account account,bool dry,bool interactive,bool notifyBusy){
  string identity=Identity(account);Work work;
  lock(sync){if(interruptRequested||active.ContainsKey(identity)){if(notifyBusy)State("该账号正在处理请求，请稍后再试。");return;}work=new Work();active.Add(identity,work);}
  try{await CheckCore(account,dry,interactive,work.Cancel);}
  catch{State("该账号的本地记录未能保存，请在运行日志页检查记录；其他账号继续执行。");}
  finally{lock(sync){active.Remove(identity);work.Cancel.Dispose();work.Done.TrySetResult(true);}}
 }
 async Task CheckCore(Account account,bool dry,bool interactive,CancellationTokenSource cancellation){
  DateTime started=Clock();bool attempted=false,priorPending=false;
  using(Operation.Use(cancellation.Token,started))try{
   Operation.Throw();
   if(!dry){
    if(!Rules.InWindow(started)){State("当前不在签到时段，可检查连接验证登录。");return;}
    if(Completed(account,started)){if(interactive)State("该账号今日已确认签到成功，本次未重复提交。");return;}
    string previous;priorPending=ReadHistory(account).TryGetValue(started.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),out previous)&&previous=="pending";
    // 提交是否发生由 bridge 的持久账本判断；本地明确启动失败会纠正为 failed。
    WriteRecord(account,started,"pending");attempted=true;
   }
   var result=await ApiCheck(account,dry,interactive,false,State);
   if(!dry)WriteRecord(account,started,result.Status=="success"?"success":result.Status=="failed"?result.LocalFailure&&priorPending?"pending":"failed":"pending");
   State(result.Message);
  }catch(LocalOperationException error){if(!dry&&attempted)WriteRecord(account,started,priorPending?"pending":"failed");State(error.Message+(priorPending?" 前次待确认记录仍保留，恢复后先查询服务器状态。":""));}
  catch(OperationCanceledException){if(!dry&&attempted)State("本次请求已停止，结果待确认；恢复后会先查询服务器状态。");}
  catch(Exception){State(dry?"检查连接未完成，请检查该账号的设置和网络；可在运行日志页查看记录。":attempted?"该账号请求未完成，结果待确认；后续先查询服务器状态，其他账号继续执行。":"该账号的历史或配置读取未完成，其他账号继续执行。");}
  finally{if(!dry)lock(sync)retry[Identity(account)]=Clock().AddMinutes(5);}
 }
}
// 仅启动本机账本清理入口，不接收账号、凭据或签到参数。
class LocalLedgerMaintenance {
 readonly object sync=new object();bool running;DateTime completedDay=DateTime.MinValue,retryAt=DateTime.MinValue;
 internal Func<DateTime> Clock=Store.Now;
 internal Func<Task<bool>> Prune=PruneLocal;
 internal Action ReportFailure=delegate{Store.Log("本地提交账本清理未完成，将在五分钟后重试。");};
 static bool Deferred(DateTime time){return time.TimeOfDay>=TimeSpan.FromHours(21)-TimeSpan.FromMinutes(1);}
 public async Task Tick(){
  DateTime started=Clock();
  // The local sweep can hold an account's IPC lock. Leave a minute before the
  // 21:00 attendance window for its 30s timeout and process termination.
  if(Deferred(started))return;
  lock(sync){if(running||completedDay==started.Date||started<retryAt)return;running=true;}
  try{
   await Task.Run(async delegate{
    DateTime launched=Clock();
    if(Deferred(launched)||!await Prune().ConfigureAwait(false))return;
    lock(sync){completedDay=launched.Date;retryAt=DateTime.MinValue;}
   }).ConfigureAwait(false);
  }
  catch{lock(sync)retryAt=Clock().AddMinutes(5);try{ReportFailure();}catch{}}
  finally{lock(sync)running=false;}
 }
 static Task<bool> PruneLocal(){
  string root=Path.Combine(Store.DataDir,"api-intents");
  var start=new ProcessStartInfo(Path.Combine(Store.Dir,"runtime","node.exe"),"\""+Path.Combine(Store.Dir,"api","bridge-state.js")+"\" --scheduled-prune \""+root+"\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Store.Dir};
  using(var process=Process.Start(start)){
   if(process==null)throw new IOException("本地清理进程未启动。");
   try{
    // 持续排空两个管道，不保存、显示或写入子进程的原始输出。
    process.OutputDataReceived+=delegate{};process.ErrorDataReceived+=delegate{};process.BeginOutputReadLine();process.BeginErrorReadLine();
    if(!process.WaitForExit(30000))throw new TimeoutException();
    process.WaitForExit();
    if(process.ExitCode==2)return Task.FromResult(false);
    if(process.ExitCode!=0)throw new IOException("本地清理进程未完成。");
   }finally{try{if(!process.HasExited){process.Kill();process.WaitForExit(5000);}}catch{}}
  }
  return Task.FromResult(true);
 }
}
// Dispatcher-owned update workflow. Every asynchronous or modal boundary rechecks
// both repository and generation, including a switch away and back to the same repo.
internal sealed class UpdateCoordinator {
 readonly Config config;long generation,activeGeneration,queuedGeneration;
 bool checking,manualRequested,queuedManual;
 internal Version Current=typeof(UpdateCoordinator).Assembly.GetName().Version;
 internal Func<string,Task<ReleaseUpdate>> Latest=source=>Task.Run(()=>UpdateClient.Latest(source));
 internal Func<ReleaseUpdate,Task<string>> Download=release=>Task.Run(()=>UpdateClient.Download(release));
 internal Func<Version,string,DialogResult> Prompt;
 internal Func<Task> Interrupt;
 internal Func<bool> PrepareExit,IsQuit;
 internal Action<string,string> Install=UpdateClient.StartInstall;
 internal Action<string> Status,Log;
 internal Action Quit;
 internal Action<bool> SetUpdating;
 internal Action<Config> Persist=Store.Save;
 internal UpdateCoordinator(Config value){config=value;}
 internal void SourceChanged(){generation++;manualRequested=false;queuedManual=false;}
 bool Valid(long epoch,string source){return epoch==generation&&!IsQuit()&&String.Equals(source,config.UpdateSource,StringComparison.OrdinalIgnoreCase);}
 internal async Task Check(bool automatic){
  if(checking){if(!automatic){if(activeGeneration==generation)manualRequested=true;else{queuedManual=true;queuedGeneration=generation;}Status("正在连接 GitHub 检查更新（"+config.UpdateSource+"）…");}return;}
  checking=true;activeGeneration=generation;
  try{await CheckCore(automatic,generation,config.UpdateSource);}
  finally{checking=false;manualRequested=false;SetUpdating(false);}
  bool run=queuedManual&&queuedGeneration==generation&&!IsQuit();queuedManual=false;
  if(run)await Check(false);
 }
 async Task CheckCore(bool automatic,long epoch,string source){
  bool installRequested=false;string installer=null;
  try{
   source=UpdateClient.NormalizeSource(source);
   if(!automatic)Status("正在连接 GitHub 检查更新（"+source+"）…");
   var release=await Latest(source);if(!Valid(epoch,source))return;
   if(manualRequested)automatic=false;
   if(!UpdateClient.ShouldOffer(release.Version,Current,config.SkippedUpdateVersion,automatic)){if(!automatic)Status("当前来源 "+source+" 暂无更新，当前版本 v"+Current.ToString(3));return;}
   var choice=Prompt(release.Version,source);if(!Valid(epoch,source))return;
   if(choice==DialogResult.Ignore){
    var staged=Store.Json.Deserialize<Config>(Store.Json.Serialize(config));staged.SkippedUpdateVersion=release.Version.ToString(3);Persist(staged);
    if(!Valid(epoch,source))return;config.SkippedUpdateVersion=staged.SkippedUpdateVersion;
   }
   if(choice!=DialogResult.OK){if(!automatic)Status(choice==DialogResult.Ignore?"已跳过此版本（"+source+"）。":"已暂缓更新（"+source+"）。");return;}
   installRequested=true;SetUpdating(true);Status("正在从 "+source+" 下载新版安装包，请稍候…");
   installer=await Download(release);if(!Valid(epoch,source))return;
   await Interrupt();if(!Valid(epoch,source))return;
   bool mayExit=PrepareExit();if(!Valid(epoch,source))return;
   if(!mayExit){Status("已取消更新安装。");return;}
   Status("校验通过，正在启动来自 "+source+" 的更新…");Install(installer,release.Hash);installer=null;Quit();
  }catch(Exception){if(Valid(epoch,source)){if(!automatic||installRequested||manualRequested)Status("来源 "+source+" 的更新未完成，请检查仓库地址、发布版本和网络后重试。");if(automatic)Log("自动更新检查或安装未完成。");}}
  finally{if(installer!=null)UpdateClient.ReleaseDownload(installer);}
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
 readonly Config config;readonly Engine engine;readonly Dashboard ui;readonly NotifyIcon tray;
 readonly LocalLedgerMaintenance ledgerMaintenance=new LocalLedgerMaintenance();
 readonly CompletedUpdateMaintenance updateMaintenance=new CompletedUpdateMaintenance();
 readonly DispatcherTimer timer,showRequests;readonly UpdateCoordinator updateFlow;bool quit,windowClosed,updating,preparingExit;
 public MainController(bool hidden){
  Store.MaintainLog();config=Store.Read();ui=new Dashboard(config);
  engine=new Engine(config,delegate(string message){ui.RefreshStatus(message);ui.RefreshCalendar();string text="晚点名助手 · "+message;tray.Text=text.Substring(0,Math.Min(63,text.Length));});
  ui.IsBusy=()=>engine.IsBusy||(updating&&!preparingExit);ui.ReadStartup=Startup.Enabled;ui.WriteStartup=Startup.Set;
  ui.CheckRequested=async account=>{if(!updating)await engine.Check(account,false,true);};
  ui.ProbeRequested=async account=>{if(!updating)await engine.Check(account,true,true);};
  ui.Saved=delegate{engine.ResetRetry();ui.RefreshCalendar();ui.RefreshStatus("设置已保存，将按各账号设定时间执行。");};
  updateFlow=new UpdateCoordinator(config){Status=ui.RefreshStatus,Log=Store.Log,IsQuit=()=>quit,SetUpdating=value=>updating=value,Prompt=ShowUpdatePrompt,Interrupt=engine.Interrupt,Install=UpdateClient.StartInstall,Quit=Quit,
   PrepareExit=delegate{preparingExit=true;try{return ui.PrepareExit();}finally{preparingExit=false;}}};
  ui.UpdateSourceChanged=updateFlow.SourceChanged;
  ui.UpdateRequested=async delegate{await CheckForUpdate(false);};
  var menu=new ContextMenuStrip();menu.Items.Add("打开助手",null,delegate{Show();});
  menu.Items.Add("检查连接",null,async delegate{Account a=config.Accounts.FirstOrDefault(x=>x.Id==config.SelectedId);if(a!=null&&!updating)await engine.Check(a,true,true);});
  menu.Items.Add("检查更新",null,async delegate{await CheckForUpdate(false);});
  menu.Items.Add("退出助手",null,async delegate{updating=true;await engine.Interrupt();Quit();});
  tray=new NotifyIcon{Text="晚点名助手",Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath)??SystemIcons.Application,Visible=true,ContextMenuStrip=menu};tray.DoubleClick+=delegate{Show();};
  if(config.WindowWidth>0&&config.WindowHeight>0){ui.Width=Math.Max(ui.MinWidth,Math.Min(config.WindowWidth,Wpf.SystemParameters.WorkArea.Width));ui.Height=Math.Max(ui.MinHeight,Math.Min(config.WindowHeight,Wpf.SystemParameters.WorkArea.Height));}
  if(config.WindowMaximized)ui.WindowState=Wpf.WindowState.Maximized;
  ui.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(e.Cancel)return;SaveWindowGeometry();if(!quit){e.Cancel=true;ui.Dispatcher.BeginInvoke(new Action(delegate{if(!quit)ui.Hide();}));}};
  ui.Closed+=delegate{windowClosed=true;};
  ui.SizeChanged+=delegate{SaveWindowGeometry();};ui.StateChanged+=delegate{SaveWindowGeometry();};
  showRequests=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};showRequests.Tick+=delegate{if(Program.ShowRequest.WaitOne(0))Show();};showRequests.Start();
  timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
  timer.Tick+=async delegate{var cache=updateMaintenance.Tick(DateTime.UtcNow);var maintenance=ledgerMaintenance.Tick();if(Store.MaintainLog())ui.RefreshCalendar();if(!updating)await engine.Tick();await maintenance;await cache;};timer.Start();
  Wpf.Application.Current.Dispatcher.BeginInvoke(new Action(async delegate{await ledgerMaintenance.Tick();}));
  if(!hidden)Show();
  Wpf.Application.Current.Dispatcher.BeginInvoke(new Action(async delegate{await CheckForUpdate(true);}));
 }
 void Show(){ui.Show();if(ui.WindowState==Wpf.WindowState.Minimized)ui.WindowState=Wpf.WindowState.Normal;ui.Activate();}
 void Quit(){quit=true;preparingExit=true;try{ui.Close();}finally{preparingExit=false;}if(!windowClosed){quit=false;updating=false;return;}timer.Stop();showRequests.Stop();tray.Visible=false;tray.Dispose();Wpf.Application.Current.Shutdown();}
 void SaveWindowGeometry(){
  if(ui.WindowState==Wpf.WindowState.Minimized)return;
  var bounds=ui.WindowState==Wpf.WindowState.Maximized?ui.RestoreBounds:new Wpf.Rect(0,0,ui.ActualWidth,ui.ActualHeight);
  if(bounds.Width<ui.MinWidth||bounds.Height<ui.MinHeight)return;
  int width=(int)Math.Round(bounds.Width),height=(int)Math.Round(bounds.Height);bool maximized=ui.WindowState==Wpf.WindowState.Maximized;
  if(config.WindowWidth==width&&config.WindowHeight==height&&config.WindowMaximized==maximized)return;
  config.WindowWidth=width;config.WindowHeight=height;config.WindowMaximized=maximized;try{Store.Save(config);}catch{}
 }
 Task CheckForUpdate(bool automatic){
  // Both page and tray share the attendance guard. An update already in flight
  // must still accept a manual request queued for a newly saved repository.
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
   return dialog.ShowDialog();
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
