using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace FzuAttendance {
internal partial class Dashboard : Window {
 enum Bucket { All, Attention, Done, Waiting, Skipped, Paused }
 static readonly string[] Buckets={"全部","需关注","签到正常","待签到","今日跳过","已暂停"};
 static readonly string[] Tints={"#2058BF","#B14429","#16784C","#315E9F","#68569A","#556781"};
 static readonly string[] Fills={"#E6EFFF","#FFEAE3","#DCF5E8","#E6EFFF","#F0EAFF","#E8EDF4"};
 static readonly string[] ColorNames={"默认","海蓝","青绿","紫罗兰","橙色","玫红"};
 static readonly string[] ColorValues={"","#3475D0","#148070","#7C58BA","#CD7225","#C13B73"};
 sealed class OverviewRow {
  internal Account Account;
  internal AccountVisual View;
  internal Bucket State;
  internal string Name,Tail,Result,Plan,Login,At,Cooldown;
  internal DateTime RetryAt;
 }
 AccountGroups groups;
 bool buildingOverview,groupsUnreadable;
 Bucket overviewFilter;
 readonly HashSet<string> picked=new HashSet<string>();
 readonly List<OverviewRow> visibleAccounts=new List<OverviewRow>();
 readonly List<CheckBox> overviewChecks=new List<CheckBox>();
 string lastOverview;
 internal Func<Account,ActivityInfo> ReadActivity=LocalActivity.Today;
 static Brush Ink(string color){return (Brush)new BrushConverter().ConvertFromString(color);}
 void SetupOverview(){
  try{groups=AccountGroups.Load();}catch{groups=new AccountGroups();groupsUnreadable=true;}
  Hook("OverviewAdd",AddAccount);
  Hook("OverviewBackup",BackupAccounts);
  Hook("OverviewRestore",RestoreAccounts);
  Hook("OverviewClear",delegate{SetPicked(false);});
  Hook("OverviewSetTime",delegate{BatchOverview(picked.ToArray(),Find<TextBox>("OverviewTime").Text.Trim(),null);});
  Hook("OverviewEnable",delegate{BatchOverview(picked.ToArray(),null,true);});
  Hook("OverviewDisable",delegate{BatchOverview(picked.ToArray(),null,false);});
  Hook("OverviewSetGroup",delegate{
   string name=Find<TextBox>("OverviewGroupName").Text.Trim();
   if(name.Any(Char.IsControl)||name=="全部分组"||name=="未分组"){RefreshStatus("请换一个分组名称。");return;}
   EditLayout(delegate(AccountGroups updated){foreach(string id in picked)updated.For(id).Group=name;});
  });
  var color=Find<ComboBox>("OverviewColor");
  color.ItemsSource=ColorNames.Select((name,i)=>new {Name=name,Swatch=ColorValues[i]==""?"Transparent":ColorValues[i]}).ToArray();
  color.SelectedIndex=0;
  Hook("OverviewSetColor",delegate{
   string value=color.Text.Trim();int index=Array.IndexOf(ColorNames,value);
   if(index>=0)value=ColorValues[index];
   else if(!Regex.IsMatch(value,@"\A#[a-fA-F0-9]{6}\z")){RefreshStatus("请选择颜色，或输入颜色值，例如 #3475D0。");return;}
   EditLayout(delegate(AccountGroups updated){foreach(string id in picked)updated.For(id).Color=value;});
  });
  foreach(string field in new[]{"Search","Time","GroupName"}){
   var box=Find<TextBox>("Overview"+field);
   var hint=Find<TextBlock>("Overview"+(field=="Search"?"":field=="GroupName"?"Group":field)+"Hint");
   box.TextChanged+=delegate{
    hint.Visibility=box.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    if(field=="Search")FilterOverview();
   };
  }
  Find<CheckBox>("OverviewAlerts").Click+=delegate{RefreshOverview();};
  Find<CheckBox>("OverviewAll").Click+=delegate{SetPicked(Find<CheckBox>("OverviewAll").IsChecked==true);};
  Find<ComboBox>("OverviewGroup").SelectionChanged+=delegate{if(!buildingOverview)FilterOverview();};
  for(int i=0;i<Buckets.Length;i++){
   int index=i;
   var button=new Button{Margin=new Thickness(3,0,3,0),Padding=new Thickness(1,6,1,6),ToolTip="筛选 · "+Buckets[i]};
   if(i==(int)Bucket.Done)button.ToolTip="含已提交但仍在处理、已有记录但日期待核对的账号。请查看每行的具体结果。";
   button.Click+=delegate{overviewFilter=(Bucket)index;FilterOverview();};
   Find<UniformGrid>("OverviewStats").Children.Add(button);
  }
 }
 void FilterOverview(){
  picked.Clear();lastOverview=null;
  Find<ScrollViewer>("OverviewScroll").ScrollToTop();
  RefreshOverview();
 }
 void SetPicked(bool value){
  picked.Clear();
  if(value)foreach(var row in visibleAccounts)picked.Add(row.Account.Id);
  foreach(var check in overviewChecks)check.IsChecked=value;
  UpdatePicked();
 }
 void UpdatePicked(){
  int count=visibleAccounts.Count;
  var all=Find<CheckBox>("OverviewAll");
  all.IsEnabled=count>0;all.IsChecked=count>0&&count==picked.Count;
  Find<TextBlock>("OverviewCount").Text="显示 "+count+" 个账号"+(picked.Count>0?"  ·  已选 "+picked.Count:"  ·  勾选后可批量修改");
  Find<Border>("OverviewBatch").Visibility=picked.Count>0?Visibility.Visible:Visibility.Collapsed;
 }
 OverviewRow Describe(Account a,int index,DateTime now,string day,bool blocked,bool pending){
  var row=new OverviewRow{Account=a,View=groups.For(a.Id),Name=AccountName(a,index),Tail=MaskedLogin(a)};
  string suffix;
  if(accountSuffixes.TryGetValue(a.Id,out suffix))row.Tail=suffix;
  ActivityInfo info=null;string history=null;bool failed=false;
  try{
   info=ReadActivity(a);
   var ledger=ReadHistory(a);
   if(ledger!=null)ledger.TryGetValue(day,out history);
  }catch{failed=true;}
  string[] dates=BackupEntry.Restrictions(config,a);
  bool review=BackupEntry.NeedsReview(config,a);
  string plan=dates!=null&&!dates.Contains(day)?null:Rules.PlanTime(a,now);
  bool skipped=plan==null,invalid=!skipped&&!Rules.ValidTime(plan);
  bool paused=blocked||!config.AutomationEnabled||!a.Enabled;
  row.Plan=(!a.Enabled?"已暂停":!config.AutomationEnabled?"全局暂停":skipped?"今日跳过":invalid?"时间无效":a.Plans.ContainsKey(day)?"指定时间":"自动签到");
  if(!paused&&!skipped&&dates!=null)row.Plan="限日期";
  if(blocked&&a.Enabled&&config.AutomationEnabled&&!skipped)row.Plan="暂缓执行";
  if(!skipped&&!invalid)row.Plan+="  "+plan;
  // 限日期账号今天未启用可能只是日期投影。云端尚未确认变更时，不把旧范围当成下次安排。
  bool scoped=dates!=null&&!review;
  bool awaiting=scoped&&CloudSync.ScopeUnconfirmed(config,a,day,pending);
  bool outsideScope=scoped&&!awaiting&&config.AutomationEnabled&&!blocked&&!dates.Contains(day);
  if(scoped&&!config.AutomationEnabled)row.Plan="全局暂停";
  else if(awaiting)row.Plan="等待云端确认";
  else if(scoped&&blocked)row.Plan="暂缓执行";
  if(outsideScope){
   row.Plan="今日未安排";
   foreach(string candidate in dates.Where(s=>String.CompareOrdinal(s,day)>0).OrderBy(s=>s,StringComparer.Ordinal)){
    DateTime date;
    if(!DateTime.TryParseExact(candidate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date))continue;
    string when=Rules.PlanTime(a,date);
    if(!Rules.ValidTime(when))continue;
    row.Plan="下次 "+date.ToString(date.Year==now.Year?"MM'/'dd":"yyyy'/'MM'/'dd",CultureInfo.InvariantCulture)+"  "+when;
    break;
   }
  }
  if(review)row.Plan=a.HeldDates==null?"日期范围未知":"暂停 · 待确认日期";
  row.At=info==null||info.Code=="RUNNING"?"":info.At;
  row.Login=info==null||String.IsNullOrEmpty(info.Login)?"暂无登录记录":info.Login;
  if(info!=null)row.RetryAt=info.RetryAt;
  row.Cooldown=info==null||String.IsNullOrEmpty(info.NextRetry)?"":"冷却至 "+info.NextRetry;
  bool running=info!=null&&info.Code=="RUNNING";
  // A separate login warning has its own line. It cannot change the
  // classification of an existing attendance receipt.
  bool warning=info!=null&&!info.Normal&&(info.NeedsAttention||info.CrossDay);
  if(warning){row.State=Bucket.Attention;row.Result=String.IsNullOrEmpty(info.Text)?"需重新登录":info.Text;}
  else if(failed||invalid){row.State=Bucket.Attention;row.Result=failed?"记录读取失败":"请核对时间";}
  else if(running){row.State=Bucket.Waiting;row.Result="正在签到";}
  else if(info!=null&&info.Normal){row.State=Bucket.Done;row.Result=info.Text;}
  else if(history=="success"){row.State=Bucket.Done;row.Result="月历记为成功";}
  else if(history!=null){row.State=Bucket.Attention;row.Result=history=="failed"?"月历记为失败":"结果待核对";}
  else if(review){row.State=Bucket.Attention;row.Result="请核对自动签到范围";}
  else if(awaiting&&config.AutomationEnabled){row.State=Bucket.Attention;row.Result="日期范围待确认";}
  else if(outsideScope){row.State=Bucket.Skipped;row.Result="限日期签到";}
  else if(paused){row.State=Bucket.Paused;row.Result="暂无签到记录";}
  else if(skipped){row.State=Bucket.Skipped;row.Result="暂无签到记录";}
  else{row.State=Bucket.Waiting;row.Result="暂无签到记录";}
  return row;
 }
 readonly List<Action<DateTime>> countdowns=new List<Action<DateTime>>();
 void UpdateCountdowns(DateTime now){
  if(Find<TabItem>("OverviewTab").IsSelected)foreach(var update in countdowns)update(now);
 }
 void RefreshOverview(){
  if(groups==null||buildingOverview||!Find<TabItem>("OverviewTab").IsSelected)return;
  buildingOverview=true;
  try{
   var now=Store.Now();string day=now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
   string pause=PauseReason==null?"":PauseReason();
   bool pending=CloudSync.PendingPlan(config);
   var all=config.Accounts.Select((a,i)=>Describe(a,i,now,day,!String.IsNullOrEmpty(pause),pending)).ToList();
   var group=Find<ComboBox>("OverviewGroup");
   var choices=new[]{"全部分组","未分组"}.Concat(all.Select(r=>r.View.Group).Where(s=>s!="").Distinct().OrderBy(s=>s)).ToArray();
   if(!choices.SequenceEqual(group.Items.Cast<string>())){
    string old=group.SelectedItem as string;
    group.ItemsSource=choices;group.SelectedIndex=Math.Max(0,Array.IndexOf(choices,old));
   }
   string chosen=group.SelectedItem as string;
   var subset=all.Where(r=>group.SelectedIndex<=0||(group.SelectedIndex==1?r.View.Group=="":r.View.Group==chosen));
   string query=Find<TextBox>("OverviewSearch").Text.Trim();
   var filtered=subset.Where(r=>query.Length==0||r.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0||
     (r.Account.ApiAccount??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToList();
   bool prioritize=Find<CheckBox>("OverviewAlerts").IsChecked==true;
   var notices=new List<string>();
   if(!config.AutomationEnabled)notices.Add("全部自动签到已暂停，请在托盘菜单恢复。");
   if(!String.IsNullOrEmpty(pause))notices.Add(SafeLog(pause));
   if(groupsUnreadable)notices.Add("无法读取分组，原文件已保留。");
   var notice=Find<TextBlock>("OverviewNoticeText");
   notice.ToolTip=notice.Text=String.Join(" ",notices);
   Find<Border>("OverviewNotice").Visibility=notices.Count>0?Visibility.Visible:Visibility.Collapsed;
   Find<Button>("OverviewBackup").IsEnabled=all.Count>0&&!groupsUnreadable;
   // 避免计时器无变化地替换控件，保留焦点和拖动中的鼠标捕获。
   var signature=Store.Json.Serialize(new{overviewFilter,prioritize,Rows=filtered.Select(r=>new{
    r.Account.Id,r.Name,r.Tail,r.View,r.State,r.Result,r.Plan,r.Login,r.At,r.Cooldown
   }).ToArray()});
   if(signature==lastOverview)return;
   lastOverview=signature;
   var stats=Find<UniformGrid>("OverviewStats");
   for(int i=0;i<Buckets.Length;i++){
    int n=i==0?filtered.Count:filtered.Count(r=>(int)r.State==i);
    var tile=(Button)stats.Children[i];bool active=(int)overviewFilter==i;
    var content=new StackPanel();
    content.Children.Add(new TextBlock{Text=n.ToString(),FontSize=21,FontWeight=FontWeights.SemiBold,Foreground=Ink(Tints[i]),TextAlignment=TextAlignment.Center});
    content.Children.Add(new TextBlock{Text=Buckets[i],FontSize=12,Foreground=Ink(Tints[i]),TextAlignment=TextAlignment.Center});
    tile.Background=active?Ink(Fills[i]):Brushes.White;tile.BorderBrush=Ink(active?Tints[i]:"#DDE4EE");
    tile.Content=content;AutomationProperties.SetName(tile,Buckets[i]+" "+n+" 个账号"+(active?"，当前筛选":""));
   }
   visibleAccounts.Clear();overviewChecks.Clear();
   visibleAccounts.AddRange(filtered.Where(r=>overviewFilter==Bucket.All||overviewFilter==r.State)
    .OrderByDescending(r=>prioritize&&r.State==Bucket.Attention).ThenByDescending(r=>r.View.Pinned).ThenBy(r=>r.View.Order));
   picked.IntersectWith(visibleAccounts.Select(r=>r.Account.Id));
   var rows=Find<StackPanel>("OverviewRows");rows.Children.Clear();countdowns.Clear();
   foreach(var row in visibleAccounts)rows.Children.Add(OverviewCard(row));
   if(visibleAccounts.Count==0){
    var message=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,25,0,0)};
    bool first=all.Count==0;
    message.Children.Add(new TextBlock{Text=first?"还没有账号":"没有符合条件的账号",FontSize=17,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Center});
    message.Children.Add(new TextBlock{Text=first?"新增一个账号，或从这台电脑上的加密备份恢复。":"试试其他分组、状态或关键词。",Margin=new Thickness(0,8,0,10),FontSize=13,Foreground=Ink("#566E89")});
    if(!first){
     var clear=new Button{Content="清除筛选",Padding=new Thickness(8,5,8,5),HorizontalAlignment=HorizontalAlignment.Center};
     clear.Click+=delegate{overviewFilter=Bucket.All;group.SelectedIndex=0;Find<TextBox>("OverviewSearch").Clear();FilterOverview();};
     message.Children.Add(clear);
    }
    rows.Children.Add(message);
   }
   UpdatePicked();
  }finally{buildingOverview=false;}
 }
 static TextBlock RowText(string text,string color,double size,bool bold=false){
  return new TextBlock{Text=text,ToolTip=text,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=size,
    Foreground=Ink(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,LineHeight=20};
 }
 Border OverviewCard(OverviewRow row){
  var a=row.Account;var view=row.View;
  var grid=new Grid();
  foreach(double width in new double[]{23,24,0,-1,46,30})
   grid.ColumnDefinitions.Add(new ColumnDefinition{Width=width>0?new GridLength(width):new GridLength(width==0?1:1.12,GridUnitType.Star)});
  var card=new Border{Child=grid,Background=Brushes.White,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),
   Margin=new Thickness(0,0,0,6),Padding=new Thickness(4,7,7,7),BorderBrush=Ink("#DEE5EF")};
  string id=a.Id,who=row.Name+" "+row.Tail;
  var grip=new TextBlock{Text="⠿",FontFamily=new FontFamily("Segoe UI Symbol"),FontSize=17,
   Foreground=Ink("#667F9D"),VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center,Cursor=Cursors.SizeNS,
   Padding=new Thickness(1,10,1,10),Focusable=true,ToolTip="拖动或按上下方向键排序，异常和置顶优先"};
  AutomationProperties.SetName(grip,"调整 "+who+" 的位置，按上下方向键");
  grid.Children.Add(grip);EnableMove(grip,row,card);
  var check=new CheckBox{VerticalAlignment=VerticalAlignment.Center,IsChecked=picked.Contains(id)};
  AutomationProperties.SetName(check,"选择 "+who);
  check.Click+=delegate{if(check.IsChecked==true)picked.Add(id);else picked.Remove(id);UpdatePicked();};
  overviewChecks.Add(check);
  Grid.SetColumn(check,1);grid.Children.Add(check);
  var title=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  title.Children.Add(RowText(row.Name,"#203A5B",14,true));
  title.Children.Add(RowText(String.Join("  ·  ",new[]{row.Tail,view.Group}.Where(s=>s!="")),"#536883",12));
  title.Children.Add(RowText(row.Login,row.Login.StartsWith("需登录",StringComparison.Ordinal)?Tints[(int)Bucket.Attention]:"#536883",12));
  var mark=new Border{Child=title,Padding=new Thickness(8,0,0,0),Margin=new Thickness(0,0,8,0),
   BorderThickness=new Thickness(3,0,0,0),BorderBrush=Ink(view.Color==""?"#C0D1E9":view.Color)};
  Grid.SetColumn(mark,2);grid.Children.Add(mark);
  var status=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
  status.Children.Add(RowText(row.Result,Tints[(int)row.State],13,true));
  status.Children.Add(RowText(row.Plan,"#344E70",12));
  string times=String.Join("  ",new[]{row.At==""?"":"最近 "+row.At,row.Cooldown}.Where(s=>s!=""));
  if(times!=""){
   var time=RowText(times,row.Cooldown==""?"#5B728E":"#96540C",12);
   time.TextWrapping=TextWrapping.Wrap;status.Children.Add(time);
   if(row.Cooldown!=""&&row.RetryAt>Store.Now()){
    var until=row.RetryAt;
    Action<DateTime> refresh=now=>time.Text=until>now?times+" · 剩余 "+ActivityInfo.Remaining(until,now):
     (row.At==""?"冷却结束":"最近 "+row.At);
    countdowns.Add(refresh);refresh(Store.Now());
   }
  }
  Grid.SetColumn(status,3);grid.Children.Add(status);
  var actions=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  foreach(string page in new[]{"设置","月历"}){
   var open=new Button{Content=page,FontSize=12,Padding=new Thickness(5,3,5,3),Margin=new Thickness(0,1,0,1)};
   AutomationProperties.SetName(open,who+" 的"+page);
   open.Click+=delegate{
    if(!config.Accounts.Any(item=>item.Id==id))return;
    SelectAccount(id);
    if(Selected!=null&&Selected.Id==id)Find<TabControl>("MainTabs").SelectedItem=Find<TabItem>(page=="设置"?"SettingsTab":"CalendarTab");
   };
   actions.Children.Add(open);
  }
  Grid.SetColumn(actions,4);grid.Children.Add(actions);
  var pin=new Button{Content=view.Pinned?"★":"☆",BorderThickness=new Thickness(0),FontSize=18,
   Foreground=Ink(view.Pinned?"#A96200":"#647B9A"),Padding=new Thickness(0),Height=30,
   VerticalAlignment=VerticalAlignment.Center,ToolTip=view.Pinned?"取消置顶":"置顶"};
  pin.Click+=delegate{EditLayout(delegate(AccountGroups updated){updated.For(id).Pinned=!view.Pinned;});};
  AutomationProperties.SetName(pin,pin.ToolTip+" "+who);
  Grid.SetColumn(pin,5);grid.Children.Add(pin);
  return card;
 }
 void EnableMove(TextBlock grip,OverviewRow row,Border card){
  var list=Find<StackPanel>("OverviewRows");
  Action<int> move=delegate(int index){
   if(index<0||index>=visibleAccounts.Count||!visibleAccounts.Contains(row))return;
   var other=visibleAccounts[index];
   if(row==other)return;
   if(row.View.Pinned!=other.View.Pinned||
     (Find<CheckBox>("OverviewAlerts").IsChecked==true&&(row.State==Bucket.Attention)!=(other.State==Bucket.Attention))){
    RefreshStatus("请在相同置顶状态内排序，或先关闭异常置顶。");return;
   }
   EditLayout(delegate(AccountGroups updated){updated.Move(config.Accounts,row.Account.Id,other.Account.Id);});
   int target=visibleAccounts.FindIndex(r=>r.Account.Id==row.Account.Id);
   if(target>=0)((Grid)((Border)list.Children[target]).Child).Children[0].Focus();
  };
  grip.KeyDown+=delegate(object sender,KeyEventArgs e){
   if(e.Key==Key.Up||e.Key==Key.Down){e.Handled=true;move(visibleAccounts.IndexOf(row)+(e.Key==Key.Up?-1:1));}
   if(e.Key==Key.Escape)grip.ReleaseMouseCapture();
  };
  grip.GotKeyboardFocus+=delegate{grip.Background=Ink("#D9E8FF");};
  grip.LostKeyboardFocus+=delegate{grip.Background=Brushes.Transparent;};
  grip.MouseLeftButtonDown+=delegate{grip.Focus();if(grip.CaptureMouse())card.Background=Ink("#E7EFFF");};
  grip.LostMouseCapture+=delegate{card.Background=Brushes.White;};
  grip.MouseMove+=delegate(object sender,MouseEventArgs e){
   if(!grip.IsMouseCaptured)return;
   var scroll=Find<ScrollViewer>("OverviewScroll");
   double y=e.GetPosition(scroll).Y;
   if(y<12)scroll.LineUp();else if(y>scroll.ActualHeight-12)scroll.LineDown();
  };
  grip.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){
   if(!grip.IsMouseCaptured)return;
   grip.ReleaseMouseCapture();
   for(int i=0;i<list.Children.Count;i++){
    var child=list.Children[i];Point p=e.GetPosition(child);
    if(p.X>=0&&p.X<child.RenderSize.Width&&p.Y>=0&&p.Y<child.RenderSize.Height){move(i);break;}
   }
  };
 }
 void EditLayout(Action<AccountGroups> change){
  if(groupsUnreadable){RefreshStatus("无法读取分组，已保留原文件。");return;}
  try{
   var next=groups.Copy();change(next);next.Save(config.Accounts);groups=next;
  }catch(InvalidOperationException){RefreshStatus("分组文件已在其他位置修改，本次未保存。请重新打开助手再试。");return;}
  catch{RefreshStatus("分组、排序或颜色未保存，请检查输入和文件权限。");return;}
  RefreshOverview();RefreshStatus("已保存本机显示偏好。");
 }
 void ForgetOverviewAccount(string id){
  picked.Remove(id);
  if(groups==null||groupsUnreadable||!groups.Items.ContainsKey(id))return;
  groups.Items.Remove(id);
  try{groups.Save(config.Accounts);}catch{groupsUnreadable=true;}
 }
 internal string RemovalSummary(Account a){
  string history;
  try{history=ReadHistory(a).Count+" 天本地签到历史";}catch{history="本地签到历史（数量未知）";}
  return "确认移除「"+AccountName(a,config.Accounts.IndexOf(a))+"」 "+MaskedLogin(a)+"？\n\n"+
   "将删除此账号的登录凭据、会话、"+a.Plans.Count+" 条指定日期安排和"+history+"。此操作无法撤销。\n"+
   "其他账号不受影响。已导出的备份和运行日志会保留。"+(config.Cloud==null?"":"\n设备已绑定云端，账号列表变化将参与计划同步。");
 }
 bool CanChangeAccounts(){
  if(Busy())return false;
  if(!HasEdits)return true;
  RefreshStatus("请先保存或放弃账号、云端设置中的修改。");return false;
 }
 bool CommitPreview(AccountChanges change,string prompt,Func<bool> previewCurrent=null){
  if(Ask(prompt,MessageBoxButton.YesNo)!=MessageBoxResult.Yes||!CanChangeAccounts())return false;
  if(previewCurrent!=null&&!previewCurrent()){RefreshStatus("确认期间今日执行安排已变化，请重新预览后再恢复。");return false;}
  try{change.Commit(config);return true;}
  catch(InvalidOperationException){RefreshStatus("预览期间账号或配置已变化，本次未写入。请重新确认。");}
  catch{RefreshStatus("无法保存账号，原设置仍保留。请检查文件和权限。");}
  return false;
 }
 internal void BatchOverview(string[] ids,string time,bool? enabled){
  if(!CanChangeAccounts()||ids.Length==0)return;
  if(time!=null&&!Rules.ValidTime(time)){RefreshStatus("请输入 21:00 至 23:59 的时间，例如 21:05。");return;}
  if(enabled==true&&config.Accounts.Any(a=>ids.Contains(a.Id)&&BackupEntry.NeedsReview(config,a))){
   RefreshStatus("本次未启用。所选账号中有日期范围待确认的账号，请在账号设置中逐个核对，或先同步云端计划。");return;
  }
  AccountChanges change;
  try{change=new AccountChanges(config);change.Batch(ids,time,enabled);}
  catch{RefreshStatus("选择已变化，请重新选择账号。");return;}
  var selected=config.Accounts.Where(a=>ids.Contains(a.Id)).ToList();
  string action=time==null?(enabled==true?"启用自动签到":"暂停自动签到"):"将默认时间改为 "+time;
  string names=String.Join("\n",selected.Take(6).Select(a=>AccountName(a,config.Accounts.IndexOf(a))+"  "+MaskedLogin(a)+"  ·  "+a.Time+(a.Enabled?" 已启用":" 已暂停")));
  if(selected.Count>6)names+="\n另有 "+(selected.Count-6)+" 个已选账号";
  int resets=enabled.HasValue&&config.Cloud!=null&&config.Cloud.Scope!=null
   ?selected.Count(a=>a.Enabled!=enabled.Value&&config.Cloud.Scope.ContainsKey(a.Id)):0;
  string impact=resets==0?"保留日期安排和自动签到总开关。":resets+" 个账号将取消指定日期限制，"+
   (enabled==true?"改为每天执行。":"改为完全暂停。")+"如需保留日期，请到云端修改。";
  string prompt="为 "+ids.Length+" 个账号"+action+"？\n\n"+names+"\n\n"+impact+
   (enabled==false?"":"达到计划时间后，已启用的账号可能立即自动签到。")+(config.Cloud==null?"":"\n修改将参与云端计划同步。");
  if(!CommitPreview(change,prompt))return;
  SetPicked(false);RebuildList(config.SelectedId);
  RefreshStatus("已更新 "+ids.Length+" 个账号的设置。"+(resets>0||CloudSync.PendingPlan(config)?"正在等待云端确认，请以同步后的日期安排为准。":""));
 }
 const string BackupFilter="晚点名助手加密备份 (*.fzubak)|*.fzubak";
 void BackupAccounts(){
  if(!CanChangeAccounts()||groupsUnreadable||config.Accounts.Count==0)return;
  try{
   var dialog=new SaveFileDialog{Title="新建加密备份",Filter=BackupFilter,DefaultExt=".fzubak",OverwritePrompt=false,
    FileName="晚点名账号-"+Store.Now().ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+".fzubak"};
   if(dialog.ShowDialog(this)!=true||!CanChangeAccounts())return;
   if(File.Exists(dialog.FileName)){RefreshStatus("同名文件已存在。为保留原文件，请更换备份名称。");return;}
   var snapshot=new AccountChanges(config);
   int count=config.Accounts.Count;var data=AccountBackup.Encode(config,groups);
   string preview="加密备份 "+count+" 个账号？\n\n包括登录账号、已保存密码、位置、备注、默认时间、指定日期和显示偏好。"+
    "不含自动开关、设备密钥、云端设置、登录会话和历史。\n\n仅供本机当前 Windows 用户恢复，请妥善保管。";
   if(Ask(preview,MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
   if(!CanChangeAccounts()||!snapshot.Current(config)){RefreshStatus("账号配置已变化，请重新备份。");return;}
   AccountBackup.Write(dialog.FileName,data);
   RefreshStatus("已加密备份 "+count+" 个账号，仅供当前 Windows 用户恢复。");
  }catch{RefreshStatus("未生成备份。请检查账号配置，使用新的 .fzubak 文件名并确认目录可写。");}
 }
 internal string RestoreImpact(AccountChanges change,DateTime now){
  var details=new List<string>();
  int due=0,removed=0;
  foreach(var target in change.Affected){
   if(!target.Enabled)continue;
   var current=config.Accounts.FirstOrDefault(a=>a.Id==target.Id);
   if(current==null)continue;
   string before=Rules.PlanTime(current,now),after=Rules.PlanTime(target,now);
   bool elapsed=config.AutomationEnabled&&Rules.Due(target,now);
   if(elapsed)due++;
   if(before==after&&!elapsed)continue;
   if(before==null&&after!=null)removed++;
   details.Add(MaskedLogin(current)+"  "+(before??"跳过")+" → "+(after??"跳过"));
  }
  if(details.Count==0)return "";
  string summary="\n已启用账号的今日安排（北京时间）\n"+String.Join("\n",details.Take(4));
  if(details.Count>4)summary+="\n另有 "+(details.Count-4)+" 个账号";
  if(removed>0)summary+="\n"+removed+" 个账号将取消今日跳过。";
  if(due>0)summary+="\n"+due+" 个账号已到执行时间，恢复后可能立即自动签到。";
  else if(!config.AutomationEnabled)summary+="\n自动签到总开关仍处于暂停状态。";
  return summary+"\n";
 }
 internal bool ConfirmRestore(AccountChanges change,string prompt){
  DateTime now=Store.Now();
  string impact=RestoreImpact(change,now);
  return CommitPreview(change,prompt+impact,delegate{
   DateTime latest=Store.Now();
   return latest.Date==now.Date&&RestoreImpact(change,latest)==impact;
  });
 }
 void RestoreAccounts(){
  if(!CanChangeAccounts())return;
  AccountBackup backup;
  try{
   var dialog=new OpenFileDialog{Title="打开账号备份",Filter=BackupFilter,DefaultExt=".fzubak"};
   if(dialog.ShowDialog(this)!=true||!CanChangeAccounts())return;
   backup=AccountBackup.Read(dialog.FileName);
  }catch{RefreshStatus("无法读取备份。请使用本机同一 Windows 用户生成的完整备份。");return;}
  AccountChanges change;
  bool include=false;
  try{
   change=backup.Restore(config,groups,false);
   if(change.Matched>change.Restricted){
    var answer=Ask("备份中有 "+change.Matched+" 个已有账号、"+change.Added+" 个缺失账号。\n\n是否同时恢复已有账号的计划和显示偏好？\n"+
     "选择“是”替换默认时间、全部指定日期、分组、颜色和排序。\n选择“否”只补充缺失账号。\n选择“取消”退出。",MessageBoxButton.YesNoCancel);
    if(answer!=MessageBoxResult.Yes&&answer!=MessageBoxResult.No)return;
    if(!CanChangeAccounts()||!change.Current(config)){RefreshStatus("预览期间账号配置已变化，请重新恢复。");return;}
    include=answer==MessageBoxResult.Yes;
    if(include)change=backup.Restore(config,groups,true);
   }
  }catch{RefreshStatus("备份与当前账号无法匹配，请检查重复账号或备份内容。");return;}
  if(change.Added==0&&!include){RefreshStatus(change.Restricted>0?"已有账号涉及限日期或范围未知，已保留本机计划，没有需要补充的账号。":"没有需要补充的账号。");return;}
  var affected=change.Affected;
  string preview=String.Join("\n",affected.Take(6).Select(a=>
    (config.Accounts.Any(item=>item.Id==a.Id)?"替换计划":"新增账号")+"  "+MaskedLogin(a)+"  ·  "+a.Time+"  ·  "+a.Plans.Count+" 条日期安排"));
  if(affected.Count>6)preview+="\n另有 "+(affected.Count-6)+" 个账号";
  string prompt="确认恢复以下内容？\n\n新增 "+change.Added+" 个账号，全部暂停自动签到。\n"+
   (change.Added>0?"新增账号使用本机当前校区坐标，独立自定义位置保留备份值。\n":"")+
   (include?"替换 "+(change.Matched-change.Restricted)+" 个已有账号的默认时间、指定日期和显示偏好，保留自动开关。":"已有账号不变。")+
   (change.Restricted>0?"\n跳过 "+change.Restricted+" 个限日期或范围未知的已有账号。":"")+
   "\n\n"+preview+"\n"+
   (affected.Any(a=>a.HeldDates!=null)?"\n新账号中有日期范围待确认的账号，不能批量启用。":"")+
   "\n保留已有凭据、位置、备注、云端设置、隐私选项和历史。"+
   (groupsUnreadable?"\n本机分组文件不可读，本次跳过显示偏好。":"")+
   (config.Cloud==null?"":"\n账号和计划变化将按当前共享设置参与云端同步。");
  if(!ConfirmRestore(change,prompt))return;
  bool visual=false;
  if(!groupsUnreadable)try{change.Layout.Save(config.Accounts);groups=change.Layout;visual=true;}catch{}
  SetPicked(false);RebuildList(config.SelectedId);
  RefreshStatus("已恢复账号配置，新增 "+change.Added+" 个账号。"+(visual?"请核对时间和位置。":"分组文件已变化或不可写，显示偏好未恢复，请重新打开助手核对。"));
 }
}
}
