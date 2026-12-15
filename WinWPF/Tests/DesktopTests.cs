using WinWPF.Services.Voice;
using Screen=System.Windows.Forms.Screen;
namespace WinWPF.Tests;
internal static partial class Integration
{
    [DllImport("user32.dll")] static extern bool IsZoomed(nint h);
    static async Task DesktopExercise(){
        var path=BrowserLauncher.Executable("default");
        Check(File.Exists(path),"HTTPS association: "+Path.GetFileName(path));
        Check(WorkTools.ExplicitRemoval("삭제하라고")&&WorkTools.ExplicitRemoval("이 파일 지워줘")
            &&!WorkTools.ExplicitRemoval("삭제하지 마")&&!WorkTools.ExplicitRemoval("삭제 방법 알려줘")
            &&!WorkTools.ExplicitRemoval("설명해 줘"),"explicit current intent only");
        var dir=Path.Combine(VoiceEngine.Project,"obj");
        string label="wpf-test-"+Guid.NewGuid().ToString("N")+".txt";
        var file=Path.Combine(dir,label);
        string expected="한글 test "+DateTime.Now.Ticks;
        WorkTools.NewText(dir,label,expected,()=>true);
        Check(File.ReadAllText(file)==expected,"UTF8 text file verified");
        try{WorkTools.NewText(dir,label,"overwrite",()=>true);throw new Exception("overwrote fixture");}
        catch(UserNotice){Check(File.ReadAllText(file)==expected,"no overwrite");}
        var pick=WorkTools.Describe(0,file)!;
        try{WorkTools.RecycleCore(pick with{Length=pick.Length+1},()=>true);throw new Exception("stale");}
        catch(UserNotice){Check(File.Exists(file),"changed file protected");}
        WorkTools.RecycleCore(pick,()=>true);
        await Task.Delay(400);
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
        dynamic bin=shell.NameSpace(10);
        dynamic entries=bin.Items();
        bool seen=false;
        for(int n=0;n<(int)entries.Count;n++){
            dynamic item=entries.Item(n);
            string display=(string)item.Name;
            if(display==label||display==Path.GetFileNameWithoutExtension(label)){seen=true;break;}
        }
        Check(!File.Exists(file)&&seen,"only generated test file in Windows Recycle Bin");
        using var child=Launch("--fixture");
        try{
            var line=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if(!long.TryParse(line,out long h)||h==0)throw new Exception("no fixture HWND");
            var s=Native.Inspect((nint)h,out _);
            if(s==null||s.Pid!=child.Id||s.Title!=Title)throw new Exception("fixture identity");
            bool Verified()=>!child.HasExited&&Native.Inspect(s.Handle,out _)==s;
            var map=new WindowMap();
            string id=map.Track(s);
            Check(map.Target(id)==s&&map.Target("last")==s,"stable window reference");
            async Task Move(string where){
                var result=await Task.Run(()=>WindowMap.Move(s,where,Verified));
                Check(Screen.FromHandle(s.Handle).DeviceName==WindowMap.Destination(where).DeviceName,where+" "+result);
            }
            await Move("left");
            await Move("center");
            await Move("right");
            if(!Verified()||Native.WD_Window(s.Handle,s.Pid,2)==0)throw new Exception("maximize failed");
            await Task.Delay(480);
            Check(IsZoomed(s.Handle),"fixture maximized");
            await Move("center");
            Check(IsZoomed(s.Handle),"still maximized on center display");
            try{WindowMap.Move(s,"right",()=>false);throw new Exception("cancel failed");}
            catch(UserNotice){Check(Screen.FromHandle(s.Handle).DeviceName==WindowMap.Destination("center").DeviceName,"cancelled move stays centered");}
        }finally{
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(800))child.Kill();}
        }
    }
}
