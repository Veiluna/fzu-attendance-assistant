using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Security.Cryptography;

namespace FzuAttendance {
static class AgentTests {
 static void Assert(bool ok,string name){if(!ok)throw new Exception("计划 API："+name);}
 static void Loopback(AgentApi api,string token,string hash,string day){
  var probe=new TcpListener(IPAddress.Loopback,0);
  probe.Start();
  int port=((IPEndPoint)probe.LocalEndpoint).Port;
  probe.Stop();
  string prefix="http://127.0.0.1:"+port+"/";
  using(new AgentServer(prefix,hash,(method,path,body)=>Task.FromResult(api.Handle(method,path,body)))){
   Func<string,string,string,int> send=(method,key,body)=>{
    var request=(HttpWebRequest)WebRequest.Create(prefix.TrimEnd('/')+day);
    request.Proxy=null;request.Method=method;request.Timeout=5000;
    if(key!=null)request.Headers["Authorization"]="Bearer "+key;
    if(body!=null){
     byte[] bytes=Encoding.UTF8.GetBytes(body);
     request.ContentLength=bytes.Length;request.ContentType="application/json";
     using(var stream=request.GetRequestStream())stream.Write(bytes,0,bytes.Length);
    }
    HttpWebResponse response;
    try{response=(HttpWebResponse)request.GetResponse();}
    catch(WebException error){if(error.Response==null)throw;response=(HttpWebResponse)error.Response;}
    using(response){
     string text=new StreamReader(response.GetResponseStream()).ReadToEnd();
     Assert(!text.Contains(token)&&!text.Contains("private"),"HTTP 响应脱敏");
     if(method=="GET"&&response.StatusCode==HttpStatusCode.OK)Assert(text.Contains("skip"),"HTTP 写入后可读");
     return (int)response.StatusCode;
    }
   };
   Assert(send("GET",null,null)==401&&send("PUT",new string('f',64),"{}")==401,"HTTP 缺少或错误令牌");
   Assert(send("PUT",token,new string('x',257))==413&&send("PUT",token,"{}")==400,"HTTP 长度与结构");
   Assert(send("PUT",token,"{\"skip\":true}")==200&&send("GET",token,null)==200&&send("DELETE",token,null)==200,"HTTP 计划往返");
   Console.WriteLine("通过：回环 HTTP 鉴权、请求限制、计划写入、读取和删除。");
  }
 }
 public static void Run(string root){
  Store.SetTestRoot(root);
  DateTime now=new DateTime(2026,12,31,21,6,0);
  Store.Clock=()=>now;
  try{
   var a=new Account{ApiAccount="private-user",Label="private-label",ApiSecret="private-key",FixedPosition="private-position",Enabled=true};
   var b=new Account{ApiAccount="second-user",Enabled=false};
   var config=new Config();config.Accounts.Add(a);config.Accounts.Add(b);
   Store.Save(config);
   bool busy=false;int writes=0,calls=0;
   var api=new AgentApi(config,()=>busy,()=>writes++);
   string path="/v1/accounts/"+a.Id,day=path+"/plans/2026-12-31",future=path+"/plans/2027-01-01";
   string on="{\"enabled\":true}",off="{\"enabled\":false}",skip="{\"skip\":true}",late="{\"time\":\"22:30\"}";
   Func<string,string,string,int> status=(verb,url,body)=>api.Handle(verb,url,body).Status;
   var view=api.Handle("GET","/v1/accounts","");
   Assert(view.Status==200&&view.Json.Contains(a.Id)&&!view.Json.Contains("private")&&!view.Json.Contains("second-user"),"只展示匿名调度字段");
   Assert(status("PUT",day,skip)==200&&status("PUT",day,skip)==200&&writes==1,"跳过幂等");
   Assert(status("PUT",future,late)==200&&Store.Read().Accounts[0].Plans.Count==2,"重启保留");
   Assert(!Rules.Due(a,now)&&!b.Enabled,"只改指定账号");
   Assert(status("PUT",path+"/plans/2026-12-30",skip)==400&&status("PUT",path+"/plans/2027-02-29",skip)==400,"过去和非法日期");
   foreach(var bad in new[]{"{}","null","{\"time\":\"20:59\"}","{\"time\":\"24:00\"}","{\"skip\":false}","{\"time\":\"21:00\",\"skip\":true}","{\"skip\":true,\"skip\":false}","{\"ApiSecret\":\"x\"}"})
    Assert(status("PUT",day,bad)==400,"无效输入 "+bad);
   Assert(status("PUT",path+"/automation","{\"enabled\":\"false\"}")==400&&status("PUT","/v1/accounts/"+Guid.NewGuid().ToString("N")+"/automation",off)==404,"拒绝类型转换及未知账号");
   busy=true;Assert(status("DELETE",day,"")==409&&!Rules.Due(a,now),"忙时不能覆盖");busy=false;
   var engine=new Engine(config,null);
   engine.ApiCheck=(account,dry,interactive,log)=>{calls++;return Task.FromResult(new ApiResult{Success=true});};
   engine.Tick().Wait();engine.ScheduleSaved(a).Wait();Assert(calls==0,"自动与保存入口都遵守跳过");
   Assert(status("DELETE",day,"")==200&&Rules.Due(a,now),"删除恢复默认");
   Assert(status("PUT","/v1/automation",off)==200,"总暂停");
   engine.Tick().Wait();engine.ScheduleSaved(a).Wait();Assert(calls==0&&a.Enabled,"保留单账号开关");
   Assert(status("PUT",path+"/automation",off)==200&&status("PUT","/v1/automation",on)==200,"恢复总开关");
   engine.Tick().Wait();Assert(calls==0&&!a.Enabled,"保留账号暂停");
   Assert(status("PUT",path+"/automation",on)==200,"单账号恢复");
   engine.Tick().Wait();Assert(calls==1,"恢复后到点");
   status("PUT",day,skip);status("DELETE",day,"");engine.Tick().Wait();Assert(calls==1,"改计划不清成功记录");
   now=now.AddDays(1);engine.Tick().Wait();Assert(calls==1,"跨年时间未到");
   Assert(api.Handle("GET",future,"").Json.Contains("22:30"),"可读取生效时间");
   now=now.Date.AddHours(22.5);engine.Tick().Wait();Assert(calls==2,"跨年按指定时间");
   now=now.AddDays(1).Date.AddHours(21).AddMinutes(5);engine.Tick().Wait();Assert(calls==3,"次日自动恢复");
   using(File.Open(Store.FilePath("settings.json"),FileMode.Open,FileAccess.Read,FileShare.None)){
    Assert(status("PUT",path+"/automation",off)==503&&a.Enabled,"存储失败不改变内存");
   }
   Assert(status("PUT","/v1/automation",off)==200,"先暂停，验证恢复冲突");
   var other=Store.Read();other.Accounts[0].Plans.Add("2027-01-06","skip");Store.Save(other);
   Assert(status("PUT",path+"/plans/2027-01-07",late)==409&&Store.Read().Accounts[0].Plans.ContainsKey("2027-01-06"),"磁盘冲突保留另一日期修改");
   Assert(status("DELETE",path+"/plans/2027-01-06","")==409&&status("PUT",path+"/automation",on)==409,"幂等请求同样校验磁盘");
   Assert(status("PUT","/v1/automation",on)==409&&!config.AutomationEnabled,"过期计划不能直接恢复总开关");
   a.Plans=Store.Read().Accounts[0].Plans;
   Assert(status("PUT","/v1/automation",on)==200,"重新同步后恢复");
   var brokenUi=new AgentApi(config,()=>false,()=>{throw new Exception();});
   Assert(brokenUi.Handle("PUT",path+"/automation",off).Status==200&&!Store.Read().Accounts[0].Enabled,"已提交不因刷新故障报错");
   var dashboard=new Dashboard(config);
   try{
    var live=new AgentApi(config,()=>dashboard.HasEdits,dashboard.PlanChanged);
    Assert(live.Handle("PUT",path+"/automation",on).Status==200&&dashboard.Find<System.Windows.Controls.CheckBox>("AutoEnabled").IsChecked==true&&!dashboard.HasEdits,"界面同步不制造未保存修改");
    dashboard.Find<System.Windows.Controls.TextBox>("AccountLabel").Text="editing";
    Assert(live.Handle("PUT",path+"/automation",off).Status==409&&a.Enabled,"拒绝覆盖表单草稿");
    dashboard.Ask=(text,buttons)=>System.Windows.MessageBoxResult.No;
   }finally{dashboard.Close();}
   string token=new string('a',64),hash;
   using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(token))).Replace("-","").ToLowerInvariant();
   if(Environment.GetEnvironmentVariable("FZU_TEST_LOOPBACK")=="1")Loopback(api,token,hash,path+"/plans/2027-01-03");
   Assert(AgentServer.Authorized("Bearer "+token,hash)&&!AgentServer.Authorized(null,hash)&&!AgentServer.Authorized("Bearer "+token+"b",hash),"认证");
   foreach(string url in new[]{"http://0.0.0.0:8080/","http://example.com:8080/","https://+:443/","https://user:pass@host/","https://demo/path/"})
    Assert(!AgentServer.ValidPrefix(url),"禁止不安全监听 "+url);
   Assert(AgentServer.ValidPrefix("http://127.0.0.1:12345/")&&AgentServer.ValidPrefix("https://example.org:8443/"),"支持回环和远程 TLS");
  }finally{Store.Clock=null;}
 }
}
}
