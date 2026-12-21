using System.Text.Json.Serialization;

namespace WinWPF.Services;

// Only the address book can supply a navigation URL. Neither the URL path nor the
// local credential group is part of the planner's representation of a site.
internal sealed class Site(Guid id, string name, string[] aliases, Uri address)
{
    internal Guid Id { get; } = id;
    internal Uri Address { get; } = address;
    internal string Origin { get; } = Canonical(address);
    internal object Choice => new { id = Id, name, aliases, origin = Origin };

    static string Canonical(Uri uri) => "https://" +
        (uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost.ToLowerInvariant()) +
        (uri.IsDefaultPort ? "" : ":" + uri.Port);

    static Uri? Https(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            text.Contains('\\') || text.Any(char.IsControl) || text.Trim() != text ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Host.Length == 0 || text[8..].Split('/','?','#')[0].Contains('@'))
            return null;
        return uri;
    }

    internal bool Matches(string? addressBar) => Https(addressBar) is Uri uri && Canonical(uri) == Origin;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Book(int version, Entry[] sites);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Entry(Guid id, string name, string url, string[]? aliases);

    internal static Site[] Read(string? file = null)
    {
        try
        {
            if (file == null)
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return [];
                file = Path.Combine(folder, "WinWPF", "sites.json");
            }
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var book = JsonSerializer.Deserialize<Book>(input, new JsonSerializerOptions { AllowDuplicateProperties = false });
            if (book is not { version: 1, sites: not null }) return [];
            static bool Label(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
            var sites = new List<Site>();
            foreach (var entry in book.sites.OfType<Entry>().GroupBy(e => e.id).Where(g => g.Count() == 1).Select(g => g.Single()))
            {
                if (entry.id != Guid.Empty && Label(entry.name) && (entry.aliases ?? []).All(Label) &&
                    Https(entry.url) is Uri uri)
                    sites.Add(new Site(entry.id, entry.name, entry.aliases ?? [], uri));
            }
            return sites.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or UriFormatException)
        {
            return [];
        }
    }
}

// The only two login slots. The planner never supplies a group, field label or value.
internal sealed class LoginInfo(LocalInfoStore store)
{
    internal const string User = "아이디", Password = "비밀번호";
    static readonly InputField[] Fields = [new(User, "secret"), new(Password, "secret")];
    (Guid Id, long Revision)? bound;

    LocalGroup? Read(Site site)
    {
        var group = store.Load().SingleOrDefault(g => InputForm.Same(g.Name, site.Origin));
        if (group != null && (group.Name != site.Origin ||
            group.Items.Any(i => i.Field.Name is (User or Password) && i.Field.Type != "secret")))
            throw new UserNotice("설정에서 정확한 HTTPS 주소 그룹과 비밀 항목 아이디, 비밀번호를 확인해 주세요.");
        if (bound.HasValue && (group == null || bound.Value != (group.Id, group.Revision)))
            throw new UserNotice("입력 중 로컬 정보가 변경되어 중단했습니다.");
        return group;
    }

    internal InputForm? Missing(Site site)
    {
        var group = Read(site);
        var fields = Fields.Where(f => group?.Items.Any(i => i.Field == f && i.Value.Length > 0) != true).ToArray();
        if (fields.Length != 0) return new(site.Origin, fields);
        bound = (group!.Id, group.Revision);
        return null;
    }

    internal void Saved(Site site, Guid id)
    {
        if (Missing(site) != null || bound?.Id != id)
            throw new UserNotice("저장된 로그인 정보를 확인하지 못했습니다.");
    }

    // A cached group or a dialog which returned without a save must never
    // replace the user's input fence. Capture the new fence in the Save handler.
    internal async Task<InputFence?> Collect(Site site, InputForm missing,
        Func<InputForm, Action, Task<Guid?>> show, Func<InputFence> take, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        InputFence? saved = null;
        var reference = await show(missing, () => saved = take());
        ct.ThrowIfCancellationRequested();
        if (reference == null) return null;
        Saved(site, reference.Value);
        return saved is { Available: true } ? saved : throw new UserNotice(InputFence.Unavailable);
    }

    internal void WithValue(Site site, bool password, Action<string> send)
    {
        if (bound == null) throw new UserNotice("로그인 정보가 준비되지 않았습니다.");
        var value = Read(site)!.Items.Single(i => i.Field.Name == (password ? Password : User)).Value;
        Keyboard.ValidateText(value);
        send(value);
    }
}
