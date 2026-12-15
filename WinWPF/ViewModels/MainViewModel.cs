using System.Windows.Input;
using System.Windows.Threading;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel : Observable, IDisposable
{
    readonly WinWPF.Services.Drawing paint=new();
    readonly CaptureService capture=new();
    readonly Dispatcher ui=Dispatcher.CurrentDispatcher;
    readonly string? testChannel;
    CancellationTokenSource? live;
    LocalBridge? bridge;
    Frame? frame;
    long generation;
    Source[] options=[];
    Source? current=new Source(0,0,"전체 데스크톱");
    string message="화면공유를 누르고 말씀하세요.";
    string state="연결 안 됨", summary="공유 전에는 화면과 마이크가 꺼져 있습니다.";
    BitmapSource? diagram;
    public event Action<Source?,BitmapSource?>? Overlay;
    public string Device=>paint.Hardware?"DX11 · GPU":"DX11 · WARP";
    public string Message{get=>message;private set=>Set(ref message,value);}
    public string State{get=>state;private set=>Set(ref state,value);}
    public string Summary{get=>summary;private set=>Set(ref summary,value);}
    public Source[] Options{get=>options;private set=>Set(ref options,value);}
    public Source? Current{get=>current;set{if(!Active)Set(ref current,value);}}
    public bool UseOcr {get;set;}
    public bool Active=>live!=null;
    public bool Idle=>!Active;
    public BitmapSource? Preview=>frame?.Image;
    public BitmapSource? Diagram{get=>diagram;private set=>Set(ref diagram,value);}
    public RelayCommand RefreshCommand{get;} public RelayCommand StartCommand{get;}
    public RelayCommand StopCommand{get;}
    public RelayCommand ExampleCommand{get;}
    public MainViewModel(string? testName=null){
        testChannel=testName;LoadChoice();InitSpeech();Bigger=new(()=>Scale(4));Smaller=new(()=>Scale(-4));
        RefreshCommand=new(Refresh,()=>Idle);StartCommand=new(Start,()=>Idle&&Current!=null);
        StopCommand=new(()=>End("화면 공유와 제어를 중지했습니다."),()=>Active);
        ExampleCommand=new(()=>{Diagram=paint.Render([new("box",.10f,.23f,.42f,.78f,5),new("arrow",.46f,.5f,.68f,.5f,6,"#FFC9B3FF"),new("ellipse",.72f,.24f,.93f,.76f,5,"#FFFFBF68")],720,260);Message="Direct2D · Direct3D 11 그림 예시입니다.";});
    }
    public void Refresh(){
        if(Active)return;
        Current=new Source(0,0,"전체 데스크톱");Summary="공유 전에는 화면과 마이크가 꺼져 있습니다.";
    }
    void Notify(){
        Raise(nameof(Active));Raise(nameof(Idle));Raise(nameof(SelectModel));Raise(nameof(SelectFast));
        CommandManager.InvalidateRequerySuggested();
    }
    public void Start(){
        if(Active)return;
        Current??=new Source(0,0,"전체 데스크톱");
        try{
            Native.Check(Current);live=new();bridge=new LocalBridge(ui,Handle,testChannel);
            Interlocked.Increment(ref generation);State="공유 중";Message="화면을 보며 대기 중입니다.";
            Summary="첫 화면을 준비하고 있습니다.";Diagram=null;Notify();_ = Poll(Current,live.Token);
        }catch(Exception e){End(e is UserNotice?e.Message:"연결할 수 없습니다. 다른 실행 창을 확인하세요.");}
    }
    async Task Poll(Source source,CancellationToken ct){
        try{
            while(!ct.IsCancellationRequested){
                var shot=await Task.Run(()=>capture.Capture(source,ct,UseOcr),ct).WaitAsync(TimeSpan.FromSeconds(7),ct);
                ct.ThrowIfCancellationRequested();frame=shot;Raise(nameof(Preview));
                Summary=$"{shot.Image.PixelWidth} × {shot.Image.PixelHeight}   ·   {(UseOcr?$"OCR {shot.Lines.Length}줄":"VLM 이미지")}   ·   {shot.At.LocalDateTime:HH:mm:ss}";
                await Task.Delay(850,ct);
            }
        }catch(Exception e){if(!ct.IsCancellationRequested)End(e is UserNotice?e.Message:"캡처가 중단됐습니다. 창을 확인하고 다시 연결하세요.");}
    }
    public void End(string reason){
        EndSpeech();Interlocked.Increment(ref generation);work?.Dispose();work=null;memory.Clear();windows=new();offered=null;prior=null;lastResult="";live?.Cancel();live?.Dispose();live=null;
        bridge?.Dispose();bridge=null;
        frame=null;Diagram=null;Overlay?.Invoke(null,null);Raise(nameof(Preview));
        Message=reason;State="연결 안 됨";Summary="공유 안 함";Notify();
    }
    public async Task<object> Handle(Request q,CancellationToken ct){
        ct.ThrowIfCancellationRequested();var source=Current;
        if(!Active||source==null)throw new UserNotice("공유가 꺼져 있습니다.");
        var epoch=live!.Token;
        bool Valid(long g)=>!ct.IsCancellationRequested&&!epoch.IsCancellationRequested&&Interlocked.Read(ref generation)==g;
        long g=generation;
        Native.Check(source);
        if(q.Op=="turn"||q.Op=="reply")return await Relay(q,ct);
        if(q.Op=="status")return new{state=State,control=Active,seq=frame?.Seq??0,busy=Busy};
        if(q.Op=="say"||q.Op=="draw"){
            if(q.Text is {Length:>500})throw new UserNotice("메시지는 500자 이내입니다.");
            if(q.Op=="draw"){
                var shapes=q.Shapes??throw new UserNotice("도형이 필요합니다.");
                int w=frame?.Image.PixelWidth??960,h=frame?.Image.PixelHeight??540;
                Diagram=paint.Render(shapes,w,h);
                if(q.Overlay)Overlay?.Invoke(source,Diagram);
            }else{Diagram=null;Overlay?.Invoke(null,null);}
            if(!string.IsNullOrWhiteSpace(q.Text))Message=q.Text;
            return new{shown=true};
        }
        if(q.Op=="clear"){Message="대기 중입니다.";Diagram=null;Overlay?.Invoke(null,null);return new{cleared=true};}
        if(q.Op=="watch"){
            long deadline=Environment.TickCount64+9000;
            while((frame?.Seq??0)<=q.After && Environment.TickCount64<deadline){
                await Task.Delay(120,ct);epoch.ThrowIfCancellationRequested();
            }
        }
        if(q.Op is "read" or "watch" or "snapshot" or "preview"){
            var f=frame??throw new UserNotice("캡처 준비 중입니다.");
            Native.Check(source);
            if(DateTimeOffset.UtcNow-f.At>TimeSpan.FromSeconds(7))throw new UserNotice("새 화면을 기다리고 있습니다.");
            if(q.Op=="preview")return new{f.Seq,f.At,mime="image/jpeg",base64=CaptureService.Preview(f.Image)};
            if(q.Op=="snapshot")return new{f.Seq,f.At,mime="image/jpeg",base64=CaptureService.Jpeg(f.Image)};
            return new{f.Seq,f.At,source.Title,width=f.Image.PixelWidth,height=f.Image.PixelHeight,lines=f.Lines};
        }
        // Standalone pipe calls are not a voice/text turn. A response must be
        // bound to a live turn, not an unsolicited local input request.
        if(q.Op=="buttons"){
            var target=source.Monitor?DesktopAgent.Resolve(q.Target):source;
            var items=await Task.Run(()=>ControlService.Names(target),ct);
            if(!Valid(g))throw new UserNotice("중지됨");return new{buttons=items};
        }
        throw new UserNotice("현재 지시와 연결된 동작만 실행할 수 있습니다.");
    }
    public void Dispose(){End("종료");paint.Dispose();}
}
