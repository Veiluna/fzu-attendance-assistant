using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace FzuAttendance {
internal sealed class DeviceError:Exception{
 internal DeviceError(string message):base(message){}
}

// All mutations are serialized on the UI dispatcher while the sync loop is paused.
// The journal contains the exact pending pair, encrypted before the first network call.
internal sealed class DeviceManager:IDeviceManager {
 readonly Config config;
 internal Func<string,string,string,string,string,Task<CloudResponse>> Send=CloudResponse.DeviceRequest;
 internal DeviceManager(Config config){this.config=config;}
 CloudBinding Current {get{return config.Cloud;}}
 public bool Pending {get{return Current!=null&&Current.Enrolling;}}
 public bool Bound {get{return Current!=null&&!String.IsNullOrEmpty(Current.ProtectedToken);}}
 public bool HasAgent {get{return Bound&&!String.IsNullOrEmpty(Current.ProtectedAgent);}}
 public string Url {get{return Current==null?"":Current.Url;}}
 public string Id {get{return Current==null?"school-pc":Current.Device;}}
 static void Check(bool valid,string message){if(!valid)throw new DeviceError(message);}
 static string Hex(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
 static string Generate(){
  byte[] bytes=new byte[32];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
  return Hex(bytes);
 }
 internal static string Hash(string value){
  using(var sha=SHA256.Create())return Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(value)));
 }
 static string Address(string url,string id,string key){
  try{CloudBinding.Validate(id,key);return CloudBinding.Endpoint(url);}
  catch{throw new DeviceError("请检查 HTTPS 服务根地址、设备 ID 和 64 位小写十六进制凭据。");}
 }
 static void Validate(CloudBinding cloud,string device,string agent){
  Address(cloud.Url,cloud.Device,device);
  if(!String.IsNullOrEmpty(agent)){
   Address(cloud.Url,cloud.Device,agent);
   Check(device!=agent,"两种角色不能使用同一枚密钥。");
  }
 }
 public string Key(bool agent){
  Check(Bound&&!Pending&&(!agent||HasAgent),"尚未保存该密钥。");
  try{
   string value=agent?Current.Open("agent",Current.ProtectedAgent):Current.Token();
   CloudBinding.Validate(Id,value);return value;
  }catch{throw new DeviceError("当前 Windows 用户无法读取密钥，请重新绑定。");}
 }
 async Task<bool> Call(CloudBinding target,string action,string token,object data){
  try{
   var response=await Send(target.Url,target.Device,action,token,Store.Json.Serialize(data));
   if(response.Code==404||response.Code==405)throw new DeviceError("服务尚未支持设备管理，请核对地址或升级 Worker。");
   var result=Store.Json.DeserializeObject(response.Body) as Dictionary<string,object>;
   if(result!=null&&result.Count==1&&result.ContainsKey("error")&&
      ((response.Code==401&&"unauthorized".Equals(result["error"]))||
       (response.Code==400&&"invalid_request".Equals(result["error"]))))return false;
   if(response.Code==200&&result!=null&&result.Count==1&&result.ContainsKey("ok")&&true.Equals(result["ok"]))return true;
  }catch(DeviceError){throw;}catch{}
  throw new DeviceError("未收到有效的服务确认。请检查网络，若有待恢复操作，请重试恢复。");
 }
 Task<bool> Verify(CloudBinding target,string device,string agent){
  object body=String.IsNullOrEmpty(agent)?(object)new{}:new{agentHash=Hash(agent)};
  return Call(target,"verify",device,body);
 }
 void Save(CloudBinding expected,CloudBinding next){
  Check(Current==expected,"设备设置已变化，请重新打开设备管理。");
  try{Store.SaveCloud(config,next,null);}
  catch{throw new DeviceError("本机配置写入失败，请检查文件权限和配置后重试。");}
 }
 public async Task<string> Bind(string url,string id,string key,string agent){
  Check(!Pending,"请先恢复未完成的操作。");
  var old=Current;
  if(Bound&&String.IsNullOrEmpty(key))key=Key(false);
  string address=Address(url,id,key);
  Check(!Bound||(Url==address&&Id==id),"切换设备前请先解除当前绑定。");
  var target=Bound?old.Copy():new CloudBinding{Url=address,Device=id};
  Validate(target,key,agent);
  Check(!target.Rebind,"云端记录已重置，请先解绑再重新绑定。");
  if(Bound&&String.IsNullOrEmpty(agent)&&HasAgent&&Key(false)==key)agent=Key(true);
  Check(await Verify(target,key,agent),"凭据与该设备不匹配，原绑定未变更。");
  target.SetToken(key);
  if(!String.IsNullOrEmpty(agent))target.ProtectedAgent=target.Seal("agent",agent);
  Save(old,target);
  return "已验证并绑定。关闭此窗口后同步计划。";
 }
 public Task<string> Import(string path){
  try{
   var info=new FileInfo(path);
   Check(info.Length>0&&info.Length<16384,"配对文件大小无效。");
   var plain=ProtectedData.Unprotect(File.ReadAllBytes(path),Encoding.ASCII.GetBytes("FzuAttendance/Pairing/v1"),DataProtectionScope.CurrentUser);
   var data=Store.Json.Deserialize<Dictionary<string,string>>(Encoding.UTF8.GetString(plain));
   Check(data.Count==4&&!String.IsNullOrEmpty(data["device"])&&!String.IsNullOrEmpty(data["agent"]),"配对文件不完整。");
   return Bind(data["url"],data["id"],data["device"],data["agent"]);
  }catch{throw new DeviceError("无法读取配对文件，请使用生成它的 Windows 账户。");}
 }
 public Task<string> Register(string url,string id,string code){
  Check(Current==null,"请先处理当前绑定。");
  var target=new CloudBinding{Url=Address(url,id,code),Device=id};
  return Start(target,code);
 }
 public async Task<string> Rotate(){
  Check(Bound&&HasAgent&&!Pending,"重新生成前需保存设备密钥和 Agent 密钥。");
  Check(!Current.Rebind,"请先核实服务并重新绑定。");
  var previous=Current;
  Check(await Verify(previous,Key(false),Key(true)),"原凭据未通过验证，请核对设备和 Agent 密钥。");
  Check(Current==previous,"设备设置已变化，请重新打开设备管理。");
  return await Start(previous.Copy(),"");
 }
 Task<string> Start(CloudBinding target,string code){
  string pending=Store.Json.Serialize(new{device=Generate(),agent=Generate(),code=code});
  target.ProtectedEnrollment=target.Seal("operation",pending);
  Save(Current,target);
  return Finish(target,false);
 }
 public Task<string> Retry(){
  Check(Pending,"当前没有待恢复的操作。");
  return Finish(Current,true);
 }
 async Task<string> Finish(CloudBinding staged,bool retry){
  var operation=Store.Json.Deserialize<Dictionary<string,string>>(staged.Open("operation",staged.ProtectedEnrollment));
  string device=operation["device"],agent=operation["agent"],code=operation["code"];
  Validate(staged,device,agent);
  bool rotate=code.Length==0;
  bool ok=retry&&await Verify(staged,device,agent);
  if(!ok){
   string deviceHash=Hash(device),agentHash=Hash(agent);
   if(rotate){
    string previousAgent=staged.Open("agent",staged.ProtectedAgent);
    ok=await Call(staged,"rotate",staged.Token(),new{agentToken=previousAgent,deviceHash=deviceHash,agentHash=agentHash});
   }else{
    ok=await Call(staged,"register",code,new{deviceHash=deviceHash,agentHash=agentHash});
   }
   if(!ok&&retry)ok=await Verify(staged,device,agent);
  }
  var next=staged.Copy();next.ProtectedEnrollment="";
  if(!ok){
   Check(!retry,"服务尚未确认恢复结果，已保留本机凭据。请稍后重试或联系服务管理员。");
   Save(staged,rotate?next:null);
   throw new DeviceError(rotate?"原凭据未通过验证，请核对设备和 Agent 密钥。":"注册被拒绝。请核对设备 ID、授权码和有效期。");
  }
  next.SetToken(device);next.ProtectedAgent=next.Seal("agent",agent);
  Save(staged,next);
  return rotate?"新密钥已保存，旧密钥已失效，请更新 Agent 的密钥。":"已注册并绑定。请复制 Agent 密钥，关闭窗口后同步。";
 }
 internal string DetachMessage(){return Store.DetachSummary(config);}
 public string Unbind(){
  Check(Current!=null,"当前没有绑定。");
  Save(Current,null);
  return "本机已解绑，计划已保留。限日期或范围不明的自动账号已暂停。云端设备及密钥仍有效。";
 }
 public void Export(string path){
  Check(Bound&&!Pending,"请先完成绑定。");
  string address=CloudBinding.Endpoint(Url);
  CloudBinding.Validate(Id,new string('0',64));
  string spec;
  using(var stream=typeof(DeviceManager).Assembly.GetManifestResourceStream("FzuAttendance.CloudOpenApi.json"))
  using(var reader=new StreamReader(stream,Encoding.UTF8))spec=reader.ReadToEnd();
  Check(spec.Contains("https://sync.example.com")&&spec.Contains("\"school-pc\""),"内置模板无效。");
  spec=spec.Replace("https://sync.example.com",address).Replace("\"school-pc\"","\""+Id+"\"");
  File.WriteAllText(path,spec,new UTF8Encoding(false));
 }
}
}
