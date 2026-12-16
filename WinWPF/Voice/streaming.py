"""Continuous microphone reader. Recognition consumes completed phrases separately."""
import queue
import threading
import time
import numpy as np

def receive(sd, messages, muted, stopping, emit, resample, epoch):
    try:
        t=time.perf_counter()
        rate=int(sd.query_devices(kind='input')['default_samplerate'])
        block=rate//20
        buf=[]; silence=voice=0
        with sd.InputStream(channels=1,dtype='float32',samplerate=rate,blocksize=block) as mic:
            if not mic.active:
                raise RuntimeError('Microphone did not start')
            emit(listening=True,openMs=round(1000*(time.perf_counter()-t)))
            current=epoch[0]
            while not stopping.is_set():
                v,overrun=mic.read(block)
                if overrun or muted.is_set() or current!=epoch[0]:
                    buf=[];silence=voice=0;current=epoch[0]
                    if overrun:emit(warning='overflow')
                    continue
                v=v[:,0].copy()
                buf.append(v)
                if float(np.sqrt(np.mean(v*v)))>.006:
                    voice+=1;silence=0
                else:
                    silence+=1
                    if voice<3 and silence>=6:voice=0
                if voice<3 and len(buf)>9:buf.pop(0)
                if voice<3:continue
                if silence<13 and len(buf)<360:continue
                if len(buf)>=360 and silence<13:
                    # Never execute a truncated command.
                    emit(warning='length')
                    while not stopping.is_set() and silence<13:
                        v,_=mic.read(block)
                        silence=silence+1 if float(np.sqrt(np.mean(v*v)))<=.006 else 0
                else:
                    audio=resample(np.concatenate(buf),rate)
                    try:messages.put_nowait((current,audio,time.perf_counter(),silence*50))
                    except queue.Full:emit(warning='full')
                buf=[];silence=voice=0
    except Exception as error:
        emit(error=str(error)[:200])
        stopping.set()

def stream(sd,stt,transcribe,output,resample,commands):
    messages=queue.Queue(maxsize=8)
    muted=threading.Event()
    stopping=threading.Event()
    epoch=[0]
    lock=threading.Lock()
    def emit(**data):
        with lock:output(**data)
    def controls():
        for command in commands:
            cmd=command.strip()
            if cmd==b'mute':
                muted.set()
                emit(muted=True)
            elif cmd==b'resume':
                muted.clear()
                emit(listening=True)
            elif cmd==b'clear':
                with lock:
                    epoch[0]+=1
                    while True:
                        try:messages.get_nowait()
                        except queue.Empty:break
                    output(cleared=True)
            else:break
        stopping.set()
    threading.Thread(target=controls,daemon=True).start()
    threading.Thread(target=receive,args=(sd,messages,muted,stopping,emit,resample,epoch),daemon=True).start()
    while not stopping.is_set():
        try:seq,audio,queued,tail_ms=messages.get(timeout=.15)
        except queue.Empty:continue
        if seq!=epoch[0]:continue
        dequeued=time.perf_counter()
        model,_=stt.result()
        ready=time.perf_counter()
        emit(recognizing=True)
        started=time.perf_counter()
        text=transcribe(model,audio)
        done=time.perf_counter()
        del audio
        with lock:
            if seq==epoch[0] and not stopping.is_set():
                output(text=text,endSilenceMs=tail_ms,sttQueueMs=round((dequeued-queued)*1000,2),
                modelWaitMs=round((ready-dequeued)*1000,2),sttMs=round((done-started)*1000,2))
