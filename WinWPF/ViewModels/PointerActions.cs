using WinWPF.Services.Voice;
using System.Text.RegularExpressions;
namespace WinWPF.ViewModels;

internal sealed partial class MainViewModel
{
    bool Granted(long g,CancellationToken ct)=>!ct.IsCancellationRequested&&Interlocked.Read(ref generation)==g;
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);

    // Only called by a live local voice/text turn. All operations are serialized
    // by Converse(), with no pending action or second approval state.
    internal async Task ApplyReply(Reply reply,Frame view,long g,InputFence fence,CancellationToken ct){
        if(reply.Display!=null||reply.SiteId!=null||view.Pin!=null&&VisualTurn.Point(reply.Action))
            throw new UserNotice("새 모니터 관측이 필요합니다.");
        bool Valid()=>Granted(g,ct)&&fence.Ready;
        if(!Active||Current!=view.Source||!Granted(g,ct))throw new UserNotice("공유 중지됨");
        Timing.Phase("입력 안정 대기");
        await fence.RequireQuiet(ct);
        if(!Valid())throw new UserNotice(InputFence.Interrupted);
        string op=reply.Action??"none",name=reply.Name??"",result;
        Timing.Phase("실행 · "+op);
        if(view.Source.Monitor&&op is ("openFolder" or "openShortcut" or "doubleClickShortcut" or "launchApp")){
            var folder=await (work??=new WorkTools()).TryFolder(op,name,Valid,ct);
            if(folder!=null){
                if(Granted(g,ct)){lastResult=folder;Message=folder;}
                return;
            }
        }
        if(op=="visualEdit"){
            if(!view.Source.Monitor)throw new UserNotice("전체 화면 공유가 필요합니다.");
            var target=windows.Target(reply.Target);
            result=await VisualEdit.Run(target,name,reply.Value??"",work??=new WorkTools(),capture,fence,
                ()=>Granted(g,ct),choice,Route==1,chatId,s=>{if(Granted(g,ct))VoiceLabel=s;},ct);
        }else if(op is "moveWindow" or "openBrowser" or "createTextFile" or "recycleSelected"){
            if(!view.Source.Monitor)throw new UserNotice("전체 화면 공유가 필요합니다.");
            switch(op){
                case "moveWindow":{
                    var target=windows.Target(reply.Target);
                    result=await Task.Run(()=>WindowMap.Move(target,name,Valid),ct);
                    if(Granted(g,ct))result+=" · "+windows.Track(target);
                    break;
                }
                case "openBrowser":{
                    var browser=await Task.Run(()=>BrowserLauncher.Open(name,Valid,ct),ct);
                    if(!Granted(g,ct))return;
                    result="브라우저 창 확인 · "+windows.Track(browser);
                    break;
                }
                case "createTextFile":
                    result=await Task.Run(()=>WorkTools.NewText(reply.Target??"",name,reply.Value,Valid),ct);break;
                default:
                    var selected=offered??throw new UserNotice("앞쪽 탐색기 창에서 선택된 파일 한 개를 확인하지 못했습니다.");
                    offered=null;
                    result=await (work??=new WorkTools()).Recycle(selected,name,Valid,ct);break;
            }
        }else if(op is "launchApp" or "documentCreate" or "documentRead" or "documentWrite"){
            if(!view.Source.Monitor)throw new UserNotice("전체 화면 공유에서만 사용할 수 있습니다.");
            result=await (work??=new WorkTools()).Run(reply,Valid,ct);
        }else if(op is "openShortcut" or "doubleClickShortcut"){
            if(!view.Source.Monitor)throw new UserNotice("전체 화면 공유가 아닙니다.");
            var app=await Task.Run(()=>DesktopShortcut.Resolve(name),ct);
            result=await Task.Run(()=>app.Execute(op=="doubleClickShortcut",Valid,ct),ct);
        }else if(op is "calculator" or "notepad"){
            if(!view.Source.Monitor||!Valid())throw new UserNotice(InputFence.Interrupted);
            var exe=Path.Combine(Environment.SystemDirectory,op=="calculator"?"calc.exe":"notepad.exe");
            Process.Start(new ProcessStartInfo(exe){UseShellExecute=false});
            result=op=="calculator"?"계산기 실행을 요청했습니다.":"메모장 실행을 요청했습니다.";
        }else{
            if(view.Source.Monitor&&string.IsNullOrWhiteSpace(reply.Target))
                throw new UserNotice("대상 창이 불분명해 중단했습니다.");
            var src=view.Source.Monitor?windows.Target(reply.Target):view.Source;
            if(op=="click"){
                src=WindowMap.ButtonWindow(src);
                result=await VisualButton.Click(src,name,capture,Valid,choice,Route==1,chatId,ct);
            }else if(op is "clickPoint" or "doubleClickPoint"){
                ControlService.ValidateLabel(name);
                var plan=PointerPlan.Prepare(view,src,reply.X??-1,reply.Y??-1,op=="doubleClickPoint"?2:1);
                Timing.Phase("클릭 직전 재캡처");
                var latest=await Task.Run(()=>capture.Capture(view.Source,ct),ct);
                Timing.Phase("클릭 영역 대조");
                await Task.Run(()=>plan.Click(src,latest,Valid),ct);
                result=$"「{name}」 위치를 {(plan.Count==2?"더블클릭":"클릭")}했습니다.";
            }else if(op is "key" or "insertText"){
                var cmd=op=="key"?Keyboard.KeyCode(name):0;
                var key=await Task.Run(()=>Keyboard.Prepare(src,cmd,cmd==0?reply.Value:null),ct);
                Timing.Phase("키보드 검증·입력");
                await Task.Run(()=>key.Send(Valid),ct);
                result=cmd==0?"현재 입력란에 글자를 보냈습니다.":$"{name} 키를 보냈습니다.";
            }else if(op=="type"){
                Timing.Phase("UIA 대상 탐색");
                var target=await Task.Run(()=>ControlService.Prepare(src,name,reply.Value??""),ct);
                Timing.Phase("UIA 재검사");
                await Task.Run(()=>ControlService.Invoke(target,Valid),ct);
                result=$"「{name}」에 입력했습니다.";
            }else if(op is "up" or "down" or "focus" or "maximize" or "restore" or "minimize"){
                await Task.Run(()=>ControlService.Execute(src,op,Valid),ct);
                if(op=="minimize"){
                    for(int i=0;i<15&&!IsIconic(src.Handle);i++)await Task.Delay(80,ct);
                    var title=capture.Shield.Protects(src)?"브라우저":src.Title;
                    result=IsIconic(src.Handle)?$"「{title}」 창을 최소화했습니다.":"최소화 요청 후 창 상태를 확인하지 못했습니다.";
                }else result="창 조작을 요청했습니다.";
            }else throw new UserNotice("지원하지 않는 동작입니다.");
        }
        Timing.Phase("결과 표시");
        if(Granted(g,ct)){
            lastResult=result;
            Message=op switch{"documentWrite"=>"문서에 입력하고 내용을 확인했습니다.","documentRead"=>"문서 내용을 읽었습니다.",_=>result};
        }
    }
}
