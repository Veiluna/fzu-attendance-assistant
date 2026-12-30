using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace FzuAttendance {
// 明确列出备份字段，不序列化 Config、云端密钥、会话、日志、设备权限或历史。
internal sealed class BackupEntry {
 public string Label,Login,Secret,Time,Position,Campus;
 public Dictionary<string,string> Plans;
 public AccountVisual View;
 public string[] HeldDates;
 internal static string[] Restrictions(Config config,Account a){
  if(a.HeldDates!=null)return a.HeldDates;
  if(config.Cloud==null)return null;
  if(config.Cloud.Scope==null)return config.Cloud.Revision>0?new string[0]:null;
  string[] dates;
  return config.Cloud.Scope.TryGetValue(a.Id,out dates)?dates??new string[0]:null;
 }
 internal static bool NeedsReview(Config config,Account a){
  string[] dates=Restrictions(config,a);
  return a.HeldDates!=null||(dates!=null&&dates.Length==0);
 }
 internal void Validate(){
  if(String.IsNullOrWhiteSpace(Login)||Login!=Login.Trim()||Login.Length>120||Login.Any(Char.IsControl)||
     Label==null||Label.Length>80||Secret==null||!Rules.ValidTime(Time)||Position==null||Plans==null||View==null)throw new InvalidDataException();
  View.Validate();
  if(HeldDates!=null)foreach(var day in HeldDates){
   DateTime date;
   if(!DateTime.TryParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date))throw new InvalidDataException();
  }
  string[] point=Position.Split(',');
  double x,y;
  if(point.Length!=2||!Double.TryParse(point[0],NumberStyles.Float,CultureInfo.InvariantCulture,out x)||
     !Double.TryParse(point[1],NumberStyles.Float,CultureInfo.InvariantCulture,out y)||
     !(Math.Abs(x)<=180&&Math.Abs(y)<=90))throw new InvalidDataException();
  foreach(var plan in Plans){
   DateTime date;
   if(!DateTime.TryParseExact(plan.Key,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date)||
      (plan.Value!="skip"&&!Rules.ValidTime(plan.Value)))throw new InvalidDataException();
  }
 }
}
internal sealed class AccountBackup {
 static readonly byte[] Purpose=Encoding.UTF8.GetBytes("FzuAttendance/AccountBackup/v1");
 const int MaxBytes=8*1024*1024;
 public List<BackupEntry> Entries=new List<BackupEntry>();
 void Validate(){
  if(Entries.Count==0)throw new InvalidDataException();
  var logins=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var entry in Entries){
   entry.Validate();
   if(!logins.Add(entry.Login))throw new InvalidDataException();
  }
 }
 internal static byte[] Encode(Config config,AccountGroups layout){
  var backup=new AccountBackup();
  foreach(var a in config.Accounts)backup.Entries.Add(new BackupEntry{
   Label=a.Label,Login=a.ApiAccount,Secret=a.ApiSecret,Position=a.FixedPosition,Campus=CampusPositions.Identify(a.Campus,a.FixedPosition),
   Time=a.Time,Plans=a.Plans,View=layout.For(a.Id),HeldDates=BackupEntry.Restrictions(config,a)
  });
  backup.Validate();
  var clear=Encoding.UTF8.GetBytes(Store.Json.Serialize(backup));
  var result=ProtectedData.Protect(clear,Purpose,DataProtectionScope.CurrentUser);
  if(result.Length>MaxBytes)throw new InvalidDataException();
  return result;
 }
 internal static AccountBackup Decode(byte[] bytes){
  if(bytes.Length==0||bytes.Length>MaxBytes)throw new InvalidDataException();
  var clear=ProtectedData.Unprotect(bytes,Purpose,DataProtectionScope.CurrentUser);
  var backup=Store.Json.Deserialize<AccountBackup>(Encoding.UTF8.GetString(clear));
  backup.Validate();
  return backup;
 }
 internal static AccountBackup Read(string path){
  using(var stream=File.OpenRead(path)){
   if(stream.Length>MaxBytes)throw new InvalidDataException();
   using(var reader=new BinaryReader(stream))return Decode(reader.ReadBytes((int)stream.Length));
  }
 }
 internal static void Write(string path,byte[] bytes){
  if(!String.Equals(Path.GetExtension(path),".fzubak",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
  // 只新增，不允许文件选择器覆盖已有配置、备份或其他应用文件。
  using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
   stream.Write(bytes,0,bytes.Length);stream.Flush(true);
  }
 }
 internal AccountChanges Restore(Config config,AccountGroups layout,bool includeExisting){
  var changes=new AccountChanges(config){Layout=layout.Copy()};
  var byLogin=changes.Staged.Accounts.ToDictionary(a=>a.ApiAccount.Trim(),StringComparer.OrdinalIgnoreCase);
  foreach(var entry in Entries){
   Account account;
   if(byLogin.TryGetValue(entry.Login,out account)){
    changes.Matched++;
    if(entry.HeldDates!=null||BackupEntry.Restrictions(config,account)!=null){
     changes.Restricted++;
     continue;
    }
    if(!includeExisting)continue;
   }else{
    // 新 ID 防止把已删除账号的历史、活动或待清理记录归给恢复项。
    string campus=CampusPositions.Identify(entry.Campus,entry.Position);
    account=new Account{Label=entry.Label,ApiAccount=entry.Login,ApiSecret=entry.Secret,Campus=campus,
     FixedPosition=config.Campuses.Position(campus)??entry.Position,Enabled=false,HeldDates=entry.HeldDates};
    changes.Staged.Accounts.Add(account);
    if(changes.Staged.Accounts.Count==1)changes.Staged.SelectedId=account.Id;
    changes.Added++;
   }
   changes.Affected.Add(account);
   account.Time=entry.Time;
   account.Plans=new Dictionary<string,string>(entry.Plans);
   changes.Layout.Items[account.Id]=entry.View;
  }
  return changes;
 }
}

internal sealed class AccountChanges {
 internal readonly Config Staged;
 internal readonly List<Account> Affected=new List<Account>();
 readonly string before;
 internal int Added,Matched,Restricted;
 internal AccountGroups Layout;
 internal AccountChanges(Config config){
  before=Store.Json.Serialize(config);
  Staged=Store.Json.Deserialize<Config>(before);
 }
 internal void Batch(string[] ids,string time,bool? enabled){
  if(ids.Length==0||(time==null&&!enabled.HasValue)||(time!=null&&!Rules.ValidTime(time)))throw new InvalidDataException();
  var selected=new HashSet<string>(ids);
  var accounts=Staged.Accounts.Where(a=>selected.Contains(a.Id)).ToArray();
  if(accounts.Length!=ids.Length)throw new InvalidDataException();
  if(enabled==true&&accounts.Any(a=>BackupEntry.NeedsReview(Staged,a)))throw new InvalidOperationException();
  foreach(var account in accounts){
   if(time!=null)account.Time=time;
   if(enabled.HasValue)account.Enabled=enabled.Value;
  }
 }
 internal bool Current(Config config){return Store.SameSnapshot(before,config);}
 internal void Commit(Config config){
  if(!Current(config))throw new InvalidOperationException();
  Store.CommitAccounts(config,Staged);
 }
}

internal static partial class Store {
 // 持有与单账号保存相同的互斥锁，在磁盘原文上修改白名单字段，保留未知设置。
 internal static void CommitAccounts(Config live,Config next){
  Enter();
  try{
   var path=FilePath("settings.json");
   Dictionary<string,object> fields;
   if(!File.Exists(path)&&live.Accounts.Count==0&&live.Cloud==null&&!File.Exists(path+".tmp")&&!File.Exists(path+".bak"))
    fields=Object(Json.Serialize(live));
   else{
    var saved=ParseSettings(File.ReadAllText(path,Encoding.UTF8));
    if(saved.Legacy||!SameSchedule(live,saved.Config)||live.SelectedId!=saved.Config.SelectedId||
       !SameSnapshot(Json.Serialize(live.Accounts),saved.Config.Accounts))throw new InvalidOperationException();
    fields=saved.Fields;
   }
   var rows=new List<object>((object[])fields["Accounts"]);
   int original=live.Accounts.Count;
   for(int i=0;i<original;i++){
    var row=(Dictionary<string,object>)rows[i];
    var current=live.Accounts[i];var target=next.Accounts[i];
    if(current.Id!=target.Id||(!current.Enabled&&target.Enabled&&BackupEntry.NeedsReview(live,current)))throw new InvalidDataException();
    if(current.Enabled!=target.Enabled)row["Enabled"]=target.Enabled;
    if(current.Time!=target.Time)row["Time"]=target.Time;
    if(!SameSnapshot(Json.Serialize(current.Plans),target.Plans))row["Plans"]=target.Plans;
   }
   for(int i=original;i<next.Accounts.Count;i++){
    if(next.Accounts[i].Enabled)throw new InvalidDataException();
    rows.Add(next.Accounts[i]);
   }
   fields["Accounts"]=rows;
   if(original==0)fields["SelectedId"]=next.SelectedId;
   string encoded=Json.Serialize(fields);
   ParseSettings(encoded);
   AtomicWrite(path,encoded,true);
   for(int i=0;i<original;i++){
    var current=live.Accounts[i];var target=next.Accounts[i];
    current.Enabled=target.Enabled;current.Time=target.Time;current.Plans=target.Plans;
   }
   if(original==0)live.SelectedId=next.SelectedId;
   live.Accounts.AddRange(next.Accounts.Skip(original));
  }finally{Gate.ReleaseMutex();}
 }
}
}
