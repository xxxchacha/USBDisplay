using System;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Win32;
using System.IO;
using System.Threading;
using System.Security.Cryptography;

namespace UsbDisplay {
    // Separate UAC helper. Only driver staging and software-device lifetime run here.
    internal static class Virtual {
        static readonly string folder=Path.Combine(Tools.Root,"driver");
        static void Verify(string name,string hash){
            using(var f=File.OpenRead(Path.Combine(folder,name)))
            using(var h=SHA256.Create()){
                if(BitConverter.ToString(h.ComputeHash(f)).Replace("-","")!=hash)
                    throw new InvalidDataException("虚拟显示驱动校验失败 · "+name);
            }
        }
        public static void VerifyFiles(){
            Verify("MttVDD.cat","EE3501E3120210E16CF198B57CAC55B23F4AD41A58F597199D99C47D6A5F5AC8");
            Verify("MttVDD.inf","2CB2BBF71A3174BC37E5E12BE245EB8B767B6B3AAC0AB2B36DA55CCC61F943B9");
            Verify("MttVDD.dll","B0E39E6EA01171F1DCA7B047D09100400F40883CE6A4FE1B37EB80AC095D7828");
        }
        public static int Run(int pid,int width,int height,bool remove){
            if(!remove&&!PadModes.Allowed(width,height))return 2;
            try{
                bool first;
                using(var guard=new Mutex(true,@"Global\USBDisplay.PadAir.MttVDD",out first))
                using(Process owner=Process.GetProcessById(pid)){
                    if(!first)throw new IOException("虚拟屏助手已在运行。");
                    string exe=owner.MainModule.FileName;
                    if(exe!=Application.ExecutablePath)return 2;
                    if(owner.HasExited)return 2;
                    if(remove){
                        if(!RootMonitor.Installed)return 0;
                        if(MonitorMode.IsPrimaryVirtual())throw new IOException("请先将实体显示器设为主屏。");
                        RootMonitor.Remove();
                        for(int i=0;i<20&&RootMonitor.Installed;i++)Thread.Sleep(150);
                        if(RootMonitor.Installed)throw new IOException("Windows 正在移除虚拟设备，请稍后刷新。");
                        PadModes.CleanSaved();
                        return 0;
                    }
                    if(RootMonitor.Installed)return 0;
                    if(MonitorMode.HasVirtual())throw new IOException("检测到已有虚拟屏，请直接使用。");
                    VerifyFiles();
                    using(Process p=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe"),
                        "/add-driver \""+Path.Combine(folder,"MttVDD.inf")+"\""){CreateNoWindow=true,UseShellExecute=false})){
                        p.WaitForExit();
                        if(p.ExitCode!=0)throw new IOException("Windows 未能添加驱动，代码 "+p.ExitCode+"。请检查系统签名提示或通过官方工具安装。");
                    }
                    if(owner.HasExited)return 2;
                    using(var modes=new PadModes(width,height)){
                        RootMonitor.Attach();
                        modes.Retain();
                    }
                }
                return 0;
            }catch(Exception ex){MessageBox.Show(ex.Message,"USBDisplay · 虚拟屏",MessageBoxButtons.OK,MessageBoxIcon.Warning);return 1;}
        }
    }
    // MttVDD reads its legacy mode list at device start. Leave any pre-existing
    // driver settings untouched, and clean up only a verified file created by this helper on explicit removal.
    sealed class PadModes:IDisposable {
        const string Folder=@"C:\VirtualDisplayDriver";
        const string FileName=Folder+@"\option.txt";
        readonly string Contents;
        internal static bool Allowed(int width,int height){
            return width>=320&&height>=320&&Math.Max(width,height)>=640&&Math.Max(width,height)<=2800&&
                Math.Min(width,height)<=1840&&width%2==0&&height%2==0;
        }
        internal static string Build(int width,int height){
            if(!Allowed(width,height))throw new ArgumentException("虚拟屏尺寸无效");
            var entries=new System.Collections.Generic.List<string>();
            foreach(string size in new[]{width+","+height,height+","+width,"1960,1288","1920,1080","1920,864",
                "1728,1080","1440,1080","1288,1960","1080,1920","864,1920","1080,1728","1080,1440","1680,1104","2240,1472","2800,1840","2560,1440","3840,2160"}){
                foreach(int fps in new[]{120,90,60}){
                    string mode=size+","+fps;
                    if(!entries.Contains(mode))entries.Add(mode);
                }
            }
            return "1\r\n"+string.Join("\r\n",entries)+"\r\n";
        }
        // Save ownership in the machine hive, not in a user-writable file.
        // A user's existing option.txt or XML is never adopted or replaced.
        const string Settings=@"SOFTWARE\USBDisplay\VirtualScreen";
        bool retained;
        public void Retain(){
            if(owned==null)return;
            retained=true;
            using(var record=Registry.LocalMachine.CreateSubKey(Settings)){
                record.SetValue("Modes",Contents,RegistryValueKind.String);
                record.SetValue("CreatedFolder",created?1:0,RegistryValueKind.DWord);
            }
        }
        public static void CleanSaved(){
            using(var record=Registry.LocalMachine.OpenSubKey(Settings)){
                if(record==null)return;
                string saved=record.GetValue("Modes") as string;
                if(!string.IsNullOrEmpty(saved)&&File.Exists(FileName)&&
                    (File.GetAttributes(Folder)&FileAttributes.ReparsePoint)==0&&
                    (File.GetAttributes(FileName)&FileAttributes.ReparsePoint)==0&&
                    new FileInfo(FileName).Length==saved.Length&&File.ReadAllText(FileName)==saved){
                    File.Delete(FileName);
                    if(object.Equals(record.GetValue("CreatedFolder"),1)&&Directory.GetFileSystemEntries(Folder).Length==0)
                        Directory.Delete(Folder,false);
                }
            }
            Registry.LocalMachine.DeleteSubKey(Settings,false);
        }
        FileStream owned;
        bool created;
        public PadModes(int width,int height){
            Contents=Build(width,height);
            try{
                if(File.Exists(FileName)||File.Exists(Folder+@"\vdd_settings.xml"))return;
                created=!Directory.Exists(Folder);
                Directory.CreateDirectory(Folder);
                if((File.GetAttributes(Folder)&FileAttributes.ReparsePoint)!=0)return;
                owned=new FileStream(FileName,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                byte[] bytes=System.Text.Encoding.ASCII.GetBytes(Contents);
                owned.Write(bytes,0,bytes.Length);owned.Flush(true);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        public void Dispose(){
            if(owned==null)return;
            owned.Dispose();
            if(retained)return;
            try{
                if((File.GetAttributes(Folder)&FileAttributes.ReparsePoint)!=0 ||
                   (File.GetAttributes(FileName)&FileAttributes.ReparsePoint)!=0)return;
                if(File.ReadAllText(FileName)==Contents)File.Delete(FileName);
                if(created)Directory.Delete(Folder,false);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
