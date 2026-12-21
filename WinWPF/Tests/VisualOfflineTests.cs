using System.Security.Cryptography;
using WinWPF.Services.Voice;
namespace WinWPF.Tests;

internal static partial class Integration
{
    // No visible windows, native capture/input, profile, SSH, browser or model.
    // The fixture drives the same parser, state transitions, redactor and local
    // storage boundary as the two routes in DesktopLoop.
    internal static int VisualOffline()
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "visual-" + Guid.NewGuid().ToString("N")));
        var snapshot = Path.Combine(folder.FullName, "sites.json");
        var path = Path.Combine(folder.FullName, "local-info.json");
        try
        {
            var site = AddressBook(snapshot);
            var detail = Monitors();
            VisualPlans(site, detail);
            var ask=Assistant.Parse("""{"action":"requestScreens","text":"화면을 요청합니다."}""");
            Check(ask.Action=="requestScreens" && VisionPacket.TextOnly.Images.Length==0,
                "text-only first pass can request displays without prior screenshot");
            var stop=Assistant.Parse("""{"action":"none","text":"확인했습니다.","display":"DISPLAY2","target":"win2","page":"goal"}""");
            Check(stop.Display==null && stop.Target==null && stop.Page=="goal",
                "completion carrying a previous display ID is a report, not a new click");
            var ctx=JsonSerializer.SerializeToElement(new VisualTurn("작업",[]).Context(detail));
            var frames=ctx.GetProperty("images");
            Check(frames.GetArrayLength()==1 && frames[0].GetProperty("display").GetString()==detail.Pin!.Display.Id,
                "focused capture carries exactly one matching monitor id");
            var all=JsonSerializer.SerializeToElement(new VisualTurn("작업",[]).Context(detail with{Pin=null}));
            Check(all.GetProperty("images").EnumerateArray().Select(x=>x.GetProperty("display").GetString())
                .SequenceEqual(detail.Layout!.Select(x=>x.Id)), "overview image order matches physical displays");
            LoginFixture(site, detail, new LocalInfoStore(path)).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{ex.GetType().Name} {ex.StackTrace}");
            return 1;
        }
        finally
        {
            File.Delete(path);
            File.Delete(snapshot);
            folder.Delete();
        }
    }

    static void Block(Action action, string label)
    {
        try { action(); }
        catch (Exception e) when (e is UserNotice or JsonException) { Check(true, label); return; }
        throw new Exception("FAIL " + label);
    }

    static Site AddressBook(string path)
    {
        var id = Guid.NewGuid();
        var alias = "가상 별칭";
        var name = "테스트 " + Guid.NewGuid().ToString("N");
        var entry = new { id, name, aliases = new[] { alias }, url = "https://PORTAL.invalid:443/internal?private-path" };
        void Write(object data) => File.WriteAllText(path, JsonSerializer.Serialize(data));
        Check(Site.Read(path).Length == 0, "missing local book leaves ordinary tasks available");
        Write(new { version = 1, sites = new object[] { entry,
            new { id = Guid.NewGuid(), name, url = "http://portal.invalid/" },
            new { id = Guid.NewGuid(), name, url = "https://name:pass@portal.invalid/" } } });
        var site = Site.Read(path).Single();
        string json = JsonSerializer.Serialize(site.Choice);
        var choice = JsonSerializer.Deserialize<JsonElement>(json);
        Check(site.Id == id && site.Origin == "https://portal.invalid" && site.Address.Query.Length > 0 &&
            choice.GetProperty("name").GetString() == name && choice.GetProperty("aliases")[0].GetString() == alias &&
            !json.Contains("private-path") && !json.Contains("internal"), "v1 book, exact UUID and public choices without navigation path");
        Check(site.Matches("https://PORTAL.invalid:443/page") && !site.Matches("portal.invalid") &&
            !site.Matches("https://portal.invalid.attacker.invalid") && !site.Matches("http://portal.invalid") &&
            !site.Matches("https://portal.invalid:8443/") && !site.Matches("https://other@portal.invalid/") &&
            !site.Matches("https://portal.invalid\\@other.invalid") && !site.Matches("https://portal.invalid./"),
            "only explicit HTTPS and same canonical origin including port");
        Write(new { version = 1, sites = new[] { entry, entry } });
        Check(Site.Read(path).Length == 0, "ambiguous id cannot bind");
        Write(new { version = 2, sites = new[] { entry } });
        Check(Site.Read(path).Length == 0, "unsupported book version");
        File.WriteAllText(path, "{");
        Check(Site.Read(path).Length == 0, "malformed snapshot is isolated");
        Write(new { version = 1, sites = new[] { new { id, name, url = "https://xn--bcher-kva.invalid:8080/a" } } });
        Check(Site.Read(path).Single().Matches("https://bücher.invalid:8080/"), "IDN and nondefault port, optional aliases");
        return site;
    }

    static Frame Monitors()
    {
        var left = new PhysicalDisplay("DISPLAY8", new Bounds { Left = -600, Top = -250, Right = 0, Bottom = 150 }, 144, false);
        var right = new PhysicalDisplay("DISPLAY3", new Bounds { Left = 0, Top = 0, Right = 1920, Bottom = 1080 }, 96, true);
        PhysicalDisplay[] layout = [left, right];
        Check(PhysicalDisplay.Resolve(layout, left.Id).Map(0, 0) == (-600, -250) &&
            left.Map(1, 1) == (-1, 149) && left.Map(.5, .5) == (-300, -50) &&
            right.Map(1, 1) == (1919, 1079) && (left with { Dpi = 192 }).Map(.5, .5) == left.Map(.5, .5),
            "negative X/Y edges and mixed DPI map once to physical virtual pixels");
        Block(() => left.Map(double.NaN, .5), "nonfinite coordinate");
        Block(() => left.Map(1.01, 0), "outside display");
        var pin = new DisplayPin(layout, left, "win9", new Source(11, 55, "fixture"), left.Area);
        var desktop = new Bounds { Left = -600, Top = -250, Right = 1920, Bottom = 1080 };
        byte[] pixels = new byte[left.Width * left.Height * 4];
        Frame Image(int seq)
        {
            var image = BitmapSource.Create(left.Width, left.Height, 96, 96, PixelFormats.Bgr32, null, pixels, left.Width * 4);
            image.Freeze();
            return new(seq, DateTimeOffset.UtcNow, new(0, 0, "fixture"), image, [], desktop, Layout: layout, Pin: pin);
        }
        var seen = Image(1);
        var fresh = Image(2);
        bool Stable(Frame f) => DisplayPin.Unchanged(seen, f, -300, -50);
        Check(Stable(fresh) && !Stable(seen) && !Stable(fresh with { Layout = [left, right with { Dpi = 120 }] }) &&
            !Stable(fresh with { Pin = pin with { Window = pin.Window with { Pid = 78 } } }) &&
            !Stable(fresh with { Pin = pin with { Area = right.Area } }) &&
            !Stable(fresh with { Pin = null }), "fresh detail required, reject layout, window and stale frame changes");
        pixels[(200 * left.Width + 300) * 4] = 1;
        Check(!Stable(Image(3)), "changed physical click patch invalidates prediction");
        const int w = 1260, h = 665;
        var bytes = Enumerable.Repeat((byte)177, w * h * 4).ToArray();
        LoginShield.Region[] regions = [new(left.Area, [new Rect(-500, -100, 200, 40), new Rect(-500, -42, 200, 40)])];
        byte Sample(int x, int y) => bytes[(w * y + x) * 4];
        LoginShield.Mask(bytes, w, h, desktop, regions, regions);
        Check(Sample(58, 85) == 96 && Sample(149, 123) == 96 && Sample(900, 85) == 177, "scaled overview masks both login fields only");
        LoginShield.Mask(bytes, w, h, desktop, regions, []);
        Check(Sample(200, 180) == 96 && Sample(610, 180) == 177, "moving or disappearing UIA region masks the affected window");
        LoginShield.Mask(pixels, left.Width, left.Height, left.Area, regions, regions);
        Check(pixels[(160 * left.Width + 180) * 4] == 96, "full resolution display mask uses physical coordinates");
        return seen;
    }

    static Reply Parsed(Reply reply) => Assistant.Parse(JsonSerializer.Serialize(reply, LocalBridge.Json));
    static Reply SelectDisplay(Site? site, bool login = true) => Parsed(new Reply("확인", Action: "inspectDisplay",
        Display: "DISPLAY8", Target: "win9", SiteId: site?.Id, LoginQuote: site != null && login ? Intent : null));
    const string Intent = "접속해서 본인 계정으로 인증";
    static Reply LoginPlan(Site site, string action) => Parsed(new Reply("처리", Action: action, SiteId: site.Id,
        Target: "win9", Display: "DISPLAY8", X: .4, Y: .3, Page: "login"));

    static void VisualPlans(Site site, Frame frame)
    {
        var overview = frame with { Pin = null };
        var inspect = SelectDisplay(null);
        var click = Parsed(new Reply("선택", Action: "clickPoint", Display: inspect.Display, Name: "항목", Target: inspect.Target, X: .5, Y: .3));
        var task = new VisualTurn("항목을 선택", []);
        task.Plan(inspect, overview);
        task.Plan(click, frame);
        task.Plan(Parsed(click with { Action = "doubleClickPoint" }), frame);
        task.Plan(Parsed(new Reply("기다림", Action: "waitScreen")), frame);
        Check(true, "general visual task, inspect, click, double-click and wait");
        Block(() => task.Plan(click, overview), "no point action on overview");
        Block(() => task.Plan(click with { Display = "DISPLAY3" }, frame), "wrong display");
        Block(() => task.Plan(click with { Target = "win5" }, frame), "wrong target");
        var user = LoginPlan(site, "loginUser");
        Block(() => Parsed(user with { X = -1 }), "login coordinate range");
        Block(() => Parsed(user with { SiteId = null }), "login without site id");
        Block(() => Parsed(user with { Value = "x" }), "model cannot supply credentials");
        Block(() => Parsed(user with { FinalClick = true }), "no unverified terminal login click");
        Block(() => Parsed(user with { Display = null }), "missing display");
        Block(() => Assistant.Parse("""{"text":"x","action":"openSite","siteId":"bad"}"""), "invalid site UUID");
        Block(() => Assistant.Parse("""{"text":"x","action":"openSite","siteId":"1351754a-f48f-4984-a4a9-ccf7c7820581","url":"https://untrusted.invalid"}"""), "no URL override");
        Block(() => task.Plan(SelectDisplay(site, false), overview), "unknown site id");
        var noLogin = new VisualTurn("보기", [site]);
        Block(() => noLogin.Plan(SelectDisplay(site), overview), "login quote cannot come from screen or history");
        noLogin.Plan(SelectDisplay(site, false), overview);
        noLogin.Verified = true;
        Block(() => noLogin.Plan(user, frame), "view-only intent cannot fill");
        var open = Parsed(new Reply("이동", Action: "openSite", SiteId: site.Id, LoginQuote: Intent));
        var active = new VisualTurn(Intent, [site]);
        active.Plan(open, overview);
        active.Done("openSite");
        Block(() => active.Plan(open, overview), "no repeat navigation");
        Block(() => active.Plan(open with { SiteId = Guid.NewGuid() }, overview), "no mid-turn rebinding");
        active.Plan(SelectDisplay(site, false), overview);
        Block(() => active.Plan(user, frame), "unverified browser origin cannot collect or type");
        active.Verified = true;
        active.Plan(click with { Page = "signedIn" }, frame);
        Check(active.SignedIn && active.NextField == null && !active.Submitted, "already signed in skips local information");
        Block(() => active.Plan(user, frame), "cannot log in after visible signed-in state");
        Block(() => active.Plan(new Reply("인증", Action: "none", Page: "challenge"), frame), "manual OTP handback");
        Block(() => active.Plan(new Reply("확인", Action: "none", Page: "goal"), overview), "overview alone cannot verify site goal");
        var hit = new WebHit("doc", "secret", new Rect(2, 3, 4, 5), "loginPassword");
        Check(hit.Accepts(true, true, true, true, true) && !hit.Accepts(true, false, true, true, true) &&
            !hit.Accepts(true, true, true, true, false) && !hit.Accepts(false, true, true, true, true) &&
            !hit.Accepts(true, true, false, true, true), "password edit identity, type, focus and availability");
        Check(Assistant.Parse("""{"text":"버튼","action":"click","name":"작업","finalClick":true}""").FinalClick &&
            Assistant.Parse("""{"text":"다음","action":"moveWindow","target":"win4","name":"center"}""").Action == "moveWindow",
            "existing general actions retained");
    }

    static async Task LoginFixture(Site site, Frame frame, LocalInfoStore store)
    {
        var request = Intent + " 후 목록 보기";
        var task = new VisualTurn(request, [site]);
        var overview = frame with { Pin = null };
        var login = new LoginInfo(store);
        task.Plan(SelectDisplay(site), overview);
        task.Verified = true;
        var user = LoginPlan(site, "loginUser");
        var password = LoginPlan(site, "loginPassword");
        var submit = LoginPlan(site, "loginSubmit");
        task.Plan(user, frame);
        Block(() => task.Plan(password, frame), "cannot start with password");
        var first = login.Missing(site)!;
        Check(first.Group == site.Origin && first.Fields.Select(f => f.Name).SequenceEqual(["아이디", "비밀번호"]) &&
            first.Fields.All(f => f.Type == "secret"), "exact local origin and two protected fields");
        string a = Guid.NewGuid().ToString("N"), b = Guid.NewGuid().ToString("N");
        var cipher = ProtectedData.Protect(Encoding.Unicode.GetBytes(a), null, DataProtectionScope.CurrentUser);
        var box = new Rect(5, 6, 10, 11);
        Check(LoginShield.EchoRegions([("title " + a, box), (b, new Rect(0, 1, 2, 3))], [cipher]).SequenceEqual([box]),
            "local echo masking keeps matching title bounds only");
        store.Save(null, site.Origin + "/", [new(first.Fields[0], b)]);
        Check(login.Missing(site)!.Fields.Length == 2, "no borrowing credentials from similar group");
        var group = store.Save(null, site.Origin, [new(first.Fields[0], a)]);
        var missing = login.Missing(site)!;
        Check(missing.Fields.SequenceEqual([first.Fields[1]]), "request only missing password");
        int resets = 0;
        InputFence Take() { resets++; return new(42, -4, 90, true); }
        var cancelled = await login.Collect(site, missing, (_, _) => Task.FromResult<Guid?>(null), Take, default);
        Check(cancelled == null && resets == 0 && login.Missing(site) != null, "form cancel stops without resetting input or typing");
        using var cts = new CancellationTokenSource();
        try
        {
            await login.Collect(site, missing, (_, _) => { cts.Cancel(); return Task.FromResult<Guid?>(group.Id); }, Take, cts.Token);
            throw new Exception();
        }
        catch (OperationCanceledException) { Check(resets == 0, "stop during form invalidates continuation"); }
        var saved = await login.Collect(site, missing, (form, commit) =>
        {
            var edited = store.Save(group, site.Origin, [.. group.Items, new(form.Fields.Single(), b)]);
            commit();
            return Task.FromResult<Guid?>(edited.Id);
        }, Take, default);
        Check(saved?.Tick == 42 && resets == 1 && login.Missing(site) == null, "save captures a single input fence and resumes same goal");
        task.Plan(SelectDisplay(site, false), overview);
        var names = new List<string>();
        foreach (var plan in new[] { user, password, submit })
        {
            task.Plan(plan, frame);
            var hit = new WebHit("doc", plan.Action!, new Rect(1, 2, 3, 4), plan.Action!);
            if (task.Filling) Block(() => task.CheckHit(hit with { Document = "changed" }, "win9"), "reject different login document");
            task.CheckHit(hit, "win9");
            if (plan != submit) login.WithValue(site, plan == password, value =>
                Check(value == (plan == user ? a : b), "synthetic local field dispatch"));
            names.Add(plan.Action!);
            task.Done(plan.Action!, hit, "win9");
            Block(() => task.Plan(plan, frame), "no repeated " + plan.Action);
        }
        Block(() => task.Plan(new Reply("다시", Action: "click", Name: "다시", Target: "win9"), frame), "no fallback submit");
        Block(() => task.Plan(new Reply("실패", Action: "none", Page: "failed"), frame), "wrong credentials stop");
        task.Plan(new Reply("대기", Action: "waitScreen", Page: "loading"), frame);
        var goal = Parsed(new Reply("목록을 확인했습니다.", Action: "none", Page: "goal"));
        task.Plan(goal, frame);
        Check(task.SignedIn && task.Submitted && names.SequenceEqual(["loginUser", "loginPassword", "loginSubmit"]),
            "one submit, wait, visual list completion with no message click");
        string history = MainViewModel.PlanningHistory("t", new { }, null, null, [], [], task.Context(frame));
        Check(!history.Contains(a) && !history.Contains(b) && !history.Contains("private-path") &&
            history.Contains(site.Id.ToString()) && history.Contains("submitted") && resets == 1, "history contains choices and progress, never local values");
        var current = store.Load().Single(g => g.Id == group.Id);
        store.Save(current, current.Name, current.Items);
        Block(() => login.WithValue(site, true, _ => throw new Exception()), "changed local group cannot supply the next field");
    }
}
