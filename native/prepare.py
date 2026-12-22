"""Fetch and verify portable tools for the optional native Windows sender."""
import concurrent.futures, hashlib, os, pathlib, subprocess
root=pathlib.Path(__file__).resolve().parents[1]
dest=root/'tools'/'native'
dest.mkdir(parents=True,exist_ok=True)
os.chdir(dest)
base='https://repo.msys2.org/mingw/mingw64/mingw-w64-x86_64-'
packages=[
('https://ziglang.org/download/0.14.1/zig-x86_64-windows-0.14.1.zip','554f5378228923ffd558eac35e21af020c73789d87afeabf4bfd16f2e6feed2c'),
(base+'libx264-0.165.r3222.b35605a-3-any.pkg.tar.zst','d034c2a4bc8966b8301d48bde2b9d251057683717c17a03dbc402d160cc0e726'),
(base+'libyuv-1924.r2921.644251f25-2-any.pkg.tar.zst','6a1457f9ec1873f80cbc907138a207897bada49efba56062e2b40bda4269dd6d'),
(base+'libwinpthread-14.0.0.r777.g38da246f8-2-any.pkg.tar.zst','d91352e827624a80a91a11bc164453156ff51ef5628098c33ddb4d5316134d07')]
def get(row):
    url,digest=row
    path=pathlib.Path(url.split('/')[-1])
    if not path.exists() or hashlib.sha256(path.read_bytes()).hexdigest()!=digest:
        subprocess.run(['curl.exe','-fLsS','--retry','2','--max-time','300',url,'-o',str(path)],check=True)
    if hashlib.sha256(path.read_bytes()).hexdigest()!=digest: raise ValueError(str(path))
    print('Verified',path,flush=True)
    subprocess.run(['tar.exe','-xf',str(path)]+([] if path.suffix=='.zip' else ['mingw64']),check=True)
    print('Extracted',path,flush=True)
if __name__=='__main__':
    with concurrent.futures.ThreadPoolExecutor(4) as pool: list(pool.map(get,packages))
