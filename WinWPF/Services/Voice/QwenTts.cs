using System.Media;
namespace WinWPF.Services.Voice;

// One worker per enabled share. VoiceInbox serializes reply requests.
internal sealed class QwenTts:IDisposable
{
    readonly Process python=new();
    readonly CancellationTokenSource stopped=new();
    internal Task Ready{get;}
    internal QwenTts()=>Ready=Start();

    async Task Start(){
        try{
            var psi=new ProcessStartInfo(Path.Combine(VoiceEngine.Project,@".tts\Scripts\python.exe")){
                WorkingDirectory=VoiceEngine.Project,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
            psi.Environment["PYTHONIOENCODING"]="utf-8";
            psi.ArgumentList.Add("-u");psi.ArgumentList.Add("Voice/qwen_worker.py");
            python.StartInfo=psi;
            if(!python.Start())throw new InvalidOperationException();
            python.BeginErrorReadLine();
            var hello=await Receive(stopped.Token);
            if(!hello.GetProperty("ready").GetBoolean())throw new InvalidDataException();
        }catch{Dispose();throw;}
    }
    async Task<JsonElement> Receive(CancellationToken ct){
        var read=python.StandardOutput.ReadLineAsync(ct).AsTask();
        var line=await read.WaitAsync(TimeSpan.FromMinutes(2),ct).ConfigureAwait(false);
        if(line==null)throw new EndOfStreamException();
        var reply=JsonSerializer.Deserialize<JsonElement>(line);
        if(reply.TryGetProperty("error",out var error))throw new UserNotice("Qwen3-TTS: "+error);
        return reply;
    }
    async Task Synthesize(string text,CancellationToken ct,Func<byte[],CancellationToken,Task> consume){
        using var cancel=ct.Register(Dispose);
        try{
            await Ready;
            var token=stopped.Token;
            token.ThrowIfCancellationRequested();
            await python.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{text}).AsMemory(),token);
            await python.StandardInput.FlushAsync(token);
            bool any=false;
            for(;;){
                var reply=await Receive(token);
                token.ThrowIfCancellationRequested();
                if(reply.TryGetProperty("done",out var done)){
                    if(!done.GetBoolean()||!any)throw new InvalidDataException();
                    return;
                }
                var wav=reply.GetProperty("wav").GetBytesFromBase64();
                if(wav.Length<=44||!wav.AsSpan(0,4).SequenceEqual("RIFF"u8)||!wav.AsSpan(8,4).SequenceEqual("WAVE"u8))
                    throw new InvalidDataException();
                await consume(wav,token);
                any=true;
            }
        }catch{Dispose();ct.ThrowIfCancellationRequested();throw;}
    }
    internal Task Speak(string text,CancellationToken ct,Action beforePlayback){
        bool first=true;
        return Synthesize(text,ct,(wav,token)=>{
            if(first){beforePlayback();first=false;}
            return Task.Run(()=>{
                using var stream=new MemoryStream(wav);
                using var player=new SoundPlayer(stream);
                player.Load();
                using var stop=token.Register(player.Stop);
                token.ThrowIfCancellationRequested();
                player.PlaySync();
            },token);
        });
    }
    internal static async Task<byte[][]> SynthesizeForTest(string text,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var worker=new QwenTts();
        var pieces=new List<byte[]>();
        await worker.Synthesize(text,ct,(wav,_)=>{pieces.Add(wav);return Task.CompletedTask;});
        return pieces.ToArray();
    }
    int disposed;
    public void Dispose(){
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        stopped.Cancel();
        try{if(!python.HasExited)python.Kill(true);}
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException){}
        python.Dispose();stopped.Dispose();
    }
}
