using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace UsbDisplay {
    internal sealed class MirrorDecoder:IDisposable {
        const string Lib="MirrorVideo.dll";
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)]static extern int view_new(IntPtr hwnd,out IntPtr session);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)]static extern int view_packet(IntPtr session,byte[] packet,int length,long pts,out long shown,out int width,out int height);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)]static extern void view_free(IntPtr session);
        IntPtr handle;
        static void Require(int hr){
            if(hr<0)throw new IOException("电脑解码或显示失败 0x"+hr.ToString("X8"));
        }
        public MirrorDecoder(IntPtr window){Require(view_new(window,out handle));}
        public long Decode(byte[] packet,int length,long pts,out int width,out int height){
            if(length<=0||length>packet.Length)throw new InvalidDataException();
            long shown;
            Require(view_packet(handle,packet,length,pts,out shown,out width,out height));
            return shown;
        }
        public void Dispose(){if(handle!=IntPtr.Zero){view_free(handle);handle=IntPtr.Zero;}}
    }

    internal sealed class Mirror {
        const string ServerHash="7ADB82C9634E015DF3B34D7EEF44A2A0FDE4CD2A5D302A886E438E47F15C1739";
        readonly IntPtr window;
        readonly PadConnection pad;
        readonly int size,fps,rate;
        readonly Action<string> report;
        readonly bool enableControl;
        readonly bool audio,duplicate;
        internal volatile MirrorSound SoundTrack;
        public string VolumeLabel {get{return SoundTrack==null?"":SoundTrack.VolumeLabel;}}
        public string AudioStatus {get{return SoundTrack==null?(audio?"声音连接中":""):VolumeLabel!=""?VolumeLabel:SoundTrack.Status;}}
        volatile TcpClient video,controls;
        volatile bool stopping;
        volatile string fault,serverMessage;
        int frames,guardBusy;
        long bytes;
        public volatile int Width,Height;
        public int Frames {get{return Volatile.Read(ref frames);}}
        public long Bytes {get{return Interlocked.Read(ref bytes);}}
        readonly DelayMeter delay=new DelayMeter(),local=new DelayMeter();
        public int VideoMs {get{return delay.Value;}}
        public int DecodeMs {get{return local.Value;}}
        public Mirror(IntPtr handle,int maxSize,int maxFps,int mbps,Action<string> onStatus,bool enableControl=false,PadConnection connection=null,bool audio=false,bool duplicate=false){
            this.audio=audio;this.duplicate=duplicate;
            pad=connection??PadConnection.Usb;
            this.enableControl=enableControl;
            window=handle;size=maxSize;fps=maxFps;rate=mbps;report=onStatus;
        }
        public static string Verify(){
            string file=Path.Combine(Tools.Root,"scrcpy-server.jar");
            using(var input=File.OpenRead(file))
            using(var hash=SHA256.Create()){
                if(BitConverter.ToString(hash.ComputeHash(input)).Replace("-","")!=ServerHash)
                    throw new IOException("设备采集组件校验失败，请重新解压完整安装包。");
            }
            return file;
        }
        internal static void ValidateScreen(PadConnection pad){
            if(!Source.Unlocked())throw new IOException("电脑已锁定，已停止镜像");
            string state=pad.Cmd("shell \"dumpsys power | grep -m1 mWakefulness=; dumpsys window policy | grep -m1 showing=\"",3500);
            if(!state.Contains("mWakefulness=Awake")||!state.Contains("showing=false"))throw new IOException("请解锁设备并保持亮屏，再启动镜像。");
        }
        void Guard(object state){
            if(stopping || Interlocked.Exchange(ref guardBusy,1)!=0)return;
            try{ValidateScreen(pad);}
            catch(Exception ex){
                if(!stopping){fault=ex.Message;CloseSocket();}
            }finally{Interlocked.Exchange(ref guardBusy,0);}
        }
        public bool ControlReady {get{return controls!=null && !stopping && Frames>0;}}
        // Only the UI thread writes. The second ADB connection carries no video.
        public void SendInput(byte[] packet){
            var c=controls;
            if(c==null||stopping||Frames==0)return;
            try{c.GetStream().Write(packet,0,packet.Length);}
            catch(Exception ex){
                controls=null;
                try{c.Close();}catch{}
                if(!stopping)Tools.Log("Control: "+ex.Message);
            }
        }
        void CloseSocket(){
            if(SoundTrack!=null)SoundTrack.Cancel();
            var c=controls;controls=null;
            if(c!=null)try{c.Close();}catch{}
            var socket=video;if(socket!=null)try{socket.Close();}catch{}
        }
        public void Cancel(){stopping=true;CloseSocket();}
        void Check(){
            if(stopping)throw new OperationCanceledException();
            if(fault!=null)throw new IOException(fault);
        }
        NetworkStream Connect(int port,Process worker){
            Stopwatch sw=Stopwatch.StartNew();
            while(sw.ElapsedMilliseconds<10000){
                Check();
                if(worker.HasExited)break;
                var c=new TcpClient(AddressFamily.InterNetwork);
                video=c;
                try{
                    c.NoDelay=true;c.ReceiveTimeout=1500;
                    c.Connect(IPAddress.Loopback,port);
                    var s=c.GetStream();
                    if(s.ReadByte()==0){c.ReceiveTimeout=10000;return s;}
                }catch(SocketException){}catch(IOException){}
                c.Close();Thread.Sleep(90);
            }
            Check();
            throw new IOException("设备采集未启动。"+Tools.Short(serverMessage??"请检查调试连接和屏幕锁定状态。"));
        }
        void Receive(Stream s,MirrorDecoder decoder,DeviceClock clock){
            const int max=8*1024*1024;
            byte[] b=new byte[max],h=new byte[12];
            Avc.Read(s,h,0,4);
            if(Avc.BE(h,0,4)!=0x68323634)throw new InvalidDataException("设备无法输出 H.264 视频");
            int extra=0;
            bool session=false;
            while(!stopping){
                Check();
                Avc.Read(s,h,0,12);
                int n=Avc.BE(h,8,4);
                // Protocol v5.1 uses the high three bits for session, config and IDR.
                if((h[0]&128)!=0){
                    int w=Avc.BE(h,4,4);
                    if(w<16||n<16||w>4096||n>4096)throw new InvalidDataException("镜像尺寸无效");
                    extra=0;session=true;continue;
                }
                if(!session||n<1||n>max-extra)throw new InvalidDataException("镜像视频包长度异常");
                Avc.Read(s,b,extra,n);
                long received=Stopwatch.GetTimestamp();
                Interlocked.Add(ref bytes,n+12);
                if((h[0]&64)!=0){
                    extra+=n;
                    if(extra>262144)throw new InvalidDataException("镜像编码配置异常");
                    continue;
                }
                long pts=((long)(Avc.BE(h,0,4)&0x1fffffff)<<32)|(uint)Avc.BE(h,4,4);
                int width,height;
                long shown=decoder.Decode(b,n+extra,pts,out width,out height);
                extra=0;
                if(shown<0)continue;
                double now=DeviceClock.Now;
                Width=width;Height=height;
                local.Add(now-received*1000.0/Stopwatch.Frequency);
                if(shown>0 && shown<long.MaxValue/1000){
                    double sample=now-clock.ToWindows(shown*1000);
                    if(!double.IsNaN(sample)&&sample>=0 && sample<3000)delay.Add(sample);
                }
                if(Interlocked.Increment(ref frames)==1)report("设备画面已连接");
            }
        }
        public void Run(){
            string token=Guid.NewGuid().ToString("N");
            string scid=(BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(),0)&0x7fffffff).ToString("x8");
            string jar="/data/local/tmp/ud-view-"+token+".jar";
            Process worker=null;Timer guard=null;
            int port=0;
            bool pushed=false;
            try{
                report("检查设备和 "+pad.Name+" 连接…");
                pad.RequireAndroid();
                ValidateScreen(pad);Check();
                string server=Verify();
                using(var decoder=new MirrorDecoder(window))
                using(var clock=new DeviceClock(null,pad)){
                    report("启动设备画面采集…");
                    pad.Cmd("push \""+server+"\" "+jar,10000);pushed=true;Check();
                    port=int.Parse(pad.Cmd("forward tcp:0 localabstract:scrcpy_"+scid));
                    string args="shell -T chmod 444 "+jar+" \"&&\" CLASSPATH="+jar+
                        " app_process / com.genymobile.scrcpy.Server 5.1 scid="+scid+
                        " log_level=warn video=true video_codec=h264 "+
                        (audio?"audio=true audio_codec=raw "+(duplicate?"audio_source=playback audio_dup=true":"audio_source=output"):"audio=false")+
                        " control="+(enableControl?"true":"false")+" clipboard_autosync=false"+
                        " power_on=false cleanup=false send_device_meta=false tunnel_forward=true max_size="+size+
                        " max_fps="+fps+" video_bit_rate="+(rate*1000000);
                    worker=new Process{StartInfo=pad.Info(args)};
                    DataReceivedEventHandler log=(sender,e)=>{if(!String.IsNullOrWhiteSpace(e.Data))serverMessage=Tools.Short(e.Data);};
                    worker.OutputDataReceived+=log;worker.ErrorDataReceived+=log;
                    worker.Start();worker.BeginOutputReadLine();worker.BeginErrorReadLine();
                    var s=Connect(port,worker);
                    if(audio){Check();SoundTrack=new MirrorSound(port,clock,()=>VideoMs,pad);}
                    if(enableControl){
                        Check();
                        var c=new TcpClient(AddressFamily.InterNetwork){NoDelay=true,SendTimeout=180};
                        controls=c;
                        c.Connect(IPAddress.Loopback,port);
                    }
                    guard=new Timer(Guard,null,1400,1600);
                    Check();
                    pad.Cmd("shell rm -f "+jar,3000);pushed=false;
                    Receive(s,decoder,clock);
                }
            }catch(Exception ex){
                if(!stopping){
                    string reason=fault??(ex is EndOfStreamException?"设备画面已中断，请检查 "+pad.Name+" 连接。"+(serverMessage??""):ex.Message);
                    Tools.Log("Mirror: "+reason);throw new IOException(reason);
                }
            }finally{
                stopping=true;
                if(guard!=null)guard.Dispose();
                CloseSocket();
                if(SoundTrack!=null)SoundTrack.Dispose();
                if(worker!=null){
                    try{if(!worker.WaitForExit(1800))worker.Kill();}catch{}
                    worker.Dispose();
                }
                if(port>0)try{pad.Cmd("forward --remove tcp:"+port,3000);}catch{}
                if(pushed)try{pad.Cmd("shell rm -f "+jar,3000);}catch{}
            }
        }
    }
}
