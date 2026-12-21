using System.Windows.Input;
using System.Windows.Threading;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel : Observable, IDisposable
{
    readonly Lazy<WinWPF.Services.Drawing> drawing=new();
    WinWPF.Services.Drawing paint=>drawing.Value;
    readonly CaptureService capture=new();
    readonly Dispatcher ui=Dispatcher.CurrentDispatcher;
    readonly string? testChannel;
    CancellationTokenSource? live;
    LocalBridge? bridge;
    readonly SharedFrames frames=new();
    Frame? frame=>frames.Current;
    Task? pendingFrame;
    bool localInfoOpen;
    internal Func<InputForm?,CancellationToken,Guid?>? ShowLocalInfo { get; set; }
    internal Action? LoginFormSaved { get; private set; }
    long generation;
    bool compact;
    Source[] options=[];
    Source? current=new Source(0,0,"전체 데스크톱");
    string message="화면공유를 누른 뒤 글로 입력하거나 말씀하세요.";
    string state="연결 안 됨", summary="공유 전에는 화면과 마이크가 꺼져 있습니다.";
    BitmapSource? diagram;
    public event Action<Source?,BitmapSource?>? Overlay;
    public string Device=>paint.Hardware?"DX11 · GPU":"DX11 · WARP";
    public string Message{get=>message;private set=>Set(ref message,value);}
    public string State{get=>state;private set=>Set(ref state,value);}
    public string Summary{get=>summary;private set=>Set(ref summary,value);}
    public Source[] Options{get=>options;private set=>Set(ref options,value);}
    public Source? Current{get=>current;set{if(!Active)Set(ref current,value);}}
    public bool Active=>live!=null;
    public bool Idle=>!Active;
    public bool IsCompact{get=>compact;private set=>Set(ref compact,value);}
    public BitmapSource? Preview=>frame?.Image;
    public BitmapSource? Diagram{get=>diagram;private set=>Set(ref diagram,value);}
    public RelayCommand RefreshCommand{get;} public RelayCommand StartCommand{get;}
    public RelayCommand StopCommand{get;}
    public RelayCommand ToggleCompactCommand{get;}
    public RelayCommand ExampleCommand{get;}
    public MainViewModel(string? testName=null){
        testChannel=testName;
        models=testName==null?Catalog():new(){[ModelChoice.Default.Model]=["medium","high"]};
        LoadChoice();InitSpeech();Bigger=new(()=>Scale(4));Smaller=new(()=>Scale(-4));
        RefreshCommand=new(Refresh,()=>Idle);StartCommand=new(Start,()=>Idle&&Current!=null);
        StopCommand=new(()=>End("화면 공유와 제어를 중지했습니다."),()=>Active);
        ToggleCompactCommand=new(()=>IsCompact=!IsCompact);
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
            Summary="첫 화면을 준비하고 있습니다.";Diagram=null;BeginSpeech(live.Token);Notify();_ = Poll(Current,live.Token);
        }catch(Exception e){End(e is UserNotice?e.Message:"연결할 수 없습니다. 다른 실행 창을 확인하세요.");}
    }
    async Task Poll(Source source,CancellationToken ct){
        try{
            while(!ct.IsCancellationRequested){
                if(localInfoOpen){await Task.Delay(200,ct);continue;}
                var captureTask=Task.Run(()=>capture.Capture(source,ct),ct);
                pendingFrame=captureTask;
                Frame shot;
                try{shot=await captureTask.WaitAsync(TimeSpan.FromSeconds(7),ct);}
                catch(ScreenChanged)when(source.Monitor){
                    frames.Publish(null);Raise(nameof(Preview));
                    await Task.Delay(200,ct);continue;
                }
                finally{if(ReferenceEquals(pendingFrame,captureTask))pendingFrame=null;}
                ct.ThrowIfCancellationRequested();frames.Publish(shot);Raise(nameof(Preview));
                Summary=$"{shot.Image.PixelWidth} × {shot.Image.PixelHeight}   ·   VLM 이미지   ·   {shot.At.LocalDateTime:HH:mm:ss}";
                await Task.Delay(850,ct);
            }
        }catch(Exception e){if(!ct.IsCancellationRequested)End(e is UserNotice?e.Message:"캡처가 중단됐습니다. 창을 확인하고 다시 연결하세요.");}
    }
    internal async Task EditLocalInfo(){
        if(localInfoOpen)return;
        // Manual input interrupts any outstanding control turn, just like other direct input.
        if(Busy)End("직접 설정을 열어 제어를 중지했습니다.");
        try{
            if(await LocalInput(null,null,live?.Token??CancellationToken.None)!=null)
                Message="이 PC에 로컬 정보를 저장했습니다.";
        }catch(OperationCanceledException){}
        catch(UserNotice notice){Message=notice.Message;}
        catch(Exception){Message="로컬 정보를 열 수 없습니다.";}
    }
    async Task<Guid?> LocalInput(InputForm? form,InputFence? fence,CancellationToken ct,Action? onSave=null){
        if(localInfoOpen||ShowLocalInfo==null)throw new UserNotice("로컬 정보를 열 수 없습니다.");
        var voice=streamEngine;
        localInfoOpen=true;
        try{
            voice?.Signal("mute");
            // A modal WPF window still pumps dispatcher work. Drain the in-flight frame before showing it.
            if(pendingFrame is {IsCompleted:false} shot){
                try{await shot.WaitAsync(ct);}
                catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
            }
            using var paused=await capture.Pause(ct);
            if(fence.HasValue)await fence.Value.RequireQuiet(ct);
            ct.ThrowIfCancellationRequested();
            LoginFormSaved=onSave;
            return ShowLocalInfo(form,ct);
        }finally{
            LoginFormSaved=null;
            localInfoOpen=false;
            if(voice!=null&&ReferenceEquals(voice,streamEngine)){
                clearing=true;
                voice.Signal("clear");
                voice.Signal("resume");
            }
        }
    }
    public void End(string reason){
        EndSpeech();Interlocked.Increment(ref generation);work?.Dispose();work=null;memory.Clear();goals=new();windows=new();offered=null;prior=null;lastResult="";live?.Cancel();live?.Dispose();live=null;
        bridge?.Dispose();bridge=null;
        frames.Publish(null);Diagram=null;Overlay?.Invoke(null,null);Raise(nameof(Preview));
        Message=reason;State="연결 안 됨";Summary="공유 안 함";Notify();
    }
    public async Task<object> Handle(Request q,CancellationToken ct){
        ct.ThrowIfCancellationRequested();var source=Current;
        if(!Active||source==null)throw new UserNotice("공유가 꺼져 있습니다.");
        if(localInfoOpen && q.Op!="status")throw new UserNotice("로컬 정보를 편집 중입니다.");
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
        if(q.Op is "read" or "watch" or "snapshot" or "preview"){
            using var request=CancellationTokenSource.CreateLinkedTokenSource(ct,epoch);
            var result=await frames.Reply(q,source,request.Token).WaitAsync(request.Token);
            if(!Valid(g)||Current!=source)throw new UserNotice("공유가 중지되거나 대상이 바뀌었습니다.");
            return result;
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
    public void Dispose(){End("종료");if(drawing.IsValueCreated)paint.Dispose();}
}
