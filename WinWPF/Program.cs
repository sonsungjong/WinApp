using System.Security;
namespace WinWPF;
internal static class Program
{
    [STAThread]
    public static int Main(string[] args){
        try{
            if(args.Length>0)Console.OutputEncoding=new UTF8Encoding(false);
            if(args.Length>0){
                if(args[0]=="--goal-offline-test")return Tests.Integration.GoalOffline();
                if(args[0]=="--goal-prompt"&&args.Length==2)return Tests.Integration.GoalPrompt(args[1]);
                if(args[0]=="--goal-parse")return Tests.Integration.GoalParse();
                if(args[0]=="--offline-test")return Tests.Integration.Offline();
                if(args[0]=="--visual-offline-test")return Tests.Integration.VisualOffline();
                if(args[0]=="--qwen-test"){Tests.QwenTest.Run().GetAwaiter().GetResult();return 0;}
                if(args[0]=="--voice-test"){Tests.VoiceTest.Check().GetAwaiter().GetResult();return 0;}
                if(args[0]=="--fixture")return Tests.Integration.Fixture();
                if(args[0]=="--self-test")return Tests.Integration.Run();
                if(args[0]=="--request"){
                    string input=args.Length==1?Console.In.ReadLine()??"":Encoding.UTF8.GetString(Convert.FromBase64String(args[1]));
                    if(input.Length>16384)throw new InvalidDataException();
                    string? test=args.Length==3?"WinWPF.Test."+Guid.ParseExact(args[2],"N").ToString("N"):null;
                    var output=LocalBridge.Send(input,test).GetAwaiter().GetResult();
                    Console.WriteLine(output);return 0;
                }
                if(args[0]=="--status"){
                    Console.WriteLine(LocalBridge.Send("{\"op\":\"status\"}").GetAwaiter().GetResult());return 0;
                }
                return 2;
            }
            var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
            return app.Run(new MainWindow(new MainViewModel()));
        }catch(Exception e){
            if(args.Length>0){Console.WriteLine(JsonSerializer.Serialize(new{ok=false,error=e.GetType().Name,hint="WinWPF에서 공유를 시작하세요."}));return 1;}
            MessageBox.Show($"화면 제어를 시작할 수 없습니다. {e.Message}","WinWPF");return 1;
        }
    }
}
