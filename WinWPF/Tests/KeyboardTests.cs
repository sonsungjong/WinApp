using System.Windows.Automation;
namespace WinWPF.Tests;

internal static partial class Integration
{
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    static async Task KeyboardExercise(){
        bool blocked=false;
        try{Keyboard.KeyCode("Alt+F4");}catch(UserNotice){blocked=true;}
        Check(blocked,"unlisted key rejected");
        blocked=false;
        try{Keyboard.ValidateText("x\r\n");}catch(UserNotice){blocked=true;}
        Check(blocked,"no implicit submission");
        var initial=InputFence.Take();await initial.RequireQuiet(CancellationToken.None);
        using var child=Launch("--fixture","--keyboard");
        try{
            var line=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if(!long.TryParse(line,out var h)||h==0)throw new Exception("no fixture HWND");
            nint hwnd=(nint)h;
            await Task.Delay(450);
            var source=Native.Inspect(hwnd,out _);
            if(source==null||source.Title!=Title||source.Pid!=child.Id||Native.GetForegroundWindow()!=hwnd)
                throw new Exception("fixture not in foreground; no input");
            var plan=await Task.Run(()=>Keyboard.Prepare(source,0,"한글 Abc 4070"));
            var before=InputFence.Take();
            await before.RequireQuiet(CancellationToken.None);
            bool Permitted()=>!child.HasExited&&Native.GetForegroundWindow()==hwnd&&before.Ready;
            blocked=false;
            try{plan.Send(()=>false);}catch(UserNotice){blocked=true;}
            Check(blocked,"revoked turn sends no keys");
            var previous=InputFence.WD_LastBatch();
            await Task.Run(()=>plan.Send(Permitted));
            await Task.Delay(250);
            async Task<string> Read(){
                return await Task.Run(()=>{
                    var field=AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.NameProperty,"시험입력"));
                    return ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
                });
            }
            Check(await Read()=="한글 Abc 4070","real WinAPI Unicode to fixture only");
            Check(!before.Unchanged,"new input invalidates old intent");
            Check(before.After(previous).Unchanged,"own keyboard batch can continue");
            var lease=InputFence.Take();await lease.RequireQuiet(CancellationToken.None);
            var key=await Task.Run(()=>Keyboard.Prepare(source,Keyboard.KeyCode("Home"),null));
            await Task.Run(()=>key.Send(()=>!child.HasExited&&lease.Ready));
            await Task.Delay(180);
            blocked=false;
            try{await lease.RequireQuiet(CancellationToken.None);}catch(UserNotice){blocked=true;}
            Check(blocked,"intervening key cancels old command");
            var now=InputFence.Take();await now.RequireQuiet(CancellationToken.None);
            var add=await Task.Run(()=>Keyboard.Prepare(source,0,"첫"));
            await Task.Run(()=>add.Send(()=>!child.HasExited&&now.Ready));
            await Task.Delay(180);
            Check(await Read()=="첫한글 Abc 4070","Home moved caret; text inserted");
            var next=InputFence.Take();await next.RequireQuiet(CancellationToken.None);
            await Task.Run(()=>ControlService.Execute(source,"minimize",()=>next.Ready&&!child.HasExited));
            await Task.Delay(450);
            Check(IsIconic(hwnd),"native minimize without confirmation");
            blocked=false;
            try{await Task.Run(()=>plan.Send(()=>true));}catch(UserNotice){blocked=true;}
            Check(blocked,"stale target cannot receive text");
        }finally{
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(600))child.Kill();}
        }
    }
}
