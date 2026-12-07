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
 public static void Run() { Run(null); }
 public static void Run(string temporaryRoot) {
  checks=0; fixture=0;
  // Keep fixture paths short for .NET Framework's legacy 260-character limit.
  string root=temporaryRoot??Path.Combine(Path.GetTempPath(),"fs-"+Guid.NewGuid().ToString("N").Substring(0,8));
  Directory.CreateDirectory(root);
  try {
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
