using System.Windows.Controls;
using WinWPF.Services.Voice;
namespace WinWPF.Tests;
internal static partial class Integration
{
    static void MockDialog(Window win){
        win.Topmost=win.ShowActivated=true;
        var pane=new StackPanel{Margin=new Thickness(15)};
        pane.Children.Add(new TextBlock{Text="시험 문서 변경 내용을 저장하시겠습니까?",FontSize=20,Margin=new Thickness(4,18,4,25)});
        var buttons=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(string label in new[]{"저장(S)","저장 안 함(N)","취소"}){
            var button=new Button{Content=label,Margin=new Thickness(6),Width=130,Height=42,FontSize=18};
            button.Click+=(_,_)=>win.Title="Fixture: "+label;
            buttons.Children.Add(button);
        }
        pane.Children.Add(buttons);
        var surface=new Border{Background=Brushes.LightBlue,Padding=new Thickness(6),Width=220,Height=50,
            Margin=new Thickness(0,16,0,0),Child=new TextBlock{Text="검토로 돌아가기",FontSize=20,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
        surface.MouseLeftButtonUp+=(_,_)=>win.Title="Fixture: custom";
        pane.Children.Add(surface);
        win.Content=pane;
        win.Loaded+=(_,_)=>win.Activate();
    }
    static async Task DialogExercise(){
        using var timer=new CancellationTokenSource(100000);
        var ct=timer.Token;
        await InputFence.Take().RequireQuiet(ct);
        Check(ControlService.Label("저장안함")==ControlService.Label("저장 안 함(&N)")&&
            ControlService.Label("저장(S)")!=ControlService.Label("저장 안 함(N)"),"label normalization preserves negation");
        using var child=Launch("--fixture","--mockdialog");
        try{
            var line=await child.StandardOutput.ReadLineAsync(ct);
            if(!long.TryParse(line,out var h))throw new Exception("missing test window");
            await Task.Delay(500,ct);
            var src=Native.Inspect((nint)h,out _);
            if(src==null||src.Title!=Title||src.Pid!=child.Id)throw new Exception("wrong fixture");
            var capture=new CaptureService();
            bool Focused()=>Native.GetForegroundWindow()==src.Handle&&!child.HasExited;
            Check(Focused(),"test dialog foreground");
            var fence=InputFence.Take();await fence.RequireQuiet(ct);
            var image=await capture.Capture(src,ct);
            var state=new{desktop=new{windows=new[]{new{id="win44",title=src.Title,dialog=true,foreground=true}}},
                foregroundDialogButtons=ControlService.Names(src)};
            var p=await DesktopAgent.Infer("저장 안함 눌러",image,JsonSerializer.Serialize(state),null,ct);
            Check(p.Action=="click"&&ControlService.Label(p.Name??"")==ControlService.Label("저장안함"),"planner identifies negative button");
            await VisualButton.Click(src,"저장안함",capture,()=>Focused()&&fence.Ready,ModelChoice.Default,false,"",ct);
            var next=Native.Inspect((nint)h,out _);
            Check(next?.Pid==child.Id&&next.Title=="Fixture: 저장 안 함(N)","native click on intended button, not Save");
            await Task.Delay(600,ct);
            fence=InputFence.Take();await fence.RequireQuiet(ct);
            await VisualButton.Click(next!,"검토로 돌아가기",capture,()=>Focused()&&fence.Ready,ModelChoice.Default,false,"",ct);
            Check(Native.Inspect((nint)h,out _)?.Title=="Fixture: custom","GPT located owner-drawn target + WinAPI click");
        }finally{
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(2000))child.Kill();}
        }
    }
}
