using System;
using System.IO;
namespace FzuAttendance {
internal static class OfflineTests {
 [STAThread] static int Main(string[] args) {
  try {
   if(args.Length!=1) throw new ArgumentException("需要独立临时测试目录。");
   string root=Path.GetFullPath(args[0]);
   if(Directory.Exists(root)) throw new IOException("测试目录必须尚不存在。");
   Directory.CreateDirectory(root);
   AccountStoreTests.Run(Path.Combine(root,"store"));
   Store.SetTestRoot(Path.Combine(root,"shared"));
   SchedulerTests.Run().GetAwaiter().GetResult();
   ActivityTests.Run(Path.Combine(root,"activity"));
   OverviewTests.Run(Path.Combine(root,"overview"));
   PlatformTests.Run(Path.Combine(root,"platform"));
   CloudTests.Run(Path.Combine(root,"cloud")).GetAwaiter().GetResult();
   DeliveryTests.Run(Path.Combine(root,"delivery")).GetAwaiter().GetResult();
   DeviceManagerTests.Run(Path.Combine(root,"devices")).GetAwaiter().GetResult();
   DeviceWindowTests.Run();
   DashboardTests.Run();
   DashboardPlatformTests.Run(Path.Combine(root,"dashboard-platform"));
   LogTests.Run(Path.Combine(root,"logs"));
   AgentTests.Run(Path.Combine(root,"agent"));
   Store.SetTestRoot(Path.Combine(root,"update"));
   UpdateClient.Tests();
   UpdateCacheTests();
   Console.WriteLine("通过：存储、调度、界面和更新离线检查。未登录账号、未访问签到接口、未提交签到。");
   return 0;
  } catch(Exception error) { Console.Error.WriteLine(error); return 1; }
  finally { Store.SetTestRoot(null); Store.Clock=null; }
 }
 static void UpdateCacheTests(){
  string root=Store.FilePath("updates");
  string name="FzuAttendanceAssistant-Setup-9.0.0.exe";
  string active=Path.Combine(root,"download-"+Guid.NewGuid().ToString("N")),done=Path.Combine(root,"download-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(active);Directory.CreateDirectory(done);
  string installer=Path.Combine(done,name),runner=Path.Combine(done,"UpdateRunner.exe"),unknown=Path.Combine(done,"unrelated.txt");
  File.WriteAllText(Path.Combine(active,name),"active");File.WriteAllText(Path.Combine(active,"UpdateRunner.exe"),"active");
  File.WriteAllText(installer,"completed");File.WriteAllText(runner,"fixture runner");File.WriteAllText(unknown,"keep");
  var maintenance=new CompletedUpdateMaintenance();
  var started=new DateTime(2026,12,7,21,30,0,DateTimeKind.Utc);
  using(File.Open(runner,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
   using(File.OpenRead(installer)){
    UpdateClient.FinishWorkerFiles(installer,root);
    if(!File.Exists(installer))throw new Exception("仍在使用的安装包被删除");
   }
   maintenance.Tick(started).GetAwaiter().GetResult();
   if(File.Exists(installer)||!File.Exists(runner))throw new Exception("Worker 未释放安装包或删除了在用 Runner");
  }
  maintenance.Tick(started.AddSeconds(1)).GetAwaiter().GetResult();
  if(!File.Exists(runner))throw new Exception("清理重试未限频");
  maintenance.Tick(started.AddMinutes(5)).GetAwaiter().GetResult();
  if(File.Exists(runner)||Directory.GetFiles(done).Length!=1||!File.Exists(unknown)||Directory.GetFiles(active).Length!=2)throw new Exception("启动清理未正确区分已完成、活动下载和未知文件");
  File.Delete(unknown);Directory.Delete(done);
  var release=new ReleaseUpdate{Source="example/repo",Version=new Version(9,0,0),Hash=new string('b',64)};
  for(int i=0;i<2;i++){
   Directory.CreateDirectory(done);File.WriteAllText(installer,"verified fixture");
   UpdateClient.Probe(release,delegate{return installer;});
   if(Directory.Exists(done))throw new Exception("命令行探测残留了安装包");
  }
  string report=File.ReadAllText(Store.FilePath("更新下载检查.txt"));
  if(!report.Contains(release.Source)||!report.Contains(release.Hash)||!report.Contains("9.0.0")||report.Contains(installer))throw new Exception("探测报告未保留验证结果或附带失效路径");
  string target=Store.FilePath("junction-target"),link=Path.Combine(root,"download-00000000000000000000000000000001");
  Directory.CreateDirectory(target);File.WriteAllText(Path.Combine(target,name),"keep");File.WriteAllText(Path.Combine(target,".worker-finished-v1"),"finished "+name);
  var info=new System.Diagnostics.ProcessStartInfo("cmd.exe",@"/d /c mklink /J updates\download-00000000000000000000000000000001 junction-target"){WorkingDirectory=Store.DataDir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
  using(var process=System.Diagnostics.Process.Start(info)){process.WaitForExit();if(process.ExitCode!=0)throw new Exception("离线目录联接夹具创建失败");}
  try{
   UpdateClient.ReleaseDownload(Path.Combine(link,name));UpdateClient.CleanCompletedWorkers();
   if(!File.Exists(Path.Combine(target,name))||Directory.GetFiles(target).Length!=2)throw new Exception("清理跟随重解析点修改了目标");
  }finally{Directory.Delete(link);}
 }
}
}
