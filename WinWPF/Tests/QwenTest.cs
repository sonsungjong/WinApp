using WinWPF.Services.Voice;
namespace WinWPF.Tests;

internal static class QwenTest
{
    // A real in-memory GPU roundtrip. No output device, microphone, or user data.
    internal static async Task Run(){
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=timeout.Token;
        var sw=Stopwatch.StartNew();
        using var stt=new VoiceEngine();
        await stt.Ready(ct);
        Console.WriteLine($"Whisper CUDA ready {sw.ElapsedMilliseconds}ms");
        sw.Restart();
        var clips=await QwenTts.SynthesizeForTest("화면에 있는 글자를 읽어 주세요. 오늘은 날씨가 맑습니다.",ct);
        Console.WriteLine($"Qwen3-TTS cold + two sentences {sw.ElapsedMilliseconds}ms");
        if(clips.Length!=2)throw new InvalidDataException("Expected two clips");
        for(int i=0;i<clips.Length;i++){
            var wav=clips[i];
            if(BitConverter.ToInt32(wav,24)!=24000||BitConverter.ToInt16(wav,34)!=16||wav.Length<=4800)
                throw new InvalidDataException("Expected 24kHz PCM16");
            sw.Restart();
            string text=await stt.Listen(ct,wav);
            Console.WriteLine($"Clip {i+1}: {(wav.Length-44)/48}ms, STT {sw.ElapsedMilliseconds}ms: {text}");
            if(i==0?(!text.Contains("화면")||!text.Contains("글자")):!text.Contains("날씨"))
                throw new InvalidDataException("Whisper did not recognize expected Korean keywords");
        }
        Console.WriteLine("PASS Qwen3-TTS -> Whisper CUDA; no live audio");
    }
}
