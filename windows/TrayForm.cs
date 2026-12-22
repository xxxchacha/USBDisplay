using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsbDisplay {
    internal class TrayForm:Form {
        const int SwRestore=9;
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int mode);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        public void RestoreFromTray(FormWindowState state){
            if(IsDisposed)return;
            if(!Visible)Show();
            if(WindowState==FormWindowState.Minimized){
                ShowWindow(Handle,SwRestore);
                WindowState=state;
            }
            if(WindowState==FormWindowState.Normal){
                // A display may have disappeared since this window was hidden.
                var grip=new Rectangle(Left,Top,Width,Math.Min(Height,40));
                bool reachable=Array.Exists(Screen.AllScreens,s=>{
                    var visible=Rectangle.Intersect(grip,s.Bounds);
                    return visible.Width>=80&&visible.Height>=12;
                });
                if(!reachable){
                    var area=Screen.PrimaryScreen.WorkingArea;
                    Location=new Point(area.Left+Math.Max(0,(area.Width-Width)/2),area.Top+Math.Max(0,(area.Height-Height)/2));
                }
            }
            BringToFront();Activate();SetForegroundWindow(Handle);
            if(GetForegroundWindow()!=Handle){
                // The shell's overflow popup may still own activation while
                // handling the mouse-up. Retry after this callback returns.
                BeginInvoke(new Action(()=>{
                    if(IsDisposed||!Visible||WindowState==FormWindowState.Minimized)return;
                    if(GetForegroundWindow()!=Handle){
                        if(!TopMost){TopMost=true;TopMost=false;}
                        BringToFront();Activate();SetForegroundWindow(Handle);
                    }
                    LogRestore();
                }));
            }else LogRestore();
        }
        void LogRestore(){
            Tools.Log("Tray restore "+GetType().Name+" visible="+Visible+" state="+WindowState+" foreground="+(GetForegroundWindow()==Handle));
        }
    }
}
