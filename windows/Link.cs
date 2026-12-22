using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Windows.Forms;

namespace UsbDisplay {
    internal static class Tools {
#if PORTABLE
        static Tools(){}
        public static readonly string Root=Portable.Root,Data=Portable.Data;
#else
        public static readonly string Root=AppDomain.CurrentDomain.BaseDirectory,Data=Root;
#endif
        public static readonly string FF=Path.Combine(Root,"ffmpeg.exe");
        public static readonly string Apk=Path.Combine(Root,"USBDisplay.apk");
        public static readonly string Adb=FindAdb();
        public static string FindAdb(){
#if PORTABLE
            return Path.Combine(Root,"adb.exe");
#else
            foreach(string s in new[]{@"C:\software\vivo\pcsuite\adb_41\adb.exe",Path.Combine(Root,"adb.exe"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Android\Sdk\platform-tools\adb.exe")})
                if(File.Exists(s))return s;
            return "adb.exe";
#endif
        }
        public static ProcessStartInfo Info(string exe,string args){
            return new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8};
        }
        public static string Short(string s){return s.Length<170?s:s.Substring(0,167)+"…";}
        public static void Log(string s){
            try{lock(typeof(Tools)){File.AppendAllText(Path.Combine(Data,"USBDisplay.log"),DateTime.Now.ToString("s")+" "+s+Environment.NewLine);}}catch{}
        }
    }
    internal sealed class Link {
        readonly Options options;
        readonly PadConnection pad;
        readonly Action<string> report;
        volatile bool stopping;
        volatile Process encoder;
        volatile TcpClient client;
        volatile string fault;
        volatile TouchBridge touch;
        public string TouchStatus {get{
            var t=touch;
            if(t==null)return "仅观看";
            if(t.Error!=0)return "触控错误 "+t.Error;
            return t.Count==0?"触控已开启":t.Count+" 指触控";
        }}
        int sent,decoded,acknowledged,restartVideo,pingPending;
        static readonly byte[] heartbeat={255,255,255,255,0,0,0,0};
        public volatile bool Paused;
        public bool CanPause {get{return Decoder.Contains(" BG1");}}
        void WaitForScreen(int seq,bool enforceLimit){
            if(seq==0)return;
            while(true){
                Check();
                lock(pace){
                    if(!Paused){
                        if(!enforceLimit||seq-1-acknowledged<3)return;
                        Monitor.Wait(pace,40);continue;
                    }
                }
                // Only the video writer sends heartbeats. A packet can never
                // interrupt an H.264 access unit, even during a fast app switch.
                // Do not queue pings while Android has frozen the process.
                if(Interlocked.Exchange(ref pingPending,1)==0)
                    client.GetStream().Write(heartbeat,0,heartbeat.Length);
                lock(pace){if(Paused)Monitor.Wait(pace,800);}
            }
        }
        readonly object pace=new object();
        public volatile int PanelHz;
        readonly long[] timestamps=new long[256];
        int roundtrip;
        public int FeedbackMs {get{return Volatile.Read(ref roundtrip);}}
        volatile ForwardTiming timing;
        public int PresentationMs {get{return timing==null?-1:timing.Value;}}
        public bool FromDesktop {get{return timing!=null&&timing.FromDesktop;}}
        long bytes;
        public int Frames {get{return Volatile.Read(ref decoded);}}
        public long Bytes {get{return Interlocked.Read(ref bytes);}}
        public string PathName="",Decoder="";
        internal volatile ForwardSound SoundTrack;
        public string AudioStatus {get{return SoundTrack==null?(options.Audio?"请更新接收端":""):SoundTrack.Status;}}
        public Link(Options opts,Action<string> status,PadConnection connection=null){pad=connection??PadConnection.Usb;options=opts;report=status;}
        public void Cancel(){
            stopping=true;
            Shutdown();
        }
        void Shutdown(){
            lock(pace)Monitor.PulseAll(pace);
            try{if(client!=null)client.Close();}catch{}
            if(touch!=null)touch.Dispose();
            try{if(encoder!=null&&!encoder.HasExited)encoder.Kill();}catch{}
        }
        void Abort(string reason){
            if(stopping||fault!=null)return;
            fault=reason;Shutdown();
        }
        void Check(){
            if(stopping)throw new OperationCanceledException();
            if(fault!=null)throw new IOException(fault);
        }
        bool RefreshOrigin(){
            if(!options.Direct||!options.Software||!options.Source.IsPadDisplay)return false;
            return touch!=null?touch.RefreshOrigin():options.Source.RefreshOrigin();
        }
        void Recover(FastCapture capture){
            report("显示布局有变化，正在恢复原虚拟屏…");
            for(int attempt=0;attempt<12;attempt++){
                Thread.Sleep(120);Check();
                if(!Source.Unlocked())throw new IOException("电脑已锁屏，已停止投屏");
                if(!RefreshOrigin())continue;
                try{capture.Reopen();Tools.Log("Recovered original virtual output");return;}
                catch(IOException){Check();}
            }
            throw new IOException("原虚拟屏已关闭或尺寸变化，请刷新并重新选择画面。");
        }
        void BeforeCapture(int seq){
            Check();
            // Let DXGI coalesce changes when the link or the decoder falls behind.
            // A complete H.264 prediction chain must reach the decoder in order.
            WaitForScreen(seq,true);
        }
        void BeforeSend(int seq){
            Check();
            if(Paused && timing!=null && !timing.FromDesktop)WaitForScreen(seq,false);
            long stamp=Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref timestamps[seq&255],stamp);
            if(timing!=null&&!timing.FromDesktop)timing.Record(seq,stamp);
        }
        void Sent(int count){
            Interlocked.Increment(ref sent);Interlocked.Add(ref bytes,count);
        }
        NetworkStream Handshake(string key,int port){
            Stopwatch sw=Stopwatch.StartNew();
            byte[] b=new byte[32];
            while(sw.ElapsedMilliseconds<12500){
                Check();
                TcpClient c=new TcpClient(AddressFamily.InterNetwork);
                try{
                    c.NoDelay=true;c.ReceiveTimeout=800;c.SendTimeout=2000;c.SendBufferSize=131072;
                    c.Connect(IPAddress.Loopback,port);
                    NetworkStream s=c.GetStream();
                    Avc.Read(s,b,0,32);
                    if(Encoding.ASCII.GetString(b)!=key)throw new IOException("会话不匹配");
                    client=c;Check();return s;
                }catch(IOException){c.Close();}catch(SocketException){c.Close();}
                Thread.Sleep(160);
            }
            throw new IOException("设备未应答。请解锁设备，允许调试并检查接收端版本");
        }
        void Feedback(NetworkStream s){
            byte[] b=new byte[4];
            try{
                while(!stopping){
                    Avc.Read(s,b,0,4);
                    int seq=Avc.BE(b,0,4);
                    if(CanPause && (seq==-1001||seq==-1002||seq==-1003)){
                        Interlocked.Exchange(ref pingPending,0);
                        if(seq!=-1003){
                            lock(pace){
                                Paused=seq==-1001;
                                // Dropped frames may still have been in flight
                                // when the Android surface was destroyed.
                                acknowledged=Math.Max(acknowledged,Volatile.Read(ref sent));
                                if(!Paused)Interlocked.Exchange(ref restartVideo,1);
                                Monitor.PulseAll(pace);
                            }
                            Tools.Log(Paused?"Pad background: heartbeat only":"Pad foreground: resume video");
                        }
                        continue;
                    }
                    if(seq==-1000){
                        if(touch==null)throw new InvalidDataException("未启用触控");
                        touch.Receive(s);continue;
                    }
                    if(seq<=0){if(seq>=-240)PanelHz=-seq;continue;}
#if TIMING
                    Markers.Ack(seq);
#endif
                    long t=Interlocked.Read(ref timestamps[seq&255]);
                    double dt=(Stopwatch.GetTimestamp()-t)*1000.0/Stopwatch.Frequency;
                    if(t>0 && dt>=0 && dt<8000){
                        int old=FeedbackMs;
                        Volatile.Write(ref roundtrip,(int)Math.Round(old==0?dt:old*0.85+dt*0.15));
                    }
                    Interlocked.Increment(ref decoded);
                    lock(pace){
                        if(seq>acknowledged){acknowledged=seq;Monitor.Pulse(pace);}
                    }
                    int behind=Volatile.Read(ref sent)-seq;
                    if(behind>options.Fps/2)throw new IOException("画面积压，请降低码率或分辨率");
                }
            }catch(Exception ex){Abort("设备连接已结束 · "+ex.Message);}
        }
        public void Run(){
            int port=0;
            System.Threading.Timer watchdog=null;
            DeviceClock deviceClock=null;
            try{
                report("检查 "+pad.Name+" 连接…");
                if(options.Source.Name!=null&&!Source.Unlocked())throw new IOException("电脑已锁屏，请先解锁再采集桌面");
                pad.Check(true,options.Height>options.Width);
                string key=Guid.NewGuid().ToString("N");
                Check();
                port=int.Parse(pad.Cmd("forward tcp:0 localabstract:usbdisplay."+key));
                report("等待设备接收端…");
                bool remote=options.Remote && options.Source.Name!=null;
                pad.Cmd(PadConnection.ReceiverStart+" --es session "+key+
                    " --ez audio "+(options.Audio?"true":"false")+" --ez background true --ez portrait "+(options.Height>options.Width?"true":"false")+(pad.Wireless?" --es wifiEndpoint "+pad.Endpoint:"")+" --ez remote "+(remote?"true":"false")+" --ez fill "+(options.Fill?"true":"false"));
                NetworkStream s=Handshake(key,port);
                client.ReceiveTimeout=8000;
                byte[] hello=new byte[16];
                Avc.Put(hello,0,0x55445031);Avc.Put(hello,4,options.Width);Avc.Put(hello,8,options.Height);
                Avc.Put(hello,12,options.Fps);
                s.Write(hello,0,16);
                StringBuilder answer=new StringBuilder();
                for(int i=0;i<150;i++){
                    int ch=s.ReadByte();if(ch<0)throw new IOException("设备解码器未启动");
                    if(ch==10)break;answer.Append((char)ch);
                }
                if(!answer.ToString().StartsWith("READY "))throw new IOException("接收端握手失败");
                Decoder=answer.ToString().Substring(6);
                if(remote){
                    if(!Decoder.EndsWith(" TOUCH1"))throw new IOException("请更新设备接收端后再启用触控");
                    touch=new TouchBridge(options.Source);
                    Check();
                }
                // The watchdog checks active frames. During suspension, wait
                // for resume or transport EOF instead of an arbitrary read limit.
                if(CanPause)client.ReceiveTimeout=0;
                Tools.Log("Decoder "+Decoder);
                if(options.Audio&&Decoder.Contains(" AUDIO1"))
                    SoundTrack=new ForwardSound(pad,key,options.KeepSound,this,()=>deviceClock);
                Task.Run(()=>Feedback(s));
                int previous=-1,stalls=0;
                watchdog=new System.Threading.Timer(_=>{
                    if(stopping)return;
                    if(touch!=null)touch.CheckIdle();
                    if(options.Source.Name!=null&&!Source.Unlocked()){Abort("电脑已锁屏，已停止投屏");return;}
                    if(!options.Source.Valid() && !(PathName=="DXGI 直连" && RefreshOrigin())){Abort("显示器布局已改变，请重新选择画面");return;}
                    int current=Frames;
                    if(!Paused && previous==current)stalls++;else stalls=0;
                    previous=current;
                    if(stalls>6)Abort("未收到设备解码反馈，请尝试降低分辨率或切换兼容编码");
                },null,1000,1000);
                if(options.Software && options.Source.Name!=null && options.Direct){
                    Check();
                    if(!options.Source.Valid())throw new IOException("显示器布局已改变，请重新选择画面");
                    FastCapture capture=null;
                    try{capture=new FastCapture(options);}
                    catch(Exception ex){
                        Tools.Log("Native capture unavailable, trying FFmpeg: "+ex.Message);
                    }
                    if(capture!=null)using(capture){
                        PathName="DXGI 直连";
                        timing=new ForwardTiming(options.Fps,true);
                        deviceClock=new DeviceClock(timing.Poll,pad);
                        report("正在启动 "+PathName+" …");
                        Tools.Log("Native "+options.Width+"x"+options.Height+" "+options.CaptureFps+" fps "+options.Rate+" Mbps "+capture.Threads+" slices");
                        capture.StreamTo(s,seq=>{
                            BeforeCapture(seq);
                            if(Interlocked.Exchange(ref restartVideo,0)!=0){
                                lock(pace){acknowledged=Math.Max(acknowledged,seq-1);}
                                capture.RequestKeyFrame();
                            }
                        },BeforeSend,Sent,Recover,timing.Record);
                    }
                }
                timing=new ForwardTiming(options.Fps,false);
                deviceClock=new DeviceClock(timing.Poll,pad);
                foreach(string input in options.Inputs()){
                    Check();
                    PathName=input.Contains("testsrc2")?"测试图":input.Contains("gdigrab")?"GDI":input.Contains("hwmap")?"DXGI · GPU":"DXGI";
                    report("正在启动 "+PathName+" …");
                    string args=options.Args(input);
                    Tools.Log(args);
                    using(Process p=new Process{StartInfo=Tools.Info(Tools.FF,args)}){
                        p.ErrorDataReceived+=(sender,e)=>{if(e.Data!=null)Tools.Log(e.Data);};
                        p.Start();encoder=p;
                        try{
                            Check();p.BeginErrorReadLine();
                            Avc.Relay(p.StandardOutput.BaseStream,s,()=>stopping,Sent,BeforeSend);
                        }catch(EndOfStreamException){if(sent!=0)throw;}
                        finally{
                            try{if(!p.HasExited)p.Kill();p.WaitForExit(1000);}catch{}
                            encoder=null;
                        }
                    }
                    Check();
                    if(sent>0)throw new IOException("画面采集停止，请检查屏幕是否锁定或已断开");
                }
                throw new IOException("采集或编码失败。请检查电脑锁屏状态，或试用兼容编码。详情见 USBDisplay.log");
            }catch(Exception ex){
                if(!stopping){Tools.Log(ex.ToString());throw new IOException(fault??ex.Message);}
            }finally{
                stopping=true;if(watchdog!=null)watchdog.Dispose();Shutdown();
                if(SoundTrack!=null)SoundTrack.Dispose();
                if(deviceClock!=null)deviceClock.Dispose();
                if(port!=0)try{pad.Cmd("forward --remove tcp:"+port);}catch(Exception e){Tools.Log(e.Message);}
            }
        }
    }
}
