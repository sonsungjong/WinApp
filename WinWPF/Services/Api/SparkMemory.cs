using System.Text.RegularExpressions;
namespace WinWPF.Services.Api;

internal sealed class SparkMemory(Func<ProcessStartInfo,byte[],CancellationToken,Task<(int ExitCode,byte[] Body)>> send)
{
    internal static readonly SparkMemory Shared=new(Exchange);
    const int Limit=3,MaxBytes=32768,MaxExcerpt=180;
    const string Search="/usr/bin/curl -q --silent --show-error --fail --max-time 2 --unix-socket /run/user/1000/spark-knowledge/api.sock -H Content-Type:application/json --data-binary @- http://localhost/v1/search";
    static readonly Regex Sensitive=new(
        @"비밀\s*(번호|키)|비번|암호|인증\s*(번호|코드)|보안\s*(코드|키)|개인\s*키|토큰|시크릿|카드\s*번호|주민\s*등록\s*번호|"+
        @"pass(word|wd|phrase|code)|secret|credential|authorization|bearer|token|(api|private|access)[\s_-]*(key|키)|"+
        @"(^|[^a-z])(pwd|pin|otp|cvv|cvc)([^a-z]|$)|verification\s*code|://[^/\s]+:[^/\s]+@|[A-Za-z0-9_+/=-]{24,}",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    volatile bool sshFailed;

    // Only these two fields are used. Never forward raw API objects to either planner.
    sealed record Hit(string? excerpt,double score);
    sealed record Response(Hit?[]? items);

    internal async Task<string[]> Lookup(string query,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(sshFailed||string.IsNullOrWhiteSpace(query)||query.Length>600||Sensitive.IsMatch(query))return [];
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Reserve the last half-second for terminating and reaping the SSH process.
        deadline.CancelAfter(TimeSpan.FromMilliseconds(2500));
        var token=deadline.Token;
        try{
            var request=JsonSerializer.SerializeToUtf8Bytes(new{query,limit=Limit,scopes=new[]{"user","global"}});
            var transfer=Task.Run(()=>send(Command(),request,token),token);
            var (code,body)=await transfer.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            // OpenSSH exits with 255 on login/connection failure. Do not keep attempting login.
            if(code==255)sshFailed=true;
            token.ThrowIfCancellationRequested();
            if(code!=0||body.Length>MaxBytes)return [];
            var response=JsonSerializer.Deserialize<Response>(body);
            if(response?.items==null)return [];
            return response.items.OfType<Hit>()
                .Where(h=>h.score>=0.62&&double.IsFinite(h.score)&&!string.IsNullOrWhiteSpace(h.excerpt)&&!Sensitive.IsMatch(h.excerpt))
                .OrderByDescending(h=>h.score).Select(h=>Shorten(h.excerpt!.Trim()))
                .Distinct().Take(Limit).ToArray();
        }catch(Exception){
            ct.ThrowIfCancellationRequested();
            return [];
        }
    }
    static string Shorten(string s)=>s.Length<=MaxExcerpt?s:s[..(char.IsHighSurrogate(s[MaxExcerpt-1])?MaxExcerpt-1:MaxExcerpt)];

    static ProcessStartInfo Command(){
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false)};
        foreach(var arg in new[]{"-T","-o","BatchMode=yes","-o","StrictHostKeyChecking=yes","-o","UpdateHostKeys=no",
            "-o","ClearAllForwardings=yes","-o","ConnectTimeout=2","-o","ConnectionAttempts=1","dgx-spark",Search})
            info.ArgumentList.Add(arg);
        return info;
    }
    static async Task<(int,byte[])> Exchange(ProcessStartInfo info,byte[] request,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var p=Process.Start(info)??throw new IOException();
        try{
            return await Transfer().WaitAsync(ct);
        }finally{
            if(!p.HasExited){
                try{p.Kill(entireProcessTree:true);}
                catch(Exception){if(!p.HasExited)p.Kill();}
                await p.WaitForExitAsync(CancellationToken.None);
            }
        }
        async Task<(int,byte[])> Transfer(){
            ct.ThrowIfCancellationRequested();
            var errors=p.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
            try{
                await p.StandardInput.BaseStream.WriteAsync(request,ct);
                p.StandardInput.Close();
            }catch(IOException){ /* SSH can reject login before consuming stdin. Check its exit code. */ }
            var bytes=new byte[MaxBytes+1];
            int count=await p.StandardOutput.BaseStream.ReadAtLeastAsync(bytes,bytes.Length,false,ct);
            if(count>MaxBytes)throw new InvalidDataException();
            await p.WaitForExitAsync(ct);
            await errors;
            return (p.ExitCode,bytes[..count]);
        }
    }
}
