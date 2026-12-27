using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FzuAttendance {
internal sealed class AccountVisual {
 public string Group="", Color="";
 public bool Pinned=false;
 public int Order=Int32.MaxValue;
 internal void Validate(){
  if(Group==null||Group.Length>24||Group.Any(Char.IsControl)||Color==null||
     (Color!=""&&!Regex.IsMatch(Color,@"\A#[0-9a-fA-F]{6}\z")))throw new InvalidDataException();
 }
}

// 只保存视图顺序，不重排 Config.Accounts，也不把分组名纳入共享备注。
internal sealed class AccountGroups {
 public Dictionary<string,AccountVisual> Items=new Dictionary<string,AccountVisual>();
 static readonly byte[] Purpose=Encoding.UTF8.GetBytes("FzuAttendance/AccountGroups/v1");
 internal AccountVisual For(string id){
  AccountVisual item;
  if(!Items.TryGetValue(id,out item))Items.Add(id,item=new AccountVisual());
  return item;
 }
 // 非公开字段不随布局或备份序列化。副本保留载入时的密文，用来检测跨窗口写入。
 byte[] loaded;
 internal AccountGroups Copy(){
  var clone=Store.Json.Deserialize<AccountGroups>(Store.Json.Serialize(this));
  clone.loaded=loaded;
  return clone;
 }
 internal void Move(List<Account> accounts,string from,string to){
  var ids=accounts.OrderBy(a=>For(a.Id).Order).Select(a=>a.Id).ToList();
  int target=ids.IndexOf(to);
  if(from==to||target<0||!ids.Remove(from))return;
  ids.Insert(target,from);
  for(int i=0;i<ids.Count;i++)For(ids[i]).Order=i;
 }
 internal static AccountGroups Load(){
  string path=Store.FilePath("account-groups.dat");
  byte[] bytes;
  try{bytes=File.ReadAllBytes(path);}catch(FileNotFoundException){return new AccountGroups();}
  var clear=ProtectedData.Unprotect(bytes,Purpose,DataProtectionScope.CurrentUser);
  var layout=Store.Json.Deserialize<AccountGroups>(Encoding.UTF8.GetString(clear));
  layout.loaded=bytes;
  foreach(var item in layout.Items.Values)item.Validate();
  return layout;
 }
 internal void Save(List<Account> accounts){
  Items=accounts.ToDictionary(a=>a.Id,a=>For(a.Id));
  foreach(var item in Items.Values)item.Validate();
  var bytes=ProtectedData.Protect(Encoding.UTF8.GetBytes(Store.Json.Serialize(this)),Purpose,DataProtectionScope.CurrentUser);
  Store.WriteGroups(loaded,bytes);
  loaded=bytes;
 }
}
internal static partial class Store {
 // 在和账号保存相同的跨进程互斥锁内核对最新文件。首次创建只能使用不覆盖的 Move。
 internal static void WriteGroups(byte[] expected,byte[] bytes){
  Enter();
  try{
   string path=FilePath("account-groups.dat"),temp=path+"."+Guid.NewGuid().ToString("N");
   try{
    File.WriteAllBytes(temp,bytes);
    if(expected==null)File.Move(temp,path);
    else{
     if(!expected.SequenceEqual(File.ReadAllBytes(path)))throw new InvalidOperationException();
     File.Replace(temp,path,null);
    }
   }finally{if(File.Exists(temp))File.Delete(temp);}
  }finally{Gate.ReleaseMutex();}
 }
}
}
