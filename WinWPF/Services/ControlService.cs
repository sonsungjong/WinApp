using System.Windows.Automation;
using Condition=System.Windows.Automation.Condition;
using System.Text.RegularExpressions;
namespace WinWPF.Services;

internal record ControlTarget(Source Source,string Name,string RuntimeId,long Deadline,string? Value=null);
internal static class ControlService
{
    static readonly Regex Sensitive=new("삭제|제거|초기화|송금|결제|구매|전송|제출|허용|승인|설치|로그인|비밀번호|보내|게시|인증|delete|remove|reset|pay|submit|send|install|password|allow|approve|purchase|confirm order",RegexOptions.IgnoreCase);
    internal static void GuardPoint(Source window,string label){
        if(string.IsNullOrWhiteSpace(label)||label.Length>90||label.Any(char.IsControl)||Sensitive.IsMatch(Regex.Replace(label,@"\s+","")))
            throw new UserNotice("민감하거나 불분명한 위치에는 클릭하지 않습니다.");
        using var p=Process.GetProcessById((int)window.Pid);
        if(Regex.IsMatch(p.ProcessName,"cmd|powershell|pwsh|terminal|conhost|regedit|credential|consent|keepass|password|logonui|taskmgr",RegexOptions.IgnoreCase))
            throw new UserNotice("이 창은 좌표 클릭을 지원하지 않습니다.");
    }
    static AutomationElement Root(Source s){
        if(s.Monitor)throw new UserNotice("대상 창을 확인할 수 없습니다.");
        Native.Check(s);
        var r=AutomationElement.FromHandle(s.Handle);
        if(r.Current.ProcessId!=s.Pid)throw new UserNotice("창의 소유자가 변경되었습니다.");
        return r;
    }
    static readonly Condition Enabled=new AndCondition(
        new PropertyCondition(AutomationElement.IsEnabledProperty,true),
        new PropertyCondition(AutomationElement.IsOffscreenProperty,false),
        new PropertyCondition(AutomationElement.IsPasswordProperty,false));
    static Condition Buttons=>new AndCondition(Enabled,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button));
    public static string[] Names(Source s)=>Root(s).FindAll(TreeScope.Descendants,Buttons).Cast<AutomationElement>()
        .Select(x=>x.Current.Name).Where(x=>!string.IsNullOrWhiteSpace(x)).Take(100).ToArray();
    // Compare complete labels, not substrings. A negation is never removed.
    internal static string Label(string s)=>Regex.Replace(Regex.Replace(
        s.Normalize(NormalizationForm.FormKC).Trim(),@"\(\s*&?[A-Za-z0-9]\s*\)\s*$",""),
        @"[\s&\u200e\u200f]","").ToUpperInvariant();
    static AutomationElement[] Matches(AutomationElement root,string name){
        var key=Label(name);
        if(key.Length==0)return [];
        return root.FindAll(TreeScope.Descendants,Buttons).Cast<AutomationElement>()
            .Where(e=>Label(e.Current.Name)==key).Take(2).ToArray();
    }
    internal static System.Windows.Rect? ButtonArea(Source s,string name){
        var root=Root(s);var found=Matches(root,name);
        if(found.Length!=1)return null;
        var rect=found[0].Current.BoundingRectangle;
        return rect.IsEmpty||rect.Width<3||rect.Height<3||!root.Current.BoundingRectangle.Contains(rect)?null:rect;
    }
    internal static void CrossCheck(Source s,string name,int x,int y){
        try{
            var cur=AutomationElement.FromPoint(new System.Windows.Point(x,y));
            for(int i=0;i<8&&cur!=null;i++,cur=TreeWalker.ControlViewWalker.GetParent(cur)){
                var a=cur.Current;
                if(a.ProcessId!=s.Pid)break;
                if(a.IsPassword||!a.IsEnabled)throw new UserNotice("활성 버튼이 아닙니다.");
                if(a.ControlType==ControlType.Button){
                    if(!string.IsNullOrWhiteSpace(a.Name)&&Label(a.Name)!=Label(name))
                        throw new UserNotice("버튼 이름이 달라 클릭을 멈췄습니다.");
                    return;
                }
                if(a.NativeWindowHandle==(int)s.Handle)break;
            }
        }catch(ElementNotAvailableException){throw new UserNotice("버튼이 변경됐습니다.");}
    }
    static (string Id,InvokePattern Call) Locate(Source s,string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>80||name.Any(char.IsControl)||Sensitive.IsMatch(Regex.Replace(name,@"\s+","")))
            throw new UserNotice("민감한 동작이거나 잘못된 대상입니다. 직접 조작하세요.");
        var root=Root(s);
        var found=Matches(root,name);
        if(found.Length!=1)throw new UserNotice("버튼 이름을 하나로 구분할 수 없습니다.");
        var item=found[0];var box=item.Current.BoundingRectangle;var id=item.GetRuntimeId();
        if(id==null||id.Length==0||box.IsEmpty||!root.Current.BoundingRectangle.Contains(box)
            ||!item.TryGetCurrentPattern(InvokePattern.Pattern,out object call))throw new UserNotice("호출할 수 없는 버튼입니다.");
        return (string.Join(".",id),(InvokePattern)call);
    }
    static (string Id,ValuePattern Field) Edit(Source s,string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>80||Sensitive.IsMatch(name))throw new UserNotice("입력란 이름을 확인하세요.");
        var root=Root(s);
        using var process=Process.GetProcessById((int)s.Pid);
        if(Regex.IsMatch(process.ProcessName,"cmd|powershell|pwsh|terminal|conhost|regedit|credential|consent|keepass|password",RegexOptions.IgnoreCase))throw new UserNotice("이 창에는 입력하지 않습니다.");
        var list=root.FindAll(TreeScope.Descendants,new AndCondition(Enabled,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),new PropertyCondition(AutomationElement.NameProperty,name)));
        if(list.Count!=1||list[0].Current.IsPassword||!list[0].TryGetCurrentPattern(ValuePattern.Pattern,out var raw)||raw is not ValuePattern field||field.Current.IsReadOnly||field.Current.Value.Length!=0)throw new UserNotice("이름이 일치하는 빈 일반 입력란 하나만 지원합니다.");
        return (string.Join(".",list[0].GetRuntimeId()),field);
    }
    public static ControlTarget Prepare(Source s,string name,string? value=null){
        if(value!=null){
            if(value.Length is <1 or >180||value.Any(ch=>char.IsControl(ch)||char.GetUnicodeCategory(ch)==System.Globalization.UnicodeCategory.Format))throw new UserNotice("한 줄의 일반 텍스트만 입력합니다.");
            var edit=Edit(s,name);return new(s,name,edit.Id,Environment.TickCount64+3000,value);
        }
        var hit=Locate(s,name);
        return new(s,name,hit.Id,Environment.TickCount64+3000);
    }
    public static void Invoke(ControlTarget c,Func<bool> stillAllowed){
        if(c.Value!=null){
            var edit=Edit(c.Source,c.Name);Native.Check(c.Source);
            if(!stillAllowed()||edit.Id!=c.RuntimeId||Environment.TickCount64>=c.Deadline)throw new UserNotice("만료된 입력 요청입니다.");
            edit.Field.SetValue(c.Value);return;
        }
        var hit=Locate(c.Source,c.Name);Native.Check(c.Source);
        if(!stillAllowed()||c.RuntimeId!=hit.Id||Environment.TickCount64>=c.Deadline)throw new UserNotice("확인이 만료됐거나 버튼이 변경되었습니다.");
        hit.Call.Invoke();
    }
    public static void Execute(Source s,string op,Func<bool> stillAllowed){
        var root=Root(s);
        if(op is "up" or "down"){
            var list=root.FindAll(TreeScope.Subtree,new AndCondition(Enabled,
                new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty,true))).Cast<AutomationElement>()
                .Select(e=>e.GetCurrentPattern(ScrollPattern.Pattern)).OfType<ScrollPattern>().Where(x=>x.Current.VerticallyScrollable).Take(2).ToArray();
            if(list.Length!=1)throw new UserNotice("스크롤 가능한 영역을 하나로 특정할 수 없습니다.");
            Native.Check(s);if(!stillAllowed())throw new UserNotice("제어가 중단되었습니다.");
            list[0].Scroll(ScrollAmount.NoAmount,op=="up"?ScrollAmount.LargeDecrement:ScrollAmount.LargeIncrement);
            return;
        }
        var action=op switch {"focus"=>1,"maximize"=>2,"restore"=>3,"minimize"=>4,_=>0};
        if(action==0||!stillAllowed()||Native.WD_Window(s.Handle,s.Pid,action)==0)throw new UserNotice("Windows에서 창 제어를 허용하지 않았습니다.");
    }
}
