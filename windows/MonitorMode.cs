using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace UsbDisplay {
    internal static class MonitorMode {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Device {
            public int size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string description;
            public int flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string id;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string path;
        }
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string parent,int index,ref Device d,int flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string name,int index,[In,Out] byte[] dm);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int ChangeDisplaySettingsEx(string name,byte[] dm,IntPtr hwnd,uint flags,IntPtr parameter);
        const int Active=1,Primary=4;
        const uint Update=1,Test=2;
        const int Position=0x20,SizeFields=0x180000,Frequency=0x400000;
        static IEnumerable<Device> Adapters(){
            for(int j=0;j<64;j++){
                Device d=new Device{size=Marshal.SizeOf(typeof(Device))};
                if(!EnumDisplayDevices(null,j,ref d,0))break;
                if(string.Equals(d.id,RootMonitor.Hardware,StringComparison.OrdinalIgnoreCase))yield return d;
            }
        }
        public static string Find(){
            return Adapters().Where(d=>(d.flags&(Active|Primary))==Active).Select(d=>d.name).FirstOrDefault();
        }
        public static bool HasVirtual(){return Adapters().Any();}
        public static bool IsPrimaryVirtual(){return Adapters().Any(d=>(d.flags&Primary)!=0);}
        public static string Managed(bool active){
            if(!RootMonitor.Running)return null;
            var all=Adapters().ToList();
            if(all.Count!=1||(all[0].flags&Primary)!=0||((all[0].flags&Active)!=0)!=active)return null;
            return all[0].name;
        }
        public static bool Capture(ScreenLayout layout){
            string name=Managed(true);
            if(name==null)return false;
            var dm=new byte[220];dm[68]=220;
            if(!EnumDisplaySettings(name,-1,dm))return false;
            var rect=new Rectangle(BitConverter.ToInt32(dm,76),BitConverter.ToInt32(dm,80),
                BitConverter.ToInt32(dm,172),BitConverter.ToInt32(dm,176));
            int hz=BitConverter.ToInt32(dm,184);
            if(rect.Width<=0||rect.Height<=0||hz<20)return false;
            layout.Bounds=rect;layout.Hz=hz;return true;
        }
        internal static byte[] Request(Rectangle rect,int hz){
            var dm=new byte[220];dm[68]=220;
            Set(dm,72,Position|SizeFields|(hz>0?Frequency:0));
            Set(dm,76,rect.Left);Set(dm,80,rect.Top);
            Set(dm,172,rect.Width);Set(dm,176,rect.Height);Set(dm,184,hz);
            return dm;
        }
        static bool Change(string name,bool fromActive,byte[] dm){
            return name!=null&&name==Managed(fromActive)&&ChangeDisplaySettingsEx(name,dm,IntPtr.Zero,Test,IntPtr.Zero)==0&&
                name==Managed(fromActive)&&ChangeDisplaySettingsEx(name,dm,IntPtr.Zero,Update,IntPtr.Zero)==0;
        }
        public static bool Suspend(ScreenLayout layout){
            string name=Managed(true);
            if(name==null||!Screen.AllScreens.Any(s=>s.Primary&&s.DeviceName!=name)||!Capture(layout)||!layout.Save())return false;
            return Change(name,true,Request(Rectangle.Empty,0));
        }
        public static bool Restore(ScreenLayout layout){
            if(Managed(true)!=null)return true;
            string name=Managed(false);
            if(name==null)return false;
            var desks=Screen.AllScreens.Where(s=>s.DeviceName!=name).Select(s=>s.Bounds).ToArray();
            if(desks.Length==0)return false;
            var rect=new Rectangle(layout.Position(desks),layout.Bounds.Size);
            return Change(name,false,Request(rect,layout.Hz))||
                DisplayPaths.Restore(name,rect,layout.Hz)||
                Change(name,false,Request(rect,0));
        }
        static void Set(byte[] buf,int pos,int value){Buffer.BlockCopy(BitConverter.GetBytes(value),0,buf,pos,4);}
        public static bool Apply(string name,System.Drawing.Size size,int fps){
            foreach(int hz in new[]{120,90,60}){
                if(hz>Math.Max(fps,60))continue;
                if(SetMode(name,size.Width,size.Height,hz))return true;
            }
            return false;
        }
        static bool SetMode(string name,int width,int height,int hz){
            if(name==null||name!=Managed(true))return false;
            byte[] dm=new byte[220];dm[68]=220;
            if(!EnumDisplaySettings(name,-1,dm))return false;
            if(BitConverter.ToInt32(dm,184)==hz&&BitConverter.ToInt32(dm,172)==width&&BitConverter.ToInt32(dm,176)==height)return true;
            Set(dm,72,0x00580000);Set(dm,172,width);Set(dm,176,height);Set(dm,184,hz);
            return ChangeDisplaySettingsEx(name,dm,IntPtr.Zero,2,IntPtr.Zero)==0 &&
                   name==Managed(true) && ChangeDisplaySettingsEx(name,dm,IntPtr.Zero,Update,IntPtr.Zero)==0 &&
                   EnumDisplaySettings(name,-1,dm) && BitConverter.ToInt32(dm,184)==hz &&
                   BitConverter.ToInt32(dm,172)==width && BitConverter.ToInt32(dm,176)==height;
        }
    }
}
