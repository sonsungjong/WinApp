using System.Text.RegularExpressions;
using System.Windows.Threading;
namespace WinWPF.Services;

internal sealed record FilePick(nint Explorer,string Path,long Length,long Modified,long Created){
    internal string Name=>System.IO.Path.GetFileName(Path);
}
internal sealed partial class WorkTools
{
    [DllImport("WinDXDLL.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int WD_RecycleFile(string path,Native.Permission valid);

    internal static string NewText(string folder,string? label,string? body,Func<bool> valid){
        var directory=Folder(folder);
        var name=string.IsNullOrWhiteSpace(label)?"메모-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"):label.Trim();
        if(name.Length>140||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           name!=Path.GetFileName(name)||name.EndsWith('.')||
           Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase))
            throw new UserNotice("잘못된 파일 이름입니다.");
        if(!name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))name+=".txt";
        var path=Path.Combine(directory,name);
        if(body==null||body.Length>16000||body.Contains('\0'))throw new UserNotice("텍스트 내용을 확인할 수 없습니다.");
        var data=new UTF8Encoding(false,true).GetBytes(body);
        if(!valid())throw new UserNotice(InputFence.Interrupted);
        try{
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            file.Write(data);file.Flush(true);file.Position=0;
            var verify=new byte[data.Length];file.ReadExactly(verify);
            if(!data.AsSpan().SequenceEqual(verify))throw new UserNotice("저장된 내용을 확인하지 못했습니다.");
        }catch(IOException e)when((e.HResult&0xffff) is 80 or 183){
            throw new UserNotice("같은 이름의 파일이 있어 덮어쓰지 않았습니다.");
        }
        return $"새 텍스트 파일 저장 및 내용 검증 완료: {path}";
    }

    // This is a safety condition, not a planner: neither the desktop image nor
    // an unsolicited model action can grant permission to remove a file.
    internal static bool ExplicitRemoval(string instruction){
        var s=Regex.Replace(instruction.ToLowerInvariant(),@"\s+","").TrimEnd('.','!','。');
        return s.Length is >0 and <=160&&!Regex.IsMatch(s,@"하지마|하지말|말고|지마|지말|취소|안돼|않|방법|어떻게|뭐|왜|영구|[?？]|don't|never|not|howto|permanent") &&
            Regex.IsMatch(s,@"(삭제(해|하라고|해달라고|해줘|해주세요|해봐|해줘요|해라)?|지워(줘|주세요|달라고|봐|줘요)?|휴지통(으로|에)(보내|넣어|옮겨)(줘|주세요)?|^(delete|trash|recycle)(the)?(selected)?(file|it|this))$");
    }
    internal static FilePick? Describe(nint hwnd,string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path[2..].Contains(':')||
           new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)return null;
        var f=new FileInfo(path);
        if(!f.Exists||(f.Attributes&(FileAttributes.Hidden|FileAttributes.Directory|FileAttributes.ReparsePoint|
          FileAttributes.System|FileAttributes.ReadOnly))!=0)return null;
        return new(hwnd,f.FullName,f.Length,f.LastWriteTimeUtc.Ticks,f.CreationTimeUtc.Ticks);
    }
    static FilePick? InspectSelection(){
        var h=Native.GetForegroundWindow();
        var win=Native.Inspect(h,out _);
        if(win==null)return null;
        using var owner=Process.GetProcessById((int)win.Pid);
        if(!owner.ProcessName.Equals("explorer",StringComparison.OrdinalIgnoreCase))return null;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
        dynamic windows=shell.Windows();
        FilePick? one=null;
        try{
            for(int i=0;i<windows.Count;i++){
                dynamic w=windows.Item(i);
                if(w==null)continue;
                try{
                    if((long)w.HWND!=h.ToInt64())continue;
                    dynamic doc=w.Document;
                    dynamic selected=doc.SelectedItems();
                    try{
                        if(one!=null||selected.Count!=1)return null;
                        dynamic item=selected.Item(0);
                        try{
                            if(!(bool)item.IsFileSystem||(bool)item.IsFolder)return null;
                            one=Describe(h,(string)item.Path);
                        }finally{Drop(item);}
                    }finally{Drop(selected);Drop(doc);}
                }finally{Drop(w);}
            }
        }finally{Drop(windows);Drop(shell);}
        return one;
    }
    internal async Task<FilePick?> Selection(CancellationToken ct){
        var sta=await ready.Task.WaitAsync(ct);
        return await sta.InvokeAsync(InspectSelection,DispatcherPriority.Normal,ct).Task;
    }
    internal async Task<string> Recycle(FilePick snapshot,string name,Func<bool> valid,CancellationToken ct){
        var sta=await ready.Task.WaitAsync(ct);
        return await sta.InvokeAsync(()=>{
            if(!name.Equals(snapshot.Name,StringComparison.OrdinalIgnoreCase)||!valid()||
               InspectSelection()!=snapshot)throw new UserNotice("선택이 바뀌어 삭제하지 않았습니다.");
            return RecycleCore(snapshot,()=>valid()&&Native.GetForegroundWindow()==snapshot.Explorer);
        },DispatcherPriority.Normal,ct).Task;
    }
    internal static string RecycleCore(FilePick f,Func<bool> valid){
        if(!valid()||Describe(f.Explorer,f.Path)!=f||
           WD_RecycleFile(f.Path,()=>valid()?1:0)!=0||File.Exists(f.Path))
            throw new UserNotice("휴지통 이동을 확인하지 못했습니다. 재시도하지 않았습니다.");
        return $"휴지통으로 이동했습니다: {f.Name}";
    }
}
