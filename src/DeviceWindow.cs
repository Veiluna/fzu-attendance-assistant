using System;
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace FzuAttendance {
internal interface IDeviceManager {
 string Url{get;}
 string Id{get;}
 bool Bound{get;}
 bool HasAgent{get;}
 bool Pending{get;}
 Task<string> Register(string url,string id,string code);
 Task<string> Bind(string url,string id,string key,string agent);
 Task<string> Import(string path);
 Task<string> Rotate();
 Task<string> Retry();
 string Unbind();
 string Key(bool agent);
 void Export(string path);
}

internal sealed class DeviceWindow : Window {
 readonly IDeviceManager manager;
 readonly UserControl root;
 readonly TextBox address,device;
 readonly PasswordBox code,key,agent;
 bool busy,closed,existing,supplement;
 internal Func<string,bool> Confirm;
 internal Func<string> PickImport,PickExport;
 internal Action<DataObject> CopyData=data=>Clipboard.SetDataObject(data,true);
 internal T Find<T>(string name) where T:class{return (T)root.FindName(name);}

 internal DeviceWindow(IDeviceManager manager){
  this.manager=manager;
  using(var source=typeof(DeviceWindow).Assembly.GetManifestResourceStream("FzuAttendance.DeviceWindow.xaml")){
   root=(UserControl)XamlReader.Load(source);
  }
  Content=root;Title="设备与密钥";ShowInTaskbar=false;
  WindowStartupLocation=WindowStartupLocation.CenterOwner;
  Width=670;Height=588;MinWidth=540;MinHeight=420;
  address=Find<TextBox>("Url");device=Find<TextBox>("Id");
  address.TextChanged+=ProtectInput;device.TextChanged+=ProtectInput;
  code=Find<PasswordBox>("Code");key=Find<PasswordBox>("DeviceKey");agent=Find<PasswordBox>("AgentKey");
  Confirm=message=>MessageBox.Show(this,message,Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
  PickImport=delegate{
   var dialog=new OpenFileDialog{Title="导入旧版加密配对文件",Filter="加密配对文件 (*.pairing)|*.pairing",CheckFileExists=true};
   return dialog.ShowDialog(this)==true?dialog.FileName:null;
  };
  PickExport=delegate{
   var dialog=new SaveFileDialog{Title="导出 Agent 工具配置",Filter="OpenAPI 配置 (*.json)|*.json",FileName="cloud-openapi.json",DefaultExt=".json",OverwritePrompt=true};
   return dialog.ShowDialog(this)==true?dialog.FileName:null;
  };
  Find<Button>("New").Click+=delegate{Edit(false,false);};
  Find<Button>("Existing").Click+=delegate{Edit(true,false);};
  Find<Button>("Supplement").Click+=delegate{Edit(true,true);};
  Find<Button>("Back").Click+=delegate{Edit(false,false);};
  Find<Button>("Done").Click+=delegate{if(!busy)Close();};
  Hook("Register",()=>Submit(true));
  Hook("Bind",()=>Submit(false));
  Hook("Import",delegate{
   string path=PickImport();
   return path==null?Cancelled():manager.Import(path);
  });
  Hook("CopyDevice",()=>CopyKey(false));
  Hook("CopyAgent",()=>CopyKey(true));
  Hook("Export",delegate{
   string path=PickExport();
   if(path==null)return Cancelled();
   manager.Export(path);
   return Task.FromResult("已导出 OpenAPI 配置，文件不含密钥。");
  });
  Hook("Rotate",delegate{
   if(!Confirm("确定重新生成设备密钥和 Agent 密钥？\n\n两枚旧密钥将失效。请及时更新 Agent 中保存的密钥。"))return Cancelled();
   return manager.Rotate();
  });
  Hook("Retry",manager.Retry);
  Hook("Unbind",()=>Unbind(false));
  Hook("CancelRecovery",()=>Unbind(true));
  Closing+=delegate(object sender,CancelEventArgs e){if(busy)e.Cancel=true;};
  Closed+=delegate{closed=true;ClearSecrets();address.Clear();device.Clear();};
  PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape&&!busy){e.Handled=true;Close();}};
  RefreshState();
  Feedback("请勿在聊天、日志或网址中填写授权码或密钥。",false);
 }
 void ShowPart(string name,bool show){
  Find<FrameworkElement>(name).Visibility=show?Visibility.Visible:Visibility.Collapsed;
 }
 void ClearSecrets(){code.Clear();key.Clear();agent.Clear();}
 void ProtectInput(object sender,TextChangedEventArgs e){
  var input=(TextBox)sender;
  if(input.IsReadOnly||closed)return;
  string value=input.Text;
  if(Regex.IsMatch(value,"[0-9a-fA-F]{64}")||(input==address&&value.IndexOfAny(new[]{'@','?','#'})>=0)){
   input.Clear();
   Feedback("已清空可能含有凭据的输入。请仅在下方的保密输入框内填写授权码或密钥。",true);
  }
 }
 void Feedback(string text,bool error){
  var status=Find<TextBlock>("Status");
  status.Text=text;
  status.Foreground=error?Brushes.Firebrick:new SolidColorBrush(Color.FromRgb(39,78,127));
 }
 void Edit(bool bind,bool addAgent){
  if(busy||closed||manager.Pending||(addAgent&&(!manager.Bound||manager.HasAgent)))return;
  if(existing==bind&&supplement==addAgent)return;
  existing=bind;supplement=addAgent;
  ClearSecrets();RefreshState();
  Feedback(addAgent?"如需更换设备，请先解除本机绑定。":"请勿在聊天、日志或网址中填写授权码或密钥。",false);
  if(addAgent)agent.Focus();
 }
 static bool ValidId(string text){return text!=null&&Regex.IsMatch(text,@"\A[a-z0-9-]{1,48}\z");}
 static string ValidAddress(string text){
  if(String.IsNullOrEmpty(text)||Regex.IsMatch(text,"[0-9a-fA-F]{64}"))return "";
  try{return CloudBinding.Endpoint(text);}catch(InvalidDataException){return "";}
 }
 void RefreshState(){
  bool pending=manager.Pending,bound=manager.Bound,hasAgent=manager.HasAgent;
  bool locked=bound||pending;
  if(!bound||pending||hasAgent)supplement=false;
  if(locked){
   address.Text=ValidAddress(manager.Url);
   device.Text=ValidId(manager.Id)?manager.Id:"";
  }else if(address.IsReadOnly){
   address.Clear();device.Clear();existing=false;
  }
  address.IsReadOnly=device.IsReadOnly=locked;
  Find<TextBlock>("Badge").Text=pending?"待恢复":bound?"已绑定":"未绑定";
  ShowPart("Modes",!locked);ShowPart("AddressHint",!locked);
  Find<Button>("New").Tag=existing?null:"active";
  Find<Button>("Existing").Tag=existing?"active":null;
  ShowPart("Import",!pending);
  ShowPart("Editor",!locked||supplement);
  ShowPart("Registration",!existing);ShowPart("Binding",existing);
  ShowPart("Back",supplement);
  Find<TextBlock>("KeyLabel").Text=supplement?"设备密钥（留空沿用本机密钥）":"设备密钥";
  Find<TextBlock>("AgentLabel").Text=supplement?"Agent 密钥":"Agent 密钥（可选）";
  Find<Button>("Bind").Content=supplement?"保存密钥":"绑定设备";
  ShowPart("Manage",bound&&!pending&&!supplement);
  ShowPart("Recovery",pending);
  ShowPart("CopyAgent",hasAgent);ShowPart("Supplement",!hasAgent);
  Find<Button>("Rotate").IsEnabled=hasAgent;
  Find<TextBlock>("AgentMask").Text=hasAgent?"•••• •••• ••••":"未保存";
  Find<TextBlock>("KeyHint").Text=hasAgent?"设备密钥仅供客户端使用。配置 Agent 时，请只复制 Agent 密钥。":"换钥前请补录 Agent 密钥，或导入同一设备的旧版配对文件。";
  // 多个面板同时切换后，WPF 有时会沿用旧内容的滚动条。
  var scroll=Find<ScrollViewer>("Scroll");
  scroll.UpdateLayout();
  if(scroll.ScrollableHeight==0&&scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible)scroll.InvalidateMeasure();
 }
 static Task<string> Cancelled(){return Task.FromResult<string>(null);}
 Task<string> Submit(bool register){
  string url=ValidAddress(address.Text.Trim()),id=device.Text.Trim();
  bool validId=ValidId(id);
  if(url=="")address.Clear();
  if(!validId)device.Clear();
  if(url=="")throw new DeviceError("请填写 HTTPS 服务根地址，不含用户信息、路径、参数或片段。");
  if(!validId)throw new DeviceError("设备 ID 需为 1 至 48 位小写字母、数字或连字符。");
  if(manager.Bound&&(register||!supplement||manager.Id!=id||manager.Url!=url))
   throw new DeviceError("仅可补录同一设备的密钥。更换设备前请先解除本机绑定。");
  if(register)return manager.Register(url,id,Credential(code,"一次性授权码",false));
  return manager.Bind(url,id,Credential(key,"设备密钥",supplement),Credential(agent,"Agent 密钥",!supplement));
 }
 static string Credential(PasswordBox box,string label,bool optional){
  string value=box.Password.Trim();
  if(optional&&value.Length==0)return "";
  if(!Regex.IsMatch(value,@"\A[a-f0-9]{64}\z"))throw new DeviceError(label+"应为 64 位小写十六进制字符。");
  return value;
 }
 Task<string> CopyKey(bool agentKey){
  if(!manager.Bound||(agentKey&&!manager.HasAgent))return Cancelled();
  var data=new DataObject();
  data.SetData("ExcludeClipboardContentFromMonitorProcessing",new MemoryStream(new byte[4]));
  data.SetText(manager.Key(agentKey));
  CopyData(data);
  return Task.FromResult((agentKey?"Agent 密钥":"设备密钥")+"已复制。粘贴完成后请清空剪贴板。");
 }
 Task<string> Unbind(bool recovering){
  string warning=recovering?
   "确定取消恢复并解除本机绑定？\n\n本机会丢弃恢复信息和密钥。如果服务器已经处理请求，可能需要联系管理员才能重新绑定。\n\n":
   "确定解除本机绑定？\n\n";
  warning+="此操作不撤销云端密钥，也不删除云端记录。本机将保留计划并继续执行。为避免误执行，请先暂停自动签到总开关。";
  return Confirm(warning)?Task.FromResult(manager.Unbind()):Cancelled();
 }
 void Hook(string name,Func<Task<string>> operation){
  var button=Find<Button>(name);
  button.Click+=async delegate{
   if(closed||busy||!button.IsVisible||!button.IsEnabled)return;
   if(manager.Pending!=(name=="Retry"||name=="CancelRecovery"))return;
   busy=true;root.IsEnabled=false;
   string message=Find<TextBlock>("Status").Text;
   bool error=false;
   try{
    Feedback("正在处理，请稍候…",false);
    var task=operation();
    ClearSecrets();
    string result=await task;
    if(result!=null){message=result;supplement=false;}
   }catch(DeviceError failure){error=true;message=failure.Message;}
   catch{error=true;message="操作未完成，请检查网络或本机权限后重试。";}
   finally{
    if(!closed){
     ClearSecrets();RefreshState();Feedback(message,error);
     root.IsEnabled=true;
    }
    busy=false;
   }
  };
 }
}
}
