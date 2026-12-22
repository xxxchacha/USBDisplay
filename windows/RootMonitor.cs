using System;
using System.IO;
using System.Text;
using Microsoft.Win32;
using System.ComponentModel;
using System.Threading;
using System.Runtime.InteropServices;
namespace UsbDisplay {
    static class RootMonitor {
        [StructLayout(LayoutKind.Sequential)]
        struct Info {public int size;public Guid cls;public uint inst;public IntPtr reserved;}
        // One stable, application-specific PnP instance. Never select a device
        // for removal by its friendly name, driver or Windows display number.
        internal const string Instance=@"ROOT\USBDisplayVirtual\0000";
        internal const string Hardware=@"Root\MttVDD";
        const string ClassId="4d36e968-e325-11ce-bfc1-08002be10318";
        const string api="setupapi.dll";
        [DllImport(api,CharSet=CharSet.Unicode,SetLastError=true)]static extern bool SetupDiOpenDeviceInfoW(IntPtr set,string id,IntPtr parent,int flags,ref Info info);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Locate_DevNodeW(out uint node,string id,int flags);
        internal static bool Matches(string instance,string cls,string[] ids){
            return string.Equals(instance,Instance,StringComparison.OrdinalIgnoreCase)&&
                string.Equals(cls,"{"+ClassId+"}",StringComparison.OrdinalIgnoreCase)&&
                ids!=null&&ids.Length==2&&string.Equals(ids[0],Hardware,StringComparison.OrdinalIgnoreCase)&&
                string.Equals(ids[1],"MttVDD",StringComparison.OrdinalIgnoreCase);
        }
        internal static bool Installed {
            get{
                try{
                    using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\"+Instance)){
                        return key!=null&&Matches(Instance,key.GetValue("ClassGUID") as string,key.GetValue("HardwareID") as string[]);
                    }
                }catch(UnauthorizedAccessException){return false;}catch(System.Security.SecurityException){return false;}
            }
        }
        internal static bool Running {
            get{
                uint node,state,problem;
                return Installed&&CM_Locate_DevNodeW(out node,Instance,0)==0&&
                    CM_Get_DevNode_Status(out state,out problem,node,0)==0&&(state&8)!=0;
            }
        }
        [DllImport(api,SetLastError=true)]static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid cls,IntPtr parent);
        [DllImport(api,CharSet=CharSet.Unicode,SetLastError=true)]static extern bool SetupDiCreateDeviceInfoW(IntPtr set,string name,ref Guid cls,string desc,IntPtr hwnd,uint flags,ref Info info);
        [DllImport(api,CharSet=CharSet.Unicode,SetLastError=true)]static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set,ref Info info,int key,byte[] val,int len);
        [DllImport(api,SetLastError=true)]static extern bool SetupDiCallClassInstaller(int action,IntPtr set,ref Info info);
        [DllImport(api,SetLastError=true)]static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("newdev.dll",SetLastError=true)]static extern bool DiInstallDevice(IntPtr hwnd,IntPtr set,ref Info info,IntPtr driver,uint flags,out bool reboot);
        [DllImport("cfgmgr32.dll")]static extern int CM_Get_DevNode_Status(out uint state,out uint problem,uint instance,uint flags);
        static void Check(bool ok,string op){
            if(!ok){
                int err=Marshal.GetLastWin32Error();
                throw new IOException(op+" · 0x"+err.ToString("X8")+" "+new Win32Exception(err).Message);
            }
        }
        public static void Remove(){
            if(!Installed)return;
            Guid cls=new Guid(ClassId);
            IntPtr set=SetupDiCreateDeviceInfoList(ref cls,IntPtr.Zero);
            Check(set!=new IntPtr(-1),"SetupDiCreateDeviceInfoList");
            try{
                Info info=new Info{size=Marshal.SizeOf(typeof(Info))};
                Check(SetupDiOpenDeviceInfoW(set,Instance,IntPtr.Zero,0,ref info),"SetupDiOpenDeviceInfo");
                if(info.cls!=cls||!Installed)throw new IOException("无法确认设备归属，已取消移除。");
                Check(SetupDiCallClassInstaller(5,set,ref info),"DIF_REMOVE");
            }finally{SetupDiDestroyDeviceInfoList(set);}
        }
        public static void Attach(){
            if(Installed)return;
            Guid cls=new Guid(ClassId);
            IntPtr set=SetupDiCreateDeviceInfoList(ref cls,IntPtr.Zero);
            Check(set!=new IntPtr(-1),"SetupDiCreateDeviceInfoList");
            Info info=new Info{size=Marshal.SizeOf(typeof(Info))};
            bool registered=false,committed=false;
            try {
                Check(SetupDiCreateDeviceInfoW(set,Instance,ref cls,"USBDisplay Virtual Screen",IntPtr.Zero,0,ref info),"SetupDiCreateDeviceInfo");
                byte[] ids=Encoding.Unicode.GetBytes("Root\\MttVDD\0MttVDD\0\0");
                Check(SetupDiSetDeviceRegistryPropertyW(set,ref info,1,ids,ids.Length),"HardwareId");
                Check(SetupDiCallClassInstaller(0x19,set,ref info),"DIF_REGISTERDEVICE");
                registered=true;
                bool reboot;
                Check(DiInstallDevice(IntPtr.Zero,set,ref info,IntPtr.Zero,0,out reboot),"DiInstallDevice");
                uint state=0,problem=0;
                for(int i=0;i<60;i++){
                    if(CM_Get_DevNode_Status(out state,out problem,info.inst,0)==0 && (state&8)!=0 && Installed){
                        committed=true;return;
                    }
                    Thread.Sleep(250);
                }
                throw new IOException("虚拟显示设备未启动，设备问题代码 "+problem+(reboot?"。Windows 请求重启。":""));
            }finally{
                try{if(registered&&!committed)Check(SetupDiCallClassInstaller(5,set,ref info),"DIF_REMOVE");}
                finally{SetupDiDestroyDeviceInfoList(set);}
            }
        }
    }
}
