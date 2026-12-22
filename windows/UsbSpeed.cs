using System;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UsbDisplay {
    // Resolve the precise USB device by ADB serial. A USB 3 host controller can also
    // serve USB 2 devices. Only the per-connection state identifies the active link.
    internal sealed class UsbSpeed {
        const string Cfg="cfgmgr32.dll";
        const int UsbPresent=0x101, Address=0x1d;
        const uint Connection=274, Connector=278, ConnectionV2=279;
        [DllImport(Cfg,CharSet=CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int size,string filter,int flags);
        [DllImport(Cfg,CharSet=CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter,[Out] char[] list,int size,int flags);
        [DllImport(Cfg,CharSet=CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out int node,string id,int flags);
        [DllImport(Cfg)] static extern int CM_Get_Parent(out int node,int child,int flags);
        [DllImport(Cfg,CharSet=CharSet.Unicode)] static extern int CM_Get_Device_IDW(int node,StringBuilder b,int count,int flags);
        [DllImport(Cfg,CharSet=CharSet.Unicode)] static extern int CM_Get_DevNode_Registry_PropertyW(int node,int prop,out int type,out int value,ref int len,int flags);
        [DllImport(Cfg,CharSet=CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid cls,string id,[Out] char[] names,int count,int flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint create,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool DeviceIoControl(SafeFileHandle h,uint code,byte[] input,int insize,[Out] byte[] output,int outsize,out int count,IntPtr overlapped);

        public readonly string Label,Hint;
        public UsbSpeed(string label,string hint){Label=label;Hint=hint;}
        static byte[] Query(SafeFileHandle h,uint cmd,int port,int min){
            int len=cmd==ConnectionV2?16:4096;
            byte[] b=new byte[len],result=new byte[len];
            Buffer.BlockCopy(BitConverter.GetBytes(port),0,b,0,4);
            if(cmd==ConnectionV2){b[4]=16;b[8]=4;}
            int count;
            return DeviceIoControl(h,0x220000u|(cmd<<2),b,len,result,len,out count,IntPtr.Zero)
                   && count>=min && BitConverter.ToInt32(result,0)==port?result:null;
        }
        internal static UsbSpeed Describe(int speed,int flags,int companion){
            if((flags&4)!=0)return new UsbSpeed("USB 3.x  ·  10 Gbps+","已连接 SuperSpeedPlus。");
            if((flags&1)!=0 || speed==3)return new UsbSpeed("USB 3.x  ·  5 Gbps+","已连接 SuperSpeed。");
            if(speed==2)return new UsbSpeed("USB 2.0  ·  480 Mbps",companion==0?
                "当前插口未报告 USB 3.x 通道。可换 SS 接口和 5 Gbps 数据线，点刷新复查。":
                companion>0?"已检测到高速插口，连接仍为 USB 2.0。建议换 5 Gbps 数据线直连。":
                "当前为 USB 2.0。可用 5 Gbps 数据线直连电脑 SS 接口，点刷新复查。");
            if(speed==1||speed==0)return new UsbSpeed("USB  ·  低速连接","带宽较低，请换 USB 3.x 数据线和接口。");
            return Unknown();
        }
        public static UsbSpeed Unknown(){return new UsbSpeed("USB  ·  速率未知","");}
        public static UsbSpeed Detect(PadConnection pad=null){
            try{
                string serial=(pad??PadConnection.Usb).Cmd("get-serialno",2500);
                int n;
                if(String.IsNullOrWhiteSpace(serial) || CM_Get_Device_ID_List_SizeW(out n,"USB",UsbPresent)!=0 || n<2 || n>1048576)return Unknown();
                char[] list=new char[n];
                if(CM_Get_Device_ID_ListW("USB",list,n,UsbPresent)!=0)return Unknown();
                foreach(string id in new string(list).Split('\0')){
                    var match=System.Text.RegularExpressions.Regex.Match(id,@"(?i)^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})\\(.+)$");
                    if(!match.Success||!String.Equals(match.Groups[3].Value,serial,StringComparison.OrdinalIgnoreCase))continue;
                    ushort vendor=Convert.ToUInt16(match.Groups[1].Value,16),product=Convert.ToUInt16(match.Groups[2].Value,16);
                    int node,parent,port,kind,len=4;
                    if(CM_Locate_DevNodeW(out node,id,0)!=0 || CM_Get_Parent(out parent,node,0)!=0 ||
                       CM_Get_DevNode_Registry_PropertyW(node,Address,out kind,out port,ref len,0)!=0 ||
                       kind!=4 || len!=4 || port<1 || port>255)continue;
                    StringBuilder hub=new StringBuilder(256);
                    if(CM_Get_Device_IDW(parent,hub,hub.Capacity,0)!=0)continue;
                    Guid cls=new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8");
                    char[] names=new char[4096];
                    if(CM_Get_Device_Interface_ListW(ref cls,hub.ToString(),names,names.Length,0)!=0)continue;
                    string path=new string(names).Split('\0')[0];
                    if(path.Length==0)continue;
                    using(SafeFileHandle h=CreateFileW(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero)){
                        if(h.IsInvalid)continue;
                        byte[] info=Query(h,Connection,port,35);
                        if(info==null||BitConverter.ToUInt16(info,12)!=vendor||BitConverter.ToUInt16(info,14)!=product||BitConverter.ToInt32(info,31)!=1)continue;
                        byte[] v2=Query(h,ConnectionV2,port,16), props=Query(h,Connector,port,16);
                        return Describe(info[23],v2==null?0:BitConverter.ToInt32(v2,12),props==null?-1:BitConverter.ToUInt16(props,14));
                    }
                }
            }catch(Exception){/* Optional diagnostics must never prevent a stream. */}
            return Unknown();
        }
    }
}
