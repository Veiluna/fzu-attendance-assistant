using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FzuAttendance {
internal static class DeviceWindowTests {
 const string Address="https://sync.example.com", Device="lab-pc";
 static readonly string DeviceKey=new string('a',64), AgentKey=new string('b',64), Code=new string('c',64);
 sealed class Fake : IDeviceManager {
  public string Url{get;set;}
  public string Id{get;set;}
  public bool Bound{get;set;}
  public bool HasAgent{get;set;}
  public bool Pending{get;set;}
  internal int reads,registrations,bindings,imports,exports,rotations,retries,clears;
  internal TaskCompletionSource<string> operation;
  internal string url,id,code,key,agent,input,output;
  public Task<string> Register(string address,string device,string value){
   registrations++;url=address;id=device;code=value;
   return operation.Task;
  }
  public Task<string> Bind(string address,string device,string token,string agentToken){
   bindings++;url=Url=address;id=Id=device;key=token;agent=agentToken;
   Bound=true;HasAgent=agent.Length>0;
   return Task.FromResult("已绑定。");
  }
  public Task<string> Import(string path){imports++;input=path;throw new Exception("private-path");}
  public Task<string> Rotate(){rotations++;Pending=true;throw new DeviceError("换钥待恢复。");}
  public Task<string> Retry(){retries++;Bound=HasAgent=true;Pending=false;return Task.FromResult("已恢复。");}
  public string Unbind(){clears++;Bound=HasAgent=Pending=false;Id=Url="";return "已解除。";}
  public string Key(bool agentToken){reads++;return agentToken?AgentKey:DeviceKey;}
  public void Export(string path){exports++;output=path;}
 }
 static int checks;
 static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message);}
 static void Click(DeviceWindow window,string name){
  window.Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  window.UpdateLayout();
 }
 static DeviceWindow Open(Fake manager){
  var window=new DeviceWindow(manager){ShowActivated=false,ShowInTaskbar=false};
  window.Confirm=delegate{throw new Exception("不可弹出实机确认框");};
  window.PickImport=window.PickExport=delegate{return null;};
  window.CopyData=delegate{throw new Exception("不可写入实机剪贴板");};
  window.Show();window.UpdateLayout();
  return window;
 }
 static string Status(DeviceWindow window){return window.Find<TextBlock>("Status").Text;}
 static void Fits(DeviceWindow window,string name){
  var button=window.Find<Button>(name);
  Check(button.IsVisible&&button.IsEnabled&&button.ActualWidth>0&&
   window.Find<ScrollViewer>("Scroll").ComputedVerticalScrollBarVisibility!=Visibility.Visible,"默认窗口可直接使用 "+name);
 }
 static void Registration(){
  var fake=new Fake{operation=new TaskCompletionSource<string>()};
  var window=Open(fake);
  try{
   Check(window.Width<=840&&window.Height<=650,"弹窗不超过主窗口");
   Fits(window,"Register");Fits(window,"Import");
   var url=window.Find<TextBox>("Url");var id=window.Find<TextBox>("Id");var code=window.Find<PasswordBox>("Code");
   Check(!url.IsUndoEnabled&&!id.IsUndoEnabled,"普通输入不保留撤销历史");
   url.Text=Address+"?token="+DeviceKey;id.Text=AgentKey;
   Check(url.Text==""&&id.Text=="","误粘密钥立即清空，不等提交");
   url.Text="https://private-user@sync.example.com";id.Text=Device;code.Password=Code;Click(window,"Register");
   Check(fake.registrations==0&&!Status(window).Contains("private-user")&&url.Text=="","拒绝并清空包含凭据的地址");
   url.Text=Address+"/";id.Text=DeviceKey;code.Password=Code;Click(window,"Register");
   Check(fake.registrations==0&&id.Text=="","拒绝误粘到 ID 的密钥，不能截断为合法 ID");
   id.Text=Device;code.Password=Code;Click(window,"Existing");
   Check(code.Password==""&&!code.IsVisible,"切换模式清空授权码");
   Click(window,"New");code.Password=Code;Click(window,"Register");Click(window,"Register");
   Check(fake.registrations==1&&fake.code==Code&&fake.id==Device&&fake.url==Address,"注册参数归一化且仅提交一次");
   Check(code.Password==""&&!url.IsEnabled&&!window.Find<Button>("Import").IsEnabled,"提交后立即清空并锁住输入");
   window.Close();Check(window.IsVisible,"异步操作期间阻止关闭");
   fake.Id=Device;fake.Url=Address;fake.Pending=true;fake.operation.SetException(new Exception("private-detail"));
   window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));window.UpdateLayout();
   Check(!Status(window).Contains("private-detail")&&window.Find<Button>("Retry").IsVisible,"异常不回显且切换为待恢复状态");
   Click(window,"Register");Click(window,"Import");Click(window,"Bind");
   Check(fake.registrations==1&&fake.bindings==0&&fake.imports==0,"待恢复时禁止重复注册、绑定和导入");
   Click(window,"Retry");
   Check(fake.retries==1&&fake.reads==0&&window.Find<Button>("CopyAgent").IsVisible,"注册恢复后展示设备且不读取密钥");
  }finally{window.Close();}
 }
 static void Success(){
  var fake=new Fake{operation=new TaskCompletionSource<string>()};
  var window=Open(fake);
  try{
   window.Find<TextBox>("Url").Text=Address;
   window.Find<TextBox>("Id").Text=Device;
   window.Find<PasswordBox>("Code").Password=Code+"a";
   Click(window,"Register");
   Check(fake.registrations==0&&!Status(window).Contains(Code),"过长授权码不可截断或回显");
   window.Find<PasswordBox>("Code").Password=Code;
   Click(window,"Register");
   fake.Url=Address;fake.Id=Device;fake.Bound=fake.HasAgent=true;
   fake.operation.SetResult("注册成功。");
   window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));window.UpdateLayout();
   Fits(window,"CopyAgent");
   Check(Status(window)=="注册成功。"&&fake.reads==0,"成功注册后不自动复制");
   window.Confirm=delegate{return true;};Click(window,"Unbind");
   Check(fake.clears==1&&window.Find<TextBox>("Url").Text==""&&window.Find<TextBox>("Id").Text=="","解绑后清除旧设备信息");
  }finally{window.Close();}
 }
 static void Binding(){
  var fake=new Fake();var window=Open(fake);
  try{
   Click(window,"Existing");Fits(window,"Bind");
   var url=window.Find<TextBox>("Url");var id=window.Find<TextBox>("Id");
   var key=window.Find<PasswordBox>("DeviceKey");var agent=window.Find<PasswordBox>("AgentKey");
   url.Text=Address;id.Text=Device;key.Password=DeviceKey;Click(window,"Bind");
   Check(fake.key==DeviceKey&&fake.agent==""&&fake.reads==0&&key.Password=="","单独绑定设备密钥");
   Fits(window,"Supplement");Fits(window,"Import");Fits(window,"CopyDevice");
   Check(!window.Find<Button>("Rotate").IsEnabled,"补录 Agent 密钥后才能换钥");
   Click(window,"CopyAgent");Check(fake.reads==0,"禁止读取缺失的 Agent 密钥");
   Click(window,"Supplement");Fits(window,"Bind");
   Check(url.IsReadOnly&&id.IsReadOnly&&url.Text==Address&&id.Text==Device,"补录锁定已有设备");
   id.Text="other";agent.Password=AgentKey;Click(window,"Bind");
   Check(fake.bindings==1,"补录拒绝跨设备覆盖");
   id.Text=Device;agent.Password=AgentKey;Click(window,"Bind");
   Check(fake.bindings==2&&fake.key==""&&fake.agent==AgentKey&&agent.Password=="","补录仅传入 Agent 密钥");
   Fits(window,"Export");Fits(window,"Rotate");Fits(window,"Unbind");
   Check(fake.reads==0&&window.Find<TextBlock>("DeviceMask").Text==window.Find<TextBlock>("AgentMask").Text,"两枚密钥使用固定掩码");
   DataObject data=null;window.CopyData=delegate(DataObject value){data=value;};
   Click(window,"CopyDevice");
   Check(fake.reads==1&&data.GetText()==DeviceKey&&!Status(window).Contains(DeviceKey)&&
    data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"),"设备密钥仅显式复制，并要求 Windows 排除剪贴板历史");
   Click(window,"CopyAgent");
   Check(fake.reads==2&&data.GetText()==AgentKey&&!Status(window).Contains(AgentKey),"Agent 密钥单独复制");
   Click(window,"Export");Click(window,"Import");Check(fake.exports==0&&fake.imports==0,"文件对话框取消不执行操作");
   window.PickExport=delegate{return "offline.json";};Click(window,"Export");
   Check(fake.exports==1&&fake.output=="offline.json"&&fake.reads==2,"导出不读取密钥");
   window.PickImport=delegate{return "offline.pairing";};Click(window,"Import");
   Check(fake.imports==1&&fake.input=="offline.pairing"&&!Status(window).Contains("private-path"),"已有绑定可导入，错误不暴露路径");
   string prompt="";window.Confirm=message=>{prompt=message;return false;};
   Click(window,"Unbind");Check(fake.clears==0&&prompt.Contains("云端")&&prompt.Contains("继续执行"),"解绑前告知云端及本机计划影响");
   Click(window,"Rotate");Check(fake.rotations==0&&prompt.Contains("失效"),"换钥默认可取消");
   window.Confirm=delegate{return true;};Click(window,"Rotate");
   Check(fake.rotations==1&&Status(window)=="换钥待恢复。","仅展示受信任的错误文案");
   Fits(window,"Retry");Fits(window,"CancelRecovery");
   Click(window,"Unbind");Click(window,"Rotate");Click(window,"CopyDevice");Click(window,"Import");
   Check(fake.clears==0&&fake.rotations==1&&fake.reads==2&&fake.imports==1,"换钥待恢复时隔离原有操作");
   window.Confirm=message=>{prompt=message;return false;};Click(window,"CancelRecovery");
   Check(fake.clears==0&&prompt.Contains("管理员")&&prompt.Contains("总开关")&&prompt.Contains("丢弃"),"取消恢复须明确警告并确认");
   window.Confirm=delegate{return true;};Click(window,"CancelRecovery");
   Check(fake.clears==1&&window.Find<Button>("Register").IsVisible,"明确取消恢复后回到未绑定状态");
  }finally{window.Close();}
 }
 internal static void Run(){
  checks=0;Registration();Binding();Success();
  var invalid=Open(new Fake{Url="https://"+AgentKey+".example.com",Id=Code,Bound=true});
  try{Check(invalid.Find<TextBox>("Url").Text==""&&invalid.Find<TextBox>("Id").Text=="","异常存量配置不能把密钥显示为地址或设备 ID");}
  finally{invalid.Close();}
  Console.WriteLine("设备与密钥窗口离线检查通过 "+checks+" 项。");
 }
}
}
