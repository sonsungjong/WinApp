namespace WinWPF.Services;

// Per instruction, never a stream of keys. Even a completed press while the
// model was thinking invalidates this command. No background retry.
internal readonly record struct InputFence(uint Tick,int X,int Y,bool Available)
{
    internal const string Interrupted="직접 조작이 감지되어 AI 동작을 취소했습니다. 새로 지시해 주세요.";
    internal const string Unavailable="Windows에서 입력 상태를 읽을 수 없습니다. 원격 데스크톱 사용 중이면 창을 복원하고 잠금을 확인해 주세요.";
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size,Time; }
    [DllImport("user32.dll",SetLastError=true)] static extern bool GetLastInputInfo(ref LastInput data);
    [DllImport("user32.dll",SetLastError=true)] static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("WinDXDLL.dll")] static extern int WD_Idle();
    [DllImport("WinDXDLL.dll")] internal static extern uint WD_LastBatch();
    internal InputFence After(uint prior){
        uint own=WD_LastBatch();
        var observed=Take();
        if(!Available||!observed.Available)throw new UserNotice(Unavailable);
        if(own==prior&&observed==this)return this;
        if(own!=prior&&own!=0&&observed.Available&&observed.Tick==own)return observed;
        Timing.Note("동작 후 입력 상태 불일치");
        throw new UserNotice(Interrupted);
    }
    internal static InputFence Take(){
        var last=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};
        if(!GetLastInputInfo(ref last)){Timing.Note("GetLastInputInfo 오류 "+Marshal.GetLastWin32Error());return default;}
        if(!GetCursorPos(out var p)){Timing.Note("GetCursorPos 오류 "+Marshal.GetLastWin32Error());return default;}
        return new(last.Time,p.X,p.Y,true);
    }
    bool SameInput(InputFence now){
        if(Available&&this==now)return true;
        Timing.Note(!Available||!now.Available?"입력 상태 조회 실패":X!=now.X||Y!=now.Y?"커서 이동":"마지막 입력 시각 변경");
        return false;
    }
    internal bool Unchanged=>SameInput(Take());
    internal void RequireUnchanged(){
        if(!Available)throw new UserNotice(Unavailable);
        var now=Take();
        if(!SameInput(now))throw new UserNotice(Available&&now.Available?Interrupted:Unavailable);
    }
    internal uint Age=>unchecked((uint)Environment.TickCount-Tick);
    internal bool Ready{
        get{
            if(!Unchanged)return false;
            if(Age<600){Timing.Note("입력 안정 시간 미달");return false;}
            if(WD_Idle()!=0)return true;
            Timing.Note("키 또는 버튼 눌림");return false;
        }
    }
    internal async Task RequireQuiet(CancellationToken token){
        RequireUnchanged();
        var age=Age;
        if(age<600)await Task.Delay(620-(int)age,token);
        token.ThrowIfCancellationRequested();
        if(!Ready){RequireUnchanged();throw new UserNotice(Interrupted);}
    }
}
