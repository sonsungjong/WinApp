using WinWPF.Services.Voice;
namespace WinWPF.Services;

internal static class DisplayActions
{
    internal static async Task<DisplayPin> Inspect(Frame seen, Source window, Reply p, Func<bool> valid, CancellationToken ct)
    {
        var selected = PhysicalDisplay.Resolve(seen.Layout, p.Display);
        if (!seen.Layout!.SequenceEqual(PhysicalDisplay.Layout()) ||
            Native.Inspect(window.Handle, out var bounds) != window || !selected.Intersects(bounds))
            throw new ScreenChanged();
        if (!valid()) throw new UserNotice(InputFence.Interrupted);
        if (Native.GetForegroundWindow() != window.Handle)
        {
            if (Native.WD_Raise(window.Handle, window.Pid) == 0)
                throw new UserNotice("대상 창을 앞으로 가져오지 못했습니다.");
            for (int i = 0; i < 12 && Native.GetForegroundWindow() != window.Handle; i++)
                await Task.Delay(100, ct);
            if (Native.GetForegroundWindow() != window.Handle)
                throw new UserNotice("앞쪽 창을 확인할 수 없습니다.");
        }
        if (!valid()) throw new UserNotice(InputFence.Interrupted);
        return DisplayPin.Pin(seen.Layout!, selected.Id, p.Target!, window);
    }

    internal static WebHit? Verify(VisualTurn turn, Reply p, DisplayPin pin)
    {
        pin.Check();
        if (turn.Site == null) return null;
        BrowserCheck.RequireOrigin(pin, turn.Site);
        var (x, y) = pin.Display.Map(p.X!.Value, p.Y!.Value);
        var hit = BrowserCheck.Hit(pin, x, y, p.Action!);
        turn.CheckHit(hit, pin.Token);
        return hit;
    }

    internal static async Task Click(VisualTurn turn, Reply p, Frame seen, CaptureService capture, LoginInfo? info,
        InputFence fence, Func<bool> granted, CancellationToken ct)
    {
        var pin = seen.Pin ?? throw new ScreenChanged();
        if (!pin.Matches(seen, p.Target, p.Display)) throw new ScreenChanged();
        string action = p.Action!;
        bool fill = action is "loginUser" or "loginPassword";
        bool Valid() => granted() && !ct.IsCancellationRequested && fence.Ready;
        var (x, y) = pin.Display.Map(p.X!.Value, p.Y!.Value);
        var window = pin.Window;
        var expected = Verify(turn, p, pin);
        if (action is "loginPassword" or "loginSubmit") BrowserCheck.CheckFilled(pin, turn, info!);
        if (Native.WD_Point(window.Handle, window.Pid, x, y, out var point) == 0) throw new ScreenChanged();
        Timing.Phase("모니터 클릭 직전 위치 재검사");
        var fresh = await capture.Capture(seen.Source, ct, pin);
        if (!DisplayPin.Unchanged(seen, fresh, x, y)) throw new ScreenChanged();
        // Stop all capture producers before the focus click. They only resume
        // after the field has a live mask, including on exceptions/cancellation.
        using var paused = fill ? await capture.Pause(ct) : null;
        if (expected != Verify(turn, p, pin) || Native.WD_Point(window.Handle, window.Pid, x, y, out var now) == 0 ||
            !now.Equals(point)) throw new ScreenChanged();
        if (!Valid()) throw new UserNotice(InputFence.Interrupted);
        bool Current()
        {
            try { return Valid() && pin.Current(); }
            catch (Exception) { return false; } // never unwind across the native callback
        }
        uint previous = InputFence.WD_LastBatch();
        if (fill) capture.Shield.Watch(window, expected!);
        if (Native.WD_Click(point, action == "doubleClickPoint" ? 2 : 1, null, () => Current() ? 1 : 0) == 0)
            throw new UserNotice("창 또는 클릭 위치가 변경되어 중단했습니다.");
        if (fill)
        {
            try
            {
                await Task.Delay(180, ct);
                fence = fence.After(previous);
                await fence.RequireQuiet(ct);
                Timing.Phase("주소 표시줄·입력 포커스 확인");
                SendLocal(pin, turn.Site!, expected!, info!, capture.Shield, Current);
            }
            catch (ScreenChanged) { throw new UserNotice("입력 중 창이 바뀌어 로그인 작업을 중단했습니다."); }
        }
        turn.Done(action, expected, pin.Token);
    }

    [DllImport("WinDXDLL.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int WD_Keys(nint hwnd, uint pid, nint focus, int command, string text, int length, Native.Permission valid);

    // Deliberately outside type/insertText, Reply and the general keyboard plan.
    // The local string is used synchronously for one native batch only.
    static void SendLocal(DisplayPin pin, Site site, WebHit field, LoginInfo info, LoginShield shield, Func<bool> valid)
    {
        var window = pin.Window;
        nint focus = Keyboard.VisualFocus(window);
        bool Ready()
        {
            try
            {
                if (!valid() || !BrowserCheck.Origin(pin, site)) return false;
                BrowserCheck.Focus(pin, field);
                return valid() && Keyboard.VisualFocus(window) == focus;
            }
            catch (Exception) { return false; }
        }
        if (!Ready()) throw new UserNotice("주소나 로그인 입력란의 포커스를 확인하지 못했습니다.");
        info.WithValue(site, field.Kind == "loginPassword", value =>
        {
            shield.Protect(window, field, value);
            if (!valid() || WD_Keys(window.Handle, window.Pid, focus, 0, value, value.Length, () => Ready() ? 1 : 0) == 0)
                throw new UserNotice("로그인 입력 대상이 바뀌었거나 입력이 중단됐습니다.");
        });
    }
}
