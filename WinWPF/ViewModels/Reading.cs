using System.Text.RegularExpressions;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    int answerSize=20;
    public int AnswerSize{get=>answerSize;private set=>Set(ref answerSize,value);}
    public RelayCommand Bigger{get;} public RelayCommand Smaller{get;}
    void Scale(int n)=>AnswerSize=n==0?20:Math.Clamp(AnswerSize+n,14,64);
    internal bool ReadingCommand(string raw){
        var s=Regex.Replace(raw,@"[\s,.?!。！？]","").ToLowerInvariant();
        if(s.Length>42)return false;
        if(Regex.IsMatch(s,@"^(조금|좀|한번|한단계|한번더|아직|지금|이거|그|화면|저|너무|답변|응답|글씨|글자|텍스트|폰트|크기|글|가|이|를|을|도|는|은|엄청|더|또)*(작아|작다|작네|작아요|작아서안보여|안보여|키워|크게|확대|늘려|작은데|작습니다|잘안보여)(줘|보여|주세요|줘요|요|봐|해|해줘|보여줘|보여주세요|해봐|해주세요)?$")){
            Scale(4);return true;
        }
        if(Regex.IsMatch(s,@"^(조금|좀|더|글자|글씨|텍스트|답변|가|를|이|너무|크기)*(작게|크다|커요|커|줄여|축소)(줘|봐|요|해줘|보여줘|주세요)?$")){Scale(-4);return true;}
        if(s is "글자크기초기화" or "기본크기로" or "원래크기로" or "글씨원래대로"){Scale(0);return true;}
        return false;
    }
}
