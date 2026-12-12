using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace FzuAttendance {
internal sealed class AgentReply {
 internal readonly int Status;
 internal readonly string Json;
 internal AgentReply(int status,object value){Status=status;Json=Store.Json.Serialize(value);}
 internal static AgentReply Error(int status,string code){return new AgentReply(status,new{error=code});}
}

// The dispatcher serializes API writes with the UI, the scheduler and account removal.
// The API has no reference to ApiBackend, credentials, or a manual check-in command.
internal sealed class AgentApi {
 readonly Config config;
 readonly Func<bool> blocked;
 readonly Action changed;
 internal AgentApi(Config config,Func<bool> blocked,Action changed){
  this.config=config;this.blocked=blocked;this.changed=changed;
 }
 static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
 static readonly Regex Route=new Regex(@"\A/v1/accounts/([a-fA-F0-9]{32})/(automation|plans/([0-9]{4}-[0-9]{2}-[0-9]{2}))\z");
 // Only one literal property is allowed. Reject duplicate keys and implicit bool conversions.
 static readonly Regex SwitchBody=new Regex(@"\A\s*\{\s*""enabled""\s*:\s*(true|false)\s*\}\s*\z");
 static readonly Regex PlanBody=new Regex(@"\A\s*\{\s*(?:""skip""\s*:\s*true|""time""\s*:\s*""([0-9]{2}:[0-9]{2})"")\s*\}\s*\z");
 object Describe(Account account,DateTime date){
  string day=date.ToString("yyyy-MM-dd",Invariant),plan;
  account.Plans.TryGetValue(day,out plan);
  string time=Rules.PlanTime(account,date);
  bool enabled=config.AutomationEnabled&&account.Enabled&&Rules.ValidTime(time);
  return new{accountId=account.Id,date=day,globalEnabled=config.AutomationEnabled,enabled=account.Enabled,
   defaultTime=Rules.ValidTime(account.Time)?account.Time:null,plan=plan,effectiveTime=enabled?time:null};
 }
 internal AgentReply Handle(string method,string path,string body){
  DateTime today=Store.Now().Date;
  if(method=="GET"&&path=="/v1/accounts")
   return new AgentReply(200,new{today=today.ToString("yyyy-MM-dd",Invariant),timeZone="Asia/Shanghai",
    globalEnabled=config.AutomationEnabled,accounts=config.Accounts.Select(a=>Describe(a,today)).ToArray()});
  bool global=path=="/v1/automation";
  var match=Route.Match(path);
  if(!global&&!match.Success)return AgentReply.Error(404,"not_found");
  var account=global?null:config.Accounts.FirstOrDefault(a=>a.Id==match.Groups[1].Value);
  if(!global&&account==null)return AgentReply.Error(404,"not_found");
  string day=match.Groups[3].Value;
  DateTime date=today;
  if(day!=""&&(!DateTime.TryParseExact(day,"yyyy-MM-dd",Invariant,DateTimeStyles.None,out date)||date<today))
   return AgentReply.Error(400,"invalid_date");
  if(method=="GET")return View(account,date);
  if(method!="PUT"&&!(method=="DELETE"&&day!=""))return AgentReply.Error(405,"method_not_allowed");
  if(blocked())return AgentReply.Error(409,"busy");
  bool enabled=global?config.AutomationEnabled:account.Enabled;
  bool write;
  Dictionary<string,string> plans=null;
  if(day==""){
   var value=SwitchBody.Match(body);
   if(!value.Success)return AgentReply.Error(400,"invalid_switch");
   bool wanted=value.Groups[1].Value=="true";
   write=enabled!=wanted;
   enabled=wanted;
  }else{
   string current,wanted=null;
   account.Plans.TryGetValue(day,out current);
   if(method=="PUT"){
    var value=PlanBody.Match(body);
    if(!value.Success)return AgentReply.Error(400,"invalid_plan");
    wanted=value.Groups[1].Success?value.Groups[1].Value:"skip";
    if(wanted!="skip"&&!Rules.ValidTime(wanted))return AgentReply.Error(400,"invalid_time");
   }else if(body.Length!=0)return AgentReply.Error(400,"unexpected_body");
   write=current!=wanted;
   string cutoff=today.ToString("yyyy-MM-dd",Invariant);
   plans=account.Plans.Where(p=>String.CompareOrdinal(p.Key,cutoff)>=0).ToDictionary(p=>p.Key,p=>p.Value);
   if(wanted==null)plans.Remove(day);else plans[day]=wanted;
  }
  try{
   if(!Store.SaveAutomation(config,account,enabled,plans,write))return AgentReply.Error(409,"settings_changed");
  }
  catch{return AgentReply.Error(503,"storage_unavailable");}
  if(!write)return View(account,date);
  if(global)config.AutomationEnabled=enabled;
  else if(plans==null)account.Enabled=enabled;
  else account.Plans=plans;
  try{changed();}catch{Store.Log("自动签到计划已保存，界面刷新失败。");}
  return View(account,date);
 }
 AgentReply View(Account account,DateTime date){
  if(account==null)return new AgentReply(200,new{enabled=config.AutomationEnabled});
  return new AgentReply(200,Describe(account,date));
 }
}
}
