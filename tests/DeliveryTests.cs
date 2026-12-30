using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FzuAttendance {
internal static class DeliveryTests {
 static void Require(bool ok,string name){if(!ok)throw new Exception("加密投递："+name);}
 static Dictionary<string,object> Seal(CloudBinding c,string device,string campus=null,string login="fixture-9012",[System.Runtime.CompilerServices.CallerFilePath] string source=""){
  var root=Path.GetDirectoryName(Path.GetDirectoryName(source));
  var info=new ProcessStartInfo(Path.Combine(root,@"runtime\node.exe"),"tests/DeliveryFixture.mjs"){
   WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
  };
  using(var process=Process.Start(info)){
   process.StandardInput.WriteLine(Store.Json.Serialize(new{device=device,campus=campus,login=login,key=new{n=c.Delivery.N,e="AQAB",kid=AccountDelivery.KeyId(c.Delivery.N)}}));
   process.StandardInput.Close();
   var json=process.StandardOutput.ReadToEnd();
   process.WaitForExit();
   Require(process.ExitCode==0,"加密夹具");
   return (Dictionary<string,object>)Store.Json.DeserializeObject(json);
  }
 }
 internal static async Task Run(string root){
  Store.SetTestRoot(root);
  var c=new Config();Store.Save(c);
  var sync=new CloudSync(c,()=>false,()=>{},(s,b)=>{});
  Require(sync.Configure(true,"https://example.org","pc",new string('a',64)),"绑定");
  var start=c.Cloud.Copy();start.Revision=1;Store.SaveCloud(c,start,null);
  int changed=0,requests=0;
  bool busy=false,lose=false;
  var delivery=new AccountDelivery(c,()=>busy,()=>changed++,s=>{});
  string sent="",remoteKey="";
  object item=null;
  Func<CloudBinding,string,Task<CloudResponse>> fake=(binding,body)=>{
   requests++;
   if(body=="{}")return Task.FromResult(new CloudResponse(200,Store.Json.Serialize(new{
    stamp=new string('a',32)+".1",kid=remoteKey,suffixes=new{},item=item,cleanup=false
   })));
   sent=body;
   if(lose)throw new IOException();
   return Task.FromResult(new CloudResponse(200,"{\"ok\":true}"));
  };
  delivery.Send=fake;
  await delivery.Tick(true);
  Require(requests==0,"旧设备未授权不投递");
  Require(await delivery.Configure(true,true),"分别启用账号接收与共享尾号");
  await delivery.Tick(true);
  Require(sent.Contains(c.Cloud.Delivery.N)&&!sent.Contains("Private")&&!sent.Contains("Protected"),"只上传公钥");
  remoteKey=AccountDelivery.KeyId(c.Cloud.Delivery.N);
  var envelope=Seal(c.Cloud,"pc","tongpan");
  var id=(string)envelope["id"];
  var content=(string)envelope["envelope"];
  var expiresAt=DateTime.UtcNow.AddHours(24).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
  item=new{id=id,envelope=content,expiresAt=expiresAt,format=2};
  lose=true;
  await delivery.Tick(true);
  Require(c.Accounts.Count==1&&changed==1&&sent.Contains("added"),"先落盘再确认");
  var a=c.Accounts.Single();
  Require(a.FixedPosition=="119.258305,26.108684"&&!sent.Contains("tongpan")&&!sent.Contains("119.258305"),"铜盘仅在密文中传送并写入本机");
  Require(a.ApiAccount=="fixture-9012"&&a.Time=="22:18"&&!a.Enabled&&a.Label=="云端示例"&&ApiBackend.Password(a)=="虚构口令🍂","电脑端正确解密，默认停用");
  Require(!File.ReadAllText(Store.FilePath("settings.json")).Contains("虚构口令")&&!sent.Contains("fixture-")&&!sent.Contains("云端示例"),"密码不明文落盘，登录名昵称不回传");
  c=Store.Read();
  delivery=new AccountDelivery(c,()=>busy,()=>changed++,s=>{}){Send=fake};
  lose=false;
  await delivery.Tick(true);
  Require(c.Accounts.Count==1&&changed==1&&sent.Contains("added")&&sent.Contains("9012"),"丢回执后重启幂等并同步尾号");
  var duplicate=Seal(c.Cloud,"pc");item=new{id=duplicate["id"],envelope=duplicate["envelope"],expiresAt=expiresAt};
  await delivery.Tick(true);
  Require(sent.Contains("duplicate")&&c.Accounts.Single().Id==a.Id&&Store.Read().Accounts.Single().FixedPosition=="119.258305,26.108684","相同登录不覆盖铜盘");
  var wrong=Seal(c.Cloud,"other");item=new{id=wrong["id"],envelope=wrong["envelope"],expiresAt=expiresAt};
  await delivery.Tick(true);
  Require(sent.Contains("rejected"),"拒绝跨设备投递");
  var bad=Seal(c.Cloud,"pc");
  var value=(string)bad["envelope"];int pos=value.LastIndexOf('.')+1;
  item=new{id=bad["id"],envelope=value.Substring(0,pos)+(value[pos]=='A'?"B":"A")+value.Substring(pos+1),expiresAt=expiresAt};
  await delivery.Tick(true);
  Require(sent.Contains("rejected")&&sent.Contains((string)bad["id"]),"拒绝篡改");
  busy=true;int before=requests;await delivery.Tick(true);Require(before==requests,"草稿或忙碌不写入");
  busy=false;
  var fresh=Seal(c.Cloud,"pc");
  item=new{id=fresh["id"],envelope=fresh["envelope"],expiresAt=expiresAt};
  var privateKey=c.Cloud.Delivery.ProtectedKey;
  c.Cloud.Delivery.ProtectedKey="invalid";Store.Save(c);
  sent="";await delivery.Tick(true);
  Require(sent==""&&c.Cloud.Delivery.Receipts.Count==4,"私钥暂不可读时不销毁密文");
  c.Cloud.Delivery.ProtectedKey=privateKey;Store.Save(c);
  delivery.Protect=delegate{throw new System.Security.Cryptography.CryptographicException();};
  sent="";await delivery.Tick(true);
  Require(sent=="","本机密码加密错误不发送拒收回执");
  delivery.Protect=delegate(string password){delivery.UtcNow=()=>DateTime.UtcNow.AddHours(25);return ApiBackend.Protect(password);};
  await delivery.Tick(true);
  Require(sent=="","提交前休眠到过期，丢弃旧响应");
  delivery.UtcNow=()=>DateTime.UtcNow;delivery.Protect=ApiBackend.Protect;
  Store.SaveCampusPositions(c,"119.201,26.05","119.259,26.109");
  Require(c.Accounts.Single().FixedPosition=="119.259,26.109","已接收的铜盘账号随本机预设变更");
  var another=Seal(c.Cloud,"pc","tongpan","fixture-more");
  item=new{id=another["id"],envelope=another["envelope"],expiresAt=expiresAt,format=2};
  await delivery.Tick(true);
  Require(Store.Read().Accounts.Last().FixedPosition=="119.259,26.109"&&!sent.Contains("119.259"),"后续铜盘投递按接收时的本机设置保存，不回传坐标");
  foreach(var campus in new[]{"unknown","",null,"qishan"}){
   var extra=Seal(c.Cloud,"pc",campus,"test-"+(campus??"legacy"));
   item=new{id=extra["id"],envelope=extra["envelope"],expiresAt=expiresAt,format=2};
   int count=c.Accounts.Count;
   sent="";
   await delivery.Tick(true);
   Require(sent.Contains((string)extra["id"]),"校区回执必须属于本次投递");
   if(campus=="qishan")Require(sent.Contains("added")&&c.Accounts.Count==count+1&&c.Accounts.Last().FixedPosition=="119.201,26.05"&&!c.Accounts.Last().Enabled,"新版旗山");
   else Require(sent.Contains("rejected")&&c.Accounts.Count==count,"缺失或未知校区不得按旗山添加");
  }
  var legacy=Seal(c.Cloud,"pc",null,"legacy-user");
  item=new{id=legacy["id"],envelope=legacy["envelope"],expiresAt=expiresAt};
  sent="";
  await delivery.Tick(true);
  Require(sent.Contains((string)legacy["id"])&&sent.Contains("added")&&Store.Read().Accounts.Last().FixedPosition=="119.201,26.05"&&c.Accounts.Last().ApiAccount=="legacy-user","旧版投递仍使用旗山校区");
  delivery.CanSync=()=>false;
  Require(await delivery.Configure(false,false),"允许关闭");
  before=requests;await delivery.Tick(true);
  Require(before==requests&&!Store.Read().Cloud.Delivery.Enabled&&Store.Read().Cloud.Delivery.Pending,"离线先关闭，保留待同步意图");
  delivery.CanSync=()=>true;item=null;
  await delivery.Tick(true);
  Require(sent.Contains("\"n\":\"\"")&&sent.Contains("\"suffixes\":{}")&&String.IsNullOrEmpty(Store.Read().Cloud.Delivery.ProtectedKey),"关闭清空公钥及尾号");
  Console.WriteLine("通过：浏览器加密与 Windows 解密互通、回执丢失恢复、篡改与跨设备拒绝、重复账号保护。");
 }
}
}
