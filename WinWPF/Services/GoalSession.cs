using System.Security.Cryptography;
using WinWPF.Services.Voice;
namespace WinWPF.Services;

internal enum GoalStep { Dispatch, Observe, Export, Stop }

// One share, one resumable job. A new instruction always starts uncommitted:
// only a planner's resume can activate saved work. Login authority stays in VisualTurn.
internal sealed class GoalSession
{
    GoalWork? saved;
    internal GoalWork? Active {get;private set;}
    internal string Answer {get;private set;}="";
    internal object? Context=>Active?.Context??saved?.Paused;
    internal void Begin(){Active=null;Answer="";}
    internal void Clear(){Begin();saved=null;}

    internal GoalStep Advance(Reply p,Guid? site=null,bool textOnly=false){
        var g=p.Goal;
        if(textOnly&&g!=null&&g.Op is not ("start" or "resume" or "cancel"))
            throw new UserNotice("화면을 확인하기 전에는 진행 결과를 기록할 수 없습니다.");
        if(g?.Op=="cancel"){
            Clear();Answer="목표 작업을 취소했습니다.";return GoalStep.Stop;
        }
        if(Active==null){
            if(g==null)return GoalStep.Dispatch;
            if(g.Op=="start")saved=new GoalWork(g);
            else if(g.Op!="resume"||saved==null)
                throw new UserNotice("이어서 진행할 목표가 없습니다.");
            saved.Resume(site);
            Active=saved;
            return GoalStep.Observe;
        }
        if(g?.Op=="blocked"){
            Answer=Active.Progress+" · 미완료\n"+p.Text;
            Active=null;return GoalStep.Stop;
        }
        var step=Active.Advance(p,site);
        if(step==GoalStep.Stop){
            var answer=Active.Report(p.Text);
            Clear();Answer=answer;
        }
        return step;
    }

    internal async Task Export(Func<string[],string[][],Func<bool>,CancellationToken,Task<string>> write,
        Func<bool> valid,CancellationToken ct){
        var job=Active??throw new UserNotice("내보낼 목표가 없습니다.");
        var receipt=await job.Export(write,valid,ct);
        Clear();Answer=receipt;
    }
}

internal sealed class GoalWork(GoalUpdate start)
{
    const int MaxItems=1000;
    readonly List<GoalItem> items=[];
    readonly List<string[]> rows=[];
    readonly HashSet<string> dispatched=[];
    string plan=start.Plan!,feedback="";
    string? note;
    object? lastAction;
    int? total;
    int stalled;
    bool frozen,opened,exportAttempted;
    Guid? siteId;
    bool Excel=>start.Output=="excel";
    bool Complete=>frozen&&rows.Count==items.Count;
    GoalItem? Next=>frozen&&!Complete?items[rows.Count]:null;
    internal int Item=>Next?.Id??0;
    internal string Progress=>frozen?$"목표 · {rows.Count}/{items.Count}건 확인":$"목록 수집 · {items.Count}건";
    internal object Paused=>new{status="paused",scope=start.Scope,completed=rows.Count,count=items.Count,exportAttempted};
    static object Cue(GoalItem i)=>new{id=i.Id,label=i.Label};
    internal object Context=>new{
        status=Complete?"verify":frozen?"processing":"collecting",scope=start.Scope,criteria=start.Criteria,
        plan,output=start.Output??"task",headers=start.Headers,detail=start.Detail,siteId,
        count=items.Count,total,completed=rows.Count,pending=items.Count-rows.Count,
        tail=frozen?null:items.TakeLast(4).Select(Cue),next=Next is {} n?Cue(n):null,
        opened,note,feedback,lastAction
    };

    internal void Resume(Guid? site){
        if(exportAttempted)throw new UserNotice("이미 Excel 작성을 요청했습니다. 검증되지 않은 작업을 반복하지 않습니다.");
        siteId??=site;
        stalled=0;
    }
    // Count every iteration, including stale displays and requests for more images.
    // Only new inventory, a sealed scope or a verified row replenishes this budget.
    internal void Tick(int limit){
        if(++stalled>limit)throw new UserNotice(Progress+" · 진행이 없어 멈췄습니다. 현재까지의 결과를 보관했습니다.");
    }
    GoalStep Retry(string reason){feedback=reason;return GoalStep.Observe;}

    GoalStep Scan(GoalUpdate g){
        if(frozen)return Retry("Manifest already fixed. Work only on next.");
        // A confirmed empty scope is not a loading screen or a missing item.
        if(g.Total==0){
            if(!g.End||g.Evidence==null||total!=null||items.Count!=0||g.Items!.Length!=0)
                return Retry("An empty scope requires explicit zero-count evidence and no prior items.");
            frozen=true;
            return GoalStep.Stop;
        }
        if(g.Total is <1 or >MaxItems || g.Total<items.Count || (total!=null&&g.Total!=null&&total!=g.Total))
            return Retry("Check the in-scope total. Never change a known count.");
        var expected=total??g.Total;
        // Validate the entire viewport before appending anything. The ID is the
        // stable position, never a title or a hash of possibly identical text.
        List<GoalItem> add=[];
        foreach(var item in g.Items!){
            if(item.Id>0&&item.Id<=items.Count&&items[item.Id-1]==item)continue;
            if(item.Id!=items.Count+add.Count+1||item.Id>(expected??MaxItems))
                return Retry("Gap or changed ID. Rescan from the last known position in order.");
            add.Add(item);
        }
        total=expected;
        items.AddRange(add);
        if(add.Count>0)stalled=0;
        if(g.End){
            if(total!=items.Count||g.Evidence==null)
                return Retry("Missing items or end evidence. Check the exact total and remaining viewports.");
            frozen=true;stalled=0;
        }else feedback="Viewport recorded. Continue within scope or confirm the exact end.";
        return GoalStep.Observe;
    }

    internal GoalStep Advance(Reply p,Guid? site){
        feedback="";
        if(siteId!=null&&siteId!=site)return Retry("Reinspect the registered site with the original siteId.");
        siteId??=site;
        var g=p.Goal;
        switch(g?.Op){
            case "plan":plan=g.Plan!;return GoalStep.Observe;
            case "scan":return Scan(g);
            case "open" or "partial" or "result":
                if(Next==null||g.Id!=Next.Id)return Retry("Require fixed manifest and exact next.id. Do not redo completed items.");
                if(g.Op=="open"){
                    if(opened)return Retry("Already opened. Check current evidence before proceeding.");
                    break;
                }
                if(start.Detail&&!opened)return Retry("Open next using goal.op=open and check its contents first.");
                if(g.Op=="partial"){note=g.Note;return GoalStep.Observe;}
                if(g.Evidence==null||g.Cells==null||g.Cells.Length!=(start.Headers?.Length??1)||
                    g.Cells.Any(c=>!GoalUpdate.Short(c,500))||g.Cells.Sum(c=>c.Length)>1600)
                    return Retry("Missing evidence or invalid cells. Supply one compact complete result for next.");
                rows.Add(g.Cells);
                opened=false;note=null;stalled=0;
                return Complete&&Excel?GoalStep.Export:GoalStep.Observe;
            case "finish":
                if(!Complete||g.Evidence==null)return Retry("Verify the scope, every pending item and final evidence before finish.");
                return Excel?GoalStep.Export:GoalStep.Stop;
            case null:
                if(p.Action is null or "none")return Retry("Goal still active. Send the missing update or blocked.");
                break;
            default:return Retry("Goal already active. Continue from current status.");
        }
        if(Excel&&p.Action is "documentCreate" or "documentWrite")
            return Retry("Excel is exported automatically after all results. No document action sent.");
        if(Signature(p) is {} key&&!dispatched.Add(key))
            return Retry("Duplicate action suppressed. Inspect the outcome or revise the plan.");
        return GoalStep.Dispatch;
    }

    // Reserve before dispatch. Only a known pre-input screen change releases it.
    // A new item may legitimately reuse a list/back button, including its UIA id.
    string? Signature(Reply p){
        if(VisualTurn.Login(p.Action)||p.Action is "up" or "down" or "key" or "inspectDisplay" or "waitScreen" or "requestScreens" or "documentRead")
            return null;
        bool point=VisualTurn.Point(p.Action);
        int item=point||p.Action=="click"?Item:0;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new{item,p.Action,p.Target,p.Display,
            name=point?null:p.Name,p.Value,x=point?p.X:null,y=point?p.Y:null});
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
    internal void NotSent(Reply p){if(Signature(p) is {} key)dispatched.Remove(key);}
    internal void Sent(Reply p,string result){
        if(p.Goal?.Op=="open")opened=true;
        // A back click while looking for item N is NOT an attempt to open N.
        // Avoid echoing an arbitrary screen label, field value, or window title.
        bool click=p.Action is "click" or "clickPoint" or "doubleClickPoint";
        string? purpose=p.Goal?.Op=="open"?"openItem":click?"navigation":null;
        lastAction=new{action=p.Action,purpose,openedItemId=p.Goal?.Op=="open"?p.Goal.Id:null,target=p.Target,display=p.Display,
            result=result[..Math.Min(1000,result.Length)]};
    }
    internal string Report(string text)=>Complete && items.Count==0
        ? "요청한 범위에서 대상이 0건임을 확인했습니다."+(Excel?" 새 Excel 문서는 만들지 않았습니다.":"")
        : start.Output!="report"?text:
        text+"\n"+string.Join("\n",rows.Select((r,i)=>$"{i+1}. {r[0]}"));

    internal async Task<string> Export(Func<string[],string[][],Func<bool>,CancellationToken,Task<string>> write,
        Func<bool> valid,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!Excel||!Complete||exportAttempted)throw new UserNotice("누락되거나 중복되는 Excel 작업을 중단했습니다.");
        if(!valid())throw new UserNotice(InputFence.Interrupted);
        exportAttempted=true;
        // This tool returns a receipt only after matching every cell by readback.
        // A throw/cancellation may follow workbook creation: never retry blindly.
        var receipt=await write(start.Headers!,rows.ToArray(),valid,ct);
        ct.ThrowIfCancellationRequested();
        if(!GoalUpdate.Short(receipt,500))throw new UserNotice("Excel 작성 결과를 확인하지 못했습니다.");
        return receipt;
    }
}
