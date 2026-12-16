namespace WinWPF.ViewModels;
internal sealed partial class MainViewModel
{
    static readonly string LogDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WinWPF","Diagnostics");
    static readonly object fileGate=new();
    internal Timing? LastTiming{get;private set;}
    Task writer=Task.CompletedTask;
    internal static void AppendTiming(string dir,Timing trace){
        var line=trace.Json()+Environment.NewLine;
        lock(fileGate){
            Directory.CreateDirectory(dir);
            var f=new FileInfo(Path.Combine(dir,"timing.jsonl"));
            if(f.Exists&&f.Length>=5*1024*1024)File.Move(f.FullName,Path.Combine(dir,"timing.previous.jsonl"),true);
            File.AppendAllText(f.FullName,line,new UTF8Encoding(false));
        }
    }
    void UpdateTiming(Timing trace,bool finished){
        if(!finished){LastTiming=trace;return;}
        if(testChannel!=null)return;
        writer=writer.ContinueWith(_=>{
            try{AppendTiming(LogDir,trace);}
            catch(Exception){Trace.TraceWarning("WinWPF timing log write failed.");}
        },TaskScheduler.Default);
    }
}
