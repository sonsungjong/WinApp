#if GOAL_TABLE_TESTS
using WinWPF.Services.Voice;
namespace WinWPF.Tests;
internal static class TableProof
{
    [STAThread] public static int Main(){
        try { Run().GetAwaiter().GetResult(); return 0; }
        catch(Exception e){Console.WriteLine($"{e.GetType().Name} {e.Message}\n{e.StackTrace}");return 1;}
    }
    static async Task Run(){
        static void Check(bool b,string label){if(!b)throw new Exception(label);Console.WriteLine("PASS "+label);}
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct=timeout.Token;
        using var tool=new WorkTools(true);
        string[] headers=["번호","제목","내용","요청일","일정","비고"];
        string[][] rows=Enumerable.Range(1,27).Select(i=>new[]{i.ToString("000"),"안내","시험 "+Guid.NewGuid().ToString("N")[..10]+"\n본문","2026-12-21",i%2==1?"":"오전 9시","=2+2"}).ToArray();
        var result=await tool.ExportGoalTable(headers,rows,()=>true,ct);
        Check(result.Contains("27행")&&result.Contains("6열")&&!result.Contains(rows[0][2]),"27x6 readback and content-free receipt");
        async Task<string> Read(string address){
            var reply=await tool.Run(new Reply("",Action:"documentRead",Target:"doc1",Name:address),()=>true,ct);
            using var json=JsonDocument.Parse(reply);
            return json.RootElement.GetProperty("content").GetString()!;
        }
        Check(await Read("A2")=="001"&&await Read("F28")=="=2+2"&&await Read("C28")==rows[^1][2],"leading zeros, literal formula, final multiline cell");
        Check(await Read("C1")==headers[2]&&await Read("C2")==rows[0][2]&&await Read("E2")=="","header, first row, empty field");
        object[,] sample={{"x","y"},{"a","b"}};
        Check(!WorkTools.MatchesTable(sample,new object[,]{{"a","b"},{"x","y"}})&&!WorkTools.MatchesTable(sample,new object[,]{{"x","y"}}),"wrong order or missing row");
        try{await tool.ExportGoalTable(headers,[["x"]],()=>true,ct);throw new Exception("short row");}catch(UserNotice){Check(true,"mismatched dimensions not exported");}
        try{await tool.ExportGoalTable(headers,rows,()=>false,ct);throw new Exception("input");}catch(UserNotice){Check(true,"user intervention");}
        try{await tool.ExportGoalTable(headers,rows,()=>true,new CancellationToken(true));throw new Exception("cancel");}catch(OperationCanceledException){Check(true,"cancellation");}
    }
}
#endif
