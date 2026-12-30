using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FzuAttendance {
// 单独与 AccountStore.cs 编译；所有读写限定在传入或新建的临时目录。
internal static class AccountStoreTests {
#if ACCOUNT_STORE_TEST_MAIN
 static int Main(string[] args) { try { Run(args.Length==0?null:args[0]); return 0; } catch(Exception error) { Console.Error.WriteLine(error); return 1; } }
#endif
 static int checks,fixture;
 static void Require(bool value, string name) { checks++; if (!value) throw new Exception(name); }
 static void Throws(Action action, string name) { bool failed=false; try { action(); } catch (InvalidDataException) { failed=true; } Require(failed,name); }
 static string Settings { get { return Store.FilePath("settings.json"); } }
 static void Write(string text) { File.WriteAllText(Settings,text,Encoding.UTF8); }
 static void Reset(string root, string name) { Store.SetTestRoot(Path.Combine(root,(++fixture).ToString())); Store.Clock=delegate { return new DateTime(2028,2,29,22,0,0); }; }
 static void WindowSizeTests(string root) {
  const string oldDefault="{\"Accounts\":[],\"WindowWidth\":1160,\"WindowHeight\":820,\"WindowMaximized\":true,\"FutureField\":42}";
  Reset(root,"window-new");
  var config=Store.Read();
  Require(config.WindowWidth==0 && config.WindowHeight==0 && !File.Exists(Settings),"首次启动直接使用新版窗口默认尺寸，无需创建设置");
  config.WindowWidth=1160; config.WindowHeight=820; Store.SaveWindowGeometry(config);
  config=Store.Read();
  Require(config.WindowWidth==1160 && config.WindowHeight==820,"新版首次保存可以选用旧默认尺寸");

  Reset(root,"window-old-default"); Write(oldDefault);
  config=Store.Read();
  Require(config.WindowWidth==0 && config.WindowHeight==0 && config.WindowMaximized,"旧默认尺寸清零，保留最大化状态");
  Require(File.ReadAllText(Settings).Contains("\"FutureField\":42") && File.ReadAllText(Settings+".bak")==oldDefault,"窗口迁移保留未知字段和原配置备份");
  config.WindowWidth=1160; config.WindowHeight=820; config.WindowMaximized=false; Store.SaveWindowGeometry(config);
  DateTime stamp=new DateTime(2025,6,1,0,0,0,DateTimeKind.Utc); File.SetLastWriteTimeUtc(Settings,stamp);
  string directory=Store.DataDir; Store.SetTestRoot(directory);
  config=Store.Read();
  Require(config.WindowWidth==1160 && config.WindowHeight==820 && !config.WindowMaximized,"用户重新设为旧默认尺寸后跨重启保留");
  Require(File.GetLastWriteTimeUtc(Settings)==stamp,"已迁移的设置在读取时不重写");
  Require(File.ReadAllText(Settings).Contains("\"FutureField\":42"),"窗口写回后仍保留原有扩展字段");

  Reset(root,"window-custom-width"); Write("{\"Accounts\":[],\"WindowWidth\":1159,\"WindowHeight\":820}");
  config=Store.Read();
  Require(config.WindowWidth==1159 && config.WindowHeight==820,"保留只有宽度不同的自定义尺寸");
  Reset(root,"window-custom-height"); Write("{\"Accounts\":[],\"WindowWidth\":1160,\"WindowHeight\":821,\"WindowMaximized\":true}");
  config=Store.Read();
  Require(config.WindowWidth==1160 && config.WindowHeight==821 && config.WindowMaximized,"保留只有高度不同的自定义尺寸及最大化状态");
  Reset(root,"window-legacy");
  Write("{\"Backend\":\"api\",\"ApiAccount\":\"window-test\",\"ApiSecret\":\"fixture-cipher\",\"apisecret\":\"retired-duplicate\",\"Enabled\":true,\"Time\":\"22:35\",\"SuccessDate\":\"2028-02-28\",\"ClientPath\":\"retired-client\",\"EmulatorPath\":\"retired-emulator\",\"WindowWidth\":1160,\"WindowHeight\":820,\"selectedid\":\"stale\",\"FutureExtension\":{\"Values\":[42,null]}}");
  config=Store.Read();
  var account=config.Accounts[0];
  Require(config.WindowWidth==0 && config.WindowHeight==0 && config.SelectedId==account.Id,"旧单账号格式随账号迁移更新窗口尺寸和活动账号");
  Require(account.ApiAccount=="window-test" && account.ApiSecret=="fixture-cipher" && account.Time=="22:35" && account.Enabled,"旧账号和凭据迁入账号记录");
  var migrated=(Dictionary<string,object>)Store.Json.DeserializeObject(File.ReadAllText(Settings));
  Require(!migrated.ContainsKey("ApiAccount") && !migrated.ContainsKey("ApiSecret") && !migrated.ContainsKey("apisecret") && !migrated.ContainsKey("selectedid"),"迁移后的配置移除顶层旧凭据及重复的新版设置键");
  Require(!migrated.ContainsKey("ClientPath") && !migrated.ContainsKey("EmulatorPath") && !migrated.ContainsKey("SuccessDate") && config.UnattributedLegacySuccessDate=="2028-02-28","迁移移除废弃配置并维持全局旧日期的归属规则");
  object extension;
  Require(migrated.TryGetValue("FutureExtension",out extension) && Store.Json.Serialize(extension)=="{\"Values\":[42,null]}","旧单账号配置保留非遗留扩展字段及其内容");
  var storedAccount=(Dictionary<string,object>)((object[])migrated["Accounts"])[0];
  storedAccount["Enabled"]=false; Write(Store.Json.Serialize(migrated));
  config.WindowWidth=1120; config.WindowHeight=780; config.WindowMaximized=true;
  Store.SaveWindowGeometry(config);
  config=Store.Read();
  Require(config.WindowWidth==1120 && config.WindowHeight==780 && config.WindowMaximized && !config.Accounts[0].Enabled,"窗口写回保留最新的持久化账号变更");
  migrated=(Dictionary<string,object>)Store.Json.DeserializeObject(File.ReadAllText(Settings));
  Require(migrated.TryGetValue("FutureExtension",out extension) && Store.Json.Serialize(extension)=="{\"Values\":[42,null]}","旧配置迁移后紧接的窗口写回保留扩展内容");

  Reset(root,"window-legacy-replaced");
  var snapshot=new Config { WindowWidth=1040, WindowHeight=760, WindowMaximized=true };
  var staleAccount=new Account { ApiAccount="window-A", ApiSecret="fixture-A" };
  snapshot.Accounts.Add(staleAccount); snapshot.SelectedId=staleAccount.Id;
  Store.Save(snapshot);
  Write("{\"Backend\":\"api\",\"ApiAccount\":\"window-B\",\"ApiSecret\":\"fixture-B\",\"Enabled\":true,\"Time\":\"20:17\",\"SkippedUpdateVersion\":\"v9\",\"FutureExtension\":{\"Values\":[7,null]}}");
  Store.SaveWindowGeometry(snapshot);
  config=Store.Read();
  Require(config.Accounts.Count==1 && config.Accounts[0].ApiAccount=="window-B" && config.Accounts[0].ApiSecret=="fixture-B" && config.Accounts[0].Enabled && config.Accounts[0].Time=="20:17","旧格式磁盘配置的账号、凭据和计划在窗口写回后保留");
  Require(config.SelectedId==config.Accounts[0].Id && config.SelectedId!=staleAccount.Id && config.SkippedUpdateVersion=="v9","窗口迁移沿用磁盘账号的选择和全局设置");
  Require(config.WindowWidth==1040 && config.WindowHeight==760 && config.WindowMaximized,"旧格式窗口写回采用快照中的窗口尺寸和最大化状态");
  migrated=(Dictionary<string,object>)Store.Json.DeserializeObject(File.ReadAllText(Settings));
  Require(migrated.TryGetValue("FutureExtension",out extension) && Store.Json.Serialize(extension)=="{\"Values\":[7,null]}" && !migrated.ContainsKey("ApiSecret"),"窗口迁移保留磁盘扩展字段并移除顶层旧凭据");

  Reset(root,"window-write-failure"); Write(oldDefault);
  using(var held=new FileStream(Settings+".tmp",FileMode.Create,FileAccess.Write,FileShare.None)) {
   config=Store.Read();
   Require(config.WindowWidth==0 && config.WindowHeight==0 && File.ReadAllText(Settings)==oldDefault,"临时写入失败仍使用新版默认尺寸并保留原设置");
  }
  Require(Store.Read().WindowWidth==0 && File.Exists(Settings+".bak"),"下次读取重试窗口迁移并备份原设置");
 }
 static void CalendarTests(string root) {
  DateTime now=new DateTime(2028,2,29,22,0,0),current=new DateTime(2028,2,1),window=new DateTime(2024,2,1);
  Reset(root,"calendar-new");
  Require(Store.CalendarFirstMonth(now)==current,"新装日历从首次启动当月起");
  string calendar=Store.FilePath("calendar.json"),saved=File.ReadAllText(calendar),directory=Store.DataDir;
  Store.SetTestRoot(directory);
  Require(Store.CalendarFirstMonth(now.AddMonths(1))==current && File.ReadAllText(calendar)==saved,"跨重启跨月保持首次使用月份");
  Require(Store.CalendarFirstMonth(now.AddYears(6))==new DateTime(2030,2,1),"首次使用日期仍受四年窗口限制");
  Reset(root,"calendar-before-config"); Store.Read(); var config=new Config(); config.Accounts.Add(new Account { Enabled=true }); Store.Save(config);
  directory=Store.DataDir; Store.SetTestRoot(directory);
  Require(Store.CalendarFirstMonth(now.AddMonths(1))==current,"首次读取空配置时已记住启动月");
  string settingsBefore=File.ReadAllText(Settings); config.Accounts[0].Enabled=false; Store.Save(config);
  Require(Store.CalendarFirstMonth(now)==current && Store.Read().Accounts[0].Enabled==false && File.ReadAllText(Settings)!=settingsBefore,"日历持久化不覆盖并发账号开关配置");
  Reset(root,"calendar-upgrade-history"); Write("{\"Accounts\":[]}"); File.SetCreationTimeUtc(Settings,new DateTime(2027,6,10).AddHours(-8));
  string historyDirectory=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(historyDirectory);
  string historyPath=Path.Combine(historyDirectory,new Account().Id+".json"),history="{\"2026-11-06\":\"pending\",\"2027-03-02\":\"failed\"}";
  File.WriteAllText(historyPath,history);
  Require(Store.CalendarFirstMonth(now)==new DateTime(2026,11,1) && File.ReadAllText(historyPath)==history,"升级使用最早历史年月且不修改历史状态");
  Reset(root,"calendar-upgrade-settings"); Write("{\"Accounts\":[]}"); File.SetCreationTimeUtc(Settings,new DateTime(2025,8,1).AddHours(-8));
  Require(Store.CalendarFirstMonth(now)==new DateTime(2025,8,1),"无历史的升级采用配置创建月份");
  Reset(root,"calendar-upgrade-backup"); historyDirectory=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(historyDirectory);
  File.WriteAllText(Path.Combine(historyDirectory,new Account().Id+".json.bak"),"{\"2020-01-01\":\"success\"}");
  Require(Store.CalendarFirstMonth(now)==window,"升级历史备份中的旧日期夹在四年窗口内");
  Reset(root,"calendar-corrupt-metadata"); calendar=Store.FilePath("calendar.json"); File.WriteAllText(calendar,"{broken-calendar");
  Require(Store.CalendarFirstMonth(now)==window && File.ReadAllText(calendar)=="{broken-calendar","坏日历元数据保守降级且不覆盖原件");
  string diagnostic=File.ReadAllText(Store.FilePath("运行日志.txt")); Store.CalendarFirstMonth(now.AddSeconds(1));
  Require(File.ReadAllText(Store.FilePath("运行日志.txt"))==diagnostic,"坏元数据刷新退避不会逐秒追加诊断");
  Reset(root,"calendar-future-metadata"); calendar=Store.FilePath("calendar.json"); File.WriteAllText(calendar,"{\"FirstMonth\":\"2030-03\"}");
  Require(Store.CalendarFirstMonth(now)==window && File.ReadAllText(calendar).Contains("2030-03"),"未来起点不隐藏当前历史且原件不被改写");
  Reset(root,"calendar-corrupt-settings"); Write("{broken-settings");
  Require(Store.CalendarFirstMonth(now)==window && File.ReadAllText(Settings)=="{broken-settings" && !File.Exists(Store.FilePath("calendar.json")),"升级配置损坏时保守降级不固化未知推断");
  Reset(root,"calendar-corrupt-history"); historyDirectory=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(historyDirectory);
  historyPath=Path.Combine(historyDirectory,new Account().Id+".json"); File.WriteAllText(historyPath,"{broken-history");
  Require(Store.CalendarFirstMonth(now)==window && File.ReadAllText(historyPath)=="{broken-history" && !File.Exists(Store.FilePath("calendar.json")),"历史无法读取时保守降级且不触发修剪恢复");
  Reset(root,"calendar-metadata-recovery"); calendar=Store.FilePath("calendar.json"); File.WriteAllText(calendar+".tmp","{\"FirstMonth\":\"2027-05\"}");
  Require(Store.CalendarFirstMonth(now)==new DateTime(2027,5,1) && File.Exists(calendar),"中断的首次日历元数据写入可以恢复");
  Reset(root,"calendar-valid-backup"); calendar=Store.FilePath("calendar.json"); File.WriteAllText(calendar,"broken-calendar"); File.WriteAllText(calendar+".bak","{\"FirstMonth\":\"2026-04\",\"FutureField\":\"keep\"}");
  Require(Store.CalendarFirstMonth(now)==new DateTime(2026,4,1) && File.ReadAllText(calendar).Contains("FutureField") && Directory.GetFiles(Store.DataDir,"calendar.json.corrupt-*").Length==1,"日历从备份恢复且保留坏原件与未知字段");
  Reset(root,"calendar-concurrent-config"); Store.CalendarFirstMonth(now); config=new Config(); config.Accounts.Add(new Account { Label="并发测试账号" }); Store.Save(config);
  directory=Store.DataDir; Store.SetTestRoot(directory); Exception parallelError=null; bool monthsStable=true;
  var calendarWorker=new System.Threading.Thread(delegate() { try { for(int i=0;i<12;i++) if(Store.CalendarFirstMonth(now.AddMonths(1))!=current) monthsStable=false; } catch(Exception error) { parallelError=error; } });
  var settingsWorker=new System.Threading.Thread(delegate() { try { for(int i=0;i<12;i++) { config.Accounts[0].Enabled=i%2==0; Store.Save(config); } } catch(Exception error) { parallelError=error; } });
  calendarWorker.Start(); settingsWorker.Start(); calendarWorker.Join(); settingsWorker.Join();
  Require(parallelError==null && monthsStable && Store.Read().Accounts[0].Label=="并发测试账号" && !Store.Read().Accounts[0].Enabled,"并发刷新与账号开关互不覆盖持久数据");
  Reset(root,"calendar-cache"); Require(Store.CalendarFirstMonth(now)==current,"日历缓存预热"); calendar=Store.FilePath("calendar.json");
  using(var held=new FileStream(calendar,FileMode.Open,FileAccess.Read,FileShare.None)) Require(Store.CalendarFirstMonth(now)==current,"重复日历刷新不读取已缓存元数据");
  Reset(root,"calendar-root-reset"); Require(Store.CalendarFirstMonth(now.AddMonths(1))==new DateTime(2028,3,1),"切换测试根目录清空日历缓存");
  Reset(root,"calendar-write-failure"); calendar=Store.FilePath("calendar.json"); Directory.CreateDirectory(calendar);
  Require(Store.CalendarFirstMonth(now)==window,"日历元数据不可写时保守降级"); Directory.Delete(calendar);
  Require(Store.CalendarFirstMonth(now.AddMinutes(2))==current,"日历写入失败退避后可恢复");
 }
 static void CalendarReviewTests(string root) {
  DateTime now=new DateTime(2028,2,29,22,0,0),first=new DateTime(2026,5,1),window=new DateTime(2024,2,1);
  for(int order=0;order<2;order++) {
   Reset(root,"calendar-empty-order"); string directory=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(directory);
   string a=Path.Combine(directory,"00000000000000000000000000000001.json"),b=Path.Combine(directory,"fffffffffffffffffffffffffffffff1.json");
   File.WriteAllText(a,order==0?"{}":"{\"2026-05-02\":\"pending\"}"); File.WriteAllText(b,order==0?"{\"2026-05-02\":\"pending\"}":"{}");
   Require(Store.CalendarFirstMonth(now)==first,"合法空历史与有效历史的混合迁移不依赖文件顺序 "+order);
  }
  Reset(root,"calendar-only-empty-history"); string history=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(history); File.WriteAllText(Path.Combine(history,new Account().Id+".json"),"{}");
  Require(Store.CalendarFirstMonth(now)==window,"只有空历史且无其他日期证据才保守放开四年");
  Reset(root,"calendar-history-diagnostic"); history=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(history);
  string path=Path.Combine(history,new Account().Id+".json"); File.WriteAllText(path,"{\"2026-05-02\":\"success\"}"); File.WriteAllText(path+".corrupt-12345678","broken-isolated-history"); File.WriteAllText(path+".bak","broken-backup");
  Require(Store.CalendarFirstMonth(now)==first && File.ReadAllText(path+".corrupt-12345678")=="broken-isolated-history","有效主历史不因坏备份及隔离诊断残留失去可靠证据");
  Reset(root,"calendar-history-backup-evidence"); history=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(history);
  path=Path.Combine(history,new Account().Id+".json"); File.WriteAllText(path,"broken-primary"); File.WriteAllText(path+".bak","{\"2026-05-02\":\"failed\"}"); File.WriteAllText(path+".corrupt-12345678","broken-isolated-history");
  Require(Store.CalendarFirstMonth(now)==first && File.ReadAllText(path)=="broken-primary","坏主历史只读采用同账本有效备份且不执行恢复");
  Reset(root,"calendar-history-tmp-evidence"); history=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(history);
  path=Path.Combine(history,new Account().Id+".json"); File.WriteAllText(path,"broken-primary"); File.WriteAllText(path+".bak","broken-backup"); File.WriteAllText(path+".tmp","{\"2026-05-02\":\"success\"}");
  Require(Store.CalendarFirstMonth(now)==first && File.ReadAllText(path+".tmp").Contains("2026-05-02"),"同账本临时恢复候选可提供可靠日期证据");
  Reset(root,"calendar-isolated-date-ignored"); history=Path.Combine(Store.DataDir,"history"); Directory.CreateDirectory(history);
  path=Path.Combine(history,new Account().Id+".json"); File.WriteAllText(path,"{\"2026-05-02\":\"success\"}"); File.WriteAllText(path+".corrupt-12345678","{\"2020-01-01\":\"success\"}");
  Require(Store.CalendarFirstMonth(now)==first,"可解析的隔离诊断也不能作为活动历史证据");
  Reset(root,"calendar-invalid-recovery-preserved"); path=Store.FilePath("calendar.json"); File.WriteAllText(path,"broken-primary"); File.WriteAllText(path+".bak","{\"FirstMonth\":\"2030-03\"}"); File.WriteAllText(path+".tmp","{\"FirstMonth\":\"2031-01\"}");
  Require(Store.CalendarFirstMonth(now)==window && File.ReadAllText(path)=="broken-primary" && Directory.GetFiles(Store.DataDir,"calendar.json.corrupt-*").Length==0,"所有未来恢复候选在写盘之前被排除且不挪走坏主件");
  Reset(root,"calendar-future-primary-valid-backup"); path=Store.FilePath("calendar.json"); File.WriteAllText(path,"{\"FirstMonth\":\"2030-03\"}"); File.WriteAllText(path+".bak","{\"FirstMonth\":\"2026-05\"}");
  Require(Store.CalendarFirstMonth(now)==first && File.ReadAllText(path).Contains("2026-05") && Directory.GetFiles(Store.DataDir,"calendar.json.corrupt-*").Length==1,"未来主件可从语义有效备份恢复");
  Reset(root,"calendar-future-backup-valid-tmp"); path=Store.FilePath("calendar.json"); File.WriteAllText(path,"broken-primary"); File.WriteAllText(path+".bak","{\"FirstMonth\":\"2030-03\"}"); File.WriteAllText(path+".tmp","{\"FirstMonth\":\"2026-05\"}");
  Require(Store.CalendarFirstMonth(now)==first && File.ReadAllText(path).Contains("2026-05") && File.ReadAllText(path+".bak").Contains("2030-03"),"跳过未来备份再恢复有效临时文件");
  Reset(root,"calendar-missing-primary-future-backup"); path=Store.FilePath("calendar.json"); File.WriteAllText(path+".bak","{\"FirstMonth\":\"2030-03\"}");
  Require(Store.CalendarFirstMonth(now)==window && !File.Exists(path),"仅有未来备份时不制造无效主件");
 }
 public static void Run() { Run(null); }
 public static void Run(string temporaryRoot) {
  checks=0; fixture=0;
  // Keep fixture paths short for .NET Framework's legacy 260-character limit.
  string root=temporaryRoot??Path.Combine(Path.GetTempPath(),"fs-"+Guid.NewGuid().ToString("N").Substring(0,8));
  Directory.CreateDirectory(root);
  try {
   CalendarTests(root);
   CalendarReviewTests(root);
   WindowSizeTests(root);
   Reset(root,"campus-upgrade");
   string oldCampus="{\"WindowSizeMigrated\":true,\"FutureField\":42,\"Accounts\":["+
    "{\"Id\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"FixedPosition\":\"119.26200, 26.1060\",\"Enabled\":true,\"Time\":\"22:35\",\"Extra\":true},"+
    "{\"Id\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"FixedPosition\":\"119.26201,26.10600\"},"+
    "{\"Id\":\"cccccccccccccccccccccccccccccccc\",\"FixedPosition\":\"119.2583050, 26.1086840\"}]}";
   Write(oldCampus);
   var upgraded=Store.Read();
   Require(upgraded.Accounts[0].FixedPosition=="119.258305,26.108684"&&upgraded.Accounts[0].Enabled&&upgraded.Accounts[0].Time=="22:35","升级只替换铜盘旧预设，不改变开关和时间");
   Require(upgraded.Accounts[1].FixedPosition=="119.26201,26.10600","靠近旧铜盘的自定义位置保持原值");
   var migrated=File.ReadAllText(Settings);
   Require(migrated.Contains("119.258305,26.108684")&&migrated.Contains("\"FutureField\":42")&&migrated.Contains("\"Extra\":true")&&File.ReadAllText(Settings+".bak")==oldCampus,"迁移保留未知字段和旧配置备份");
   Store.Read();Require(File.ReadAllText(Settings)==migrated&&File.ReadAllText(Settings+".bak")==oldCampus,"重复启动不再次迁移");
   var staleCampus=Store.Read();
   foreach(var invalidPoint in new[]{"", "119", "119,26,0", "NaN,26", "119,Infinity","181,26","119,-91","119.195,26.0602"})
    Throws(delegate{Store.SaveCampusPositions(upgraded,Account.DefaultPosition,invalidPoint);},"拒绝无效或重复坐标 "+invalidPoint);
   Require(File.ReadAllText(Settings)==migrated,"无效输入不写入");
   Store.SaveCampusPositions(upgraded,"119.21,26.05","119.26201,26.106");
   Require(upgraded.Accounts[2].FixedPosition=="119.2583050, 26.1086840"&&Store.Read().Accounts[2].Campus==null,"旧自定义坐标恰好等于新默认值也不能关联铜盘");
   Require(upgraded.Accounts[0].FixedPosition=="119.26201,26.106"&&upgraded.Accounts[1].FixedPosition=="119.26201,26.10600","编辑时同值但未关联的自定义坐标不受影响");
   bool staleRejected=false;
   try{Store.SaveCampusPositions(staleCampus,Account.DefaultPosition,"120,26");}catch(InvalidOperationException){staleRejected=true;}
   Require(staleRejected&&staleCampus.Accounts[0].FixedPosition=="119.258305,26.108684","拒绝使用旧配置覆盖新坐标");
   upgraded=Store.Read();
   Store.SaveCampusPositions(upgraded,Account.DefaultPosition,"119.262,26.106");
   upgraded=Store.Read();
   Require(upgraded.Accounts[0].FixedPosition=="119.262,26.106"&&upgraded.Accounts[1].FixedPosition=="119.26201,26.10600"&&File.ReadAllText(Settings).Contains("\"Extra\":true"),"主动设置旧坐标不会被当作升级，未关联账号仍独立");
   Reset(root,"new"); var config=Store.Read(); Require(config.Accounts.Count==0,"首次启动为空账号列表");
   var account=new Account { Label="备注", ApiAccount="private-account", ApiSecret="dpapi-cipher", Enabled=true };
   Require(account.Id.Length==32 && account.Id!=new Account().Id,"账号使用独立随机 ID");
   config.Accounts.Add(account); config.SelectedId=account.Id; config.WindowWidth=900; Store.Save(config);
   var read=Store.Read(); Require(read.Accounts.Count==1 && read.Accounts[0].ApiSecret=="dpapi-cipher" && read.WindowWidth==900,"配置往返保留密文与界面设置");
   config.WindowWidth=901; Store.Save(config); Write("{ broken");
   read=Store.Read(); Require(read.WindowWidth==900,"损坏主文件从最近备份恢复");
   Require(Directory.GetFiles(Store.DataDir,"settings.json.corrupt-*").Length==1,"恢复保留损坏原件");
   Reset(root,"structural-corruption"); config=new Config(); config.Accounts.Add(new Account { ApiAccount="keep-owner" }); Store.Save(config); Store.Save(config); Write("{}");
   Require(Store.Read().Accounts.Count==1,"结构损坏不能替代有效备份");
   Reset(root,"unrecognized"); Write("{}"); Throws(delegate { Store.Read(); },"无可识别字段的对象不能冒充旧配置");
   Reset(root,"blocked"); Write("{broken"); Throws(delegate { Store.Read(); },"无备份损坏配置明确报错");
   Throws(delegate { Store.Save(new Config()); },"无效配置不得被新空配置覆盖"); Require(File.ReadAllText(Settings)=="{broken","损坏原件不变");
   Reset(root,"tmp"); File.WriteAllText(Settings+".tmp","{\"Accounts\":[],\"SelectedId\":\"\"}");
   Require(Store.Read().Accounts.Count==0 && File.Exists(Settings),"首次保存中断可恢复完整临时文件");
   Reset(root,"legacy-api"); Write("{\"Backend\":\"api\",\"ApiAccount\":\"legacy-id\",\"ApiSecret\":\"encrypted\",\"Enabled\":true,\"Time\":\"22:35\",\"FixedPosition\":\"119,26\",\"SuccessDate\":\"2028-02-28\"}");
   config=Store.Read(); account=config.Accounts[0]; Require(account.Enabled && account.Time=="22:35" && account.ApiSecret=="encrypted","旧 API 配置迁移");
   Require(Store.History(account).Count==0 && File.ReadAllText(Settings).Contains("2028-02-28"),"旧全局成功日期单独保留且不认领");
   string id=account.Id; Require(Store.Read().Accounts[0].Id==id && Store.History(account).Count==0,"迁移多次启动幂等且不生成孤档");
   Reset(root,"legacy-emulator"); Write("{\"Backend\":\"emulator\",\"ApiAccount\":\"old-id\",\"ApiSecret\":\"encrypted\",\"Enabled\":true,\"SuccessDate\":\"2028-02-28\"}");
   config=Store.Read(); Require(config.Accounts.Count==1 && !config.Accounts[0].Enabled,"模拟器配置迁移不得启用 API"); Require(Store.History(config.Accounts[0]).Count==0,"模拟器成功记录不归属 API");
   Reset(root,"legacy-unknown"); Write("{\"ApiAccount\":\"old-id\",\"ApiSecret\":\"encrypted\",\"Enabled\":true,\"SuccessDate\":\"2028-02-28\"}");
   config=Store.Read(); Require(!config.Accounts[0].Enabled && Store.History(config.Accounts[0]).Count==0,"未知后端不推断启用或成功");
   Reset(root,"legacy-empty"); Write("{\"Backend\":\"api\",\"Enabled\":true,\"SuccessDate\":\"2028-02-28\"}"); Require(Store.Read().Accounts.Count==0,"没有账号不能认领成功记录");
   Reset(root,"history"); account=new Account(); var other=new Account();
   Store.Record(account,new DateTime(2028,2,28),"pending"); Require(Store.History(account)["2028-02-28"]=="pending","保留待确认状态");
   Store.Record(account,new DateTime(2028,2,28),"success"); Store.Record(account,new DateTime(2028,2,28),"failed"); Store.Record(account,new DateTime(2028,2,28),"pending");
   Require(Store.History(account)["2028-02-28"]=="success" && Store.History(other).Count==0,"成功不可降级且账号历史隔离");
   Store.Record(account,new DateTime(2024,2,29),"failed"); Store.Record(account,new DateTime(2024,2,28),"failed");
   Require(Store.History(account).ContainsKey("2024-02-29") && !Store.History(account).ContainsKey("2024-02-28"),"四年自然日保留跨闰日");
   Store.Clock=delegate { return new DateTime(2028,3,1,0,1,0); }; Store.MaintainLog(); Require(!Store.History(account).ContainsKey("2024-02-29"),"日志维护同时清理历史");
   bool invalid=false; try { Store.Record(account,Store.Now(),"unknown"); } catch (ArgumentException) { invalid=true; } Require(invalid,"未知状态不得冒充已知结果");
   string historyPath=Path.Combine(Store.DataDir,"history",account.Id+".json");
   File.WriteAllText(historyPath,"{broken"); Require(Store.History(account).Count>0,"历史损坏从备份恢复");
   Reset(root,"bad-history"); account=new Account(); Directory.CreateDirectory(Path.Combine(Store.DataDir,"history")); historyPath=Path.Combine(Store.DataDir,"history",account.Id+".json"); File.WriteAllText(historyPath,"{broken");
   Throws(delegate { Store.Record(account,Store.Now(),"success"); },"历史读失败不能覆盖既有数据");
   Reset(root,"logs"); var log=Store.FilePath("运行日志.txt");
   File.WriteAllText(log,"2028-02-22 23:59:59 expired\n2028-02-23 00:00:00 first\n2028-02-29 22:00:00 last\n2030-01-01 00:00:00 future\nundated-private-data\n");
   Require(Store.MaintainLog(),"首次维护执行"); string text=File.ReadAllText(log); Require(!text.Contains("expired") && text.Contains("first") && text.Contains("last") && !text.Contains("future") && !text.Contains("undated"),"保留当前日及前六个自然日日志");
   Require(!Store.MaintainLog(),"当天维护幂等"); Store.Clock=delegate { return new DateTime(2028,3,1,0,0,1); }; Store.MaintainLog(); Require(!File.ReadAllText(log).Contains("first"),"跨午夜滚动日志窗口");
   var error=Store.SafeError(new IOException("private-account secret")); Require(!error.Contains("private-account") && !error.Contains("secret"),"异常提示不泄露原始消息");
   int rows=File.ReadAllLines(log).Length;
   Store.Log("测试\r\n伪造第二行\u2028第三行");
   Require(File.ReadAllLines(log).Length==rows+1&&!File.ReadAllText(log).Contains("\u2028"),"每个系统事件严格占一行");
   Reset(root,"delete"); config=new Config(); account=new Account { ApiAccount="delete-account",ApiSecret="secret-cipher",Enabled=true }; config.Accounts.Add(account); config.SelectedId=account.Id; Store.Save(config); Store.Save(config);
   string session=Store.SessionDir(account); Directory.CreateDirectory(session); File.WriteAllText(Path.Combine(session,".credential.json"),"private-session"); Store.Record(account,Store.Now(),"success");
   Store.RemoveAccount(config,account); Require(config.Accounts.Count==0 && config.SelectedId=="" && Store.Read().Accounts.Count==0,"删除账号先移除配置及选中项");
   Require(!Directory.Exists(session) && !File.Exists(Path.Combine(Store.DataDir,"history",account.Id+".json")),"删除清理会话与历史");
   Require(!File.ReadAllText(Settings+".bak").Contains("secret-cipher"),"恢复备份不保留已删凭据");
   Write("{broken"); Require(Store.Read().Accounts.Count==0,"删除后恢复备份不能复活账号");
   Reset(root,"delete-cleanup-failure"); config=new Config(); account=new Account { ApiAccount="delete-failure",ApiSecret="cipher",Enabled=true }; config.Accounts.Add(account); Store.Save(config); Store.Record(account,Store.Now(),"success");
   historyPath=Path.Combine(Store.DataDir,"history",account.Id+".json"); bool removedFailure=false;
   using(var held=new FileStream(historyPath,FileMode.Open,FileAccess.Read,FileShare.None)) { try { Store.RemoveAccount(config,account); } catch(AccountRemovalException exception) { removedFailure=exception.AccountRemoved; } }
   Require(removedFailure && config.Accounts.Count==0 && Store.Read().Accounts.Count==0,"清理失败明确已移除并保证不再调度");
   Reset(root,"delete-save-failure"); config=new Config(); account=new Account { ApiAccount="keep-account",Enabled=true }; config.Accounts.Add(account); Store.Save(config); bool kept=false;
   using(var held=new FileStream(Settings,FileMode.Open,FileAccess.Read,FileShare.Read)) { try { Store.RemoveAccount(config,account); } catch(AccountRemovalException exception) { kept=!exception.AccountRemoved; } }
   Require(kept && config.Accounts.Count==1 && Store.Read().Accounts.Count==1,"删除保存失败保持原配置");
   Require(Store.SessionDir(new Account { ApiAccount=" Same-User " })==Store.SessionDir(new Account { ApiAccount="same-user" }),"同身份会话目录一致且不含账号明文");
   Reset(root,"upgrade-session");
   var oldOwner=new Account { ApiAccount="LegacyUser" };
   var separateOwner=new Account { ApiAccount="legacyuser" };
   string cacheRoot=Path.Combine(Store.DataDir,"api-data");
   Directory.CreateDirectory(cacheRoot);
   string oldCache=Path.Combine(cacheRoot,".credential.json");
   string currentCache=Path.Combine(Store.SessionDir(oldOwner),".credential.json");
   const string oldSession="{\"account\":\"LegacyUser\",\"token\":\"fixture\"}";
   File.WriteAllText(oldCache,oldSession);
   Store.PrepareSessionDir(separateOwner);
   Require(!File.Exists(currentCache),"旧会话只迁移给大小写完全相同的账号");
   Store.PrepareSessionDir(oldOwner);
   Require(File.ReadAllText(currentCache)==oldSession && File.ReadAllText(oldCache)==oldSession,"同账号升级继承原登录状态并保留原件");
   File.WriteAllText(currentCache,"new-session"); Store.PrepareSessionDir(oldOwner);
   Require(File.ReadAllText(currentCache)=="new-session","账号已有会话不会被旧缓存覆盖");
   File.Delete(currentCache); File.WriteAllText(oldCache,"{broken"); Store.PrepareSessionDir(oldOwner);
   Require(!File.Exists(currentCache),"无法辨认的旧缓存不迁移");
   Reset(root,"delete-owned-legacy"); config=new Config(); account=new Account { ApiAccount="legacy-owner",Enabled=true }; config.Accounts.Add(account); Store.Save(config);
   string legacySession=Path.Combine(Store.DataDir,"api-data",".credential.json"); Directory.CreateDirectory(Path.GetDirectoryName(legacySession));
   File.WriteAllText(legacySession,"{\"account\":\"legacy-owner\",\"tgc\":\"private-old-session\"}");
   Store.RemoveAccount(config,account); Require(!File.Exists(legacySession) && Store.Read().Accounts.Count==0,"删除已归属账号时清理旧根缓存");
   Reset(root,"delete-foreign-legacy"); config=new Config(); account=new Account { ApiAccount="removed-owner",Enabled=true }; config.Accounts.Add(account); Store.Save(config);
   legacySession=Path.Combine(Store.DataDir,"api-data",".credential.json"); Directory.CreateDirectory(Path.GetDirectoryName(legacySession));
   string foreignSession="{\"account\":\"another-owner\",\"token\":\"private-other-session\"}"; File.WriteAllText(legacySession,foreignSession);
   Store.RemoveAccount(config,account); Require(File.ReadAllText(legacySession)==foreignSession && Store.Read().Accounts.Count==0,"其他账号的旧根缓存原样保留");
   Reset(root,"delete-corrupt-legacy"); config=new Config(); account=new Account { ApiAccount="removed-owner",Enabled=true }; config.Accounts.Add(account); Store.Save(config);
   legacySession=Path.Combine(Store.DataDir,"api-data",".credential.json"); Directory.CreateDirectory(Path.GetDirectoryName(legacySession)); File.WriteAllText(legacySession,"{broken-private-legacy");
   bool retainedUnknown=false; try { Store.RemoveAccount(config,account); } catch(AccountRemovalException exception) { retainedUnknown=exception.AccountRemoved; }
   Require(retainedUnknown && File.ReadAllText(legacySession)=="{broken-private-legacy" && Store.Read().Accounts.Count==0,"损坏缓存不擅自删除并明确账号已移除");
   Require(!File.ReadAllText(Store.FilePath("运行日志.txt")).Contains("broken-private-legacy"),"旧缓存清理诊断不记录缓存正文");
   Reset(root,"delete-shared-legacy"); config=new Config(); account=new Account { ApiAccount="shared-owner",Enabled=true }; config.Accounts.Add(account); config.Accounts.Add(new Account { ApiAccount="shared-owner" }); Store.Save(config);
   legacySession=Path.Combine(Store.DataDir,"api-data",".credential.json"); Directory.CreateDirectory(Path.GetDirectoryName(legacySession));
   string sharedSession="{\"account\":\"shared-owner\",\"token\":\"private-shared-session\"}"; File.WriteAllText(legacySession,sharedSession);
   Store.RemoveAccount(config,account); Require(File.ReadAllText(legacySession)==sharedSession && Store.Read().Accounts.Count==1,"仍有相同身份账号时保留共享旧缓存");
   Reset(root,"delete-retry"); config=new Config(); account=new Account { ApiAccount="retry-owner",ApiSecret="retry-private-cipher" }; config.Accounts.Add(account); Store.Save(config); Store.Record(account,Store.Now(),"success");
   historyPath=Path.Combine(Store.DataDir,"history",account.Id+".json"); session=Store.SessionDir(account); Directory.CreateDirectory(session); File.WriteAllText(Path.Combine(session,".credential.json"),"old-private-session");
   File.WriteAllText(Settings+".recover-11111111111111111111111111111111",File.ReadAllText(Settings)); File.WriteAllText(Settings+".bak.tmp",File.ReadAllText(Settings));
   using(var held=new FileStream(historyPath,FileMode.Open,FileAccess.Read,FileShare.None)) { try { Store.RemoveAccount(config,account); } catch(AccountRemovalException) {} }
   Require(!Directory.Exists(session),"历史清理失败不阻断其他密文清理");
   Require(!File.Exists(Settings+".recover-11111111111111111111111111111111") && !File.Exists(Settings+".bak.tmp"),"删除覆盖恢复与备份临时凭据副本");
   Require(File.Exists(Store.FilePath("cleanup.json")),"失败清理有持久待办");
   Store.SetTestRoot(Store.DataDir); Store.Read(); Require(!File.Exists(historyPath),"重启后自动重试已删除账号残留");
   Require(!File.ReadAllText(Store.FilePath("cleanup.json")).Contains("retry-owner") && !File.ReadAllText(Store.FilePath("cleanup.json")).Contains("retry-private-cipher"),"持久清理待办不写账号与密文");
   Reset(root,"readded-identity"); config=new Config(); account=new Account { ApiAccount="same-retry-owner" }; config.Accounts.Add(account); Store.Save(config); session=Store.SessionDir(account); Directory.CreateDirectory(session); string credential=Path.Combine(session,".credential.json"); File.WriteAllText(credential,"old-session");
   using(var held=new FileStream(credential,FileMode.Open,FileAccess.Read,FileShare.None)) { try { Store.RemoveAccount(config,account); } catch(AccountRemovalException) {} }
   var replacement=new Account { ApiAccount="same-retry-owner" }; config.Accounts.Add(replacement); Store.Save(config); File.WriteAllText(credential,"new-session"); Store.SetTestRoot(Store.DataDir); Store.Read();
   Require(File.ReadAllText(credential)=="new-session","同身份重加后旧清理任务不误删新会话");
   Reset(root,"independent-retention"); account=new Account(); Store.Record(account,Store.Now(),"success"); historyPath=Path.Combine(Store.DataDir,"history",account.Id+".json");
   File.WriteAllText(historyPath+".bak","{\"2024-02-28\":\"failed\",\"2024-02-29\":\"success\"}");
   File.WriteAllText(historyPath+".corrupt-00000001","broken"); File.SetLastWriteTimeUtc(historyPath+".corrupt-00000001",new DateTime(2024,2,28).AddHours(-8));
   File.WriteAllText(historyPath+".corrupt-00000002","broken"); File.SetLastWriteTimeUtc(historyPath+".corrupt-00000002",new DateTime(2024,2,29).AddHours(-8));
   Store.MaintainLog(); Require(!File.ReadAllText(historyPath+".bak").Contains("2024-02-28") && File.ReadAllText(historyPath+".bak").Contains("2024-02-29"),"主历史未过期时仍独立清理备份边界");
   Require(!File.Exists(historyPath+".corrupt-00000001") && File.Exists(historyPath+".corrupt-00000002"),"无法解析副本按四年边界独立清理");
   Reset(root,"maintenance-backoff"); Directory.CreateDirectory(Path.Combine(Store.DataDir,"history")); File.WriteAllText(Path.Combine(Store.DataDir,"history",new Account().Id+".json"),"{broken"); Store.MaintainLog();
   log=Store.FilePath("运行日志.txt"); string before=File.ReadAllText(log); Store.MaintainLog(); Require(File.ReadAllText(log)==before,"坏历史不会秒级反复维护日志或追加诊断");
   Require(!Store.SafeError(new IOException()).Contains("导出诊断") && Store.SafeError(new System.Security.Cryptography.CryptographicException()).Contains("重新保存密码"),"错误提示指向现有日志且解密失败引导重存密码");
   Reset(root,"preserve-removal-intents"); config=new Config(); account=new Account { ApiAccount="intent-owner" }; config.Accounts.Add(account); Store.Save(config); session=Store.SessionDir(account); Directory.CreateDirectory(session);
   string oldIntent="{\"date\":\"2028-02-29\",\"status\":\"pending\"}"; File.WriteAllText(Path.Combine(session,"submission.json"),oldIntent); credential=Path.Combine(session,".credential.json"); File.WriteAllText(credential,"private-credential");
   using(var held=new FileStream(Path.Combine(session,"submission.json"),FileMode.Open,FileAccess.Read,FileShare.Read)) {
    try { Store.RemoveAccount(config,account); } catch(AccountRemovalException) {}
    Store.SetTestRoot(Store.DataDir); Store.Read();
    string intents=Path.Combine(Store.DataDir,"api-intents",Path.GetFileName(session));
    Require(Directory.GetFiles(intents,"legacy-*.json").Length==1,"清理失败重试不会复制多个旧提交账本");
    Require(File.ReadAllText(Directory.GetFiles(intents,"legacy-*.json")[0])==oldIntent,"删除账号先保护未决账本原文");
   }
   Store.SetTestRoot(Store.DataDir); Store.Read(); Require(!Directory.Exists(session),"账本保护后后续清理仍可完成");
   Reset(root,"precommit-intent"); config=new Config(); account=new Account { ApiAccount="still-active" }; config.Accounts.Add(account); Store.Save(config); session=Store.SessionDir(account); Directory.CreateDirectory(session); credential=Path.Combine(session,".credential.json"); File.WriteAllText(credential,"keep-active-session");
   using(var held=new FileStream(Settings,FileMode.Open,FileAccess.Read,FileShare.Read)) { try { Store.RemoveAccount(config,account); } catch(AccountRemovalException) {} }
   Store.SetTestRoot(Store.DataDir); Require(Store.Read().Accounts.Count==1 && File.Exists(credential),"删除提交失败的待办不会清理仍有效账号");
   Reset(root,"cleanup-neighbors"); config=new Config(); account=new Account { ApiAccount="neighbor-owner",ApiSecret="neighbor-cipher" }; config.Accounts.Add(account); Store.Save(config); Store.Record(account,Store.Now(),"success");
   historyPath=Path.Combine(Store.DataDir,"history",account.Id+".json");
   string historyNote=historyPath+".notes",settingsNote=Settings+".notes",unknownRecovery=Store.FilePath(".recover-22222222222222222222222222222222"),foreignRecovery=Store.FilePath(".recover-33333333333333333333333333333333"),ownedRecovery=Store.FilePath(".recover-44444444444444444444444444444444");
   string neighborText="{\"2020-01-01\":\"success\"}";
   File.WriteAllText(historyNote,neighborText); File.WriteAllText(settingsNote,"my notes"); File.WriteAllText(Settings+".corrupt-not-generated","my corrupt notes"); File.WriteAllText(unknownRecovery,"unattributed recovery notes");
   var foreignConfig=new Config(); foreignConfig.Accounts.Add(new Account { ApiAccount="foreign-recovery-owner" }); string foreignRecoveryText=Store.Json.Serialize(foreignConfig); File.WriteAllText(foreignRecovery,foreignRecoveryText); File.WriteAllText(ownedRecovery,Store.Json.Serialize(config));
   string ownedHistoryRecovery=historyPath+".recover-55555555555555555555555555555555"; File.WriteAllText(ownedHistoryRecovery,neighborText);
   string malformedHistoryRecovery=historyPath+".recover-not-generated"; File.WriteAllText(malformedHistoryRecovery,"my history recovery notes");
   Store.RemoveAccount(config,account);
   Require(File.ReadAllText(settingsNote)=="my notes" && File.ReadAllText(historyNote)==neighborText,"删除不改同名前缀的用户备注文件");
   Require(File.ReadAllText(Settings+".corrupt-not-generated")=="my corrupt notes" && File.ReadAllText(malformedHistoryRecovery)=="my history recovery notes","非程序生成的恢复与损坏副本名不清理");
   Require(File.ReadAllText(unknownRecovery)=="unattributed recovery notes" && File.ReadAllText(foreignRecovery)==foreignRecoveryText,"旧匿名恢复文件未知或其他账号归属时保留");
   Require(!File.Exists(ownedRecovery) && !File.Exists(ownedHistoryRecovery),"可确认已删账号归属的实际格式恢复副本会清理");
   Store.MaintainLog(); Require(File.ReadAllText(historyNote)==neighborText,"历史维护不改同名前缀的用户文件");
   Reset(root,"maintenance-no-settings-read"); config=new Config(); Store.Save(config);
   using(var held=new FileStream(Settings,FileMode.Open,FileAccess.Read,FileShare.None)) { Store.MaintainLog(); Store.Clock=delegate { return new DateTime(2028,2,29,22,0,1); }; Store.MaintainLog(); Store.Log("maintenance-probe"); }
   log=Store.FilePath("运行日志.txt"); string probeLog=File.ReadAllText(log);
   Require(probeLog.Contains("maintenance-probe") && !probeLog.Contains("存储读取失败") && !probeLog.Contains("待办清理暂不可用"),"无删除待办时每秒维护和日志写入不读取全量配置");
   Console.WriteLine("AccountStoreTests: "+checks+" 项检查通过；全部数据位于临时根目录。");
  } finally { Store.SetTestRoot(null); Store.Clock=null; if(temporaryRoot==null) Directory.Delete(root,true); }
 }
}
}
