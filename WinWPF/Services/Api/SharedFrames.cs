namespace WinWPF.Services.Api;

// The dispatcher owns the published frame and its text. Only recognition goes
// to a worker. It never holds the capture lock or changes the preview.
internal sealed class SharedFrames
{
    readonly Func<BitmapSource,CancellationToken,Task<Line[]>> recognize;
    readonly SemaphoreSlim reading=new(1,1);
    Line[]? cached;
    internal Frame? Current{get;private set;}

    internal SharedFrames(Func<BitmapSource,CancellationToken,Task<Line[]>>? recognize=null){
        this.recognize=recognize??new FrameOcr().Read;
    }

    internal void Publish(Frame? frame){
        Current=frame;
        cached=null;
    }

    internal async Task<object> Reply(Request request,Source source,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(request.Op=="watch"){
            long deadline=Environment.TickCount64+9000;
            while((Current?.Seq??0)<=request.After){
                if(Environment.TickCount64>=deadline)throw new UserNotice("새 화면을 기다리고 있습니다.");
                await Task.Delay(120,ct);
            }
        }
        var f=Current??throw new UserNotice("캡처 준비 중입니다.");
        void CheckFrame(){
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Current,f)||f.Source!=source||DateTimeOffset.UtcNow-f.At>TimeSpan.FromSeconds(7))
                throw new UserNotice("화면이 바뀌었거나 오래됐습니다. 다시 요청하세요.");
            Native.Check(source);
            if(f.Desktop is {} layout&&!layout.Equals(Native.VirtualScreen()))
                throw new UserNotice("모니터 배치가 변경됐습니다.");
        }
        CheckFrame();
        if(request.Op=="preview")return new{f.Seq,f.At,mime="image/jpeg",base64=CaptureService.Preview(f.Image)};
        if(request.Op=="snapshot")return new{f.Seq,f.At,mime="image/jpeg",base64=CaptureService.Jpeg(f.Image)};
        if(request.Op is not ("read" or "watch"))throw new UserNotice("지원하지 않는 요청입니다.");

        await reading.WaitAsync(ct);
        try{
            CheckFrame();
            if(cached==null){
                Line[] lines;
                try{
                    lines=await Task.Run(()=>recognize(f.Image,ct),ct);
                }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
                catch(UserNotice){throw;}
                catch(Exception){throw new UserNotice("Windows 문자 인식에 실패했습니다. 다시 요청하세요.");}
                CheckFrame();
                cached=lines;
            }
            return new{f.Seq,f.At,Title=f.PublicTitle,width=f.Image.PixelWidth,height=f.Image.PixelHeight,lines=cached};
        }finally{reading.Release();}
    }
}
