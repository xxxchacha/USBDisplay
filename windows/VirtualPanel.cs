using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace UsbDisplay {
    internal sealed partial class Dashboard {
        ScreenLayout layout=ScreenLayout.Load();
        bool restoreChecked,managesScreen;
        async Task RestoreIfNeeded(){
            if(restoreChecked||busy||!ready||reverse||closing||IsDisposed)return;
            restoreChecked=true;
            if(!layout.Resume||!RootMonitor.Installed)return;
            await Extend(true);
        }
        void ScreenMenu(){
            if(busy)return;
            var menu=new ContextMenuStrip();
            bool live=MonitorMode.Managed(true)!=null;
            if(live){
                menu.Items.Add("选中虚拟扩展屏",null,(s,e)=>Populate(MonitorMode.Managed(true)));
                var apply=menu.Items.Add("应用当前尺寸和刷新率",null,async(s,e)=>await Extend(false));
                apply.Enabled=ready;
                menu.Items.Add("暂时停用虚拟屏",null,async(s,e)=>await SuspendScreen());
            }else menu.Items.Add("启用已保存的虚拟屏",null,async(s,e)=>await Extend(true));
            var keep=new ToolStripMenuItem("退出后保持扩展桌面"){Checked=layout.Keep};
            keep.Click+=(s,e)=>{
                bool before=layout.Keep;layout.Keep=!before;
                if(live){MonitorMode.Capture(layout);layout.Resume=true;managesScreen=true;}
                if(!layout.Save()){layout.Keep=before;detail.Text="无法保存设置，请检查用户目录权限。";return;}
                detail.Text=layout.Keep?"退出程序后，Windows 仍会把虚拟屏当作可用桌面。":"退出时停用扩展桌面，设备保留。下次连接时自动恢复。";
            };
            menu.Items.Add(new ToolStripSeparator());menu.Items.Add(keep);
            menu.Items.Add("移除虚拟屏…",null,async(s,e)=>await RemoveScreen());
            menu.Closed+=(s,e)=>{if(IsHandleCreated)BeginInvoke(new Action(menu.Dispose));else menu.Dispose();};
            menu.Show(extend,0,extend.Height);
        }
        async Task<bool> RunHelper(bool remove,Size size){
            string pid=Process.GetCurrentProcess().Id.ToString();
            string args=remove?"--remove-screen "+pid:"--screen "+pid+" "+size.Width+" "+size.Height;
            Virtual.VerifyFiles();
            using(var helper=Process.Start(new ProcessStartInfo(Application.ExecutablePath,args){UseShellExecute=true,Verb="runas"})){
                if(helper==null)throw new IOException("无法启动虚拟屏助手。");
                await Task.Run(()=>helper.WaitForExit());
                if(helper.ExitCode!=0)throw new IOException(remove?"虚拟屏未移除。":"虚拟屏未启用，请检查 Windows 提示。");
                return !IsDisposed&&!closing;
            }
        }
        async Task<string> WaitForScreen(bool active){
            for(int i=0;i<30&&!IsDisposed&&!closing;i++){
                string name=MonitorMode.Managed(active);
                if(name!=null)return name;
                await Task.Delay(200);
            }
            return null;
        }
        async Task Extend(bool requested){
            if(busy||closing||IsDisposed)return;
            bool installed=RootMonitor.Installed;
            bool useSaved=installed&&requested;
            if(!useSaved&&(!ready||profile==null))return;
            if(!installed&&MonitorMode.HasVirtual()){
                var other=MonitorMode.Find();
                if(other!=null)Populate(other);
                detail.Text=other!=null?"已选中现有虚拟屏，不会再创建一块。":"检测到其他虚拟屏。请在 Windows 显示设置中启用扩展。";
                return;
            }
            Size size=useSaved?layout.Bounds.Size:profile.DisplaySize(SizeLimit,portrait.Checked);
            int hz=useSaved?layout.Hz:Math.Max(60,GetOptions().Fps);
            if(!installed&&!requested&&MessageBox.Show(
                "创建 "+size.Width+" × "+size.Height+"、"+hz+" Hz 虚拟扩展屏。首次创建需 Windows 管理员确认。以后复用同一块屏幕。退出时默认停用桌面，可在「虚拟屏管理」中更改或移除。继续吗？",
                "创建可复用的虚拟屏",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)return;
            SetBusy(true);detail.ForeColor=muted;
            try{
                if(!installed){
                    detail.Text="正在首次创建虚拟屏…";
                    if(!await RunHelper(false,size))return;
                    layout.Bounds=new Rectangle(0,0,size.Width,size.Height);layout.Hz=hz;
                    layout.Resume=true;layout.Save();
                }
                detail.Text="正在恢复虚拟扩展屏…";
                string name=MonitorMode.Managed(true);
                if(name==null){
                    // Enumeration may lag driver registration. Never install a
                    // second device merely because its desktop is disconnected.
                    for(int i=0;i<30&&!IsDisposed&&!closing;i++){
                        name=MonitorMode.Managed(true);
                        if(name!=null||MonitorMode.Managed(false)!=null)break;
                        await Task.Delay(200);
                    }
                    if(IsDisposed||closing)return;
                    if(name==null&&MonitorMode.Restore(layout))name=await WaitForScreen(true);
                }
                if(IsDisposed||closing)return;
                if(name==null){
                    detail.Text="虚拟设备已保留，Windows 尚未启用桌面。请在「显示设置」选择扩展这些显示器，再点刷新。";
                    return;
                }
                bool changed=useSaved||MonitorMode.Apply(name,size,hz);
                managesScreen=true;restoreChecked=true;layout.Resume=true;
                await Task.Delay(400);
                if(IsDisposed||closing)return;
                if(!MonitorMode.Capture(layout))throw new IOException("虚拟屏布局已变化，请点刷新。");
                bool saved=layout.Save();
                if(useSaved){
                    portrait.Checked=layout.Bounds.Height>layout.Bounds.Width;
                    if(!Environment.GetCommandLineArgs().Any(x=>x.StartsWith("--size="))){
                        string choice=Math.Max(layout.Bounds.Width,layout.Bounds.Height)+" px";
                        if(res.Items.Contains(choice))res.SelectedItem=choice;
                    }
                }
                Populate(name);
                string current=layout.Bounds.Width+" × "+layout.Bounds.Height+"  ·  "+layout.Hz+" Hz";
                detail.Text=!saved?"虚拟屏已启用，但布局保存失败。":!changed?"未提供该模式，当前为 "+current+"。可在显示设置中调整。":
                    (installed?"已复用虚拟屏  ·  ":"虚拟屏已保存  ·  ")+current+"\n"+
                    (layout.Keep?"退出后保持扩展桌面。":"退出时自动停用桌面，下次连接时恢复。");
            }catch(System.ComponentModel.Win32Exception ex){
                if(ex.NativeErrorCode==1223)detail.Text="已取消管理员授权。";else Fail(ex);
            }catch(Exception ex){if(!IsDisposed)Fail(ex);}
            finally{if(!IsDisposed)SetBusy(false);}
        }
        async Task SuspendScreen(){
            if(busy)return;
            SetBusy(true);
            try{
                bool before=layout.Resume;layout.Resume=false;
                if(!MonitorMode.Suspend(layout)){
                    layout.Resume=before;layout.Save();
                    detail.Text="未能停用虚拟屏，请在 Windows 显示设置中断开该显示器。";return;
                }
                managesScreen=false;
                await WaitForScreen(false);
                if(IsDisposed)return;
                Populate(null);
                detail.Text="已停用扩展桌面。下次在「虚拟屏管理」中启用原屏幕。";
            }catch(Exception ex){Fail(ex);}
            finally{if(!IsDisposed)SetBusy(false);}
        }
        async Task RemoveScreen(){
            if(busy||!RootMonitor.Installed)return;
            if(MessageBox.Show("将移除 USBDisplay 创建的虚拟显示设备。请先移走上面的窗口。保留驱动包，再次创建时需要管理员确认。确定移除吗？",
                "移除虚拟屏",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
            SetBusy(true);
            try{
                if(!await RunHelper(true,Size.Empty))return;
                managesScreen=false;layout=new ScreenLayout();layout.Save();
                await Task.Delay(450);
                if(IsDisposed)return;
                Populate(null);detail.Text="已移除本程序的虚拟屏。";
            }catch(System.ComponentModel.Win32Exception ex){
                if(ex.NativeErrorCode==1223)detail.Text="已取消移除。";else Fail(ex);
            }catch(Exception ex){if(!IsDisposed)Fail(ex);}
            finally{if(!IsDisposed)SetBusy(false);}
        }
        void ReleaseScreen(){
            if(!managesScreen)return;
            try{
                bool first;
                using(var session=new System.Threading.Mutex(false,@"Local\USBDisplay.PadAir.Stream",out first)){
                    if(!first)return;
                    if(!MonitorMode.Capture(layout))return;
                    if(layout.Keep)layout.Save();
                    else if(!MonitorMode.Suspend(layout))Tools.Log("Virtual screen retained; Windows did not detach its desktop");
                }
            }catch(Exception ex){Tools.Log("Screen layout: "+ex.Message);}
        }
    }
}
