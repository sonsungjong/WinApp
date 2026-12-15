"""No hardware: interleave real stream reader, controls and a deliberately slow recognizer."""
import sys,pathlib,threading,queue,time
from concurrent.futures import Future
import numpy as np
sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'Voice'))
from streaming import stream
wave=queue.Queue()
commands=queue.Queue()
events=queue.Queue()
waiting=threading.Event()
seen=threading.Event()
class Device:
    def query_devices(self,kind):return dict(default_samplerate=16000)
    def InputStream(self,**kw):return self
    def __enter__(self):return self
    def __exit__(self,*args):pass
    active=True
    def read(self,block):
        level=wave.get(timeout=5)
        if level==2:seen.set()
        return np.full((block,1),level*.03,dtype=np.float32),False
def send(level):
    for v in [level]*8+[0]*15:wave.put(v)
def infer(model,v):
    code=round(float(np.max(v))/.03)
    if code in (1,3):
        assert waiting.wait(3)
    return str(code)
def take(field,out=None):
    r=events.get(timeout=4)
    assert field in r and (out==None or r[field]==out),r
model=Future();model.set_result((True,0))
t=threading.Thread(target=stream,args=(Device(),model,infer,lambda **v:events.put(v),lambda v,r:v,iter(commands.get,None)),daemon=True)
t.start();take('listening')
send(1);take('recognizing')
send(2);assert seen.wait(2),"second phrase blocked by STT"
waiting.set();take('text','1');take('recognizing');take('text','2')
print("PASS continued input during STT + ordered transcripts")
waiting.clear();send(3);take('recognizing');send(4)
commands.put(b'clear');take('cleared');waiting.set()
commands.put(b'mute');take('muted');send(5)
time.sleep(.15);commands.put(b'resume');take('listening')
send(6);take('recognizing');take('text','6')
commands.put(None);wave.put(0);t.join(timeout=2)
assert not t.is_alive()
print("PASS cancel queued/active recognition + echo mute + resumed input")
