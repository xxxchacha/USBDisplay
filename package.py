"""Compile the x64 WinForms application with a private, verified resource archive."""
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from zipfile import ZipFile, ZIP_DEFLATED

root = Path(__file__).resolve().parent
os.chdir(root)
components = root/'build'/'components'
output = root/'USBDisplay.exe'
if sys.argv[1:] == ['--stage']:
    output = root/'build'/'single-check'/'USBDisplay.exe'
    output.parent.mkdir(exist_ok=True)
elif sys.argv[1:]:
    raise SystemExit('usage: python package.py [--stage]')
adb_archive = root/'tools'/'mirror'/'scrcpy-win64-v5.1.zip'
adb_hash = 'c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4'
if hashlib.sha256(adb_archive.read_bytes()).hexdigest() != adb_hash:
    raise ValueError('Unexpected Android platform tools archive')
files = [
    'USBDisplay.apk', 'FastCapture.dll', 'libx264-165.dll', 'libwinpthread-1.dll',
    'winpthread-LICENSE.txt', 'libyuv-LICENSE.txt', 'x264-COPYING.txt',
    'ffmpeg.exe', 'FFmpeg-GPL.txt', 'MirrorVideo.dll', 'avcodec-63.dll',
    'avutil-61.dll', 'swresample-7.dll', 'scrcpy-server.jar', 'scrcpy-LICENSE.txt',
    'FFmpeg-LGPL.txt', 'TimeEcho.jar', 'driver/MttVDD.cat', 'driver/MttVDD.inf',
    'driver/MttVDD.dll', 'driver/vdd_settings.xml', 'driver/LICENSE.txt'
]
platform = ['adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'libusb-1.0.dll']
qr = root/'vendor'/'QRCoder'/'QRCoder.dll'
audio = root/'vendor'/'NAudio'/'NAudio.dll'
if hashlib.sha256(audio.read_bytes()).hexdigest() != 'bc4bacc3b8b28d898f1671b79f216cca439f95eb60cd32d3e3ecafbecac42780':
    raise ValueError('Unexpected NAudio 1.10.0 assembly')
if hashlib.sha256(qr.read_bytes()).hexdigest() != '5ae2792c76262943a4e34140bbd64b2aa7d9ed5c5822680c00d9eaa322412680':
    raise ValueError('Unexpected QRCoder 1.6.0 assembly')

def pack(archive, index):
    checksums = {}
    with ZipFile(archive, 'w', ZIP_DEFLATED, compresslevel=6) as dest:
        def put(name, data):
            if name in checksums or not data:
                raise ValueError(name)
            checksums[name] = hashlib.sha256(data).hexdigest().upper()
            dest.writestr(name, data)
        for name in files:
            put(name, (components/name).read_bytes())
        put('使用说明.md', (root/'README.md').read_bytes())
        put('QRCoder-LICENSE.txt', (qr.parent/'LICENSE.txt').read_bytes())
        put('NAudio-LICENSE.txt', (audio.parent/'LICENSE.txt').read_bytes())
        with ZipFile(adb_archive) as source:
            for name in platform:
                put(name, source.read('scrcpy-win64-v5.1/'+name))
    with ZipFile(archive) as check:
        for entry in check.infolist():
            if hashlib.sha256(check.read(entry)).hexdigest().upper() != checksums[entry.filename]:
                raise ValueError(entry.filename)
    index.write_bytes(''.join(f'{digest}  {name}\n' for name,digest in sorted(checksums.items())).encode('utf-8'))
    print(f'Checked {len(checksums)} embedded files')

with tempfile.TemporaryDirectory(dir=root/'build') as work:
    work = Path(work)
    archive, index = work/'payload.zip', work/'index.txt'
    pack(archive, index)
    staged = work/'USBDisplay.exe'
    csc = Path(os.environ['WINDIR'])/'Microsoft.NET'/'Framework64'/'v4.0.30319'/'csc.exe'
    subprocess.run([str(csc), '/nologo', '/codepage:65001', '/optimize+', '/platform:x64',
        '/define:PORTABLE', '/target:winexe', '/out:'+str(staged), '/win32icon:windows/USBDisplay.ico',
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.IO.Compression.dll',
        '/r:'+str(qr), '/resource:'+str(qr)+',USBDisplay.QRCoder',
        '/r:'+str(audio), '/resource:'+str(audio)+',USBDisplay.NAudio',
        '/resource:'+str(archive)+',USBDisplay.payload', '/resource:'+str(index)+',USBDisplay.manifest',
        *map(str,sorted(Path('windows').glob('*.cs')))], check=True)
    staged.replace(output)
    print(output, output.stat().st_size, hashlib.sha256(output.read_bytes()).hexdigest())
