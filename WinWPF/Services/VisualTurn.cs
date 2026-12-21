using WinWPF.Services.Voice;

namespace WinWPF.Services;

// One DesktopLoop turn, shared by CLI and OpenClaw. No credentials, URLs supplied by
// a model, or cross-turn login authority. Navigation and submission are one-shot.
internal sealed class VisualTurn(string instruction, Site[] choices)
{
    internal Site? Site { get; private set; }
    internal bool Navigated { get; private set; }
    internal bool SignedIn { get; private set; }
    internal bool Submitted { get; private set; }
    internal string? NextField { get; private set; }
    internal bool Filling => NextField is "loginPassword" or "loginSubmit";
    string? document, window;
    internal WebHit? UserField { get; private set; }
    internal WebHit? PasswordField { get; private set; }
    readonly HashSet<(int Item,string Id)> clicks = new();
    int navigationItem;
    internal bool Verified { get; set; }
    internal static bool Login(string? action) => action is "loginUser" or "loginPassword" or "loginSubmit";
    internal static bool Point(string? action) => Login(action) || action is "clickPoint" or "doubleClickPoint";

    internal object Context(Frame frame) => new
    {
        mode = frame.Pin == null ? "overview" : "display",
        display = frame.Pin?.Display.Id, target = frame.Pin?.Token,
        width = frame.Image.PixelWidth, height = frame.Image.PixelHeight,
        images = (frame.Layout ?? []).Where(d => frame.Pin == null || frame.Pin.Display.Id == d.Id)
            .Select((d,i)=> new { index=i+1, display=d.Id, nativeWidth=d.Width, nativeHeight=d.Height, dpi=d.Dpi }),
        sites = choices.Select(s => s.Choice),
        siteId = Site?.Id, originVerified = Verified, navigated = Navigated,
        nextLoginAction = NextField, submitted = Submitted, signedIn = SignedIn
    };

    internal static void Validate(Reply p)
    {
        bool login = Login(p.Action);
        bool inspect = p.Action == "inspectDisplay";
        bool start = inspect || p.Action == "openSite";
        bool point = Point(p.Action);
        bool detail = p.Display != null || inspect || login;
        if ((p.SiteId != null && p.SiteId == Guid.Empty) ||
            (p.LoginQuote != null && (!start || p.SiteId == null || string.IsNullOrWhiteSpace(p.LoginQuote))) ||
            (p.Page is not (null or "other" or "loading" or "login" or "signedIn" or "goal" or "failed" or "challenge")) ||
            (p.Action == "openSite" && (p.SiteId == null || p.Target != null)) ||
            (detail && (!inspect && !point || string.IsNullOrWhiteSpace(p.Display) || string.IsNullOrWhiteSpace(p.Target))) ||
            (login && (p.SiteId == null || p.Page != "login" || p.X is not (>= 0 and <= 1) || p.Y is not (>= 0 and <= 1))) ||
            ((detail || start || p.Action == "waitScreen" || p.SiteId != null || p.Page != null) &&
                (p.Form != null || p.Value != null || p.X2 != null || p.Y2 != null || p.Overlay || p.Shapes?.Length > 0 ||
                (!point && (p.X != null || p.Y != null)) || (p.Name != null && (!point || login)) ||
                (p.FinalClick && (login || !point || p.SiteId != null)))))
            throw new UserNotice("화면 동작의 대상과 좌표를 확인할 수 없습니다.");
    }

    internal void Plan(Reply p, Frame seen, int item=0)
    {
        Validate(p);
        navigationItem=item;
        if (p.SiteId is Guid id && Site == null)
        {
            if (p.Action is not ("inspectDisplay" or "openSite") ||
                (p.LoginQuote != null && !instruction.Contains(p.LoginQuote, StringComparison.Ordinal)))
                throw new UserNotice("현재 지시에서 사이트와 로그인 요청을 확인하지 못했습니다.");
            Site = choices.SingleOrDefault(s => s.Id == id) ?? throw new UserNotice("등록된 사이트를 찾지 못했습니다.");
            if (p.LoginQuote != null) NextField = "loginUser";
        }
        if ((p.SiteId != null && p.SiteId != Site?.Id) || (p.LoginQuote != null &&
            (!instruction.Contains(p.LoginQuote, StringComparison.Ordinal) || NextField != "loginUser")))
            throw new UserNotice("처음 선택한 사이트 또는 로그인 요청과 일치하지 않습니다.");
        if (p.Action == "inspectDisplay") _ = PhysicalDisplay.Resolve(seen.Layout, p.Display);
        if (Point(p.Action) && seen.Pin?.Matches(seen, p.Target, p.Display) != true)
            throw new UserNotice("선택한 모니터와 창에서 새 위치를 확인해야 합니다.");
        if (Site == null)
        {
            if ((p.Page != null && p.Action is not ("none" or null or "waitScreen")) || Login(p.Action)) throw new UserNotice("먼저 등록된 사이트를 선택해 주세요.");
            return;
        }
        if (p.Page == "failed") throw new UserNotice("로그인 실패 화면을 확인했습니다. 다시 시도하지 않습니다.");
        if (p.Page == "challenge") throw new UserNotice("추가 인증이 필요합니다. 브라우저에서 직접 진행해 주세요.");
        if (Submitted && p.Page == "login")
            throw new UserNotice("로그인 화면이 남아 있습니다. 재시도하지 않으니 브라우저에서 확인해 주세요.");
        if (p.Action == "openSite")
        {
            if (Navigated || Filling || Submitted || SignedIn) throw new UserNotice("사이트를 다시 열지 않고 멈췄습니다.");
            return;
        }
        if (p.Action is "inspectDisplay" or "waitScreen") return;
        if (p.Goal?.Op is "scan" or "open" or "partial" or "result" or "finish" &&
            (Filling || p.Page is not ("signedIn" or "goal")))
            throw new UserNotice("사이트 화면에서 작업 결과를 확인할 수 없습니다.");
        if (p.Action is (null or "none") && p.Page != "goal" && p.Goal?.Op is not ("scan" or "partial" or "result" or "finish")) return;
        if (seen.Pin == null || !Verified || (Filling && seen.Pin.Token != window))
            throw new UserNotice("선택한 창의 HTTPS 주소를 확인하지 못해 작업을 중단했습니다.");
        if (p.Page is "signedIn" or "goal")
        {
            SignedIn = true;
            NextField = null;
        }
        if (p.Action is null or "none") return;
        if (Login(p.Action))
        {
            if (p.Action != NextField || Submitted || SignedIn)
                throw new UserNotice("로그인 요청이 없거나 이미 처리한 단계입니다. 입력을 반복하지 않습니다.");
            return;
        }
        // An ordinary post-login edit is not another credential operation.
        if (p.Action is ("key" or "insertText" or "up" or "down") &&
            p.Page is not ("login" or "loading") &&
            SignedIn && !Filling && seen.Pin.Token == p.Target) return;
        if (p.Action != "clickPoint" || p.Page is not ("other" or "signedIn") ||
            Filling || (Submitted && !SignedIn) || p.FinalClick)
            throw new UserNotice("다시 제출하지 않고 화면 확인을 멈췄습니다.");
    }

    internal void CheckHit(WebHit hit, string token)
    {
        if (Filling && (window != token || document != hit.Document))
            throw new UserNotice("로그인 페이지가 바뀌어 입력을 중단했습니다.");
        if (clicks.Contains((-1,hit.Id)) || clicks.Contains((navigationItem,hit.Id)))
            throw new UserNotice("이미 누른 항목입니다. 다시 누르지 않습니다.");
    }

    internal void Done(string action, WebHit? hit = null, string? token = null)
    {
        if (action == "openSite") Navigated = true;
        if (hit != null) clicks.Add((Login(action)?-1:navigationItem,hit.Id));
        if (action == "loginUser")
        {
            UserField = hit;
            document = hit!.Document;
            window = token;
            NextField = "loginPassword";
        }
        if (action == "loginPassword") { PasswordField = hit; NextField = "loginSubmit"; }
        if (action == "loginSubmit") { NextField = null; Submitted = true; }
    }
}
