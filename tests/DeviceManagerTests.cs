using System;
using System.IO;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace FzuAttendance {
static class DeviceManagerTests {
 static void Require(bool value,string message){if(!value)throw new Exception("设备管理："+message);}
 static async Task Reject(Func<Task<string>> action){
  try{await action();throw new Exception("应拒绝该操作");}catch(DeviceError){}
 }
 internal static async Task Run(string root){
  Store.SetTestRoot(root);
  var config=new Config();config.Accounts.Add(new Account{ApiAccount="PRIVATE",Enabled=false});Store.Save(config);
  var manager=new DeviceManager(config);
  const string url="https://example.org",id="device-001";
  string code=new string('a',64),dev=new string('d',64),agent=new string('e',64);
  var ok=new CloudResponse(200,"{\"ok\":true}");
  var denied=new CloudResponse(401,"{\"error\":\"unauthorized\"}");
  int calls=0;
  manager.Send=(endpoint,device,op,key,body)=>{
   calls++;
   Require(endpoint==url&&device==id&&!body.Contains("PRIVATE"),"地址及白名单");
   Require(op=="register"&&key==code&&!body.Contains(code)&&body.Contains("deviceHash")&&body.Contains("agentHash"),"注册凭据");
   return Task.FromResult(ok);
  };
  await Reject(()=>manager.Register("http://host",id,code));
  await Reject(()=>manager.Register(url,"../test",code));
  Require(calls==0,"无效参数不得联网");
  await manager.Register(url,id,code);
  Require(manager.Bound&&manager.HasAgent&&!manager.Pending&&calls==1,"首次注册");
  var first=manager.Key(false);var second=manager.Key(true);
  Require(first!=second&&first.Length==64&&second.Length==64,"角色密钥独立");
  var sync=new CloudSync(config,()=>false,()=>{},(s,c)=>{});
  Require(sync.Configure(true,url,id,first)&&manager.Key(true)==second,"重复保存原设备密钥应保留 Agent");
  Require(!sync.Configure(true,url,id,dev)&&!sync.Configure(false,"","","")&&!sync.Configure(true,"https://other.example.org",id,dev),"旧入口不能替换双钥");
  Require(manager.Key(true)==second&&manager.Key(false)==first,"双钥保留");
  Require(sync.BeginManagement()&&!sync.BeginManagement()&&!sync.Ready,"管理期间阻止重复打开和调度");
  Require(!sync.Configure(false,"","",""),"管理期间禁止外层覆盖绑定");
  sync.EndManagement();
  var reread=Store.Read();var recovered=new DeviceManager(reread);
  Require(recovered.Key(false)==first&&recovered.Key(true)==second,"重启恢复");
  var file=Store.FilePath("export.json");
  manager.Export(file);var exported=File.ReadAllText(file);
  Require(exported.Contains(url)&&exported.Contains(id)&&!exported.Contains(first)&&!exported.Contains(second)&&!exported.Contains("PRIVATE"),"导出无凭据");
  foreach(var path in Directory.GetFiles(root,"settings.json*")){
   var text=File.ReadAllText(path);
   Require(!text.Contains(code)&&!text.Contains(first)&&!text.Contains(second),"持久化脱敏");
  }
  await Reject(()=>manager.Register(url,id,code));
  await Reject(()=>manager.Bind("https://other.example.org",id,"",agent));
  Require(calls==1,"阻止重定向原密钥");
  string hashBody=null;
  manager.Send=(address,device,op,key,body)=>{
   if(op=="verify")return Task.FromResult(ok);
   if(op=="rotate"){Require(key==first&&body.Contains(second),"双钥鉴权");hashBody=body;}
   throw new IOException("超时");
  };
  await Reject(()=>manager.Rotate());Require(manager.Pending,"丢失响应保留待恢复记录");
  Require(!sync.Ready&&!sync.Configure(false,"","",""),"丢失响应后禁止覆盖恢复信息");
  config=Store.Read();manager=new DeviceManager(config);
  foreach(var gateway in new[]{new CloudResponse(401,"<html>Login</html>"),new CloudResponse(400,""),denied}){
   manager.Send=(address,device,op,key,body)=>Task.FromResult(gateway);
   await Reject(()=>manager.Retry());
   Require(manager.Pending&&Store.Read().Cloud.Enrolling,"网关或恢复拒绝不能销毁新凭据");
  }
  manager.Send=(address,device,op,key,body)=>{
   Require(op=="verify"&&key!=first&&hashBody.Contains(DeviceManager.Hash(key)),"重试先确认同一批密钥");
   return Task.FromResult(ok);
  };
  await manager.Retry();
  Require(!manager.Pending&&manager.Key(true)!=second&&manager.Key(false)!=first,"恢复已成功的换钥");
  manager.Unbind();Require(Store.Read().Cloud==null,"解绑");
  manager.Send=(address,device,op,key,body)=>Task.FromResult(denied);
  await Reject(()=>manager.Bind(url,id,dev,""));Require(!manager.Bound,"无效凭据不绑定");
  await Reject(()=>manager.Register(url,id,code));Require(!manager.Bound&&!manager.Pending,"拒绝注册不占用本机");
  manager.Send=(address,device,op,key,body)=>Task.FromResult(op=="verify"&&key==dev?ok:denied);
  await manager.Bind(url,id,dev,"");Require(!manager.HasAgent&&manager.Key(false)==dev,"仅绑定设备");
  await Reject(()=>manager.Rotate());
  await manager.Bind(url,id,"",agent);Require(manager.HasAgent&&manager.Key(true)==agent,"补录 Agent");
  string pairing=Store.FilePath("device.pairing");
  File.WriteAllBytes(pairing,ProtectedData.Protect(Encoding.UTF8.GetBytes(Store.Json.Serialize(new{url=url,id=id,device=dev,agent=agent})),Encoding.ASCII.GetBytes("FzuAttendance/Pairing/v1"),DataProtectionScope.CurrentUser));
  manager.Unbind();await manager.Import(pairing);Require(manager.Key(true)==agent,"加密文件导入");
  manager.Unbind();File.WriteAllText(pairing,"not a package");
  await Reject(()=>manager.Import(pairing));
  Console.WriteLine("通过：设备注册、绑定、丢失响应恢复、密钥隔离、配对文件和导出。");
 }
}
}
