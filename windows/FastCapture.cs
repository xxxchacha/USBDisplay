using System;
using System.IO;
using System.Runtime.InteropServices;

namespace UsbDisplay {
    // No worker queue: each call takes the freshest available image and encodes
    // one complete access unit. An in-flight limit is applied BEFORE capture.
    internal sealed class FastCapture:IDisposable {
        const string Dll="FastCapture.dll";
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int ud_open(string name,int sw,int sh,int w,int h,int fps,int kbps,int threads,out IntPtr session);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern int ud_headers(IntPtr s,out IntPtr data,out int length);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern int ud_next(IntPtr s,out IntPtr data,out int length,[Out] long[] timing);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void ud_close(IntPtr s);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] static extern void ud_keyframe(IntPtr s);
        internal void RequestKeyFrame(){ud_keyframe(handle);}
        IntPtr handle;
        readonly Options options;
        internal sealed class AccessLost:IOException {}
        readonly byte[] packet=new byte[4194304+8];
        readonly long[] ticks=new long[6];
        public readonly int Threads;
        static void Check(int result){
            if(result==unchecked((int)0x887A0026))throw new AccessLost();
            if(result<0)throw new IOException("DXGI 采集或编码失败 0x"+result.ToString("X8"));
        }
        public FastCapture(Options opt){
            options=opt;
            Threads=Math.Max(1,Math.Min(6,Environment.ProcessorCount/2));
            Open(opt);
        }
        void Open(Options opt){
            Check(ud_open(opt.Source.Name,opt.Source.Area.Width,opt.Source.Area.Height,opt.Width,opt.Height,
                        opt.CaptureFps,opt.Rate*1000,Threads,out handle));
        }
        internal void Reopen(){
            Dispose();
            Open(options);
            // Same SPS/PPS, new IDR. Preserve the packet sequence used for ACKs.
            byte[] header;
            Packet(0,out header);
        }
        public void Dispose(){
            if(handle!=IntPtr.Zero){ud_close(handle);handle=IntPtr.Zero;}
        }
        // The returned buffer is owned by the session and is reused for the next packet.
        public int Packet(int sequence,out byte[] buffer){
            IntPtr data;
            int length;
            int result=sequence==0?ud_headers(handle,out data,out length):ud_next(handle,out data,out length,ticks);
            buffer=packet;
            Check(result);
            if(result==1)return 0;
            if(length<=0||length>packet.Length-8||data==IntPtr.Zero)throw new InvalidDataException("编码帧长度异常");
            Marshal.Copy(data,packet,8,length);
            Avc.Put(packet,0,length);
            Avc.Put(packet,4,sequence);
            return length+8;
        }
        public void StreamTo(Stream output,Action<int> wait,Action<int> beforeSend,Action<int> sent,Action<FastCapture> recover,Action<int,long> record){
            int seq=0;
            while(true){
                wait(seq);
                byte[] buffer;
                int size;
                try{size=Packet(seq,out buffer);}
                catch(AccessLost){recover(this);continue;}
                if(size==0)continue;
#if TIMING
                Markers.Capture(seq,ticks);
                Markers.Push(buffer,size);
#endif
                if(seq>0){record(seq,ticks[0]);beforeSend(seq);}
                output.Write(buffer,0,size);
                if(seq>0)sent(size);
                seq++;
            }
        }
    }
}
