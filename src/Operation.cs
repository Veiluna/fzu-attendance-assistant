using System;using System.Threading;using System.Threading.Tasks;
namespace FzuAttendance {
// 只在调用学校接口进程前发生的、可确定没有发出提交的本地错误。
class LocalOperationException : Exception {public LocalOperationException(string message):base(message){}}
static class Operation {
 sealed class Context {public CancellationToken Token;public DateTime Date;}
 sealed class Scope : IDisposable {readonly Context previous;public Scope(Context value){previous=current.Value;current.Value=value;}public void Dispose(){current.Value=previous;}}
 static readonly AsyncLocal<Context> current=new AsyncLocal<Context>();
 static CancellationToken Token{get{return current.Value==null?CancellationToken.None:current.Value.Token;}}
 public static DateTime? Date{get{return current.Value==null?(DateTime?)null:current.Value.Date;}}
 public static IDisposable Use(CancellationToken token,DateTime date){return new Scope(new Context{Token=token,Date=date});}
 public static CancellationTokenSource Start(){var source=new CancellationTokenSource();current.Value=new Context{Token=source.Token,Date=Store.Now()};return source;}
 public static void Throw(){Token.ThrowIfCancellationRequested();}
 public static Task Delay(int milliseconds){return Task.Delay(milliseconds,Token);}
 public static IDisposable KillOnCancel(System.Diagnostics.Process process){return Token.Register(delegate{try{if(!process.HasExited)process.Kill();}catch{}});}
}
}
