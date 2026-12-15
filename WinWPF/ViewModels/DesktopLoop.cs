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
            if(step>1&&!fence.Unchanged)throw new UserNotice(InputFence.Interrupted);
            VoiceLabel=$"{selection.Model} · {selection.Effort}"+(selection.Fast&&Route==0?" · Fast":"")+$" · {step}/{limit}";
            var desktop=view.Source.Monitor?windows.Observe():null;
            var foregroundDialogButtons=desktop!=null?await WindowMap.PopupNames(ct):null;
            string history=JsonSerializer.Serialize(new{turnId,desktop,foregroundDialogButtons,recyclableSelection=offered?.Name,
                recent=memory.Select(item=>JsonSerializer.Deserialize<JsonElement>(item))});
            var plan=Route==0?await DesktopAgent.Infer(instruction,view,history,prior,ct,selection):
                Assistant.Parse(await Assistant.Ask(chatId,instruction,view,ct,selection,history));
            if(!Granted(grant,ct))return;
            if(plan.Action is null or "none"){
                await Handle(new(plan.Shapes is {Length:>0}?"draw":"say",plan.Text,Shapes:plan.Shapes,Overlay:plan.Overlay),ct);
                Remember(new{turnId,answer=plan.Text});prior=plan.Text;break;
            }
            var signature=JsonSerializer.Serialize(new{plan.Action,plan.Target,plan.Name,plan.Value,plan.X,plan.Y});
            if(!used.Add(signature)&&plan.Action is not ("up" or "down" or "key")){
                Message="같은 동작을 반복하지 않고 멈췄습니다.";break;
            }
            if(!fence.Unchanged)throw new UserNotice(InputFence.Interrupted);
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
            if(plan.Action is "recycleSelected" or "visualEdit"){prior=Message;break;}
            if(step==limit){Message+="\n안전을 위해 연속 제어를 멈췄습니다.";break;}
            await Task.Delay(650,ct);
            fence=fence.After(batch);
            view=await Task.Run(()=>capture.Capture(view.Source,ct),ct).WaitAsync(TimeSpan.FromSeconds(7),ct);
        }
        if(ReadAloud&&Granted(grant,ct)){VoiceLabel="음성 답변 중…";await SpeakResponse(Message,ct);}
        VoiceLabel="응답 완료";
    }
}
