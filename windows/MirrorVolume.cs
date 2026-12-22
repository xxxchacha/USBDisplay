using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace UsbDisplay {
    // Apply the device media level only to the PCM stream before WASAPI.
    // Do not change the default Windows endpoint or any Android settings.
    internal sealed class MirrorVolume : IWaveProvider, IDisposable {
        readonly IWaveProvider source;
        readonly ManualResetEvent done=new ManualResetEvent(false);
        readonly Task worker;
        volatile int target=-1;
        volatile string label="";
        double current;
        public WaveFormat WaveFormat {get{return source.WaveFormat;}}
        public string Label {get{return label;}}
        internal MirrorVolume(IWaveProvider source,PadConnection pad){
            this.source=source;
            if(pad!=null)worker=Task.Run(()=>MonitorDevice(pad));
        }
        static readonly Regex level=new Regex(@"\bvolume is\s+(\d+)\s+in range\s*\[(\d+)\.\.(\d+)\]",RegexOptions.IgnoreCase);
        internal bool Update(string line){
            var m=level.Match(line);
            int value,min,max;
            if(!m.Success||!int.TryParse(m.Groups[1].Value,out value)||!int.TryParse(m.Groups[2].Value,out min)||
               !int.TryParse(m.Groups[3].Value,out max)||min>=max||value>max||(value!=0&&value<min))return false;
            int next=(int)Math.Round(32768.0*value/max);
            if(target!=next||label==""){
                target=next;
                label=value==0?"已静音":"音量 "+value+"/"+max;
            }
            return true;
        }
        void MonitorDevice(PadConnection pad){
            // One long-lived, serial-pinned shell. Each read is requested by
            // the desktop, so a disconnected client cannot leave a poller.
            for(int attempt=0;!done.WaitOne(0);attempt++){
                try{
                    string query=attempt%2==0?"cmd media_session volume":"media volume";
                    var info=pad.Info("shell -T \"while read tick; do "+query+" --stream 3 --get 2>/dev/null; echo UDVOL; done\"");
                    info.RedirectStandardInput=true;
                    using(var p=Process.Start(info)){
                        try{
                            p.BeginErrorReadLine();
                            var input=p.StandardInput.BaseStream;
                            var request=new byte[]{49,10};
                            var timer=Stopwatch.StartNew();
                            while(!done.WaitOne(0)){
                                timer.Restart();
                                input.Write(request,0,2);input.Flush();
                                bool valid=false;
                                while(true){
                                    var read=p.StandardOutput.ReadLineAsync();
                                    while(!read.Wait(80)){
                                        if(done.WaitOne(0))return;
                                        if(timer.ElapsedMilliseconds>1800)throw new IOException("Volume timeout");
                                    }
                                    string line=read.Result;
                                    if(line==null)throw new EndOfStreamException();
                                    if(line.Trim()=="UDVOL")break;
                                    if(Update(line))valid=true;
                                }
                                if(!valid)break;
                                if(done.WaitOne(125))return;
                            }
                        }finally{
                            try{p.StandardInput.Close();if(!p.WaitForExit(300))p.Kill();}catch{}
                        }
                    }
                }catch(Exception){if(done.WaitOne(0))return;}
                // Keep the last known level on transient errors, in particular
                // never unmute a muted stream because a query failed.
                if(attempt>=1&&target<0){target=32768;label="电脑调音";}
                if(done.WaitOne(attempt==0?80:2500))return;
            }
        }
        public int Read(byte[] bytes,int offset,int count){
            int n=source.Read(bytes,offset,count);
            int goal=target;
            if(goal<=0){current=0;Array.Clear(bytes,offset,n);return n;}
            if(goal==32768&&current==goal)return n;
            // Ramp over at most 5 ms, sharing each gain across both channels.
            int frames=Math.Min(n/4,240);
            double step=frames>0?(goal-current)/frames:0;
            for(int i=0;i+3<n;i+=4){
                current=i/4<frames-1?current+step:goal;
                for(int channel=0;channel<4;channel+=2){
                    int at=offset+i+channel;
                    short value=(short)(BitConverter.ToInt16(bytes,at)*current/32768.0);
                    bytes[at]=(byte)value;bytes[at+1]=(byte)(value>>8);
                }
            }
            return n;
        }
        public void Dispose(){
            done.Set();
            if(worker==null)done.Dispose();
            else worker.ContinueWith(t=>done.Dispose());
        }
    }
}
