"""Exercise the real worker and its stdin/out protocol without loading or opening a microphone."""
import sys,pathlib,time
sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'Voice'))
import worker
import numpy as np
worker.np=np
class FakeAudio:
    def __init__(self):
        gap=np.zeros(19200,dtype=np.float32)
        self.samples=np.concatenate([gap,worker.sample(sys.stdin.buffer.readline().strip()),gap,
                                     worker.sample(sys.stdin.buffer.readline().strip()),gap])
        self.i=0
    active=True
    def query_devices(self,kind):return {'default_samplerate':16000}
    def __enter__(self):return self
    def __exit__(self,*args):pass
    def InputStream(self,**kwargs):return self
    def read(self,block):
        time.sleep(.012)
        a=self.samples[self.i:self.i+block]
        self.i+=block
        if len(a)<block:a=np.zeros(block,dtype=np.float32)
        return a.reshape((-1,1)),False
mic=FakeAudio()
worker.load_audio=lambda:mic
worker.run()
