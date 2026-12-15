"""Fetch the public CT2 version of Whisper large-v3-turbo; never send local credentials."""
import hashlib, json, urllib.request, pathlib, sys
repo = 'mobiuslabsgmbh/faster-whisper-large-v3-turbo'
rev = '0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf'
dst = pathlib.Path(__file__).resolve().parent/'models'/'turbo'
dst.mkdir(parents=True,exist_ok=True)
info = json.load(urllib.request.urlopen(f'https://huggingface.co/api/models/{repo}/revision/{rev}?blobs=true',timeout=30))
assert info['sha']==rev
for file in info['siblings']:
    name=file['rfilename']
    if name not in {'model.bin','config.json','preprocessor_config.json','tokenizer.json','vocabulary.json'}:continue
    out=dst/name
    digest=file.get('lfs',{}).get('sha256')
    if not digest and name=='model.bin': raise RuntimeError('Expected LFS SHA256')
    def verified(p):
        if not p.is_file() or p.stat().st_size!=file['size']:return False
        with p.open('rb') as f:
            if digest:return hashlib.file_digest(f,'sha256').hexdigest()==digest
            return hashlib.sha1(b'blob '+str(file['size']).encode()+b'\0'+f.read()).hexdigest()==file['blobId']
    if not verified(out):
        tmp=out.with_suffix(out.suffix+'.part')
        start=tmp.stat().st_size if tmp.exists() and tmp.stat().st_size<file['size'] else 0
        req=urllib.request.Request(f'https://huggingface.co/{repo}/resolve/{rev}/{name}',headers={'Range':f'bytes={start}-'} if start else {})
        with urllib.request.urlopen(req,timeout=65) as r, tmp.open('ab' if r.status==206 and start else 'wb') as f:
            while chunk:=r.read(1024*1024):f.write(chunk)
        if not verified(tmp):raise RuntimeError('Checksum failed: '+name)
        tmp.replace(out)
    print('verified',name,file['size'],flush=True)
