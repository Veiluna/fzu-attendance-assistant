using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FzuAttendance {
// 每个绑定独立授权。回执与新增账号写入同一份 settings.json，确认丢失也不再次添加。
public sealed class DeliverySettings {
 public bool ShareSuffix,Pending;
 public string N="",ProtectedKey="";
 public Dictionary<string,DeliveryReceipt> Receipts=new Dictionary<string,DeliveryReceipt>();
 internal bool Enabled {get{return !String.IsNullOrEmpty(N)&&!String.IsNullOrEmpty(ProtectedKey);}}
 internal DeliverySettings Copy(){
  var copy=(DeliverySettings)MemberwiseClone();
  copy.Receipts=new Dictionary<string,DeliveryReceipt>(Receipts);
  return copy;
 }
}
public sealed class DeliveryReceipt { public string Result; public long Until; }

internal sealed class AccountDelivery {
 readonly Config config;
 readonly Func<bool> blocked;
 readonly Action changed;
 readonly Action<string> status;
 DateTime next;
 bool polling,configuring;
 internal Func<bool> CanSync=()=>true;
 internal Func<string> Stamp=()=>null;
 string emptyStamp,lastAttempt;
 DeliverySettings emptyOptions;
 internal Func<string,string> Protect=ApiBackend.Protect;
 internal Func<DateTime> UtcNow=()=>DateTime.UtcNow;
 static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
 internal Func<CloudBinding,string,Task<CloudResponse>> Send=(binding,body)=>
  CloudResponse.DeviceRequest(binding.Url,binding.Device,"delivery",binding.Token(),body);
 internal AccountDelivery(Config c,Func<bool> blocked,Action changed,Action<string> status){
  config=c;this.blocked=blocked;this.changed=changed;this.status=status;
 }
 static void Check(bool ok){if(!ok)throw new InvalidDataException();}
 static string Encode(byte[] bytes){return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');}
 static byte[] Decode(string s){
  var bytes=Convert.FromBase64String(s.Replace('-','+').Replace('_','/').PadRight((s.Length+3)/4*4,'='));
  Check(Encode(bytes)==s);return bytes;
 }
 internal static string KeyId(string n){
  if(String.IsNullOrEmpty(n))return "";
  using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(n))).Replace("-","").ToLowerInvariant();
 }
 static void Generate(CloudBinding binding,DeliverySettings settings){
  using(var rsa=new RSACng(3072)){
   var pub=rsa.ExportParameters(false);
   Check(Encode(pub.Exponent)=="AQAB");
   settings.N=Encode(pub.Modulus);
   settings.ProtectedKey=binding.Seal("delivery",rsa.ToXmlString(true));
  }
 }
 static bool Bound(CloudBinding c){
  return c!=null&&!c.Enrolling&&!c.Rebind&&!String.IsNullOrEmpty(c.ProtectedToken);
 }
 internal async Task<bool> Configure(bool receive,bool suffix){
  var original=config.Cloud;
  if(configuring||!Bound(original)||blocked())return false;
  configuring=true;
  try{
   var options=original.Delivery==null?new DeliverySettings():original.Delivery.Copy();
   if(receive&&!options.Enabled){
    status("正在本机生成接收密钥…");
    await Task.Run(()=>Generate(original,options));
   }
   if(!receive){options.N=options.ProtectedKey="";options.Receipts.Clear();}
   if(original!=config.Cloud||blocked())return false;
   options.ShareSuffix=suffix;options.Pending=true;
   var updated=original.Copy();updated.Delivery=options;
   Store.SaveCloud(config,updated,null);
   next=DateTime.MinValue;emptyStamp=lastAttempt=null;emptyOptions=null;
   status("已保存，等待设备同步确认。");
   return true;
  }catch{status("设置未保存，请检查本机凭据和文件权限。");return false;}
  finally{configuring=false;}
 }
 static Dictionary<string,string> Suffixes(Config c,bool share){
  var map=new Dictionary<string,string>();
  if(share)foreach(var a in c.Accounts){
   var value=(a.ApiAccount??"").Trim();
   if(value.Length>4&&Regex.IsMatch(value,@"[a-zA-Z0-9]{4}\z"))map.Add(a.Id,value.Substring(value.Length-4));
  }
  return map;
 }
 // JWE Compact，固定 RSA-OAEP-256/A256CBC-HS512。先验标签再解密，拒绝算法协商。
 static byte[] OpenEnvelope(CloudBinding binding,string envelope){
  Check(envelope.Length<4096);
  var parts=envelope.Split('.');
  string header="{\"alg\":\"RSA-OAEP-256\",\"enc\":\"A256CBC-HS512\",\"kid\":\""+KeyId(binding.Delivery.N)+"\"}";
  Check(parts.Length==5&&parts[0]==Encode(Utf8.GetBytes(header)));
  var aad=Encoding.ASCII.GetBytes(parts[0]);
  var wrapped=Decode(parts[1]);var iv=Decode(parts[2]);var cipher=Decode(parts[3]);var tag=Decode(parts[4]);
  Check(wrapped.Length==384&&iv.Length==16&&cipher.Length>0&&cipher.Length%16==0&&tag.Length==32);
  byte[] key;
  using(var rsa=new RSACng()){
   // 私钥或本机保护服务暂不可用时不消耗投递。
   try{
    rsa.FromXmlString(binding.Open("delivery",binding.Delivery.ProtectedKey));
    if(Encode(rsa.ExportParameters(false).Modulus)!=binding.Delivery.N)throw new CryptographicException();
   }catch(Exception error){throw new IOException("本机接收密钥不可用。",error);}
   try{key=rsa.Decrypt(wrapped,RSAEncryptionPadding.OaepSHA256);}
   catch(CryptographicException){throw new InvalidDataException();}
  }
  try{
   Check(key.Length==64);
   var length=BitConverter.GetBytes((long)aad.Length*8);
   if(BitConverter.IsLittleEndian)Array.Reverse(length);
   using(var mac=new HMACSHA512(key.Take(32).ToArray())){
    byte[] expected=mac.ComputeHash(aad.Concat(iv).Concat(cipher).Concat(length).ToArray());
    int difference=0;
    for(int i=0;i<tag.Length;i++)difference|=expected[i]^tag[i];
    Check(difference==0);
   }
   using(var aes=Aes.Create()){
    aes.Mode=CipherMode.CBC;aes.Padding=PaddingMode.PKCS7;
    using(var decrypt=aes.CreateDecryptor(key.Skip(32).ToArray(),iv))
     return decrypt.TransformFinalBlock(cipher,0,cipher.Length);
   }
  }finally{Array.Clear(key,0,key.Length);}
 }
 static string Text(Dictionary<string,object> map,string key,int max){
  string value=map[key] as string;
  Check(!String.IsNullOrEmpty(value)&&value.Length<=max&&!Regex.IsMatch(value,@"[\x00-\x1f\x7f-\x9f]"));
  Utf8.GetByteCount(value);
  return value;
 }
 sealed class Received { internal Account Account;internal long Issued; }
 Received Parse(CloudBinding c,string id,string envelope,bool withCampus){
  var bytes=OpenEnvelope(c,envelope);
  Dictionary<string,object> data;
  try{data=Store.Json.Deserialize<Dictionary<string,object>>(Utf8.GetString(bytes));}
  finally{Array.Clear(bytes,0,bytes.Length);}
  Check(data.Count==(withCampus?8:7)&&(string)data["device"]==c.Device&&(string)data["id"]==id&&data["issued"] is long);
  string position=Account.DefaultPosition;
  if(withCampus){
   string campus=Text(data,"campus",7);
   Check(campus=="qishan"||campus=="tongpan");
   if(campus=="tongpan")position=Account.TongpanPosition;
  }
  long issued=(long)data["issued"];
  var label=Text(data,"label",80).Trim();var login=Text(data,"account",120).Trim();
  var password=Text(data,"password",256);var time=Text(data,"time",5);
  Check(label.Length>0&&login.Length>0&&Rules.ValidTime(time)&&
   !Regex.IsMatch(label,@"^\d{5,}$|[a-fA-F0-9]{64}|[\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069]")&&
   label.IndexOf(login,StringComparison.OrdinalIgnoreCase)<0&&!label.Contains(password));
  string secret;
  try{secret=Protect(password);}catch(Exception error){throw new IOException("无法保护本机凭据。",error);}
  return new Received{Issued=issued,Account=new Account{ApiAccount=login,ApiSecret=secret,Time=time,Label=label,Enabled=false,FixedPosition=position}};
 }
 bool Current(CloudBinding binding){return config.Cloud==binding&&!configuring&&!blocked()&&CanSync();}
 internal async Task Tick(bool force=false){
  var binding=config.Cloud;
  if(polling||configuring||!Bound(binding)||binding.Revision==0||binding.Delivery==null||blocked()||!CanSync())return;
  var settings=binding.Delivery;
  if(!settings.Enabled&&!settings.ShareSuffix&&!settings.Pending)return;
  string announced=Stamp();
  if(!force){
   if(!settings.Pending&&announced!=null&&announced==emptyStamp&&emptyOptions==settings)return;
   if(announced==lastAttempt&&DateTime.UtcNow<next)return;
  }
  emptyStamp=null;emptyOptions=null;lastAttempt=announced;
  polling=true;next=DateTime.UtcNow.AddSeconds(30);
  try{
   var response=await Send(binding,"{}");
   if(!Current(binding))return;
   Check(response.Code==200);
   var data=Store.Json.Deserialize<Dictionary<string,object>>(response.Body);
   string stamp=Text(data,"stamp",52);
   Check(Regex.IsMatch(stamp,@"\A[a-f0-9]{32}\.[0-9]{1,16}\z")&&stamp.EndsWith("."+binding.Revision,StringComparison.Ordinal));
   var remote=(Dictionary<string,object>)data["suffixes"];
   var suffixes=Suffixes(config,settings.ShareSuffix);
   bool same=remote.Count==suffixes.Count&&suffixes.All(p=>remote.ContainsKey(p.Key)&&Object.Equals(remote[p.Key],p.Value));
   bool keyMatches=Object.Equals(data["kid"],KeyId(settings.N));
   object ack=null;
   if(settings.Enabled&&keyMatches&&data["item"]!=null){
    var item=(Dictionary<string,object>)data["item"];
    bool withCampus=item.ContainsKey("format");
    if(withCampus&&!Object.Equals(item["format"],2)){
     status("请升级客户端后再接收新版账号。");return;
    }
    string id=Text(item,"id",32);
    Check(Regex.IsMatch(id,@"\A[a-f0-9]{32}\z"));
    DateTime expires;
    Check(DateTime.TryParseExact(Text(item,"expiresAt",24),"yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture,
     DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out expires));
    if(expires<=UtcNow())return;
    DeliveryReceipt receipt;
    if(!settings.Receipts.TryGetValue(id,out receipt)){
     Received received=null;
     try{received=await Task.Run(()=>Parse(binding,id,Text(item,"envelope",4096),withCampus));}
     catch(InvalidDataException){}
     catch(FormatException){}
     catch(ArgumentException){}
     catch(KeyNotFoundException){}
     catch(InvalidCastException){}
     if(!Current(binding)||expires<=UtcNow())return;
     long now=new DateTimeOffset(UtcNow()).ToUnixTimeMilliseconds();
     if(received!=null&&(received.Issued<now-86400000||received.Issued>now+300000))received=null;
     var account=received==null?null:received.Account;
     bool duplicate=account!=null&&config.Accounts.Any(a=>String.Equals(a.ApiAccount.Trim(),account.ApiAccount,StringComparison.OrdinalIgnoreCase));
     receipt=new DeliveryReceipt{Result=account==null?"rejected":duplicate?"duplicate":"added",Until=now+90000000};
     settings=settings.Copy();
     foreach(var old in settings.Receipts.Where(p=>p.Value.Until<now).Select(p=>p.Key).ToList())settings.Receipts.Remove(old);
     settings.Receipts[id]=receipt;
     var saved=binding.Copy();saved.Delivery=settings;
     Store.SaveCloud(config,saved,null,duplicate?null:account);
     binding=saved;
     if(receipt.Result=="added")changed();
     Store.Log(receipt.Result=="added"?"云端账号已添加，自动签到未开启。":duplicate?"云端账号已存在，保留本机设置。":"未能验证云端账号，未添加。");
    }
    ack=new{id=id,result=receipt.Result};
    next=DateTime.UtcNow.AddSeconds(2);
   }
   if(ack!=null||settings.Pending||!same||!keyMatches||(bool)data["cleanup"]){
    var body=Store.Json.Serialize(new{stamp=stamp,n=settings.N,suffixes=suffixes,ack=ack});
    var saved=await Send(binding,body);
    if(!Current(binding))return;
    Check(saved.Code==200&&Object.Equals(Store.Json.Deserialize<Dictionary<string,object>>(saved.Body)["ok"],true));
    if(settings.Pending){
     var updated=binding.Copy();updated.Delivery=settings.Copy();updated.Delivery.Pending=false;
     Store.SaveCloud(config,updated,null);
    }
   }
   if(data["item"]==null&&!settings.Pending&&same&&keyMatches&&!(bool)data["cleanup"]&&announced==stamp){
    emptyStamp=stamp;emptyOptions=settings;
   }
   status(ack==null?"已同步":"已发送接收回执");
  }catch{
   if(config.Cloud==binding)status("账号接收或尾号同步未确认，稍后重试。");
  }finally{polling=false;}
 }
}
}
