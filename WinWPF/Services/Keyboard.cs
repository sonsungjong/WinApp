using System.Windows.Automation;
using System.Text.RegularExpressions;

namespace WinWPF.Services;
internal sealed record Keyboard(Source Source,nint Focus,string Element,int Command,string? Text)
{
    static readonly string[] Keys=["","Left","Right","Up","Down","Home","End","PageUp","PageDown","Tab","Escape","Ctrl+F"];
    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo {
        public uint Size,Flags;
        public nint Active,Focus,Capture,Menu,Move,Caret;
        public Bounds CaretBounds;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint id,ref GuiInfo info);
    [DllImport("WinDXDLL.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int WD_Keys(nint hwnd,uint pid,nint focus,int command,string? text,int length,Native.Permission valid);
    internal static int KeyCode(string? name){
        var key=Array.FindIndex(Keys,k=>k.Equals(name,StringComparison.OrdinalIgnoreCase));
        return key>0?key:throw new UserNotice("지원하지 않는 키입니다.");
    }
    internal static void ValidateText(string? s){
        if(s is not {Length:>0 and <=180}||s.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c) is
           System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator))
            throw new UserNotice("최대 180자의 일반 텍스트 한 줄만 입력합니다.");
    }
    internal static nint VisualFocus(Source src){
        Native.Check(src);ControlService.GuardPoint(src,"text");
        var info=new GuiInfo{Size=(uint)Marshal.SizeOf<GuiInfo>()};
        if(Native.GetForegroundWindow()!=src.Handle||!GetGUIThreadInfo(0,ref info)||
           info.Active!=src.Handle||info.Focus==0||info.Menu!=0||info.Capture!=0)
            throw new UserNotice("선택한 문서에 입력 포커스가 없습니다.");
        return info.Focus;
    }
    internal static void SendSelected(Source src,nint focus,string text,Func<bool> valid){
        ValidateText(text);
        if(!valid()||VisualFocus(src)!=focus||WD_Keys(src.Handle,src.Pid,focus,0,text,text.Length,()=>valid()?1:0)==0)
            throw new UserNotice("문서 포커스나 제어 상태가 변경되어 입력을 멈췄습니다.");
    }
    internal static Keyboard Prepare(Source src,int command,string? text){
        Native.Check(src);
        if(src.Monitor||Native.GetForegroundWindow()!=src.Handle)
            throw new UserNotice("입력 대상이 앞에 있지 않아 키를 보내지 않았습니다.");
        ControlService.GuardPoint(src,"keyboard");
        if(command==0)ValidateText(text);
        var info=new GuiInfo{Size=(uint)Marshal.SizeOf<GuiInfo>()};
        if(!GetGUIThreadInfo(0,ref info)||info.Active!=src.Handle||info.Focus==0)
            throw new UserNotice("입력 포커스를 확인하지 못했습니다.");
        var el=AutomationElement.FocusedElement??throw new UserNotice("입력할 곳을 확인하지 못했습니다.");
        var ui=el.Current;
        if(ui.ProcessId!=src.Pid||!ui.IsEnabled||ui.IsOffscreen||!ui.HasKeyboardFocus||ui.IsPassword||
           Regex.IsMatch(ui.Name,@"비밀번호|암호|인증번호|보안코드|카드번호|password|passcode|verification code|one.time.code|credit card|terminal|터미널",RegexOptions.IgnoreCase))
            throw new UserNotice("민감하거나 확인할 수 없는 입력 대상입니다.");
        if(command==0){
            if(ui.ControlType!=ControlType.Edit&&ui.ControlType!=ControlType.Document)
                throw new UserNotice("일반 텍스트 입력란에만 입력할 수 있습니다.");
            bool writable=el.TryGetCurrentPattern(ValuePattern.Pattern,out var v)&&v is ValuePattern vp&&!vp.Current.IsReadOnly;
            if(!writable&&ui.ControlType==ControlType.Document&&el.TryGetCurrentPattern(TextPattern.Pattern,out var raw)
                &&raw is TextPattern tp)
                writable=tp.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is false;
            if(!writable)throw new UserNotice("편집 가능한 입력란인지 확인되지 않았습니다.");
        }
        var id=el.GetRuntimeId();
        if(id==null||id.Length==0)throw new UserNotice("입력 대상 식별 실패");
        return new(src,info.Focus,string.Join(".",id),command,text);
    }
    internal void Send(Func<bool> valid){
        if(!valid()||Prepare(Source,Command,Text)!=this||!valid()||
           WD_Keys(Source.Handle,Source.Pid,Focus,Command,Text,Text?.Length??0,()=>valid()?1:0)==0)
            throw new UserNotice("창이나 입력 위치가 변경됐거나 Windows가 키 입력을 차단했습니다.");
    }
}
