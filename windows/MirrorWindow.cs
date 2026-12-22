using System;
using System.Drawing;
using System.Windows.Forms;

namespace UsbDisplay {
    internal sealed class MirrorWindow:TrayForm {
        sealed class VideoPanel:Panel {
            public VideoPanel(){SetStyle(ControlStyles.Opaque|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.Selectable,true);
                TabStop=true;ImeMode=ImeMode.Disable;
            }
            protected override bool IsInputKey(Keys key){return (key&Keys.Alt)==0 || base.IsInputKey(key);}
            protected override void OnPaint(PaintEventArgs e){}
            protected override void OnPaintBackground(PaintEventArgs e){}
        }
        readonly VideoPanel picture=new VideoPanel();
        readonly Label summary=new Label();
        readonly Button back=new Button(),home=new Button(),recent=new Button(),control=new Button();
        readonly PadInput input;
        Mirror link;
        bool enabled,available;
        public bool ControlActive {get{return enabled && link!=null && link.ControlReady;}}
        public void Bind(Mirror mirror){link=mirror;}
        readonly Button full=new Button(),pin=new Button();
        readonly Action cancel;
        readonly int barHeight;
        bool fullscreen,finished;
        Rectangle oldBounds;
        FormWindowState previous;
        int videoWidth,videoHeight;
        public IntPtr VideoHandle {get{return picture.Handle;}}
        public MirrorWindow(Action stop,bool pinned,bool startFull,bool canControl){
            enabled=available=canControl;
            input=new PadInput(b=>{if(link!=null && enabled)link.SendInput(b);});
            cancel=stop;
            AutoScaleMode=AutoScaleMode.None;
            KeyPreview=true;
            Text="USBDisplay  ·  设备投到电脑";
            BackColor=Color.FromArgb(9,20,28);ForeColor=Color.White;
            float scale;
            using(Graphics g=CreateGraphics())scale=g.DpiX/96f;
            Font=new Font("Microsoft YaHei UI",14*scale,FontStyle.Regular,GraphicsUnit.Pixel);
            StartPosition=FormStartPosition.Manual;
            barHeight=(int)(44*scale);
            Screen target=Screen.PrimaryScreen;
            bool maximize=false;
            foreach(string arg in Environment.GetCommandLineArgs())
                foreach(Screen screen in Screen.AllScreens)
                    if(arg=="--maximize-on="+screen.DeviceName){target=screen;maximize=true;}
            var area=target.WorkingArea;
            MinimumSize=new Size(Math.Min(area.Width,(int)(640*scale)),Math.Min(area.Height,(int)(250*scale)));
            int w=(int)Math.Min(area.Width*.70,area.Height*.76*35/23);
            ClientSize=new Size(w,(int)Math.Round(w*23.0/35)+barHeight);
            Location=new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
            var bar=new Panel{Dock=DockStyle.Bottom,Height=barHeight,BackColor=Color.FromArgb(15,37,49)};
            summary.Text="正在连接设备…";
            summary.TextAlign=ContentAlignment.MiddleLeft;summary.ForeColor=Color.FromArgb(212,234,235);
            summary.Padding=new Padding((int)(14*scale),0,0,0);summary.AutoEllipsis=true;summary.Dock=DockStyle.Fill;
            foreach(Button b in new[]{back,home,recent,control,pin,full}){
                b.Width=(int)((b==control?96:b==pin||b==full?84:56)*scale);b.Dock=DockStyle.Right;b.FlatStyle=FlatStyle.Flat;
                b.BackColor=Color.FromArgb(19,57,68);b.ForeColor=Color.White;b.FlatAppearance.BorderSize=0;
                b.Cursor=Cursors.Hand;b.TabStop=false;
                b.Click+=(s,e)=>picture.Focus();
            }
            pin.Click+=(s,e)=>SetPinned(!TopMost);
            full.Click+=(s,e)=>SetFull(!fullscreen);
            full.Text="全屏 F11";
            SetPinned(pinned);
            back.Text="返回";home.Text="主页";recent.Text="任务";
            back.Click+=(s,e)=>Navigate(4);
            home.Click+=(s,e)=>Navigate(3);
            recent.Click+=(s,e)=>Navigate(187);
            control.Click+=(s,e)=>{
                if(!available)return;
                ReleaseInput();enabled=!enabled;RefreshControls();
            };
            bar.Controls.Add(summary);
            foreach(Button b in new[]{back,home,recent,control,pin,full})bar.Controls.Add(b);
            RefreshControls();
            picture.Dock=DockStyle.Fill;
            picture.DoubleClick+=(s,e)=>{if(!enabled)SetFull(!fullscreen);};
            picture.MouseDown+=PointerDown;
            picture.MouseMove+=(s,e)=>{if(input.Pressed)Drag(e.Location,2);};
            picture.MouseUp+=(s,e)=>{
                if(e.Button!=MouseButtons.Left)return;
                if(input.Pressed)Drag(e.Location,1);
                picture.Capture=false;
            };
            picture.MouseCaptureChanged+=(s,e)=>{if(!picture.Capture)input.ReleasePointer();};
            picture.MouseWheel+=(s,e)=>{
                Point p;Size size;
                if(MapPoint(e.Location,false,out p,out size))input.Wheel(p,size,e.Delta,(ModifierKeys&Keys.Shift)!=0);
            };
            Controls.Add(picture);Controls.Add(bar);
            KeyDown+=(s,e)=>{
                if(e.KeyCode==Keys.F11 || (e.KeyCode==Keys.Enter && e.Alt)){
                    SetFull(!fullscreen);e.SuppressKeyPress=true;
                }else if(e.KeyCode==Keys.Escape){
                    if(fullscreen)SetFull(false);else if(enabled)Navigate(4);else Close();
                    e.SuppressKeyPress=true;
                }else if(ControlActive && picture.Focused)e.Handled=input.Keyboard(e,true);
            };
            KeyUp+=(s,e)=>{if(ControlActive)e.Handled=input.Keyboard(e,false);};
            Deactivate+=(s,e)=>ReleaseInput();
            picture.LostFocus+=(s,e)=>ReleaseInput();
            Shown+=(s,e)=>{
                if(maximize)WindowState=FormWindowState.Maximized;
                if(startFull)SetFull(true);
                picture.Focus();
            };
            FormClosing+=(s,e)=>{
                ReleaseInput();
                if(!finished && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;cancel();}
            };
        }
        void RefreshControls(){
            bool active=ControlActive;
            foreach(var b in new[]{home,back,recent}){b.Enabled=active;b.Visible=available;}
            control.Enabled=available && link!=null && link.ControlReady;
            control.Text=active?"控制中":enabled && link==null?"连接中":"仅查看";
            control.BackColor=active?Color.FromArgb(0,113,108):Color.FromArgb(46,68,79);
            control.AccessibleDescription=active?"点击切换为仅查看":"点击开启电脑控制设备";
        }
        void Navigate(int code){if(ControlActive && ContainsFocus)input.Tap(code);}
        bool MapPoint(Point point,bool clamp,out Point pos,out Size video){
            pos=Point.Empty;video=Size.Empty;
            if(!ControlActive||!ContainsFocus||!picture.Focused)return false;
            video=new Size(link.Width,link.Height);
            return PadInput.Map(picture.ClientSize,video,point,clamp,out pos);
        }
        void PointerDown(object sender,MouseEventArgs e){
            picture.Focus();
            Point p;Size size;
            if(!MapPoint(e.Location,false,out p,out size))return;
            if(e.Button==MouseButtons.Left){picture.Capture=true;input.Touch(0,p,size);}
            else if(e.Button==MouseButtons.Right)Navigate(4);
            else if(e.Button==MouseButtons.Middle)Navigate(3);
        }
        void Drag(Point point,int action){
            Point p;Size size;
            if(MapPoint(point,true,out p,out size))input.Touch(action,p,size);
            else input.ReleasePointer();
        }
        public void ReleaseInput(){
            input.Release();
            if(picture.Capture)picture.Capture=false;
        }
        void SetPinned(bool value){TopMost=value;pin.Text=value?"取消置顶":"置顶";}
        void SetFull(bool enable){
            if(enable==fullscreen)return;
            ReleaseInput();fullscreen=enable;
            if(enable){
                previous=WindowState;
                var screen=Screen.FromControl(this);
                WindowState=FormWindowState.Normal;oldBounds=Bounds;
                FormBorderStyle=FormBorderStyle.None;Bounds=screen.Bounds;
            }else{
                FormBorderStyle=FormBorderStyle.Sizable;Bounds=oldBounds;WindowState=previous;
            }
            full.Text=enable?"退出全屏":"全屏 F11";
        }
        public void ShowStats(int w,int h,string fps,string latency,bool estimate){
            RefreshControls();
            if(w<1||h<1)return;
            string field=estimate?"延迟约 ":"本机解码 ";
            string volume=link==null?"":link.VolumeLabel;
            summary.Text=(volume!=""?volume+"  ·  ":"")+field+latency+"  ·  "+fps+
                (summary.Width>Font.Size*(volume!=""?32:23)?"  ·  "+w+" × "+h:"");
            if(w==videoWidth&&h==videoHeight)return;
            if(videoWidth>0)input.ReleasePointer();
            bool rotated=(w>h)!=(videoWidth>=videoHeight);
            videoWidth=w;videoHeight=h;
            if(rotated&&!fullscreen&&WindowState==FormWindowState.Normal){
                var area=Screen.FromControl(this).WorkingArea;
                double k=Math.Min(area.Width*.69/w,area.Height*.77/h);
                ClientSize=new Size((int)(w*k),(int)(h*k)+barHeight);
                Location=new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
            }
        }
        public void Finish(){finished=true;Close();}
    }
}
