namespace WinWPF.Tests;

internal static partial class Integration
{
    // No Application, window, pipe, share, voice engine or live test fixture.
    internal static int Offline(){
        try{
            PanelCommands();
            try{default(InputFence).RequireUnchanged();throw new Exception("invalid fence accepted");}
            catch(UserNotice e){Check(e.Message==InputFence.Unavailable,"unavailable input is not user interference");}
            foreach(var label in new[]{"전송","메시지 보내기","Send message","제출","게시","Reset layout","설치 안내","로그인 도움말"})
                ControlService.ValidateLabel(label);
            Check(true,"control labels are data, not policy");
            Check(Services.Voice.Assistant.Parse("""{"text":"test","action":"click","name":"Send","finalClick":true}""").FinalClick
                && !Services.Voice.Assistant.Parse("""{"text":"test","action":"click","name":"Next"}""").FinalClick,"terminal and intermediate clicks");
            TraceExercise().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            FrameRequests().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }

    static void PanelCommands(){
        using var vm=new MainViewModel("offline"){Typed="입력 중",Route=2,ReadAloud=true};
        var message=vm.Message;
        var changed=0;
        vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.IsCompact))changed++;};
        Check(!vm.IsCompact&&vm.Idle,"full panel starts idle");
        vm.ToggleCompactCommand.Execute(null);
        Check(vm.IsCompact&&vm.Idle&&!vm.AskCommand.CanExecute(null)&&!vm.StopCommand.CanExecute(null),
            "compact opens without starting a share or enabling send");
        vm.Typed+="인 지시";
        vm.ToggleCompactCommand.Execute(null);
        Check(!vm.IsCompact&&changed==2&&vm.Message==message&&vm.Typed=="입력 중인 지시"&&
            vm.Route==2&&vm.ReadAloud&&vm.ShareCommand.CanExecute(null),
            "restore keeps draft, answer and settings");
    }

    static async Task FrameRequests(){
        var source=new Source(0,0,"synthetic");
        Frame Make(long seq){
            var image=BitmapSource.Create(80,40,96,96,PixelFormats.Bgra32,null,new byte[80*40*4],80*4);
            image.Freeze();
            return new Frame(seq,DateTimeOffset.UtcNow,source,image,[]);
        }
        var line=FrameOcr.Normalize("합계",[new(20,10,10,8),new(40,12,20,18)],80,40);
        Check(line==new Line("합계",.25,.25,.5,.5)&&FrameOcr.Normalize("빈칸",[],80,40)==null&&
            FrameOcr.Normalize("경계",[new(-1,-2,90,50)],80,40)==new Line("경계",0,0,1,1),
            "word bounds form a normalized, clipped line");

        int caller=Environment.CurrentManagedThreadId,calls=0;
        var first=Make(1);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames=new SharedFrames(async (image,ct)=>{
            int n=Interlocked.Increment(ref calls);
            if(n==1){
                started.SetResult();
                Check(Environment.CurrentManagedThreadId!=caller&&ReferenceEquals(image,first.Image)&&image.IsFrozen,
                    "worker receives the exact frozen image");
                await finish.Task;
            }
            return [line! with{Text="frame "+n}];
        });
        Task<object> Request(string op,long after=0,CancellationToken ct=default)=>frames.Reply(new(op,After:after),source,ct);
        string Text(object reply)=>JsonSerializer.SerializeToElement(reply,LocalBridge.Json)
            .GetProperty("lines")[0].GetProperty("text").GetString()!;
        frames.Publish(first);
        await Request("preview");await Request("snapshot");
        Check(calls==0&&first.Lines.Length==0,"publishing, preview and snapshot skip OCR");
        var read=Request("read");
        await started.Task;
        var watch=Request("watch");
        finish.SetResult();
        Check(Text(await read)=="frame 1"&&Text(await watch)=="frame 1"&&Text(await Request("read"))=="frame 1"&&calls==1,
            "concurrent read, watch and repeat reuse one result");
        var next=Request("watch",first.Seq);
        Check(!next.IsCompleted,"watch waits for a newer sequence");
        frames.Publish(Make(2));
        Check(Text(await next)=="frame 2"&&calls==2,"new frame invalidates cached text");
        frames.Publish(null);
        frames.Publish(Make(1));
        Check(Text(await Request("read"))=="frame 3","reused sequence in a new share cannot reuse old text");

        async Task Reject<T>(Task<object> task,string label) where T:Exception{
            try{await task;}catch(T){Check(true,label);return;}
            throw new Exception("FAIL "+label);
        }
        frames.Publish(first with{At=DateTimeOffset.UtcNow.AddSeconds(-8)});
        await Reject<UserNotice>(Request("read"),"expired frame rejected");
        using var session=new CancellationTokenSource();
        var waiting=Request("watch",1,session.Token);
        session.Cancel();
        await Reject<OperationCanceledException>(waiting,"share cancellation interrupts watch");

        var slow=new TaskCompletionSource<Line[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        frames=new SharedFrames((_,_)=>slow.Task);
        frames.Publish(first);
        var stale=Request("read");
        frames.Publish(Make(2));
        slow.SetResult([line!]);
        await Reject<UserNotice>(stale,"late result for replaced image rejected");

        using var request=new CancellationTokenSource();
        slow=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled=Request("read",ct:request.Token);
        request.Cancel();
        slow.SetResult([line!]);
        await Reject<OperationCanceledException>(cancelled,"cancelled read never publishes text");
        slow=new(TaskCreationOptions.RunContinuationsAsynchronously);
        slow.SetException(new InvalidOperationException());
        await Reject<UserNotice>(Request("read"),"recognizer failure stays local to read");
        await Request("preview");
        slow=new(TaskCreationOptions.RunContinuationsAsynchronously);
        slow.SetResult([line!]);
        Check(Text(await Request("read"))=="합계","preview and retry still work after a recognition failure");
    }
}
