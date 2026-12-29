using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FzuAttendance {
internal sealed class LogPreferences {
 const string Name="log-preferences.json";
 public int Days=7;
 public string Level="",Account="*";
 public bool Issues;
 internal static bool AllowedDays(int days){return days==7||days==14||days==30;}
 bool Valid(){
  return AllowedDays(Days)&&Account!=null&&(Account=="*"||Account==""||System.Text.RegularExpressions.Regex.IsMatch(Account,@"\A[a-f0-9]{12}\z"))&&(Level==""||Level=="INFO"||Level=="WARN"||Level=="ERROR"||Level=="其他");
 }
 internal static LogPreferences Load(){
  try{
   var file=new FileInfo(Store.FilePath(Name));
   if(file.Exists&&file.Length<=4096&&(file.Attributes&FileAttributes.ReparsePoint)==0){
    var prefs=Store.Json.Deserialize<LogPreferences>(File.ReadAllText(file.FullName));
    if(prefs!=null&&prefs.Valid())return prefs;
   }
  }catch{ /* 日志偏好不可用时沿用七日默认值，不阻塞运行。 */ }
  return new LogPreferences();
 }
 internal void Save(){
  if(!Valid())throw new InvalidDataException();
  Store.WriteViewData(Name,Store.Json.Serialize(this));
 }
}

// 导出从固定字段重新生成。即使旧版日志来自未知来源，也没有正文、账号、标识或原操作号通往归档的路径。
internal static class LogsDiagnostics {
 static readonly HashSet<string> actions=new HashSet<string>{"自动签到","手动签到","检查连接","验证码登录","系统","存储"};
 static readonly HashSet<string> codes=new HashSet<string>((
  "START CANCELLED PROBE_OK PROBE_CONFIRMED PROBE_TODAY PROBE_PENDING PROBE_EXISTING PROBE_ERROR "+
  "NO_SESSION SESSION_ERROR AUTH_ERROR AUTH_REQUIRED SMS_OK SMS_REJECTED SMS_ERROR EXCHANGE_ERROR CACHE_ERROR "+
  "LOCAL_WINDOW NO_PLAN NOT_OPEN ENDED NO_FENCE OUTSIDE GEO_ERROR SUBMIT_FAILED ALREADY ALREADY_TODAY PROCESSING "+
  "SUBMIT_PENDING SUBMIT_UNCONFIRMED AMBIGUOUS SUBMITTED INCOMPLETE UNKNOWN RUN_ERROR BRIDGE_ERROR "+
  "HISTORY_ERROR PREPARE_ERROR DECRYPT_ERROR LAUNCH_ERROR TIMEOUT PIPE_ERROR EMPTY RESULT_OK RESULT_UNKNOWN").Split(' '));
 internal static int Export(string path,string output,DateTime now,int days){
  if(!LogPreferences.AllowedDays(days)||!String.Equals(Path.GetExtension(output),".zip",StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException();
  var first=now.Date.AddDays(1-days);
  var inv=CultureInfo.InvariantCulture;
  var temp=output+"."+Guid.NewGuid().ToString("N")+".tmp";
  int count=0;
  try{
   using(var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
   using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
   using(var zip=new ZipArchive(file,ZipArchiveMode.Create))
   using(var writer=new StreamWriter(zip.CreateEntry("events.csv").Open(),new UTF8Encoding(true))){
    writer.WriteLine("北京时间,等级,操作类别,事件代码");
    new LogCursor().Scan(source,source.Length,delegate(string line){
     DateTime stamp;
     if(line.Length<20||line[19]!=' '||!DateTime.TryParseExact(line.Substring(0,19),"yyyy-MM-dd HH:mm:ss",inv,DateTimeStyles.None,out stamp)||
        stamp.Date<first||stamp.Date>now.Date)return;
     var row=new LogRow(line);
     string level=row.Level=="INFO"||row.Level=="WARN"||row.Level=="ERROR"?row.Level:"OTHER";
     writer.WriteLine(stamp.ToString("yyyy-MM-dd HH:mm:ss",inv)+","+level+","+
      (actions.Contains(row.Action)?row.Action:"其他")+","+(codes.Contains(row.Result)?row.Result:"UNKNOWN"));
     count++;
    });
   }
   File.Move(temp,output);
   return count;
  }finally{if(File.Exists(temp))File.Delete(temp);}
 }
}
}
