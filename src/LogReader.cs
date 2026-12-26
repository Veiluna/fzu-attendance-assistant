using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FzuAttendance {
// 绑定与复制共用同一份脱敏文本。旧版日志无结构信息时原样显示，不猜测等级和签到结果。
internal sealed class LogRow {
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
 internal LogRow(string safe){
  Text=safe;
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
    // 只接收写完换行符的 UTF-8 行。过长或破损的单行不可无限占用内存。
    var buffer=new byte[32768];
    var line=new byte[8192];
    int used=0;
    while(stream.Position<length){
     if(Cancelled)return null;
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
       if(text.StartsWith(prefix,StringComparison.Ordinal)){
        if(recent.Count==Limit)recent.Dequeue();
        recent.Enqueue(text);
       }
      }
      next=pos+i+1;used=0;
     }
    }
    var rows=recent.TakeWhile(text=>!Cancelled).Select(text=>new LogRow(redact(text))).ToArray();
    marker=Marker(stream,next);offset=next;size=length;modified=stamp;generation=current;
    return new LogBatch{Reset=reset,Rows=rows};
   }
  }catch(FileNotFoundException){
   bool reset=size!=0;size=offset=0;marker=17;
   return new LogBatch{Reset=reset};
  }
 }
}
}
