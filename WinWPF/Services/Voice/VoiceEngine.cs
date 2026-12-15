using System.Media;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;
namespace WinWPF.Services.Voice;
internal sealed class VoiceEngine:IDisposable
{
    internal static readonly string Project=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../.."));
    readonly Process python;
    public VoiceEngine():this(false){}
    internal VoiceEngine(bool testDevice){
        var psi=new ProcessStartInfo(Path.Combine(Project,@".voice\Scripts\python.exe")){
            WorkingDirectory=Project,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        psi.ArgumentList.Add("-u");psi.ArgumentList.Add(testDevice?Path.Combine(Project,"Tests","voice_device.py"):Path.Combine(Project,"Voice","worker.py"));psi.ArgumentList.Add("--events");
        python=Process.Start(psi)??throw new UserNotice("음성 인식기를 실행할 수 없습니다.");
        python.BeginErrorReadLine();
    }
    internal async Task SendTestAudio(byte[] wave,CancellationToken ct){
        await python.StandardInput.WriteLineAsync(("test:"+Convert.ToBase64String(wave)).AsMemory(),ct);
        await python.StandardInput.FlushAsync(ct);
    }
    internal bool Running=>Volatile.Read(ref disposed)==0&&!python.HasExited;
    async Task<JsonElement> Receive(CancellationToken ct,bool waitingForSpeech=false){
        var line=python.StandardOutput.ReadLineAsync(ct).AsTask();
        string? s=waitingForSpeech?await line:await line.WaitAsync(TimeSpan.FromSeconds(70),ct);
        if(s==null)throw new UserNotice("음성 인식기가 종료됐습니다. CUDA와 모델을 확인하세요.");
        var data=JsonSerializer.Deserialize<JsonElement>(s);
        if(data.TryGetProperty("error",out var e))throw new UserNotice("음성 인식: "+e.GetString());
        return data;
    }
    public async Task Ready(CancellationToken ct){
        await python.StandardInput.WriteLineAsync("ready");
        var r=await Receive(ct);
        if(!r.GetProperty("ready").GetBoolean()||r.GetProperty("device").GetString()!="cuda")throw new UserNotice("GPU 준비 실패");
    }
    internal void Signal(string command){
        if(command is not ("mute" or "resume" or "clear"))throw new ArgumentException(nameof(command));
        try{if(Running){python.StandardInput.WriteLine(command);python.StandardInput.Flush();}}
        catch(InvalidOperationException)when(disposed!=0){}
    }
    internal async Task Stream(CancellationToken ct,Action<JsonElement> publish){
        ct.ThrowIfCancellationRequested();
        await python.StandardInput.WriteLineAsync("stream");
        for(;;){
            var e=await Receive(ct,true);
            ct.ThrowIfCancellationRequested();
            publish(e);
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }
    public async Task<string> Listen(CancellationToken ct,byte[]? sample=null,Action<string>? status=null){
        ct.ThrowIfCancellationRequested();
        var sw=Stopwatch.StartNew();
        await python.StandardInput.WriteLineAsync(sample==null?"listen":"test:"+Convert.ToBase64String(sample));
        if(sample==null){
            var started=await Receive(ct);
            ct.ThrowIfCancellationRequested();
            if(!started.GetProperty("listening").GetBoolean())throw new UserNotice("마이크를 시작하지 못했습니다.");
            status?.Invoke($"● 듣는 중 · 마이크 연결 {sw.ElapsedMilliseconds}ms");
            var pending=await Receive(ct,true);
            ct.ThrowIfCancellationRequested();
            if(!pending.GetProperty("processing").GetBoolean())throw new UserNotice("음성 수신 실패");
            status?.Invoke(pending.GetProperty("modelReady").GetBoolean()?"음성 인식 중…":"음성을 받았습니다 · GPU 준비 중…");
        }
        return (await Receive(ct)).GetProperty("text").GetString()??"";
    }
    public static async Task<byte[]> Synthesize(string message,CancellationToken ct){
        using var speaker=new SpeechSynthesizer();
        speaker.Voice=SpeechSynthesizer.AllVoices.FirstOrDefault(v=>v.Language.StartsWith("ko",StringComparison.OrdinalIgnoreCase))
            ??throw new UserNotice("한국어 Windows 음성이 없습니다.");
        speaker.Options.AudioPitch=1;
        using var stream=await speaker.SynthesizeTextToStreamAsync(message);
        ct.ThrowIfCancellationRequested();
        using var reader=new DataReader(stream.GetInputStreamAt(0));
        var length=await reader.LoadAsync((uint)stream.Size);
        var wav=new byte[length];reader.ReadBytes(wav);return wav;
    }
    public static async Task Speak(string text,CancellationToken ct,Action? beforePlayback=null){
        byte[] wav=await Synthesize(text,ct);
        using var player=new SoundPlayer(new MemoryStream(wav));
        ct.ThrowIfCancellationRequested();beforePlayback?.Invoke();
        using var stop=ct.Register(player.Stop);
        await Task.Run(()=>{ct.ThrowIfCancellationRequested();player.PlaySync();},ct);
    }
    int disposed;
    public void Dispose(){
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        try{if(!python.HasExited)python.Kill(true);}catch(InvalidOperationException){}
        python.Dispose();
    }
}
