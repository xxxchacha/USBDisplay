using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

namespace UsbDisplay {
    // Some indirect displays reject ChangeDisplaySettingsEx after detachment.
    // Append exactly one path to the current Windows configuration instead.
    internal static class DisplayPaths {
        const uint AllPaths=1, Active=1, Supplied=0x20, Validate=0x40, Apply=0x80, Save=0x200;
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct Path {
            public long sourceAdapter;
            public uint sourceId,sourceMode,sourceStatus;
            public long targetAdapter;
            public uint targetId,targetMode,technology,rotation,scaling;
            public uint numerator,denominator,scanline,available,targetStatus,flags;
        }
        // DISPLAYCONFIG_MODE_INFO. Preserve all 48 union bytes of existing
        // target timings, even though we only construct a source mode.
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        internal struct Mode {
            public uint type,id;
            public long adapter;
            public uint width,height,format;
            public int x,y;
            public uint rest1,rest2,rest3,rest4,rest5,rest6,rest7;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode,Pack=4)]
        struct SourceName {
            public uint type,size;
            public long adapter;
            public uint id;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string name;
        }
        [DllImport("user32.dll")]static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
        [DllImport("user32.dll")]static extern int QueryDisplayConfig(uint flags,ref uint count,[Out]Path[] paths,ref uint size,[Out]Mode[] modes,IntPtr topology);
        [DllImport("user32.dll")]static extern int DisplayConfigGetDeviceInfo(ref SourceName name);
        [DllImport("user32.dll")]static extern int SetDisplayConfig(int count,[In]Path[] paths,int size,[In]Mode[] modes,uint flags);

        static bool Read(out Path[] paths,out Mode[] modes){
            paths=null;modes=null;
            uint pc,mc;
            if(GetDisplayConfigBufferSizes(AllPaths,out pc,out mc)!=0||pc==0||mc==0)return false;
            paths=new Path[pc];modes=new Mode[mc];
            if(QueryDisplayConfig(AllPaths,ref pc,paths,ref mc,modes,IntPtr.Zero)!=0)return false;
            Array.Resize(ref paths,(int)pc);Array.Resize(ref modes,(int)mc);
            return true;
        }
        static string Name(Path p){
            var n=new SourceName{type=1,size=(uint)Marshal.SizeOf(typeof(SourceName)),adapter=p.sourceAdapter,id=p.sourceId};
            return DisplayConfigGetDeviceInfo(ref n)==0?n.name:null;
        }
        internal static bool Append(ref Path[] paths,ref Mode[] modes,Func<Path,string> lookup,string name,Rectangle rect,int hz){
            var active=paths.Where(p=>(p.flags&Active)!=0).ToArray();
            var candidates=paths.Where(p=>(p.flags&Active)==0&&p.available!=0&&lookup(p)==name).ToArray();
            if(string.IsNullOrEmpty(name)||active.Length==0||candidates.Length!=1||rect.Contains(Point.Empty))return false;
            Path next=candidates[0];
            if(active.Any(p=>p.sourceAdapter==next.sourceAdapter&&p.sourceId==next.sourceId||
                             p.targetAdapter==next.targetAdapter&&p.targetId==next.targetId))return false;
            next.flags=Active;next.sourceMode=(uint)modes.Length;next.targetMode=uint.MaxValue;
            next.numerator=(uint)hz;next.denominator=1;next.scanline=1;
            var mode=new Mode{type=1,id=next.sourceId,adapter=next.sourceAdapter,
                width=(uint)rect.Width,height=(uint)rect.Height,format=4,x=rect.X,y=rect.Y};
            paths=active.Concat(new[]{next}).ToArray();
            modes=modes.Concat(new[]{mode}).ToArray();
            return true;
        }
        internal static bool Restore(string name,Rectangle rect,int hz){
            Path[] snapshot,check;Mode[] original,again;
            if(name==null||name!=MonitorMode.Managed(false)||!Read(out snapshot,out original))return false;
            var paths=snapshot;var modes=original;
            if(!Append(ref paths,ref modes,Name,name,rect,hz))return false;
            int error=SetDisplayConfig(paths.Length,paths,modes.Length,modes,Supplied|Validate);
            if(error!=0){Tools.Log("Validate virtual path: "+error);return false;}
            // A hot-plug or display change during validation invalidates the plan.
            if(name!=MonitorMode.Managed(false)||!Read(out check,out again)||
               !snapshot.SequenceEqual(check)||!original.SequenceEqual(again))return false;
            error=SetDisplayConfig(paths.Length,paths,modes.Length,modes,Supplied|Apply|Save);
            Tools.Log("Restore virtual path "+name+" "+rect+" "+hz+" Hz: "+error);
            return error==0;
        }
    }
}
