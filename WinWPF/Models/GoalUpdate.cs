using System.Text.Json.Serialization;
using WinWPF.Services.Voice;
namespace WinWPF.Models;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GoalItem(int Id,string Label);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GoalUpdate(string Op,string? Scope=null,string? Criteria=null,string? Plan=null,
    bool Detail=false,string? Output=null,string[]? Headers=null,GoalItem[]? Items=null,int? Total=null,
    bool End=false,int? Id=null,string? Note=null,string[]? Cells=null,string? Evidence=null)
{
    internal static bool Short(string? s,int max=300)=>
        !string.IsNullOrWhiteSpace(s)&&s.Length<=max&&!s.Any(char.IsControl);

    internal void Validate(Reply p){
        // Checkpoints cannot smuggle a second operation or a deferred action.
        bool action=Op=="open" ? p.Action is "click" or "clickPoint" or "doubleClickPoint" :
            p.Action is null or "none" || (Op is "start" or "resume" && p.Action=="requestScreens");
        var shape=Op switch{
            "start" when Short(Scope)&&Short(Criteria)&&Short(Plan)&&
                (Output=="excel" ? Headers is {Length:>0 and <=16}&&Headers.All(h=>Short(h,60)) :
                    Output is null or "task" or "report" && Headers==null)
                =>new GoalUpdate(Op,Scope,Criteria,Plan,Detail,Output,Headers),
            "plan" when Short(Plan)=>new(Op,Plan:Plan),
            "scan" when Items is {Length:<=100}&&Items.All(x=>x!=null&&Short(x.Label,140))&&
                (Evidence==null||Short(Evidence))=>new(Op,Items:Items,Total:Total,End:End,Evidence:Evidence),
            "open" when Id>0=>new(Op,Id:Id),
            "partial" when Id>0&&Short(Note,500)=>new(Op,Id:Id,Note:Note),
            "result" when Cells is null or {Length:<=16} && (Evidence==null||Short(Evidence))
                =>new(Op,Id:Id,Cells:Cells,Evidence:Evidence),
            "finish" when Evidence==null||Short(Evidence)=>new(Op,Evidence:Evidence),
            "resume" or "cancel" or "blocked"=>new(Op),
            _=>null
        };
        if(!action||this!=shape||p.FinalClick||p.Overlay||p.Shapes?.Length>0||p.Form!=null||
           p.LoginQuote!=null||p.Value!=null||p.X2!=null||p.Y2!=null)
            throw new UserNotice("목표 단계와 실행할 동작을 확인할 수 없습니다.");
    }
}
