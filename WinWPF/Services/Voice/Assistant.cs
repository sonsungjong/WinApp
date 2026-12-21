using System.Security.Cryptography;
namespace WinWPF.Services.Voice;
internal record Reply(string Text,Figure[]? Shapes=null,bool Overlay=false,string? Action=null,string? Name=null,string? Value=null,string? Target=null,double? X=null,double? Y=null,double? X2=null,double? Y2=null,bool FinalClick=false,InputForm? Form=null,
    string? Display=null,Guid? SiteId=null,string? LoginQuote=null,string? Page=null,GoalUpdate? Goal=null);
internal static class Assistant
{
    static readonly JsonSerializerOptions ReplyJson=new(LocalBridge.Json){AllowDuplicateProperties=false};
    public static async Task<string> Ask(string session,string message,Frame frame,CancellationToken ct,ModelChoice selected,string context,string? instructions=null,VisionPacket? packet=null){
        Timing.FrameInfo(frame);Timing.Phase("JPEG 인코딩");
        var images=await VisionPacket.For(frame,packet).Encode(ct);
        Timing.Phase("DGX 연결 도구 시작");
        var psi=new ProcessStartInfo("node.exe"){
            WorkingDirectory=VoiceEngine.Project,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        psi.ArgumentList.Add(Path.Combine(VoiceEngine.Project,"OpenClaw","ask.cjs"));
        using var p=Process.Start(psi)??throw new UserNotice("OpenClaw 연결 도구를 찾을 수 없습니다.");
        using var cancel=ct.Register(()=>{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}});
        var line=p.StandardOutput.ReadToEndAsync(ct);p.BeginErrorReadLine();
        Timing.Phase("DGX 요청 전달");
        var payload=JsonSerializer.Serialize(new{session,message,images,model=selected.Model,effort=selected.Effort,context,role=instructions??DesktopAgent.Instructions()},LocalBridge.Json);
        Timing.Model(payload.Length-images.Sum(x=>x.Length),images.Sum(x=>x.Length/4*3));
        await p.StandardInput.WriteAsync(payload.AsMemory(),ct);
        p.StandardInput.Close();
        Timing.Phase("DGX 응답 대기");
        await p.WaitForExitAsync(ct);
        Timing.Phase("DGX 응답 처리");
        var result=(await line).Trim().Split('\n').LastOrDefault();
        if(string.IsNullOrWhiteSpace(result))throw new UserNotice("OpenClaw 클라이언트에 연결하지 못했습니다.");
        var json=JsonSerializer.Deserialize<JsonElement>(result);
        if(!json.GetProperty("ok").GetBoolean())throw new UserNotice(json.GetProperty("error").GetString()??"연결 실패");
        return json.GetProperty("answer").GetString()??"";
    }
    public static Reply Parse(string raw){
        raw=raw.Trim();
        if(raw.StartsWith("\x60\x60\x60"))raw=raw[(raw.IndexOf('\n')+1)..].TrimEnd((char)96).Trim();
        if(!raw.StartsWith('{'))return new Reply(raw[..Math.Min(500,raw.Length)]);
        var reply=JsonSerializer.Deserialize<Reply>(raw,ReplyJson);
        if(reply==null||string.IsNullOrWhiteSpace(reply.Text)||reply.Text.Length>500||
            reply.Action is not(null or "none" or "focus" or "up" or "down" or "maximize" or "restore" or "minimize" or "key" or "insertText" or "click" or "type" or "calculator" or "notepad" or "openShortcut" or "doubleClickShortcut" or "clickPoint" or "doubleClickPoint" or "openFolder" or "launchApp" or "documentCreate" or "documentRead" or "documentWrite" or "openBrowser" or "moveWindow" or "createTextFile" or "recycleSelected" or "visualEdit" or "dragText" or "wordSelect" or "inputForm" or "requestScreens" or "inspectDisplay" or "openSite" or "waitScreen" or "loginUser" or "loginPassword" or "loginSubmit")||
            (reply.Action=="inputForm")!=(reply.Form!=null)||
            (reply.Form!=null && (reply.Value!=null||reply.Name!=null||reply.Target!=null||reply.Shapes?.Length>0||
                reply.Overlay||reply.X!=null||reply.Y!=null||reply.X2!=null||reply.Y2!=null))||
            (reply.Action is "openShortcut" or "doubleClickShortcut" or "clickPoint" or "doubleClickPoint" && string.IsNullOrWhiteSpace(reply.Name))||
            (reply.Action is "clickPoint" or "doubleClickPoint" && (string.IsNullOrWhiteSpace(reply.Target)|| reply.X is not (>=0 and <=1)||reply.Y is not (>=0 and <=1)))||
            (reply.Action=="click"&&string.IsNullOrWhiteSpace(reply.Name)))
            throw new UserNotice("지원하지 않는 응답입니다. 작업은 실행하지 않았습니다.");
        reply.Goal?.Validate(reply);
        // A completion or observation can echo the last display, name or target.
        // These are not a request to send input and must never become one.
        if(reply.Action is null or "none" or "waitScreen" or "requestScreens")
            reply=reply with {Display=null,Target=null,Name=null,Value=null,X=null,Y=null,X2=null,Y2=null,
                LoginQuote=null,FinalClick=false};
        VisualTurn.Validate(reply);
        if(reply.Goal!=null||reply.Display!=null||reply.SiteId!=null||reply.Action=="waitScreen"||reply.Page!=null){
            // Keep arbitrary extra payloads and duplicate field names out of visual actions.
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var doc=JsonDocument.Parse(raw);
            foreach(var field in doc.RootElement.EnumerateObject())
                if(!seen.Add(field.Name)||typeof(Reply).GetProperty(field.Name,
                    System.Reflection.BindingFlags.IgnoreCase|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Instance)==null)
                    throw new UserNotice("지원하지 않는 화면 동작 항목입니다.");
        }
        reply.Form?.Validate();
        if(reply.Action=="key")_=Keyboard.KeyCode(reply.Name);
        if(reply.Action=="insertText")Keyboard.ValidateText(reply.Value);
        return reply;
    }
}
