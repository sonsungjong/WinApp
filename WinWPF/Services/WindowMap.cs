using Screen=System.Windows.Forms.Screen;
namespace WinWPF.Services;

// Window references are local to a share. The model never supplies native handles.
internal sealed class WindowMap
{
    [DllImport("WinDXDLL.dll")] static extern int WD_MoveDisplay(nint hwnd,uint pid,in Bounds screen,Native.Permission valid);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd,uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
    internal static bool IsPopup(Source s)=>!s.Monitor&&(s.Title=="[Dialog]"||GetWindow(s.Handle,4)!=0);
    internal static Source ButtonWindow(Source s){
        var front=Native.GetForegroundWindow();
        if(front==s.Handle)return s;
        if(!IsWindowEnabled(s.Handle)&&GetWindow(front,4)==s.Handle&&Native.Inspect(front,out _) is Source pop&&pop.Pid==s.Pid)
            return pop;
        return s;
    }
    internal static async Task<string[]?> PopupNames(CancellationToken ct,LoginShield? shield=null){
        var w=Native.Inspect(Native.GetForegroundWindow(),out _);
        if(w==null||!IsPopup(w)||shield?.Protects(w)==true)return null;
        try{return await Task.Run(()=>ControlService.Names(w).Take(20).Select(n=>n[..Math.Min(80,n.Length)]).ToArray(),ct)
            .WaitAsync(TimeSpan.FromMilliseconds(650),ct);}
        catch(Exception)when(!ct.IsCancellationRequested){return null;}
    }
    readonly Dictionary<(nint,uint),string> tokens=new();
    readonly Dictionary<string,Source> visible=new(StringComparer.Ordinal);
    int next;
    string? last;
    static string Id(Screen s)=>s.DeviceName.Split('\\').Last();
    internal static Screen[] Displays()=>Screen.AllScreens.OrderBy(s=>s.Bounds.Left+s.Bounds.Width/2)
        .ThenBy(s=>s.Bounds.Top).ToArray();
    internal string Mark(Source s){
        var key=(s.Handle,s.Pid);
        if(!tokens.TryGetValue(key,out var id))tokens[key]=id="win"+(++next);
        visible[id]=s;return id;
    }
    internal string Track(Source s)=>last=Mark(s);
    internal object Observe(PhysicalDisplay[]? layout=null,LoginShield? shield=null){
        var screens=layout??PhysicalDisplay.Layout();
        var front=Native.GetForegroundWindow();
        visible.Clear();
        var windows=Native.Choices().Where(x=>!x.Monitor).OrderByDescending(x=>x.Handle==front)
            .ThenByDescending(x=>tokens.TryGetValue((x.Handle,x.Pid),out var id)&&id==last)
            .Take(40).Select(x=>new{id=Mark(x),title=shield?.Protects(x)==true?"브라우저":x.Title,display=Id(Screen.FromHandle(x.Handle)),
              foreground=x.Handle==front,dialog=IsPopup(x),maximized=IsZoomed(x.Handle)}).ToArray();
        return new{monitors=screens.Select((s,i)=>new{id=s.Id,leftToRight=i+1,primary=s.Primary,dpi=s.Dpi,
          x=s.Area.Left,y=s.Area.Top,w=s.Width,h=s.Height}).ToArray(),
          windows,lastWindow=last!=null&&visible.ContainsKey(last)?last:null};
    }
    internal Source ById(string token)=>visible.TryGetValue(token,out var window)
        ?window:throw new UserNotice("현재 화면의 창 번호를 찾지 못했습니다.");
    internal Source Target(string? token){
        if(token=="last")token=last;
        if(string.IsNullOrWhiteSpace(token))throw new UserNotice("이동할 창을 특정하지 못했습니다.");
        if(visible.TryGetValue(token,out var selected)){Native.Check(selected);return selected;}
        return DesktopAgent.Resolve(token);
    }
    internal static Screen Destination(string requested){
        var all=Displays();
        var label=requested.Trim().ToLowerInvariant();
        Screen? choice=label switch{
            "primary"=>all.FirstOrDefault(s=>s.Primary),
            "left"=>all.FirstOrDefault(),"right"=>all.LastOrDefault(),
            "center" or "middle"=>all.Length%2==1?all[all.Length/2]:null,
            _=>all.FirstOrDefault(s=>Id(s).Equals(requested,StringComparison.OrdinalIgnoreCase))
        };
        return choice??throw new UserNotice("대상 모니터를 하나로 구분할 수 없습니다.");
    }
    internal static string Move(Source window,string destination,Func<bool> valid){
        var monitor=Destination(destination);
        var r=monitor.Bounds;
        var expected=new Bounds{Left=r.Left,Top=r.Top,Right=r.Right,Bottom=r.Bottom};
        Native.Check(window);
        var max=IsZoomed(window.Handle);
        if(!valid()||WD_MoveDisplay(window.Handle,window.Pid,expected,()=>valid()?1:0)==0)
            throw new UserNotice("창 또는 모니터 상태가 변경됐거나 창 이동이 완료되지 않았습니다.");
        var actual=Screen.FromHandle(window.Handle);
        if(actual.DeviceName!=monitor.DeviceName||IsZoomed(window.Handle)!=max||
           Native.Inspect(window.Handle,out _)?.Pid!=window.Pid)
            throw new UserNotice("창 위치를 확인하지 못했습니다.");
        return $"창 이동 확인: {Id(actual)} · "+(max?"최대화 유지":"일반 창");
    }
}
