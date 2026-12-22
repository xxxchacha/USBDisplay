#if PORTABLE
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ComponentModel;

[assembly: AssemblyTitle("USBDisplay")]
[assembly: AssemblyProduct("USBDisplay · Android 手机和平板")]
[assembly: AssemblyDescription("USB 和 Wi-Fi 双向投屏")]
[assembly: AssemblyVersion("0.13.1.0")]
[assembly: AssemblyFileVersion("0.13.1.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.UserDirectories | DllImportSearchPath.System32)]

namespace UsbDisplay {
    // The dashboard and the optional elevated display helper both run directly
    // from the distributed EXE. Only native assets and data go into the cache.
    internal static class Portable {
        public static readonly string Data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"USBDisplay");
        public static string Root {get;private set;}
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetDefaultDllDirectories(uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        static extern IntPtr AddDllDirectory(string path);

        static string Digest(Stream input){
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
        }
        static void Plain(string path){
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("组件路径不能是链接。"+path);
        }
        static void DirectoryAt(string path,bool readOnly){
            if(!readOnly)Directory.CreateDirectory(path);
            Plain(path);
        }
        static bool Matches(string file,long length,string hash){
            if(!File.Exists(file))return false;
            Plain(file);
            using(var s=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.SequentialScan))
                return s.Length==length && Digest(s)==hash;
        }
        static void Restore(ZipArchiveEntry entry,string file,string hash){
            string partial=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var input=entry.Open())input.CopyTo(output,131072);
                if(!Matches(partial,entry.Length,hash))throw new InvalidDataException("内置组件校验失败。"+entry.FullName);
                if(File.Exists(file))File.Replace(partial,file,null);
                else File.Move(partial,file);
            }finally{if(File.Exists(partial))File.Delete(partial);}
        }
        public static void Prepare(bool helper){
            // The admin helper never unpacks into a user's profile or loads
            // application DLLs from it. The driver is also pinned in Virtual.
            if(!SetDefaultDllDirectories(helper?0x800u:0xc00u))throw new Win32Exception();
            var assembly=Assembly.GetExecutingAssembly();
            if(!helper)AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
                string lib=new AssemblyName(e.Name).Name;
                if(lib!="QRCoder"&&lib!="NAudio")return null;
                using(var data=assembly.GetManifestResourceStream("USBDisplay."+lib))
                using(var mem=new MemoryStream()){data.CopyTo(mem);return Assembly.Load(mem.ToArray());}
            };
            string id;
            using(var index=assembly.GetManifestResourceStream("USBDisplay.manifest"))
                id=Digest(index).Substring(0,24);
            string cache=Path.Combine(Data,"runtime");
            Root=Path.Combine(cache,id);
            using(var gate=new Mutex(false,@"Local\USBDisplay.Runtime."+id)){
                try{if(!gate.WaitOne(45000))throw new IOException("其他窗口正在准备投屏组件，请稍后重试。");}
                catch(AbandonedMutexException){}
                try{
                    DirectoryAt(Data,helper);DirectoryAt(cache,helper);DirectoryAt(Root,helper);
                    DirectoryAt(Path.Combine(Root,"driver"),helper);
                    using(var raw=assembly.GetManifestResourceStream("USBDisplay.payload"))
                    using(var zip=new ZipArchive(raw,ZipArchiveMode.Read))
                    using(var index=new StreamReader(assembly.GetManifestResourceStream("USBDisplay.manifest"),Encoding.UTF8)){
                        string line;
                        while((line=index.ReadLine())!=null){
                            var name=line.Substring(66);var expected=line.Substring(0,64);
                            if(helper&&!name.StartsWith("driver/",StringComparison.Ordinal))continue;
                            var entry=zip.GetEntry(name);
                            string file=Path.GetFullPath(Path.Combine(Root,name));
                            if(entry==null||!file.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("组件清单无效。");
                            if(Matches(file,entry.Length,expected))continue;
                            if(helper)throw new InvalidDataException("请先重新打开 USBDisplay 修复驱动文件。");
                            Restore(entry,file,expected);
                        }
                    }
                }finally{gate.ReleaseMutex();}
            }
            if(!helper && AddDllDirectory(Root)==IntPtr.Zero)throw new Win32Exception();
        }
    }
}
#endif
