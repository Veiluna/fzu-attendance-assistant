using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;

namespace FzuAttendance {
class ApiResult {
 public bool Success;
 public string Message;
}
static class ApiBackend {
 internal static Func<ProcessStartInfo,Process> Launch=Process.Start;
 public static string Protect(string value){return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value),null,DataProtectionScope.CurrentUser));}
 internal static string Password(Account account){
  try{return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(account.ApiSecret),null,DataProtectionScope.CurrentUser));}
  catch{throw new LocalOperationException("密码无法在当前 Windows 用户下解密，请在账号设置中重新输入并保存密码。");}
 }
 static string SmsCode(){
  using(var form=new Form{Text="统一认证短信验证",Width=360,Height=190,StartPosition=FormStartPosition.CenterScreen,TopMost=true}){
   var label=new Label{Text="请输入统一身份认证发来的短信验证码",Left=18,Top=15,Width=310};
   var code=new TextBox{Left=18,Top=48,Width=300};
   var ok=new Button{Text="确认",Left=220,Top=90,DialogResult=DialogResult.OK};
   form.Controls.AddRange(new Control[]{label,code,ok});form.AcceptButton=ok;
   return form.ShowDialog()==DialogResult.OK?code.Text.Trim():"";
  }
 }
 internal static StreamWriter InputWriter(Process process){return new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};}
 public static async Task<ApiResult> Check(Account account,bool dry,bool interactive,Action<string> state){
  if(String.IsNullOrWhiteSpace(account.ApiAccount)||String.IsNullOrEmpty(account.ApiSecret))throw new LocalOperationException("请先填写该账号的认证账号和密码。");
  DateTime operationNow=Operation.Date??Store.Now();
  if(!dry&&!Rules.InWindow(operationNow))return new ApiResult{Message="当前不在签到时段，可检查连接验证登录。"};
  var position=account.FixedPosition.Split(',');
  var culture=CultureInfo.InvariantCulture;
  double lng=Double.Parse(position[0],culture),lat=Double.Parse(position[1],culture);
  object request;Process launched;
  try{
   request=new{account=account.ApiAccount,password=Password(account),lng=lng,lat=lat,dry=dry,interactive=interactive,dataDir=Store.PrepareSessionDir(account)};
   string script=Path.Combine(Store.Dir,"api","bridge.js"),node=Path.Combine(Store.Dir,"runtime","node.exe");
   var start=new ProcessStartInfo(File.Exists(node)?node:"node.exe","\""+script+"\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=Store.Dir};
   state("正在连接接口并检查该账号登录状态…");
   Operation.Throw();launched=Launch(start);if(launched==null)throw new InvalidOperationException();
  }catch(LocalOperationException){throw;}
  catch(OperationCanceledException){throw;}
  catch{throw new LocalOperationException("本地接口进程未能启动，本次未提交签到；请检查程序文件和权限，并在运行日志页查看记录。");}
  using(var process=launched)using(Operation.KillOnCancel(process))using(var input=InputWriter(process)){
   var errors=process.StandardError.ReadToEndAsync();
   var final=new ApiResult();
   try{
    await input.WriteLineAsync(Store.Json.Serialize(request));
    var deadline=Task.Delay(120000);
    while(true){
     var read=process.StandardOutput.ReadLineAsync();
     if(await Task.WhenAny(read,deadline)!=read)throw new TimeoutException();
     string line=await read;Operation.Throw();if(line==null)break;
     var response=Store.Json.Deserialize<Dictionary<string,object>>(line);
     if(response==null)throw new InvalidOperationException("接口响应格式无效。");
     if(response.ContainsKey("sms")){
      // 后台任务即使收到异常短信指令，也只返回空码，绝不弹窗。
      string code=interactive?SmsCode():"";
      await input.WriteLineAsync(Store.Json.Serialize(new{code=code}));
      deadline=Task.Delay(120000);
     }else{
      final=new ApiResult{Success=response.ContainsKey("success")&&Convert.ToBoolean(response["success"]),Message=response.ContainsKey("message")?Convert.ToString(response["message"]):""};
     }
    }
    await errors;
    return final;
   }finally{try{if(!process.HasExited)process.Kill();}catch{}}
  }
 }
}
}
