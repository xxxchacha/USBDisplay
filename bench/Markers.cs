using System;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace UsbDisplay {
    // Test build only. Frames stay in memory and are discarded after extracting
    // the marker strip. The reports contain sequence numbers and timing only.
    static class Markers {
        static readonly MemoryStream stream=new MemoryStream(16*1024*1024);
        static readonly long[] send=new long[8192],ack=new long[8192];
        static readonly long[][] capture=new long[8192][];
        static readonly int[] bytes=new int[8192];
        static int count;
        static double Ms(long t){return t*1000.0/Stopwatch.Frequency;}
        public static void Capture(int seq,long[] t){
            if(seq>0 && seq<capture.Length)capture[seq]=(long[])t.Clone();
        }
        public static void Ack(int seq){
            if(seq>0 && seq<ack.Length)ack[seq]=Stopwatch.GetTimestamp();
        }
        public static void Push(byte[] b,int end){
            int seq=Avc.BE(b,4,4);
            if(stream.Length+end>210000000 || seq>=send.Length)throw new IOException("Timing buffer full");
            if(seq!=count)throw new IOException("Packet order mismatch");
            send[seq]=Stopwatch.GetTimestamp();
            bytes[seq]=end;
            stream.Write(b,8,end-8);
            count++;
        }
        public static void Save(bool motion){
            if(count<2)throw new Exception("No video");
            string filter=motion?"crop=1600:16:160:720,scale=10:1:flags=area":
                "scale=2400:1576:flags=fast_bilinear,crop=1568:40:412:680,scale=8:1:flags=area";
            var cfg=Tools.Info(Tools.FF,"-loglevel error -xerror -nostdin -r 120 -f h264 -i pipe:0 -vf "+filter+",format=gray -fps_mode passthrough -f rawvideo pipe:1");
            cfg.RedirectStandardInput=true;
            using(var p=Process.Start(cfg)){
                var err=p.StandardError.ReadToEndAsync();
                var read=Task.Run(()=>{
                    using(var w=new StreamWriter(@"build\markers.csv"))
                    using(var d=new StreamWriter(@"build\stages.csv")){
                        d.WriteLine("frame,bytes,desktop_ms,acquire_ms,map_ms,converted_ms,encoded_ms,accumulated,send_ms,ack_ms");
                        byte[] b=new byte[motion?10:8];int i=1;
                        var input=p.StandardOutput.BaseStream;
                        while(true){
                            int v=input.ReadByte();if(v<0)break;
                            b[0]=(byte)v;
                            Avc.Read(input,b,1,b.Length-1);
                            int k=motion?0:-1;
                            for(int j=0;j<b.Length;j++){
                                if(motion){if(b[j]>100)k|=(1<<j);}
                                else if(b[j]>125)k=k==-1?j:-2;
                            }
                            if(i>=count)throw new IOException("Unexpected frame");
                            w.WriteLine(String.Format(CultureInfo.InvariantCulture,"{0},{1:F3},{2}",i,Ms(send[i]),k));
                            long[] t=capture[i]??new long[6];
                            d.WriteLine(String.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F4},{3:F4},{4:F4},{5:F4},{6:F4},{7},{8:F4},{9:F4}",
                                i,bytes[i],Ms(t[0]),Ms(t[1]),Ms(t[2]),Ms(t[3]),Ms(t[4]),t[5],Ms(send[i]),Ms(ack[i])));
                            i++;
                        }
                        if(i!=count)throw new IOException("Incomplete decode");
                        Console.WriteLine("Matched {0} frames",i-1);
                    }
                });
                stream.WriteTo(p.StandardInput.BaseStream);p.StandardInput.Close();
                read.Wait();p.WaitForExit();
                if(p.ExitCode!=0)throw new IOException(err.Result);
            }
        }
    }
}
