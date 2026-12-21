namespace WinWPF.Services;

// All rectangles use exclusive physical right/bottom edges, including on mixed-DPI
// desktops. PerMonitorV2 is set in the application manifest. Never convert to DIPs.
internal sealed record PhysicalDisplay(string Id, Bounds Area, uint Dpi, bool Primary)
{
    internal int Width => Area.Right - Area.Left;
    internal int Height => Area.Bottom - Area.Top;
    internal bool Intersects(Bounds r) => r.Left < Area.Right && r.Right > Area.Left &&
        r.Top < Area.Bottom && r.Bottom > Area.Top;
    internal (int X, int Y) Map(double x, double y) => PointerPlan.Physical(Area, x, y);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        internal int Size;
        internal Bounds Monitor, Work;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device;
    }

    delegate bool MonitorProc(nint monitor, nint dc, nint rect, nint param);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc proc, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    internal static PhysicalDisplay[] Layout()
    {
        List<PhysicalDisplay> screens = [];
        bool Add(nint handle, nint dc, nint rect, nint param)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(handle, ref info) || GetDpiForMonitor(handle, 0, out var dpi, out _) != 0) return false;
            screens.Add(new(info.Device.Split('\\').Last(), info.Monitor, dpi, (info.Flags & 1) != 0));
            return true;
        }
        if (!EnumDisplayMonitors(0, 0, Add, 0) || screens.Count == 0) throw new ScreenChanged();
        return screens.OrderBy(s => s.Area.Left + s.Width / 2).ThenBy(s => s.Area.Top).ThenBy(s => s.Id).ToArray();
    }

    internal static PhysicalDisplay Resolve(PhysicalDisplay[]? layout, string? id) =>
        layout?.SingleOrDefault(s => s.Id == id) ?? throw new UserNotice("관측한 모니터를 찾을 수 없습니다.");
}

// A changed observation may be replaced, but its input is never replayed.
internal sealed class ScreenChanged() : Exception("화면이 바뀌어 다시 확인합니다.");

internal sealed record DisplayPin(PhysicalDisplay[] Layout, PhysicalDisplay Display, string Token, Source Window, Bounds Area)
{
    internal bool Current() => Native.GetForegroundWindow() == Window.Handle &&
        Native.Inspect(Window.Handle, out var r) == Window && r.Equals(Area) &&
        Layout.SequenceEqual(PhysicalDisplay.Layout());

    internal void Check()
    {
        if (!Current()) throw new ScreenChanged();
    }

    internal static DisplayPin Pin(PhysicalDisplay[] layout, string display, string token, Source window)
    {
        var selected = PhysicalDisplay.Resolve(layout, display);
        if (Native.Inspect(window.Handle, out var area) != window || !selected.Intersects(area))
            throw new ScreenChanged();
        var pin = new DisplayPin(layout, selected, token, window, area);
        pin.Check();
        return pin;
    }

    internal bool Matches(Frame frame, string? target, string? display) =>
        frame.Pin == this && Token == target && Display.Id == display && frame.Source.Monitor &&
        frame.Image.PixelWidth == Display.Width && frame.Image.PixelHeight == Display.Height &&
        frame.Layout != null && Layout.SequenceEqual(frame.Layout);

    internal static bool Unchanged(Frame seen, Frame fresh, int x, int y)
    {
        if (seen.Pin is not {} pin || !pin.Matches(seen, pin.Token, pin.Display.Id) ||
            !pin.Matches(fresh, pin.Token, pin.Display.Id) || fresh.Seq <= seen.Seq) return false;
        var display = pin.Display;
        int u = x - display.Area.Left, v = y - display.Area.Top;
        if (u < 0 || v < 0 || u >= display.Width || v >= display.Height) return false;
        int rx = (int)Math.Ceiling(display.Dpi * .55), ry = (int)Math.Ceiling(display.Dpi * .28);
        int left = Math.Max(0, u - rx), top = Math.Max(0, v - ry);
        var patch = new Int32Rect(left, top, Math.Min(display.Width, u + rx + 1) - left,
            Math.Min(display.Height, v + ry + 1) - top);
        byte[] Read(Frame frame)
        {
            var data = new byte[patch.Width * patch.Height * 4];
            frame.Image.CopyPixels(patch, data, patch.Width * 4, 0);
            return data;
        }
        return Read(seen).AsSpan().SequenceEqual(Read(fresh));
    }
}
