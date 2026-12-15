using WinWPF.Services.Voice;
namespace WinWPF.Tests;
internal static partial class Integration
{
    static async Task SelectedExercise(){
        using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var quiet=InputFence.Take();
        await quiet.RequireQuiet(ct.Token);
        var dir=Directory.CreateDirectory(Path.Combine(VoiceEngine.Project,"obj","Pick-"+Guid.NewGuid().ToString("N"))).FullName;
        string file="selection-"+Guid.NewGuid().ToString("N")+".txt";
        string path=Path.Combine(dir,file);
        WorkTools.NewText(dir,file,"isolated selection fixture",()=>quiet.Ready);
        using var tools=new WorkTools(true);
        var before=Native.Choices().Select(s=>s.Handle).ToHashSet();
        var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        if(!quiet.Ready)throw new Exception("input before launch");
        using var browser=Process.Start(new ProcessStartInfo(exe,"/select,\""+path+"\""){UseShellExecute=false});
        FilePick? pick=null;
        for(int i=0;i<25;i++){
            await Task.Delay(220,ct.Token);
            pick=await tools.Selection(ct.Token);
            if(pick?.Path==path)break;
        }
        Check(pick?.Path==path,"one exact selected Explorer test file");
        var h=pick!.Explorer;
        var title=Native.Inspect(h,out _);
        if(title==null||before.Contains(h)||!title.Title.Contains(Path.GetFileName(dir)))
            throw new Exception("no new isolated explorer window");
        var lease=InputFence.Take();await lease.RequireQuiet(ct.Token);
        try{
            try{await tools.Recycle(pick,"other.txt",()=>lease.Ready,ct.Token);throw new Exception("mismatch");}
            catch(UserNotice){Check(File.Exists(path),"mismatched name not touched");}
            await tools.Recycle(pick,file,()=>lease.Ready,ct.Token);
            Check(!File.Exists(path),"real Explorer selection transferred");
        }finally{
            if(lease.Unchanged&&Native.Inspect(h,out _)==title&&Native.GetForegroundWindow()==h){
                dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
                foreach(dynamic w in shell.Windows()){
                    if((long)w.HWND==h.ToInt64()&&string.Equals((string)w.Document.Folder.Self.Path,dir,StringComparison.OrdinalIgnoreCase)){w.Quit();break;}
                }
            }
            if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir,false);
        }
    }
}
