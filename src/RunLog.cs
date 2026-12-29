using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FzuAttendance {
// 每次调用持有独立上下文。只记录固定事件及校验过的状态码，界面仍接收原提示。
internal sealed class RunLog {
 static readonly Dictionary<string,string> Reasons = new Dictionary<string,string>(StringComparer.Ordinal) {
  {"CANCELLED","操作已取消"},
  {"PROBE_OK","已读取服务器状态，未发起签到"},
  {"PROBE_CONFIRMED","状态为已签到或处理中，未发起签到"},
  {"PROBE_TODAY","已查到今天的签到记录，未提交"},
  {"PROBE_PENDING","查询时服务器仍在处理，未提交"},
  {"PROBE_EXISTING","查到签到记录，日期未确认为今天，未提交"},
  {"PROBE_ERROR","读取服务器状态时出错"},
  {"NO_SESSION","没有可用的登录状态"},
  {"SESSION_ERROR","登录状态续期未完成"},
  {"AUTH_ERROR","登录或会话初始化出错"},
  {"AUTH_REQUIRED","需要交互验证"},
  {"SMS_OK","验证码登录完成，已保存会话"},
  {"SMS_REJECTED","短信发送或验证未完成"},
  {"SMS_ERROR","验证码登录流程异常"},
  {"EXCHANGE_ERROR","换取业务会话失败"},
  {"CACHE_ERROR","本地会话保存或复读失败"},
  {"LOCAL_WINDOW","不在本机签到时段，未提交"},
  {"NO_PLAN","缺少签到计划或用户数据，未提交"},
  {"NOT_OPEN","服务端签到时段尚未开始，未提交"},
  {"ENDED","服务端签到时段已结束，未提交"},
  {"NO_FENCE","未取得可解析的围栏，未提交"},
  {"OUTSIDE","本地未命中可识别的围栏，未提交"},
  {"SUBMIT_FAILED","提交未获得成功确认"},
  {"ALREADY","服务器已有签到记录，日期未确认为今天，本次未提交"},
  {"ALREADY_TODAY","今天已签到，本次未重复提交"},
  {"PROCESSING","服务器正在处理签到，本次未重复提交"},
  {"SUBMIT_PENDING","本次已提交，服务器仍在处理"},
  {"SUBMIT_UNCONFIRMED","提交接口返回成功，复查未确认签到结果"},
  {"AMBIGUOUS","接口按成功处理，无法确认本次是否新增签到"},
  {"SUBMITTED","提交接口返回成功"},
  {"INCOMPLETE","接口流程尚未完成"},
  {"UNKNOWN","未识别的接口结果"},
  {"RUN_ERROR","签到流程异常，最终状态未知"},
  {"BRIDGE_ERROR","接口进程初始化异常"}
 };
 static readonly Dictionary<string,string> LocalReasons = new Dictionary<string,string> {
  {"HISTORY_ERROR","本次结果未能写入本地日历"},
  {"PREPARE_ERROR","本地准备失败，未发起请求"},
  {"DECRYPT_ERROR","当前 Windows 用户无法解密密码"},
  {"LAUNCH_ERROR","本地接口进程未能启动"},
  {"TIMEOUT","等待接口响应超时，最终状态未知"},
  {"PIPE_ERROR","处理接口响应时发生异常"},
  {"START","开始处理"},
  {"EMPTY","未收到最终响应，状态未知"},
  {"RESULT_OK","接口返回成功，缺少详细诊断"},
  {"RESULT_UNKNOWN","接口未提供详细诊断"}
 };
 static readonly Regex Frame=new Regex(@"\AFZU1 ([A-Z_]{1,24})((?: (?:init|time|check|submit)=[1-5][0-9]{2}| geo=(?:OK|MISS|ERROR|SKIP)){0,12})\z",RegexOptions.CultureInvariant);
 static readonly Dictionary<string,string> Fields=new Dictionary<string,string> {
  {"init","初始化"},{"time","校时"},{"check","位置校验"},{"submit","提交"},
  {"geo=OK","服务端围栏匹配"},{"geo=MISS","服务端围栏未匹配"},
  {"geo=SKIP","跳过服务端围栏校验"}
 };

 // stderr 还可能包含运行时警告和原始异常。只取唯一一条符合完整协议的记录。
 internal static string ReadDiagnostic(string stream) {
  try {
   if(String.IsNullOrEmpty(stream)||stream.Length>8192)return null;
   string found=null;
   foreach(string line in stream.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)){
    if(!line.StartsWith("FZU1 ",StringComparison.Ordinal))continue;
    if(found!=null||line.Length>200)return null;
    var match=Frame.Match(line);
    if(!match.Success||!Reasons.ContainsKey(match.Groups[1].Value))return null;
    found=line.Substring(5);
   }
   return found;
  } catch { return null; }
 }

 readonly Action<string> update;
 readonly string context;
 readonly string action,accountKey;
 readonly DateTime started;
 readonly Stopwatch elapsed=Stopwatch.StartNew();

 internal RunLog(Config config,Account account,string action,Action<string> notify) {
  update=notify;
  try {
   this.action=action;accountKey=LocalActivity.Key(account);started=Store.Now();
   int slot=config.Accounts.FindIndex(a=>a.Id==account.Id)+1;
   context="["+action+"] [账号序号 "+(slot>0?slot.ToString(CultureInfo.InvariantCulture):"?")+"] [操作 "+Guid.NewGuid().ToString("N").Substring(0,8)+"]";
  } catch { context="["+action+"]"; }
 }
 internal void Start(string text) { State(text,"START"); }
 internal void Local(LocalOperationException error) {
  var message=error.Message;
  State(message,message.StartsWith("密码无法")?"DECRYPT_ERROR":message.StartsWith("本地接口进程")?"LAUNCH_ERROR":"PREPARE_ERROR");
 }
 internal void State(string text,string code) {
  Write(code,null,false);
  if(update!=null)update(text);
 }
 internal void Note(string code) { Write(code,null,true); }
 // Only final attendance results may light up a day. Other INFO entries
 // (start, cancellation, login and connection checks) aren't receipts.
 internal static bool IsNormalAttendance(string code){
  return code=="SUBMITTED"||code=="ALREADY_TODAY"||code=="ALREADY"||code=="SUBMIT_PENDING"||code=="RESULT_OK";
 }
 internal void Finish(ApiResult result,string message) {
  bool quiet=String.IsNullOrEmpty(message);
  string fallback=result.Success?"RESULT_OK":quiet?"EMPTY":"RESULT_UNKNOWN";
  Write(fallback,quiet?null:result.Diagnostic,quiet);
  if(!quiet&&update!=null)update(message);
 }
 void Write(string code,string diagnostic,bool passive) {
  try {
   string details="",warning=null;
   if(diagnostic!=null) {
    var fields=diagnostic.Split(' ');
    // 检查连接只查询状态，原协议即使读取成功也会返回 success=false。
    bool reportsSuccess=fields[0]=="SUBMITTED"||fields[0]=="ALREADY"||fields[0]=="SMS_OK"||
     fields[0]=="ALREADY_TODAY"||fields[0]=="PROCESSING"||fields[0]=="SUBMIT_PENDING"||fields[0]=="AMBIGUOUS"||fields[0]=="SUBMIT_UNCONFIRMED";
    if(reportsSuccess==(code=="RESULT_OK"))code=fields[0];
    var trace=new StringBuilder();
    for(int i=1;i<fields.Length;i++) {
     var field=fields[i];
     if(field=="geo=ERROR"){
      // 单列诊断步骤，不向 LocalActivity 再提交一次结果。
      warning="[WARN] "+context+" [GEO_ERROR] 服务端围栏校验异常"+
       (String.IsNullOrEmpty(accountKey)?"":" · 标识 "+accountKey);
     }
     else if(field.StartsWith("geo=",StringComparison.Ordinal))trace.Append(" ").Append(Fields[field]);
     else {
      int split=field.IndexOf('=');
      trace.Append(" HTTP ").Append(Fields[field.Substring(0,split)]).Append(field.Substring(split));
     }
    }
    details=trace.ToString();
   }
   string reason;
   if(!Reasons.TryGetValue(code,out reason))reason=LocalReasons[code];
   string level;
   if(IsNormalAttendance(code))level="INFO";
   else switch(code){
    case "START": case "SMS_OK": case "PROBE_OK": case "PROBE_CONFIRMED":
    case "PROBE_TODAY": case "CANCELLED": case "PROBE_EXISTING": level="INFO";break;
    case "PROBE_PENDING": case "PROCESSING": case "AMBIGUOUS": case "SUBMIT_UNCONFIRMED":
    case "LOCAL_WINDOW": case "NOT_OPEN": case "ENDED": case "NO_PLAN":
    case "AUTH_REQUIRED": case "NO_SESSION": case "OUTSIDE": case "NO_FENCE":
    case "RESULT_UNKNOWN": case "INCOMPLETE": level="WARN";break;
    default: level="ERROR";break;
   }
   string duration=code=="START"?"":" 耗时 "+elapsed.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)+" ms";
   string extra=LocalActivity.Observe(accountKey,action,started,code);
   Store.WriteLog("["+level+"] "+context+" ["+code+"] "+reason+details+duration+extra,passive,warning);
  } catch { /* 日志故障不得中断调度、日历或界面 */ }
 }
}
}
