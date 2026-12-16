using Frame=WinWPF.Models.Frame;
using System.Windows.Controls;
using WinWPF.Services.Voice;
namespace WinWPF.Tests;

internal static partial class Integration
{
    // No network or external target: update the local window title on activation.
    static void MockChat(Window win){
        win.Topmost=win.ShowActivated=!Environment.GetCommandLineArgs().Contains("--uia-only");
        win.Width=570;win.Height=300;
        var pane=new StackPanel{Margin=new Thickness(20)};
        pane.Children.Add(new TextBlock{Text="메시지",FontSize=26,Margin=new Thickness(0,5,0,60)});
        var row=new DockPanel();
        var edit=new TextBox{FontSize=22,Height=56,VerticalContentAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(edit,"전송할 내용");
        var send=new Button{Content="전송",Width=96,Height=56,FontSize=20};
        var arrow=new Border{Width=64,Height=64,CornerRadius=new CornerRadius(32),Background=Brushes.DodgerBlue,
            Child=new TextBlock{Text="↑",FontSize=40,Foreground=Brushes.White,FontWeight=FontWeights.Bold,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center},
            Visibility=Visibility.Collapsed};
        int count=0;
        void Received(string kind){
            win.Title=$"Fixture: {kind} {++count} {edit.Text}";
            edit.Clear();send.Visibility=Visibility.Collapsed;arrow.Visibility=Visibility.Visible;
        }
        send.Click+=(_,_)=>Received("button");
        arrow.MouseLeftButtonUp+=(_,_)=>Received("arrow");
        foreach(FrameworkElement b in new FrameworkElement[]{send,arrow}){
            DockPanel.SetDock(b,Dock.Right);b.Margin=new Thickness(10,0,0,0);row.Children.Add(b);
        }
        row.Children.Add(edit);pane.Children.Add(row);win.Content=pane;
        if(win.ShowActivated)win.Loaded+=(_,_)=>win.Activate();
    }

    // Run the actual planner without capturing the desktop, opening a window, or injecting input.
    static async Task SendPlanning(){
        using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        for(int i=0;i<2;i++){
            string draft="초안 "+Random.Shared.Next(1000,9999);
            var surface=new DrawingVisual();
            using(var g=surface.RenderOpen()){
                void Draw(string text,int x,int y,int size,Brush color)=>g.DrawText(new FormattedText(text,
                    System.Globalization.CultureInfo.GetCultureInfo("ko-KR"),FlowDirection.LeftToRight,
                    new Typeface("Malgun Gothic"),size,color,1),new Point(x,y));
                g.DrawRectangle(Brushes.White,null,new Rect(0,0,640,360));
                Draw("메시지",25,18,24,Brushes.Black);
                g.DrawRoundedRectangle(Brushes.WhiteSmoke,new Pen(Brushes.Gray,1),new Rect(24,242,474,90),20,20);
                Draw(draft,45,272,22,Brushes.Black);
                g.DrawEllipse(Brushes.DodgerBlue,null,new Point(561,287),41,41);
                if(i==0)Draw("전송",539,270,22,Brushes.White);
                else Draw("↑",540,256,40,Brushes.White);
            }
            var image=new RenderTargetBitmap(640,360,96,96,PixelFormats.Pbgra32);image.Render(surface);image.Freeze();
            var frame=new Frame(1,DateTimeOffset.UtcNow,new Source(-1,0,"Synthetic blank fixture"),image,[]);
            string prior=i==0?"입력해 두었습니다.":"파란색 화살표가 전송 버튼입니다. 현재 전송 동작이 제한되어 입력된 상태로 남아 있습니다.";
            var history=JsonSerializer.Serialize(new{desktop=new{windows=new[]{new{id="win7",title="메시지",foreground=false}}},
                recent=new object[]{new{user=draft+" 입력해줘"},new{action="type",target="win7",value=draft,result="입력했습니다."},new{answer=prior}}});
            if(i==0){
                var stop=await DesktopAgent.Infer("입력만 해 둬. 보내지는 마.",frame,history,prior,timer.Token);
                Check(stop.Action=="none","draft only: no action");
            }
            var p=await DesktopAgent.Infer(i==0?"전송 버튼을 누르면 될거아니야":"그냥 그 구간을 클릭하면 되잖아",
                frame,history,prior,timer.Token);
            Console.WriteLine($"plan: {p.Action} {p.Name} {p.Target} final={p.FinalClick} {p.X},{p.Y}");
            bool onTarget=p.Action=="clickPoint"&&p.X is double x&&p.Y is double y&&Math.Pow(x*639-561,2)+Math.Pow(y*359-287,2)<41*41;
            Check(p.Target=="win7"&&p.FinalClick&&(onTarget||i==0&&p.Action=="click"&&p.Name=="전송"),"planner selected exact send control "+i);
        }
    }

    static async Task SendUia(){
        using var child=Launch("--fixture","--chat","--uia-only");
        try{
            if(!long.TryParse(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(7)),out long h)||h==0)
                throw new Exception("fixture missing");
            await Task.Delay(350);
            var src=Native.Inspect((nint)h,out _);
            if(src==null||src.Title!=Title||src.Pid!=child.Id)throw new Exception("fixture identity");
            bool Same()=>!child.HasExited&&Native.Inspect(src.Handle,out _)==src;
            var draft="샘플 "+Random.Shared.Next(10000,99999);
            await Task.Run(()=>{
                var edit=ControlService.Prepare(src,"전송할 내용",draft);
                ControlService.Invoke(edit,Same);
                var btn=ControlService.Prepare(src,"전송");
                ControlService.Invoke(btn,Same);
            });
            await Task.Delay(400);
            var result=Native.Inspect(src.Handle,out _);
            Check(result?.Pid==child.Id&&result.Title=="Fixture: button 1 "+draft,"UIA SetValue + Invoke: exact draft, one send event");
        }finally{
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(1200))child.Kill();}
        }
    }

    static async Task SendExercise(){
        using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(95));
        var ct=timer.Token;
        var fence=InputFence.Take();
        for(int n=0;n<40&&(!fence.Ready||fence.Age<3000);n++){
            await Task.Delay(250,ct);fence=InputFence.Take();
        }
        if(fence.Age<3000)throw new Exception("desktop in use");
        await fence.RequireQuiet(ct);
        using var child=Launch("--fixture","--chat");
        try{
            if(!long.TryParse(await child.StandardOutput.ReadLineAsync(ct),out long h)||h==0)
                throw new Exception("missing HWND");
            await Task.Delay(400,ct);
            var cap=new CaptureService();
            string title=Title;
            for(int i=1;i<=2;i++){
                var src=Native.Inspect((nint)h,out var b);
                if(src==null||src.Pid!=child.Id||src.Title!=title)throw new Exception("unexpected fixture");
                bool Valid()=>!child.HasExited&&Native.GetForegroundWindow()==src.Handle&&fence.Ready&&!ct.IsCancellationRequested;
                await fence.RequireQuiet(ct);
                Check(Valid(),"fixture ownership and focus");
                string draft="테스트 "+Random.Shared.Next(10000,99999);
                var entry=await Task.Run(()=>ControlService.Prepare(src,"전송할 내용",draft),ct);
                await Task.Run(()=>ControlService.Invoke(entry,Valid),ct);
                await Task.Delay(180,ct);
                var screen=Native.VirtualScreen();
                Frame Desktop(Frame shot){
                    // Only the fixture is painted. The rest of the desktop is synthetic.
                    int w=screen.Right-screen.Left,ht=screen.Bottom-screen.Top;
                    var visual=new DrawingVisual();
                    using(var g=visual.RenderOpen()){
                        g.DrawRectangle(Brushes.WhiteSmoke,null,new Rect(0,0,w,ht));
                        g.DrawImage(shot.Image,new Rect(b.Left-screen.Left,b.Top-screen.Top,b.Right-b.Left,b.Bottom-b.Top));
                    }
                    var image=new RenderTargetBitmap(w,ht,96,96,PixelFormats.Pbgra32);image.Render(visual);image.Freeze();
                    return new Frame(1,DateTimeOffset.UtcNow,new Source(0,0,"fixture only"),image,[],screen);
                }
                var frame=Desktop(await cap.Capture(src,ct));
                // Non-monitor source avoids enumerating any unrelated window titles.
                var modelView=frame with{Source=new Source(-1,0,"Synthetic blank fixture")};
                string prior=i==1?"입력해 두었습니다.":"파란색 화살표가 전송 버튼입니다. 현재 전송 동작이 제한되어 입력된 상태로 남아 있습니다.";
                var history=JsonSerializer.Serialize(new{desktop=new{windows=new[]{new{id="win7",title="메시지",foreground=true}}},
                    recent=new object[]{new{user=draft+" 입력해줘"},new{action="type",target="win7",value=draft,result="입력했습니다."},new{answer=prior}}});
                if(i==1){
                    var stop=await DesktopAgent.Infer("지금은 입력만 해 둬. 보내지는 마.",modelView,history,prior,ct);
                    Check(stop.Action=="none"&&Native.Inspect(src.Handle,out _)==src,"draft only: no activation");
                }
                var plan=await DesktopAgent.Infer(i==1?"전송 버튼을 누르면 될거아니야":"그냥 그 구간을 클릭하면 되잖아",
                    modelView,history,prior,ct);
                Console.WriteLine($"plan: {plan.Action} {plan.Name} target={plan.Target} final={plan.FinalClick}");
                Check(plan.Action is "click" or "clickPoint"&&plan.Target=="win7"&&plan.FinalClick,"follow-up: single terminal activation");
                Check(Valid()&&Native.Inspect(src.Handle,out var now)==src&&now.Equals(b),"no interference");
                uint batch=InputFence.WD_LastBatch();
                if(plan.Action=="click"){
                    await VisualButton.Click(src,plan.Name!,cap,Valid,ModelChoice.Default,false,"",ct);
                }else{
                    ControlService.ValidateLabel(plan.Name!);
                    var point=PointerPlan.Prepare(frame,src,plan.X!.Value,plan.Y!.Value,1);
                    var latest=Desktop(await cap.Capture(src,ct));
                    point.Click(src,latest,Valid);
                }
                await Task.Delay(740,ct);
                fence=fence.After(batch);
                title=$"Fixture: {(i==1?"button":"arrow")} {i} {draft}";
                var actual=Native.Inspect(src.Handle,out _);
                Check(actual?.Pid==child.Id&&actual.Title==title,"one activation and original draft: "+(i==1?"named button":"unlabeled arrow"));
            }
        }finally{
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(1200))child.Kill();}
        }
    }
}
