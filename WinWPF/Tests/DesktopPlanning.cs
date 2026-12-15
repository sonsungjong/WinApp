using WinWPF.Services.Voice;
namespace WinWPF.Tests;
internal static partial class Integration
{
    static async Task DesktopPlanning(){
        // Synthetic observations only. Never execute the returned actions.
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var image=BitmapSource.Create(540,130,96,96,PixelFormats.Bgra32,null,new byte[540*130*4],540*4);
        image.Freeze();
        var frame=new Frame(1,DateTimeOffset.UtcNow,new Source(1,0,"Synthetic blank fixture"),image,[]);
        async Task<Reply> Ask(string speech,object state){
            var r=await DesktopAgent.Infer(speech,frame,JsonSerializer.Serialize(state),null,timeout.Token);
            Console.WriteLine("plan: "+r.Action+" "+r.Target+" "+r.Name);
            return r;
        }
        var open=await Ask("인터넷 좀 띄워 봐.",new{desktop=new{windows=Array.Empty<string>()}});
        Check(open.Action=="openBrowser","browser action");
        var token="win"+Random.Shared.Next(10,99);
        var move=await Ask("방금 연 거 가운데 화면으로 보내줘.",new{desktop=new{lastWindow=token,
            monitors=new[]{new{id="DISPLAY3",leftToRight=1},new{id="DISPLAY1",leftToRight=2},new{id="DISPLAY2",leftToRight=3}},
            windows=new[]{new{id=token,title="New Tab - Edge",display="DISPLAY3"}}},recent=new[]{new{action="openBrowser",result=token}}});
        Check(move.Action=="moveWindow"&&move.Target is not null&&(move.Target==token||move.Target=="last"||move.Target=="New Tab - Edge")&&move.Name is "DISPLAY1" or "center" or "middle","follow-up physical center");
        var label="memo"+Random.Shared.Next(1,100)+".txt";
        var removal=await Ask("삭제하라고",new{recyclableSelection=label,recent=new[]{new{message="Selected "+label}}});
        Check(removal.Action=="recycleSelected"&&removal.Name==label,"only identified selection");
        string name="run"+Random.Shared.Next(1,800);
        var create=await Ask($"문서 폴더에 {name}.txt 만들고 내용은 감자라고 적고 저장해.",new{desktop=new{windows=Array.Empty<string>()}});
        Check(create.Action=="createTextFile"&&create.Target=="Documents"&&create.Value=="감자","direct text save");
    }
}
