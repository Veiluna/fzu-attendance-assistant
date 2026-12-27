using System;
using System.Drawing;
using System.Windows.Forms;
namespace FzuAttendance {
internal sealed class UpdateDialog : Form {
 static readonly Color Ink=Color.FromArgb(28,51,81),Muted=Color.FromArgb(75,95,119),Accent=Color.FromArgb(18,95,145);
 static Label Caption(string text,Color color){
  return new Label{Text=text,ForeColor=color,UseMnemonic=false,AutoSize=true,Margin=new Padding(0,3,0,6)};
 }
 static Button Choice(string text,DialogResult result,bool primary){
  var button=new Button{Text=text,DialogResult=result,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
   FlatStyle=FlatStyle.Flat,Padding=new Padding(9,5,9,5),Margin=new Padding(6,0,0,0),
   BackColor=primary?Accent:Color.White,ForeColor=primary?Color.White:Ink};
  button.FlatAppearance.BorderColor=primary?Accent:Color.FromArgb(201,214,227);
  return button;
 }
 internal UpdateDialog(Version current,ReleaseUpdate release,bool restore){
  SuspendLayout();
  AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
  Text=restore?"晚点名助手 · 恢复上一稳定版":"晚点名助手 · 软件更新";
  StartPosition=FormStartPosition.CenterScreen;MinimizeBox=false;MaximizeBox=false;ShowIcon=false;
  Font=new Font("Microsoft YaHei UI",10);BackColor=Color.White;ForeColor=Ink;
  ClientSize=new Size(615,440);MinimumSize=new Size(580,410);
  var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(22,18,22,18),ColumnCount=1,RowCount=6};
  layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
  for(int row=0;row<6;row++)layout.RowStyles.Add(row==3?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
  var heading=Caption((restore?"恢复至":"更新至")+" v"+release.Version.ToString(3)+"     ·     当前 v"+current.ToString(3),Ink);
  heading.Font=new Font(Font.FontFamily,15,FontStyle.Bold);layout.Controls.Add(heading,0,0);
  bool custom=!String.Equals(release.Source,UpdateClient.DefaultSource,StringComparison.OrdinalIgnoreCase);
  var source=Caption((custom?"自定义来源，请确认你信任此仓库    ":"来源    ")+release.Source,custom?Color.FromArgb(149,75,23):Muted);
  source.MaximumSize=new Size(530,0);layout.Controls.Add(source,0,1);
  layout.Controls.Add(Caption("更新说明"+(release.Size>0?"    ·    "+(release.Size/1048576.0).ToString("0.0")+" MB":""),Accent),0,2);
  // Keep untrusted release text inert. No HTML rendering or clickable links.
  var notes=new TextBox{ReadOnly=true,Multiline=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,
   BackColor=Color.FromArgb(244,248,252),ForeColor=Ink,BorderStyle=BorderStyle.None,Margin=new Padding(0,2,0,10),
   AccessibleName="更新说明",Text=String.IsNullOrWhiteSpace(release.Notes)?"未获取到更新说明。":
    release.Notes.Replace("\r\n","\n").Replace('\r','\n').Replace("\n",Environment.NewLine)};
  layout.Controls.Add(notes,0,3);
  var hint=Caption((restore?"旧版可能不支持新版设置。恢复程序不会还原账号或历史记录。\r\n":"")+
   "“退出时安装”在托盘退出时生效，可撤销。“稍后安装”只下载并校验。",restore?Color.FromArgb(149,75,23):Muted);
  hint.MaximumSize=new Size(530,0);hint.Margin=new Padding(0,2,0,14);layout.Controls.Add(hint,0,4);
  var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,FlowDirection=FlowDirection.RightToLeft,Margin=Padding.Empty};
  var cancel=Choice("取消",DialogResult.Cancel,false);
  actions.Controls.Add(Choice(restore?"现在恢复":"现在安装",DialogResult.OK,true));
  actions.Controls.Add(Choice("退出时安装",DialogResult.Yes,false));
  actions.Controls.Add(Choice("稍后安装",DialogResult.No,false));
  if(!restore)actions.Controls.Add(Choice("跳过此版本",DialogResult.Ignore,false));
  actions.Controls.Add(cancel);CancelButton=cancel;
  layout.Controls.Add(actions,0,5);Controls.Add(layout);ResumeLayout(true);
 }
}
}
