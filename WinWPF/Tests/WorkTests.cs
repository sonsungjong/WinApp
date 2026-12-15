using WinWPF.Services.Voice;

namespace WinWPF.Tests;
internal static partial class Integration
{
    static void FolderExercise(){
        var input=Environment.GetCommandLineArgs();
        var pos=Array.IndexOf(input,"--folder-check");
        var label=input[pos+1];
        var expected=Path.GetFullPath(input[pos+2]);
        Check(Directory.Exists(expected),"fixture target exists");
        foreach(var op in new[]{"openFolder","launchApp","openShortcut","doubleClickShortcut"}){
            Check(string.Equals(WorkTools.ResolveFolderAction(op,label),expected,StringComparison.OrdinalIgnoreCase),op+" resolves folder");
        }
        Check(string.Equals(WorkTools.Folder(@"Desktop\"+label+".lnk"),expected,StringComparison.OrdinalIgnoreCase),"Desktop link with extension");
        Check(string.Equals(WorkTools.Folder(expected),expected,StringComparison.OrdinalIgnoreCase),"direct folder path");
        Check(WorkTools.ResolveFolderAction("openShortcut","not-present-"+Guid.NewGuid().ToString("N"))==null,"no false folder fallback");
    }
    static async Task OfficeExercise(){
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(70));
        using var tools=new WorkTools(true);
        Task<string> Run(Reply q)=>tools.Run(q,()=>true,timeout.Token);
        Check(Directory.Exists(WorkTools.Folder("Documents"))&&Directory.Exists(WorkTools.Folder("Desktop")),"known folders");
        bool blocked=false;
        try{WorkTools.Folder(@"\\invalid\share");}catch(UserNotice){blocked=true;}
        Check(blocked,"remote path rejected");
        int i=0;
        foreach(string kind in new[]{"spreadsheet","slides","document"}){
            var result=await Run(new("",Action:"documentCreate",Name:kind));
            string id="doc"+(++i);
            Check(result.Contains(id),"created "+kind);
            string address=kind=="slides"?Random.Shared.Next(2,5).ToString():kind=="document"?"end":"F"+Random.Shared.Next(8,60);
            string test="기록 "+Guid.NewGuid().ToString("N")[..7];
            var response=await Run(new("",Action:"documentWrite",Target:id,Name:address,Value:test));
            var read=await Run(new("",Action:"documentRead",Target:id,Name:address));
            var parsed=JsonSerializer.Deserialize<JsonElement>(read);
            Check(parsed.GetProperty("content").GetString()!.Contains(test)&&response.Contains("\"verified\":true"),kind+" readback at "+address);
            if(kind=="spreadsheet"){
                blocked=false;
                try{await Run(new("",Action:"documentWrite",Target:id,Name:address,Value:"another"));}catch(UserNotice){blocked=true;}
                Check(blocked,"existing cell protected");
            }
        }
    }
    static async Task PlannerExercise(){
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(100));
        using var tools=new WorkTools(true);
        var frame=new Frame(1,DateTimeOffset.UtcNow,new Source(1,0,"Synthetic blank fixture"),
            BitmapSource.Create(480,250,96,96,PixelFormats.Bgra32,null,new byte[480*250*4],480*4),[]);
        frame.Image.Freeze();
        string value="Q"+Guid.NewGuid().ToString("N")[..6], cell="D"+Random.Shared.Next(12,84);
        string goal=$"새 스프레드시트를 하나 만들고 {cell} 위치에 딱 {value} 라는 관리 번호를 넣어 줘.";
        var log=new List<object>();
        for(int step=0;step<4;step++){
            var plan=await DesktopAgent.Infer(goal,frame,JsonSerializer.Serialize(log),null,timeout.Token);
            Console.WriteLine("model step: "+plan.Action+" "+plan.Target+" "+plan.Name);
            if(plan.Action=="none")break;
            if(plan.Action is not ("documentCreate" or "documentWrite" or "documentRead"))throw new Exception("unexpected fixture action");
            if(plan.Action=="documentCreate"&&plan.Name!="spreadsheet")throw new Exception("not a spreadsheet");
            var observation=await tools.Run(plan,()=>true,timeout.Token);
            log.Add(new{goal,plan.Action,plan.Target,plan.Name,plan.Value,result=observation});
        }
        var read=await tools.Run(new("",Action:"documentRead",Target:"doc1",Name:cell),()=>true,timeout.Token);
        Check(JsonSerializer.Deserialize<JsonElement>(read).GetProperty("content").GetString()==value,"model-driven random cell readback "+cell);
        var follow=await DesktopAgent.Infer("같은 문서에서 방금 쓴 값 오른쪽 칸에도 동일하게 적어 줘.",frame,JsonSerializer.Serialize(log),null,timeout.Token);
        Check(follow.Action=="documentWrite"&&follow.Target=="doc1"&&follow.Name=="E"+cell[1..]&&follow.Value==value,"follow-up uses previous document and cell");
        var written=await tools.Run(follow,()=>true,timeout.Token);
        Check(JsonSerializer.Deserialize<JsonElement>(written).GetProperty("verified").GetBoolean(),"follow-up content verified");
    }
}
