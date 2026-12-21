#if GOAL_VLM_TESTS
// Opt-in developer fixture: real planner calls with synthetic pixels and a hidden,
// unsaved Excel workbook. No desktop capture, site profile, user mail or real input.
// Default: routing only. Pass 'full' to test the two-monitor workflow.
using WinWPF.Services;
using WinWPF.Services.Voice;
using WinWPF.ViewModels;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;
namespace WinWPF.Tests;
internal static class CheckGoals {
    const string TaskText="바다우편 받은메일함 첫 페이지의 메일을 하나씩 열어 본문을 요약하고, 제목과 요약 두 열로 엑셀에 정리해 줘.";
    static BitmapSource Picture(int item){
        var pic=new DrawingVisual();
        using(var dc=pic.RenderOpen()){
            void T(string t,int x,int y,int size=22)=>dc.DrawText(new FormattedText(t,CultureInfo.GetCultureInfo("ko-KR"),System.Windows.FlowDirection.LeftToRight,new Typeface("Malgun Gothic"),size,Brushes.Black,1),new System.Windows.Point(x,y));
            void R(int x,int y,int w,int h,Brush b)=>dc.DrawRectangle(b,null,new System.Windows.Rect(x,y,w,h));
            R(0,0,1200,720,Brushes.White);
            R(0,0,1200,72,Brushes.LightBlue);
            T("바다우편   /   받은메일함",28,13,28);T("테스트 사용자    로그아웃",857,20);
            if(item==0){
                T("받은메일함     1 - 2 / 6건    (한 페이지 2건)",40,122);
                R(40,190,1120,52,Brushes.Gainsboro);
                T("순번          보낸 사람                 제목                                             받은 시간",56,195);
                T("  1             개발팀                    설계 변경 요청                                  10:37",56,262);
                R(40,320,1120,2,Brushes.SlateGray);
                T("  2             운영팀                    교육 일정 공지                                  09:21",56,349);
                R(40,407,1120,2,Brushes.SlateGray);
                T("현재 1페이지   |   2   |   3   |   다음 페이지 >",360,490);
            }else{
                R(34,108,176,62,Brushes.LightGray);T("← 목록으로",55,120);
                T(item==1?"설계 변경 요청":"교육 일정 공지",48,209,30);
                T(item==1?"보낸 사람: 개발팀  10:37":"보낸 사람: 운영팀  09:21",48,278);
                T(item==1?"수정 도면 검토 마감은 7월 18일입니다. 의견은 문서에 직접 남겨 주세요.":"신입 교육은 8월 23일 3시로 변경됐습니다. 장소는 507호입니다.",48,374);
                T("— 본문 끝 —",48,481);
            }
        }
        var b=new RenderTargetBitmap(1200,720,96,96,PixelFormats.Pbgra32);b.Render(pic);b.Freeze();return b;
    }
    static readonly GoalRules Rules=GoalRules.Load();
    static async Task<Reply> First(string task,CancellationToken ct){
        var state=MainViewModel.PlanningHistory("fix1",null,null,null,[JsonSerializer.Serialize(new{turnId="fix1",user=task})],[]);
        return await DesktopAgent.Infer(task,frames[0],state,null,ct,ModelChoice.Default,Rules.First,VisionPacket.TextOnly);
    }
    static async Task Routing(CancellationToken ct) {
        var cases=new(string q,string? action,string? output)[]{
             ("안녕하세요. 잘 지내세요?","none",null),
             ("회사 홈페이지에 로그인해서 받은메일함 첫 페이지만 보여줘.","requestScreens",null),
             (TaskText,"requestScreens","excel"),
             ("지금 보이는 재고 목록의 각 제품 상세를 열고 재고와 발주 수량 차이를 한 건도 빠짐없이 계산해서 순서대로 채팅에 정리해줘.","requestScreens","report"),
             ("엑셀 창을 왼쪽 모니터로 옮겨줘.","requestScreens",null)
        };
        var misses=0;
        for(int n=0;n<cases.Length;n++){
            var (q,action,output)=cases[n];
            try{
                var r=await First(q,ct);
                var ok=r.Action==action && (output==null?r.Goal==null:(r.Goal?.Op=="start"&&r.Goal.Output==output&&r.Goal.Detail==true));
                Console.WriteLine($"{(ok?"PASS":"MISMATCH")} route {n+1}: {r.Action} / {r.Goal?.Op ?? "normal"} / {r.Goal?.Output} / detail={r.Goal?.Detail}");
                if(!ok)misses++;
            }catch(Exception e){Console.WriteLine($"route {n+1} exception {e.Message}");misses++;}
        }
        if(misses>0)throw new Exception("route misses: "+misses);
    }
    static Frame[] frames=[];
    [STAThread]
    public static int Main(string[] args){
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        try{
            frames=Enumerable.Range(0,3).Select(n=>new Frame(n+1,DateTimeOffset.UtcNow,new Source(0,0,"Synthetic blank fixture"),Picture(n),[])).ToArray();
            using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(6));
            if(args.FirstOrDefault()=="full")Full(cts.Token).GetAwaiter().GetResult();
            else Routing(cts.Token).GetAwaiter().GetResult();
            Console.WriteLine("PASS proof");return 0;
        }catch(Exception e){Console.WriteLine($"FAIL {e.GetType()}: {e.Message} at {e.StackTrace?.Split('\n')[0]}");return 1;}
    }
    static async Task Full(CancellationToken ct){
        var left=new PhysicalDisplay("DISPLAY8",new Bounds{Left=-1200,Top=0,Right=0,Bottom=720},144,false);
        var right=new PhysicalDisplay("DISPLAY3",new Bounds{Left=0,Top=0,Right=1200,Bottom=720},96,true);
        PhysicalDisplay[] monitors=[left,right];
        var body=new DisplayPin(monitors,left,"win9",new Source(11,55,"바다우편"),left.Area);
        var blank=BitmapSource.Create(1200,720,96,96,PixelFormats.Bgr32,null,new byte[1200*720*4],1200*4);
        blank.Freeze();
        var book=new Site(Guid.NewGuid(),"바다우편",["회사 메일"],new Uri("https://webmail.example.invalid"));
        var visual=new VisualTurn(TaskText,[book]);
        var job=new GoalSession();
        job.Begin();
        var first=await First(TaskText,ct);
        if(job.Advance(first,textOnly:true)!=GoalStep.Observe || first.Goal?.Output!="excel" || !first.Goal.Detail)throw new Exception("need an Excel goal with detail");
        Console.WriteLine("PASS start "+first.Goal.Scope);
        var history=new List<string>{JsonSerializer.Serialize(new {turnId="fix1",user=TaskText}),JsonSerializer.Serialize(new {turnId="fix1",step=0,action="requestScreens",result="monitor images follow"})};
        var desktop=new{monitors=new[]{new{id=left.Id,x=-1200,y=0,width=1200,height=720},new{id=right.Id,x=0,y=0,width=1200,height=720}},windows=new[]{new{id="win9",title="바다우편 - Microsoft Edge",display=left.Id,foreground=true}},foreground="win9"};
        DisplayPin? pin=null;
        int index=0;
        int[] visits=[0,0,0];
        for(int step=1;step<=15;step++){
            job.Active!.Tick(Rules.StallSteps);
            var seen=frames[index] with{Layout=monitors,Pin=pin,Seq=step};
            visual.Verified=pin!=null&&visual.Site==book;
            var context=MainViewModel.PlanningHistory("fix1",desktop,null,null,history,[],visual.Context(seen),job.Context);
            var p=await DesktopAgent.Infer(TaskText,seen,context,null,ct,ModelChoice.Default,DesktopAgent.Instructions(Rules,true,job.Active!=null),pin==null?new VisionPacket([seen.Image,blank]):null);
            Console.WriteLine($"Step {step} {p.Action} {p.Page} {p.Goal?.Op} {p.Goal?.Id}, screen {index}: {p.Text}");
            visual.Plan(p,seen,job.Active!.Item);
            var decision=job.Advance(p,visual.Site?.Id);
            if(decision==GoalStep.Observe)continue;
            if(decision==GoalStep.Export){
                if(visits[1]!=1||visits[2]!=1)throw new Exception("unexpected detail history");
                using var w=new WorkTools(true);
                await job.Export(async (columns,rows,valid,token)=>{
                    if(columns.Length!=2||rows.Length!=2||!rows[0][0].Contains("설계")||!rows[1][0].Contains("교육")||
                    !rows[0][1].Contains("18")||!rows[1][1].Contains("507"))throw new Exception("missing detail in "+JsonSerializer.Serialize(rows));
                    Console.WriteLine("PASS distinct content from both detail screens and page one only");
                    return await w.ExportGoalTable(columns,rows,valid,token);
                },()=>true,ct);
                Console.WriteLine("PASS "+job.Answer);return;
            }
            if(decision!=GoalStep.Dispatch)throw new Exception("Unexpected end "+job.Answer);
            switch(p.Action){
                case "inspectDisplay" when p.Target=="win9"&&p.Display==left.Id:pin=body;break;
                case "clickPoint" when pin!=null:
                   var (ax,y)=left.Map(p.X!.Value,p.Y!.Value);
                   int x=ax+1200;
                   Console.WriteLine($"coord display {left.Id}, local {x},{y}; virtual {ax},{y}");
                   if(visual.Site==book){
                       var hit=new WebHit("doc",index==0?(y<320?"row1":"row2"):"back",new System.Windows.Rect(ax,y,20,20),"clickPoint");
                       visual.CheckHit(hit,body.Token);
                       visual.Done("clickPoint",hit,body.Token);
                   }
                   if(index==0&&x>=40&&x<=1160&&y>=242&&y<407){
                       index=y<320?1:2;visits[index]++;
                   }else if(index!=0&&x>=34&&x<=210&&y>=108&&y<=170)index=0;
                   else throw new Exception("missed target");
                   break;
                case "waitScreen":break;
                case "requestScreens":pin=null;break;
                default:throw new Exception("unexpected operation "+p.Action);
            }
            job.Active!.Sent(p,p.Action=="inspectDisplay"?"선택한 모니터에서 앞쪽 창을 다시 확인합니다.":"선택한 모니터에서 클릭했습니다. 결과를 확인합니다.");

        }
        throw new Exception("no completion");
    }
}
#endif
