using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FzuAttendance {
// 绑定与复制共用同一份脱敏文本。旧版日志无结构信息时原样显示，不猜测等级和签到结果。
internal sealed class LogRow {
 static readonly Regex Suffix=new Regex(
  @" · 标识 ([0-9a-f]{12})(?: · 冷却至 ((?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]))?( · 跨日返回，请核对发起日与返回日的记录)?\z");
 static readonly Regex Format=new Regex(
  @"^\[(INFO|WARN|ERROR)\] (?:\[([^\]]+)\] )?(?:\[(账号序号 [0-9?]+)\] \[(操作 [a-f0-9]{8})\] \[([A-Z_]+)\] )?(.*)$");
 public string Text { get; private set; }
 public string Time { get; private set; }
 public string Level { get; private set; }
 public string Action { get; private set; }
 public string Account { get; private set; }
 public string Operation { get; private set; }
 public string Result { get; private set; }
 public string Detail { get; private set; }
 public string Key { get; private set; }
 public string Retry { get; private set; }
 public string Identity { get{return Key==""?Account:"标识 "+Key;} }
 public LogRow[] Steps {get;private set;}
 public bool Expanded {get;set;}
 public bool Multiple {get{return Steps.Length>1;}}
 public string StepLabel {get{
  bool previousIssue=Level=="INFO"&&Steps.Any(r=>r.Level=="WARN"||r.Level=="ERROR");
  return "查看过程（"+Steps.Length+" 条）"+(previousIssue?" · 含异常":"");
 }}
 internal string GroupKey {get;private set;}
 internal LogRow(string safe){
  Text=safe;
  Key=Retry="";
  Steps=new[]{this};
  bool timed=safe.Length>=20&&safe[13]==':'&&safe[16]==':'&&safe[19]==' ';
  Time=timed?safe.Substring(11,8):"";
  Detail=timed?safe.Substring(20):safe;
  var match=Format.Match(Detail);
  Level=match.Success?match.Groups[1].Value:"其他";
  Action=match.Groups[2].Value;
  Account=match.Groups[3].Value;
  Operation=match.Groups[4].Value;
  Result=match.Groups[5].Value;
  if(match.Success)Detail=match.Groups[6].Value;
  if(Operation=="")return;
  var suffix=Suffix.Match(Detail);
  if(suffix.Success){
   Key=suffix.Groups[1].Value;Retry=suffix.Groups[2].Value;
   Detail=Detail.Substring(0,suffix.Index)+(Retry==""?"":" · 冷却至 "+Retry)+suffix.Groups[3].Value;
  }
  GroupKey=Action+"|"+Account+"|"+Key+"|"+Operation;
 }
 // 同一操作按最后一条记录排序，保留完整步骤；不从 START 或旧日志推断结果。
 internal static LogRow[] Group(IEnumerable<LogRow> recent,LogRow[] previous){
  var old=previous.Where(r=>r.GroupKey!=null).ToDictionary(r=>r.GroupKey);
  var groups=recent.Where(r=>r.GroupKey!=null).GroupBy(r=>r.GroupKey).ToDictionary(g=>g.Key,g=>g.ToArray());
  var result=new List<LogRow>();
  foreach(var row in recent){
   if(row.GroupKey==null){result.Add(row);continue;}
   var steps=groups[row.GroupKey];
   if(steps.Last()!=row)continue;
   if(steps.Length==1){result.Add(row);continue;}
   LogRow prior;
   if(old.TryGetValue(row.GroupKey,out prior)&&prior.Steps.SequenceEqual(steps))result.Add(prior);
   else result.Add(new LogRow(row.Text){Steps=steps,Expanded=prior!=null&&prior.Expanded});
  }
  return result.ToArray();
 }
}

internal sealed class LogBatch {
 internal bool Reset;
 internal LogRow[] Rows=new LogRow[0];
}

// 每次选择日期创建一个游标，只有一个后台读取者。日志写入不需要等待查看器。
internal sealed class LogCursor {
 internal const int Limit=4000;
 internal volatile bool Cancelled;
 long offset,size=-1;
 DateTime modified;
 int marker,generation;

 // 另行核对开头和已消费区间的末尾，辅助发现外部替换。
 static int Marker(FileStream stream,long end){
  stream.Position=0;
  int hash=17;
  int count=(int)Math.Min(end,512);
  for(int i=0;i<count;i++){
   if(i==256&&end>512)stream.Position=end-256;
   int value=stream.ReadByte();
   if(value<0)throw new EndOfStreamException();
   hash=unchecked(hash*31+value);
  }
  return hash;
 }
 internal LogBatch Read(string path,string day,Func<string,string> redact){
  try{
   int current=Store.LogGeneration;
   var stamp=File.GetLastWriteTimeUtc(path);
   using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
    long length=stream.Length;
    if(generation==current&&length==size&&stamp==modified)return new LogBatch();
    bool reset=generation!=current||size<0||length<=size||Marker(stream,offset)!=marker;
    long next=reset?0:offset;
    stream.Position=next;
    var recent=new Queue<string>();
    string prefix=day+" ";
    next=Scan(stream,length,delegate(string text){
     if(text.StartsWith(prefix,StringComparison.Ordinal)){
      if(recent.Count==Limit)recent.Dequeue();
      recent.Enqueue(text);
     }
    });
    if(Cancelled)return null;
    var rows=recent.TakeWhile(text=>!Cancelled).Select(text=>new LogRow(redact(text))).ToArray();
    marker=Marker(stream,next);offset=next;size=length;modified=stamp;generation=current;
    return new LogBatch{Reset=reset,Rows=rows};
   }
  }catch(FileNotFoundException){
   bool reset=size!=0;size=offset=0;marker=17;
   return new LogBatch{Reset=reset};
  }
 }
 // 查看器和诊断导出只接收写完换行符的 UTF-8 行，限制破损单行的内存占用。
 internal long Scan(FileStream stream,long length,Action<string> accept){
    long next=stream.Position;
    var buffer=new byte[32768];
    var line=new byte[8192];
    int used=0;
    while(stream.Position<length){
     if(Cancelled)return next;
     long pos=stream.Position;
     int count=stream.Read(buffer,0,(int)Math.Min(buffer.Length,length-pos));
     if(count==0)throw new EndOfStreamException();
     for(int i=0;i<count;i++){
      if(buffer[i]!=10){
       if(used<line.Length)line[used++]=buffer[i];
       else used=line.Length+1;
       continue;
      }
      if(used>0&&used<=line.Length){
       string text=Encoding.UTF8.GetString(line,0,used).TrimStart('\uFEFF').TrimEnd('\r');
       accept(text);
      }
      next=pos+i+1;used=0;
     }
    }
    return next;
 }
}
}
