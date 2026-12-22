using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace UsbDisplay {
    // Only the default render endpoint is opened. Never use a recording device.
    internal sealed class DesktopCapture:WasapiCapture {
        public DesktopCapture(MMDevice device):base(device,false,24){}
        protected override AudioClientStreamFlags GetAudioClientStreamFlags(){
            return base.GetAudioClientStreamFlags()|AudioClientStreamFlags.Loopback;
        }
    }
    internal static class Sound {
        public static short Sample(float f){
            return (short)Math.Max(-32768,Math.Min(32767,(int)(f*32768)));
        }
        public static byte[] Stereo(byte[] data,int length,WaveFormat format){
            int step=format.BlockAlign,bytes=format.BitsPerSample/8;
            var extended=format as WaveFormatExtensible;
            bool floating=format.Encoding==WaveFormatEncoding.IeeeFloat||
                (extended!=null&&extended.SubFormat==new Guid("00000003-0000-0010-8000-00aa00389b71"));
            if(bytes<2||bytes>4||step<bytes||length%step!=0||(floating&&bytes!=4))
                throw new IOException("不支持当前播放设备格式");
            var pcm=new byte[length/step*4];
            int j=0;
            for(int i=0;i<length;i+=step){
                for(int ch=0;ch<2;ch++){
                    int offset=i+(format.Channels==1?0:ch*bytes);
                    short v=floating?Sample(BitConverter.ToSingle(data,offset)):BitConverter.ToInt16(data,offset+bytes-2);
                    pcm[j++]=(byte)v;pcm[j++]=(byte)(v>>8);
                }
            }
            return pcm;
        }
        public static long Due(DeviceClock clock,int videoMs,int duration){
            if(clock==null||videoMs<0)return 0;
            double offset=clock.ToWindows(0);
            return double.IsNaN(offset)?0:(long)(DeviceClock.Now-offset+Math.Min(150,videoMs)-duration);
        }
        public static void Send(Stream wire,byte[] pcm,long due){
            if(pcm.Length==0)return;
            if(pcm.Length>65536||(pcm.Length&3)!=0)throw new IOException("音频包长度无效");
            var header=new byte[12];Avc.Put(header,0,pcm.Length);Avc.Put(header,4,(int)(due>>32));Avc.Put(header,8,(int)due);
            wire.Write(header,0,header.Length);wire.Write(pcm,0,pcm.Length);
        }
    }
    internal sealed class ForwardSound:IDisposable {
        readonly PadConnection pad;
        readonly string key;
        readonly bool keep;
        readonly Link owner;
        readonly Func<DeviceClock> clock;
        volatile TcpClient socket;
        volatile bool closing;
        volatile string failure;
        public volatile string Status="声音连接中";
        public int Blocks;
        Task task;
        public ForwardSound(PadConnection pad,string key,bool keep,Link owner,Func<DeviceClock> clock){
            this.pad=pad;this.key=key;this.keep=keep;this.owner=owner;this.clock=clock;
            task=Task.Run((Action)Run);
        }
        void Run(){
            int port=0;
            try{
                port=int.Parse(pad.Cmd("forward tcp:0 localabstract:usbdisplay.audio."+key,3500));
                if(closing)return;
                socket=new TcpClient(AddressFamily.InterNetwork){NoDelay=true,SendTimeout=500,ReceiveTimeout=3500,SendBufferSize=16384};
                socket.Connect(IPAddress.Loopback,port);
                var wire=socket.GetStream();
                var id=new byte[32];Avc.Read(wire,id,0,32);
                if(Encoding.ASCII.GetString(id)!=key)throw new IOException("声音会话不匹配");
                using(var devices=new MMDeviceEnumerator())
                using(var endpoint=devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia))
                using(var capture=new DesktopCapture(endpoint)){
                    var format=capture.WaveFormat;
                    int rate=format.SampleRate;
                    var buf=new byte[4];Avc.Put(buf,0,rate);wire.Write(buf,0,4);
                    if(wire.ReadByte()!=1)throw new IOException("设备无法启动音频播放");
                    if(closing)return;
                    capture.DataAvailable+=(s,e)=>{
                        if(closing||failure!=null||owner.Paused||owner.Frames==0||e.BytesRecorded==0)return;
                        try{
                            var bytes=Sound.Stereo(e.Buffer,e.BytesRecorded,format);
                            Sound.Send(wire,bytes,Sound.Due(clock(),owner.PresentationMs,bytes.Length*250/rate));
                            Interlocked.Increment(ref Blocks);
                        }catch(Exception ex){failure=ex.Message;}
                    };
                    capture.RecordingStopped+=(s,e)=>{if(e.Exception!=null)failure=e.Exception.Message;};
                    bool muted=false,ack=false;
                    try{
                        capture.StartRecording();
                        Status="音频已连接";
                        while(!closing){
                            if(failure!=null)throw new IOException(failure);
                            if(socket.Client.Poll(20000,SelectMode.SelectRead)){
                                if(wire.ReadByte()!=2)throw new IOException("声音连接已结束");
                                ack=true;Status="声音传输中";
                            }
                            if(!keep&&ack){
                                if(owner.Paused&&muted){endpoint.AudioEndpointVolume.Mute=false;muted=false;}
                                if(!owner.Paused&&!muted&&!endpoint.AudioEndpointVolume.Mute){
                                    endpoint.AudioEndpointVolume.Mute=true;muted=true;
                                }
                            }
                        }
                    }finally{
                        if(muted)endpoint.AudioEndpointVolume.Mute=false;
                        capture.StopRecording();
                    }
                }
            }catch(Exception ex){
                if(!closing){Status="声音不可用";Tools.Log("PC audio: "+ex.Message);}
            }finally{
                if(socket!=null)socket.Close();
                if(port!=0)try{pad.Cmd("forward --remove tcp:"+port,2000);}catch(IOException){}
            }
        }
        public void Dispose(){
            closing=true;
            if(socket!=null)socket.Close();
            try{task.Wait(4000);}catch(AggregateException){}
        }
    }

    internal sealed class MirrorSound:IDisposable {
        readonly TcpClient socket;
        readonly Task task;
        volatile bool stopping;
        public volatile string Status="声音连接中";
        public int Blocks;
        volatile MirrorVolume volume;
        internal string VolumeLabel {get{var v=volume;return v!=null&&Status=="声音传输中"?v.Label:"";}}
        internal MirrorSound(int port,DeviceClock clock,Func<int> videoDelay,PadConnection pad=null){
            socket=new TcpClient(AddressFamily.InterNetwork){NoDelay=true,ReceiveTimeout=12000};
            try{socket.Connect(IPAddress.Loopback,port);}
            catch{socket.Close();throw;}
            task=Task.Run(()=>Play(clock,videoDelay,pad));
        }
        void Play(DeviceClock clock,Func<int> videoDelay,PadConnection pad){
            try{
                var wire=socket.GetStream();
                var h=new byte[12];Avc.Read(wire,h,0,4);
                if(Avc.BE(h,0,4)!=0x00726177)throw new IOException("设备不支持当前声音模式");
                var buffer=new BufferedWaveProvider(new WaveFormat(48000,16,2)){
                    BufferDuration=TimeSpan.FromMilliseconds(180),ReadFully=true,DiscardOnBufferOverflow=true};
                using(var gain=pad==null?null:new MirrorVolume(buffer,pad))
                using(var player=new WasapiOut(AudioClientShareMode.Shared,false,24)){
                    volume=gain;
                    player.Init(gain==null?(IWaveProvider)buffer:gain);
                    var bytes=new byte[65536];
                    bool started=false;
                    while(!stopping){
                        Avc.Read(wire,h,0,12);
                        int n=Avc.BE(h,8,4);
                        if(n<=0||n>bytes.Length||(n&3)!=0)throw new InvalidDataException("声音数据无效");
                        Avc.Read(wire,bytes,0,n);
                        if((h[0]&64)!=0)continue;
                        long pts=((long)(Avc.BE(h,0,4)&0x1fffffff)<<32)|(uint)Avc.BE(h,4,4);
                        int video=videoDelay();
                        double lag=DeviceClock.Now-clock.ToWindows(pts*1000);
                        bool timed=video>=0&&lag>=0&&lag<3000;
                        if(timed&&lag>video+120)continue;
                        int wanted=timed?(int)Math.Max(8,Math.Min(105,video-lag-22)):12;
                        int queued=buffer.BufferedBytes/192;
                        if(queued>wanted+45){buffer.ClearBuffer();queued=0;}
                        if(queued+20<wanted)buffer.AddSamples(new byte[(wanted-queued)*192],0,(wanted-queued)*192);
                        buffer.AddSamples(bytes,0,n);
                        if(!started&&buffer.BufferedBytes>=192*12){player.Play();started=true;Status="声音传输中";}
                        Interlocked.Increment(ref Blocks);
                    }
                }
            }catch(Exception ex){
                if(!stopping){Status="声音不可用";Tools.Log("Android audio: "+ex.Message);}
            }finally{socket.Close();}
        }
        public void Cancel(){stopping=true;socket.Close();}
        public void Dispose(){Cancel();try{task.Wait(1500);}catch(AggregateException){}}
    }
}
