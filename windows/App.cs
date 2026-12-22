using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsbDisplay {
    internal sealed partial class Dashboard:TrayForm {
        static Color ink=Color.FromArgb(17,37,54),muted=Color.FromArgb(74,99,113),teal=Color.FromArgb(0,113,108),pale=Color.FromArgb(228,241,241);
        Label device,detail,rate,frames,codec,usb;
        ComboBox source,res,fps,mbps,mode,targets;
        AndroidProfile profile;
        string lastTarget;
        CheckBox portrait;
        bool ready;
        CheckBox fill,remote,sound,keepSound;
        Label soundState;
        Button action,scan,install,extend,settings,outbound,inbound,wired,wifi;
        PadConnection pad=PadConnection.Usb;
        bool wifiRequested,restoring;
        Label latency,latencyTitle,fpsTitle,sizeTitle,sourceTitle,modeTitle,reverseInfo,reverseMode;
        CheckBox pin,full,control;
        bool reverse;
        Mirror mirror;
        MirrorWindow viewer;
        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem showMirror,stopStream;
        FormWindowState previousMirror=FormWindowState.Normal;
        Link link;
        bool busy,closing,waiting,streaming,switching;
        volatile bool requestedStop;
        int lastFrames;
        long lastBytes;
        readonly Stopwatch clock=new Stopwatch();
        readonly Timer tick=new Timer{Interval=1000};
        readonly Timer recheck=new Timer{Interval=1400};
        readonly List<Control> inputs=new List<Control>();
        T Place<T>(T c,int x,int y,int w,int h) where T:Control{
            c.SetBounds(x,y,w,h);Controls.Add(c);return c;
        }
        Label TextAt(string text,int x,int y,int w,int h,int pixels,Color fore,bool bold=false){
            return Place(new Label{Text=text,Font=new Font("Microsoft YaHei UI",pixels,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel),
                TextAlign=ContentAlignment.MiddleLeft,ForeColor=fore,AutoEllipsis=true},x,y,w,h);
        }
        Button Btn(string text,int x,int y,int w,int h,bool primary=false){
            Button b=Place(new Button{Text=text,Cursor=Cursors.Hand,FlatStyle=FlatStyle.Flat,BackColor=primary?teal:pale,ForeColor=primary?Color.White:teal,
                Font=new Font("Microsoft YaHei UI",primary?17:14,FontStyle.Bold,GraphicsUnit.Pixel)},x,y,w,h);
            b.FlatAppearance.BorderSize=0;return b;
        }
        ComboBox Choice(string title,int x,int y,int w,int def,params string[] items){
            Label heading=TextAt(title,x,y,w,23,14,muted);
            if(title=="投屏画面")sourceTitle=heading;
            if(title=="编码方式")modeTitle=heading;
            if(title=="输出最长边")sizeTitle=heading;
            ComboBox b=Place(new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Standard,ForeColor=ink,BackColor=Color.White},x,y+28,w,34);
            inputs.Add(b);
            if(items.Length>0){b.Items.AddRange(items);b.SelectedIndex=def;}
            return b;
        }
        public Dashboard(){
            AutoScaleMode=AutoScaleMode.None;
            Font=new Font("Microsoft YaHei UI",16,FontStyle.Regular,GraphicsUnit.Pixel);
            BackColor=Color.White;ForeColor=ink;Text="USBDisplay 0.13.1   ·   Android";
            StartPosition=FormStartPosition.CenterScreen;
            MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedSingle;
            ClientSize=new Size(588,816);
            TextAt("USBDisplay",26,14,176,48,25,ink,true);
#if PORTABLE
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            var help=Btn("使用说明",204,22,83,34);
            help.Click+=(s,e)=>{
                try{
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe"),
                        "\""+Path.Combine(Tools.Root,"使用说明.md")+"\""){UseShellExecute=false});
                }catch(Exception ex){Fail(ex);}
            };
#endif
            usb=TextAt("USB  ·  检测中",290,24,268,30,16,teal,true);
            usb.TextAlign=ContentAlignment.MiddleRight;
            targets=Place(new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="选择 Android 设备",
                DropDownWidth=520,ForeColor=ink,BackColor=Color.White},28,70,304,34);
            device=TextAt("正在检测 Android 设备…",28,102,532,20,13,muted);
            scan=Btn("刷新",342,66,72,34);
            install=Btn("安装接收端",424,66,136,34);
            TextAt("连接方式",28,127,102,40,15,muted);
            wired=Btn("USB 数据线",136,127,206,40);
            wifi=Btn("Wi-Fi 连接…",350,127,210,40);
            HighlightConnection();
            outbound=Btn("电脑 → 手机 / 平板",28,188,263,44);
            inbound=Btn("手机 / 平板 → 电脑",297,188,263,44);
            source=Choice("投屏画面",28,253,355,0);
            portrait=Place(new CheckBox{Text="竖向虚拟屏",ForeColor=teal,Font=new Font("Microsoft YaHei UI",14,GraphicsUnit.Pixel)},394,250,166,25);
            extend=Btn("新建虚拟屏",394,277,166,37);
            reverseInfo=TextAt("Android 设备屏幕\n通过 USB 或 Wi-Fi 查看设备画面，横竖屏自动适配。",28,251,532,68,15,muted);
            res=Choice("输出最长边",28,334,223,2,"1600 px","1920 px","1960 px","2400 px","2800 px");
            fps=Choice("帧率上限",266,334,130,0,"120 fps","90 fps","60 fps","30 fps");
            mbps=Choice("目标码率",411,334,149,3,"12 Mbps","24 Mbps","36 Mbps","48 Mbps","60 Mbps","72 Mbps","84 Mbps","96 Mbps");
            mode=Choice("编码方式",28,412,355,1,"Intel Quick Sync  ·  省 CPU","H.264  ·  低延迟直连（推荐）","H.264  ·  CPU 兼容模式");
            settings=Btn("显示设置 ↗",394,436,166,37);
            reverseMode=TextAt("左键点按或拖动，滚轮滚动，右键返回，中键回主页。\n键盘在镜像画面内生效，F11 全屏。不会自动同步剪贴板。",28,409,532,68,15,muted);
            remote=Place(new CheckBox{Text="触控操作电脑",Checked=true,ForeColor=teal},28,488,219,36);
            fill=Place(new CheckBox{Text="铺满设备屏幕",Checked=true,ForeColor=teal},267,488,260,36);
            control=Place(new CheckBox{Text="电脑控制设备",ForeColor=teal,Checked=!Environment.GetCommandLineArgs().Contains("--view-only")},28,488,177,36);
            pin=Place(new CheckBox{Text="窗口置顶",ForeColor=teal},218,488,144,36);
            full=Place(new CheckBox{Text="启动时全屏",ForeColor=teal},388,488,174,36);
            fpsTitle=TextAt("设备解码",28,541,106,22,13,muted);
            TextAt("视频传输",145,541,130,22,13,muted);
            latencyTitle=TextAt("画面延迟（估算）",282,541,121,22,13,teal);
            TextAt("输出尺寸",407,541,157,22,13,muted);
            frames=TextAt("— fps",28,563,115,39,20,ink,true);
            rate=TextAt("— Mbps",145,563,136,39,19,ink,true);
            latency=TextAt("— ms",282,563,121,39,21,teal,true);
            codec=TextAt("—",407,563,165,39,19,ink,true);
            detail=TextAt("请选择投屏方向。",28,608,535,68,14,muted);
            action=Btn("开始投屏",28,691,532,57,true);
            foreach(Control c in Controls)if(c.Top>=541)c.Top+=40;
            sound=Place(new CheckBox{Text="传输声音",ForeColor=teal},28,526,160,35);
            keepSound=Place(new CheckBox{Text="电脑同时播放",Checked=true,ForeColor=teal},204,526,192,35);
            soundState=TextAt("",390,526,170,35,13,muted);soundState.TextAlign=ContentAlignment.MiddleRight;
            sound.CheckedChanged+=(s,e)=>AudioControls();
            keepSound.CheckedChanged+=(s,e)=>AudioControls();
            inputs.AddRange(new Control[]{targets,portrait,wired,wifi,outbound,inbound,scan,install,extend,settings,fill,remote,pin,full,control,sound,keepSound});
            targets.SelectionChangeCommitted+=async(s,e)=>{
                var item=targets.SelectedItem as AndroidTarget;
                if(busy||item==null||item.Connection.Id==pad.Id)return;
                var old=pad;pad=item.Connection;HighlightConnection();
                SetBusy(true);await Task.Run(()=>{old.DisconnectOwned();WifiHistory.Remember(item.Connection);});
                if(!IsDisposed){SetBusy(false);await ReadDevice(false,true);}
            };
            wired.Click+=async(s,e)=>{
                if(busy)return;
                var old=pad;pad=PadConnection.Usb;HighlightConnection();
                SetBusy(true);await Task.Run(()=>old.DisconnectOwned());
                if(!IsDisposed){SetBusy(false);await ReadDevice(false,true);}
            };
            wifi.Click+=async(s,e)=>{
                if(waiting){wifiRequested=true;waiting=false;action.Enabled=wifi.Enabled=false;return;}
                if(!busy)await ConfigureWifi(false);
            };
            outbound.Click+=async(s,e)=>{Direction(false);await RestoreIfNeeded();};
            inbound.Click+=(s,e)=>Direction(true);
            source.SelectedIndexChanged+=(s,e)=>SizeLabel();
            res.SelectedIndexChanged+=(s,e)=>SizeLabel();
            portrait.CheckedChanged+=(s,e)=>SizeLabel();
            scan.Click+=async(s,e)=>await ReadDevice(false);
            install.Click+=async(s,e)=>await ReadDevice(true);
            action.Click+=async(s,e)=>{
                if(waiting){waiting=false;action.Enabled=false;return;}
                await Toggle();
            };
            extend.Click+=async(s,e)=>{
                if(RootMonitor.Installed)ScreenMenu();
                else await Extend(false);
            };
            settings.Click+=(s,e)=>Process.Start("ms-settings:display");
            tick.Tick+=(s,e)=>Stats();
            recheck.Tick+=async(s,e)=>{
                if(busy)return;
                recheck.Stop();
                if(!closing&&!IsDisposed)await ReadDevice(false,true);
            };
            Shown+=async(s,e)=>{
                EnableTray();
                if(Environment.GetCommandLineArgs().Contains("--wifi")){
                    await ConfigureWifi(reverse);
                    if(!IsDisposed&&!reverse&&pad.Wireless&&Environment.GetCommandLineArgs().Contains("--extend")&&!managesScreen)await Extend(true);
                    return;
                }
                if(reverse && Environment.GetCommandLineArgs().Contains("--wait-for-pad")){
                    if(!await WaitForPad()){
                        if(wifiRequested&&!IsDisposed)await ConfigureWifi(true);
                        return;
                    }
                }
                await ReadDevice(false);
                if(!IsDisposed && !reverse && Environment.GetCommandLineArgs().Contains("--extend")&&!managesScreen)await Extend(true);
                if(!IsDisposed && reverse && Environment.GetCommandLineArgs().Contains("--mirror"))await Toggle();
            };
            FormClosing+=(s,e)=>{
                waiting=false;
                if(streaming){closing=true;e.Cancel=true;StopActive();}
            };
            FormClosed+=(s,e)=>{
                if(tray!=null){tray.Visible=false;tray.Dispose();trayMenu.Dispose();}
                tick.Dispose();recheck.Dispose();ReleaseScreen();pad.DisconnectOwned();
            };
            Populate(MonitorMode.Find());
            Direction(Environment.GetCommandLineArgs().Contains("--mirror"));
            foreach(string arg in Environment.GetCommandLineArgs()){
                if(arg.StartsWith("--size="))res.SelectedItem=arg.Substring(7)+" px";
                if(arg.StartsWith("--rate="))mbps.SelectedItem=arg.Substring(7)+" Mbps";
                if(arg.StartsWith("--fps="))fps.SelectedItem=arg.Substring(6)+" fps";
            }
            using(Graphics g=CreateGraphics()){
                float scale=Math.Min(g.DpiX/96f,(Screen.PrimaryScreen.WorkingArea.Height-65)/816f);
                if(Math.Abs(scale-1)>0.02){
                    Scale(new SizeF(scale,scale));
                    foreach(Control child in Controls){
                        Font old=child.Font;child.Font=new Font(old.FontFamily,old.Size*scale,old.Style,GraphicsUnit.Pixel);
                    }
                }
            }
        }
        void EnableTray(){
            trayMenu=new ContextMenuStrip();
            trayMenu.Items.Add("打开控制面板",null,(s,e)=>RestorePanel());
            showMirror=new ToolStripMenuItem("显示镜像窗口",null,(s,e)=>RestoreMirror());
            trayMenu.Items.Add(showMirror);
            trayMenu.Items.Add("全部收起到托盘",null,(s,e)=>{
                if(viewer!=null&&!viewer.IsDisposed){viewer.ReleaseInput();viewer.Hide();}
                Hide();
            });
            trayMenu.Items.Add(new ToolStripSeparator());
            stopStream=new ToolStripMenuItem("停止投屏",null,(s,e)=>{if(streaming)StopActive();});
            trayMenu.Items.Add(stopStream);
            trayMenu.Items.Add("退出 USBDisplay",null,(s,e)=>Close());
            trayMenu.Opening+=(s,e)=>{
                showMirror.Enabled=viewer!=null&&!viewer.IsDisposed;
                stopStream.Enabled=streaming&&!requestedStop;
                stopStream.Text=reverse?"停止镜像":"停止投屏";
            };
            tray=new NotifyIcon{Icon=Icon??SystemIcons.Application,Text="USBDisplay · 打开控制面板",ContextMenuStrip=trayMenu,Visible=true};
            tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreWindows();};
            tray.MouseDoubleClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreWindows();};
            Resize+=(s,e)=>{
                if(WindowState==FormWindowState.Minimized&&!closing&&!restoring)Hide();
            };
        }
        internal void RestoreWindows(){
            if(closing||IsDisposed)return;
            bool hidden=viewer!=null&&!viewer.IsDisposed&&(!viewer.Visible||viewer.WindowState==FormWindowState.Minimized);
            if(!Visible||WindowState==FormWindowState.Minimized||!hidden)RestorePanel();
            if(hidden)RestoreMirror();
        }
        void RestorePanel(){
            if(closing||IsDisposed)return;
            restoring=true;
            try{RestoreFromTray(FormWindowState.Normal);}
            finally{restoring=false;}
        }
        void RestoreMirror(){
            var w=viewer;
            if(closing||w==null||w.IsDisposed)return;
            restoring=true;
            try{w.RestoreFromTray(previousMirror);}
            finally{restoring=false;}
        }
        void AttachMirrorTray(MirrorWindow w){
            previousMirror=FormWindowState.Normal;
            w.Resize+=(s,e)=>{
                if(w.WindowState!=FormWindowState.Minimized){if(!restoring)previousMirror=w.WindowState;return;}
                if(!closing&&!restoring){w.ReleaseInput();w.Hide();}
            };
        }
        protected override void WndProc(ref Message m){
            base.WndProc(ref m);
            // Recheck links only after a hardware change. Never restart a stream.
            if(m.Msg==0x219 && m.WParam.ToInt64()==7 && recheck!=null && Visible && !closing && !IsDisposed){
                recheck.Stop();recheck.Start();
            }
        }
        void HighlightConnection(){
            foreach(Button b in new[]{wired,wifi}){
                bool active=(b==wifi)==pad.Wireless;
                b.BackColor=active?ink:pale;b.ForeColor=active?Color.White:teal;
            }
        }
        async Task ConfigureWifi(bool startMirror){
            SetBusy(true);
            recheck.Stop();
            var old=pad;
            using(var dialog=new WifiWindow(old)){
                if(dialog.ShowDialog(this)!=DialogResult.OK){
                    SetBusy(false);
                    if(!old.Wireless)await ReadDevice(false,true);
                    return;
                }
                pad=dialog.Selected;
            }
            HighlightConnection();
            usb.Text=pad.Label;
            if(old!=pad)await Task.Run(()=>old.DisconnectOwned());
            if(IsDisposed)return;
            SetBusy(false);
            await ReadDevice(false,true);
            if(!IsDisposed&&startMirror&&reverse&&ready)await Toggle();
        }
        void Populate(string preferred){
            Source old=source.SelectedItem as Source;
            string target=preferred??(old==null?null:old.Name);
            source.Items.Clear();source.Items.Add(new Source(null));
            int pos=0,number=0;
            string virtualName=MonitorMode.Find();
            // Human-facing consecutive numbers are independent of DXGI device
            // names. Always put the primary display first and the pad last.
            foreach(Screen s in Screen.AllScreens.OrderBy(x=>x.Primary?0:x.DeviceName==virtualName?2:1)
                    .ThenBy(x=>x.Bounds.Left).ThenBy(x=>x.Bounds.Top).ThenBy(x=>x.DeviceName)){
                int i=source.Items.Add(new Source(s,++number));if(s.DeviceName==target)pos=i;
            }
            source.SelectedIndex=pos;SizeLabel();
        }
        int SizeLimit {get{return new[]{1600,1920,1960,2400,2800}[res.SelectedIndex];}}
        Options GetOptions(){
            Source selected=(Source)source.SelectedItem;
            if(selected.Name==null&&profile!=null)
                selected=new Source(null){Area=new Rectangle(Point.Empty,profile.DisplaySize(SizeLimit,portrait.Checked))};
            return new Options(selected,SizeLimit,new[]{120,90,60,30}[fps.SelectedIndex],(mbps.SelectedIndex+1)*12,mode.SelectedIndex!=0){Direct=mode.SelectedIndex==1,Remote=remote.Checked,Fill=fill.Checked,
                Audio=sound.Checked,KeepSound=keepSound.Checked&&(!reverse||profile==null||profile.Sdk>=33)};
        }
        void AudioControls(){
            if(sound==null||busy)return;
            bool canKeep=!reverse||profile==null||profile.Sdk>=33;
            keepSound.Text=reverse?"设备同时播放":"电脑同时播放";
            keepSound.Enabled=sound.Checked&&canKeep;
            soundState.Text=!sound.Checked?"声音关闭":!canKeep?"仅电脑播放":keepSound.Checked?"两端播放":reverse?"仅电脑播放":"电脑将临时静音";
        }
        void Direction(bool input){
            if(busy)return;
            reverse=input;
            AudioControls();
            foreach(Control c in new Control[]{sourceTitle,source,portrait,extend,modeTitle,mode,settings,remote,fill})c.Visible=!reverse;
            foreach(Control c in new Control[]{reverseInfo,reverseMode,pin,full,control})c.Visible=reverse;
            foreach(Button b in new[]{inbound,outbound}){
                bool selected=(b==inbound)==reverse;
                b.BackColor=selected?teal:pale;b.ForeColor=selected?Color.White:teal;
            }
            sizeTitle.Text=reverse?"镜像最长边":"输出最长边";
            fpsTitle.Text=reverse?"电脑显示":"设备解码";
            action.Text=reverse?"开始镜像":"开始投屏";
            detail.ForeColor=muted;
            detail.Text=reverse?"解锁设备并保持亮屏，点击「开始镜像」。无需启动设备接收端。":"选择电脑屏幕投到设备。测试图不控制电脑。";
            SizeLabel();
        }
        void SizeLabel(){
            if(source.SelectedItem==null||codec==null)return;
            Options o=GetOptions();codec.Text=reverse?"自动":o.Width+" × "+o.Height;
            remote.Enabled=!busy && o.Source.Name!=null;
        }
        void SetBusy(bool value){
            busy=value;
            foreach(Control c in inputs)c.Enabled=!value;
            if(!value){SizeLabel();AudioControls();}
            action.Enabled=!value||streaming;
            if(!value){
                install.Enabled=ready;
                action.Enabled=ready;
                targets.Enabled=targets.Items.Count>1;
                bool installed=RootMonitor.Installed;
                extend.Enabled=ready||installed;
                extend.Text=installed?"虚拟屏管理 ▾":MonitorMode.HasVirtual()?"选择虚拟屏":"新建虚拟屏";
            }
        }
        void Fail(Exception ex){Tools.Log(ex.Message);detail.ForeColor=Color.Firebrick;detail.Text=Tools.Short(ex.Message);}
        // Explicit one-shot request only. After stop or lock there is
        // no unattended restart. The visible dashboard owns this wait.
        async Task<bool> WaitForPad(){
            SetBusy(true);waiting=true;
            action.Text="取消等待";action.Enabled=wifi.Enabled=true;
            usb.Text="USB  ·  等待连接";
            device.Text="等待 Android 手机或平板";
            detail.Text="接入数据线并解锁设备，或点击「Wi-Fi 连接」配对。连接后自动开始镜像。";
            bool ready=false;
            while(waiting&&!IsDisposed){
                ready=await Task.Run(()=>{
                    try{
                        var choices=AndroidTarget.List(PadConnection.Devices());
                        var target=AndroidTarget.Select(choices,PadConnection.Usb);
                        if(target==null)return false;
                        target.Connection.RequireAndroid();
                        Mirror.ValidateScreen(target.Connection);
                        return true;
                    }catch(IOException){return false;}
                    catch(System.ComponentModel.Win32Exception){return false;}
                });
                if(ready||!waiting||IsDisposed)break;
                await Task.Delay(1600);
            }
            if(IsDisposed)return false;
            ready=ready&&waiting;waiting=false;
            action.Text="开始镜像";SetBusy(false);
            if(!ready){
                detail.Text="已取消自动开始。可在连接后点击「开始镜像」。";
                device.Text="请连接 Android 设备";
            }
            return ready;
        }
        void FillTargets(List<AndroidTarget> choices,AndroidTarget selected){
            targets.BeginUpdate();
            try{
                targets.Items.Clear();
                if(selected==null)targets.Items.Add(choices.Count==0?"请连接 Android 设备":"请选择目标设备");
                foreach(var item in choices)targets.Items.Add(item);
                if(selected==null)targets.SelectedIndex=0;
                else targets.SelectedItem=selected;
            }finally{targets.EndUpdate();}
        }
        void ApplyProfile(AndroidProfile info){
            profile=info;
            if(lastTarget==pad.Id)return;
            lastTarget=pad.Id;
            var args=Environment.GetCommandLineArgs();
            if(!args.Any(x=>x.StartsWith("--size=")))res.SelectedItem=profile.RecommendedSize+" px";
            if(!args.Any(x=>x.StartsWith("--fps=")))fps.SelectedItem=profile.Fps+" fps";
            if(!args.Any(x=>x.StartsWith("--rate=")))mbps.SelectedItem=profile.RecommendedRate+" Mbps";
        }
        async Task ReadDevice(bool push,bool automatic=false){
            if(busy)return;
            SetBusy(true);ready=false;Populate(automatic?null:MonitorMode.Find());detail.ForeColor=muted;
            try{
                string listing=await Task.Run(()=>PadConnection.Devices());
                if(IsDisposed)return;
                var choices=AndroidTarget.List(listing);
                var selected=AndroidTarget.Select(choices,pad);
                FillTargets(choices,selected);
                if(selected==null){
                    usb.Text=pad.Name+"  ·  未就绪";
                    device.Text=listing.Contains("unauthorized")?"请在设备上允许 USB 调试":choices.Count>0?"在上方选择要连接的设备":"未找到已授权的 Android 设备";
                    detail.Text=choices.Count>0?"选择目标后再开始投屏或安装，已断开的设备不会被其他设备替代。":
                        "请接入 USB 数据线并允许调试，或点击「Wi-Fi 连接」配对手机或平板。";
                    return;
                }
                if(pad.Id==null)pad=selected.Connection;
                var info=await Task.Run(()=>AndroidProfile.Read(pad));
                if(IsDisposed)return;
                if(push&&profile!=null&&lastTarget==pad.Id&&profile.Code!=info.Code)
                    throw new IOException("所选设备发生变化，请刷新并核对设备后再安装。");
                ApplyProfile(info);selected.Model=info.Name;
                FillTargets(choices,selected);
                if(push){
                    detail.Text="安装中，请在所选设备上确认安装请求。";
                    await Task.Run(()=>pad.Install());
                }
                string state=await Task.Run(()=>pad.Check(false));
                if(IsDisposed)return;
                device.Text=state+"  ·  "+info.Version+(info.LongSide>0?"  ·  "+info.LongSide+" × "+info.ShortSide:"")+"  ·  推荐 "+info.Fps+" fps";
                UsbSpeed speed=pad.Wireless?new UsbSpeed(pad.Label,"无线卡顿时，建议先降低到 36 Mbps 或 24 Mbps。"):await Task.Run(()=>UsbSpeed.Detect(pad));
                if(IsDisposed)return;
                usb.Text=speed.Label;ready=true;
                string name=MonitorMode.Find();
                detail.Text=name!=null && name==((Source)source.SelectedItem).Name?"已选中独立扩展屏。点击开始投屏，使用时保留本窗口。":"点击「新建虚拟屏」按设备比例扩展桌面。测试图不控制电脑。";
                if(name==null&&RootMonitor.Installed)detail.Text="虚拟屏已保留。可在「虚拟屏管理」中启用，无需重新创建。";
                if(reverse)detail.Text="解锁设备并保持亮屏。镜像时无需安装或打开接收端。";
                else if(state==PadConnection.ReceiverUnknown)detail.Text="当前用户的接收端状态无法读取。可直接使用「手机 / 平板 → 电脑」，或在设备解锁后点刷新。";
                else if(state=="未安装接收端")detail.Text="电脑投到设备前请点「安装接收端」。设备投到电脑无需安装。";
                if(speed.Hint.Length!=0)detail.Text+="\n"+speed.Hint;
            }catch(Exception ex){
                if(IsDisposed)return;
                usb.Text=pad.Name+"  ·  未就绪";
                device.Text="请检查调试授权和连接状态";
                Fail(ex);
                if(push&&profile!=null&&lastTarget==pad.Id){
                    ready=true;usb.Text=pad.Label;
                    device.Text="接收端安装未完成，可直接镜像设备。";
                }
            }finally{if(!IsDisposed)SetBusy(false);}
            if(!IsDisposed)await RestoreIfNeeded();
        }
        void StopActive(){
            requestedStop=true;
            action.Enabled=false;
            if(link!=null)link.Cancel();
            if(viewer!=null&&!viewer.IsDisposed)viewer.ReleaseInput();
            if(mirror!=null)mirror.Cancel();
        }
        void Report(string message){
            if(!IsDisposed && IsHandleCreated)BeginInvoke(new Action(()=>{if(streaming&&!switching&&!closing&&!requestedStop)detail.Text=message;}));
        }
        void Stats(){
            Link l=link;Mirror m=mirror;
            if(l==null&&m==null)return;
            if(sound.Checked)soundState.Text=reverse?m.AudioStatus:l.Paused?"声音已暂停":l.AudioStatus;
            double dt=clock.Elapsed.TotalSeconds;clock.Restart();
            int f=reverse?m.Frames:l.Frames;
            long b=reverse?m.Bytes:l.Bytes;
            if(tray!=null){
                string info="USBDisplay · "+pad.Name+" · "+(reverse?"设备投电脑":l.Paused?"设备在后台，保持连接":"电脑投设备");
                if(tray.Text!=info)tray.Text=info;
            }
            if(!reverse && l.Paused){
                frames.Text="暂停";rate.Text="— Mbps";latency.Text="— ms";
                detail.Text="设备已切到后台，连接保持中。\n重新打开 USBDisplay 即可恢复画面和触控。";
                lastBytes=b;lastFrames=f;return;
            }
            if(f>0 && dt>0){
                frames.Text=((f-lastFrames)/dt).ToString("F0")+" fps";
                rate.Text=((b-lastBytes)*8/1000000.0/dt).ToString("F1")+" Mbps";
                int ms=reverse?m.VideoMs:l.PresentationMs;
                bool estimated=ms>=0;
                if(!estimated)ms=reverse?m.DecodeMs:l.FeedbackMs;
                latencyTitle.Text=estimated?"画面延迟（估算）":reverse?"本机解码耗时":"解码回执耗时";
                latency.Text=(ms<0?"—":ms.ToString())+" ms";
                if(reverse){
                    codec.Text=m.Width+" × "+m.Height;
                    detail.Text="设备 → 电脑   ·   "+(viewer!=null && viewer.ControlActive?"键鼠控制中":control.Checked && !m.ControlReady?"控制连接不可用":"仅查看")+"   ·   F11 全屏\n"+
                       (estimated?"延迟从设备视频帧时间戳算至电脑提交显示，不含屏幕扫描。":"校时暂不可用，仅显示收到视频帧后到电脑提交显示的耗时。");
                    if(viewer!=null&&!viewer.IsDisposed)viewer.ShowStats(m.Width,m.Height,frames.Text,latency.Text,estimated);
                }else{
                    Options o=GetOptions();
                    string from=l.FromDesktop?"桌面更新":"电脑发包";
                    detail.Text=l.PathName+"  ·  源 "+o.CaptureFps+" fps 上限  ·  设备 "+(l.PanelHz>0?l.PanelHz+" Hz":"检测中")+"  ·  "+l.TouchStatus+"\n"+
                       (estimated?from+"至设备呈现  ·  解码回执 "+l.FeedbackMs+" ms":"等待新画面或校时，仅显示传输往返和解码耗时。")+
                       (o.CaptureFps<o.Fps?"  ·  源屏刷新率偏低":o.Source.Name==null?"  ·  测试图":"");
                }
            }
            lastBytes=b;lastFrames=f;
        }
        async Task Toggle(){
            if(streaming){StopActive();return;}
            if(busy||!ready||pad.Id==null)return;
            Options o=GetOptions();detail.ForeColor=muted;
            if(!reverse && o.Source.Name!=null && (!o.Source.Valid() || Source.Refresh(o.Source.Name)!=o.Source.Hz)){
                Populate(MonitorMode.Find());detail.Text="显示设置已变化，已刷新屏幕列表，请核对后再开始。";return;
            }
            bool first;
            using(var session=new System.Threading.Mutex(false,@"Local\USBDisplay.PadAir.Stream",out first)){
                if(!first){detail.Text="另一个窗口正在投屏。请先在原窗口停止投屏，再切换方向。";return;}
                var backup=pad.Wireless?null:new WifiHandoff();
                try{
                    requestedStop=false;streaming=true;
                    SetBusy(true);action.Text=reverse?"停止镜像":"停止投屏";action.BackColor=ink;
                    if(backup!=null){
                        detail.Text="正在检查 USB 和同一台设备的 Wi-Fi 备用连接…";
                        var speed=await Task.Run(()=>{backup.Prepare(pad);return UsbSpeed.Detect(pad);});
                        usb.Text=speed.Label;
                        wifi.Text=backup.Ready?"Wi-Fi 备用已就绪":"Wi-Fi 备用未就绪";
                    }
                    if(reverse&&!requestedStop){
                        viewer=new MirrorWindow(StopActive,pin.Checked,full.Checked,control.Checked);
                        viewer.Text=profile.Name+"  ·  设备投到电脑";AttachMirrorTray(viewer);
                    }
                    while(!requestedStop){
                        var target=pad.Wireless?pad:backup.Cable;
                        if(reverse){
                            mirror=new Mirror(viewer.VideoHandle,SizeLimit,o.Fps,o.Rate,Report,control.Checked,target,o.Audio,o.KeepSound);
                            viewer.Bind(mirror);
                            if(!switching)viewer.Show();
                        }else link=new Link(o,Report,target);
                        switching=false;lastBytes=lastFrames=0;clock.Restart();tick.Start();
                        IOException error=null;
                        try{
                            if(reverse)await Task.Run(()=>mirror.Run());
                            else await Task.Run(()=>link.Run());
                        }catch(IOException ex){error=ex;}
                        if(requestedStop||error==null)break;
                        if(pad.Wireless||(reverse?mirror.Frames:link.Frames)==0)throw error;
                        switching=true;tick.Stop();
                        if(viewer!=null){viewer.ReleaseInput();viewer.Bind(null);}
                        link=null;mirror=null;
                        frames.Text="— fps";rate.Text="— Mbps";latency.Text="— ms";
                        detail.Text="正在检查 USB 连接和备用 Wi-Fi…";
                        var next=await Task.Run(()=>backup.AfterDisconnect(()=>requestedStop));
                        if(requestedStop)break;
                        if(next==null)throw error;
                        if(!reverse&&(!o.Source.Valid()||(o.Source.Name!=null&&Source.Refresh(o.Source.Name)!=o.Source.Hz)))
                            throw new IOException("屏幕布局已改变，已停止切换。请重新选择投屏画面。");
                        pad=next;backup.TransferOwnership();HighlightConnection();
                        lastTarget=pad.Id;
                        var updated=targets.Items.OfType<AndroidTarget>().Where(x=>x.Connection.Id!=backup.Cable.Id&&x.Connection.Id!=pad.Id).ToList();
                        var selected=new AndroidTarget(pad,profile.Name);updated.Add(selected);FillTargets(updated,selected);
                        wifi.Text="Wi-Fi 连接…";usb.Text=pad.Label;
                        detail.Text="USB 已拔出，正在通过 Wi-Fi 恢复投屏…";
                        Tools.Log("USB removed, resuming "+(reverse?"mirror":"display")+" over verified Wi-Fi");
                    }
                    detail.Text=reverse?"镜像已停止。":"投屏已停止。";
                }
                catch(Exception ex){
                    if(!requestedStop)Fail(ex);
                    else detail.Text=reverse?"镜像已停止。":"投屏已停止。";
                }
                tick.Stop();link=null;mirror=null;switching=false;
                try{
                    if(backup!=null&&backup.Ready)await Task.Run(()=>backup.Dispose());
                }finally{
                    streaming=false;wifi.Text="Wi-Fi 连接…";
                    if(tray!=null)tray.Text="USBDisplay · 打开控制面板";
                    if(viewer!=null){viewer.Finish();viewer.Dispose();viewer=null;}
                    SetBusy(false);action.Text=reverse?"开始镜像":"开始投屏";action.BackColor=teal;
                    frames.Text="— fps";rate.Text="— Mbps";latency.Text="— ms";latencyTitle.Text="画面延迟（估算）";
                    if(closing)BeginInvoke(new Action(Close));
                }
            }
        }
    }
    static class Program {
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [STAThread] public static int Main(string[] args){
            SetProcessDpiAwarenessContext(new IntPtr(-4));
#if PORTABLE
            try{Portable.Prepare(args.Length>0&&(args[0]=="--screen"||args[0]=="--remove-screen"));}
            catch(Exception ex){
                if(!args.Contains("--self-test"))
                    MessageBox.Show("投屏组件准备失败。请检查可用磁盘空间和文件权限。\n"+ex.Message,
                        "USBDisplay",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 3;
            }
#endif
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            if(args.Length>0&&(args[0]=="--screen"||args[0]=="--remove-screen")){
                int pid,width,height;
                if(args[0]=="--remove-screen")return args.Length==2&&int.TryParse(args[1],out pid)?Virtual.Run(pid,0,0,true):2;
                if(args.Length!=4||!int.TryParse(args[1],out pid)||!int.TryParse(args[2],out width)||!int.TryParse(args[3],out height))return 2;
                return Virtual.Run(pid,width,height,false);
            }
            if(args.Length==1&&args[0]=="--self-test")return Tests.Run();
            // Opening the EXE again also recovers a hidden panel. Keep command-line
            // launches independent (mirror, tests and the elevated screen helper).
            bool first;
            using(var wake=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,@"Local\USBDisplay.PadAir.Restore",out first)){
                if(!first&&args.Length==0){wake.Set();return 0;}
                using(var form=new Dashboard()){
                    System.Threading.RegisteredWaitHandle listener=null;
                    if(first)form.Shown+=(s,e)=>{
                        listener=System.Threading.ThreadPool.RegisterWaitForSingleObject(wake,(o,t)=>{
                            try{form.BeginInvoke(new Action(form.RestoreWindows));}
                            catch(InvalidOperationException){}
                        },null,-1,false);
                    };
                    try{Application.Run(form);}
                    finally{if(listener!=null)listener.Unregister(null);}
                }
            }
            return 0;
        }
    }
}
