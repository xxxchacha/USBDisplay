import subprocess,hashlib,zipfile,concurrent.futures,pathlib
import os
tools=pathlib.Path(__file__).resolve().parent/'tools'
tools.mkdir(exist_ok=True)
os.chdir(tools)
def fetch(it):
 name,url,h=it
 path=pathlib.Path(name+'.zip')
 subprocess.run(['curl.exe','-fsSL','--retry','3','--max-time','360',url,'-o',str(path)],check=True)
 sha=hashlib.new('sha1' if len(h)==40 else 'sha256',path.read_bytes()).hexdigest()
 print(name,sha,flush=True)
 if h!=sha: raise ValueError(name+' checksum mismatch')
 with zipfile.ZipFile(path) as f:
  for s in f.namelist():
   if name=='ffmpeg' and not s.endswith(('ffmpeg.exe','LICENSE','LICENSE.txt')): continue
   if name=='platform' and not s.endswith('android.jar'):continue
   f.extract(s,name)
 print('ok',name,flush=True)
base='https://dl.google.com/android/repository/'
items=[('ffmpeg','https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.1-essentials_build.zip','b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd'),('jdk','https://aka.ms/download-jdk/microsoft-jdk-17.0.21.1-1-windows-x64.zip','364901796b376c427b4a0ff1caebc7ed37c0b055d6a1846b2e2258fc3b166683'),('platform',base+'platform-35_r02.zip','0bb560a90a7a2cbd0dd8348224d518b638fe7949'),('sdk',base+'build-tools_r35_windows.zip','af059bb67cf7786f45ee0db85e2d24985df1b4b6')]
items.append(('vdd','https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDisplayDriver-x64.Driver.Only.zip','9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066'))
subprocess.run(['curl.exe','-fsSL','https://raw.githubusercontent.com/VirtualDrivers/Virtual-Display-Driver/master/LICENSE','-o','vdd-license.txt'],check=True)
with concurrent.futures.ThreadPoolExecutor(4) as pool: list(pool.map(fetch,items))
