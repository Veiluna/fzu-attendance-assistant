using System;
using System.IO;
using System.Threading.Tasks;

namespace FzuAttendance {
static class CloudTests {
 static void Check(bool ok,string name){if(!ok)throw new Exception("云同步："+name);}
 internal static async Task Run(string root){
  Store.SetTestRoot(root);
  DateTime now=new DateTime(2026,12,12,20,59,59);
  Store.Clock=()=>now;
  try{
   var config=new Config();
   var a=new Account{ApiAccount="secret-login",ApiSecret="private-secret",FixedPosition="private-position",Label="private-label",Time="21:00",Enabled=true};
   config.Accounts.Add(a);Store.Save(config);
   bool busy=false,conflict=false;string message="";
   var sync=new CloudSync(config,()=>busy,()=>{},(s,c)=>{message=s;conflict=c;});
   string token=new string('a',64);
   Check(sync.Ready,"未启用不改变原调度");
   Check(!sync.Configure(true,"http://host","school",token)&&!sync.Configure(true,"https://host/?key=x","school",token),"禁用不安全服务器");
   Check(sync.Configure(true,"https://sync.example.org","school-pc",token)&&!sync.Ready,"启用后等待同步");
   Check(!sync.Configure(true,"https://other.example.org","school-pc",""),"不能把旧令牌发送到新主机");
   Check(!File.ReadAllText(Store.FilePath("settings.json")).Contains(token),"设备密钥不明文落盘");
   int calls=0;
   sync.Send=(cloud,body)=>{
    calls++;
    Check(!body.Contains("secret")&&!body.Contains("private")&&!body.Contains(token),"传输字段白名单");
    var plan=((System.Collections.Generic.Dictionary<string,object>)Store.Json.DeserializeObject(body))["plan"];
    return Task.FromResult(new CloudResponse(200,Store.Json.Serialize(new{revision=1,plan=plan})));
   };
   await sync.Poll("normal");
   Check(sync.Ready&&calls==2&&Store.Read().Cloud.Revision==1,"首次同步随即确认，版本持久化");
   now=now.AddSeconds(1);Check(!sync.Ready,"到签到时间先刷新");
   var engine=new Engine(config,null){AutoAllowed=()=>sync.Ready};
   int checks=0;
   engine.ApiCheck=(x,dry,interactive,log)=>{checks++;return Task.FromResult(new ApiResult{Success=true});};
   await engine.Tick();await engine.ScheduleSaved(a);Check(checks==0,"自动入口受同步保护");
   string skip=Store.Json.Serialize(new{revision=2,plan=new{enabled=true,accounts=new[]{new{id=a.Id,enabled=true,time="21:00",plans=new System.Collections.Generic.Dictionary<string,string>{{"2026-12-12","skip"}}}}}});
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(200,skip));
   await sync.Poll("normal");await engine.Tick();
   Check(checks==0&&sync.Ready&&Store.Read().Accounts[0].Plans["2026-12-12"]=="skip","远端计划落盘后才可调度");
   sync.Send=(cloud,body)=>{now=now.AddMinutes(1);return Task.FromResult(new CloudResponse(200,skip));};
   await sync.Poll("normal");Check(!sync.Ready,"跨分钟的旧响应不能执行");
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(200,skip));
   await sync.Tick();Check(sync.Ready,"丢弃过期响应后重查");
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(401,""));
   await sync.Poll("normal");Check(!sync.Ready&&!message.Contains(token),"鉴权失败暂停");
   busy=true;await sync.Poll("normal");busy=false;
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(409,"{\"error\":\"conflict\",\"revision\":3}"));
   await sync.Poll("normal");Check(conflict&&!sync.Ready,"版本冲突等待选择");
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(200,skip.Replace("\"revision\":2","\"revision\":3")));
   sync=new CloudSync(config,()=>false,()=>{},(s,c)=>conflict=c);
   sync.Send=(cloud,body)=>{throw new Exception("不应覆盖未解决冲突");};
   await sync.Poll("normal");Check(conflict&&Store.Read().Cloud.ConflictRevision==3&&!sync.Ready,"重启仍需解决冲突");
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(200,skip.Replace("\"revision\":2","\"revision\":3")));
   await sync.Poll("remote");Check(sync.Ready&&config.Cloud.Revision==3,"主动选择云端");
   var delayed=new TaskCompletionSource<CloudResponse>();
   sync.Send=(cloud,body)=>delayed.Task;
   var pending=sync.Poll("normal");a.Enabled=false;Store.Save(config);
   delayed.SetResult(new CloudResponse(200,skip));await pending;
   Check(!sync.Ready&&!a.Enabled&&config.Cloud.Revision==3,"请求中本地修改不可被覆盖");
   sync.Send=(cloud,body)=>{throw new IOException();};
   await sync.Poll("normal");Check(Store.Read().Cloud.PendingRevision==3,"写请求未获回执，保留标记");
   a.Enabled=true;Store.Save(config);
   var restarted=Store.Read();bool dirtyRetry=false;
   var again=new CloudSync(restarted,()=>false,()=>{},(s,c)=>conflict=c);
   again.Send=(cloud,body)=>{
    dirtyRetry=body.Contains("\"dirty\":true");
    return Task.FromResult(new CloudResponse(409,"{\"error\":\"conflict\",\"revision\":4}"));
   };
   await again.Poll("normal");Check(dirtyRetry&&conflict&&!again.Ready,"重启撤销未决修改时不接受服务端旧意图");
   again.Send=(cloud,body)=>{throw new IOException();};
   await again.Poll("local");
   restarted=Store.Read();Check(restarted.Cloud.PendingRevision==4,"显式选择本机后的待写版本持久化");
   bool fenced=false;
   again=new CloudSync(restarted,()=>false,()=>{},(s,c)=>{message=s;conflict=c;});
   again.Send=(cloud,body)=>{
    fenced=body.Contains("\"revision\":4")&&body.Contains("\"dirty\":true");
    return Task.FromResult(new CloudResponse(409,"{\"error\":\"conflict\",\"revision\":1}"));
   };
   await again.Poll("normal");Check(fenced&&!conflict&&!again.Ready&&Store.Read().Cloud.Rebind,"重试使用待写版本，禁止版本回退");
   again=new CloudSync(Store.Read(),()=>false,()=>{},(s,c)=>message=s);
   again.Send=(cloud,body)=>{fenced=false;return Task.FromResult(new CloudResponse(200,skip));};
   await again.Poll("normal");Check(fenced&&!again.Ready&&message.Contains("重新绑定"),"重启后仍需重新绑定");
   a.Enabled=false;Store.Save(config);
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(409,"{\"error\":\"rebind_required\"}"));
   await sync.Poll("normal");Check(!conflict&&message.Contains("重新绑定")&&Store.Read().Cloud.Rebind,"空行重建提示重新绑定");
   Check(sync.Configure(false,"","","")&&sync.Ready&&Store.Read().Cloud==null,"解绑保留本机计划");
   Check(!File.ReadAllText(Store.FilePath("settings.json.bak")).Contains("ProtectedToken"),"解绑更新备份");
   Check(!a.Enabled&&a.Plans.Count==1,"解绑不清计划");
   Check(sync.Configure(true,"https://sync.example.org","school-pc",token),"可再次绑定");
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(200,skip));
   await sync.Poll("normal");
   sync.Send=(cloud,body)=>Task.FromResult(new CloudResponse(200,skip.Replace(a.Id,Guid.NewGuid().ToString("N"))));
   await sync.Poll("normal");Check(!sync.Ready&&Store.Read().Cloud.Rebind&&config.Cloud.Revision==2&&a.Enabled,"同版本账号变化必须重新绑定");
   Console.WriteLine("通过：云同步脱敏、自动执行保护、版本确认、冲突、解绑和竞态测试。");
  }finally{Store.Clock=null;}
 }
}
}
