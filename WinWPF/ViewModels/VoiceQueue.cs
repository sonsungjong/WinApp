using WinWPF.Services.Voice;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    VoiceInbox? inbox;
    VoiceEngine? streamEngine;
    bool clearing;
    string micStatus="",micState="연결 중…",lastHeard="";
    public string MicStatus{get=>micStatus;private set=>Set(ref micStatus,value);}
    void RefreshVoice(){
        if(mic==null)return;
        int n=inbox?.Waiting??0;
        MicStatus=micState+(n>0?$" · {n}건 대기 · {lastHeard[..Math.Min(32,lastHeard.Length)]}":"");
    }
    void ClearVoice(){
        clearing=true;lastHeard="";inbox?.Clear();
        streamEngine?.Signal("clear");
    }
    bool Submit(string text){
        string command=string.Concat(text.Where(c=>!char.IsWhiteSpace(c)&&!char.IsPunctuation(c)));
        if(command is "화면공유중지" or "공유중지" or "모두중지" or "그만" or "그만해"){
            End("음성으로 공유를 중지했습니다.");return true;
        }
        if(command is "마이크꺼" or "마이크꺼줘" or "듣기중지"){Mute();return true;}
        if(command is "작업취소" or "작업중지" or "멈춰" or "멈춰줘" or "전부취소" or "취소"){
            ClearVoice();VoiceLabel="현재 작업과 대기 지시를 취소했습니다.";return true;
        }
        lastHeard=text;
        if(inbox?.Add(text)==true)return true;
        MicStatus="대기열이 가득 차 이번 지시는 받지 못했습니다.";return false;
    }
    void VoiceEvent(JsonElement data){
        if(data.TryGetProperty("cleared",out _)){clearing=false;micState="● 듣는 중";}
        else if(data.TryGetProperty("warning",out var warning)){
            micState=warning.GetString() switch{
                "full"=>"음성 대기열 가득 참 · 이번 발화 제외","length"=>"발화가 너무 길어 제외했습니다.",
                _=>"오디오 누락 · 해당 발화 제외"};
        }else if(data.TryGetProperty("muted",out _))micState="음성 재생 중 · 에코 방지";
        else if(data.TryGetProperty("listening",out _))micState="● 듣는 중";
        else if(data.TryGetProperty("recognizing",out _))micState="● 듣는 중 · 음성 인식 중";
        else if(data.TryGetProperty("text",out var v)){
            micState="● 듣는 중";
            string phrase=v.GetString()?.Trim()??"";
            if(!clearing&&phrase.Length>0){
                if(Environment.TickCount64<echoUntil&&IsEcho(phrase,voiceReference))micState="● 듣는 중 · 재생 음성 제외";
                else if(!Submit(phrase))return;
            }
        }
        RefreshVoice();
    }
    string voiceReference="";
    long echoUntil;
    static string CompactSpeech(string s)=>string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    internal static bool IsEcho(string speech,string reference){
        string phrase=CompactSpeech(speech);
        return phrase.Length>=3&&CompactSpeech(reference).Contains(phrase,StringComparison.Ordinal);
    }
    async Task SpeakResponse(string message,CancellationToken ct){
        var session=mic;
        try{
            await VoiceEngine.Speak(message,ct,()=>{
                if(session!=null&&ReferenceEquals(session,mic)){
                    voiceReference=message;echoUntil=long.MaxValue;
                }
            });
        }finally{
            if(ReferenceEquals(session,mic))echoUntil=Environment.TickCount64+1750;
        }
    }
}
