using System.Windows.Input;
using WinWPF.Services.Voice;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    CancellationTokenSource? mic;
    bool reading,withMic=true,working;
    internal bool Busy=>working||inbox?.Busy==true;
    int route; public int Route{get=>route;set{if(Idle&&value>=0&&Set(ref route,value)){Raise(nameof(SelectModel));Raise(nameof(SelectFast));}}}
    string typed="",transcript="",voiceLabel="텍스트 또는 마이크로 지시하세요.";
    string chatId=""; string? prior;
    record Turn(string Id,string Text,Frame Frame,TaskCompletionSource<string> Answer);
    Turn? turn;
    VoiceEngine? warm;
    public bool WithMic{get=>withMic;set{
        if(!Set(ref withMic,value))return;
        if(value)Preload();else ReleaseWarm();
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
    public bool ReadAloud{get=>reading;set=>Set(ref reading,value);}
    public string VoiceLabel{get=>voiceLabel;set=>Set(ref voiceLabel,value);}
    public string Typed{get=>typed;set=>Set(ref typed,value);}
    public string Transcript{get=>transcript;set=>Set(ref transcript,value);}
    public string MicButton=>mic!=null?"마이크 끄기":"마이크 켜기";
    public RelayCommand MicCommand{get;private set;}=null!;
    public RelayCommand AskCommand{get;private set;}=null!;
    public RelayCommand ShareCommand{get;private set;}=null!;
    void InitSpeech(){
        ShareCommand=new(()=>{
            prior=null;chatId=Guid.NewGuid().ToString("N");Start();
            if(!Active)return;
            VoiceLabel=Route==0?"GPT · Codex 직접":Direct?"DGX 직접 요청 모드":"대화에서 직접 조회";
            if(WithMic)Toggle();
        },()=>Idle);
        MicCommand=new(Toggle,()=>Active);
        AskCommand=new(async ()=>{
            var text=Typed.Trim();if(text.Length==0||!Active)return;
            if(inbox!=null){if(Submit(text))Typed="";return;}
            if(working)return;
            Typed="";
            try{await Converse(text,live!.Token);}
            catch(OperationCanceledException){}catch(Exception ex){if(Active)Message=Notice(ex);}
        },()=>Active&&(inbox!=null||!working)&&!string.IsNullOrWhiteSpace(Typed));
    }
    static string Notice(Exception ex)=>ex is UserNotice?ex.Message:"응답을 처리하지 못했습니다. "+ex.GetType().Name;
    void Mute(){
        var old=mic;mic=null;var queue=inbox;inbox=null;streamEngine=null;
        queue?.Clear();old?.Cancel();clearing=false;MicStatus="";lastHeard=voiceReference="";echoUntil=0;
        Raise(nameof(MicButton));VoiceLabel="마이크 꺼짐";
        CommandManager.InvalidateRequerySuggested();
    }
    void EndSpeech(){
        Mute();ReleaseWarm();turn?.Answer.TrySetCanceled();turn=null;Typed="";Transcript="";working=false;
    }
    async void Toggle(){
        if(mic!=null){Mute();return;}
        if(working||live==null)return;
        var c=CancellationTokenSource.CreateLinkedTokenSource(live.Token);mic=c;Raise(nameof(MicButton));
        var ct=c.Token;
        try{
            MicStatus="마이크 연결 중…";
            using var stt=AcquireVoice();streamEngine=stt;
            using var shutdown=ct.Register(stt.Dispose);
            inbox=new VoiceInbox(Converse,e=>{
                if(ct.IsCancellationRequested||!ReferenceEquals(c,mic))return;
                if(e.Message==InputFence.Interrupted)ClearVoice();
                Message=Notice(e);VoiceLabel="작업 중단";
            },()=>{if(ReferenceEquals(c,mic))RefreshVoice();},ct);
            await stt.Stream(ct,data=>{if(ReferenceEquals(c,mic))VoiceEvent(data);});
        }catch(Exception e){if(!ct.IsCancellationRequested)Message=Notice(e);}
        finally{if(ReferenceEquals(c,mic))Mute();c.Dispose();}
    }
    async Task Converse(string text,CancellationToken ct){
        if(ReadingCommand(text))return;
        if(working||live==null||Current==null)return;
        working=true;CommandManager.InvalidateRequerySuggested();
        var session=live;
        try{
            var fence=InputFence.Take();
            var g=generation;
            Transcript=text;VoiceLabel="화면 준비 중…";
            for(int i=0;i<50&&frame==null;i++)await Task.Delay(100,ct);
            ct.ThrowIfCancellationRequested();
            var f=frame??throw new UserNotice("첫 화면이 준비되지 않았습니다.");
            if(DateTimeOffset.UtcNow-f.At>TimeSpan.FromSeconds(6))throw new UserNotice("새 화면을 기다려 주세요.");
            Native.Check(f.Source);
            if(Route!=2){await Act(text,f,g,fence,ct);return;}
            VoiceLabel="OpenClaw 요청 대기 · 대화에서 화면 요청 확인이라고 알려 주세요.";
            var t=new Turn(Guid.NewGuid().ToString("N"),text,f,new(TaskCreationOptions.RunContinuationsAsynchronously));turn=t;
            string response;
            try{response=await t.Answer.Task.WaitAsync(TimeSpan.FromSeconds(150),ct);}
            finally{if(ReferenceEquals(t,turn))turn=null;}
            ct.ThrowIfCancellationRequested();Native.Check(f.Source);
            var reply=Assistant.Parse(response);
            await Handle(new Request(reply.Shapes?.Length>0?"draw":"say",reply.Text,Shapes:reply.Shapes,Overlay:reply.Overlay),ct);
            if(reply.Action is not(null or "none")){
                if(g!=generation)return;
                await ApplyReply(reply,f,g,fence,ct);
            }
            if(ReadAloud){VoiceLabel="음성 답변 중…";await SpeakResponse(Message,ct);}
            VoiceLabel="응답 완료";
        }finally{if(ReferenceEquals(live,session)){working=false;CommandManager.InvalidateRequerySuggested();if(mic==null)VoiceLabel="마이크 꺼짐";}}
    }
    async Task<object> Relay(Request q,CancellationToken ct){
        if(q.Op=="turn"){
            for(int i=0;turn==null&&i<40&&Active;i++)await Task.Delay(150,ct);
            if(turn is not Turn t)return new{pending=false};
            return new{pending=true,id=t.Id,message=t.Text,at=t.Frame.At,jpeg=CaptureService.Preview(t.Frame.Image)};
        }
        if(turn is not Turn waiting||q.Name!=waiting.Id||string.IsNullOrWhiteSpace(q.Text))
            throw new UserNotice("일치하는 음성 요청이 없습니다.");
        _=Assistant.Parse(q.Text);
        if(!waiting.Answer.TrySetResult(q.Text))throw new UserNotice("이미 처리된 요청입니다.");
        return new{accepted=true};
    }
}
