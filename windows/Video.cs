using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Text;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;

namespace UsbDisplay {
    // Resolve names with DXGI instead of assuming DISPLAY9 means output_idx=8.
    internal static class Dxgi {
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Desc {
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string name;
            public int left,top,right,bottom,attached,rotation;
            public IntPtr monitor;
        }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumFn(IntPtr self,uint i,out IntPtr item);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetFn(IntPtr self,out Desc desc);
        static T Fn<T>(IntPtr x,int slot){
            IntPtr p=Marshal.ReadIntPtr(Marshal.ReadIntPtr(x),IntPtr.Size*slot);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p,typeof(T));
        }
        public static int Find(string name){
            Guid id=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            IntPtr f=IntPtr.Zero,a=IntPtr.Zero;
            try{
                if(CreateDXGIFactory1(ref id,out f)!=0||Fn<EnumFn>(f,12)(f,0,out a)!=0)return -1;
                for(uint i=0;i<32;i++){
                    IntPtr o;
                    if(Fn<EnumFn>(a,7)(a,i,out o)!=0)break;
                    try{
                        Desc d;
                        if(Fn<GetFn>(o,7)(o,out d)==0 && d.name==name && d.attached!=0 && d.rotation==1)return (int)i;
                    }finally{Marshal.Release(o);}
                }
            }finally{if(a!=IntPtr.Zero)Marshal.Release(a);if(f!=IntPtr.Zero)Marshal.Release(f);}
            return -1;
        }
    }
    internal class Source {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool EnumDisplaySettings(string name,int num,[In,Out]byte[] dm);
        public int Hz;
        public static int Refresh(string name){
            byte[] dm=new byte[220];dm[68]=220;
            return EnumDisplaySettings(name,-1,dm)?BitConverter.ToInt32(dm,184):0;
        }
        [DllImport("wtsapi32.dll")] static extern bool WTSQuerySessionInformationW(IntPtr server,int session,int cls,out IntPtr data,out int size);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
        public static bool Unlocked(){
            IntPtr p;int size;
            if(!WTSQuerySessionInformationW(IntPtr.Zero,-1,25,out p,out size))return false;
            try{return size>=20 && Marshal.ReadInt32(p)==1 && Marshal.ReadInt32(p,16)==1;}
            finally{WTSFreeMemory(p);}
        }
        public string Name, Label;
        Rectangle area;
        public Rectangle Area {get{lock(this)return area;}set{lock(this)area=value;}}
        public bool IsPadDisplay {get;private set;}
        public override string ToString(){return Label;}
        public static string DisplayLabel(int number,bool primary,bool pad,int width,int height,int hz){
            return "屏幕 "+number+"  "+(primary?"主屏":pad?"虚拟扩展屏":"扩展屏")+"   "+width+" × "+height+"   "+hz+" Hz";
        }
        public Source(Screen s,int number=0){
            if(s==null){Area=new Rectangle(0,0,2400,1576);Label="动态测试图   ·   不读取桌面";return;}
            Area=s.Bounds; Name=s.DeviceName;Hz=Refresh(Name);
            IsPadDisplay=!s.Primary && Name==MonitorMode.Find();
            if(number<=0)number=Array.FindIndex(Screen.AllScreens,item=>item.DeviceName==Name)+1;
            Label=DisplayLabel(number,s.Primary,IsPadDisplay,Area.Width,Area.Height,Hz);
        }
        public bool Valid(){
            return Name==null||Screen.AllScreens.Any(s=>s.DeviceName==Name && s.Bounds==Area);
        }
        // A position change keeps the same physical pixels and stream dimensions.
        // Never automatically switch to another output or to the primary screen.
        public bool RefreshOrigin(){
            if(!IsPadDisplay||Name!=MonitorMode.Find())return false;
            byte[] dm=new byte[220];dm[68]=220;
            if(!EnumDisplaySettings(Name,-1,dm)||BitConverter.ToInt32(dm,184)!=Hz)return false;
            Rectangle current=new Rectangle(BitConverter.ToInt32(dm,76),BitConverter.ToInt32(dm,80),
                BitConverter.ToInt32(dm,172),BitConverter.ToInt32(dm,176));
            if(current.Size!=Area.Size)return false;
            Area=current;
            return true;
        }
    }
    internal class Options {
        public Source Source;
        public int Width,Height,Fps,Rate;
        public bool Software,Direct=true,Fill=true,Remote;
        public bool Audio,KeepSound=true;
        public int CaptureFps {get{return Source.Hz>1?Math.Min(Fps,Source.Hz):Fps;}}
        public Options(Source source,int maxWidth,int fps,int rate,bool software){
            Source=source;Fps=fps;Rate=rate;Software=software;
            double k=Math.Min(1,Math.Min((double)maxWidth/Math.Max(source.Area.Width,source.Area.Height),1840.0/Math.Min(source.Area.Width,source.Area.Height)));
            Width=2*(int)Math.Round(k*source.Area.Width/2);
            Height=2*(int)Math.Round(k*source.Area.Height/2);
        }
        public IEnumerable<string> Inputs(){
            string vf=" -vf scale="+Width+":"+Height+":flags=fast_bilinear,format="+(Software?"yuv420p":"nv12");
            if(Source.Name==null){
                yield return "-re -f lavfi -i testsrc2=size="+Width+"x"+Height+":rate="+Fps+vf;yield break;
            }
            if(!Source.Valid())throw new IOException("屏幕布局已改变，请刷新列表");
            int idx=Dxgi.Find(Source.Name);
            if(idx>=0){
                string cap="-filter_complex ddagrab=output_idx="+idx+":framerate="+CaptureFps+":draw_mouse=1";
                if(!Software)yield return cap+",hwmap=derive_device=qsv,format=qsv,vpp_qsv=format=nv12:w="+Width+":h="+Height+":async_depth=1";
                yield return cap+",hwdownload,format=bgra"+vf.Replace(" -vf ",",");
            }
            Rectangle b=Source.Area;
            yield return "-f gdigrab -framerate "+CaptureFps+" -draw_mouse 1 -offset_x "+b.X+" -offset_y "+b.Y+" -video_size "+b.Width+"x"+b.Height+" -i desktop"+vf;
        }
        public string Args(string input){
            string encoder=Software?"libx264 -preset ultrafast -tune zerolatency":"h264_qsv -preset veryfast -async_depth 1 -look_ahead 0 -max_dec_frame_buffering 1";
            return "-hide_banner -nostdin -loglevel warning -filter_threads 3 -filter_complex_threads 3 -probesize 32 -analyzeduration 0 "+input+
                " -an -thread_queue_size 1 -fps_mode passthrough -c:v "+encoder+" -g "+CaptureFps+" -bf 0 -b:v "+Rate+
                "M -maxrate "+Rate+"M -bufsize "+(Rate*2000/CaptureFps)+"k -flush_packets 1 -flvflags no_duration_filesize -f flv pipe:1";
        }
    }
    // Use FLV length fields to send each encoded access unit immediately. No waiting
    // for next-frame start codes and no assumption about OS pipe read boundaries.
    internal static class Avc {
        public static int BE(byte[] b,int pos,int size){
            int v=0;for(int i=0;i<size;i++)v=(v<<8)|b[pos+i];return v;
        }
        public static void Put(byte[] b,int pos,int n){
            for(int j=3;j>=0;j--){b[pos+j]=(byte)n;n>>=8;}
        }
        public static void Read(Stream s,byte[] b,int pos,int count){
            while(count>0){int n=s.Read(b,pos,count);if(n==0)throw new EndOfStreamException("视频源已关闭");pos+=n;count-=n;}
        }
        static void Require(bool ok){if(!ok)throw new InvalidDataException("H.264 数据包格式错误");}
        public static int Relay(Stream input,Stream output,Func<bool> stop,Action<int> onSend,Action<int> beforeSend=null){
            byte[] header=new byte[13], b=new byte[4194304+16], config=new byte[262144];
            Read(input,header,0,13);
            Require(header[0]==70 && header[1]==76 && header[2]==86 && BE(header,5,4)==9);
            bool setup=false;int seq=0;
            while(!stop()){
                int first=input.ReadByte();if(first<0)break;
                header[0]=(byte)first;Read(input,header,1,10);
                int size=BE(header,1,3);
                Require(size>=0 && size<=4194304);
                // 5 FLV video bytes start at byte 3. The H.264 data starts at byte 8.
                Read(input,b,3,size+4);
                Require(BE(b,3+size,4)==size+11);
                if(first!=9)continue;
                Require(size>=5 && (b[3]&15)==7);
                int end=3+size;
                if(b[4]==2)break;
                if(b[4]==0){
                    Require(size>=12 && (b[12]&3)==3);
                    int src=13,dst=8;
                    for(int group=0;group<2;group++){
                        Require(src<end);
                        int count=b[src++]&(group==0?31:255);
                        Require(count>0);
                        for(int i=0;i<count;i++){
                            Require(src+2<=end);
                            int len=BE(b,src,2);src+=2;
                            Require(len>0 && src+len<=end && dst+4+len<=config.Length);
                            Put(config,dst,1);Buffer.BlockCopy(b,src,config,dst+4,len);
                            src+=len;dst+=len+4;
                        }
                    }
                    Put(config,0,dst-8);Put(config,4,0);
#if TIMING
                    Markers.Push(config,dst);
#endif
                    output.Write(config,0,dst);setup=true;
                }else{
                    Require(setup && b[4]==1 && end>8);
                    for(int p=8;p<end;){
                        Require(p+4<=end);
                        int n=BE(b,p,4);Require(n>0&&n<=end-p-4);
                        Put(b,p,1);p+=n+4;
                    }
                    Put(b,0,end-8);Put(b,4,++seq);
#if TIMING
                    Markers.Push(b,end);
#endif
                    if(beforeSend!=null)beforeSend(seq);
                    output.Write(b,0,end);
                    onSend(end);
                }
            }
            return seq;
        }
    }
}

