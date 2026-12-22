"""Pin the matching scrcpy protocol and Windows decoder binaries."""
from pathlib import Path
import hashlib,subprocess,zipfile,os
dst=Path(__file__).resolve().parents[1]/'tools'/'mirror'
dst.mkdir(parents=True,exist_ok=True)
os.chdir(dst)
release='https://github.com/Genymobile/scrcpy/releases/download/v5.1/'
def fetch(url,sha):
    p=Path(url.split('/')[-1])
    if not p.exists() or hashlib.sha256(p.read_bytes()).hexdigest()!=sha:
        subprocess.run(['curl.exe','-fsSL','--retry','2','--max-time','240',url,'-o',str(p)],check=True)
    if hashlib.sha256(p.read_bytes()).hexdigest()!=sha:raise ValueError(str(p)+' hash mismatch')
    print('Verified',p)
    return p
fetch(release+'scrcpy-server-v5.1','7adb82c9634e015df3b34d7eef44a2a0fde4cd2a5d302a886e438e47f15c1739')
with zipfile.ZipFile(fetch(release+'scrcpy-win64-v5.1.zip','c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4')) as z:
    for name in ['avcodec-63.dll','avutil-61.dll','swresample-7.dll','LICENSE.txt']:
        z.extract('scrcpy-win64-v5.1/'+name)
src=fetch('https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz','1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433')
subprocess.run(['tar.exe','-xf',str(src),'ffmpeg-9.1/libavcodec','ffmpeg-9.1/libavutil','ffmpeg-9.1/COPYING.LGPLv2.1'],check=True)
Path('ffmpeg-9.1/libavutil/avconfig.h').write_text('#define AV_HAVE_BIGENDIAN 0\n#define AV_HAVE_FAST_UNALIGNED 1\n',encoding='ascii')
