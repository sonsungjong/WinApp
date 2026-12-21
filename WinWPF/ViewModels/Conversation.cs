using System.Windows.Input;
using WinWPF.Services.Voice;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    CancellationTokenSource? mic;
    bool reading,withMic,working;
    internal bool Busy=>working||inbox?.Busy==true;
    int route; public int Route{get=>route;set{if(Idle&&value>=0&&Set(ref route,value)){Raise(nameof(SelectModel));Raise(nameof(SelectFast));}}}
    string typed="",transcript="",voiceLabel="텍스트 또는 마이크로 지시하세요.";
    string chatId=""; string? prior;
    record Turn(string Id,string Text,Frame Frame,TaskCompletionSource<string> Answer);
    Turn? turn;
    VoiceEngine? warm;
    public bool WithMic{get=>withMic;set{
        if(!Set(ref withMic,value))return;
        if(!Active){if(value)Preload();else ReleaseWarm();return;}
        if(value)StartListening();else StopListening();
    }}
    public void Preload(){
        if(testChannel!=null||!WithMic||mic!=null||warm?.Running==true)return;
        ReleaseWarm();
        try{warm=new VoiceEngine();}
        catch(Exception){VoiceLabel="음성 준비는 마이크를 켤 때 다시 시도합니다.";}
    }
    void ReleaseWarm(){warm?.Dispose();warm=null;}
    VoiceEngine AcquireVoice(){
        var engine=warm;warm=null;
        if(engine?.Running==true)return engine;
        if(testChannel!=null)throw new UserNotice("시험용 음성 소스가 준비되지 않았습니다.");
        engine?.Dispose();return new VoiceEngine();
    }
    public bool Direct=>Route==1;
    public bool ReadAloud{get=>reading;set{
        if(!Set(ref reading,value))return;
        if(value)_=WarmTts();else StopTts();
    }}
    public string VoiceLabel{get=>voiceLabel;set=>Set(ref voiceLabel,value);}
    public string Typed{get=>typed;set{
        bool wasEmpty=string.IsNullOrWhiteSpace(typed);
        if(Set(ref typed,value)&&wasEmpty!=string.IsNullOrWhiteSpace(value))CommandManager.InvalidateRequerySuggested();
    }}
    public string Transcript{get=>transcript;set=>Set(ref transcript,value);}
    public RelayCommand AskCommand{get;private set;}=null!;
    public RelayCommand ShareCommand{get;private set;}=null!;
    void InitSpeech(){
        withMic=testChannel==null&&VoiceEngine.HasInput;
        ShareCommand=new(Start,()=>Idle);
        AskCommand=new(()=>{
            var text=Typed.Trim();
            if(Active&&text.Length>0&&Submit(text))Typed="";
        },()=>Active&&!string.IsNullOrWhiteSpace(Typed));
    }
    static string Notice(Exception ex)=>ex is UserNotice?ex.Message:"응답을 처리하지 못했습니다. "+ex.GetType().Name;
    // The queue belongs to the share, not the audio stream. Toggling the mic
    // must not cancel a submitted turn or start a second concurrent consumer.
    void BeginSpeech(CancellationToken ct){
        prior=null;chatId=Guid.NewGuid().ToString("N");
        VoiceLabel=Route==0?"GPT · Codex 직접":Direct?"DGX 직접 요청 모드":"대화에서 직접 조회";
        inbox=new VoiceInbox(Converse,e=>{
            if(ct.IsCancellationRequested)return;
            if(e.Message is InputFence.Interrupted or InputFence.Unavailable)ClearVoice();
            Message=Notice(e);VoiceLabel="작업 중단";
        },()=>{if(!ct.IsCancellationRequested)RefreshVoice();},ct);
        _=WarmTts();
        if(WithMic)StartListening();
        else{micState=MicOff;RefreshVoice();}
    }
    const string MicOff="마이크 꺼짐 · 텍스트로 지시하세요.";
    void StopListening(string status=MicOff){
        var old=mic;mic=null;streamEngine=null;clearing=false;
        old?.Cancel();ReleaseWarm();
        micState=status;RefreshVoice();
    }
    void EndSpeech(){
        StopTts();
        var queue=inbox;inbox=null;queue?.Clear();
        StopListening();MicStatus="";lastHeard=voiceReference="";echoUntil=0;
        turn?.Answer.TrySetCanceled();turn=null;Typed="";Transcript="";working=false;
    }
    async void StartListening(){
        if(mic!=null||live==null||!WithMic)return;
        using var c=CancellationTokenSource.CreateLinkedTokenSource(live.Token);
        mic=c;
        var ct=c.Token;
        micState="마이크 연결 중…";RefreshVoice();
        string failure="마이크 연결이 끊겼습니다. 텍스트로 지시하세요.";
        try{
            // Finish the two-way checkbox update before reporting an open failure.
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if(testChannel==null&&!VoiceEngine.HasInput)
                throw new UserNotice("녹음 장치가 없습니다. 연결 후 마이크를 다시 체크하세요.");
            using var stt=AcquireVoice();streamEngine=stt;
            using var shutdown=ct.Register(stt.Dispose);
            await stt.Stream(ct,data=>{if(ReferenceEquals(c,mic))VoiceEvent(data);});
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception e){
            failure=e is UserNotice?e.Message:"마이크 연결 실패 · 텍스트로 지시하세요.";
        }finally{
            if(ReferenceEquals(c,mic)){
                Set(ref withMic,false,nameof(WithMic));
                StopListening(failure);
            }
        }
    }
    async Task Converse(string text,CancellationToken ct){
        if(ReadingCommand(text))return;
        if(working||live==null||Current==null)return;
        working=true;CommandManager.InvalidateRequerySuggested();
        var session=live;
        try{
            _=WarmTts();
            var fence=InputFence.Take();
            var g=generation;
            Transcript=text;VoiceLabel="화면 준비 중…";
            Timing.Phase("첫 화면 준비",1);
            for(int i=0;i<50&&frame==null;i++)await Task.Delay(100,ct);
            ct.ThrowIfCancellationRequested();
            var f=frame??throw new UserNotice("첫 화면이 준비되지 않았습니다.");
            if(DateTimeOffset.UtcNow-f.At>TimeSpan.FromSeconds(6))throw new UserNotice("새 화면을 기다려 주세요.");
            Native.Check(f.Source);
            if(Route!=2){await Act(text,f,g,fence,ct);return;}
            Timing.FrameInfo(f);Timing.Phase("대화 연결 응답 대기");
            VoiceLabel="OpenClaw 요청 대기 · 대화에서 화면 요청 확인이라고 알려 주세요.";
            var t=new Turn(Guid.NewGuid().ToString("N"),text,f,new(TaskCreationOptions.RunContinuationsAsynchronously));turn=t;
            string response;
            try{response=await t.Answer.Task.WaitAsync(TimeSpan.FromSeconds(150),ct);}
            finally{if(ReferenceEquals(t,turn))turn=null;}
            ct.ThrowIfCancellationRequested();Native.Check(f.Source);
            Timing.Phase("대화 응답 처리");
            var reply=Assistant.Parse(response);
            await Handle(new Request(reply.Shapes?.Length>0?"draw":"say",reply.Text,Shapes:reply.Shapes,Overlay:reply.Overlay),ct);
            if(reply.Action is not(null or "none")){
                if(g!=generation)return;
                await ApplyReply(reply,f,g,fence,ct);
            }
            await FinishResponse(g,ct);
        }finally{if(ReferenceEquals(live,session)){working=false;CommandManager.InvalidateRequerySuggested();}}
    }
    async Task<object> Relay(Request q,CancellationToken ct){
        if(q.Op=="turn"){
            for(int i=0;turn==null&&i<40&&Active;i++)await Task.Delay(150,ct);
            if(turn is not Turn t)return new{pending=false};
            return new{pending=true,id=t.Id,message=t.Text,at=t.Frame.At,jpeg=CaptureService.Preview(t.Frame.Image)};
        }
        if(turn is not Turn waiting||q.Name!=waiting.Id||string.IsNullOrWhiteSpace(q.Text))
            throw new UserNotice("일치하는 음성 요청이 없습니다.");
        if(Assistant.Parse(q.Text).Form!=null)throw new UserNotice("대화 연결에서는 로컬 입력을 요청할 수 없습니다.");
        if(!waiting.Answer.TrySetResult(q.Text))throw new UserNotice("이미 처리된 요청입니다.");
        return new{accepted=true};
    }
}
