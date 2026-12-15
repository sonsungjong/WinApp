using System.Text.RegularExpressions;
using System.Windows.Threading;
using WinWPF.Services.Voice;
namespace WinWPF.Services;

// A single apartment owns the COM objects for one share. No application or
// user document is closed when the user stops sharing.
internal sealed partial class WorkTools:IDisposable
{
    readonly TaskCompletionSource<Dispatcher> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly bool fixture;
    internal WorkTools(bool fixture=false){
        this.fixture=fixture;
        var thread=new Thread(()=>{
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }){IsBackground=true,Name="WinWPF desktop tools"};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
    }
    internal async Task<string> Run(Reply plan,Func<bool> valid,CancellationToken ct){
        var ui=await ready.Task.WaitAsync(ct);
        return await ui.InvokeAsync(()=>{
            void Check(){ct.ThrowIfCancellationRequested();if(!valid())throw new UserNotice(InputFence.Interrupted);}
            Check();
            try{
                return plan.Action switch {
                    "launchApp"=>LaunchApp(plan.Name??"",Check),
                    "documentCreate"=>Create(plan.Name??"",Check),
                    "documentWrite" or "documentRead"=>Access(plan,Check),
                    _=>throw new UserNotice("알 수 없는 도구입니다.")
                };
            }catch(COMException e){throw new UserNotice($"Windows 작업을 확인하지 못했습니다 (0x{e.HResult:X8}).");}
        },DispatcherPriority.Normal,ct).Task;
    }
    public void Dispose(){
        if(fixture&&ready.Task.IsCompletedSuccessfully){
            ready.Task.Result.Invoke(()=>{foreach(var d in docs.Values)d.Release(true);docs.Clear();Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);});
            return;
        }
        _=ready.Task.ContinueWith(t=>t.Result.BeginInvoke(new Action(()=>{
            foreach(var doc in docs.Values)doc.Release(fixture);
            docs.Clear();Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        })),TaskScheduler.Default);
    }
    static void Drop(object? o){if(o!=null&&Marshal.IsComObject(o))Marshal.ReleaseComObject(o);}
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(in Guid id,uint flags,nint user,out nint path);
    static string Downloads(){
        var id=new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if(SHGetKnownFolderPath(id,0,0,out var p)!=0)return "";
        try{return Marshal.PtrToStringUni(p)??"";}finally{Marshal.FreeCoTaskMem(p);}
    }
    internal static string Folder(string name){
        if(string.IsNullOrWhiteSpace(name)||name.Length>512||name.Any(char.IsControl))throw new UserNotice("폴더 이름이 없습니다.");
        var dirs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            ["Desktop"]=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            ["Downloads"]=Downloads(),["Documents"]=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            ["Pictures"]=Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            ["Videos"]=Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            ["Music"]=Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            ["Home"]=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        string path=name.Trim().Replace('/','\\');
        var desktop=DesktopFolder(path);
        if(desktop!=null)path=desktop;
        if(!Path.IsPathFullyQualified(path)){
            var parts=path.Split('\\',2);
            if(parts.Any(x=>x is "." or ".."||x.Contains(':'))||path.StartsWith('\\'))throw new UserNotice("로컬 폴더만 열 수 있습니다.");
            if(dirs.TryGetValue(parts[0],out var known)&&known.Length>0)
                path=parts.Length==1?known:Path.Combine(known,parts[1]);
            else{
                var found=dirs.Values.Where(p=>p!="").Select(p=>Path.Combine(p,path)).Where(Directory.Exists)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                if(found.Length!=1)throw new UserNotice("같은 이름의 폴더가 여럿이거나 찾을 수 없습니다.");
                path=found[0];
            }
        }
        if(Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\")&&!Directory.Exists(path)){
            var folder=FolderLink(path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?path:path+".lnk");
            if(folder!=null)path=folder;
        }
        if(!Regex.IsMatch(path,@"^[a-zA-Z]:\\")||path[2..].Contains(':')||path.Split('\\').Contains("..")||
          new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom)||!Directory.Exists(path))
            throw new UserNotice("존재하는 로컬 폴더가 아닙니다.");
        return Path.GetFullPath(path);
    }
    static string LaunchApp(string label,Action check){
        static string Key(string name)=>Regex.Replace(name.ToLowerInvariant(),@"\s+","");
        if(label.Length is <1 or >100||label.Any(char.IsControl)||
           Regex.IsMatch(Key(label),@"cmd|powershell|terminal|터미널|명령프롬프트|regedit|script|uninstall|설치|제거|registry|레지스트리"))
            throw new UserNotice("일반 등록 앱 이름만 사용할 수 있습니다.");
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
        dynamic folder=shell.NameSpace("shell:AppsFolder");
        dynamic items=folder.Items();
        object? selected=null;
        try{
            for(int i=0;i<(int)items.Count;i++){
                dynamic item=items.Item(i);
                if(item==null)continue;
                if(Key((string)item.Name)!=Key(label)){Drop(item);continue;}
                if(selected!=null){Drop(item);throw new UserNotice("앱 이름이 중복됩니다. 정확한 바로가기를 사용하세요.");}
                selected=item;
            }
            if(selected==null)throw new UserNotice($"시작 메뉴에서 「{label}」 앱을 찾지 못했습니다.");
            check();((dynamic)selected).InvokeVerb();
            return $"「{label}」 실행을 요청했습니다.";
        }finally{Drop(selected);Drop(items);Drop(folder);Drop(shell);}
    }
}
