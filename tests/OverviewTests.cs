using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace FzuAttendance {
internal static class OverviewTests {
 static void Check(bool value,string reason){if(!value)throw new Exception("概览："+reason);}
 static void Rejected(Action action,string reason){try{action();}catch{return;}Check(false,reason);}
 static string PlanText(StackPanel rows){
  var grid=(Grid)((Border)rows.Children[0]).Child;
  return ((TextBlock)((StackPanel)grid.Children[3]).Children[1]).Text;
 }
 static void LayoutConflict(AccountBackup backup,Config c){
  var original=AccountGroups.Load();
  var pending=backup.Restore(c,original,false);
  var other=AccountGroups.Load();
  other.For(c.Accounts[0].Id).Group="外部编辑";other.Save(c.Accounts);
  Rejected(()=>pending.Layout.Save(pending.Staged.Accounts),"只补缺失账号覆盖了外部分组");
  Rejected(()=>original.Copy().Save(c.Accounts),"旧分组快照覆盖了外部修改");
  Check(AccountGroups.Load().For(c.Accounts[0].Id).Group=="外部编辑","外部编辑未保留");
  var prior=AccountGroups.Load();string path=Store.FilePath("account-groups.dat");
  var bytes=File.ReadAllBytes(path);
  try{
   File.WriteAllText(path,"corrupt");
   Rejected(()=>prior.Save(c.Accounts),"外部分组不可读仍覆盖");
   Rejected(()=>new AccountGroups().Save(c.Accounts),"无快照时覆盖了未知分组文件");
   Check(File.ReadAllText(path)=="corrupt","不可读取的分组未保留");
  }finally{File.WriteAllBytes(path,bytes);}
 }
 internal static void Run(string root){
  Store.SetTestRoot(root);
  var previous=Store.Clock;
  Store.Clock=()=>new DateTime(2026,12,26,21,30,0);
  try{
   var device=new Config{Campuses=new CampusPositions{Qishan="119.196,26.06",Tongpan="119.26,26.109"}};
   var source=new Config{Accounts=new List<Account>{
    new Account{ApiAccount="demo-one",Campus="tongpan",FixedPosition=Account.TongpanPosition},
    new Account{ApiAccount="demo-two",Campus="",FixedPosition="119.26,26.109"}
   }};
   var campusBackup=AccountBackup.Decode(AccountBackup.Encode(source,new AccountGroups()));
   var added=campusBackup.Restore(device,new AccountGroups(),false).Staged.Accounts;
   Check(added[0].Campus=="tongpan"&&added[0].FixedPosition==device.Campuses.Tongpan&&!added[0].Enabled&&
    added[1].Campus==""&&added[1].FixedPosition=="119.26,26.109","恢复新账号使用本机校区预设，保留相同位置的独立自定义账号");
   campusBackup.Entries[0].Campus=null;campusBackup.Entries[0].Position="119.2620,26.106";
   Check(campusBackup.Restore(new Config(),new AccountGroups(),false).Staged.Accounts[0].FixedPosition=="119.258305,26.108684","旧备份中的铜盘预设同步迁移");
   campusBackup.Entries[0].Position="119.2583050, 26.1086840";
   var customEntry=campusBackup.Restore(device,new AccountGroups(),false).Staged.Accounts[0];
   Check(customEntry.Campus==""&&customEntry.FixedPosition=="119.2583050, 26.1086840","旧备份里碰巧与新默认位置相同的自定义值不能自动归属校区");
   var a=new Account{Label="测试甲",ApiAccount="fictional-alpha",ApiSecret=ApiBackend.Protect("fixture"),Enabled=true};
   var b=new Account{ApiAccount="fictional-beta",Time="22:30"};
   a.Plans["2026-12-26"]="skip";
   var c=new Config{Accounts=new List<Account>{a,b},SelectedId=b.Id,Cloud=new CloudBinding{ProtectedToken="do-not-back-up",ShareLabels=true}};
   Store.Save(c);
   var layout=new AccountGroups();
   layout.For(a.Id).Group="示例组";layout.For(a.Id).Color="#7744CC";
   layout.For(b.Id).Pinned=true;
   layout.Move(c.Accounts,b.Id,a.Id);
   Check(layout.For(b.Id).Order<layout.For(a.Id).Order&&c.Accounts[0]==a,"拖动改变了账号存储顺序");
   layout.Save(c.Accounts);
   Check(AccountGroups.Load().For(a.Id).Group=="示例组","分组未保留");
   var data=AccountBackup.Encode(c,layout);
   Check(!Encoding.UTF8.GetString(data).Contains(a.ApiAccount),"账号未加密");
   var backup=AccountBackup.Decode(data);
   Check(!Store.Json.Serialize(backup).Contains("do-not-back-up"),"备份包含设备密钥");
   data[data.Length/2]^=1;
   Rejected(()=>AccountBackup.Decode(data),"接受了损坏的备份");
   string file=Store.FilePath("test.fzubak");
   AccountBackup.Write(file,AccountBackup.Encode(c,layout));
   Rejected(()=>AccountBackup.Write(file,data),"覆盖了已有备份");
   Check(AccountBackup.Read(file).Entries.Count==2,"原备份不可读取");
   var guarded=new Config{Accounts=new List<Account>{new Account{ApiAccount="fictional-guard",HeldDates=new[]{"2026-12-31"}}}};
   string guardedId=guarded.Accounts[0].Id;
   Rejected(()=>new AccountChanges(guarded).Batch(new[]{guardedId},null,true),"批量启用了尚未确认的限日期账号");
   var restricted=AccountBackup.Decode(AccountBackup.Encode(guarded,new AccountGroups()));
   var restoredGuard=restricted.Restore(new Config(),new AccountGroups(),false).Staged.Accounts.Single();
   Check(restoredGuard.HeldDates.Single()=="2026-12-31"&&!restoredGuard.Enabled,"丢失限日期保护");
   var daily=new Config{Accounts=new List<Account>{new Account{ApiAccount="fictional-guard",Time="21:30",Enabled=true}}};
   Check(restricted.Restore(daily,new AccountGroups(),true).Staged.Accounts[0].Time=="21:30","限日期备份覆盖了现有每日计划");
   guarded.Accounts[0].HeldDates=null;
   guarded.Cloud=new CloudBinding{Revision=4};
   Check(AccountBackup.Decode(AccountBackup.Encode(guarded,new AccountGroups())).Entries[0].HeldDates.Length==0,"旧版云端未知范围误作每日");
   guarded.Cloud.Scope=new Dictionary<string,string[]>{{guardedId,new[]{"2026-12-28"}}};
   Check(AccountBackup.Decode(AccountBackup.Encode(guarded,new AccountGroups())).Entries[0].HeldDates.Single()=="2026-12-28","丢失绑定中的限日期");
   var oldA=a.Id;
   var existing=new Account{Label="保留",ApiAccount="FICTIONAL-ALPHA",ApiSecret=ApiBackend.Protect("preserve"),Time="21:55",FixedPosition="1,2"};
   var onlyHere=new Account{Label="本机",ApiAccount="fictional-local",Enabled=true};
   c.Accounts=new List<Account>{existing,onlyHere};c.SelectedId=onlyHere.Id;
   Store.Save(c);Store.Record(existing,Store.Now(),"success");
   var path=Store.FilePath("settings.json");
   File.WriteAllText(path,File.ReadAllText(path).Replace("\"Accounts\":","\"RootFuture\":7,\"Accounts\":").Replace("\"Label\":\"保留\"","\"RowFuture\":8,\"Label\":\"保留\""));
   LayoutConflict(backup,c);
   var restore=backup.Restore(c,new AccountGroups(),true);
   Check(restore.Added==1&&restore.Matched==1&&existing.Time=="21:55"&&c.Accounts.Count==2,"预览提前修改已有账号");
   Check(backup.Restore(c,new AccountGroups(),false).Staged.Accounts[0].Time=="21:55","仅补缺模式改动了现有计划");
   restore.Commit(c);
   var saved=Store.Read();
   Check(c.Accounts[0]==existing&&c.Accounts[1]==onlyHere&&c.Accounts[2].Id!=b.Id&&c.Accounts[0].Id!=oldA&&c.SelectedId==onlyHere.Id,"覆盖了已有对象、选择或复用了旧身份");
   Check(!existing.Enabled&&existing.Time==a.Time&&existing.Plans["2026-12-26"]=="skip"&&existing.FixedPosition=="1,2"&&existing.Label=="保留"&&ApiBackend.Password(existing)=="preserve","恢复计划改变了凭据、开关、位置或备注");
   Check(!saved.Accounts[2].Enabled&&saved.Cloud.ProtectedToken=="do-not-back-up"&&saved.Cloud.ShareLabels==true&&Store.History(existing).ContainsValue("success"),"恢复改变了设备绑定、隐私、历史或新账号开关");
   Check(restore.Layout.For(existing.Id).Group=="示例组"&&restore.Layout.For(c.Accounts[2].Id).Pinned,"未重映射分组或置顶");
   Check(File.ReadAllText(path).Contains("RowFuture")&&File.ReadAllText(path).Contains("RootFuture"),"丢失未知字段");
   var stale=new AccountChanges(c);
   stale.Batch(new[]{onlyHere.Id},"22:06",false);
   saved.Accounts[0].Time="23:59";Store.Save(saved);
   Rejected(()=>stale.Commit(c),"覆盖了外部变更");
   Check(onlyHere.Enabled&&Store.Read().Accounts[0].Time=="23:59","失败后内存或磁盘发生变化");
   Store.Save(c);
   Rejected(()=>new AccountChanges(c).Batch(new[]{onlyHere.Id},"20:59",null),"接受了过早时间");
   Rejected(()=>new AccountChanges(c).Batch(new[]{onlyHere.Id,b.Id},null,false),"静默忽略消失的账号");
   var view=new Dashboard(c);
   try{
    view.Find<TabControl>("MainTabs").SelectedItem=view.Find<TabItem>("OverviewTab");
    int triggers=0;
    view.AccountSaved=delegate{triggers++;};
    var oldBackup=AccountBackup.Decode(AccountBackup.Encode(c,AccountGroups.Load()));
    var archived=oldBackup.Entries.Single(item=>item.Login==onlyHere.ApiAccount);
    archived.Time="21:02";
    onlyHere.Plans["2026-12-26"]="skip";
    var snapshot=oldBackup.Restore(c,AccountGroups.Load(),true);
    string effect=view.RestoreImpact(snapshot,Store.Now());
    Check(effect.Contains("取消今日跳过")&&effect.Contains("21:02")&&effect.Contains("可能立即自动签到")&&!effect.Contains(onlyHere.ApiAccount),"移除今日 skip 未提示影响或泄露账号");
    Check(!view.RestoreImpact(snapshot,Store.Now().AddHours(-1)).Contains("可能立即自动签到"),"未到执行时间误报立即签到");
    c.AutomationEnabled=false;
    Check(!view.RestoreImpact(snapshot,Store.Now()).Contains("可能立即自动签到"),"总开关已暂停误报立即签到");
    c.AutomationEnabled=true;onlyHere.Plans.Clear();onlyHere.Time="22:10";
    effect=view.RestoreImpact(oldBackup.Restore(c,AccountGroups.Load(),true),Store.Now());
    Check(effect.Contains("22:10")&&effect.Contains("21:02")&&effect.Contains("可能立即自动签到"),"提前至已过的时间未提示");
    Check(view.RestoreImpact(oldBackup.Restore(c,AccountGroups.Load(),false),Store.Now())=="","仅补缺仍提示已有账号执行");
    Check(triggers==0&&onlyHere.Time=="22:10","恢复预览改变了计划或触发回调");
    var currentTime=Store.Clock;
    try{
     Store.Clock=()=>new DateTime(2026,12,26,21,1,0);
     view.Ask=delegate{Store.Clock=currentTime;return MessageBoxResult.Yes;};
     Check(!view.ConfirmRestore(oldBackup.Restore(c,AccountGroups.Load(),true),"恢复")&&view.Find<TextBlock>("Feedback").Text.Contains("重新预览"),"确认框跨过签到时刻却未重验");
    }finally{Store.Clock=currentTime;}
    onlyHere.Time="21:05";
    view.Ask=delegate{onlyHere.Time="23:00";return MessageBoxResult.Yes;};
    view.BatchOverview(new[]{onlyHere.Id},"22:30",false);
    Check(onlyHere.Time=="23:00"&&onlyHere.Enabled,"确认框关闭后未重查");
    onlyHere.Time="21:05";
    view.Ask=delegate{return MessageBoxResult.No;};
    view.BatchOverview(new[]{onlyHere.Id},"22:30",false);
    Check(onlyHere.Enabled,"取消仍保存");
    view.Ask=delegate{return MessageBoxResult.Yes;};
    view.BatchOverview(new[]{existing.Id,onlyHere.Id},"22:30",false);
    Check(!onlyHere.Enabled&&existing.Time=="22:30"&&existing.Plans.Count==1&&!Store.Read().Accounts[1].Enabled,"批量默认时间破坏了指定日期或写入不完整");
    Check(triggers==0,"批量修改触发额外调度");
    string removal=view.RemovalSummary(existing);
    Check(removal.Contains("保留")&&!removal.Contains(existing.ApiAccount)&&!removal.Contains(existing.ApiSecret),"删除提示缺失对象或泄露凭据");
    view.ReadActivity=account=>account==existing?new ActivityInfo{CrossDay=true,NeedsAttention=true,Code="SUBMITTED",Text="跨日返回 · 待核对"}:
     account==onlyHere?new ActivityInfo{Login="验证通过 · 21:45:01",NextRetry="21:50:01"}:null;
    view.RefreshCalendar();
    var stats=view.Find<System.Windows.Controls.Primitives.UniformGrid>("OverviewStats");
    Check(System.Windows.Automation.AutomationProperties.GetName(stats.Children[1]).Contains("1 个"),"跨日警告被月历成功掩盖");
    Check(System.Windows.Automation.AutomationProperties.GetName(stats.Children[2]).Contains("0 个"),"只有登录记录却算作成功");
    var rows=view.Find<StackPanel>("OverviewRows");
    ((Button)stats.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(rows.Children.Count==1,"统计无法筛选");
    ((Button)stats.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(rows.Children.Count==3,"概览缺少旧账号");
    view.Find<TextBox>("OverviewSearch").Text="保留";
    Check(rows.Children.Count==1,"概览检索失效");
    var select=view.Find<CheckBox>("OverviewAll");select.IsChecked=true;
    select.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    Check(view.Find<Border>("OverviewBatch").Visibility==Visibility.Visible,"选择后未提供批量操作");
    view.Find<TextBox>("OverviewGroupName").Text="新分组";
    view.Find<Button>("OverviewSetGroup").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var color=view.Find<ComboBox>("OverviewColor");
    color.ApplyTemplate();
    var editor=color.Template.FindName("PART_EditableTextBox",color) as TextBox;
    Check(editor!=null&&editor.Visibility==Visibility.Visible&&editor.MinHeight<32,"颜色编辑框须适配紧凑工具栏");
    color.SelectedIndex=1;
    Check(color.Text=="海蓝"&&editor.Text=="海蓝"&&color.ItemTemplate!=null,"带色样的选项仍显示原有颜色名");
    view.Find<Button>("OverviewSetColor").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(AccountGroups.Load().For(existing.Id).Color=="#3475D0","色样和保存值一致");
    editor.Text="#2266AA";
    Check(color.Text=="#2266AA","手输颜色同步至下拉框");
    view.Find<Button>("OverviewSetColor").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var savedLayout=AccountGroups.Load();
    Check(savedLayout.For(existing.Id).Group=="新分组"&&savedLayout.For(existing.Id).Color=="#2266AA"&&savedLayout.For(onlyHere.Id).Group=="","筛选内全选误改隐藏账号或自定义颜色未保存");
    view.Find<TextBox>("OverviewSearch").Clear();
    Check(view.Find<Border>("OverviewBatch").Visibility==Visibility.Collapsed,"切换筛选后残留隐藏选择");
    view.Find<ComboBox>("OverviewGroup").SelectedItem="新分组";
    Check(rows.Children.Count==1,"分组筛选失效");
    Check(c.Accounts.SequenceEqual(new[]{existing,onlyHere,c.Accounts[2]}),"显示操作改变了调度顺序");
    view.PauseReason=()=>"请先处理计划冲突";
    view.RefreshCalendar();
    Check(view.Find<TextBlock>("OverviewNoticeText").Text.Contains("计划冲突"),"未显示全局暂停原因");
    view.PauseReason=()=>"";
    c.Cloud.Scope=new Dictionary<string,string[]>{{existing.Id,new[]{"2027-01-09","2026-12-30","2026-12-28"}}};
    existing.Plans["2026-12-28"]="skip";existing.Plans["2026-12-30"]="22:07";
    view.RefreshCalendar();
    string planned=PlanText(rows);
    Check(planned.Contains("12/30")&&planned.Contains("22:07"),"未显示最近可执行的指定日期和时间");
    c.AutomationEnabled=false;view.RefreshCalendar();
    Check(!PlanText(rows).Contains("下次")&&PlanText(rows).Contains("暂停"),"总暂停仍显示未来签到");
    c.AutomationEnabled=true;view.PauseReason=()=>"计划冲突";view.RefreshCalendar();
    Check(!PlanText(rows).Contains("下次"),"同步阻塞仍承诺未来签到");
    view.PauseReason=()=>"";
    existing.Enabled=true;view.RefreshCalendar();
    Check(PlanText(rows).Contains("等待云端确认")&&!PlanText(rows).Contains("下次"),"开关与投影不符仍显示未来签到");
    existing.Enabled=false;
    c.Cloud.Revision=1;c.Cloud.PendingRevision=1;view.RefreshCalendar();
    Check(PlanText(rows).Contains("等待云端确认")&&!PlanText(rows).Contains("下次"),"本地开关改动待同步却沿用旧范围");
    c.Cloud.PendingRevision=0;view.RefreshCalendar();
    Check(PlanText(rows).Contains("等待云端确认")&&!PlanText(rows).Contains("下次"),"本机计划和已确认摘要不同仍显示下次执行");
    string preview="";
    view.Ask=(text,buttons)=>{preview=text;return MessageBoxResult.No;};
    view.BatchOverview(new[]{existing.Id,onlyHere.Id},null,true);
    Check(preview.Contains("1 个账号将取消指定日期限制")&&preview.Contains("改为每天")&&preview.Contains("云端修改"),"未预告指定日期改为每日");
    view.BatchOverview(new[]{existing.Id},null,false);
    Check(!preview.Contains("取消指定日期限制"),"未改开关也提示丢失限制");
    existing.Enabled=true;
    view.BatchOverview(new[]{existing.Id},null,false);
    Check(preview.Contains("完全暂停"),"未提示彻底关闭限日期计划");
    Store.Save(c);
    view.Ask=delegate{return MessageBoxResult.Yes;};
    view.BatchOverview(new[]{existing.Id},null,false);
    Check(!existing.Enabled&&PlanText(rows).Contains("等待云端确认")&&view.Find<TextBlock>("Feedback").Text.Contains("等待云端确认"),"取消日期限制后未提示等待确认");
    Check(triggers==0,"范围提示触发签到");
   }finally{view.Close();}
   var empty=new Config();
   Store.SetTestRoot(Path.Combine(root,"empty"));
   backup.Restore(empty,new AccountGroups(),false).Commit(empty);
   Check(empty.Accounts.Count==2&&empty.Accounts.All(account=>!account.Enabled)&&ApiBackend.Password(empty.Accounts[0])=="fixture"&&Store.Read().SelectedId==empty.Accounts[0].Id,"空配置首次恢复失败");
  }finally{Store.Clock=previous;}
 }
}
}
