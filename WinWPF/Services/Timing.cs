namespace WinWPF.Services;

// Durations on one monotonic clock, including queue time. Labels must never be user data.
internal sealed record SpeechCost(double EndSilenceMs,double SttQueueMs,double ModelWaitMs,double SttMs);
internal sealed class Timing(ModelChoice choice,int route,SpeechCost? speech,Action<Timing,bool>? notify=null)
{
    static readonly AsyncLocal<Timing?> slot=new();
    internal static Timing? Current=>slot.Value;
    internal static void Phase(string label,int step=0)=>Current?.Next(label,Stopwatch.GetTimestamp(),step);
    internal static long Now=>Stopwatch.GetTimestamp();
    internal static double Ms(long ticks)=>Math.Round(1000.0*ticks/Stopwatch.Frequency,4);
    internal readonly long Origin=Now;
    readonly DateTimeOffset utc=DateTimeOffset.UtcNow;
    readonly string id=Guid.NewGuid().ToString("N")[..12];
    readonly object sync=new();
    internal record Slice(int Step,string Stage,double StartMs,double Ms);
    readonly List<Slice> rows=new();
    readonly List<object> info=new();
    readonly List<(string Name,double At)> events=new();
    int number,calls;
    string label="지시 대기열",state="진행";
    long boundary;
    internal double? FirstClickMs {get;private set;}
    internal double? SendMs {get;private set;}
    internal double? TotalMs {get;private set;}
    internal string Id=>id;
    internal bool Started {get;private set;}
    void Next(string stage,long tick,int step=0){
        lock(sync){
            if(TotalMs!=null)return;
            long start=boundary==0?Origin:boundary;
            tick=Math.Max(start,tick);
            rows.Add(new(number,label,Ms(start-Origin),Ms(tick-start)));
            if(step>0)number=step;
            boundary=tick;label=stage;
        }
    }
    internal static void FrameInfo(Frame f){
        if(Current is not {} t)return;
        lock(t.sync)t.info.Add(new{step=t.number,seq=f.Seq,width=f.Image.PixelWidth,height=f.Image.PixelHeight,
            frameAgeMs=Math.Round((DateTimeOffset.UtcNow-f.At).TotalMilliseconds,2),captureMs=f.CaptureMs});
    }
    internal static void Model(int chars,int bytes){
        if(Current is not {} t)return;
        lock(t.sync)t.info.Add(new{step=t.number,call=++t.calls,promptChars=chars,jpegBytes=bytes});
    }
    internal static void Note(string eventName){
        if(Current is not {} t)return;
        lock(t.sync)if(t.TotalMs==null&&t.events.Count<128){
            double atMs=Ms(Now-t.Origin);
            t.info.Add(new{step=t.number,eventName,atMs});
            t.events.Add((eventName,atMs));
        }
    }
    internal void Click(long from,long to,long apiFrom,long apiTo,bool ok,string kind){
        lock(sync){
            if(TotalMs!=null)return;
            bool timed=apiFrom>=from&&apiTo>=apiFrom&&apiTo<=to;
            Next(kind,from);
            if(timed){Next("SendInput",apiFrom);Next("DLL 반환",apiTo);}
            if(!ok)Note("클릭 전송 실패");
            Next("입력 후 처리",to);
            if(ok&&FirstClickMs==null){
                FirstClickMs=Ms((timed?apiTo:to)-Origin);
                if(timed)SendMs=Ms(apiTo-apiFrom);
            }
            info.Add(new{step=number,kind,ok,callMs=Ms(to-from),endMs=Ms(to-Origin)});
        }
    }
    internal async Task Run(Func<Task> action,CancellationToken ct){
        var previous=slot.Value;slot.Value=this;Started=true;
        string result="완료";
        try{
            Phase("지시 준비");notify?.Invoke(this,false);
            await action();
            if(ct.IsCancellationRequested)result="취소";
        }catch(OperationCanceledException){result=ct.IsCancellationRequested?"취소":"시간 초과";throw;}
        catch(Exception e){
            result=e is UserNotice {Message:InputFence.Interrupted}?"사용자 개입":
                   e is UserNotice {Message:InputFence.Unavailable}?"입력 상태 조회 실패":"중단: "+e.GetType().Name;
            throw;
        }finally{slot.Value=previous;Finish(result);}
    }
    internal void Finish(string outcome){
        lock(sync){
            if(TotalMs!=null)return;
            Next("",Now);state=outcome;TotalMs=Ms(boundary-Origin);
        }
        notify?.Invoke(this,true);
    }
    internal string Summary(){
        lock(sync){
            string click=FirstClickMs is double c?$" · 첫 클릭 {c:N1} ms":"";
            return TotalMs is double total?$"{state} {total:N0} ms{click}":$"{label} · {Ms(Now-Origin):N0} ms";
        }
    }
    internal string Report(){
        lock(sync){
            var b=new StringBuilder();
            b.AppendLine($"{id} · {(speech==null?"텍스트":"음성")} · {state}");
            b.AppendLine(route==2?"대화 조회":$"{choice.Model} / {choice.Effort} · 호출 {calls}회"+(choice.Fast&&route==0?" · Fast 요청":""));
            if(speech!=null)b.AppendLine($"접수 전: 끝무음 {speech.EndSilenceMs:N0} · 인식 대기 {speech.SttQueueMs:N0} · 모델 준비 {speech.ModelWaitMs:N0} · STT {speech.SttMs:N0} ms");
            if(FirstClickMs!=null)b.AppendLine($"접수 → 첫 클릭 {FirstClickMs:N2} ms"+(SendMs==null?"":$" / SendInput {SendMs:N3} ms"));
            var longest=rows.MaxBy(r=>r.Ms);
            if(longest!=null)b.AppendLine($"최장: {longest.Stage} {longest.Ms:N1} ms");
            b.AppendLine("단계  시작(ms)   소요(ms)   구간");
            foreach(var r in rows)b.AppendLine($"{r.Step,2} {r.StartMs,9:F1} {r.Ms,10:F3}   {r.Stage}");
            if(TotalMs==null)b.AppendLine($"진행: {label} {Ms(Now-boundary):N0} ms");
            foreach(var marker in events)b.AppendLine($"  +{marker.At:F1} ms · {marker.Name}");
            return b.ToString();
        }
    }
    internal string Json(){
        lock(sync)return JsonSerializer.Serialize(new{schema=1,id,utc,source=speech==null?"text":"voice",speech,
            route,model=route==2?null:choice.Model,effort=route==2?null:choice.Effort,fastRequested=route==0&&choice.Fast,
            state,calls,FirstClickMs,SendMs,TotalMs,rows,info},Options);
    }
    static readonly JsonSerializerOptions Options=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
}
