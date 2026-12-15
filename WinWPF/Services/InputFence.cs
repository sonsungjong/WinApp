namespace WinWPF.Services;

// Per instruction, never a stream of keys. Even a completed press while the
// model was thinking invalidates this command. No background retry.
internal readonly record struct InputFence(uint Tick,int X,int Y,bool Available)
{
    internal const string Interrupted="직접 조작이 감지되어 AI 동작을 취소했습니다. 새로 지시해 주세요.";
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size,Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput data);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("WinDXDLL.dll")] static extern int WD_Idle();
    [DllImport("WinDXDLL.dll")] internal static extern uint WD_LastBatch();
    internal InputFence After(uint prior){
        uint own=WD_LastBatch();
        var observed=Take();
        if(own==prior&&observed==this)return this;
        if(own!=prior&&own!=0&&observed.Available&&observed.Tick==own)return observed;
        throw new UserNotice(Interrupted);
    }
    internal static InputFence Take(){
        var last=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};
        if(!GetLastInputInfo(ref last)||!GetCursorPos(out var p))return default;
        return new(last.Time,p.X,p.Y,true);
    }
    internal bool Unchanged=>Available && Take()==this;
    internal uint Age=>unchecked((uint)Environment.TickCount-Tick);
    internal bool Ready=>Unchanged&&Age>=600&&WD_Idle()!=0;
    internal async Task RequireQuiet(CancellationToken token){
        if(!Unchanged)throw new UserNotice(Interrupted);
        var age=Age;
        if(age<600)await Task.Delay(620-(int)age,token);
        token.ThrowIfCancellationRequested();
        if(!Ready)throw new UserNotice(Interrupted);
    }
}
