using System.Windows.Automation;

namespace WinWPF.Services;

// UIA verifies a visual hit. It never searches page content for a login button
// or chooses a location on the planner's behalf.
internal sealed record WebHit(string Document, string Id, Rect Box, string Kind)
{
    internal bool Accepts(bool edit, bool password, bool enabled, bool visible, bool focused) =>
        enabled && visible && focused && edit && Kind is ("loginUser" or "loginPassword") &&
        password == (Kind == "loginPassword");
}

internal static class BrowserCheck
{
    internal static string Id(AutomationElement item)
    {
        var id = item.GetRuntimeId();
        if (id == null || id.Length == 0) throw Changed();
        return string.Join(".", id);
    }

    static UserNotice Changed() => new("브라우저의 입력 대상이 바뀌었거나 확인되지 않았습니다.");
    static bool AddressEdit(AutomationElement item, AutomationElement root, uint pid)
    {
        var e = item.Current;
        if (e.ProcessId != pid || e.IsPassword || !e.IsEnabled || e.IsOffscreen || e.BoundingRectangle.IsEmpty ||
            !root.Current.BoundingRectangle.Contains(e.BoundingRectangle)) return false;
        // Browser chrome, never a page edit with an address-like name. The toolbar
        // and its complete ancestry up to this exact top-level HWND must agree.
        bool known = e.AutomationId is "addressEditBox" or "urlbar-input" or "urlbar" ||
            e.ClassName is "Chrome_OmniboxView" or "OmniboxViewViews" ||
            e.Name is "Address and search bar" or "Address bar" or "주소창 및 검색창" or "주소 및 검색창" or "주소 및 검색 표시줄";
        if (!known) return false;
        bool toolbar = false;
        for (var p = Parent(item); p != null; p = Parent(p))
        {
            if (Automation.Compare(p, root)) return toolbar;
            var a = p.Current;
            if (a.ControlType == ControlType.Document || a.ProcessId != pid) return false;
            toolbar |= a.ControlType == ControlType.ToolBar;
        }
        return false;
    }

    static AutomationElement? Parent(AutomationElement item) => TreeWalker.RawViewWalker.GetParent(item);

    internal static bool Origin(DisplayPin pin, Site site)
    {
        var w = pin.Window;
        pin.Check();
        if (!BrowserLauncher.Registered(w)) return false;
        var root = AutomationElement.FromHandle(w.Handle);
        if (root.Current.ProcessId != w.Pid) return false;
        var edits = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        var bars = edits.Cast<AutomationElement>().Where(e => AddressEdit(e, root, w.Pid)).Take(2).ToArray();
        if (bars.Length != 1 || bars[0].Current.HasKeyboardFocus ||
            !bars[0].TryGetCurrentPattern(ValuePattern.Pattern, out var raw) || raw is not ValuePattern address)
            return false;
        bool matched = site.Matches(address.Current.Value);
        pin.Check();
        return matched;
    }

    internal static void RequireOrigin(DisplayPin pin, Site site)
    {
        if (!Origin(pin, site))
            throw new UserNotice("브라우저 주소 표시줄에서 등록된 HTTPS 주소를 확인하지 못해 중단했습니다.");
    }

    static AutomationElement Document(AutomationElement item, DisplayPin pin)
    {
        var root = AutomationElement.FromHandle(pin.Window.Handle);
        AutomationElement? document = null;
        for (var p = item; p != null; p = Parent(p))
        {
            if (Automation.Compare(p, root)) return document ?? throw Changed();
            if (p.Current.ControlType != ControlType.Document) continue;
            // Another document boundary can be a frame with a different origin.
            if (document != null || p.Current.IsOffscreen) throw Changed();
            document = p;
        }
        throw Changed();
    }

    internal static WebHit Hit(DisplayPin pin, int x, int y, string kind)
    {
        var point = new Point(x, y);
        var element = AutomationElement.FromPoint(point);
        if (element == null) throw Changed();
        if (kind is "loginUser" or "loginPassword" or "loginSubmit")
        {
            bool submit = kind == "loginSubmit";
            while (element != null && element.Current.ControlType != (submit ? ControlType.Button : ControlType.Edit))
            {
                var t = element.Current.ControlType;
                if (t == ControlType.Document || t == ControlType.Window) throw Changed();
                element = Parent(element);
            }
            if (element == null || element.Current.IsPassword != (kind == "loginPassword")) throw Changed();
        }
        var e = element.Current;
        if (e.IsOffscreen || !e.IsEnabled || !e.BoundingRectangle.Contains(point)) throw Changed();
        var doc = Document(element, pin);
        if (kind is "loginUser" or "loginSubmit" or "clickPoint")
        {
            var protectedEdit = doc.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.IsPasswordProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            if (kind == "clickPoint" && protectedEdit != null)
                throw new UserNotice("로그인 화면에서 일반 클릭으로 제출하지 않습니다.");
            if (kind != "clickPoint" && (protectedEdit == null || !Automation.Compare(doc, Document(protectedEdit, pin))))
                throw new UserNotice("현재 화면에서 비밀번호 입력란을 확인할 수 없습니다.");
        }
        if (kind == "loginUser") Writable(element);
        return new(Id(doc), Id(element), e.BoundingRectangle, kind);
    }

    internal static void Focus(DisplayPin pin, WebHit hit)
    {
        var item = AutomationElement.FocusedElement ?? throw Changed();
        var e = item.Current;
        if (!hit.Accepts(e.ControlType == ControlType.Edit, e.IsPassword, e.IsEnabled, !e.IsOffscreen, e.HasKeyboardFocus)
            || Id(item) != hit.Id || e.BoundingRectangle != hit.Box || Id(Document(item, pin)) != hit.Document)
            throw Changed();
        Writable(item);
    }

    // Verify that the previous batch actually reached the user edit. The
    // password is never read back. Its protected edit must still be present.
    internal static void CheckFilled(DisplayPin pin, VisualTurn turn, LoginInfo info)
    {
        var root = AutomationElement.FromHandle(pin.Window.Handle);
        var edits = root.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false))).Cast<AutomationElement>().ToArray();
        AutomationElement Resolve(WebHit hit, bool password)
        {
            var edit = edits.SingleOrDefault(el => Id(el) == hit.Id);
            if (edit == null || edit.Current.IsPassword != password || Id(Document(edit, pin)) != hit.Document)
                throw Changed();
            return edit;
        }
        var user = Resolve(turn.UserField!, false);
        if (!user.TryGetCurrentPattern(ValuePattern.Pattern, out var raw) || raw is not ValuePattern pattern)
            throw Changed();
        info.WithValue(turn.Site!, false, expected =>
        {
            if (!string.Equals(pattern.Current.Value, expected, StringComparison.Ordinal))
                throw new UserNotice("아이디 입력 결과를 확인하지 못해 로그인을 중단했습니다.");
        });
        if (turn.PasswordField is {} password) Resolve(password, true);
    }

    static void Writable(AutomationElement item)
    {
        var e = item.Current;
        if (item.TryGetCurrentPattern(ValuePattern.Pattern, out var raw) && raw is ValuePattern value)
        {
            if (value.Current.IsReadOnly || (!e.IsPassword && value.Current.Value.Length != 0))
                throw new UserNotice("이미 입력된 내용이 있거나 수정할 수 없어 중단했습니다.");
        }
        else if (!e.IsPassword) throw Changed();
    }
}
