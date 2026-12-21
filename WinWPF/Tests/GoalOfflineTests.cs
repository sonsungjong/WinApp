using WinWPF.Services.Voice;
namespace WinWPF.Tests;

internal static partial class Integration
{
    // Pipe the first prompt to a separately run VLM, then pipe its JSON to
    // --goal-parse. Neither command calls a model or dispatches any input.
    internal static int GoalPrompt(string instruction){
        const string turnId="00000001";
        var history=MainViewModel.PlanningHistory(turnId,null,null,null,
            [JsonSerializer.Serialize(new{turnId,user=instruction},LocalBridge.Json)],[]);
        Console.WriteLine(DesktopAgent.Prompt(GoalRules.Load().First,instruction,history));
        return 0;
    }
    internal static int GoalParse(){
        Console.InputEncoding=new UTF8Encoding(false);
        var p=Assistant.Parse(Console.In.ReadToEnd());
        var session=new GoalSession();
        session.Advance(p,textOnly:true);
        Console.WriteLine(JsonSerializer.Serialize(new{route=session.Active==null?"ordinary":"goal",action=p.Action,output=p.Goal?.Output}));
        return 0;
    }

    static Reply Update(GoalUpdate g,string? page=null)=>Parsed(new("확인",Action:"none",Goal:g,Page:page));
    static Reply StartGoal(bool detail=false,string output="excel")=>Parsed(new("확인",Action:"requestScreens",
        Goal:new("start","첫 페이지 순서대로","누락 없이 대조","목록 확인 후 처리",detail,output,
            output=="excel"?["항목","요약"]:null)));
    static Reply Scan(int from,int to,int total,bool end=false)=>Update(new("scan",
        Items:Enumerable.Range(from,to-from+1).Select(i=>new GoalItem(i,"동일 제목")).ToArray(),
        Total:total,End:end,Evidence:end?"페이지 끝":null));
    static Reply Row(int id)=>Update(new("result",Id:id,Cells:["동일 제목","summary-"+id],Evidence:"상세 확인"));

    internal static int GoalOffline(){
        try{
            var rules=GoalRules.Load();
            Check(File.Exists(Path.Combine(AppContext.BaseDirectory,"rules.json"))&&
                rules.First.Contains(rules.Routing[0])&&DesktopAgent.Instructions(rules,true).Contains(rules.Routing[0])&&
                DesktopAgent.Instructions(rules,true,true).Contains(rules.Execution[0])&&
                VisionPacket.TextOnly.Images.Length==0,"runtime rules, same production first and screen roles");
            var tmp=Path.Combine(AppContext.BaseDirectory,Guid.NewGuid()+".json");
            try{
                File.WriteAllText(tmp,JsonSerializer.Serialize(rules with{Routing=["fixture-rule"],StallSteps=7}));
                Check(GoalRules.Load(tmp).First.Contains("fixture-rule")&&GoalRules.Load(tmp).StallSteps==7,"edited policy loaded");
                File.WriteAllText(tmp,"{");
                Check(GoalRules.Load(tmp).Version==1,"invalid file falls back to embedded policy");
            }finally{File.Delete(tmp);}
            var session=new GoalSession();
            var ordinary=Assistant.Parse("""{"text":"전체를 엑셀로 정리할까요?","action":"none"}""");
            Check(session.Advance(ordinary,textOnly:true)==GoalStep.Dispatch&&session.Active==null,
                "ordinary despite task-like words in text");
            var screens=Assistant.Parse("""{"text":"화면 확인","action":"requestScreens"}""");
            Check(session.Advance(screens,textOnly:true)==GoalStep.Dispatch&&session.Active==null&&
                session.Advance(Parsed(StartGoal() with{Action="none"}))==GoalStep.Observe&&session.Active!=null,
                "screen observation can promote an ordinary route");
            Block(()=>session.Advance(Scan(1,1,1,true),textOnly:true),"no inventory from text-only response");
            Block(()=>Parsed(Row(1) with{Action="down",Target="win9"}),"result cannot replay input");
            Block(()=>Assistant.Parse("""{"text":"x","action":"none","goal":{"op":"finish","op":"cancel"}}"""),"ambiguous update");
            Block(()=>Assistant.Parse("""{"text":"x","action":"none","goal":{"op":"resume","password":"synthetic"}}"""),"no extra payload");
            var empty=new GoalSession();
            empty.Advance(StartGoal(),textOnly:true);
            Check(empty.Advance(Update(new("scan",Items:[],Total:0,End:true)))==GoalStep.Observe &&
                empty.Active!=null,"zero without evidence is not a result");
            Check(empty.Advance(Update(new("scan",Items:[],Total:0,End:true,Evidence:"0건 표시")))==GoalStep.Stop &&
                empty.Active==null&&empty.Answer.Contains("0건"),"confirmed empty scope, no workbook");
            empty.Advance(StartGoal());empty.Advance(Scan(1,1,2));
            Check(empty.Advance(Update(new("scan",Items:[],Total:0,End:true,Evidence:"변경")))==GoalStep.Observe,
                "existing items cannot be discarded by a later zero");
            GoalBatch(rules);
            GoalRecovery();
            GoalReadback();
            GoalSiteNavigation();
            return 0;
        }catch(Exception e){Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}\n{e.StackTrace}");return 1;}
    }

    static void GoalBatch(GoalRules rules){
        const int count=27;
        var s=new GoalSession();
        Check(s.Advance(StartGoal(true),textOnly:true)==GoalStep.Observe&&s.Active!=null,"model-chosen goal at first pass");
        var work=s.Active!;
        GoalStep Step(Reply p){
            work.Tick(rules.StallSteps);
            var step=s.Advance(p);
            if(step==GoalStep.Dispatch)work.Sent(p,"sent");
            return step;
        }
        var down=Parsed(new("이동",Action:"down",Target:"win9"));
        Step(Scan(1,10,count));Step(down);Step(Scan(9,18,count));Step(Scan(9,18,count));
        Step(Scan(20,27,count,true));
        Check(work.Item==0&&Step(Row(1))==GoalStep.Observe,"gap and early processing rejected");
        Step(Scan(18,26,count,true));
        Check(work.Item==0,"premature end cannot omit an item");
        Step(down);Step(Scan(26,count,count,true));Step(Scan(1,1,1,true));
        Check(work.Item==1&&Step(Row(1))==GoalStep.Observe&&work.Item==1,"overlap merged, manifest fixed, detail required");
        Check(Step(Parsed(new("완료",Action:"none")))==GoalStep.Observe&&
            Step(Update(new("finish",Evidence:"확인")))==GoalStep.Observe&&
            Step(Parsed(new("작성",Action:"documentCreate",Name:"spreadsheet")))==GoalStep.Observe,
            "no premature completion or alternate workbook");
        var back=Parsed(new("목록",Action:"clickPoint",Target:"win9",Display:"DISPLAY8",Name:"뒤로",X:.1,Y:.2));
        int sends=0;
        for(int i=1;i<=count;i++){
            var open=Parsed(back with{Name="열기",X=.5,Goal=new("open",Id:i)});
            if(i>1){
                if(Step(back)!=GoalStep.Dispatch||Step(back)!=GoalStep.Observe)throw new Exception("back dedupe");
                if(i==2){
                    var action=JsonSerializer.SerializeToElement(work.Context).GetProperty("lastAction");
                    Check(action.GetProperty("purpose").GetString()=="navigation"&&
                        action.GetProperty("openedItemId").ValueKind==JsonValueKind.Null,
                        "return to list does not claim to have opened the next item");
                }
                sends++;
            }
            if(Step(open)!=GoalStep.Dispatch||Step(open)!=GoalStep.Observe)throw new Exception("open dedupe");
            sends++;
            if(i==1){
                Step(Update(new("partial",Id:i,Note:"앞부분")));
                Step(Update(new("result",Id:i,Cells:["short"],Evidence:"확인")));
                Step(Update(new("result",Id:i,Cells:["a","b"])));
                Step(Row(2));
                Check(work.Item==1,"partial, wrong width, absent evidence and wrong id stay pending");
            }
            if(Step(Row(i))!=(i==count?GoalStep.Export:GoalStep.Observe))throw new Exception("completion order");
            if(i!=count&&Step(Row(i))!=GoalStep.Observe)throw new Exception("duplicate row");
        }
        var history=MainViewModel.PlanningHistory("t",null,null,null,Enumerable.Repeat("{}",24),[],goal:s.Context);
        Check(sends>20&&history.Length<3000&&!history.Contains("summary-")&&history.Contains("\"completed\":27"),
            "53 repeated navigation actions across 27 items, compact context outside 24 history");
        int exports=0;
        Task<string> Write(string[] headers,string[][] rows,Func<bool> valid,CancellationToken ct){
            exports++;
            Check(valid()&&headers.SequenceEqual(["항목","요약"])&&rows.Length==count&&
                rows.Select(r=>r[1]).SequenceEqual(Enumerable.Range(1,count).Select(i=>"summary-"+i)),
                "one ordered row per ID despite identical titles and retries");
            return Task.FromResult("Excel 대조 완료");
        }
        s.Export(Write,()=>true,default).GetAwaiter().GetResult();
        Block(()=>s.Export(Write,()=>true,default).GetAwaiter().GetResult(),"no second export");
        Check(exports==1&&s.Context==null&&s.Answer=="Excel 대조 완료","only tool receipt completes Excel goal");
    }

    static void GoalRecovery(){
        var s=new GoalSession();
        s.Advance(StartGoal(output:"report"));s.Advance(Scan(1,2,2,true));
        s.Advance(Update(new("result",Id:1,Cells:["A"],Evidence:"확인")));
        var click=Parsed(new("클릭",Action:"click",Target:"win1",Name:"다음"));
        s.Advance(click);s.Active!.NotSent(click);
        Check(s.Advance(click)==GoalStep.Dispatch,"stale observation can replan an unsent action");
        s.Active.Sent(click,"확인");
        Check(s.Advance(Update(new("blocked")))==GoalStep.Stop&&s.Answer.Contains("미완료"),"blocked is partial");
        s.Begin();
        Check(s.Advance(Parsed(new("안내",Action:"none")))==GoalStep.Dispatch&&s.Active==null,"unrelated turn never resumes");
        s.Begin();s.Advance(Update(new("resume")),textOnly:true);
        s.Advance(Update(new("plan",Plan:"다른 순서로 확인")));
        Check(s.Active!.Item==2&&s.Advance(click)==GoalStep.Observe,"resume preserves cursor and dispatched actions");
        s.Advance(Update(new("result",Id:2,Cells:["B"],Evidence:"확인")));
        Check(s.Advance(Update(new("finish")))==GoalStep.Observe&&
            s.Advance(Update(new("finish",Evidence:"대조")))==GoalStep.Stop&&s.Answer.EndsWith("1. A\n2. B"),
            "non-Excel report assembled after final evidence");
        s.Advance(StartGoal(output:"task"));
        Block(()=>{for(int i=0;i<5;i++){s.Active!.Tick(4);s.Advance(Update(new("plan",Plan:"재검토")));}},
            "churning plans exhaust no-progress budget");
        s.Advance(Update(new("cancel")));
        Block(()=>s.Advance(Update(new("resume"))),"explicit cancellation discards saved work");
    }

    static void GoalReadback(){
        var s=new GoalSession();int writes=0;
        Task<string> NoReceipt(string[] h,string[][] r,Func<bool> valid,CancellationToken ct){
            writes++;return Task.FromResult("");
        }
        void Export(bool valid=true,CancellationToken ct=default)=>s.Export(NoReceipt,()=>valid,ct).GetAwaiter().GetResult();
        s.Advance(StartGoal());s.Advance(Scan(1,1,1,true));
        Block(()=>Export(),"cannot export while pending");
        s.Advance(Row(1));
        Block(()=>Export(false),"input guard before export");
        try{Export(ct:new(true));throw new Exception("cancel ignored");}catch(OperationCanceledException){}
        Check(writes==0,"cancellation before dispatch");
        Block(()=>Export(),"missing readback receipt blocks success");
        Block(()=>Export(),"uncertain outcome is never retried");
        Check(writes==1&&s.Answer==""&&s.Context!=null,"no success after unverified write");
        s.Begin();
        Block(()=>s.Advance(Update(new("resume"))),"interruption cannot replay uncertain export");
        s.Advance(StartGoal());s.Advance(Scan(1,1,1,true));s.Advance(Row(1));
        Block(()=>s.Export((_,_,_,_)=>Task.FromException<string>(new UserNotice("대조 실패")),
            ()=>true,default).GetAwaiter().GetResult(),"readback mismatch stops the goal");
        Check(s.Answer==""&&s.Context!=null,"failed readback does not complete");
    }

    static void GoalSiteNavigation(){
        var site=new Site(Guid.NewGuid(),"fixture",[],new Uri("https://fixture.invalid/"));
        var frame=Monitors();
        var turn=new VisualTurn(Intent,[site]);
        turn.Plan(SelectDisplay(site),frame with{Pin=null});
        var scan=Parsed(Scan(1,2,2,true) with{Page="signedIn"});
        Block(()=>turn.Plan(scan,frame),"site evidence requires origin");
        turn.Verified=true;
        foreach(var action in new[]{"loginUser","loginPassword","loginSubmit"}){
            turn.Plan(LoginPlan(site,action),frame);
            turn.Done(action,new WebHit("doc",action,new Rect(0,0,10,10),action),"win9");
        }
        turn.Plan(scan,frame);
        turn.Plan(Parsed(new("이동",Action:"down",Target:"win9",Page:"signedIn")),frame);
        var back=Parsed(new("목록",Action:"clickPoint",Name:"뒤로",Target:"win9",Display:"DISPLAY8",X:.2,Y:.1,Page:"signedIn"));
        var hit=new WebHit("doc","back",new Rect(0,0,10,10),"clickPoint");
        turn.Plan(back,frame,1);turn.CheckHit(hit,"win9");turn.Done("clickPoint",hit);
        Block(()=>turn.CheckHit(hit,"win9"),"same item cannot click same hit twice");
        turn.Plan(back,frame,2);turn.CheckHit(hit,"win9");
        Check(turn.Submitted&&turn.SignedIn,"post-submit scroll and same navigation control on next item");
        Block(()=>turn.Plan(LoginPlan(site,"loginUser"),frame,2),"goal never grants login");
    }
}
