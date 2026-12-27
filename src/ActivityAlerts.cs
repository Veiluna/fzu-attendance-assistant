using System;
using System.Collections.Generic;
using System.Linq;
namespace FzuAttendance {
internal sealed class ActivityAlerts {
 internal static bool LoadEnabled(){
  try{
   var path=Store.FilePath("preferences.json");
   if(!System.IO.File.Exists(path))return true;
   var data=Store.Json.Deserialize<Dictionary<string,object>>(System.IO.File.ReadAllText(path));
   object enabled;
   return data!=null&&data.TryGetValue("notifications",out enabled)&&Object.Equals(enabled,true);
  }catch{return false;}
 }
 internal static void SaveEnabled(bool enabled){
  var path=Store.FilePath("preferences.json");
  var data=System.IO.File.Exists(path)?Store.Json.Deserialize<Dictionary<string,object>>(System.IO.File.ReadAllText(path)):new Dictionary<string,object>();
  data["notifications"]=enabled;
  Store.WriteViewData("preferences.json",Store.Json.Serialize(data));
 }
 readonly HashSet<string> sent=new HashSet<string>();
 DateTime lastDate;
 internal List<string> Notices(Config config,DateTime now,string pause){
  var notes=new List<string>();
  if(now.Date!=lastDate){sent.Clear();lastDate=now.Date;}
  int auth=0,fail=0,midnight=0,confirmed=0,pending=0,scheduled=0;
  string day=now.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
  bool changes=CloudSync.PendingPlan(config);
  foreach(var account in config.Accounts){
   var info=LocalActivity.Today(account);
   if(info!=null){
    if(info.Login.StartsWith("需登录",StringComparison.Ordinal)&&sent.Add("login:"+info.Key))auth++;
    if(info.CrossDay&&sent.Add("cross:"+info.Key))midnight++;
    if(info.Failures>=2&&sent.Add("retry:"+info.Key))fail++;
   }
   if(!config.AutomationEnabled||!account.Enabled||BackupEntry.NeedsReview(config,account)||
      CloudSync.ScopeUnconfirmed(config,account,day,changes)||Rules.PlanTime(account,now)==null)continue;
   scheduled++;
   bool complete=info!=null&&info.Confirmed;
   if((info==null||String.IsNullOrEmpty(info.Code))&&now.Hour==23&&now.Minute>=45){
    try{
     string recorded;
     complete=Store.History(account).TryGetValue(now.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),out recorded)&&recorded=="success";
    }catch{}
   }
   if(complete)confirmed++;
   else pending++;
  }
  if(midnight>0)notes.Add(midnight+" 个账号有跨日返回，今晚自动执行可能受影响，请核对两天记录。");
  if(auth>0)notes.Add(auth+" 个账号需要重新登录，请检查连接。");
  if(fail>0)notes.Add(fail+" 个账号连续未能确认成功，请查看日志。");
  if(!String.IsNullOrEmpty(pause)&&sent.Add("sync"))notes.Add("同步异常，自动签到暂缓，请检查云端同步。");
  if(scheduled>0&&now.Hour==23){
   if(now.Minute>=59&&sent.Add("daily"))notes.Add("今日汇总 · 计划 "+scheduled+"，已确认 "+confirmed+"，待核对 "+pending+"。");
   else if(now.Minute>=45&&now.Minute<59&&pending>0&&sent.Add("closing"))notes.Add("签到时段即将结束，"+pending+" 个计划尚无明确成功记录。");
  }
  return notes;
 }
}
}
