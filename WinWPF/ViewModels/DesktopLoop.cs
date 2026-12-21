using WinWPF.Services.Voice;
namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    WorkTools? work;
    GoalSession goals=new();
    WindowMap windows=new();
    FilePick? offered;
    readonly Queue<string> memory=new();
    string lastResult="";
    void Remember(object item){
        var json=JsonSerializer.Serialize(item,LocalBridge.Json);
        memory.Enqueue(json);
        while(memory.Count>24||memory.Sum(s=>s.Length)>18000)memory.Dequeue();
    }

    internal static string PlanningHistory(string turnId,object? desktop,string[]? foregroundDialogButtons,
        string? recyclableSelection,IEnumerable<string> memory,string[] memoryReferences,object? visual=null,object? goal=null)=>
        JsonSerializer.Serialize(new{turnId,desktop,foregroundDialogButtons,recyclableSelection,memoryReferences,visual,goal,
            recent=memory.Select(item=>JsonSerializer.Deserialize<JsonElement>(item))});

    internal static object FormResult(string turnId,int step,Guid? reference)=>
        new{turnId,step,action="inputForm",result=reference.HasValue?"completed":"cancelled",reference};

    async Task Act(string instruction,Frame view,long grant,InputFence fence,CancellationToken ct){
        Timing.Phase("작업 준비");
        var session=goals;
        session.Begin();
        var rules=GoalRules.Load();
        var used=new HashSet<string>();
        var selection=choice;
        int limit=12;
        string turnId=Guid.NewGuid().ToString("N")[..8];
        offered=null;
        if(view.Source.Monitor&&WorkTools.ExplicitRemoval(instruction))
            offered=await (work??=new WorkTools()).Selection(ct);
        if(!Granted(grant,ct))return;
        var sites=view.Source.Monitor&&testChannel==null?Site.Read():[];
        var visual=new VisualTurn(instruction,sites);
        LoginInfo? login=null;
        var memoryReferences=await SparkMemory.Shared.Lookup(instruction,ct);
        if(!Granted(grant,ct))return;
        Remember(new {turnId,user=instruction});
        async Task ShowGoalAnswer(){
            // The host assembles report lines. Keep only a short receipt in history.
            var answer=session.Answer;
            var summary=answer.Split('\n',2)[0];
            await Handle(new("say",summary),ct);
            Message=answer;
            Remember(new{turnId,answer=summary});prior=summary;
        }
        DisplayPin? selected=null;
        async Task<Frame> Observe(){
            try{
                return await Task.Run(()=>capture.Capture(view.Source,ct,selected),ct).WaitAsync(TimeSpan.FromSeconds(7),ct);
            }catch(ScreenChanged){
                selected=null;
                return await Task.Run(()=>capture.Capture(view.Source,ct),ct).WaitAsync(TimeSpan.FromSeconds(7),ct);
            }
        }
        bool cycle=view.Source.Monitor && testChannel==null;
        async Task<Reply> Decide(Frame current, string state, string role, VisionPacket? packet) =>
            Route==0 ? await DesktopAgent.Infer(instruction,current,state,prior,ct,selection,role,packet) :
                Assistant.Parse(await Assistant.Ask(chatId,instruction,current,ct,selection,state,role,packet));
        if(cycle){
            Timing.Phase("화면 요청 판단");
            VoiceLabel="지시 확인 중…";
            var first=await Decide(view,PlanningHistory(turnId,null,null,null,memory,memoryReferences,goal:session.Context),
                rules.First,VisionPacket.TextOnly);
            if(!Granted(grant,ct))return;
            var routing=session.Advance(first,textOnly:true);
            if(routing==GoalStep.Stop){
                await ShowGoalAnswer();await FinishResponse(grant,ct);return;
            }
            if(routing==GoalStep.Dispatch&&first.Action is null or "none"){
                await Handle(new("say",first.Text),ct);
                Remember(new{turnId,answer=first.Text});prior=first.Text;
                await FinishResponse(grant,ct);return;
            }
            // A no-image turn never dispatches input. Acquire fresh evidence on any action request.
            fence.RequireUnchanged();
            Timing.Phase("모니터 화면 요청 수신");
            Remember(new{turnId,step=0,action="requestScreens",result="monitor images follow"});
        }
        if(view.Source.Monitor)view=await Observe();
        for(int step=1;session.Active!=null||step<=limit;step++){
            if(!Granted(grant,ct))return;
            if(step>1)fence.RequireUnchanged();
            session.Active?.Tick(rules.StallSteps);
            VoiceLabel=$"{selection.Model} · {selection.Effort}"+(selection.Fast&&Route==0?" · Fast":"")+
                " · "+(session.Active?.Progress??$"{step}/{limit}");
            Timing.Phase("창·모니터 목록",step);
            var desktop=view.Source.Monitor?windows.Observe(view.Layout,capture.Shield):null;
            Timing.Phase("팝업 버튼 탐색");
            var foregroundDialogButtons=desktop!=null&&visual.Site==null?await WindowMap.PopupNames(ct,capture.Shield):null;
            try{
                visual.Verified=selected!=null&&visual.Site is Site site&&
                    await Task.Run(()=>BrowserCheck.Origin(selected,site),ct);
            }catch(ScreenChanged){
                selected=null;view=await Observe();continue;
            }
            Timing.Phase("이력 직렬화");
            string history=PlanningHistory(turnId,desktop,foregroundDialogButtons,offered?.Name,memory,memoryReferences,
                desktop!=null?visual.Context(view):null,session.Context);
            VisionPacket? images=null;
            if(cycle && view.Pin==null){
                Timing.Phase("모니터별 화면 캡처");
                try { images=await capture.AcrossDisplays(view,ct); }
                catch(ScreenChanged){selected=null;view=await Observe();continue;}
                if(!Granted(grant,ct))return;
                fence.RequireUnchanged();
            }
            var roles=DesktopAgent.Instructions(rules,cycle,session.Active!=null);
            var plan=await Decide(view,history,roles,images);
            if(!Granted(grant,ct))return;
            Timing.Phase("계획 확인 · "+(plan.Action??"none"));
            if(plan.Action=="requestScreens"&&plan.Goal!=null)plan=plan with{Action="none"};
            if(session.Active!=null||plan.Goal!=null)fence.RequireUnchanged();
            if(view.Source.Monitor){
                if(visual.Site!=null||plan.SiteId!=null||plan.Display!=null)fence.RequireUnchanged();
                if(cycle && (plan.Action=="requestScreens" ||
                    (VisualTurn.Point(plan.Action) && (view.Pin==null ||
                        !view.Pin.Matches(view,plan.Target,plan.Display))))){
                    selected=null;
                    Remember(new{turnId,step,action="requestScreens",result="No action sent. Choose inspectDisplay with target and display before a relative point."});
                    view=await Observe();continue;
                }
                visual.Plan(plan,view,session.Active?.Item??0);
                if(visual.Site!=null||plan.Action=="inspectDisplay")limit=20;
            }else if(plan.Display!=null||plan.SiteId!=null||plan.Action=="waitScreen")
                throw new UserNotice("전체 화면 공유에서만 사용할 수 있습니다.");
            if(plan.Action is null or "none"){
                if(visual.Site!=null&&(plan.Page=="goal"||plan.Goal?.Op is "scan" or "partial" or "result" or "finish")){
                    try{
                        await Task.Run(()=>BrowserCheck.RequireOrigin(selected!,visual.Site),ct);
                    }catch(ScreenChanged){
                        selected=null;view=await Observe();continue;
                    }
                    fence.RequireUnchanged();
                }
            }
            var decision=session.Advance(plan,visual.Site?.Id);
            if(decision==GoalStep.Observe){
                Message=session.Active!.Progress;
                view=await Observe();continue;
            }
            if(decision==GoalStep.Export){
                // Site evidence has just been verified. No browser action, login
                // object, screen data or planner-supplied tool arguments cross over.
                if(!view.Source.Monitor||testChannel!=null||Current!=view.Source||!Active)
                    throw new UserNotice("전체 화면 공유에서만 Excel 표를 만들 수 있습니다.");
                selected=null;login=null;visual=new VisualTurn(instruction,[]);
                VoiceLabel="Excel 표 작성 및 대조 중…";
                Timing.Phase("Excel 표 작성 및 대조");
                await fence.RequireQuiet(ct);
                await session.Export((headers,rows,valid,token)=>
                    (work??=new WorkTools()).ExportGoalTable(headers,rows,valid,token),
                    ()=>Granted(grant,ct)&&fence.Ready,ct);
                if(!Granted(grant,ct))return;
            }
            if(decision is GoalStep.Stop or GoalStep.Export){
                await ShowGoalAnswer();break;
            }
            if(plan.Action is null or "none"){
                var answer=visual.Site!=null&&plan.Page!="goal"
                    ?"요청하신 화면을 확인하지 못했습니다. "+plan.Text[..Math.Min(plan.Text.Length,465)]
                    :plan.Text;
                await Handle(new(plan.Shapes is {Length:>0}?"draw":"say",answer,Shapes:plan.Shapes,Overlay:plan.Overlay),ct);
                Remember(new{turnId,answer});prior=answer;break;
            }
            if(testChannel!=null&&Route==0&&(step!=1||view.Source.Monitor||plan.Action!="click"||plan.Name!="검증"||Native.GetForegroundWindow()!=view.Source.Handle))
                throw new UserNotice("시험 창의 검증 버튼만 사용할 수 있습니다.");
            if(plan.Action=="inputForm"){
                fence.RequireUnchanged();
                Timing.Phase("로컬 정보 입력");
                var reference=await LocalInput(plan.Form!,fence,ct);
                if(!Granted(grant,ct))return;
                Remember(FormResult(turnId,step,reference));
                Message=reference.HasValue?"로컬 정보가 준비되었습니다.":"입력을 취소했습니다.";
                VoiceLabel="입력 종료";
                // A standalone form is terminal. Only a host-created login form can resume.
                if(inbox!=null&&!fence.Unchanged)ClearVoice();
                return;
            }
            var signature=JsonSerializer.Serialize(new{plan.Action,plan.Target,plan.Name,plan.Value,plan.Display,plan.X,plan.Y});
            if(used.Contains(signature)&&plan.Action is not ("up" or "down" or "key" or "inspectDisplay" or "waitScreen")){
                Message="같은 동작을 반복하지 않고 멈췄습니다.";break;
            }
            fence.RequireUnchanged();
            await Handle(new("say",plan.Text),ct);
            uint batch=InputFence.WD_LastBatch();
            lastResult="";
            try{
                if(plan.Action is "inspectDisplay" or "openSite" or "waitScreen"||plan.Display!=null){
                    bool Valid()=>Granted(grant,ct)&&fence.Ready;
                    if(Current!=view.Source||!Active)throw new UserNotice("공유 중지됨");
                    await fence.RequireQuiet(ct);
                    if(plan.Action=="inspectDisplay"){
                        selected=await DisplayActions.Inspect(view,windows.ById(plan.Target!),plan,Valid,ct);
                        lastResult="선택한 모니터에서 앞쪽 창을 다시 확인합니다.";
                    }else if(plan.Action=="openSite"){
                        var browser=await Task.Run(()=>BrowserLauncher.Open("default",Valid,ct,visual.Site),ct);
                        if(!Granted(grant,ct))return;
                        visual.Done("openSite");
                        selected=null;
                        lastResult="등록된 주소로 이동을 요청했습니다. 브라우저 창 "+windows.Track(browser);
                    }else if(plan.Action=="waitScreen"){
                        lastResult="화면이 표시될 때까지 기다린 뒤 다시 확인합니다.";
                    }else{
                        if(plan.Action=="loginUser"){
                            login??=new LoginInfo(new LocalInfoStore());
                            var site=visual.Site!;
                            var pin=selected!;
                            await Task.Run(()=>DisplayActions.Verify(visual,plan,pin),ct);
                            fence.RequireUnchanged();
                            if(login.Missing(site) is {} missing){
                                Timing.Phase("로그인 정보 입력");
                                var next=await login.Collect(site,missing,(form,save)=>LocalInput(form,fence,ct,save),
                                    InputFence.Take,ct);
                                if(!Granted(grant,ct))return;
                                if(next==null){
                                    Message="로그인 정보 입력을 취소했습니다.";VoiceLabel="입력 종료";
                                    if(inbox!=null&&!fence.Unchanged)ClearVoice();
                                    return;
                                }
                                fence=next.Value;
                                await fence.RequireQuiet(ct);
                                Remember(new{turnId,step,action="localInput",result="completed"});
                                Message="로컬 정보가 준비되어 화면을 다시 확인합니다.";
                                selected=null;
                                view=await Observe();
                                continue;
                            }
                        }
                        await Task.Run(()=>DisplayActions.Click(visual,plan,view,capture,login,fence,
                            ()=>Granted(grant,ct),ct),ct);
                        lastResult=plan.Action switch{
                            "loginUser"=>"아이디를 로컬에서 입력했습니다.",
                            "loginPassword"=>"비밀번호를 로컬에서 입력했습니다.",
                            "loginSubmit"=>"로그인을 한 번 요청했습니다. 결과를 확인합니다.",
                            _=>"선택한 모니터에서 클릭했습니다. 결과를 확인합니다."
                        };
                    }
                    if(Granted(grant,ct))Message=lastResult;
                }else{
                    if(visual.Site!=null && selected!=null){
                        selected.Check();
                        await Task.Run(()=>BrowserCheck.RequireOrigin(selected,visual.Site),ct);
                    }
                    await ApplyReply(plan,view,grant,fence,ct);
                    if(plan.Action is not ("insertText" or "key" or "up" or "down"))selected=null;
                }
                if(!Granted(grant,ct))return;
                if(session.Active is {} job)job.Sent(plan,lastResult);
                else{
                    used.Add(signature);
                    Remember(new{turnId,step,plan.Action,plan.Name,plan.Target,plan.Display,plan.Value,result=lastResult});
                }
            }catch(ScreenChanged){
                if(!Granted(grant,ct))return;
                session.Active?.NotSent(plan);
                fence.RequireUnchanged();
                selected=null;
                Message="화면이 달라져 이전 위치를 버리고 다시 확인합니다.";
                Remember(new{turnId,step,action="observe",result="screen changed; no click"});
                view=await Observe();continue;
            }catch(UserNotice e){
                if(Granted(grant,ct)&&session.Active==null)Remember(new{turnId,step,plan.Action,stopped=e.Message});
                throw;
            }
            if(session.Active==null&&!cycle && (plan.Action is "recycleSelected" or "visualEdit" ||
               (plan.FinalClick && plan.Display==null && plan.Action is ("click" or "clickPoint")))){
                prior=Message;break;
            }
            if(session.Active==null&&step==limit){Message+="\n안전을 위해 연속 제어를 멈췄습니다.";break;}
            Timing.Phase("다음 화면 대기");
            await Task.Delay(plan.Action is "waitScreen" or "openSite" or "loginSubmit"?1400:650,ct);
            Timing.Phase("사용자 개입 재검사");
            fence=fence.After(batch);
            Timing.Phase("결과 화면 재캡처");
            if(cycle)VoiceLabel="실행 결과 확인 중…";
            view=await Observe();
        }
        await FinishResponse(grant,ct);
    }
}
