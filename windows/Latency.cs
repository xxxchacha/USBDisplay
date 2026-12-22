using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
namespace UsbDisplay {
    internal sealed class DelayMeter {
        readonly object gate=new object();
        double ms;
        long updated;
        public void Add(double value){
            if(value<0||value>5000)return;
            lock(gate){
                long now=Stopwatch.GetTimestamp();
                ms=updated==0||now-updated>Stopwatch.Frequency*3?value:.85*ms+.15*value;
                updated=now;
            }
        }
        public int Value {
            get{lock(gate)return updated==0||Stopwatch.GetTimestamp()-updated>3*Stopwatch.Frequency?-1:(int)Math.Round(ms);}
        }
    }

    // Frame timestamps and SurfaceFlinger use Android monotonic time, not wall
    // time. Pick the shortest of several clock exchanges and bound the RTT.
    internal sealed class DeviceClock:IDisposable {
        readonly ManualResetEvent done=new ManualResetEvent(false);
        readonly Task worker;
        readonly Action<DeviceClock> poll;
        internal readonly PadConnection Pad;
        double offset=double.NaN;
        long validAt;
        public static double Now {get{return Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency;}}
        public double ToWindows(long nanos){
            if(Stopwatch.GetTimestamp()-Interlocked.Read(ref validAt)>Stopwatch.Frequency*30)return double.NaN;
            return Interlocked.CompareExchange(ref offset,0,0)+nanos/1000000.0;
        }
        public DeviceClock(Action<DeviceClock> onSample,PadConnection connection=null){
            Pad=connection??PadConnection.Usb;
            poll=onSample;worker=Task.Run((Action)Run);
        }
        int seq;
        static string Line(StreamReader reader){
            string line;
            do{
                line=reader.ReadLine();
                if(line==null)throw new EndOfStreamException("计时服务已结束");
            }while(line.Length==0);
            return line;
        }
        void Calibrate(Stream input,StreamReader output){
            double best=Pad.Wireless?18:8,selected=double.NaN;
            for(int i=0;i<14 && !done.WaitOne(0);i++){
                double a=Now;
                input.WriteByte(1);input.Flush();
                string reply=Line(output);
                double end=Now;
                int id;long t;
                string[] parts=reply.Split(' ');
                int expected=++seq;
                if(parts.Length!=2||!int.TryParse(parts[0],out id)||id!=expected||!long.TryParse(parts[1],out t)||t<=0)continue;
                double sample=(a+end)/2-t/1000000.0;
                if(!double.IsNaN(offset)&&Math.Abs(sample-offset)>50)continue;
                if(i!=0 && end-a<best){best=end-a;selected=sample;}
            }
            if(!double.IsNaN(selected)){
                Interlocked.Exchange(ref offset,selected);
                Interlocked.Exchange(ref validAt,Stopwatch.GetTimestamp());
            }
        }
        void Run(){
            string path="/data/local/tmp/ud-time-"+Guid.NewGuid().ToString("N")+".jar";
            bool pushed=false;
            try{
                string jar=Path.Combine(Tools.Root,"TimeEcho.jar");
                if(!File.Exists(jar)||done.WaitOne(0))return;
                Pad.Cmd("push \""+jar+"\" "+path,5000);pushed=true;
                if(done.WaitOne(0))return;
                var info=Pad.Info("shell -T chmod 444 "+path+" \"&&\" CLASSPATH="+path+" app_process / TimeEcho");
                info.RedirectStandardInput=true;
                using(var p=Process.Start(info))
                using(var timeout=new System.Threading.Timer(_=>{try{if(!p.HasExited)p.Kill();}catch{}},null,5000,Timeout.Infinite)){
                    p.BeginErrorReadLine();
                    try{
                        Stream input=p.StandardInput.BaseStream;
                        StreamReader output=p.StandardOutput;
                        if(Line(output)!="UDCLOCK1")throw new IOException("计时服务未就绪");
                        Calibrate(input,output);
                        timeout.Change(Timeout.Infinite,Timeout.Infinite);
                        Pad.Cmd("shell rm -f "+path,3000);pushed=false;
                        double next=Now+10000;
                        while(!done.WaitOne(0)){
                            if(Now>=next){
                                timeout.Change(3000,Timeout.Infinite);
                                Calibrate(input,output);
                                timeout.Change(Timeout.Infinite,Timeout.Infinite);
                                next=Now+10000;
                            }
                            if(poll!=null)poll(this);
                            if(done.WaitOne(poll==null?1000:760))break;
                        }
                    }finally{
                        try{p.StandardInput.Close();if(!p.WaitForExit(600))p.Kill();}catch{}
                    }
                }
            }catch(Exception ex){Tools.Log("Clock unavailable: "+ex.Message);}
            finally{if(pushed)try{Pad.Cmd("shell rm -f "+path,2500);}catch{}}
        }
        public void Dispose(){
            done.Set();
            worker.ContinueWith(t=>done.Dispose());
        }
    }

    internal sealed class ForwardTiming {
        readonly int[] ids=new int[512];
        readonly long[] times=new long[512];
        readonly long step;
        readonly object gate=new object();
        readonly DelayMeter delay=new DelayMeter();
        readonly bool desktop;
        int previous,misses;
        string layer;
        public int Value {get{return delay.Value;}}
        public bool FromDesktop {get{return desktop;}}
        public ForwardTiming(int fps,bool direct){step=(long)Math.Round(1000000.0/fps)*1000;desktop=direct;}
        public void Record(int id,long stamp){
            lock(gate){ids[id&511]=id;times[id&511]=stamp;}
        }
        internal int Accept(string text,double clockOffset){
            int matches=0;
            foreach(string line in text.Split('\n')){
                string[] fields=line.Split(new[]{'\t',' ','\r'},StringSplitOptions.RemoveEmptyEntries);
                long tag,time;
                if(fields.Length!=3 || !long.TryParse(fields[0],out tag)||!long.TryParse(fields[1],out time)||
                   tag<=0||tag%step!=0||time<=0||time==long.MaxValue||tag/step>int.MaxValue)continue;
                int id=(int)(tag/step);
                if(id<=previous)continue;
                long stamp;
                lock(gate){if(ids[id&511]!=id)continue;stamp=times[id&511];}
                if(stamp<=0)continue; // no desktop change on a keepalive
                double dt=time/1e6+clockOffset-stamp*1000.0/Stopwatch.Frequency;
                if(double.IsNaN(dt)||dt<0||dt>4000)continue;
                delay.Add(dt);previous=id;matches++;
            }
            return matches;
        }
        public void Poll(DeviceClock clock){
            try{
                double offset=clock.ToWindows(0);
                if(double.IsNaN(offset))return;
                if(layer==null){
                    string list=clock.Pad.Cmd("shell dumpsys SurfaceFlinger --list",2500);
                    var names=Regex.Matches(list,@"(?m)^SurfaceView\[local\.usbdisplay\.pad/local\.usbdisplay\.pad\.Main\]\(BLAST\)#\d+(?=\r?$)");
                    if(names.Count==0)return;
                    layer=names[names.Count-1].Value;
                }
                var text=clock.Pad.Cmd("shell dumpsys SurfaceFlinger --latency '"+layer+"'",2500);
                if(Accept(text,offset)>0)misses=0;
                else if(++misses>=5){layer=null;misses=0;}
            }catch(Exception){layer=null;}
        }
    }
}
