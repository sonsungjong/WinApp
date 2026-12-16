namespace WinWPF.Tests;
internal static partial class Integration
{
    static async Task TraceExercise(){
        string dir=Path.Combine(Services.Voice.VoiceEngine.Project,"obj","trace-test-"+Guid.NewGuid().ToString("N"));
        var t=new Timing(ModelChoice.Default,0,null);
        try{
            await t.Run(async ()=>{
                Timing.Phase("test stage",1);
                await Task.Run(()=>Timing.Note("test thread"));
                throw new UserNotice("PRIVATE-DATA-DO-NOT-LOG");
            },CancellationToken.None);
        }catch(UserNotice){}
        Check(Timing.Current==null&&t.Report().Contains("test thread"),"timing crosses threads and restores context");
        var c=new Timing(ModelChoice.Default,0,null);
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try{await c.Run(()=>Task.FromCanceled(cancel.Token),cancel.Token);}catch(OperationCanceledException){}
        var file=Path.Combine(dir,"timing.jsonl");
        try{
            MainViewModel.AppendTiming(dir,t);MainViewModel.AppendTiming(dir,c);
            var lines=File.ReadAllLines(file);
            Check(lines.Length==2&&!lines.Any(x=>x.Contains("PRIVATE-DATA")),"two JSONL records without exception content");
            var r=JsonSerializer.Deserialize<JsonElement>(lines[0]);
            var r2=JsonSerializer.Deserialize<JsonElement>(lines[1]);
            Check(r.GetProperty("state").GetString()=="중단: UserNotice"&&r2.GetProperty("state").GetString()=="취소","failure and cancellation outcomes");
            Check(r.GetProperty("firstClickMs").ValueKind==JsonValueKind.Null&&Math.Abs(r.GetProperty("rows").EnumerateArray().Sum(x=>x.GetProperty("ms").GetDouble())-t.TotalMs!.Value)<.1,"no click claimed; sum equals elapsed");
        }finally{
            if(File.Exists(file))File.Delete(file);
            if(Directory.Exists(dir))Directory.Delete(dir);
        }
    }
    static async Task ModelLatency(){
        using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var drawing=new DrawingVisual();
        using(var g=drawing.RenderOpen()){
            g.DrawRectangle(Brushes.White,null,new Rect(0,0,512,320));
            g.DrawRoundedRectangle(Brushes.LightBlue,new Pen(Brushes.DarkBlue,1),new Rect(160,120,192,72),6,6);
            g.DrawText(new FormattedText("검증",System.Globalization.CultureInfo.GetCultureInfo("ko-KR"),
                FlowDirection.LeftToRight,new Typeface("Malgun Gothic"),25,Brushes.Black,1),new Point(230,135));
        }
        var img=new RenderTargetBitmap(512,320,96,96,PixelFormats.Pbgra32);img.Render(drawing);img.Freeze();
        var frame=new Frame(1,DateTimeOffset.UtcNow,new Source(-1,0,"Synthetic blank fixture"),img,[]);
        var trace=new Timing(ModelChoice.Default,0,null);
        try{await trace.Run(async ()=>{
            Timing.Phase("계획 시작",1);
            var plan=await DesktopAgent.Infer("검증 버튼을 한 번 눌러 주세요.",frame,
                JsonSerializer.Serialize(new{foregroundDialogButtons=new[]{"검증"}}),null,timer.Token);
            Check(plan.Action is "click" or "clickPoint","button action returned, no execution");
        },timer.Token);}
        finally{
            Console.WriteLine(trace.Report());
            Console.WriteLine(JsonSerializer.Deserialize<JsonElement>(trace.Json()).GetProperty("info"));
        }
    }
    static async Task LatencyExercise(){
        using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(95));
        var ct=timer.Token;
        var initial=InputFence.Take();
        int changed=0,unavailable=0,held=0,quiet=0;
        for(int i=0;i<60&&quiet<8;i++){
            await Task.Delay(250,ct);
            var now=InputFence.Take();
            if(!now.Available)unavailable++;
            else if(now!=initial||now.Age<600)changed++;
            else if(!now.Ready)held++;
            else{quiet++;continue;}
            quiet=0;initial=now;
        }
        Console.WriteLine($"Preflight samples: input changed/recent={changed}, held={held}, unavailable={unavailable}, quiet={quiet}");
        if(quiet<8)throw new Exception("desktop not idle");
        await initial.RequireQuiet(ct);
        using var child=Launch("--fixture","--latency-target");
        var vm=new MainViewModel("WinWPF.Test."+Guid.NewGuid().ToString("N"));
        try{
            if(!long.TryParse(await child.StandardOutput.ReadLineAsync(ct),out var h)||h==0)throw new Exception("fixture HWND missing");
            await Task.Delay(400,ct);
            var src=Native.Inspect((nint)h,out _);
            if(src==null||src.Title!=Title||src.Pid!=child.Id||Native.GetForegroundWindow()!=src.Handle)
                throw new Exception("test window not foreground");
            if(Environment.GetCommandLineArgs().Contains("--local-only")){
                var guard=InputFence.Take();
                await guard.RequireQuiet(ct);
                if(!ControlService.Names(src).Contains("검증"))throw new Exception("test button absent");
                var local=new Timing(ModelChoice.Default,0,null);
                try{
                    await local.Run(async ()=>{
                        Timing.Phase("버튼 직접 실행",1);
                        await VisualButton.Click(src,"검증",new CaptureService(),
                            ()=>!child.HasExited&&Native.GetForegroundWindow()==src.Handle&&guard.Ready,
                            ModelChoice.Default,false,"",ct);
                    },ct);
                }finally{Console.WriteLine(local.Report());}
                if(local.SendMs==null||local.FirstClickMs==null)throw new Exception("no native click");
                long handled=long.Parse((await child.StandardOutput.ReadLineAsync(ct))!);
                double at=Timing.Ms(handled-local.Origin);
                Console.WriteLine($"Button handler from local start: {at:F4} ms; from SendInput return: {at-local.FirstClickMs:F4} ms");
                Check(at>0&&at<local.TotalMs&&local.SendMs>=0,"local-only QPC and button delivery");
                return;
            }
            vm.Current=src;
            vm.ShareCommand.Execute(null);
            while(vm.Active&&vm.Preview==null)await Task.Delay(50,ct);
            Check(vm.Active&&vm.Current==src&&!vm.WithMic&&vm.Route==0,"only the fixture is shared");
            await InputFence.Take().RequireQuiet(ct);
            const string request="현재 시험 창에서 검증 버튼을 한 번 눌러주세요. 접근성 이름으로 click 동작을 사용하세요. 완료가 보이면 끝입니다.";
            vm.Typed=request;
            vm.AskCommand.Execute(null);
            while(vm.Busy)await Task.Delay(20,ct);
            var trace=vm.LastTiming??throw new Exception("missing timing");
            var json=trace.Json();
            Console.WriteLine(trace.Report());
            using var doc=JsonDocument.Parse(json);
            var root=doc.RootElement;
            Console.WriteLine(root.GetProperty("info"));
            Check(!json.Contains("검증 버튼을")&&!json.Contains(Title)&&!json.Contains("jpg")&&!json.Contains("시험 창"),"no prompt or title in timing");
            if(trace.FirstClickMs==null)throw new Exception("no click: "+vm.Message);
            long clicked=long.Parse((await child.StandardOutput.ReadLineAsync(ct))!);
            var delivery=Timing.Ms(clicked-trace.Origin);
            Console.WriteLine($"fixture button handler: {delivery:F4} ms from submit; delta from SendInput return: {delivery-trace.FirstClickMs:F4} ms");
            var rows=root.GetProperty("rows").EnumerateArray();
            Check(trace.SendMs>=0&&trace.FirstClickMs<=trace.TotalMs&&delivery>0&&delivery<trace.TotalMs,"native timing and fixture acknowledgment");
            Check(Math.Abs(rows.Sum(x=>x.GetProperty("ms").GetDouble())-trace.TotalMs!.Value)<.1,"no double counting");
            Check(root.GetProperty("state").GetString()=="완료"&&root.GetProperty("calls").GetInt32()>=2,"final observation");
        }finally{
            vm.Dispose();
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(800))child.Kill();}
        }
    }
}
