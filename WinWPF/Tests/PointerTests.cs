using WinWPF.Services.Voice;
namespace WinWPF.Tests;

internal static partial class Integration
{
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point pt);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);

    static async Task MouseExercise(){
        Check(Assistant.Parse("""{"text":"test","action":"launchApp","name":"Sample"}""").Action=="launchApp","generic action schema");
        bool denied=false;
        try{Assistant.Parse("""{"text":"확인","action":"clickPoint","name":"검증","target":"test","x":1.1,"y":0.5}""");}
        catch(UserNotice){denied=true;}
        Check(denied,"invalid coordinates denied");
        var virtualRect=new Bounds{Left=-1920,Top=-900,Right=3840,Bottom=1080};
        Check(PointerPlan.Physical(virtualRect,0,0)==(-1920,-900)&&PointerPlan.Physical(virtualRect,1,1)==(3839,1079),"physical virtual bounds");
        if(Environment.GetCommandLineArgs().Contains("--check-link")){
            var name=Environment.GetCommandLineArgs().Last();
            var link=DesktopShortcut.Resolve(name);
            Check(link==DesktopShortcut.Resolve(name),"desktop link resolved twice; no execution");
            Check(link.FindWindow().Window!=0,"existing instance found by executable path");
        }
        using var child=Launch("--fixture","--pointer");
        var saved=GetCursorPos(out var old);
        MouseTarget point=default;
        try{
            var text=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if(!long.TryParse(text,out var h)||h==0)throw new Exception("missing fixture HWND");
            nint hwnd=(nint)h;
            await Task.Delay(350);
            var window=Native.Inspect(hwnd,out var b);
            if(window==null||window.Pid!=child.Id||window.Title!=Title)throw new Exception("fixture ownership");
            int x=(b.Left+b.Right)/2,y=b.Top+(b.Bottom-b.Top)/4;
            Check(Native.WD_Point(hwnd,window.Pid,x,y,out point)!=0&&point.Window==hwnd,"exact hit in owned fixture");
            Check(Native.WD_Point(hwnd,window.Pid+1,x,y,out _)==0,"wrong PID rejected");
            Check(Native.WD_Click(point,2,null,()=>0)==0&&Native.Inspect(hwnd,out _)==window,"revoked consent");
            var stale=point;stale.Bounds.Left++;
            Check(Native.WD_Click(stale,1,null,()=>1)==0,"changed bounds rejected");
            // Provide synthetic pixels only; do not capture the user's desktop.
            var screen=Native.VirtualScreen();
            var desktop=new Source(0,0,"synthetic");
            var pixels=new byte[80*40*4];
            BitmapSource Image(){
                var source=BitmapSource.Create(80,40,96,96,PixelFormats.Bgra32,null,pixels,80*4);source.Freeze();return source;
            }
            var frame=new Frame(1,DateTimeOffset.UtcNow,desktop,Image(),[],screen);
            var plan=PointerPlan.Prepare(frame,window,(x-screen.Left)/(double)(screen.Right-screen.Left-1),
                (y-screen.Top)/(double)(screen.Bottom-screen.Top-1),1);
            Array.Fill(pixels,(byte)255);
            bool changed=false;
            try{plan.Click(window,frame with{Image=Image()},()=>true);}catch(UserNotice){changed=true;}
            Check(changed&&Native.Inspect(hwnd,out _)==window,"changed pixels cancel click");
            Check(Native.WD_Click(point,3,null,()=>1)==0,"no triple click");
            async Task Expect(string title){
                for(int i=0;i<24;i++){
                    var current=Native.Inspect(hwnd,out _);
                    if(current?.Pid==child.Id && current.Title==title)return;
                    await Task.Delay(60);
                }
                throw new Exception("expected "+title+" in fixture");
            }
            plan.Click(window,frame,()=>!child.HasExited);
            await Expect("WinWPF mouse 1 count 1");
            Check(true,"SendInput primary single click");
            await Task.Delay(checked((int)GetDoubleClickTime())+150);
            var target=Native.Inspect(hwnd,out _);
            if(target?.Pid!=child.Id||target.Title!="WinWPF mouse 1 count 1"||Native.WD_Click(point,2,null,()=>!child.HasExited?1:0)==0)throw new Exception("double click blocked");
            await Expect("WinWPF mouse 3 count 2");
            Check(true,"SendInput primary double click");
        }finally{
            if(saved&&point.Window!=0&&GetCursorPos(out var now)&&now.X==point.X&&now.Y==point.Y)
                SetCursorPos(old.X,old.Y);
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(600))child.Kill();}
        }
    }
}
