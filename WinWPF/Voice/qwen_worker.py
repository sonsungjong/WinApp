"""Local Korean TTS for WinWPF. JSON lines only; never store user text or audio."""
import base64
import contextlib
import io
import json
import os
from pathlib import Path
import re
import sys
import time
import wave

ROOT = Path(__file__).resolve().parent
MODEL = ROOT / 'models' / 'Qwen3-TTS-12Hz-0.6B-CustomVoice'
os.environ.update(HF_HUB_OFFLINE='1', TRANSFORMERS_OFFLINE='1', HF_HUB_DISABLE_TELEMETRY='1',
                  TOKENIZERS_PARALLELISM='false')
out = sys.stdout.buffer

def emit(**fields):
    out.write(json.dumps(fields, ensure_ascii=True).encode('ascii') + b'\n')
    out.flush()

def phrases(text):
    # Keep decimals and word boundaries intact where possible.
    for part in re.split(r'(?<=[.!?。！？])\s+|[\r\n]+', text.strip()):
        part = part.strip()
        while len(part) > 72:
            stop = part.rfind(' ', 24, 73)
            if stop < 0:
                stop = 72
            yield part[:stop]
            part = part[stop:].lstrip()
        if part:
            yield part

def generate():
    started = time.perf_counter()
    import numpy as np
    import torch
    from qwen_tts import Qwen3TTSModel
    if not MODEL.is_dir() or not torch.cuda.is_available():
        raise RuntimeError('Local model or CUDA missing')
    device = 'cuda:1' if torch.cuda.device_count() > 1 else 'cuda:0'
    dtype = torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16
    model = Qwen3TTSModel.from_pretrained(str(MODEL), device_map=device, dtype=dtype,
                                         local_files_only=True, attn_implementation='sdpa')
    emit(ready=True, device=device, modelMs=round(1000*(time.perf_counter()-started)))
    for request in sys.stdin.buffer:
        item = json.loads(request.decode('utf-8-sig'))
        text = item['text']
        if not isinstance(text, str) or not text.strip() or len(text) > 4096:
            emit(error='invalid text')
            continue
        for part in phrases(text):
            t = time.perf_counter()
            with torch.inference_mode():
                clips, sr = model.generate_custom_voice(text=part, language='Korean', speaker='Sohee',
                    max_new_tokens=min(600, 96+len(part)*12))
            a = np.asarray(clips[0]).reshape(-1)
            if not 8000 <= sr <= 48000 or not 0 < a.size <= sr*60 or not np.isfinite(a).all():
                raise ValueError('Invalid audio')
            buffer = io.BytesIO()
            with wave.open(buffer, 'wb') as w:
                w.setnchannels(1)
                w.setsampwidth(2)
                w.setframerate(int(sr))
                w.writeframes((np.clip(a, -1, 1)*32767).astype('<i2').tobytes())
            emit(wav=base64.b64encode(buffer.getvalue()).decode('ascii'),
                 ttsMs=round(1000*(time.perf_counter()-t)))
        emit(done=True)

if __name__ == '__main__':
    with contextlib.redirect_stdout(sys.stderr):
        try:
            generate()
        except Exception as exc:
            emit(error=type(exc).__name__)
            if '--diagnose' in sys.argv:
                raise
            sys.exit(1)
