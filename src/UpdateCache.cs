using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
namespace FzuAttendance {
static partial class UpdateClient {
 // A cache entry is data only, never a path passed to the installer. Every handoff
 // gets a new download-* directory and the digest from the selected release.
 static string CacheDirectory(ReleaseUpdate release){
  string key=NormalizeSource(release.Source).ToLowerInvariant()+"\n"+release.Name+"\n"+release.Hash.ToLowerInvariant();
  using(var sha=SHA256.Create()){
   string id=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","").ToLowerInvariant();
   return Path.Combine(Store.FilePath("updates"),"cache-"+id);
  }
 }
 static void CheckCache(string dir){
  CheckDirectory(Path.GetDirectoryName(dir));CheckDirectory(dir);
 }
 static FileStream AcquireCache(string dir){
  CheckCache(dir);
  return new FileStream(Path.Combine(dir,".busy"),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
 }
 static bool IsPart(string file){
  return Regex.IsMatch(Path.GetFileName(file),@"\A[a-f0-9]{32}\.part\z")&&
   (File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0;
 }
 static void Discard(string file){
  TryCleanup(delegate{CheckCache(Path.GetDirectoryName(file));DeleteRegularFile(file);});
 }
 static string FindPart(string dir,long limit){
  string selected=null;long best=0;
  foreach(string file in Directory.EnumerateFiles(dir,"*.part")){
   if(!IsPart(file))continue;
   long length=new FileInfo(file).Length;
   if(length>limit||length<=best){Discard(file);continue;}
   if(selected!=null)Discard(selected);
   best=length;selected=file;
  }
  return selected;
 }
 static void CleanExpiredCache(string dir,DateTime cutoff){
  CheckCache(dir);
  // A routine scan should not contend with a foreground download.
  bool expired=false;
  foreach(string file in Directory.EnumerateFiles(dir,"*.part")){
   if(IsPart(file)&&File.GetLastWriteTimeUtc(file)<cutoff){expired=true;break;}
  }
  if(!expired)return;
  using(AcquireCache(dir)){
   foreach(string file in Directory.EnumerateFiles(dir,"*.part")){
    if(IsPart(file)&&File.GetLastWriteTimeUtc(file)<cutoff)Discard(file);
   }
  }
  CheckCache(dir);Directory.Delete(dir);
 }
 static string WithCache(ReleaseUpdate release,CancellationToken token,Action<string> report,Action<ReleaseUpdate,string,Stream> fetch){
  return Download(release,delegate(string url,Stream handoff){
   token.ThrowIfCancellationRequested();
   string root=Store.FilePath("updates"),dir=CacheDirectory(release);
   CheckDirectory(root);Directory.CreateDirectory(dir);
   using(AcquireCache(dir)){
    long limit=release.Size>0?release.Size:InstallerLimit;
    string saved=FindPart(dir,limit);
    if(saved!=null){
     CheckCache(dir);
     using(var input=File.OpenRead(saved)){
      if(input.Length>limit)throw new InvalidOperationException("缓存超出允许大小。");
      if((release.Size==0||input.Length==release.Size)&&Verify(input,release.Hash)){
       token.ThrowIfCancellationRequested();report("已复核本地安装包，无需重新下载。");
       input.Position=0;input.CopyTo(handoff);return;
      }
     }
     if(new FileInfo(saved).Length==limit){Discard(saved);saved=null;}
    }
    if(fetch==null)throw new InvalidOperationException("已下载的安装包不存在或校验失败。");
    // Copy a retained prefix to a new file. Never open a pre-existing cache
    // file for writing, even if someone substituted a hard link.
    CheckCache(dir);
    string path=Path.Combine(dir,Guid.NewGuid().ToString("N")+".part");
    using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
     if(saved!=null){
      using(var input=File.OpenRead(saved)){
       if(input.Length>limit)throw new InvalidOperationException("缓存超出允许大小。");
       input.CopyTo(output);
      }
      output.Flush();Discard(saved);
     }
     fetch(release,url,output);token.ThrowIfCancellationRequested();
     output.Position=0;
     if(Verify(output,release.Hash)){
      token.ThrowIfCancellationRequested();output.Position=0;output.CopyTo(handoff);return;
     }
    }
    Discard(path);
    throw new InvalidOperationException("安装包校验失败，未启动安装，请重新检查更新。");
   }
  });
 }
 internal static string StageCached(ReleaseUpdate release){
  return WithCache(release,CancellationToken.None,delegate{},null);
 }
}
}
