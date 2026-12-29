using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FzuAttendance {
// Presentation only. The scheduler never reads this file or uses a diagnostic to decide whether to submit.
internal sealed class ActivityInfo {
 public string Key="",At="",Code="",Text="",Login="",NextRetry="",Started="",Finished="";
 public bool NeedsAttention,CrossDay;
 internal DateTime RetryAt;
 internal static string Remaining(DateTime until,DateTime now){
  int seconds=Math.Max(0,(int)Math.Ceiling((until-now).TotalSeconds));
  return (seconds/60).ToString("00",CultureInfo.InvariantCulture)+":"+(seconds%60).ToString("00",CultureInfo.InvariantCulture);
 }
 public int Failures;
 public bool Normal {get{return !CrossDay&&RunLog.IsNormalAttendance(Code);}}
 public bool Confirmed {get{return !CrossDay&&(Code=="SUBMITTED"||Code=="ALREADY_TODAY");}}
}
internal static class LocalActivity {
 sealed class DayEntry {
  public string At="",Code="",LoginAt="",LoginCode="",Started="",Finished="";
  // The primary row remembers the last recovery receipt it consumed.
  public string Receipt="";
  public DayEntry Copy(){return (DayEntry)MemberwiseClone();}
  public int Failures;
  public bool CrossDay;
 }
 static readonly Dictionary<string,string> captions=new Dictionary<string,string>{
  {"SUBMITTED","本次提交成功"},{"ALREADY_TODAY","今日已签到"},{"ALREADY","已有记录 · 日期待核对"},
  {"RESULT_OK","接口返回成功 · 无详细诊断"},
  {"SUBMIT_PENDING","已提交 · 处理中"},{"PROCESSING","服务器处理中"},
  {"SUBMIT_UNCONFIRMED","已提交 · 待确认"},{"AMBIGUOUS","结果待核对"},{"TIMEOUT","响应超时 · 待确认"},
  {"NOT_OPEN","签到尚未开放"},{"ENDED","签到已结束"},{"NO_PLAN","未取得计划"},{"CHECK_FAILED","签到条件未满足"},
  {"PREPARE_ERROR","本机准备失败"},{"FAILED","签到失败"},{"AUTH_REQUIRED","需要重新登录"},{"UNKNOWN","结果未确认"},{"RUNNING","正在签到"}
 };
 static readonly object gate=new object();
 static readonly CultureInfo inv=CultureInfo.InvariantCulture;
 static readonly Dictionary<string,DateTime> cooldown=new Dictionary<string,DateTime>();
 static readonly Dictionary<string,string> keys=new Dictionary<string,string>();
 static readonly HashSet<string> running=new HashSet<string>();
 sealed class Results : Dictionary<string,Dictionary<string,DayEntry>> {}
 static Results days,pending=new Results();
 static readonly Results unwritten=new Results();
 static bool recoveryLoaded,recoveryDirty;
 const string RecoveryFile="activity-pending.json";
 static string folder;
 static DateTime lastTrim;
 internal static int Generation {get;private set;}
 internal static string Key(Account account){
  if(account==null||String.IsNullOrEmpty(account.Id))return "";
  lock(gate){
   string key;
   if(keys.TryGetValue(account.Id,out key))return key;
   if(keys.Count>=2048)keys.Clear();
   return keys[account.Id]=Key(account.Id);
  }
 }
 static string Key(string id){
  using(var algorithm=SHA256.Create()){
   var hash=algorithm.ComputeHash(Encoding.UTF8.GetBytes("FzuLocalActivity/1/"+(id??"").ToLowerInvariant()));
   return BitConverter.ToString(hash,0,6).Replace("-","").ToLowerInvariant();
  }
 }
 internal static void Reload(){
  lock(gate){days=null;pending=new Results();unwritten.Clear();recoveryLoaded=recoveryDirty=false;folder=null;cooldown.Clear();running.Clear();Generation++;}
 }
 static string Day(DateTime now){return now.ToString("yyyy-MM-dd",inv);}
 static string Time(DateTime now){return now.ToString("HH:mm:ss",inv);}
 static string Timestamp(DateTime now){return now.ToString("yyyy-MM-dd HH:mm:ss",inv);}
 static bool TimeValid(string value){
  DateTime t;return DateTime.TryParseExact(value,"HH:mm:ss",inv,DateTimeStyles.None,out t);
 }
 static bool Valid(DayEntry row,DateTime date){
  if(row==null||row.Code==null||row.LoginCode==null||row.Failures<0)return false;
  if(row.Receipt==null||row.Receipt!=""&&row.Receipt!="separate"&&!Regex.IsMatch(row.Receipt,@"\A[a-f0-9]{32}\z"))return false;
  if(row.LoginCode!=""&&((row.LoginCode!="OK"&&row.LoginCode!="AUTH")||!TimeValid(row.LoginAt)))return false;
  if(row.Code==""||row.Code=="UNKNOWN"&&row.At=="")return !row.CrossDay&&row.At==""&&row.Started==""&&row.Finished=="";
  DateTime start,end;
  return captions.ContainsKey(row.Code)&&row.Code!="RUNNING"&&TimeValid(row.At)&&
   DateTime.TryParseExact(row.Started,"yyyy-MM-dd HH:mm:ss",inv,DateTimeStyles.None,out start)&&
   DateTime.TryParseExact(row.Finished,"yyyy-MM-dd HH:mm:ss",inv,DateTimeStyles.None,out end)&&
   row.CrossDay==(start.Date!=end.Date)&&(start<=end||row.Code=="UNKNOWN")&&Time(end)==row.At&&
   (date.Date==start.Date||date.Date==end.Date);
 }
 static Results ReadResults(string name){
  string file=Store.FilePath(name);
  if(!File.Exists(file))return new Results();
  if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0||new FileInfo(file).Length>8388608)
   throw new InvalidDataException("本机结果文件位置或大小异常。");
  var parsed=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=8388608}
   .Deserialize<Dictionary<string,Dictionary<string,DayEntry>>>(File.ReadAllText(file));
  if(parsed==null)throw new InvalidDataException("本机结果文件格式异常。");
  var result=new Results();
  foreach(var pair in parsed)result.Add(pair.Key,pair.Value);
  return result;
 }
 static bool Trim(Results data,DateTime now){
  bool changed=false;
  foreach(var key in data.Keys.ToList()){
   DateTime date;
   if(!DateTime.TryParseExact(key,"yyyy-MM-dd",inv,DateTimeStyles.None,out date)||date<now.Date.AddDays(-29)||data[key]==null){
    data.Remove(key);changed=true;continue;
   }
   var entries=data[key];
   foreach(var k in entries.Keys.ToList()){
    if(!Regex.IsMatch(k,@"\A[a-f0-9]{12}\z")){entries.Remove(k);changed=true;}
    else if(!Valid(entries[k],date)){
     // A newer result code or damaged time is not proof that nothing happened.
     string receipt=entries[k]==null?"":entries[k].Receipt;
     if(!Regex.IsMatch(receipt??"", @"\A[a-f0-9]{32}\z"))receipt="separate";
     entries[k]=new DayEntry{Code="UNKNOWN",Receipt=receipt};changed=true;
    }
   }
  }
  return changed;
 }
 static void Load(){
  var now=Store.Now();
  if(folder!=Store.ViewContext){Reload();folder=Store.ViewContext;}
  if(days==null){
   lastTrim=DateTime.MinValue;
   try{
    if(!recoveryLoaded){
     pending=ReadResults(RecoveryFile);recoveryDirty=pending.Count!=0;recoveryLoaded=true;
    }
    days=ReadResults("activity.json");
   }catch(Exception error){
    days=null;
    throw new IOException("暂时无法读取本机结果，已保留原文件。",error);
   }
  }
  if(lastTrim==now.Date)return;
  lastTrim=now.Date;
  bool changed=Trim(days,now);
  if(pending.Count!=0){
   Trim(pending,now);
   foreach(var day in pending){
    Dictionary<string,DayEntry> rows;
    if(!days.TryGetValue(day.Key,out rows))rows=days[day.Key]=new Dictionary<string,DayEntry>();
    foreach(var pair in day.Value){
     var row=pair.Value.Copy();DayEntry old;
     if(row.Code==""||row.Receipt==""||row.Receipt=="separate")row=new DayEntry{Code="UNKNOWN"};
     if(rows.TryGetValue(pair.Key,out old)){
      // Clearing the journal can fail after a successful main write.
      if(row.Receipt!=""&&old.Receipt==row.Receipt)continue;
      // The two files were independently writable. A wall clock cannot
      // safely order these responses, so neither can certify a success.
      if(old.Receipt=="separate")row=new DayEntry{Code="UNKNOWN",Receipt=row.Receipt};
      if(row.LoginCode==""){row.LoginAt=old.LoginAt;row.LoginCode=old.LoginCode;}
     }
     rows[pair.Key]=row;
    }
   }
   changed=true;
  }
  // Data which never reached either file has no receipt of its own.
  // Apply it last, preserving whichever disk token was actually consumed.
  if(unwritten.Count!=0){
   ApplyUnwritten(days,false);unwritten.Clear();changed=true;
  }
  if(changed)Save();
 }
 static void WriteResults(string name,Results data){
  Store.WriteViewData(name,new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=8388608}.Serialize(data));
 }
 static bool Save(bool required=false){
  Generation++;
  try{WriteResults("activity.json",days);}
  catch{if(required)throw;return false;}
  if(recoveryDirty){
   // Everything in this process is durable in the main file now. Never
   // include an earlier failed attempt in a different account's journal.
   pending.Clear();
   try{
    Store.WriteViewData(RecoveryFile,"{}");
    recoveryDirty=false;
   }catch{if(required)throw;}
  }
  return true;
 }
 static DayEntry Entry(string key,DateTime when,bool add,Results target=null){
  Dictionary<string,DayEntry> rows;DayEntry row;
  string d=Day(when);
  if(target==null)target=days;
  if(!target.TryGetValue(d,out rows)){
   if(!add)return null;
   rows=target[d]=new Dictionary<string,DayEntry>();
  }
  if(!rows.TryGetValue(key,out row)&&add)row=rows[key]=new DayEntry();
  return row;
 }
 static void ApplyUnwritten(Results target,bool separate){
  foreach(var day in unwritten){
   Dictionary<string,DayEntry> rows;
   if(!target.TryGetValue(day.Key,out rows))rows=target[day.Key]=new Dictionary<string,DayEntry>();
   foreach(var item in day.Value){
    var row=item.Value.Copy();DayEntry old;
    if(rows.TryGetValue(item.Key,out old)){
     row.Receipt=old.Receipt;row.LoginAt=old.LoginAt;row.LoginCode=old.LoginCode;
    }
    if(separate)row.Receipt="separate";
    rows[item.Key]=row;
   }
  }
 }
 // Pending mirrors the durable journal exclusively. A failed write stays
 // in a separate memory overlay until the main file or the journal accepts it.
 static void Defer(string key,string code,DateTime start,DateTime now){
  Generation++;
  if(days==null){
   FinishEntry(Entry(key,now,true,unwritten),code,start,now);
   if(start.Date!=now.Date)FinishEntry(Entry(key,start,true,unwritten),code,start,now);
   Trim(unwritten,now);
  }
  if(!recoveryLoaded){
   var main=ReadResults("activity.json");Trim(main,now);
   ApplyUnwritten(main,true);
   WriteResults("activity.json",main);unwritten.Clear();
   return;
  }
  var proposed=new Results();
  Trim(pending,now);
  foreach(var day in pending)proposed.Add(day.Key,new Dictionary<string,DayEntry>(day.Value));
  if(days==null){
   ApplyUnwritten(proposed,false);
   foreach(var day in unwritten)foreach(var id in day.Value.Keys)
    proposed[day.Key][id].Receipt=Guid.NewGuid().ToString("N");
  }else{
   foreach(var d in start.Date==now.Date?new[]{now}:new[]{now,start}){
    var row=Entry(key,d,true,proposed).Copy();
    FinishEntry(row,code,start,now);row.Receipt=Guid.NewGuid().ToString("N");
    proposed[Day(d)][key]=row;
   }
  }
  WriteResults(RecoveryFile,proposed);
  pending=proposed;recoveryDirty=true;unwritten.Clear();
  if(days!=null){
   Entry(key,now,true).Receipt=Entry(key,now,false,pending).Receipt;
   if(start.Date!=now.Date)Entry(key,start,true).Receipt=Entry(key,start,false,pending).Receipt;
  }
 }
 internal static void Remove(string id){
  lock(gate){
   Load();
   // An old sidecar must be retired before its primary receipt can be removed.
   if(recoveryDirty)Save(true);
   var key=Key(id);keys.Remove(id);cooldown.Remove(key);running.Remove(key);
   foreach(var rows in days.Values)rows.Remove(key);
   Save(true);
  }
 }
 static string Classify(string code){
  switch(code){
   case "NO_SESSION":case "SESSION_ERROR":case "AUTH_REQUIRED":case "AUTH_ERROR":case "DECRYPT_ERROR":return "AUTH_REQUIRED";
   case "OUTSIDE":case "NO_FENCE":return "CHECK_FAILED";
   case "LAUNCH_ERROR":return "PREPARE_ERROR";
   case "SUBMIT_FAILED":case "RUN_ERROR":case "PIPE_ERROR":case "RESULT_UNKNOWN":case "EMPTY":return "UNKNOWN";
   default:return captions.ContainsKey(code)?code:"UNKNOWN";
  }
 }
 static bool SuccessPath(string code){
  return code=="SUBMITTED"||code=="ALREADY_TODAY"||code=="ALREADY"||code=="PROCESSING"||
   code=="SUBMIT_PENDING"||code=="SUBMIT_UNCONFIRMED"||code=="AMBIGUOUS"||code=="RESULT_OK";
 }
 static void FinishEntry(DayEntry row,string code,DateTime start,DateTime end){
  row.At=Time(end);row.Started=Timestamp(start);row.Finished=Timestamp(end);
  // Keep both timestamps when the wall clock moves backwards. Such a row
  // may only be read back as unknown, even after the clock recovers.
  if(start>end)code="UNKNOWN";
  row.CrossDay=start.Date!=end.Date;row.Code=Classify(code);
  row.Failures=code=="SUBMITTED"||code=="ALREADY_TODAY"?0:Math.Min(row.Failures,9999)+1;
 }
 internal static string Observe(string key,string action,DateTime start,string code){
  if(String.IsNullOrEmpty(key))return "";
  string note=" · 标识 "+key;
  try{lock(gate){
   bool submit=action=="自动签到"||action=="手动签到";
   bool receipt=submit&&code!="START"&&code!="HISTORY_ERROR"&&code!="CANCELLED"&&code!="LOCAL_WINDOW";
   DateTime now=Store.Now();
   try{Load();}catch(IOException){
    if(receipt){running.Remove(key);Defer(key,code,start,now);}
    return note;
   }
   if(code=="START"){
    if(submit){running.Add(key);Generation++;}
    return note;
   }
   if(code=="HISTORY_ERROR")return note;
   running.Remove(key);
   bool check=action=="检查连接";
   if(check||submit){
    if(check||!SuccessPath(code)){
     cooldown[key]=now.AddMinutes(5);
     note+=" · 冷却至 "+Time(cooldown[key]);
    }else cooldown.Remove(key);
   }
   var entry=Entry(key,now,true);
   if(code=="SMS_OK"||code=="PROBE_OK"||code=="PROBE_TODAY"||code=="PROBE_PENDING"||code=="PROBE_EXISTING"||code=="SUBMITTED"||code=="ALREADY_TODAY"){
    entry.LoginAt=Time(now);entry.LoginCode="OK";
   }else if(Classify(code)=="AUTH_REQUIRED"){
    entry.LoginAt=Time(now);entry.LoginCode="AUTH";
   }
   if(receipt){
    FinishEntry(entry,code,start,now);
    if(start.Date!=now.Date){
     FinishEntry(Entry(key,start,true),code,start,now);
     note+=" · 跨日返回，请核对发起日与返回日的记录";
    }
   }
   if(!Save()&&receipt)Defer(key,code,start,now);
  }}catch{ /* Never interrupt RunLog or the original task. */ }
  return note;
 }
 internal static ActivityInfo Today(Account a){return On(a,Store.Now());}
 internal static ActivityInfo On(Account account,DateTime when){
  if(account==null)return null;
  string key=Key(account);
  lock(gate){
   try{Load();}catch(IOException){
    // Missing evidence and temporarily inaccessible evidence are distinct.
    return new ActivityInfo{Key=key,Code="UNKNOWN",Text="本机结果暂不可读 · 待核对",NeedsAttention=true};
   }
   DateTime now=Store.Now();bool current=when.Date==now.Date;
   var row=Entry(key,when,false);
   var info=new ActivityInfo{Key=key};
   if(row!=null&&row.Code!=""&&Valid(row,when)){
    if(String.CompareOrdinal(row.Finished,Timestamp(now))>0){
     info.Code="UNKNOWN";info.Text="本机时间异常 · 待核对";info.NeedsAttention=true;
     return info;
    }
    info.Code=row.Code;info.At=row.At;info.Started=row.Started;info.Finished=row.Finished;
    info.CrossDay=row.CrossDay;info.Failures=row.Failures;
    info.Text=row.Code=="UNKNOWN"&&row.At==""?"结果未知 · 待核对":String.CompareOrdinal(row.Started,row.Finished)>0?"本机时间异常 · 待核对":
     row.CrossDay?"跨日返回 · 待核对":captions[row.Code];info.NeedsAttention=!info.Normal;
   }
   if(current){
    for(int i=0;i<30;i++){
     var date=now.AddDays(-i);var previous=Entry(key,date,false);
     if(previous==null||previous.LoginCode==""||(i==0&&String.CompareOrdinal(previous.LoginAt,Time(now))>0))continue;
     info.Login=(previous.LoginCode=="AUTH"?"需登录":"验证通过")+" · "+(i==0?"":date.ToString("MM/dd ",inv))+previous.LoginAt;
     if(previous.LoginCode=="AUTH")info.NeedsAttention=true;
     break;
    }
    DateTime until;
    if(cooldown.TryGetValue(key,out until)&&until>now&&until<=now.AddMinutes(5)){info.NextRetry=Time(until);info.RetryAt=until;}
    if(running.Contains(key)){info.Code="RUNNING";info.Text=captions["RUNNING"];info.NextRetry="";info.NeedsAttention=false;}
   }
   return info.Code==""&&info.Login==""&&info.NextRetry==""?null:info;
  }
 }
}
}
