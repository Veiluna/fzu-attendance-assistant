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
 public string Status="pending",Message="服务器结果尚未确认。";
 public bool LocalFailure;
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
 public static async Task<ApiResult> Check(Account account,bool dry,bool interactive,bool verifyOnly,Action<string> state){
  if(String.IsNullOrWhiteSpace(account.ApiAccount)||String.IsNullOrEmpty(account.ApiSecret))return new ApiResult{Status="failed",LocalFailure=true,Message="请先填写该账号的认证账号和密码。"};
  DateTime operationNow=Operation.Date??Store.Now();
  if(!dry&&!Rules.InWindow(operationNow))return new ApiResult{Status="failed",LocalFailure=true,Message="当前不在签到时段，可检查连接验证登录。"};
  var parts=(account.FixedPosition??"").Split(',');double lng,lat;
  if(parts.Length!=2||!Double.TryParse(parts[0],NumberStyles.Float,CultureInfo.InvariantCulture,out lng)||!Double.TryParse(parts[1],NumberStyles.Float,CultureInfo.InvariantCulture,out lat)||Double.IsNaN(lng)||Double.IsInfinity(lng)||Double.IsNaN(lat)||Double.IsInfinity(lat)||lng< -180||lng>180||lat< -90||lat>90)
   return new ApiResult{Status="failed",LocalFailure=true,Message="请先保存有效的经纬度位置。"};
  string requestDate=operationNow.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
  string password;object request;Process launched;
  try{
   password=Password(account);
   request=new{account=account.ApiAccount,accountId=account.Id,date=requestDate,password=password,lng=lng,lat=lat,dry=dry,interactive=interactive,verifyOnly=verifyOnly,dataDir=Store.SessionDir(account),legacyDataDir=Path.Combine(Store.DataDir,"api-data")};
   string script=Path.Combine(Store.Dir,"api","bridge.js"),node=Path.Combine(Store.Dir,"runtime","node.exe");
   var start=new ProcessStartInfo(File.Exists(node)?node:"node.exe","\""+script+"\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=Store.Dir};
   state("正在连接接口并检查该账号登录状态…");
   Operation.Throw();launched=Launch(start);if(launched==null)throw new InvalidOperationException();
  }catch(LocalOperationException){throw;}
  catch(OperationCanceledException){throw new LocalOperationException("请求启动前已取消，本次未提交签到。");}
  catch{throw new LocalOperationException("本地接口进程未能启动，本次未提交签到；请检查程序文件和权限，并在运行日志页查看记录。");}
  using(var process=launched)using(Operation.KillOnCancel(process))using(var input=InputWriter(process)){
   var errors=process.StandardError.ReadToEndAsync();
   await input.WriteLineAsync(Store.Json.Serialize(request));password=null;
   ApiResult final=null;
   var deadline=Task.Delay(120000);
   try{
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
      if(interactive)deadline=Task.Delay(120000);
     }else{
      if(final!=null||Text(response,"accountId")!=account.Id||Text(response,"account")!=account.ApiAccount||Text(response,"date")!=requestDate)throw new InvalidOperationException("接口响应与当前账号或日期不匹配。");
      string status=Text(response,"status");
      final=new ApiResult{Status=dry?"unknown":status=="success"?"success":status=="failed"?"failed":"pending",Message=dry?(status=="probe"?"接口连接成功，本次未提交签到。":"检查连接未完成，请检查登录状态或手动完成短信验证。"):status=="success"?"服务器已确认今日签到成功。":status=="failed"?"本次未完成签到，请检查账号、登录、服务器时段及位置。":"结果尚未确认，后续仅查询状态，不重复提交。"};
     }
    }
    var exited=Task.Run(()=>process.WaitForExit());
    if(await Task.WhenAny(exited,deadline)!=exited)throw new TimeoutException();
    await exited;await errors;
    if(process.ExitCode!=0||final==null)throw new InvalidOperationException("接口进程未返回完整结果。");
    state(final.Message);return final;
   }finally{try{if(!process.HasExited)process.Kill();}catch{}}
  }
 }
 static string Text(Dictionary<string,object> data,string key){object value;return data.TryGetValue(key,out value)?Convert.ToString(value,CultureInfo.InvariantCulture):"";}
}
}
