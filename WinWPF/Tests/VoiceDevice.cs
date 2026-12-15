using WinWPF.Services.Voice;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    internal async Task PrimeFixtureAudio(CancellationToken ct){
        if(testChannel==null||Route!=2||!Active||Current?.Monitor!=false||mic!=null||warm!=null)
            throw new InvalidOperationException("only for an isolated test window with a mock responder");
        warm=new VoiceEngine(true);
        await warm.SendTestAudio(await VoiceEngine.Synthesize("계산기를 열어 주세요.",ct),ct);
        await warm.SendTestAudio(await VoiceEngine.Synthesize("화면의 글자를 읽어 주세요.",ct),ct);
        await warm.Ready(ct);
    }
}
