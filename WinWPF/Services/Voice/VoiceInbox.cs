namespace WinWPF.Services.Voice;

// Confined to the WPF dispatcher. Capture and transcription run in the worker, not here.
internal sealed class VoiceInbox(Func<string,CancellationToken,Task> run,Action<Exception> error,
    Action changed,CancellationToken lifetime)
{
    const int Limit=8;
    readonly Queue<(string Text,long At)> fifo=new();
    CancellationTokenSource? current;
    bool draining;
    internal int Waiting=>fifo.Count;
    internal bool Busy=>draining;
    internal bool Add(string text){
        if(lifetime.IsCancellationRequested||fifo.Count>=Limit)return false;
        fifo.Enqueue((text,Environment.TickCount64));changed();
        if(!draining)_=Drain();
        return true;
    }
    internal void Clear(){
        fifo.Clear();current?.Cancel();changed();
    }
    async Task Drain(){
        draining=true;
        try{
            while(!lifetime.IsCancellationRequested&&fifo.TryDequeue(out var next)){
                changed();
                if(Environment.TickCount64-next.At>120_000){
                    fifo.Clear();error(new UserNotice("오래 대기한 지시는 실행하지 않았습니다."));break;
                }
                using var token=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                current=token;
                try{await run(next.Text,token.Token);}
                catch(OperationCanceledException)when(token.IsCancellationRequested){}
                catch(Exception e){if(!token.IsCancellationRequested)error(e);}
                finally{current=null;}
            }
        }finally{draining=false;changed();}
    }
}
