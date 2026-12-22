using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
namespace UsbDisplay {
    class Live {
        [DllImport("user32.dll")]static extern bool SetProcessDpiAwarenessContext(IntPtr c);
        [STAThread]static int Main(string[] args) {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            if(args.Length!=4 || (args[0]!="motion" && args[0]!="single"))return 2;
            bool motion=args[0]=="motion";
            string name=MonitorMode.Find();
            if(name==null || name!=@"\\.\DISPLAY"+args[1] || !Source.Unlocked())return 3;
            var sc=Screen.AllScreens.Single(x=>x.DeviceName==name&&!x.Primary);
            var opt=new Options(new Source(sc),sc.Bounds.Width,120,int.Parse(args[2]),true){Direct=args[3]=="direct",Remote=false};
            if(opt.CaptureFps!=120||!((opt.Width==1920&&opt.Height==1080)||(opt.Width==1960&&opt.Height==1288))||
                opt.Rate<12||opt.Rate>96)return 4;
            bool first;
            using(var guard=new Mutex(false,@"Local\USBDisplay.PadAir.Stream",out first)){
                if(!first)return 5;
                var l=new Link(opt,Console.WriteLine);
                var t=Task.Run(()=>l.Run());
                var quit=Task.Run(()=>Console.ReadLine());
                var w=Stopwatch.StartNew();
                int last=0;long old=0;
                try{
                    while(!t.IsCompleted && !quit.IsCompleted && w.Elapsed.TotalSeconds<28){
                        Thread.Sleep(500);
                        Console.WriteLine("{0:F1}s {1} {2} Hz={3} frames={4} delta={5} feedback={6}ms sent={7}",
                            w.Elapsed.TotalSeconds,l.PathName,l.Decoder,l.PanelHz,l.Frames,l.Frames-last,l.FeedbackMs,l.Bytes-old);
                        last=l.Frames;old=l.Bytes;
                    }
                }finally{l.Cancel();}
                try{if(!t.Wait(7000))return 6;}
                catch(Exception e){Console.WriteLine(e.GetBaseException());return 1;}
                if(last<1||l.PanelHz!=120 || (opt.Direct && l.PathName!="DXGI 直连"))return 7;
                Markers.Save(motion);
                return 0;
            }
        }
    }
}
