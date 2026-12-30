using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace FzuAttendance {
public class Account {
 public const string DefaultPosition="119.195,26.0602";
 internal const string TongpanPosition="119.258305,26.108684";
 // null denotes an older record. An empty string keeps a custom position independent.
 public string Campus;
 public string Id=Guid.NewGuid().ToString("N");
 public string Label="", ApiAccount="", ApiSecret="", Time="21:05", FixedPosition=DefaultPosition;
 public bool Enabled;
 public string[] HeldDates;
 public Dictionary<string,string> Plans=new Dictionary<string,string>();
}
public sealed class CampusPositions {
 internal const string OldTongpan="119.262,26.106";
 public string Qishan=Account.DefaultPosition,Tongpan=Account.TongpanPosition;
 internal static string Normalize(string value){
  string[] point=(value??"").Split(',');
  double x,y;
  if(point.Length!=2||!Double.TryParse(point[0],NumberStyles.Float,CultureInfo.InvariantCulture,out x)||
     !Double.TryParse(point[1],NumberStyles.Float,CultureInfo.InvariantCulture,out y)||
     !(Math.Abs(x)<=180&&Math.Abs(y)<=90))return null;
  return x.ToString("R",CultureInfo.InvariantCulture)+","+y.ToString("R",CultureInfo.InvariantCulture);
 }
 internal void Validate(){
  if(String.IsNullOrEmpty(Qishan)||String.IsNullOrEmpty(Tongpan)||Qishan!=Normalize(Qishan)||Tongpan!=Normalize(Tongpan)||Qishan==Tongpan)
   throw new InvalidDataException("请分别填写两校区有效且不同的经度、纬度。");
 }
 internal string Position(string campus){
  if(campus=="qishan")return Qishan;
  if(campus=="tongpan")return Tongpan;
  return null;
 }
 internal static string Identify(string campus,string position){
  if(campus!=null)return campus=="qishan"||campus=="tongpan"?campus:"";
  string point=Normalize(position);
  if(point==Account.DefaultPosition)return "qishan";
  // Unmarked accounts predate editable presets. Only the old defaults
  // identify a campus, even if a custom point equals today's preset.
  if(point==OldTongpan)return "tongpan";
  return "";
 }
}
public class Config {
 public CampusPositions Campuses=new CampusPositions();
 public bool AutomationEnabled=true;
 public CloudBinding Cloud=null;
 public List<Account> Accounts=new List<Account>();
 public string UpdateSource="Veiluna/fzu-attendance-assistant";
 public string SelectedId="", SkippedUpdateVersion="", UnattributedLegacySuccessDate="";
 public int WindowWidth,WindowHeight;
 public bool WindowMaximized;
 public bool WindowSizeMigrated=true;
}
public class AccountRemovalException : IOException {
 public bool AccountRemoved { get; private set; }
 internal AccountRemovalException(bool removed,Exception cause) : base(removed?"账号已移除，不会再执行签到；残留数据清理未完成（"+cause.GetType().Name+"），请查看运行日志。":"账号未移除，保存失败（"+cause.GetType().Name+"），请查看运行日志。",cause) { AccountRemoved=removed; }
}
internal static partial class Store {
 public static readonly string Dir=AppDomain.CurrentDomain.BaseDirectory;
 public static JavaScriptSerializer Json { get { return new JavaScriptSerializer(); } }
 static readonly Mutex Gate=new Mutex(false,@"Local\FzuAttendanceAssistant.AccountStore.v2");
 static readonly string[] LegacyOnlySettings={
  "Backend","ApiAccount","ApiSecret","Time","FixedPosition","Enabled","SuccessDate","LastState",
  "ClientPath","EmulatorPath","EmulatorIndex","SessionPosition","OwnsMuMu","RestoreMuMuWindow",
  "AutoCloseEmulator","ClosePending","ManualEmulator","EmulatorResumeAt"
 };
 static string testRoot;
 internal static string ViewContext{get{return testRoot??"";}}
 static DateTime logDay=DateTime.MinValue, historyDay=DateTime.MinValue, historyRetryAt=DateTime.MinValue, cleanupRetryAt=DateTime.MinValue;
 static DateTime calendarFirstMonth=DateTime.MinValue,calendarRetryAt=DateTime.MinValue;
 internal static Func<DateTime> Clock=null;
 public static string DataDir { get {
  string path=testRoot??(File.Exists(Path.Combine(Dir,"installed.flag"))?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FzuAttendanceAssistant"):Dir);
  Directory.CreateDirectory(path); return path;
 } }
 internal static void SetTestRoot(string root) { testRoot=root==null?null:Path.GetFullPath(root); logDay=historyDay=historyRetryAt=cleanupRetryAt=calendarFirstMonth=calendarRetryAt=DateTime.MinValue; }
 public static string FilePath(string name) { return Path.Combine(DataDir,name); }
 public static DateTime Now() { return Clock==null?DateTime.UtcNow.AddHours(8):Clock(); }
 static void Enter() { try { if(!Gate.WaitOne(10000)) throw new IOException("存储正忙，请稍后重试。"); } catch(AbandonedMutexException) {} }
 static string Day(DateTime date) { return date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture); }
 static bool TryDay(string text,out DateTime date) { return DateTime.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date); }
 static bool ValidId(string value) { Guid id; return value!=null && value.Length==32 && Guid.TryParseExact(value,"N",out id) && id!=Guid.Empty; }
 static bool ValidStatus(string status) { return status=="success" || status=="pending" || status=="failed"; }
 static void Validate(Config config) {
  if(config==null || config.Accounts==null) throw new InvalidDataException("配置的账号列表无效。");
  if(config.Campuses==null)throw new InvalidDataException("校区设置无效。");
  config.Campuses.Validate();
  if(String.IsNullOrWhiteSpace(config.UpdateSource)) config.UpdateSource="Veiluna/fzu-attendance-assistant";
  var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var account in config.Accounts) {
   if(account==null || !ValidId(account.Id) || !ids.Add(account.Id)) throw new InvalidDataException("配置的账号 ID 无效或重复。");
   if(account.HeldDates!=null){
    if(account.Enabled)throw new InvalidDataException("待确认的账号不能直接启用。");
    foreach(var held in account.HeldDates){DateTime day;if(!TryDay(held,out day))throw new InvalidDataException("保留日期无效。");}
   }
   if(account.Plans==null)throw new InvalidDataException("无效的日期计划。");
   foreach(var plan in account.Plans){
    DateTime date;
    if(!TryDay(plan.Key,out date)||(plan.Value!="skip"&&!Rules.ValidTime(plan.Value)))throw new InvalidDataException("无效的日期计划。");
   }
   if(account.Label==null) account.Label="";
   if(account.ApiAccount==null) account.ApiAccount="";
   if(account.ApiSecret==null) account.ApiSecret="";
   if(String.IsNullOrWhiteSpace(account.Time)) account.Time="21:05";
   if(String.IsNullOrWhiteSpace(account.FixedPosition)) account.FixedPosition=Account.DefaultPosition;
  }
  if(String.IsNullOrEmpty(config.SelectedId) || !ids.Contains(config.SelectedId)) config.SelectedId=config.Accounts.Count==0?"":config.Accounts[0].Id;
 }
 static Dictionary<string,object> Object(string text) {
  var value=Json.DeserializeObject(text) as Dictionary<string,object>;
  if(value==null) throw new InvalidDataException("存储文件必须是 JSON 对象。");
  return value;
 }
 static string Text(Dictionary<string,object> data,string key,string fallback) { object value; return data.TryGetValue(key,out value) && value is string?(string)value:fallback; }
 static bool Flag(Dictionary<string,object> data,string key) { object value; return data.TryGetValue(key,out value) && value is bool && (bool)value; }
 sealed class SettingsRead { internal Config Config; internal bool Legacy,CampusMigrated; internal Dictionary<string,object> Fields; }
 static bool UpgradeTongpan(Account a){
  if(a.Campus!=null||CampusPositions.Normalize(a.FixedPosition)!=CampusPositions.OldTongpan)return false;
  a.Campus="tongpan";a.FixedPosition=Account.TongpanPosition;return true;
 }
 static SettingsRead ParseSettings(string text) {
  var data=Object(text); var result=new SettingsRead { Fields=data }; object values;
  if(data.TryGetValue("Accounts",out values)) {
   // Check IDs before deserialization: field initializers must never invent an ID
   // for a corrupt saved account, separating it from its existing history.
   var array=values as object[];
   if(array==null) throw new InvalidDataException("配置的账号列表无效。");
   foreach(var item in array) { var raw=item as Dictionary<string,object>; if(raw==null || !ValidId(Text(raw,"Id",null))) throw new InvalidDataException("账号缺少有效 ID。"); }
   result.Config=Json.Deserialize<Config>(text); Validate(result.Config);
   // Patch only the old preset. Keep unknown settings and account fields.
   for(int i=0;i<array.Length;i++){
    var account=result.Config.Accounts[i];
    if(!UpgradeTongpan(account))continue;
    var row=(Dictionary<string,object>)array[i];
    row["FixedPosition"]=account.FixedPosition;row["Campus"]=account.Campus;
    result.CampusMigrated=true;
   }
   result.Config.WindowSizeMigrated=Flag(data,"WindowSizeMigrated"); return result;
  }
  bool recognized=false;
  foreach(string key in new[] { "Backend","ApiAccount","ApiSecret","SuccessDate","Time","FixedPosition","SkippedUpdateVersion","WindowWidth","WindowHeight","WindowMaximized" }) if(data.ContainsKey(key)) recognized=true;
  if(!recognized) throw new InvalidDataException("无法识别配置结构。");
  result.Legacy=true; var config=new Config();
  // The old global date survives account/backend changes. It proves no ownership.
  config.UnattributedLegacySuccessDate=Text(data,"SuccessDate","");
  var legacy=Json.Deserialize<LegacyConfig>(text);
  config.UpdateSource=Text(data,"UpdateSource",config.UpdateSource);
  config.SkippedUpdateVersion=legacy.SkippedUpdateVersion??""; config.WindowWidth=legacy.WindowWidth; config.WindowHeight=legacy.WindowHeight; config.WindowMaximized=legacy.WindowMaximized;
  string username=Text(data,"ApiAccount","");
  if(!String.IsNullOrWhiteSpace(username)) {
   var account=new Account { ApiAccount=username, ApiSecret=Text(data,"ApiSecret",""), Time=Text(data,"Time","21:05"), FixedPosition=Text(data,"FixedPosition",Account.DefaultPosition) };
   UpgradeTongpan(account);
   bool attributable=Text(data,"Backend","")=="api" && !String.IsNullOrEmpty(account.ApiSecret);
   account.Enabled=attributable && Flag(data,"Enabled"); config.Accounts.Add(account); config.SelectedId=account.Id;
  }
  Validate(config); result.Config=config; return result;
 }
 // Only fields shared with the old format are read; emulator state never enables API scheduling.
 public class LegacyConfig { public string SkippedUpdateVersion=""; public int WindowWidth=0,WindowHeight=0; public bool WindowMaximized=false; }
 static T ReadRecoverable<T>(string path,Func<string,T> parse,out bool found) {
  found=File.Exists(path) || File.Exists(path+".bak") || File.Exists(path+".tmp");
  if(!found) return default(T);
  Exception first=null; T value=default(T); bool valid=false;
  if(File.Exists(path)) { try { value=parse(File.ReadAllText(path,Encoding.UTF8)); valid=true; } catch(Exception error) { first=error; } }
  if(valid) return value;
  foreach(string candidate in new[] { path+".bak",path+".tmp" }) {
   if(!File.Exists(candidate)) continue;
   try { string text=File.ReadAllText(candidate,Encoding.UTF8); value=parse(text); Restore(path,text); Diagnostic("已从存储备份恢复",null); return value; }
   catch(Exception error) { if(first==null) first=error; }
  }
  Diagnostic("存储读取失败，已阻止覆盖",first);
  throw new InvalidDataException("存储文件无法读取，原文件已保留；请恢复备份或查看运行日志。",first);
 }
 static void Restore(string path,string text) {
  if(File.Exists(path)) File.Move(path,path+".corrupt-"+Guid.NewGuid().ToString("N").Substring(0,8));
  // Use a separate temporary file so an interrupted save remains available for diagnosis.
  string temporary=path+".recover-"+Guid.NewGuid().ToString("N");
  try { WriteFlushed(temporary,text); File.Move(temporary,path); } finally { if(File.Exists(temporary)) File.Delete(temporary); }
 }
 static void WriteFlushed(string path,string text) {
  using(var stream=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None)) {
   byte[] bytes=new UTF8Encoding(false).GetBytes(text); stream.Write(bytes,0,bytes.Length); stream.Flush(true);
  }
 }
 static void AtomicWrite(string path,string text,bool backup) {
  Directory.CreateDirectory(Path.GetDirectoryName(path)); string temporary=path+".tmp";
  // A complete previous candidate is kept by the reader until the owning file is valid.
  WriteFlushed(temporary,text);
  if(File.Exists(path)) File.Replace(temporary,path,backup?path+".bak":null); else File.Move(temporary,path);
 }
 // Fixed-purpose stores never replace settings, history or credentials.
 internal static void WriteViewData(string name,string text){
  if(name!="activity.json"&&name!="activity-pending.json"&&name!="preferences.json"&&name!="log-preferences.json")throw new ArgumentException("无效的数据文件名。");
  string path=FilePath(name);
  foreach(string p in new[]{path,path+".tmp"})
   if(File.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("文件位置无效。");
  AtomicWrite(path,text,false);
 }
 static DateTime Month(DateTime day) { return new DateTime(day.Year,day.Month,1); }
 static DateTime ParseCalendar(string text,DateTime current) {
  DateTime month;
  if(!DateTime.TryParseExact(Text(Object(text),"FirstMonth",null),"yyyy-MM",CultureInfo.InvariantCulture,DateTimeStyles.None,out month)) throw new InvalidDataException("日历起始月份无效。");
  if(month>current) throw new InvalidDataException("日历起点晚于当前月份。");
  return month;
 }
 static DateTime InferCalendarFirstMonth(DateTime now) {
  DateTime first=Month(now); bool existing=false,dated=false,settingsFound=false,settingsValid=false;
  // File creation time is only upgrade evidence. It cannot tell when a browser
  // downloaded the application, and must never override an earlier local record.
  foreach(string path in new[] { FilePath("settings.json"),FilePath("settings.json.bak"),FilePath("settings.json.tmp") }) {
   if(!File.Exists(path)) continue; settingsFound=true; existing=true;
   try {
    var settings=ParseSettings(File.ReadAllText(path,Encoding.UTF8));
    DateTime created=File.GetCreationTimeUtc(path).AddHours(8),legacy;
    if(created.Year<1980 || created>now) throw new InvalidDataException("旧配置创建时间不可用。");
    settingsValid=true; dated=true; if(Month(created)<first) first=Month(created);
    if(TryDay(settings.Config.UnattributedLegacySuccessDate,out legacy) && legacy<=now && Month(legacy)<first) first=Month(legacy);
   } catch(Exception) { /* A valid normal recovery candidate can still supply evidence. */ }
  }
  if(settingsFound && !settingsValid) throw new InvalidDataException("旧配置没有可靠的日期证据。");
  string directory=Path.Combine(DataDir,"history");
  if(Directory.Exists(directory)) {
   var histories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(string path in Directory.GetFiles(directory,"*")) {
    string name=Path.GetFileName(path); int separator=name.IndexOf('.');
    if(separator<=0 || !ValidId(name.Substring(0,separator))) continue;
    string suffix=name.Substring(separator);
    if(suffix!=".json" && suffix!=".json.bak" && suffix!=".json.tmp") continue;
    histories.Add(Path.Combine(directory,name.Substring(0,separator)+".json"));
   }
   foreach(string path in histories) {
    existing=true; bool valid=false;
    // Each logical ledger needs a readable primary or normal recovery candidate.
    // Quarantined diagnostics are never active evidence, even if they parse.
    foreach(string candidate in new[] { path,path+".bak",path+".tmp" }) {
     if(!File.Exists(candidate)) continue;
     try {
      // Read directly: no pruning, restoration, reassignment or status changes.
      var history=ParseHistory(File.ReadAllText(candidate,Encoding.UTF8)); valid=true;
      foreach(string key in history.Keys) { DateTime day; if(TryDay(key,out day) && day<=now) { dated=true; if(Month(day)<first) first=Month(day); } }
     } catch(Exception) { /* Other candidates for this same ledger may remain valid. */ }
    }
    if(!valid) throw new InvalidDataException("旧历史没有可靠的恢复候选。");
   }
  }
  // Empty valid ledgers are harmless when another file supplies a date. Decide
  // only after collecting all evidence so directory enumeration order cannot matter.
  if(existing && !dated) throw new InvalidDataException("旧数据没有可推断起点的日期。");
  return first;
 }
 public static DateTime CalendarFirstMonth(DateTime now) {
  DateTime current=Month(now),earliest=Month(now.Year>4?now.AddYears(-4):DateTime.MinValue); bool entered=false;
  try {
   Enter(); entered=true;
   if(calendarFirstMonth!=DateTime.MinValue) return calendarFirstMonth>current?earliest:(calendarFirstMonth<earliest?earliest:calendarFirstMonth);
   if(now<calendarRetryAt) return earliest;
   string path=FilePath("calendar.json"); bool found;
   DateTime first=ReadRecoverable(path,delegate(string text) { return ParseCalendar(text,current); },out found);
   if(!found) {
    first=InferCalendarFirstMonth(now);
    // A separate document prevents a stale account/settings snapshot from
    // replacing the first-use month during an unrelated toggle or window save.
    AtomicWrite(path,"{\"FirstMonth\":\""+first.ToString("yyyy-MM",CultureInfo.InvariantCulture)+"\"}",true);
   }
   if(first>current) throw new InvalidDataException("日历起点晚于当前月份。");
   calendarFirstMonth=first;
   return first<earliest?earliest:first;
  } catch(Exception error) {
   // Failure grants the full retained window, without inventing a new baseline
   // or overwriting an unreadable file. Back off repeated UI refresh attempts.
   calendarRetryAt=now.AddMinutes(1); Diagnostic("日历起始月份暂不可用，已保留四年浏览范围",error); return earliest;
  } finally { if(entered) Gate.ReleaseMutex(); }
 }
 public static Config Read() {
  Enter(); try {
   CalendarFirstMonth(Now());
   string path=FilePath("settings.json"); bool found; var stored=ReadRecoverable(path,ParseSettings,out found);
   if(!found) { var empty=new Config(); RetryCleanup(empty,false); return empty; }
   if(stored.Legacy || !stored.Config.WindowSizeMigrated) MigrateWindowSize(path,stored);
   else if(stored.CampusMigrated)AtomicWrite(path,Json.Serialize(stored.Fields),true);
   RetryCleanup(stored.Config,false); return stored.Config;
  } finally { Gate.ReleaseMutex(); }
 }
 static void MigrateWindowSize(string path,SettingsRead stored) {
  Config config=stored.Config;
  bool wasDefault=config.WindowWidth==1160 && config.WindowHeight==820;
  if(wasDefault) { config.WindowWidth=0; config.WindowHeight=0; }
  config.WindowSizeMigrated=true;
  if(stored.Legacy) {
   AtomicWrite(path,SerializeSettingsWithPreservedFields(Object(Json.Serialize(config)),stored),true);
   return;
  }
  var fields=new Dictionary<string,object> { {"WindowSizeMigrated",true} };
  if(wasDefault) { fields["WindowWidth"]=0; fields["WindowHeight"]=0; }
  try { AtomicWrite(path,SerializeSettingsWithPreservedFields(fields,stored),true); }
  catch(IOException error) { Diagnostic("窗口尺寸迁移暂未保存",error); }
  catch(UnauthorizedAccessException error) { Diagnostic("窗口尺寸迁移暂未保存",error); }
 }
 static string SerializeSettingsWithPreservedFields(Dictionary<string,object> fields,SettingsRead stored) {
  var replaced=new HashSet<string>(fields.Keys,StringComparer.OrdinalIgnoreCase);
  if(stored.Legacy) replaced.UnionWith(LegacyOnlySettings);
  foreach(var field in stored.Fields) if(!replaced.Contains(field.Key)) fields.Add(field.Key,field.Value);
  return Json.Serialize(fields);
 }
 public static void SaveWindowGeometry(Config config) {
  Enter(); try {
   string path=FilePath("settings.json"); bool found;
   var stored=ReadRecoverable(path,ParseSettings,out found);
   if(!found) {
    Validate(config); AtomicWrite(path,Json.Serialize(config),true);
    return;
   }
   var fields=stored.Legacy?Object(Json.Serialize(stored.Config)):new Dictionary<string,object>();
   fields["WindowWidth"]=config.WindowWidth; fields["WindowHeight"]=config.WindowHeight;
   fields["WindowMaximized"]=config.WindowMaximized; fields["WindowSizeMigrated"]=config.WindowSizeMigrated;
   AtomicWrite(path,SerializeSettingsWithPreservedFields(fields,stored),true);
  } finally { Gate.ReleaseMutex(); }
 }
 // Reflection can enumerate the same fields in a different order between
 // dialog open and confirmation. Only object key order may be ignored.
 internal static bool SameSnapshot(string snapshot,object current){
  string after=Json.Serialize(current);
  return snapshot==after||EqualFields(Json.DeserializeObject(snapshot),Json.DeserializeObject(after));
 }
 static bool EqualFields(object left,object right){
  if(System.Object.Equals(left,right))return true;
  var a=left as Dictionary<string,object>;var b=right as Dictionary<string,object>;
  if(a!=null&&b!=null){
   if(a.Count!=b.Count)return false;
   foreach(var pair in a){
    object value;
    if(!b.TryGetValue(pair.Key,out value)||!EqualFields(pair.Value,value))return false;
   }
   return true;
  }
  var x=left as object[];var y=right as object[];
  if(x==null||y==null||x.Length!=y.Length)return false;
  for(int i=0;i<x.Length;i++)if(!EqualFields(x[i],y[i]))return false;
  return true;
 }
 static bool SameSchedule(Config live,Config disk){
  if(live.Campuses.Qishan!=disk.Campuses.Qishan||live.Campuses.Tongpan!=disk.Campuses.Tongpan)return false;
  if(disk.AutomationEnabled!=live.AutomationEnabled||disk.Accounts.Count!=live.Accounts.Count||!SameSnapshot(Json.Serialize(live.Cloud),disk.Cloud))return false;
  for(int i=0;i<live.Accounts.Count;i++){
   var a=live.Accounts[i];var b=disk.Accounts[i];
   if(a.Id!=b.Id||a.ApiAccount!=b.ApiAccount||(live.Cloud!=null&&live.Cloud.ShareLabels==true&&a.Label!=b.Label)||a.Enabled!=b.Enabled||a.Time!=b.Time||
      a.Campus!=b.Campus||a.FixedPosition!=b.FixedPosition||a.ApiSecret!=b.ApiSecret||Json.Serialize(a.HeldDates)!=Json.Serialize(b.HeldDates)||a.Plans.Count!=b.Plans.Count)return false;
   foreach(var entry in b.Plans){
    string current;
    if(!a.Plans.TryGetValue(entry.Key,out current)||current!=entry.Value)return false;
   }
  }
  return true;
 }
 // Save the mapping and all affected accounts in a single settings update.
 internal static void SaveCampusPositions(Config live,string qishan,string tongpan){
  var next=new CampusPositions{Qishan=CampusPositions.Normalize(qishan),Tongpan=CampusPositions.Normalize(tongpan)};
  next.Validate();
  Enter();try{
   string path=FilePath("settings.json");
   Dictionary<string,object> fields;
   if(!File.Exists(path)&&live.Accounts.Count==0&&live.Cloud==null&&!File.Exists(path+".bak")&&!File.Exists(path+".tmp"))
    fields=Object(Json.Serialize(live));
   else{
    var saved=ParseSettings(File.ReadAllText(path,Encoding.UTF8));
    if(saved.Legacy||!SameSchedule(live,saved.Config))throw new InvalidOperationException();
    fields=saved.Fields;
   }
   var rows=(object[])fields["Accounts"];
   for(int i=0;i<rows.Length;i++){
    var account=live.Accounts[i];
    string id=CampusPositions.Identify(account.Campus,account.FixedPosition);
    if(id=="")continue;
    var row=(Dictionary<string,object>)rows[i];
    row["Campus"]=id;
    if(live.Campuses.Position(id)!=next.Position(id))row["FixedPosition"]=next.Position(id);
   }
   fields["Campuses"]=next;
   string text=Json.Serialize(fields);
   var written=ParseSettings(text).Config;
   AtomicWrite(path,text,true);
   live.Campuses=next;
   for(int i=0;i<rows.Length;i++){
    live.Accounts[i].Campus=written.Accounts[i].Campus;
    live.Accounts[i].FixedPosition=written.Accounts[i].FixedPosition;
   }
  }finally{Gate.ReleaseMutex();}
 }
 // Commit only scheduling fields and the corresponding sync checkpoint together.
 internal static void SaveCloud(Config config,CloudBinding binding,Config plan,Account added=null){
  Enter();try{
   string path=FilePath("settings.json");
   Dictionary<string,object> fields;
   if(!File.Exists(path)&&config.Cloud==null&&config.Accounts.Count==0&&!File.Exists(path+".bak")&&!File.Exists(path+".tmp"))
    fields=Object(Json.Serialize(config));
   else{
    var saved=ParseSettings(File.ReadAllText(path,Encoding.UTF8));
    if(saved.Legacy||!SameSchedule(config,saved.Config))throw new InvalidDataException();
    fields=saved.Fields;
   }
   fields["Cloud"]=binding;
   var held=DetachedDates(config,binding);
   if(held.Count>0){
    if(plan!=null||added!=null)throw new InvalidDataException();
    foreach(Dictionary<string,object> row in (object[])fields["Accounts"]){
     string[] dates;
     if(!held.TryGetValue((string)row["Id"],out dates))continue;
     row["Enabled"]=false;row["HeldDates"]=dates;
    }
   }
   if(added!=null){
    if(plan!=null||binding==null||added.Enabled||String.IsNullOrEmpty(added.ApiSecret))throw new InvalidDataException();
    var rows=new List<object>((object[])fields["Accounts"]){added};
    fields["Accounts"]=rows;
    if(config.Accounts.Count==0)fields["SelectedId"]=added.Id;
   }
   if(plan!=null){
    fields["AutomationEnabled"]=plan.AutomationEnabled;
    var rows=(object[])fields["Accounts"];
    for(int i=0;i<rows.Length;i++){
     var row=(Dictionary<string,object>)rows[i];
     if(plan.Accounts[i].Enabled||(binding!=null&&binding.Scope!=null&&binding.Scope.ContainsKey(plan.Accounts[i].Id)))row["HeldDates"]=null;
     row["Enabled"]=plan.Accounts[i].Enabled;row["Plans"]=plan.Accounts[i].Plans;row["Time"]=plan.Accounts[i].Time;
    }
   }
   string payload=Json.Serialize(fields);
   ParseSettings(payload);
   AtomicWrite(path,payload,true);
   bool changedIdentity=config.Cloud==null||binding==null||config.Cloud.ProtectedToken!=binding.ProtectedToken||config.Cloud.ProtectedAgent!=binding.ProtectedAgent||config.Cloud.ProtectedEnrollment!=binding.ProtectedEnrollment||config.Cloud.ShareLabels!=binding.ShareLabels||config.Cloud.LabelDigest!=binding.LabelDigest;
   if(!changedIdentity)changedIdentity=added!=null||config.Cloud.Delivery!=binding.Delivery||
     config.Cloud.ShareReports!=binding.ShareReports||config.Cloud.ReportsPending!=binding.ReportsPending||
     !SameSnapshot(Json.Serialize(config.Cloud.Scope),binding.Scope);
   foreach(var a in config.Accounts){
    string[] dates;
    if(held.TryGetValue(a.Id,out dates)){a.Enabled=false;a.HeldDates=dates;}
   }
   config.Cloud=binding;
   if(added!=null){
    if(config.Accounts.Count==0)config.SelectedId=added.Id;
    config.Accounts.Add(added);
   }
   // Do not restore old device credentials or a pre-enrollment schedule on normal backup recovery.
   if(changedIdentity){
    try{AtomicWrite(path+".bak",payload,false);}
    catch{Log("云端配置已保存，但旧备份未更新，请检查本机文件权限。");}
   }
   if(plan!=null){
    config.AutomationEnabled=plan.AutomationEnabled;
    for(int i=0;i<config.Accounts.Count;i++){
     if(plan.Accounts[i].Enabled||(binding!=null&&binding.Scope!=null&&binding.Scope.ContainsKey(plan.Accounts[i].Id)))config.Accounts[i].HeldDates=null;
     config.Accounts[i].Enabled=plan.Accounts[i].Enabled;
     config.Accounts[i].Time=plan.Accounts[i].Time;
     config.Accounts[i].Plans=plan.Accounts[i].Plans;
    }
   }
  }finally{Gate.ReleaseMutex();}
 }
 // Update only the requested field. Never recover an older account list during an API write.
 internal static bool SaveAutomation(Config config,Account account,bool enabled,Dictionary<string,string> plans,bool write) {
  Enter(); try {
   string path=FilePath("settings.json");
   var saved=ParseSettings(File.ReadAllText(path,Encoding.UTF8));
   if(saved.Legacy)throw new InvalidDataException();
   if(!SameSchedule(config,saved.Config))return false;
   if(!write)return true;
   if(account==null)saved.Fields["AutomationEnabled"]=enabled;
   else {
    int index=config.Accounts.IndexOf(account);
    if(index<0||(plans==null&&enabled&&account.HeldDates!=null))return false;
    var row=(Dictionary<string,object>)((object[])saved.Fields["Accounts"])[index];
    if(plans==null)row["Enabled"]=enabled;
    else row["Plans"]=plans;
   }
   AtomicWrite(path,Json.Serialize(saved.Fields),true);
   return true;
  } finally { Gate.ReleaseMutex(); }
 }
 public static void Save(Config config) {
  Enter(); try { SaveCore(config); } finally { Gate.ReleaseMutex(); }
 }
 static void SaveCore(Config config) {
  Validate(config); string path=FilePath("settings.json"); bool found;
  // Save must independently verify the current file, even if a caller ignored Read's error.
  ReadRecoverable(path,ParseSettings,out found);
  AtomicWrite(path,Json.Serialize(config),true);
 }
 static string HistoryPath(Account account) {
  if(account==null || !ValidId(account.Id)) throw new InvalidDataException("账号 ID 无效。");
  return Path.Combine(DataDir,"history",account.Id.ToLowerInvariant()+".json");
 }
 static Dictionary<string,string> ParseHistory(string text) {
  var raw=Object(text); var history=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var entry in raw) { DateTime day; string status=entry.Value as string; if(!TryDay(entry.Key,out day) || !ValidStatus(status)) throw new InvalidDataException("历史日期或状态无效。"); history.Add(entry.Key,status); }
  return history;
 }
 static bool PruneHistory(Dictionary<string,string> history,DateTime now) {
  DateTime cutoff=now.Date.AddYears(-4); var expired=new List<string>();
  foreach(string key in history.Keys) { DateTime day; if(TryDay(key,out day) && day<cutoff) expired.Add(key); }
  foreach(string key in expired) history.Remove(key); return expired.Count>0;
 }
 static Dictionary<string,string> HistoryCore(string path) {
  bool found; var history=ReadRecoverable(path,ParseHistory,out found)??new Dictionary<string,string>(StringComparer.Ordinal);
  if(PruneHistory(history,Now())) SaveHistory(path,history,true);
  return history;
 }
 static void SaveHistory(string path,Dictionary<string,string> history,bool pruned) {
  string text=Json.Serialize(history); AtomicWrite(path,text,true);
  // Retention applies to the recoverable backup as well as the current history.
  if(pruned && File.Exists(path+".bak")) AtomicWrite(path+".bak",text,false);
 }
 public static Dictionary<string,string> History(Account account) {
  Enter(); try { return HistoryCore(HistoryPath(account)); } finally { Gate.ReleaseMutex(); }
 }
 public static void Record(Account account,DateTime date,string status) {
  if(!ValidStatus(status)) throw new ArgumentException("历史状态必须为 success、pending 或 failed。","status");
  Enter(); try { RecordCore(account,date,status); } finally { Gate.ReleaseMutex(); }
 }
 static void RecordCore(Account account,DateTime date,string status) {
  string path=HistoryPath(account); var history=HistoryCore(path); string key=Day(date),old;
  if(date.Date<Now().Date.AddYears(-4)) return;
  if(history.TryGetValue(key,out old) && (old=="success" || old==status)) return;
  history[key]=status; SaveHistory(path,history,false);
 }
 public static string SessionDir(Account account) {
  if(account==null || String.IsNullOrWhiteSpace(account.ApiAccount)) throw new InvalidDataException("账号身份尚未设置。");
  string identity=account.ApiAccount.Trim().ToLowerInvariant(); byte[] hash;
  using(var sha=SHA256.Create()) hash=sha.ComputeHash(Encoding.UTF8.GetBytes(identity));
  return Path.Combine(DataDir,"api-data",BitConverter.ToString(hash).Replace("-","").ToLowerInvariant());
 }
 // 单账号版本使用 api-data 根目录，多账号版本只继承归属完全一致的缓存。
 public static string PrepareSessionDir(Account account) {
  string directory=SessionDir(account),target=Path.Combine(directory,".credential.json");
  string legacy=Path.Combine(Path.GetDirectoryName(directory),".credential.json");
  if(File.Exists(target) || !File.Exists(legacy)) return directory;
  string content;
  try {
   content=File.ReadAllText(legacy,Encoding.UTF8);
   if(Text(Object(content),"account",null)!=account.ApiAccount) return directory;
  } catch(ArgumentException) { return directory; }
    catch(InvalidOperationException) { return directory; }
    catch(InvalidDataException) { return directory; }
    catch(IOException) { return directory; }
    catch(UnauthorizedAccessException) { return directory; }
  Directory.CreateDirectory(directory);
  string temporary=Path.Combine(directory,Path.GetRandomFileName());
  try {
   WriteFlushed(temporary,content);
   try { File.Move(temporary,target); }
   catch(IOException) { if(!File.Exists(target)) throw; }
  } finally { if(File.Exists(temporary)) File.Delete(temporary); }
  return directory;
 }
 // Cleanup contains hashes and random IDs only; credentials never enter its journal.
 public class CleanupTask { public string Id="", SessionHash="", LegacyOwnerHash=""; }
 public class CleanupDocument { public List<CleanupTask> Tasks=new List<CleanupTask>(); }
 static string Hash(string value) { using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","").ToLowerInvariant(); }
 static bool ValidHash(string value) { if(value==null || value.Length!=64) return false; foreach(char c in value) if(!((c>='0' && c<='9') || (c>='a' && c<='f'))) return false; return true; }
 static CleanupDocument ParseCleanup(string text) {
  var raw=Object(text); object tasks;
  if(!raw.TryGetValue("Tasks",out tasks) || !(tasks is object[])) throw new InvalidDataException("清理待办无效。");
  var result=Json.Deserialize<CleanupDocument>(text);
  foreach(var task in result.Tasks) if(task==null || !ValidId(task.Id) || (task.SessionHash!="" && !ValidHash(task.SessionHash)) || (task.LegacyOwnerHash!="" && !ValidHash(task.LegacyOwnerHash))) throw new InvalidDataException("清理目标无效。");
  return result;
 }
 static CleanupDocument ReadCleanup() { bool found; return ReadRecoverable(FilePath("cleanup.json"),ParseCleanup,out found)??new CleanupDocument(); }
 static void SaveCleanup(CleanupDocument document) { AtomicWrite(FilePath("cleanup.json"),Json.Serialize(document),false); }
 public static void RemoveAccount(Config config,Account account) {
  Enter(); bool removed=false;
  try {
   Validate(config); if(account==null || !config.Accounts.Contains(account)) throw new InvalidDataException("账号不在当前列表中。");
   var next=Json.Deserialize<Config>(Json.Serialize(config)); next.Accounts.RemoveAll(delegate(Account item) { return item.Id==account.Id; }); Validate(next);
   string settings=FilePath("settings.json"),serialized=Json.Serialize(next); bool found;
   ReadRecoverable(settings,ParseSettings,out found);
   var pending=ReadCleanup();
   if(!pending.Tasks.Exists(delegate(CleanupTask item) { return item.Id==account.Id; })) pending.Tasks.Add(new CleanupTask { Id=account.Id, SessionHash=String.IsNullOrWhiteSpace(account.ApiAccount)?"":Hash(account.ApiAccount.Trim().ToLowerInvariant()), LegacyOwnerHash=String.IsNullOrWhiteSpace(account.ApiAccount)?"":Hash(account.ApiAccount) });
   // Journal before the commit; replay checks the authoritative config first.
   SaveCleanup(pending);
   AtomicWrite(settings+".bak",serialized,false);
   AtomicWrite(settings,serialized,false); removed=true; config.Accounts=next.Accounts; config.SelectedId=next.SelectedId;
   RetryCleanup(next,true);
  } catch(Exception error) { Diagnostic(removed?"账号已移除但清理失败":"账号移除保存失败",error); throw new AccountRemovalException(removed,error); }
  finally { Gate.ReleaseMutex(); }
 }
 static void RetryCleanup(Config config,bool reportFailure) {
  if(!reportFailure && Now()<cleanupRetryAt) return;
  Exception first=null;
  try {
   var pending=ReadCleanup(); var remaining=new List<CleanupTask>();
   foreach(var task in pending.Tasks) {
    // A failed pre-commit removal is never allowed to erase an active account.
    if(config.Accounts.Exists(delegate(Account item) { return String.Equals(item.Id,task.Id,StringComparison.OrdinalIgnoreCase); })) { remaining.Add(task); continue; }
    Exception failure=CleanRemoved(task,config); if(failure!=null) { remaining.Add(task); if(first==null) first=failure; }
   }
   if(remaining.Count!=pending.Tasks.Count) { pending.Tasks=remaining; SaveCleanup(pending); }
  } catch(Exception error) { first=error; }
  cleanupRetryAt=Now().AddMinutes(1);
  if(first!=null) { if(reportFailure) throw first; Diagnostic("待办清理未完成，将自动重试",first); }
 }
 static void TryCleanup(Action action,ref Exception first) { try { action(); } catch(Exception error) { if(first==null) first=error; } }
 static bool HexToken(string value,string prefix,int length) {
  if(!value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) || value.Length!=prefix.Length+length) return false;
  for(int i=prefix.Length;i<value.Length;i++) { char c=Char.ToLowerInvariant(value[i]); if(!((c>='0' && c<='9') || (c>='a' && c<='f'))) return false; }
  return true;
 }
 static bool GeneratedStorageName(string name,string basename,bool includePrimary) {
  if(!name.StartsWith(basename,StringComparison.OrdinalIgnoreCase)) return false;
  string suffix=name.Substring(basename.Length); bool temporary=false;
  // AtomicWrite appends .tmp, including while pruning a leftover copy.
  while(suffix.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)) { temporary=true; suffix=suffix.Substring(0,suffix.Length-4); }
  if(suffix.Length==0) return includePrimary || temporary;
  return suffix.Equals(".bak",StringComparison.OrdinalIgnoreCase) || HexToken(suffix,".corrupt-",8) || HexToken(suffix,".recover-",32);
 }
 static bool AnonymousRecoveryName(string name) {
  while(name.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)) name=name.Substring(0,name.Length-4);
  return HexToken(name,".recover-",32);
 }
 static bool RemovedSettingsRecovery(string path,CleanupTask task) {
  string text=File.ReadAllText(path,Encoding.UTF8);
  try {
   var raw=Object(text); var settings=ParseSettings(text);
   if(!settings.Legacy) return settings.Config.Accounts.Exists(delegate(Account item) { return String.Equals(item.Id,task.Id,StringComparison.OrdinalIgnoreCase); });
   string owner=Text(raw,"ApiAccount",null); return !String.IsNullOrEmpty(owner) && Hash(owner)==task.LegacyOwnerHash;
  } catch(ArgumentException) { return false; } catch(InvalidDataException) { return false; } catch(InvalidOperationException) { return false; }
 }
 static Exception CleanRemoved(CleanupTask task,Config config) {
  Exception first=null; string settings=FilePath("settings.json");
  TryCleanup(delegate { LocalActivity.Remove(task.Id); },ref first);
  // Scrub every known settings recovery candidate, even after another item fails.
  TryCleanup(delegate { AtomicWrite(settings+".bak",Json.Serialize(config),false); },ref first);
  foreach(string candidate in Directory.GetFiles(DataDir,"settings.json*")) {
   if(String.Equals(candidate,settings,StringComparison.OrdinalIgnoreCase) || String.Equals(candidate,settings+".bak",StringComparison.OrdinalIgnoreCase) || !GeneratedStorageName(Path.GetFileName(candidate),"settings.json",false)) continue;
   string path=candidate; TryCleanup(delegate { File.Delete(path); },ref first);
  }
  // Old Restore used <owning directory>/.recover-<GUID N> without an owner
  // prefix. Only a readable settings document that proves
  // this removed account's ownership may be deleted; unknown/foreign stays.
  foreach(string candidate in Directory.GetFiles(DataDir,".recover-*")) {
   if(!AnonymousRecoveryName(Path.GetFileName(candidate))) continue;
   string path=candidate; TryCleanup(delegate { if(RemovedSettingsRecovery(path,task)) File.Delete(path); },ref first);
  }
  string history=Path.Combine(DataDir,"history",task.Id.ToLowerInvariant()+".json");
  if(Directory.Exists(Path.GetDirectoryName(history))) foreach(string candidate in Directory.GetFiles(Path.GetDirectoryName(history),Path.GetFileName(history)+"*")) { if(!GeneratedStorageName(Path.GetFileName(candidate),Path.GetFileName(history),true)) continue; string path=candidate; TryCleanup(delegate { File.Delete(path); },ref first); }
  bool shared=task.SessionHash!="" && config.Accounts.Exists(delegate(Account item) { return !String.IsNullOrWhiteSpace(item.ApiAccount) && Hash(item.ApiAccount.Trim().ToLowerInvariant())==task.SessionHash; });
  if(!shared && task.SessionHash!="") {
   TryCleanup(delegate { DeleteSession(Path.Combine(DataDir,"api-data",task.SessionHash),task.SessionHash); },ref first);
   TryCleanup(delegate { DeleteLegacySession(task); },ref first);
  }
  TryCleanup(delegate { DeleteSession(Path.Combine(DataDir,"api-data",task.Id),task.SessionHash); },ref first);
  return first;
 }
 static void PreserveIntent(string session,string identityHash) {
  string source=Path.Combine(session,"submission.json"); if(!File.Exists(source)) return;
  if(!ValidHash(identityHash)) throw new InvalidDataException("旧提交账本身份未知，已保留。");
  string content=File.ReadAllText(source,Encoding.UTF8);
  string target=Path.Combine(DataDir,"api-intents",identityHash,"legacy-"+Hash(Path.GetFullPath(source)+"\n"+content).Substring(0,32)+".json");
  // A 128-bit content/path key keeps Framework paths short and replay idempotent. Raw preservation
  // is deliberate: an invalid intent must block a later submission.
  if(!File.Exists(target) || File.ReadAllText(target,Encoding.UTF8)!=content) AtomicWrite(target,content,false);
 }
 static void DeleteLegacySession(CleanupTask task) {
  string directory=Path.Combine(DataDir,"api-data"),path=Path.Combine(directory,".credential.json");
  if(!File.Exists(path)) return;
  var cached=Object(File.ReadAllText(path,Encoding.UTF8)); string owner=Text(cached,"account",null);
  if(String.IsNullOrEmpty(owner)) throw new InvalidDataException("旧会话缓存归属无法确认，文件已保留。");
  if(Hash(owner)==task.LegacyOwnerHash) { PreserveIntent(directory,task.SessionHash); string submission=Path.Combine(directory,"submission.json"); if(File.Exists(submission)) File.Delete(submission); File.Delete(path); }
 }
 static void DeleteSession(string path,string identityHash) {
  string root=Path.GetFullPath(Path.Combine(DataDir,"api-data"))+Path.DirectorySeparatorChar,full=Path.GetFullPath(path);
  if(!full.StartsWith(root,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("会话目录越界。");
  if(Directory.Exists(full)) { PreserveIntent(full,identityHash); Directory.Delete(full,true); }
 }
 // 维护在 Gate 内串行，查看器无需获取写锁即可识别已完成的原子替换。
 static volatile int logGeneration;
 internal static int LogGeneration { get { return logGeneration; } }
 internal static void PruneLog(string path,DateTime now) {
  if(!File.Exists(path)) return; DateTime first=now.Date.AddDays(1-LogPreferences.Load().Days),last=now.Date; var text=new StringBuilder();
  using(var reader=new StreamReader(path,Encoding.UTF8)) { string line; while((line=reader.ReadLine())!=null) { DateTime day; if(line.Length>=11 && line[10]==' ' && TryDay(line.Substring(0,10),out day) && day>=first && day<=last) text.AppendLine(line); } }
  AtomicWrite(path,text.ToString(),false);
  logGeneration++;
 }
 static bool MaintainHistoryCopies(string directory,DateTime now) {
  DateTime cutoff=now.Date.AddYears(-4); bool ok=true;
  foreach(string path in Directory.GetFiles(directory,"*")) {
   string name=Path.GetFileName(path); int separator=name.IndexOf('.');
   bool named=separator>0 && ValidId(name.Substring(0,separator)) && GeneratedStorageName(name,name.Substring(0,separator)+".json",true);
   bool anonymous=AnonymousRecoveryName(name);
   if(!named && !anonymous) continue;
   // Primary recovery is handled separately. Retention of copies must not depend
   // on whether the primary itself happened to contain an expired entry.
   if(named && name.EndsWith(".json",StringComparison.OrdinalIgnoreCase)) continue;
   try {
    try { var history=ParseHistory(File.ReadAllText(path,Encoding.UTF8)); if(PruneHistory(history,now)) AtomicWrite(path,Json.Serialize(history),false); }
    catch(ArgumentException) { if(!anonymous && File.GetLastWriteTimeUtc(path).AddHours(8).Date<cutoff) File.Delete(path); }
    catch(InvalidDataException) { if(!anonymous && File.GetLastWriteTimeUtc(path).AddHours(8).Date<cutoff) File.Delete(path); }
   } catch(Exception error) { ok=false; Diagnostic("历史副本维护失败",error); }
  }
  return ok;
 }
 static bool MaintainCore(DateTime now) {
  bool completed=false;
  if(logDay!=now.Date) { PruneLog(FilePath("运行日志.txt"),now); logDay=now.Date; completed=true; }
  if(historyDay!=now.Date && now>=historyRetryAt) {
   string directory=Path.Combine(DataDir,"history"); bool ok=true;
   if(Directory.Exists(directory)) {
    var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach(string path in Directory.GetFiles(directory,"*.json*")) { string name=Path.GetFileName(path),id=name.Split('.')[0]; if(ValidId(id) && GeneratedStorageName(name,id+".json",true)) paths.Add(Path.Combine(directory,id+".json")); }
    foreach(string path in paths) try { HistoryCore(path); } catch(Exception error) { ok=false; Diagnostic("历史维护失败",error); }
    try { if(!MaintainHistoryCopies(directory,now)) ok=false; } catch(Exception error) { ok=false; Diagnostic("历史副本维护失败",error); }
   }
   if(ok) historyDay=now.Date; historyRetryAt=now.AddHours(1);
  }
  if(now>=cleanupRetryAt && (File.Exists(FilePath("cleanup.json")) || File.Exists(FilePath("cleanup.json.tmp")))) {
   try { bool found; var stored=ReadRecoverable(FilePath("settings.json"),ParseSettings,out found); RetryCleanup(found?stored.Config:new Config(),false); }
   catch(Exception error) { cleanupRetryAt=now.AddMinutes(1); Diagnostic("待办清理暂不可用",error); }
  }
  return completed;
 }
 public static bool MaintainLog() { Enter(); try { return MaintainCore(Now()); } catch(Exception error) { Diagnostic("日志维护失败",error); return false; } finally { Gate.ReleaseMutex(); } }
 static string LogLine(DateTime now,string message) {
  string line=(message??"").Replace('\r',' ').Replace('\n',' ').Replace('\u2028',' ').Replace('\u2029',' ');
  return now.ToString("yyyy-MM-dd HH:mm:ss ",CultureInfo.InvariantCulture)+line+Environment.NewLine;
 }
 static void AppendLog(DateTime now,string message,string warning=null) {
  // 两个步骤共用时间戳和一次写入，分别清理换行，最终结果始终在后。
  string prefix=warning==null?"":LogLine(now,warning);
  File.AppendAllText(FilePath("运行日志.txt"),prefix+LogLine(now,message),Encoding.UTF8);
 }
 public static void Log(string message) { WriteLog("[WARN] [系统] "+message,false); }
 internal static void WriteLog(string message,bool passive,string warning=null) {
  bool held=false;
  try {
   // 新增的取消、空响应记录不等待互斥锁，也不额外触发历史维护和清理。
   if(passive) { try { held=Gate.WaitOne(0); } catch(AbandonedMutexException) { held=true; } if(!held)return; }
   else { Enter(); held=true; }
   var now=Now(); if(!passive)MaintainCore(now);
   AppendLog(now,message,warning);
  } catch(Exception error) { if(held)Diagnostic("运行日志写入失败",error); }
  finally { if(held)Gate.ReleaseMutex(); }
 }
 static void Diagnostic(string category,Exception error) {
  // Never include exception messages, file contents, account identifiers, or secrets.
  try { AppendLog(Now(),"[WARN] [存储] "+category+(error==null?"":"（"+error.GetType().Name+"）")); } catch {}
 }
 public static string SafeError(Exception error) { if(error is CryptographicException) return "密码无法解密，请在账号设置中重新保存密码。"; return error is TimeoutException?"接口响应超时，请在运行日志中查看连接状态。":"操作未完成（"+(error==null?"Unknown":error.GetType().Name)+"），请查看运行日志。"; }
}
}
