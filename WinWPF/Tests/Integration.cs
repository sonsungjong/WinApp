using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
namespace WinWPF.Tests;

internal static partial class Integration
{
    const string Title="WinWPF test window";
    public static int Fixture(){
        var app=new Application();
        var button=new Button{Content="검증",FontSize=22,Height=48,Margin=new Thickness(18)};
        var pane=new StackPanel();
        pane.Children.Add(new TextBlock{Text="화면 확인 4070",FontSize=38,Margin=new Thickness(18),Foreground=Brushes.Black,FontFamily=new FontFamily("Malgun Gothic")});
        pane.Children.Add(button);
        var field=new TextBox{Height=42,Margin=new Thickness(12),FontSize=17};
        System.Windows.Automation.AutomationProperties.SetName(field,"시험입력");
        pane.Children.Add(field);
        var win=new Window{Title=Title,Background=Brushes.White,Content=pane,Width=480,Height=320,ShowInTaskbar=false,ShowActivated=false,Left=44,Top=64};
        if(Environment.GetCommandLineArgs().Contains("--latency-target")){
            win.Topmost=win.ShowActivated=true;
            win.Loaded+=(_,_)=>win.Activate();
            button.Click+=(_,_)=>{
                long tick=Stopwatch.GetTimestamp();
                button.Content="완료";button.IsEnabled=false;
                Console.WriteLine(tick);Console.Out.Flush();
            };
        }else button.Click+=(_,_)=>win.Title="WinWPF clicked 4070";
        if(Environment.GetCommandLineArgs().Contains("--keyboard")){
            win.ShowActivated=true;win.Topmost=true;
            win.Loaded+=(_,_)=>{win.Activate();field.Focus();};
        }
        if(Environment.GetCommandLineArgs().Contains("--pointer")){
            win.Topmost=true;
            int presses=0;
            win.PreviewMouseLeftButtonDown+=(_,e)=>{presses++;win.Title=$"WinWPF mouse {presses} count {e.ClickCount}";};
        }
        if(Environment.GetCommandLineArgs().Contains("--chat"))MockChat(win);
        if(Environment.GetCommandLineArgs().Contains("--mockdialog"))MockDialog(win);
        win.ContentRendered+=(_,_)=>{Console.WriteLine(new WindowInteropHelper(win).Handle.ToInt64());Console.Out.Flush();};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(115)};
        timer.Tick+=(_,_)=>win.Close();timer.Start();
        return app.Run(win);
    }
    static void Check(bool ok,string label){
        if(!ok)throw new Exception("FAIL "+label);
        Console.WriteLine("PASS "+label);
    }
    static Process Launch(params string[] args){
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true,StandardOutputEncoding=Encoding.UTF8};
        foreach(string a in args)info.ArgumentList.Add(a);
        return Process.Start(info)!;
    }
    public static int Run(){
        if(Environment.GetCommandLineArgs().Contains("--memory")){
            try{MemoryExercise().GetAwaiter().GetResult();return 0;}
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        int code=1;
        app.Startup+=async (_,_)=>{
            try{if(Environment.GetCommandLineArgs().Contains("--send-uia"))await SendUia();else if(Environment.GetCommandLineArgs().Contains("--send-plan"))await SendPlanning();else if(Environment.GetCommandLineArgs().Contains("--send"))await SendExercise();else if(Environment.GetCommandLineArgs().Contains("--latency-model"))await ModelLatency();else if(Environment.GetCommandLineArgs().Contains("--latency"))await LatencyExercise();else if(Environment.GetCommandLineArgs().Contains("--buttons"))await DialogExercise();else if(Environment.GetCommandLineArgs().Contains("--visual-fixture"))await VisualExercise();else if(Environment.GetCommandLineArgs().Contains("--selection-fixture"))await SelectedExercise();else if(Environment.GetCommandLineArgs().Contains("--desktop-planner"))await DesktopPlanning();else if(Environment.GetCommandLineArgs().Contains("--desktop-tools"))await DesktopExercise();else if(Environment.GetCommandLineArgs().Contains("--folder-check"))FolderExercise();else if(Environment.GetCommandLineArgs().Contains("--office"))await OfficeExercise();else if(Environment.GetCommandLineArgs().Contains("--planner"))await PlannerExercise();else if(Environment.GetCommandLineArgs().Contains("--keyboard"))await KeyboardExercise();else if(Environment.GetCommandLineArgs().Contains("--pointer"))await MouseExercise();else await Exercise();code=0;}
            catch(Exception e){Console.WriteLine(e);}
            finally{app.Shutdown(code);}
        };
        return app.Run();
    }
    static async Task Exercise(){
        var id=Guid.NewGuid().ToString("N");
        var channel="WinWPF.Test."+id;
        using var child=Launch("--fixture");
        var vm=new MainViewModel(channel);
        var panel=new MainWindow(vm,true);
        try{
            panel.Show();await Task.Delay(250);
            Check(panel.IsLoaded&&panel.ActualWidth>250&&panel.ActualHeight>160&&Math.Abs(panel.Top+panel.ActualHeight-SystemParameters.WorkArea.Bottom)<26,"WPF lower-right layout");
            string? handle=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if(!long.TryParse(handle,out var h)||h==0)throw new Exception("fixture HWND missing");
            nint hwnd=(nint)h;
            var src=Native.Inspect(hwnd,out _);
            if(src==null||src.Pid!=child.Id||src.Title!=Title)throw new Exception("fixture PID/title mismatch");
            Check(!vm.Active&&vm.Current?.Monitor==true&&vm.ShareCommand.CanExecute(null),"desktop ready without selecting window; capture off");
            Check(vm.SelectedModel=="gpt-6.3-astra"&&vm.Thinking=="medium"&&vm.Fast,"defaults and Fast");
            vm.Fast=false;vm.Thinking="high";Check(!vm.Fast&&vm.Thinking=="high","Fast off and effort switch");
            vm.Thinking="medium";vm.Fast=true;
            using(var d=new Services.Drawing()){
                var bitmap=d.Render([new("box",.1f,.2f,.9f,.9f),new("arrow",.3f,.4f,.6f,.5f),new("ellipse",.4f,.3f,.6f,.8f)],320,200);
                byte[] rgba=new byte[320*200*4];bitmap.CopyPixels(rgba,320*4,0);
                Check(rgba[3]==0 && rgba.Count(x=>x>0)>1500,"Direct2D/D3D11 pixels "+vm.Device);
            }
            vm.Current=src;vm.Route=2;vm.Start();
            Check(vm.Active,"selected fixture only");
            async Task<JsonElement> Call(object q,bool ok=true){
                var json=JsonSerializer.Serialize(q,LocalBridge.Json);
                var output=await Task.Run(()=>LocalBridge.Send(json,channel));
                var data=JsonSerializer.Deserialize<JsonElement>(output);
                if(data.GetProperty("ok").GetBoolean()!=ok)throw new Exception("Unexpected: "+output[..Math.Min(output.Length,260)]);
                return ok?data.GetProperty("data"):data;
            }
            using(var probe=Launch("--request",Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"op\":\"status\"}")),id)){
                var reply=await probe.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(9));
                Check(reply.Contains("\"ok\":true"),"separate process pipe client: "+reply[..Math.Min(135,reply.Length)]);
            }
            if(Environment.GetCommandLineArgs().Contains("--with-node")){
                var host=new ProcessStartInfo("node"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
                host.ArgumentList.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../OpenClaw/client.cjs")));
                host.ArgumentList.Add("fixture");host.ArgumentList.Add(id);
                host.ArgumentList.Add(new DirectoryInfo(AppContext.BaseDirectory).Name);
                using var client=Process.Start(host)!;
                var result=await client.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));
                Check(result.Contains("\"ok\":true")&&vm.Message=="연속 화면 확인 완료","OpenClaw node bridge -> follow + say");
            }
            var first=await Call(new{op="watch",after=0});
            var words=string.Concat(first.GetProperty("lines").EnumerateArray().Select(l=>l.GetProperty("text").GetString()));
            Check(words.Contains("4070")&&words.Replace(" ","").Contains("확인"),"WinAPI -> OCR: "+words);
            long seq=first.GetProperty("seq").GetInt64();
            Check((await Call(new{op="watch",after=seq})).GetProperty("seq").GetInt64()>seq,"continuous capture");
            var small=await Call(new{op="preview"});
            Check(small.GetProperty("base64").GetString()?.Length is >100 and <=12500,"bounded OpenClaw thumbnail");
            var img=await Call(new{op="snapshot"});
            Check(Convert.FromBase64String(img.GetProperty("base64").GetString()!)[0]==255,"JPEG snapshot");
            await Call(new{op="click",name="검증"},false);Check(Native.Inspect(hwnd,out _)==src,"unbound pipe command rejected");
            await Call(new{op="say",text="시험 문구"});Check(vm.Message=="시험 문구","message");
            await Call(new{op="draw",overlay=true,shapes=new[]{new{kind="arrow",x1=.2,y1=.7,x2=.7,y2=.4,stroke=6,color="#69FFE3"}}});
            Check(vm.Diagram!=null&&Application.Current.Windows.Count==2,"overlay and graphic card");
            await Call(new{op="clear"});Check(vm.Diagram==null,"clear graphics");
            Check(vm.Route==2,"selected relay mode retained while active");
            if(Environment.GetCommandLineArgs().Contains("--qwen-interrupt")){
                Check(!vm.ReadAloud,"TTS off by default");
                vm.ReadAloud=true;
                vm.Typed="시험 지시";vm.AskCommand.Execute(null);
                var current=await Call(new{op="turn"});
                await Call(new{op="reply",name=current.GetProperty("id").GetString(),text="첫 번째 시험 답변입니다."});
                for(int i=0;i<50&&vm.VoiceLabel!="음성 답변 중…";i++)await Task.Delay(20);
                Check(vm.Busy&&vm.VoiceLabel=="음성 답변 중…"&&vm.Message=="첫 번째 시험 답변입니다.","reply visible during Qwen preparation");
                var watch=Stopwatch.StartNew();
                vm.Typed="후속 시험";vm.AskCommand.Execute(null);
                var next=await Call(new{op="turn"});
                Check(next.GetProperty("message").GetString()=="후속 시험"&&watch.ElapsedMilliseconds<4000,
                    $"barge-in before playback {watch.ElapsedMilliseconds}ms");
                vm.ReadAloud=false;
                await Call(new{op="reply",name=next.GetProperty("id").GetString(),text="두 번째 텍스트 답변"});
                for(int i=0;i<60&&vm.Busy;i++)await Task.Delay(30);
                Check(!vm.Busy&&vm.Active&&vm.Message=="두 번째 텍스트 답변","no stale reply when TTS disabled");
                vm.ReadAloud=true;vm.StopCommand.Execute(null);
                Check(vm.Idle&&!vm.Busy,"share stop while warming");
                return;
            }
            if(Environment.GetCommandLineArgs().Contains("--compact-panel")){
                Check(panel.FindName("TimingPanel")==null,"no timing UI during share");
                await Task.Delay(140);
                double full=panel.ActualHeight;
                async Task Invoke(Button button){
                    Check(button.IsVisible&&button.IsEnabled,"enabled: "+button.Name);
                    var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                    ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
                    await Task.Delay(180);
                    panel.UpdateLayout();
                }
                panel.Draft.SetCurrentValue(TextBox.TextProperty,"작은 창 시험");
                await Invoke(panel.ModeButton);
                Check(vm.Active&&vm.IsCompact&&panel.Draft.IsVisible&&panel.Draft.Text==vm.Typed&&vm.Typed=="작은 창 시험"&&
                    !panel.ShareSettings.IsVisible&&!panel.PanelDetails.IsVisible&&panel.CompactStop.IsVisible&&panel.Answer.IsVisible,
                    "live compact mode preserves draft and hides controls");
                Check(panel.ActualWidth<=320&&panel.ActualHeight<full&&panel.ActualHeight<=210&&
                    Math.Abs(panel.Top+panel.ActualHeight-SystemParameters.WorkArea.Bottom)<26,
                    $"compact size {panel.ActualWidth}x{panel.ActualHeight}, anchored bottom right");
                await Invoke(panel.Composer.Children.OfType<Button>().Single());
                var pending=await Call(new{op="turn"});
                Check(pending.GetProperty("message").GetString()=="작은 창 시험"&&vm.Typed=="","compact send");
                var answer=string.Concat(Enumerable.Repeat("긴 답변 시험입니다. ",28)).TrimEnd();
                await Call(new{op="reply",name=pending.GetProperty("id").GetString(),text=answer});
                await Task.Delay(250);
                Check(vm.Message==answer&&panel.Answer.ScrollableHeight>0&&panel.ActualHeight<=210,
                    $"long reply scrolls within {panel.ActualWidth}x{panel.ActualHeight}");
                panel.Draft.SetCurrentValue(TextBox.TextProperty,"다음 초안");
                await Invoke(panel.ModeButton);
                Check(vm.Active&&!vm.IsCompact&&panel.ShareSettings.IsVisible&&panel.PanelDetails.IsVisible&&
                    vm.Message==answer&&vm.Typed=="다음 초안"&&panel.ActualWidth==396,"restore keeps share, draft and answer");
                await Invoke(panel.ModeButton);
                await Invoke(panel.CompactStop);
                Check(!vm.Active&&vm.Idle&&!panel.CompactStop.IsVisible,"stop from compact");
                return;
            }
            if(Environment.GetCommandLineArgs().Contains("--voice-stream-check")){
                await TraceExercise();
                Check(panel.FindName("TimingPanel")==null,"no timing UI during share");
                await Task.Delay(120);
                Check(panel.MicCheck.IsVisible,"mic controls remain available");
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(50));
                void ToggleMic(bool on)=>panel.MicCheck.SetCurrentValue(CheckBox.IsCheckedProperty,on);
                Check(panel.MicCheck.IsEnabled&&panel.MicCheck.IsChecked==false,"live mic checkbox, initially off");
                ToggleMic(true); // No fixture audio yet: must not fall back to real hardware.
                for(int i=0;i<40&&vm.WithMic;i++)await Task.Delay(50,stop.Token);
                Check(!vm.WithMic&&panel.MicCheck.IsChecked==false&&vm.Active&&vm.MicStatus.Contains("시험용"),
                    "failed mic open unchecks without ending share");
                ToggleMic(true);ToggleMic(false);await Task.Delay(100,stop.Token);
                Check(!vm.WithMic&&vm.Active&&vm.MicStatus.Contains("꺼짐"),"cancel during microphone startup");
                vm.Typed="키보드로 첫 번째 지시";vm.AskCommand.Execute(null);
                var typedTurn=await Call(new{op="turn"});
                Check(vm.Busy&&typedTurn.GetProperty("message").GetString()=="키보드로 첫 번째 지시","text while mic off");
                await vm.PrimeFixtureAudio(stop.Token);
                ToggleMic(true);
                for(int i=0;i<300&&!vm.MicStatus.Contains("2건 대기");i++)await Task.Delay(100,stop.Token);
                Check(vm.WithMic&&vm.MicStatus.Contains("2건 대기")&&vm.Busy,"mic on during text turn; both phrases queued");
                await Call(new{op="reply",name=typedTurn.GetProperty("id").GetString(),text="키보드 응답"});
                await Task.Delay(150,stop.Token);
                for(int i=0;i<300&&!vm.MicStatus.Contains("대기");i++)await Task.Delay(100,stop.Token);
                Check(vm.MicStatus.Contains("1건 대기")&&vm.MicStatus.Contains("화면")&&vm.Busy,
                    "live C# streaming + Whisper: 2nd utterance queued while the first reply is withheld ("+vm.MicStatus+")");
                var one=await Call(new{op="turn"});
                Check(one.GetProperty("message").GetString()!.Contains("계산기"),"recognized first command");
                await Call(new{op="reply",name=one.GetProperty("id").GetString(),text="첫 번째 응답"});
                await Task.Delay(150);
                var two=await Call(new{op="turn"});
                Check(one.GetProperty("id").GetString()!=two.GetProperty("id").GetString()&&two.GetProperty("message").GetString()!.Contains("화면"),
                    "second command delivered once after first reply");
                await Call(new{op="reply",name=two.GetProperty("id").GetString(),text="두 번째 응답"});
                for(int i=0;i<50&&vm.Busy;i++)await Task.Delay(50);
                Check(vm.LastTiming?.Json().Contains("sttMs")==true&&vm.LastTiming.TotalMs>0,"speech timing in JSON");
                Check(!vm.Busy&&vm.Message=="두 번째 응답"&&vm.MicStatus.Contains("듣는 중"),"continuous listening after both turns");
                vm.Typed="진행 중인 지시";vm.AskCommand.Execute(null);
                var pending=await Call(new{op="turn"});
                vm.Typed="다음 지시";vm.AskCommand.Execute(null);
                ToggleMic(false);await Task.Delay(250,stop.Token);
                Check(vm.Active&&vm.Busy&&!vm.WithMic&&vm.MicStatus.Contains("꺼짐")&&vm.MicStatus.Contains("1건 대기"),
                    "mic off preserves active turn and queued text");
                await Call(new{op="reply",name=pending.GetProperty("id").GetString(),text="첫 응답 유지"});
                await Task.Delay(150,stop.Token);
                var next=await Call(new{op="turn"});
                Check(next.GetProperty("message").GetString()=="다음 지시","queued text delivered after mic off");
                await Call(new{op="reply",name=next.GetProperty("id").GetString(),text="텍스트 계속"});
                for(int i=0;i<50&&vm.Busy;i++)await Task.Delay(50,stop.Token);
                Check(!vm.Busy&&vm.Active&&vm.Message=="텍스트 계속","text reply complete, share remains active");
                vm.StopCommand.Execute(null);
                Check(!vm.Active&&!vm.Busy&&vm.MicStatus=="","stop sharing clears mic and queue");
                return;
            }
            string shown=vm.Message;
            Check(!vm.ReadAloud&&vm.ReadingCommand("글자가 작아")&&vm.AnswerSize==24&&vm.Message==shown,"text-only default; magnify previous answer");
            Check(vm.ReadingCommand("더 크게 보여줘")&&vm.AnswerSize==28&&vm.ReadingCommand("글자 크기 초기화")&&vm.AnswerSize==20,"resize again and reset");
            vm.Typed="화면에 무엇이 있나요?";vm.AskCommand.Execute(null);
            var turn=await Call(new{op="turn"});
            Check(turn.GetProperty("pending").GetBoolean()&&turn.GetProperty("jpeg").GetString()!.StartsWith("/9j/"),"VLM message and frame");
            var tag=turn.GetProperty("id").GetString();
            await Call(new{op="reply",name=tag,text="시험용 응답"});
            for(int i=0;i<15&&vm.Message!="시험용 응답";i++)await Task.Delay(60);
            Check(vm.Message=="시험용 응답","relay response shown");
            await Call(new{op="reply",name=tag,text="재사용"},false);
            async Task Direct(string text,object plan){
                var lease=InputFence.Take();await lease.RequireQuiet(CancellationToken.None);
                vm.Typed=text;vm.AskCommand.Execute(null);
                var input=await Call(new{op="turn"});
                var requestId=input.GetProperty("id").GetString();
                await Call(new{op="reply",name=requestId,text=JsonSerializer.Serialize(plan)});
                for(int i=0;i<80;i++){
                    if(!vm.Busy)return;
                    await Task.Delay(60);
                }
                throw new Exception("turn did not end");
            }
            await Direct("시험입력에 안녕하세요 입력해줘",new{text="입력",action="type",name="시험입력",value="안녕하세요"});
            Check(vm.Message.Contains("입력했습니다"),"type in one turn without confirmation: "+vm.Message);
            var entered=await Task.Run(()=>{
                var el=System.Windows.Automation.AutomationElement.FromHandle(hwnd).FindFirst(System.Windows.Automation.TreeScope.Descendants,
                    new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty,"시험입력"));
                if(el==null)return false;
                var vp=(System.Windows.Automation.ValuePattern)el.GetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern);
                for(int k=0;k<20;k++){if(vp.Current.Value=="안녕하세요")return true;Thread.Sleep(60);}
                return false;
            });
            Check(entered,"verified Korean text entry");
            await Call(new{op="shell"},false);await Call(new{op="click",name="삭제"},false);
            var buttons=await Call(new{op="buttons"});
            Check(buttons.GetProperty("buttons").EnumerateArray().Any(b=>b.GetString()=="검증"),"UIA button discovery");
            await Call(new{op="click",name="검증"},false);
            Check(Native.Inspect(hwnd,out _)==src,"unsolicited action not executed");
            await Direct("검증 눌러줘",new{text="버튼",action="click",name="검증"});
            for(int i=0;i<24&&Native.Inspect(hwnd,out _)?.Title!="WinWPF clicked 4070";i++)await Task.Delay(100);
            Check(Native.Inspect(hwnd,out _)?.Title=="WinWPF clicked 4070","fixture InvokePattern -> title changed");
            for(int i=0;i<25&&vm.Active;i++)await Task.Delay(100);
            Check(!vm.Active&&vm.Preview==null,"auto-stop on target change");
            if(Environment.GetCommandLineArgs().Contains("--with-vlm")){
                using var timeout=new CancellationTokenSource(95000);
                var sample=new CaptureService();
                var target=Native.Inspect(hwnd,out _)??throw new Exception("fixture closed");
                if(target.Pid!=child.Id||target.Title!="WinWPF clicked 4070")throw new Exception("fixture mismatch");
                var picture=await Task.Run(()=>sample.Capture(target,timeout.Token));
                if(picture.Lines.Length!=0)throw new Exception("unexpected OCR");
                picture=picture with {Source=target with {Title="Synthetic fixture"}};
                var plan=await DesktopAgent.Infer("이미지 본문에 보이는 네 자리 숫자만 text에 적고 action은 none으로 해 주세요.",picture,"",null,timeout.Token);
                Check(plan.Text.Contains("4070")&&plan.Action is null or "none","gpt-6.3-astra medium Fast requested image-only numeric recognition");
            }
        }finally{
            panel.Close();
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(600))child.Kill();}
        }
    }
}
