using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace FzuAttendance {
internal sealed class AgentServer : IDisposable {
 readonly HttpListener listener=new HttpListener();
 readonly string hash;
 readonly Func<string,string,string,Task<AgentReply>> dispatch;
 readonly bool local;
 internal static AgentServer StartConfigured(AgentApi api,Dispatcher dispatcher){
  string path=Store.FilePath("agent-api.json");
  if(!File.Exists(path))return null;
  var options=Store.Json.Deserialize<Dictionary<string,string>>(File.ReadAllText(path,Encoding.UTF8));
  if(options==null||options.Count!=2)throw new InvalidDataException();
  return new AgentServer(options["prefix"],options["tokenSha256"],
   (method,url,body)=>dispatcher.InvokeAsync(()=>api.Handle(method,url,body)).Task);
 }
 internal static bool ValidPrefix(string prefix){
  if(prefix==null)return false;
  Uri uri;
  if(!Uri.TryCreate(prefix,UriKind.Absolute,out uri)||uri.Port<=0||uri.IsUnc||uri.UserInfo!="")return false;
  if(uri.Scheme=="http")return Regex.IsMatch(prefix,@"\Ahttp://127\.0\.0\.1:[0-9]{1,5}/\z");
  return uri.Scheme=="https"&&uri.Host!="0.0.0.0"&&
   Regex.IsMatch(prefix,@"\Ahttps://[A-Za-z0-9][A-Za-z0-9.-]*(?::[0-9]{1,5})?/\z");
 }
 internal AgentServer(string prefix,string digest,Func<string,string,string,Task<AgentReply>> dispatch){
  if(!ValidPrefix(prefix)||digest==null||!Regex.IsMatch(digest,@"\A[0-9a-f]{64}\z"))throw new InvalidDataException();
  this.dispatch=dispatch;hash=digest;local=prefix.StartsWith("http://",StringComparison.Ordinal);
  try{
   listener.Prefixes.Add(prefix);
   listener.Start();
   // Four independent workers bound the amount of concurrent work posted to WPF.
   for(int i=0;i<4;i++)Task.Run((Func<Task>)Serve);
  }catch{listener.Close();throw;}
 }
 internal static bool Authorized(string header,string digest){
  if(header==null||!Regex.IsMatch(header,@"\ABearer [0-9a-f]{64}\z"))return false;
  using(var sha=SHA256.Create()){
   string actual=BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(header.Substring(7)))).Replace("-","").ToLowerInvariant();
   int diff=0;
   for(int i=0;i<64;i++)diff|=actual[i]^digest[i];
   return diff==0;
  }
 }
 async Task<AgentReply> Request(HttpListenerRequest request){
  if(local?!IPAddress.IsLoopback(request.RemoteEndPoint.Address):!request.IsSecureConnection)
   return AgentReply.Error(403,"transport");
  if(!Authorized(request.Headers["Authorization"],hash))return AgentReply.Error(401,"unauthorized");
  if(request.Headers["Origin"]!=null||request.RawUrl==null||request.RawUrl.Contains("?"))
   return AgentReply.Error(400,"invalid_request");
  long length=request.ContentLength64;
  if(request.Headers["Transfer-Encoding"]!=null||length>256)return AgentReply.Error(413,"invalid_size");
  string body="";
  if(request.HttpMethod=="PUT"){
   if(length<=0)return AgentReply.Error(400,"missing_body");
   if(!String.Equals((request.ContentType??"").Split(';')[0].Trim(),"application/json",StringComparison.OrdinalIgnoreCase))
    return AgentReply.Error(415,"expected_json");
   byte[] data=new byte[(int)length];
   int offset=0;
   while(offset<data.Length){
    int count=await request.InputStream.ReadAsync(data,offset,data.Length-offset);
    if(count==0)return AgentReply.Error(400,"incomplete_body");
    offset+=count;
   }
   try{body=new UTF8Encoding(false,true).GetString(data);}
   catch(DecoderFallbackException){return AgentReply.Error(400,"invalid_encoding");}
  }else if(request.HasEntityBody)return AgentReply.Error(400,"unexpected_body");
  return await dispatch(request.HttpMethod,request.RawUrl,body);
 }
 async Task Serve(){
  while(listener.IsListening){
   HttpListenerContext context;
   try{context=await listener.GetContextAsync();}
   catch(ObjectDisposedException){return;}
   catch(HttpListenerException){return;}
   try{
    AgentReply result;
    try{result=await Request(context.Request);}
    catch{result=AgentReply.Error(503,"unavailable");}
    byte[] data=Encoding.UTF8.GetBytes(result.Json);
    var response=context.Response;
    response.StatusCode=result.Status;response.ContentType="application/json; charset=utf-8";
    response.Headers["Cache-Control"]="no-store";
    if(result.Status==401)response.AddHeader("WWW-Authenticate","Bearer");
    response.ContentLength64=data.Length;
    await response.OutputStream.WriteAsync(data,0,data.Length);
    response.Close();
   }catch{try{context.Response.Abort();}catch{}}
  }
 }
 public void Dispose(){listener.Close();}
}
}
