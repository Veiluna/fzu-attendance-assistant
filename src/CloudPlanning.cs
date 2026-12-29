using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FzuAttendance {
internal static partial class Store {
 // An enabled bit may be the projection of a single authorized date. It cannot
 // become recurring merely because the device stops receiving projections.
 internal static Dictionary<string,string[]> DetachedDates(Config config,CloudBinding next){
  var original=config.Cloud;
  var held=new Dictionary<string,string[]>();
  if(original==null||(next!=null&&next.Url==original.Url&&next.Device==original.Device))return held;
  foreach(var a in config.Accounts){
   if(a.HeldDates!=null)continue;
   string[] dates;
   if(original.Scope!=null){
    if(original.Scope.TryGetValue(a.Id,out dates))held[a.Id]=dates??new string[0];
   }else if(original.Revision>0&&a.Enabled)held[a.Id]=new string[0];
  }
  return held;
 }
 internal static string DetachSummary(Config c){
  var held=DetachedDates(c,null);
  var lines=new List<string>();
  if(held.Count>0){
   lines.Add("有 "+held.Count+" 个账号仅限指定日期，或旧后台未提供范围。解绑后保留安排并暂停这些账号。");
   foreach(var a in c.Accounts.Where(a=>held.ContainsKey(a.Id)).Take(5)){
    var dates=held[a.Id];
    lines.Add("账号 "+(c.Accounts.IndexOf(a)+1)+" · "+(dates.Length>0?String.Join("、",dates.Take(3))+(dates.Length>3?" 等 "+dates.Length+" 天":""):"日期待核对"));
   }
   lines.Add("请重新配对，或在账号设置中逐个确认是否改为每天执行。");
  }
  lines.Add("其余账号沿用本机计划。云端密钥与记录仍然有效。");
  var cloud=c.Cloud;
  if(cloud!=null&&(cloud.ShareReports==true||cloud.ReportsPending||
    (cloud.Delivery!=null&&(cloud.Delivery.Pending||cloud.Delivery.ShareSuffix||cloud.Delivery.Enabled))||
    cloud.ShareLabels==true||cloud.LabelDigest=="pending")){
   lines.Add("本机无法在解绑后继续清理共享内容。如需删除，请取消共享并等待云端确认后再解绑。");
  }
  return String.Join("\n",lines);
 }
}
internal sealed partial class CloudSync {
 internal Func<CloudBinding,Task<CloudResponse>> FetchSnapshot=b=>CloudResponse.DeviceRequest(b.Url,b.Device,"snapshot",b.Token(),"{}");
 internal string DeliveryStamp {get;private set;}
 string lastError="";
 internal bool Working{get{return running||managing;}}
 internal string PauseReason{
  get{
   var c=config.Cloud;
   if(managing)return "正在管理设备，自动签到暂缓。";
   if(c==null)return "";
   if(c.Enrolling)return "请在设备与密钥中恢复未完成的操作。";
   if(c.Rebind)return "设备需要重新绑定，自动签到暂缓。";
   if(c.ConflictRevision!=0)return "云端计划冲突，自动签到暂缓。请到云端同步页核对差异。";
   if(confirmed||running&&lastError.Length==0)return "";
   if(lastError.Length>0)return lastError+" 自动签到暂缓。下次核对 "+next.ToString("HH:mm:ss",Inv);
   return "等待核对最新云端计划。";
  }
 }
 internal string AlertReason{
  get{
   var c=config.Cloud;
   return c!=null&&(failures>=2||c.ConflictRevision>0||c.Rebind||c.Enrolling)?PauseReason:"";
  }
 }
 static Dictionary<string,string[]> ReadScope(object raw,Config plan,string cutoff){
  var data=raw as Dictionary<string,object>;
  if(data==null)throw new InvalidDataException();
  var result=new Dictionary<string,string[]>();
  foreach(var pair in data){
   var account=plan.Accounts.SingleOrDefault(a=>a.Id==pair.Key);
   var dates=pair.Value as object[];
   if(account==null||dates==null)throw new InvalidDataException();
   var values=new List<string>();
   foreach(var item in dates){
    string date=item as string,time;
    if(date==null||String.CompareOrdinal(date,cutoff)<0||!account.Plans.TryGetValue(date,out time)||!Rules.ValidTime(time)||
       (values.Count>0&&String.CompareOrdinal(date,values[values.Count-1])<=0))throw new InvalidDataException();
    values.Add(date);
   }
   result.Add(account.Id,values.ToArray());
  }
  return result;
 }
 // A versioned conflict resolution is the only time the desktop republishes
 // date authorizations. Preserve the prior projection across midnight. An
 // explicit local switch edit replaces it with the chosen recurring mode.
 static Config LocalChoice(Config here,string today,out Dictionary<string,string[]> desired){
  desired=new Dictionary<string,string[]>();
  var view=new Config{AutomationEnabled=here.AutomationEnabled,Cloud=here.Cloud.Copy()};
  view.Cloud.Scope=desired;
  foreach(var original in here.Accounts){
   var a=new Account{Id=original.Id,Label=original.Label,Enabled=original.Enabled,Time=original.Time,
    Plans=original.Plans,HeldDates=original.HeldDates};
   view.Accounts.Add(a);
   string[] dates;
   if(here.Cloud.Scope==null||!here.Cloud.Scope.TryGetValue(a.Id,out dates))continue;
   // The last reply may have been a dirty acknowledgement awaiting its
   // clean date projection. Compare the stored bit, never infer edits by day.
   if(here.Cloud.ScopeEnabled!=null&&original.Enabled!=here.Cloud.ScopeEnabled.Contains(a.Id))continue;
   var left=dates.Where(d=>String.CompareOrdinal(d,today)>=0&&a.Plans.ContainsKey(d)&&Rules.ValidTime(a.Plans[d])).ToArray();
   a.Enabled=left.Contains(today);
   if(left.Length>0)desired[a.Id]=left;
  }
  return view;
 }
 static bool SameRanges(Dictionary<string,string[]> left,Dictionary<string,string[]> right){
  if(left==null||right==null)return left==right;
  return left.Count==right.Count&&left.All(p=>right.ContainsKey(p.Key)&&p.Value.SequenceEqual(right[p.Key]));
 }
 internal static bool ScopeUnconfirmed(Config config,Account a,string day,bool pending){
  string[] dates;
  return a!=null&&config.Cloud!=null&&config.Cloud.Scope!=null&&config.Cloud.Scope.TryGetValue(a.Id,out dates)&&
   (pending||dates==null||a.Enabled!=dates.Contains(day));
 }
 static string Power(bool enabled){return enabled?"开启":"暂停";}
 static string Mode(Account a,Dictionary<string,string[]> scope){
  string[] dates;
  if(a.HeldDates!=null)return "已暂停 · 待确认";
  if(scope==null)return Power(a.Enabled)+"（范围未知）";
  if(scope.TryGetValue(a.Id,out dates))return "指定日期 "+dates.Length+" 天（当前"+Power(a.Enabled)+"）";
  return a.Enabled?"每天":"暂停";
 }
 static string Override(Account a,string date){
  string time;
  if(!a.Plans.TryGetValue(date,out time))return "默认 "+a.Time;
  return time=="skip"?"跳过":time;
 }
 static void AppendDates(StringBuilder summary,Account account,Dictionary<string,string[]> scope,string today){
  string[] dates;
  if(scope==null||!scope.TryGetValue(account.Id,out dates))dates=new string[0];
  foreach(var date in account.Plans.Keys.Where(d=>String.CompareOrdinal(d,today)>=0).OrderBy(d=>d,StringComparer.Ordinal))
   summary.AppendLine("  "+date+"   "+Override(account,date)+(dates.Contains(date)?"（指定）":""));
 }
 // A roster change needs a versioned write even when the user chooses cloud
 // schedules. Keep the conflict on disk until that exact write is acknowledged.
 sealed class RosterMerge {
  internal CloudBinding Binding;
  internal string Day,Digest;
  internal Config Plan;
 }
 RosterMerge previewMerge;
 static Config MergeAccounts(Config here,Config there,Dictionary<string,string[]> remote,string today){
  Dictionary<string,string[]> scope;
  var merged=LocalChoice(here,today,out scope);
  merged.AutomationEnabled=there.AutomationEnabled;
  var cloud=there.Accounts.ToDictionary(a=>a.Id,StringComparer.Ordinal);
  for(int i=0;i<merged.Accounts.Count;i++){
   var local=merged.Accounts[i];
   Account match;
   if(!cloud.TryGetValue(local.Id,out match)){
    // Old services could return a one-day enabled bit without its bounds.
    if(here.Cloud.Scope==null&&here.Cloud.Revision>0)local.Enabled=false;
    continue;
   }
   merged.Accounts[i]=match;
   scope.Remove(match.Id);
   string[] dates;
   if(remote.TryGetValue(match.Id,out dates))scope.Add(match.Id,dates);
  }
  return merged;
 }
 static string ComparePlans(Config here,Config there,Dictionary<string,string[]> remote,string today,string mode,long revision,Config merge){
  var summary=new StringBuilder();
  bool keepLocal=mode=="local";
  bool restoreScope=keepLocal&&here.Cloud.Scope!=null;
  if(restoreScope){
   Dictionary<string,string[]> desired;
   here=LocalChoice(here,today,out desired);
  }
  if(merge!=null){
   summary.AppendLine("合并账号并同步到云端（第 "+revision+" 版）");
   summary.AppendLine("以本机的 "+here.Accounts.Count+" 个账号及顺序为准。总开关和共有账号使用云端计划，仅本机有的账号上传本机计划。");
   summary.AppendLine("按账号 ID 匹配。同名账号删除后重建，不继承旧计划。请核对下方新增和移除项。");
  }else summary.AppendLine(keepLocal?"用本机计划覆盖云端第 "+revision+" 版？":"将云端第 "+revision+" 版应用到本机？");
  summary.AppendLine("下方按 本机 → 云端 列出差异。"+(keepLocal?"保留左侧。":"共有账号保留右侧。"));
  if(restoreScope)summary.AppendLine("使用本机时将恢复下列指定日期范围。过期授权自动移除，无剩余日期的账号暂停。");
  else if(keepLocal)summary.AppendLine("旧后台未提供本机范围。相同开关保留云端有效日期，不同开关改为每天或暂停。");
  summary.AppendLine("总开关   "+Power(here.AutomationEnabled)+" → "+Power(there.AutomationEnabled));
  var known=new HashSet<string>(here.Accounts.Select(a=>a.Id));
  for(int i=0;i<there.Accounts.Count;i++){
   var old=there.Accounts[i];
   if(known.Contains(old.Id))continue;
   summary.AppendLine("将移除云端第 "+(i+1)+" 个账号的计划 · "+LocalActivity.Key(old)+" · "+Mode(old,remote)+" · "+old.Time);
   AppendDates(summary,old,remote,today);
  }
  for(int i=0;i<here.Accounts.Count;i++){
   var a=here.Accounts[i];var b=there.Accounts.FirstOrDefault(other=>other.Id==a.Id);
   string title="账号 "+(i+1)+" · "+LocalActivity.Key(a);
   if(b==null){
    var added=merge==null?a:merge.Accounts[i];
    var addedScope=merge==null?here.Cloud.Scope:merge.Cloud.Scope;
    summary.AppendLine(title+(a.Label.Length==0?"":" · "+a.Label.Replace("\r"," ").Replace("\n"," "))+"  将新增至云端计划 · "+
     Mode(added,addedScope)+" · "+added.Time);
    AppendDates(summary,added,addedScope,today);
    if(merge!=null&&here.Cloud.Scope==null&&here.Cloud.Revision>0&&a.Enabled)summary.AppendLine("  原日期范围未知，先暂停此账号。");
    continue;
   }
   string left=Mode(a,here.Cloud.Scope),right=Mode(b,remote);
   var lines=new List<string>();
   if(left!=right)lines.Add("方式   "+left+" → "+right);
   if(a.Time!=b.Time)lines.Add("默认时间   "+a.Time+" → "+b.Time);
   if(keepLocal&&!restoreScope&&remote.ContainsKey(a.Id)){
    if(a.Enabled!=b.Enabled)lines.Add("覆盖后将取消指定日期限制，改为"+(a.Enabled?"每天":"暂停")+"。");
    else lines.Add("开关未变，云端继续保留有效的指定日期。");
   }
   foreach(var date in a.Plans.Keys.Union(b.Plans.Keys).Where(d=>String.CompareOrdinal(d,today)>=0).OrderBy(d=>d,StringComparer.Ordinal)){
    string oldValue=Override(a,date),newValue=Override(b,date);
    bool oldDate=here.Cloud.Scope!=null&&here.Cloud.Scope.ContainsKey(a.Id)&&here.Cloud.Scope[a.Id].Contains(date);
    bool newDate=remote.ContainsKey(a.Id)&&remote[a.Id].Contains(date);
    if(oldValue!=newValue||oldDate!=newDate)lines.Add(date+"   "+oldValue+(oldDate?"（指定）":"")+" → "+newValue+(newDate?"（指定）":""));
   }
   if(lines.Count==0)continue;
   summary.AppendLine();summary.AppendLine(title+(a.Label.Length==0?"":" · "+a.Label.Replace("\r"," ").Replace("\n"," ")));
   foreach(var line in lines)summary.AppendLine("  "+line);
  }
  summary.AppendLine("\n这会替换对应的开关、默认时间和日期安排。本机账号和登录凭据保留。");
  return summary.ToString();
 }
 internal async Task<string> Preview(string choice){
  previewMerge=null;
  var binding=config.Cloud;
  if(binding==null||binding.ConflictRevision==0||running||managing||blocked()||(choice!="local"&&choice!="remote"))return null;
  var cutoff=Day(Store.Now());var before=Digest(config);
  running=true;
  try{
   var response=await FetchSnapshot(binding);
   if(config.Cloud!=binding||blocked()||before!=Digest(config)||cutoff!=Day(Store.Now()))return null;
   if(response.Code!=200)throw new InvalidDataException();
   var data=Fields(Store.Json.DeserializeObject(response.Body),"revision","plan","scope");
   long rev=Version(data["revision"]);
   if(rev!=binding.ConflictRevision){
    if(rev<binding.ConflictRevision)RequireRebind(binding);
    else Conflict(binding,rev,"预览期间云端计划已更新，请重新核对。");
    return null;
   }
   var rows=Fields(data["plan"],"enabled","accounts")["accounts"] as object[];
   if(rows==null)throw new InvalidDataException();
   var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var template=new Config();
   foreach(var row in rows){
    var id=Fields(row,"id","enabled","time","plans")["id"] as string;
    if(id==null||id==Guid.Empty.ToString("N")||!Regex.IsMatch(id,@"\A[a-fA-F0-9]{32}\z")||!ids.Add(id))throw new InvalidDataException();
    template.Accounts.Add(new Account{Id=id});
   }
   var plan=ParsePlan(template,data["plan"],cutoff);
   var scope=ReadScope(data["scope"],plan,cutoff);
   // A local overwrite without scope can preserve dates only for IDs that
   // still exist on the server. Never publish an unknown bit as daily.
   if(choice=="local"&&binding.Scope==null&&binding.Revision>0){
    var unknown=config.Accounts.Where(a=>a.Enabled&&!plan.Accounts.Any(b=>b.Id==a.Id))
     .Select(a=>(config.Accounts.IndexOf(a)+1).ToString(Inv)).ToArray();
    if(unknown.Length>0){
     status("云端缺少本机第 "+String.Join("、",unknown)+" 个账号，原日期范围未知。请先暂停这些账号再使用本机计划。",true);return null;
    }
   }
   Config merge=null;
   if(choice=="remote"&&!config.Accounts.Select(a=>a.Id).SequenceEqual(plan.Accounts.Select(a=>a.Id))){
    if(plan.Accounts.Count>0&&!config.Accounts.Any(a=>plan.Accounts.Any(b=>b.Id==a.Id))){
     status("两端没有相同的账号 ID。请核实设备绑定，确认要替换全部云端计划时请选择「使用本机计划」。",true);return null;
    }
    if(plan.Accounts.Any(a=>scope.ContainsKey(a.Id)&&(scope[a.Id].Length==0||scope[a.Id].Contains(cutoff)!=a.Enabled)))throw new InvalidDataException();
    merge=MergeAccounts(config,plan,scope,cutoff);
   }
   var prompt=ComparePlans(config,plan,scope,cutoff,choice,rev,merge);
   if(merge!=null)previewMerge=new RosterMerge{Binding=binding,Day=cutoff,Digest=before,Plan=merge};
   return prompt;
  }catch{
   if(binding==config.Cloud)status("未取得可核对的计划，已保留双方数据。请检查网络和后台版本。",true);
   return null;
  }finally{running=false;}
 }
}
}
