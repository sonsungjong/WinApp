using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace WinWPF.Services;

// Only the declaration crosses the planner boundary. There are no defaults, actions or bindings.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record InputField(string Name, string Type = "text", string[]? Choices = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record InputForm(string Group, InputField[] Fields)
{
    internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal void Validate(bool fromPlanner = true)
    {
        static bool Label(string? s) => s is { Length: > 0 and <= 80 } && s.Trim() == s &&
            !s.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format);
        static bool Valid(InputField? field) => field != null && Label(field.Name) && field.Type switch
        {
            "text" or "secret" or "date" => field.Choices == null,
            "choice" => field.Choices is { Length: > 0 and <= 32 } items && items.All(Label) &&
                        items.Distinct(StringComparer.OrdinalIgnoreCase).Count() == items.Length,
            _ => false
        };
        if (!Label(Group) || Fields is not { Length: > 0 } || (fromPlanner && Fields.Length > 32) || !Fields.All(Valid) ||
            Fields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Fields.Length)
            throw new UserNotice("그룹 이름과 항목 이름, 중복 여부를 확인하세요.");
    }
}

internal sealed class LocalValue(InputField field, string value)
{
    public InputField Field { get; } = field;
    public string Value { get; } = value;
}

internal sealed class LocalGroup(Guid id, string name, LocalValue[] items, long revision)
{
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    public LocalValue[] Items { get; } = items;
    public long Revision { get; } = revision;
}

internal sealed class LocalInfoStore(string path)
{
    internal LocalInfoStore() : this(UserPath()) { }

    static string UserPath()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal))
            throw new UserNotice("이 PC의 로컬 저장 폴더를 찾을 수 없습니다.");
        return Path.Combine(folder, "WinWPF", "local-info.json");
    }

    // Protect the entire document, including group names, field names and choices.
    sealed record Envelope(int Version, byte[] Data);
    const DataProtectionScope Scope = DataProtectionScope.CurrentUser;

    internal List<LocalGroup> Load()
    {
        try
        {
            var file = JsonSerializer.Deserialize<Envelope>(File.ReadAllBytes(path));
            if (file is not { Version: 1, Data.Length: > 0 }) throw new InvalidDataException();
            byte[] bytes = ProtectedData.Unprotect(file.Data, null, Scope);
            try { return JsonSerializer.Deserialize<List<LocalGroup>>(bytes) ?? throw new InvalidDataException(); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception) { throw new UserNotice("로컬 정보를 열 수 없습니다. 기존 파일은 유지됩니다."); }
    }

    internal LocalGroup Save(LocalGroup? previous, string name, LocalValue[] items)
    {
        new InputForm(name, items.Select(i => i.Field).ToArray()).Validate(fromPlanner: false);
        if (items.Any(i => string.IsNullOrEmpty(i.Value) || i.Value.Length > 8192 ||
            (i.Field.Type != "secret" && string.IsNullOrWhiteSpace(i.Value)) ||
            (i.Field.Type == "choice" && !i.Field.Choices!.Contains(i.Value)) ||
            (i.Field.Type == "date" && !DateOnly.TryParseExact(i.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))))
            throw new UserNotice("각 항목의 값을 확인하세요.");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var writer = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            var groups = Load();
            int index = groups.FindIndex(g => g.Id == previous?.Id);
            if (previous != null && (index < 0 || groups[index].Revision != previous.Revision))
                throw new UserNotice("다른 창에서 변경되었습니다. 다시 열어 주세요.");
            if (groups.Any(g => g.Id != previous?.Id && InputForm.Same(g.Name, name)))
                throw new UserNotice("같은 이름의 그룹이 있습니다.");

            var saved = new LocalGroup(previous?.Id ?? Guid.NewGuid(), name, items, (previous?.Revision ?? 0) + 1);
            if (index < 0) groups.Add(saved);
            else groups[index] = saved;
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(groups);
            byte[] data;
            try { data = ProtectedData.Protect(bytes, null, Scope); }
            finally { CryptographicOperations.ZeroMemory(bytes); }

            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new Envelope(1, data));
                    stream.Flush(true);
                }
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
            return saved;
        }
        catch (UserNotice) { throw; }
        catch (Exception) { throw new UserNotice("로컬 정보를 저장하지 못했습니다."); }
    }
}
