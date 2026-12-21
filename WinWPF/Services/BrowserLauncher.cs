using Microsoft.Win32;
namespace WinWPF.Services;

internal static class BrowserLauncher
{
    internal static string Executable(string? requested){
        var which=(requested??"").Trim().ToLowerInvariant().Replace(" ","");
        if(which is "" or "default" or "browser" or "internet" or "인터넷" or "브라우저"){
            using var user=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            which=(user?.GetValue("ProgId") as string??"").ToLowerInvariant().Split('-')[0];
        }
        var exe=which switch{
            "edge" or "microsoftedge" or "msedge" or "msedgehtm" or "엣지"=>"msedge.exe",
            "googlechrome" or "chrome" or "chromehtml" or "크롬"=>"chrome.exe",
            "firefox" or "firefoxurl" or "mozillafirefox"=>"firefox.exe",
            "brave" or "bravehtml"=>"brave.exe",
            "whale" or "whalehtml"=>"whale.exe",
            _=>throw new UserNotice("등록된 브라우저 경로를 찾지 못했습니다.")
        };
        foreach(var root in new[]{Registry.CurrentUser,Registry.LocalMachine}){
            using var entry=root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\"+exe);
            if(entry?.GetValue("") is not string value)continue;
            string path=value.Trim('"');
            if(Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\")&&File.Exists(path)&&
               Path.GetFileName(path).Equals(exe,StringComparison.OrdinalIgnoreCase))return path;
        }
        throw new UserNotice("브라우저가 설치된 위치를 확인할 수 없습니다.");
    }
    internal static bool Owns(Source s,string path){
        if(s.Monitor)return false;
        try{
            using var p=Process.GetProcessById((int)s.Pid);
            return string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase);
        }catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
    internal static bool Registered(Source window){
        if(window.Monitor)return false;
        try{
            using var p=Process.GetProcessById((int)window.Pid);
            return Owns(window,Executable(p.ProcessName));
        }catch(Exception e)when(e is UserNotice or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
    internal static async Task<Source> Open(string name,Func<bool> valid,CancellationToken ct,Site? site=null){
        var path=Executable(name);
        var before=Native.Choices().Where(s=>Owns(s,path)).ToArray();
        var foreground=Native.GetForegroundWindow();
        var existing=before.FirstOrDefault(s=>s.Handle==foreground)??(before.Length==1?before[0]:null);
        if(!valid())throw new UserNotice(InputFence.Interrupted);
        if(site!=null){
            var start=new ProcessStartInfo(path){UseShellExecute=false};
            start.ArgumentList.Add(site.Address.AbsoluteUri);
            ct.ThrowIfCancellationRequested();
            if(!valid())throw new UserNotice(InputFence.Interrupted);
            using var launched=Process.Start(start);
        }else if(existing!=null){
            Native.Check(existing);
            if(existing.Handle==foreground)return existing;
            if(!valid()||Native.WD_Raise(existing.Handle,existing.Pid)==0)throw new UserNotice("브라우저 전환 실패");
        }else{
            using var p=Process.Start(new ProcessStartInfo(path){UseShellExecute=false});
        }
        for(int i=0;i<40;i++){
            await Task.Delay(180,ct);
            var front=Native.Inspect(Native.GetForegroundWindow(),out _);
            if(front!=null&&Owns(front,path))return front;
            if(!valid())throw new UserNotice(InputFence.Interrupted);
            if(i<4)continue;
            var added=Native.Choices().Where(s=>before.All(b=>b.Handle!=s.Handle)&&Owns(s,path)).Take(2).ToArray();
            if(added.Length==1)return added[0];
        }
        throw new UserNotice("브라우저를 요청했지만 표시된 창을 특정하지 못했습니다.");
    }
}
