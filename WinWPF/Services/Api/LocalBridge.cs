using System.IO.Pipes;
using System.Windows.Threading;
namespace WinWPF.Services.Api;

internal sealed class LocalBridge : IDisposable
{
    static readonly string Channel="WinWPF.UI.v1."+Process.GetCurrentProcess().SessionId;
    internal static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){MaxDepth=12};
    readonly CancellationTokenSource cancel=new();
    readonly Func<Request,CancellationToken,Task<object>> dispatch;
    readonly Dispatcher ui;
    readonly string name;
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(nint pipe,out uint pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(nint pipe,out uint pid);
    static bool Peer(PipeStream pipe,bool server){
        var h=pipe.SafePipeHandle.DangerousGetHandle();
        uint id;
        if(!(server?GetNamedPipeClientProcessId(h,out id):GetNamedPipeServerProcessId(h,out id)))return false;
        using var peer=Process.GetProcessById((int)id);
        using var self=Process.GetCurrentProcess();
        return peer.SessionId==self.SessionId && peer.MainModule?.FileName is string path &&
            string.Equals(path,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
    }
    public LocalBridge(Dispatcher dispatcher,Func<Request,CancellationToken,Task<object>> handle,string? testChannel=null){
        ui=dispatcher;dispatch=handle;name=testChannel??Channel;
        var first=Create();_ = Task.Run(()=>Listen(first,cancel.Token));
    }
    NamedPipeServerStream Create()=>new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
    static async Task<byte[]> Read(PipeStream p,int max,CancellationToken ct){
        var header=new byte[4];await p.ReadExactlyAsync(header,ct);
        int n=BitConverter.ToInt32(header);if(n<1||n>max)throw new InvalidDataException();
        byte[] data=new byte[n];await p.ReadExactlyAsync(data,ct);return data;
    }
    static async Task Write(PipeStream p,byte[] data,CancellationToken ct){
        await p.WriteAsync(BitConverter.GetBytes(data.Length),ct);await p.WriteAsync(data,ct);await p.FlushAsync(ct);
    }
    async Task Listen(NamedPipeServerStream server,CancellationToken ct){
        while(true){
            using(server){
                try{
                    await server.WaitForConnectionAsync(ct);
                    using var ttl=CancellationTokenSource.CreateLinkedTokenSource(ct);ttl.CancelAfter(15000);
                    var token=ttl.Token;
                    if(!Peer(server,true))throw new UnauthorizedAccessException();
                    object result;
                    try{
                        var req=JsonSerializer.Deserialize<Request>(await Read(server,16384,token),Json);
                        if(string.IsNullOrWhiteSpace(req?.Op))throw new UserNotice("명령을 확인하세요.");
                        var data=await ui.InvokeAsync(()=>dispatch(req,token),DispatcherPriority.Normal,token).Task.Unwrap().WaitAsync(token);
                        result=new {ok=true,data};
                    }catch(Exception e){result=new{ok=false,error=e is UserNotice?e.Message:"지원하지 않는 요청이거나 작업을 완료할 수 없습니다."};}
                    await Write(server,JsonSerializer.SerializeToUtf8Bytes(result,Json),token);
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or System.ComponentModel.Win32Exception){}
            }
            if(ct.IsCancellationRequested)return;
            try{server=Create();}catch{if(!ct.IsCancellationRequested)await ui.InvokeAsync(()=>{if(Application.Current?.MainWindow?.DataContext is MainViewModel vm)vm.End("로컬 연결이 끊겼습니다.");});return;}
        }
    }
    public static async Task<string> Send(string input,string? testChannel=null){
        using var ttl=new CancellationTokenSource(18000);var ct=ttl.Token;
        using var pipe=new NamedPipeClientStream(".",testChannel??Channel,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(2500,ct);
        if(!Peer(pipe,false))throw new UnauthorizedAccessException();
        await Write(pipe,Encoding.UTF8.GetBytes(input),ct);
        return Encoding.UTF8.GetString(await Read(pipe,12000000,ct));
    }
    public void Dispose(){cancel.Cancel();}
}
