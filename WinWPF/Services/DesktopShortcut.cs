using System.Text.RegularExpressions;
namespace WinWPF.Services;

// Do not translate model output into a path/command. Only existing local app
// shortcuts on the two Windows desktops can enter this path.
internal sealed record DesktopShortcut(string Name,string Link,string Exe,long Stamp)
{
    static readonly string[] Roots = new[]{
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
    }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    static string[] Links()=>Roots.SelectMany(p=>Directory.EnumerateFiles(p,"*.lnk",SearchOption.TopDirectoryOnly))
        .Where(p=>Path.GetExtension(p).Equals(".lnk",StringComparison.OrdinalIgnoreCase)).ToArray();
    internal static DesktopShortcut Resolve(string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>120||name.Any(char.IsControl))
            throw new UserNotice("바로가기 이름을 확인할 수 없습니다.");
        var files=Links().Where(x=>Path.GetFileNameWithoutExtension(x).Equals(name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if(files.Length!=1)throw new UserNotice("이름이 일치하는 바탕화면 바로가기가 하나가 아닙니다.");
        var file=new FileInfo(files[0]);
        if((file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Hidden))!=0)
            throw new UserNotice("이 바로가기는 지원하지 않습니다.");
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        try{
            dynamic shortcut=shell.CreateShortcut(file.FullName);
            try{
                string path=shortcut.TargetPath;
                string args=shortcut.Arguments;
                if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
                   !string.IsNullOrWhiteSpace(args)||!File.Exists(path)||new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed||
                   Regex.IsMatch(Path.GetFileNameWithoutExtension(path),@"^(cmd|powershell|pwsh|wscript|cscript|mshta|rundll32|regedit|regsvr32|wt|conhost|msiexec|wsl|pythonw?|node)$|unins|setup|install",RegexOptions.IgnoreCase))
                    throw new UserNotice("로컬 앱을 직접 여는 인수 없는 바로가기만 지원합니다.");
                return new(Path.GetFileNameWithoutExtension(file.Name),file.FullName,path,file.LastWriteTimeUtc.Ticks);
            }finally{Marshal.FinalReleaseComObject(shortcut);}
        }finally{Marshal.FinalReleaseComObject(shell);}
    }

    internal (nint Window,uint Pid) FindWindow(){
        (nint Window,uint Pid) found=default;
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe))){
            using(p){
                try{
                    if(p.MainWindowHandle==0 || !string.Equals(p.MainModule?.FileName,Exe,StringComparison.OrdinalIgnoreCase))continue;
                    if(p.MainWindowHandle==Native.GetForegroundWindow())return (p.MainWindowHandle,(uint)p.Id);
                    if(found.Window!=0)throw new UserNotice("대상 앱 창이 여러 개라 임의로 선택하지 않았습니다.");
                    found=(p.MainWindowHandle,(uint)p.Id);
                }catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
            }
        }
        return found;
    }
    internal async Task<string> Execute(bool forceClick,Func<bool> allowed,CancellationToken ct){
        void Check(){ct.ThrowIfCancellationRequested();if(!allowed())throw new UserNotice("제어가 중지되었습니다.");}
        Check();
        var previous=FindWindow();
        bool launch=forceClick||previous.Window==0;
        if(launch){
            if(Native.WD_Icon(Name,out var target)==0)
                throw new UserNotice($"「{Name}」 아이콘이 가려졌거나 위치가 불분명해 클릭하지 않았습니다.");
            if(Resolve(Name)!=this)throw new UserNotice("바로가기가 변경됐습니다.");
            Check();
            if(!forceClick && FindWindow().Window!=0)throw new UserNotice("실행 중인 창이 생겨 중복 클릭을 중단했습니다.");
            if(Native.WD_Click(target,2,Name,()=>allowed()&&!ct.IsCancellationRequested?1:0)==0)
                throw new UserNotice("클릭 직전 화면이나 입력 상태가 달라져 중단했습니다.");
        }else{
            Check();
            if(Native.WD_Raise(previous.Window,previous.Pid)==0)throw new UserNotice("기존 창을 복원할 수 없습니다.");
        }
        // A sent input is not proof of an opened app. Never repeat the click on timeout.
        for(int i=0;i<(launch?40:12);i++){
            await Task.Delay(200,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var seen=FindWindow();
            if(seen.Window==0||Native.Inspect(seen.Window,out _)?.Pid!=seen.Pid)continue;
            if(Native.GetForegroundWindow()==seen.Window)
                return launch?$"「{Name}」 바로가기를 더블클릭했고 창이 앞에 표시됐습니다.":$"실행 중이던 「{Name}」 창을 앞으로 가져왔습니다.";

        }
        return launch?$"「{Name}」 아이콘을 더블클릭했지만 창이 앞에 표시됐는지는 확인하지 못했습니다.":$"「{Name}」 창 복원을 요청했지만 맨 앞에 표시됐는지는 확인하지 못했습니다.";
    }
}
