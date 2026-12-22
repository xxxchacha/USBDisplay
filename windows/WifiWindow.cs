using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Linq;
using System.IO;
using System.Collections.Generic;

namespace UsbDisplay {
    internal sealed class WifiWindow:Form {
        static readonly Color Ink=Color.FromArgb(17,37,54),Muted=Color.FromArgb(74,99,113),
            Teal=Color.FromArgb(0,113,108),Pale=Color.FromArgb(228,241,241);
        readonly TextBox address,port,code;
        readonly CheckBox first;
        readonly Button connect,cancel;
        readonly Button history,manual,edit,remove,qr,detect;
        readonly ListBox list;
        readonly Label empty;
        readonly List<Control> manualFields=new List<Control>(),historyFields=new List<Control>();
        bool showHistory;
        WifiEntry editing;
        readonly Label status;
        readonly PadConnection previous;
        bool busy;
        public PadConnection Selected {get;private set;}
        T Place<T>(T c,int x,int y,int w,int h) where T:Control{
            c.SetBounds(x,y,w,h);Controls.Add(c);return c;
        }
        Label Line(string text,int y,int height,int size,Color color,bool bold=false){
            return Place(new Label{Text=text,ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,
              Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel)},26,y,468,height);
        }
        TextBox Field(int x,int y,int w,int max){
            return Place(new TextBox{Font=new Font("Consolas",20,FontStyle.Regular,GraphicsUnit.Pixel),
                ForeColor=Ink,MaxLength=max,AutoSize=false,BorderStyle=BorderStyle.FixedSingle},x,y,w,36);
        }
        Button ButtonAt(string text,int x,int width,bool primary){
            var b=Place(new Button{Text=text,ForeColor=primary?Color.White:Teal,BackColor=primary?Teal:Pale,
                FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand},x,445,width,46);
            b.FlatAppearance.BorderSize=0;return b;
        }
        public WifiWindow(PadConnection current){
            previous=current;
            Text="USBDisplay  ·  Wi-Fi 连接";BackColor=Color.White;ForeColor=Ink;
            AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.CenterParent;
            MinimizeBox=false;MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedDialog;
            ClientSize=new Size(520,515);
            Font=new Font("Microsoft YaHei UI",16,FontStyle.Regular,GraphicsUnit.Pixel);
            Line("Wi-Fi 连接",10,42,24,Ink,true);
            history=ButtonAt("历史设备",26,140,false);manual=ButtonAt("手动连接 / 配对",174,172,false);
            qr=ButtonAt("二维码配对",354,140,false);
            history.Top=manual.Top=qr.Top=62;history.Height=manual.Height=qr.Height=40;
            int start=Controls.Count;
            Line("无线调试主页的 IP 地址和端口",121,26,15,Ink,true);
            address=Field(26,152,468,32);address.AccessibleName="连接地址和端口";
            Line("格式例如 192.168.1.20:38275，端口可能在下次连接时变化。",191,26,14,Muted);
            first=Place(new CheckBox{Text="首次连接或需要重新配对",Checked=true,ForeColor=Teal},26,226,310,34);
            detect=ButtonAt("检测配对端口",354,140,false);detect.Top=224;detect.Height=36;
            Line("点设备上的「使用配对码配对设备」，保持弹窗打开。",261,28,15,Muted);
            Line("配对端口（仅数字）",297,24,15,Ink,true).Width=228;
            var title=Line("6 位配对码",297,24,15,Ink,true);title.Left=270;title.Width=215;
            port=Field(26,326,222,5);port.AccessibleName="配对端口";
            code=Field(270,326,224,6);code.UseSystemPasswordChar=true;code.AccessibleName="6 位配对码";
            manualFields.AddRange(Controls.Cast<Control>().Skip(start));
            var recent=Line("最近使用",114,28,16,Ink,true);recent.Width=165;
            edit=ButtonAt("修改地址",280,103,false);
            remove=ButtonAt("移除记录",391,103,false);
            edit.Top=remove.Top=112;edit.Height=remove.Height=32;
            list=Place(new ListBox{AccessibleName="历史设备列表",IntegralHeight=false,BorderStyle=BorderStyle.None,
                DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=68,BackColor=Color.FromArgb(247,250,250)},26,154,468,204);
            list.DrawItem+=DrawDevice;
            empty=Line("还没有连接记录。请先到「手动连接 / 配对」添加设备。",198,95,16,Muted);
            empty.TextAlign=ContentAlignment.MiddleCenter;empty.BackColor=list.BackColor;empty.BringToFront();
            historyFields.AddRange(new Control[]{recent,edit,remove,list,empty});
            status=Line("",373,60,14,Muted);
            cancel=ButtonAt("取消",26,112,false);cancel.DialogResult=DialogResult.Cancel;
            connect=ButtonAt("",150,344,true);
            CancelButton=cancel;AcceptButton=connect;
            history.Click+=(s,e)=>Page(true);
            qr.Click+=(s,e)=>{
                code.Clear();port.Clear();
                using(var dialog=new QrPairWindow(previous)){
                    if(dialog.ShowDialog(this)==DialogResult.OK){
                        Selected=dialog.Selected;DialogResult=DialogResult.OK;
                    }else{Reload();UpdateMode();}
                }
            };
            detect.Click+=async(s,e)=>await Detect();
            manual.Click+=(s,e)=>{if(showHistory&&editing!=null){editing=null;address.Clear();first.Checked=true;}Page(false);};
            list.SelectedIndexChanged+=(s,e)=>{if(showHistory&&!busy)UpdateMode();};
            list.MouseDoubleClick+=async(s,e)=>{if(e.Button==MouseButtons.Left&&list.IndexFromPoint(e.Location)>=0)await Start();};
            list.KeyDown+=async(s,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Start();}};
            edit.Click+=(s,e)=>{
                editing=list.SelectedItem as WifiEntry;if(editing==null)return;
                address.Text=editing.Address;first.Checked=false;Page(false);
                int index=address.Text.LastIndexOf(':')+1;address.Select(index,address.TextLength-index);
            };
            remove.Click+=(s,e)=>{
                var item=list.SelectedItem as WifiEntry;if(item==null)return;
                if(MessageBox.Show(this,"从本机历史记录移除 "+item+"？设备端的配对授权将保留。","移除记录",
                    MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
                if(!WifiHistory.Save(item,true)){status.Text="无法保存，请检查本机用户目录权限。";return;}
                if(address.Text==item.Address){address.Clear();editing=null;first.Checked=true;}
                Reload();Page(list.Items.Count>0);
            };
            first.CheckedChanged+=(s,e)=>{code.Clear();port.Clear();UpdateMode();};
            connect.Click+=async(s,e)=>await Start();
            FormClosing+=(s,e)=>{if(busy)e.Cancel=true;else code.Clear();};
            Shown+=async(s,e)=>{
                if(showHistory){list.Focus();return;}
                address.Focus();
                if(list.Items.Count==0)await Detect();
            };
            Reload();Page(list.Items.Count>0);
            using(Graphics g=CreateGraphics()){
                float k=Math.Min(g.DpiX/96f,(Screen.PrimaryScreen.WorkingArea.Height-65)/515f);
                if(Math.Abs(k-1)>.02){
                    Scale(new SizeF(k,k));
                    list.ItemHeight=list.Height/3;
                    foreach(Control child in Controls){
                        var f=child.Font;child.Font=new Font(f.FontFamily,f.Size*k,f.Style,GraphicsUnit.Pixel);
                    }
                }
            }
        }
        void Reload(){
            list.Items.Clear();
            foreach(var item in WifiHistory.Load())list.Items.Add(item);
            if(list.Items.Count>0)list.SelectedIndex=0;
        }
        void Page(bool saved){
            showHistory=saved;
            if(saved){code.Clear();port.Clear();}
            foreach(var c in manualFields)c.Visible=!saved;
            foreach(var c in historyFields)c.Visible=saved;
            empty.Visible=saved&&list.Items.Count==0;
            history.BackColor=saved?Ink:Pale;
            manual.BackColor=saved?Pale:Ink;
            (saved?history:manual).ForeColor=Color.White;
            (saved?manual:history).ForeColor=Teal;
            UpdateMode();
            if(Visible){if(saved)list.Focus();else address.Focus();}
        }
        void DrawDevice(object sender,DrawItemEventArgs e){
            if(e.Index<0||e.Index>=list.Items.Count)return;
            var item=(WifiEntry)list.Items[e.Index];var r=e.Bounds;
            bool chosen=(e.State&DrawItemState.Selected)!=0;
            int unit=r.Height,margin=unit/5;
            using(var bg=new SolidBrush(chosen?Pale:list.BackColor))
                e.Graphics.FillRectangle(bg,r);
            if(chosen)using(var accent=new SolidBrush(Teal))
                e.Graphics.FillRectangle(accent,r.Left,r.Top,Math.Max(3,unit/18),unit);
            var style=TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
            var box=new Rectangle(r.Left+margin,r.Top+unit/12,r.Width-2*margin,unit*5/12);
            using(var titleFont=new Font(e.Font,FontStyle.Bold))
            using(var secondary=new Font(e.Font.FontFamily,e.Font.Size*.86f,GraphicsUnit.Pixel)){
                var stamp=item.Seen.Ticks==0?"旧版记录":item.Seen.ToLocalTime().ToString("MM-dd  HH:mm");
                TextRenderer.DrawText(e.Graphics,stamp,secondary,box,Muted,style|TextFormatFlags.Right);
                var nameBox=box;nameBox.Width-=unit*2;
                TextRenderer.DrawText(e.Graphics,item.Title,titleFont,nameBox,chosen?Teal:Ink,style);
                box.Y+=box.Height;
                TextRenderer.DrawText(e.Graphics,item.Address,secondary,box,Muted,style);
            }
        }
        void UpdateMode(){
            qr.Enabled=history.Enabled=manual.Enabled=address.Enabled=cancel.Enabled=first.Enabled=list.Enabled=!busy;
            detect.Enabled=first.Checked&&!busy;
            edit.Enabled=remove.Enabled=!busy&&list.SelectedItem!=null;
            connect.Enabled=!busy&&(!showHistory||list.SelectedItem!=null);
            status.ForeColor=Muted;
            if(showHistory){
                connect.Text="连接所选设备";
                status.Text=list.Items.Count==0?"首次使用请在设备「开发者选项」中开启无线调试。":
                    "在同一网络开启无线调试，双击设备即可连接。端口变化时会尝试自动查找，无需再次输入配对码。";
                return;
            }
            port.Enabled=code.Enabled=first.Checked&&!busy;
            connect.Text=first.Checked?"配对并连接":"连接设备";
            status.Text=first.Checked?"打开手机的六位码弹窗后，点「检测配对端口」自动填写地址。核对手机上的配对端口，再输入配对码。":
                editing!=null?"正在修改 "+editing.Title+" 的连接地址。连接成功后更新记录。":"已配对的电脑只需填写上方地址。若设备已移除本机，请重新配对。";
        }
        async Task Detect(){
            if(busy)return;
            busy=true;UpdateMode();status.Text="正在查找打开了六位码配对窗口的设备…";
            try{
                var items=await Task.Run(()=>AdbDiscovery.ForPairing(null));
                var pairs=items.Where(x=>x.Pairing&&x.Instance.StartsWith("adb-",StringComparison.Ordinal)).ToList();
                if(pairs.Count>1)pairs=pairs.Where(x=>x.Address.EndsWith(":"+port.Text.Trim())||
                    address.Text.Trim().StartsWith(x.Host+":")).ToList();
                if(pairs.Count!=1)throw new IOException("未找到唯一配对窗口。请打开手机的配对码弹窗，或填入弹窗端口后再检测。");
                var pair=pairs[0];
                var data=Pairing.Ports(items,pair.Host,pair.Instance).FirstOrDefault()??
                    Pairing.Ports(items,pair.Host,null).FirstOrDefault();
                editing=null;port.Text=pair.Address.Split(':')[1];
                address.Text=data==null?pair.Host+":":data.Address;
                busy=false;UpdateMode();status.ForeColor=Teal;
                status.Text=data==null?"已识别配对端口，请补上无线调试主页的连接端口。":"已填入设备地址和端口。请核对手机弹窗中的端口，输入 6 位码。";
                if(data!=null)code.Focus();else address.Focus();
            }catch(Exception ex){busy=false;UpdateMode();status.ForeColor=Color.Firebrick;status.Text=Tools.Short(ex.Message);}
        }
        async Task Start(){
            if(busy||!connect.Enabled)return;
            busy=true;UpdateMode();
            try{
                if(showHistory){
                    var item=(WifiEntry)list.SelectedItem;
                    status.ForeColor=Teal;status.Text="正在查找并连接 "+item.Title+"…";
                    Selected=await Task.Run(()=>WifiHistory.Reconnect(item,previous));
                    busy=false;DialogResult=DialogResult.OK;return;
                }
                var target=PadConnection.Wifi(address.Text);
                if(target.Endpoint==previous.Endpoint)target=previous;
                if(first.Checked){
                    string p=port.Text.Trim(),pin=code.Text.Trim();
                    target.PairEndpoint(p,pin);
                    code.Clear();status.ForeColor=Teal;status.Text="正在配对，请保持设备的配对弹窗打开…";
                    var detected=await Task.Run(()=>AdbDiscovery.ForPairing(null));
                    var samePort=detected.Where(x=>x.Pairing&&x.Address.EndsWith(":"+p)).ToArray();
                    if(samePort.Length>0&&!samePort.Any(x=>x.Address==target.PairEndpoint(p,pin)))
                        throw new IOException("配对端口属于另一台设备。请点「检测配对端口」，核对手机地址后重试。");
                    string guid=await Task.Run(()=>target.Pair(p,pin));
                    first.Checked=false;status.Text="配对成功，正在核对设备和连接端口…";
                    var pair=samePort.FirstOrDefault(x=>x.Address==target.PairEndpoint(p,pin));
                    Selected=await Task.Run(()=>Pairing.Finish(target.Endpoint.Split(':')[0],guid,target.Endpoint,previous,pair==null?null:pair.DeviceKey));
                    busy=false;DialogResult=DialogResult.OK;return;
                }
                status.ForeColor=Teal;status.Text="正在连接并核对设备型号…";
                await Task.Run(()=>{
                    target.Connect();
                    try{
                        var actual=WifiEntry.Inspect(target);
                        if(editing!=null&&editing.Key!=""&&!WifiHistory.Accepts(editing,actual))
                            throw new IOException("设备身份不同，请通过手动连接添加另一台设备。");
                        WifiHistory.Save(actual);
                        if(editing!=null&&editing.Key==""&&editing.Address!=actual.Address)WifiHistory.Save(editing,true);
                    }catch{if(target!=previous)target.DisconnectOwned();throw;}
                });
                Selected=target;busy=false;DialogResult=DialogResult.OK;
            }catch(Exception ex){
                busy=false;
                UpdateMode();status.ForeColor=Color.Firebrick;
                status.Text=Tools.Short(ex.Message);
            }
        }
    }
}
