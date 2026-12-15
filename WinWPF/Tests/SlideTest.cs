namespace WinWPF.Tests;
internal static partial class Integration
{
    static async Task VisualExercise(){
        var lease=InputFence.Take();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(115));
        var ct=timeout.Token;
        await lease.RequireQuiet(ct);
        Console.WriteLine("fixture: starting temporary presentation");
        dynamic pp=Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application",true)!)!;
        dynamic doc=pp.Presentations.Add(-1);
        string testName=(string)doc.Name,tag=Path.GetFileNameWithoutExtension(testName);
        string marker="VisualFixture"+Guid.NewGuid().ToString("N");
        var rand=Random.Shared.Next(10,99);
        string old="변경 대상",replacement="분기계획"+rand;
        try{
            dynamic slide=doc.Slides.Add(1,12);
            dynamic box=slide.Shapes.AddTextbox(1,130f,180f,600f,82f);
            box.Name=marker;
            box.TextFrame.TextRange.Text=old;
            box.TextFrame.TextRange.Font.Size=42f;
            Console.WriteLine("fixture: generated unsaved slide");
            doc.Windows[1].Activate();
            await Task.Delay(950,ct);
            var possible=Native.Choices().Where(s=>!s.Monitor&&Process.GetProcessById((int)s.Pid).ProcessName.Equals("POWERPNT",StringComparison.OrdinalIgnoreCase)).ToArray();
            bool ours=pp.Presentations.Count==1&&(string)pp.ActiveWindow.Presentation.Name==testName&&(string)box.Name==marker;
            Console.WriteLine($"fixture: {possible.Length} windows, active deck={ours}, title matches={possible.Count(s=>s.Title.Contains(tag))}");
            if(ours&&possible.Length==1&&possible[0].Title.Contains(tag)&&lease.Unchanged&&Native.GetForegroundWindow()!=possible[0].Handle){
                Native.WD_Raise(possible[0].Handle,possible[0].Pid);await Task.Delay(500,ct);
            }
            var target=Native.Inspect(Native.GetForegroundWindow(),out _);
            Console.WriteLine($"fixture: foreground owned={possible.Any(s=>s.Handle==target?.Handle)}");
            if(ours&&possible.Length==1&&testName.StartsWith("프레젠테이션"))
                Console.WriteLine("test title: "+possible[0].Title.Replace(" ","_")+" expected: "+testName.Replace(" ","_"));
            if(target==null||tag.Length==0||!target.Title.Contains(tag)||(string)pp.ActiveWindow.Presentation.Name!=testName||(string)box.Name!=marker)
                throw new Exception("no test deck in foreground; no screenshot or input");
            using var owner=Process.GetProcessById((int)target.Pid);
            if(!owner.ProcessName.Equals("POWERPNT",StringComparison.OrdinalIgnoreCase))throw new Exception("wrong fixture process");
            bool IsTest()=>!ct.IsCancellationRequested&&Native.Inspect(target.Handle,out _) is Source w&&w.Pid==target.Pid&&w.Title.Contains(tag);
            using var tools=new WorkTools();
            var start=InputFence.Take();await start.RequireQuiet(ct);
            Check(DesktopAgent.Instructions().Contains("## 이미 보이는 문구 수정"),"project guide loaded");
            var result=await VisualEdit.Run(target,old,replacement,tools,new CaptureService(),start,IsTest,
                ModelChoice.Default,false,"",Console.WriteLine,ct);
            Check(result.Contains(replacement)&&(string)box.TextFrame.TextRange.Text==replacement,"screen re-read and independent test-shape readback agree");
        }finally{
            if((string)doc.Name==testName&&doc.Slides.Count==1&&(string)doc.Slides[1].Shapes[1].Name==marker){
                doc.Saved=-1;doc.Close();
            }
        }
    }
}
