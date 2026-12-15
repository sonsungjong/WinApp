using WinWPF.Services.Voice;
namespace WinWPF.Tests;
internal static class VoiceTest {
    static async Task InboxTest(CancellationToken ct){
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order=new List<string>();var errors=new List<Exception>();int active=0,peak=0;
        var q=new VoiceInbox(async (msg,token)=>{
            peak=Math.Max(peak,++active);order.Add(msg);
            try{
                if(msg=="첫째")await gate.Task.WaitAsync(token);
                if(msg=="멈춤")await Task.Delay(Timeout.Infinite,token);
            }finally{active--;}
        },e=>errors.Add(e),()=>{},ct);
        q.Add("첫째");q.Add("둘째");q.Add("셋째");
        if(q.Waiting!=2||order.Count!=1)throw new Exception("queue lost");
        gate.SetResult();while(q.Busy)await Task.Delay(10,ct);
        q.Add("멈춤");q.Add("폐기");q.Clear();while(q.Busy)await Task.Delay(10,ct);
        q.Add("재개");while(q.Busy)await Task.Delay(10,ct);
        if(string.Join(",",order)!="첫째,둘째,셋째,멈춤,재개"||peak!=1||errors.Count!=0)throw new Exception("queue order");
        Console.WriteLine("PASS slow answer + FIFO order + cancel current/pending + resume");
    }
    public static async Task Check(){
        try{
            using var timeout=new CancellationTokenSource(90000);
            await InboxTest(timeout.Token);
            var sw=Stopwatch.StartNew();
            using var stt=new VoiceEngine();
            var token=timeout.Token;
            await stt.Ready(token);Console.WriteLine("PASS CUDA worker warmed "+sw.ElapsedMilliseconds+"ms");
            sw.Restart();await stt.Ready(token);Console.WriteLine("PASS warm handshake "+sw.ElapsedMilliseconds+"ms");
            var wav=await VoiceEngine.Synthesize("안녕하세요. 화면에 있는 글자를 읽어 주세요.",token);
            Console.WriteLine("PASS Windows Korean TTS: "+wav.Length);
            sw.Restart();
            string text=await stt.Listen(token,wav);
            Console.WriteLine("synthetic transcription "+sw.ElapsedMilliseconds+"ms");
            Console.WriteLine("STT: "+text);
            if(!text.Contains("화면")||!text.Contains("읽"))throw new Exception("roundtrip");
            var silent=(byte[])wav.Clone();Array.Clear(silent,Math.Min(100,silent.Length),Math.Max(0,silent.Length-100));
            if((await stt.Listen(token,silent)).Length>0)throw new Exception("silence");
            Console.WriteLine("PASS Korean TTS -> Whisper CUDA + silence rejected");
        }catch(Exception e){Console.WriteLine(e.ToString());throw;}
    }
}
