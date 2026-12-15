"""Warm the transcriber without opening a device. Only 'stream' or the legacy 'listen' opens a microphone."""
import os, sys, json, io, time, pathlib, base64, wave
from concurrent.futures import ThreadPoolExecutor

events = '--events' in sys.argv
start = time.perf_counter()
ROOT = pathlib.Path(__file__).resolve().parent
dirs = [pathlib.Path(r'C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA\v12.6\bin'),
        pathlib.Path(sys.base_prefix)/'Lib/site-packages/torch/lib']
dirs = [str(d) for d in dirs if d.exists()]
os.environ['PATH'] = os.pathsep.join(dirs + [os.environ.get('PATH','')])
dll_dirs = [os.add_dll_directory(d) for d in dirs]
os.environ['HF_HUB_OFFLINE'] = '1'

def output(**data):
    print(json.dumps(data, ensure_ascii=True), flush=True)

def elapsed(t):
    return round((time.perf_counter()-t)*1000)

def transcribe(model, audio, vad=True):
    segments,_ = model.transcribe(audio, language='ko', beam_size=5, condition_on_previous_text=False,
        vad_filter=vad, vad_parameters={'min_silence_duration_ms':500}, temperature=0)
    return ' '.join(s.text.strip() for s in segments if s.no_speech_prob < .7).strip()[:600]

def load_model():
    from faster_whisper import WhisperModel
    model = WhisperModel(str(ROOT/'models'/'turbo'), device='cuda', compute_type='float16', local_files_only=True)
    # Pay CUDA kernel and VAD initialization costs without real audio.
    silence = np.zeros(16000, dtype=np.float32)
    transcribe(model, silence, False)
    transcribe(model, silence)
    return model, elapsed(start)

def load_audio():
    import sounddevice as sd
    return sd

def resample(a, rate):
    if rate == 16000:
        return a
    return np.interp(np.arange(0,len(a),rate/16000.0),np.arange(len(a)),a).astype(np.float32)

def capture(sd, stt):
    t = time.perf_counter()
    rate = int(sd.query_devices(kind='input')['default_samplerate'])
    block = rate//20
    buf = []
    silence = voice = 0
    with sd.InputStream(channels=1,dtype='float32',samplerate=rate,blocksize=block) as mic:
        if not mic.active:
            raise RuntimeError('Microphone did not start')
        if events:
            output(listening=True, openMs=elapsed(t), modelReady=stt.done())
        # No periodic close/reopen while waiting for speech. Cancellation terminates
        # the process and frees the device. Pre-roll bounded to 450 ms.
        while True:
            v,_ = mic.read(block)
            v = v[:,0].copy()
            level = float(np.sqrt(np.mean(v*v)))
            buf.append(v)
            if level > .009:
                voice += 1
                silence = 0
            else:
                silence += 1
                if voice < 3 and silence >= 6:
                    voice = 0
            if voice < 3 and len(buf)>9:
                buf.pop(0)
            if voice >= 3 and (silence>=12 or len(buf)>=350):
                break
    return resample(np.concatenate(buf),rate)

def sample(line):
    with wave.open(io.BytesIO(base64.b64decode(line[5:])), 'rb') as stream:
        if stream.getsampwidth()!=2:
            raise RuntimeError('Expected PCM16')
        rate=stream.getframerate()
        v=np.frombuffer(stream.readframes(stream.getnframes()),dtype='<i2').astype(np.float32)/32768.
        v=v.reshape((-1,stream.getnchannels())).mean(axis=1)
        return resample(v,rate)

def run():
    with ThreadPoolExecutor(max_workers=2) as pool:
        stt=pool.submit(load_model)
        device=pool.submit(load_audio)
        if not events:  # Legacy panel waits for a single ready line on startup.
            model,ms=stt.result()
            output(ready=True, device=model.model.device, modelMs=ms)
        for line in sys.stdin.buffer:
            cmd=line.strip()
            if cmd==b'ready':
                model,ms=stt.result()
                device.result()
                output(ready=True, device=model.model.device, modelMs=ms)
                continue
            if cmd==b'stream':
                from streaming import stream
                stream(device.result(),stt,transcribe,output,resample,sys.stdin.buffer)
                return
            if cmd==b'listen':
                audio=capture(device.result(),stt)
                if events:
                    output(processing=True,modelReady=stt.done())
            elif cmd.startswith(b'test:'):
                audio=sample(cmd)
            elif cmd==b'probe':
                audio=np.zeros(16000,dtype=np.float32)
            else:
                break
            model,_=stt.result()
            result=transcribe(model,audio,cmd!=b'probe')
            output(text=result)
            del audio
if __name__=='__main__':
    try:
        import numpy as np
        run()
    except Exception as e:
        output(error=str(e)[:220]);sys.exit(1)
