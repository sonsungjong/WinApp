"""No real microphone. Exercise capture before STT readiness and a long pause."""
import importlib.util
import pathlib
import numpy as np

path = pathlib.Path(__file__).resolve().parents[1]/"Voice"/"worker.py"
spec = importlib.util.spec_from_file_location("worker_under_test",path)
w = importlib.util.module_from_spec(spec)
spec.loader.exec_module(w)
w.np = np
w.events = True
events = []
w.output = lambda **data: events.append(data)

class SlowSTT:
    def done(self):
        return False
    def result(self):
        raise AssertionError("capture must not wait on model")

class Stream:
    active = False
    count = 0
    def __enter__(self):
        self.active = True
        return self
    def __exit__(self,*args):
        self.active = False
    def read(self,n):
        assert events[0]["listening"] and not events[0]["modelReady"]
        self.count += 1
        level = 0.10 if 455 <= self.count < 465 else 0.0
        return np.full((n,1),level,dtype=np.float32),False
class Audio:
    def __init__(self):
        self.stream = Stream()
        self.opens=0
    def query_devices(self,kind):
        return {"default_samplerate":44100}
    def InputStream(self,**kw):
        self.opens+=1
        return self.stream

dev=Audio()
audio=w.capture(dev,SlowSTT())
assert not dev.stream.active and dev.opens==1
assert dev.stream.count==476 and np.count_nonzero(audio)>7900
assert len(audio)<32000
print("PASS fake mic ready before model, 22s pause without reopen, bounded pre-roll, speech retained, closed")
