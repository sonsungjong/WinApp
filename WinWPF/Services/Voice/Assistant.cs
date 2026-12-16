using System.Security.Cryptography;
namespace WinWPF.Services.Voice;
internal record Reply(string Text,Figure[]? Shapes=null,bool Overlay=false,string? Action=null,string? Name=null,string? Value=null,string? Target=null,double? X=null,double? Y=null,double? X2=null,double? Y2=null,bool FinalClick=false);
internal static class Assistant
{
    public static async Task<string> Ask(string session,string message,Frame frame,CancellationToken ct,ModelChoice selected,string context,string? instructions=null){
        Timing.FrameInfo(frame);Timing.Phase("JPEG 인코딩");
        string data=await Task.Run(()=>CaptureService.Jpeg(frame.Image),ct);
        Timing.Phase("DGX 연결 도구 시작");
        var psi=new ProcessStartInfo("node.exe"){
            WorkingDirectory=VoiceEngine.Project,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        psi.ArgumentList.Add(Path.Combine(VoiceEngine.Project,"OpenClaw","ask.cjs"));
        using var p=Process.Start(psi)??throw new UserNotice("OpenClaw 연결 도구를 찾을 수 없습니다.");
        using var cancel=ct.Register(()=>{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}});
        var line=p.StandardOutput.ReadToEndAsync(ct);p.BeginErrorReadLine();
        Timing.Phase("DGX 요청 전달");
        var payload=JsonSerializer.Serialize(new{session,message,image=data,model=selected.Model,effort=selected.Effort,context,role=instructions??DesktopAgent.Instructions()},LocalBridge.Json);
        Timing.Model(payload.Length-data.Length,(data.Length/4)*3-(data.EndsWith("==")?2:data.EndsWith('=')?1:0));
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
        var reply=JsonSerializer.Deserialize<Reply>(raw,LocalBridge.Json);
        if(reply==null||string.IsNullOrWhiteSpace(reply.Text)||reply.Text.Length>500||
            reply.Action is not(null or "none" or "focus" or "up" or "down" or "maximize" or "restore" or "minimize" or "key" or "insertText" or "click" or "type" or "calculator" or "notepad" or "openShortcut" or "doubleClickShortcut" or "clickPoint" or "doubleClickPoint" or "openFolder" or "launchApp" or "documentCreate" or "documentRead" or "documentWrite" or "openBrowser" or "moveWindow" or "createTextFile" or "recycleSelected" or "visualEdit" or "dragText" or "wordSelect")||
            (reply.Action is "openShortcut" or "doubleClickShortcut" or "clickPoint" or "doubleClickPoint" && string.IsNullOrWhiteSpace(reply.Name))||
            (reply.Action is "clickPoint" or "doubleClickPoint" && (string.IsNullOrWhiteSpace(reply.Target)|| reply.X is not (>=0 and <=1)||reply.Y is not (>=0 and <=1)))||
            (reply.Action=="click"&&string.IsNullOrWhiteSpace(reply.Name)))
            throw new UserNotice("지원하지 않는 응답입니다. 작업은 실행하지 않았습니다.");
        if(reply.Action=="key")_=Keyboard.KeyCode(reply.Name);
        if(reply.Action=="insertText")Keyboard.ValidateText(reply.Value);
        return reply;
    }
}
