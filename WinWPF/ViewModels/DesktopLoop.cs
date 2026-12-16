using WinWPF.Services.Voice;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    WorkTools? work;
    WindowMap windows=new();
    FilePick? offered;
    readonly Queue<string> memory=new();
    string lastResult="";
    void Remember(object item){
        var json=JsonSerializer.Serialize(item,LocalBridge.Json);
        memory.Enqueue(json);
        while(memory.Count>24||memory.Sum(s=>s.Length)>18000)memory.Dequeue();
    }

    async Task Act(string instruction,Frame view,long grant,InputFence fence,CancellationToken ct){
        Timing.Phase("작업 준비");
        var used=new HashSet<string>();
        var selection=choice;
        const int limit=12;
        string turnId=Guid.NewGuid().ToString("N")[..8];
        offered=null;
        if(view.Source.Monitor&&WorkTools.ExplicitRemoval(instruction))
            offered=await (work??=new WorkTools()).Selection(ct);
        if(!Granted(grant,ct))return;
        Remember(new {turnId,user=instruction});
        for(int step=1;step<=limit;step++){
            if(!Granted(grant,ct))return;
            if(step>1)fence.RequireUnchanged();
            VoiceLabel=$"{selection.Model} · {selection.Effort}"+(selection.Fast&&Route==0?" · Fast":"")+$" · {step}/{limit}";
            Timing.Phase("창·모니터 목록",step);
            var desktop=view.Source.Monitor?windows.Observe():null;
            Timing.Phase("팝업 버튼 탐색");
            var foregroundDialogButtons=desktop!=null?await WindowMap.PopupNames(ct):null;
            Timing.Phase("이력 직렬화");
            string history=JsonSerializer.Serialize(new{turnId,desktop,foregroundDialogButtons,recyclableSelection=offered?.Name,
                recent=memory.Select(item=>JsonSerializer.Deserialize<JsonElement>(item))});
            var plan=Route==0?await DesktopAgent.Infer(instruction,view,history,prior,ct,selection):
                Assistant.Parse(await Assistant.Ask(chatId,instruction,view,ct,selection,history));
            if(!Granted(grant,ct))return;
            Timing.Phase("계획 확인 · "+(plan.Action??"none"));
            if(plan.Action is null or "none"){
                await Handle(new(plan.Shapes is {Length:>0}?"draw":"say",plan.Text,Shapes:plan.Shapes,Overlay:plan.Overlay),ct);
                Remember(new{turnId,answer=plan.Text});prior=plan.Text;break;
            }
            if(testChannel!=null&&Route==0&&(step!=1||view.Source.Monitor||plan.Action!="click"||plan.Name!="검증"||Native.GetForegroundWindow()!=view.Source.Handle))
                throw new UserNotice("시험 창의 검증 버튼만 사용할 수 있습니다.");
            var signature=JsonSerializer.Serialize(new{plan.Action,plan.Target,plan.Name,plan.Value,plan.X,plan.Y});
            if(!used.Add(signature)&&plan.Action is not ("up" or "down" or "key")){
                Message="같은 동작을 반복하지 않고 멈췄습니다.";break;
            }
            fence.RequireUnchanged();
            await Handle(new("say",plan.Text),ct);
            uint batch=InputFence.WD_LastBatch();
            lastResult="";
            try{
                await ApplyReply(plan,view,grant,fence,ct);
                if(!Granted(grant,ct))return;
                Remember(new{turnId,step,plan.Action,plan.Name,plan.Target,plan.Value,result=lastResult});
            }catch(UserNotice e){
                if(Granted(grant,ct))Remember(new{turnId,step,plan.Action,stopped=e.Message});
                throw;
            }
            if(plan.Action is "recycleSelected" or "visualEdit" ||
               (plan.FinalClick && plan.Action is ("click" or "clickPoint"))){
                prior=Message;break;
            }
            if(step==limit){Message+="\n안전을 위해 연속 제어를 멈췄습니다.";break;}
            Timing.Phase("다음 단계 대기 650ms");
            await Task.Delay(650,ct);
            Timing.Phase("사용자 개입 재검사");
            fence=fence.After(batch);
            Timing.Phase("결과 화면 재캡처");
            view=await Task.Run(()=>capture.Capture(view.Source,ct),ct).WaitAsync(TimeSpan.FromSeconds(7),ct);
        }
        await FinishResponse(grant,ct);
    }
}
