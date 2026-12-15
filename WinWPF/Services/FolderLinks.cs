using System.Windows.Threading;
namespace WinWPF.Services;

internal sealed partial class WorkTools
{
    // The planner sees a label, not the file type. Identify the destination
    // before dispatch, regardless of whether it guessed app, folder or shortcut.
    static string? FolderLink(string file){
        if(!File.Exists(file)||!file.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))return null;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        try{
            dynamic link=shell.CreateShortcut(file);
            try{
                string path=link.TargetPath;
                if(Path.GetFileName(path).Equals("explorer.exe",StringComparison.OrdinalIgnoreCase)){
                    // Only the folder path is used; never pass the command line to a shell.
                    path=((string)link.Arguments).Trim().Trim('"');
                }
                if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!Directory.Exists(path))return null;
                return Path.GetFullPath(path);
            }finally{Drop(link);}
        }finally{Drop(shell);}
    }
    internal static string? DesktopFolder(string label){
        label=label.Trim();
        if(label.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))label=label[..^4];
        if(label.Length is 0 or >250||label.IndexOfAny(Path.GetInvalidFileNameChars())>=0||label is "." or "..")return null;
        var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)};
        var results=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)){
            var path=Path.Combine(root,label);
            if(Directory.Exists(path))results.Add(Path.GetFullPath(path));
            var folder=FolderLink(path+".lnk");
            if(folder!=null)results.Add(folder);
        }
        if(results.Count>1)throw new UserNotice("바탕화면에 같은 이름의 다른 폴더가 여러 개 있습니다.");
        return results.SingleOrDefault();
    }
    internal static string? ResolveFolderAction(string op,string name){
        if(op is not ("openFolder" or "openShortcut" or "doubleClickShortcut" or "launchApp"))return null;
        if(op=="openFolder")return Folder(name);
        var label=name.Trim();
        var desktop=DesktopFolder(label);
        if(desktop!=null)return Folder(desktop);
        if(label.Length>0&&(Path.IsPathFullyQualified(label)||label.StartsWith("Desktop\\",StringComparison.OrdinalIgnoreCase)))
            return Folder(label);
        return null;
    }
    internal async Task<string?> TryFolder(string op,string name,Func<bool> valid,CancellationToken ct){
        var ui=await ready.Task.WaitAsync(ct);
        return await ui.InvokeAsync<string?>(()=>{
            var path=ResolveFolderAction(op,name);
            if(path==null)return null;
            ct.ThrowIfCancellationRequested();
            if(!valid())throw new UserNotice(InputFence.Interrupted);
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true,Verb="open"});
            return $"탐색기에 폴더 열기를 요청했습니다: {path}";
        },DispatcherPriority.Normal,ct).Task;
    }
}
