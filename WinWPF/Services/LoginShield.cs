using System.Security.Cryptography;
using System.Windows.Automation;

namespace WinWPF.Services;

// Writes are made only with the capture semaphore held. Retain protection across
// a cancellation, a failed login, other turns and a share restart. Follow
// UIA rectangles instead of assuming the window stayed put.
internal sealed class LoginShield
{
    sealed class WindowMasks
    {
        internal readonly List<WebHit> Fields = [];
        internal readonly Dictionary<string, byte[]> Echoes = new();
    }
    readonly Dictionary<(nint Handle, uint Pid), WindowMasks> protectedWindows = new();
    internal bool Protects(Source source) => protectedWindows.Keys.Any(k => k.Pid == source.Pid);
    internal void Watch(Source window, WebHit hit)
    {
        var key = (window.Handle, window.Pid);
        if (!protectedWindows.TryGetValue(key, out var masks)) protectedWindows[key] = masks = new();
        masks.Fields.RemoveAll(f => f.Id == hit.Id);
        masks.Fields.Add(hit);
    }
    internal void Protect(Source window, WebHit hit, string value)
    {
        var masks = protectedWindows[(window.Handle, window.Pid)];
        // A tab title, validation error or account label can echo the input
        // after the edit disappears. Never pass a value to a UIA search or
        // keep a plaintext comparison key between frames.
        byte[] raw = Encoding.Unicode.GetBytes(value);
        try { masks.Echoes[hit.Kind] = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal sealed record Region(Bounds Window, Rect[] Fields);
    static Rect[] Echoes(AutomationElement root, WindowMasks masks)
    {
        // Cache in one provider request, compare locally and keep rectangles only.
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        var kinds = new[] { ControlType.Text, ControlType.Hyperlink, ControlType.TabItem, ControlType.Button,
            ControlType.TitleBar, ControlType.ListItem };
        var types = new OrCondition(kinds.Select(t => new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray());
        var visible = new AndCondition(new PropertyCondition(AutomationElement.IsOffscreenProperty, false), types);
        using var active = cache.Activate();
        var labels = root.FindAll(TreeScope.Descendants, visible).Cast<AutomationElement>()
            .Select(el => (el.Cached.Name, el.Cached.BoundingRectangle)).ToArray();
        return EchoRegions(labels, masks.Echoes.Values);
    }

    internal static Rect[] EchoRegions((string Name, Rect BoundingRectangle)[] labels, IEnumerable<byte[]> encrypted)
    {
        var boxes = new HashSet<Rect>();
        foreach (var ciphertext in encrypted)
        {
            var bytes = ProtectedData.Unprotect(ciphertext, null, DataProtectionScope.CurrentUser);
            try
            {
                var local = MemoryMarshal.Cast<byte, char>(bytes);
                foreach (var label in labels)
                    if (label.Name.AsSpan().Contains(local, StringComparison.OrdinalIgnoreCase) && !label.BoundingRectangle.IsEmpty)
                        boxes.Add(label.BoundingRectangle);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        return boxes.ToArray();
    }

    internal Region[] Regions()
    {
        if (protectedWindows.Count == 0) return [];
        List<Region> result = [];
        foreach (var ((handle, pid), masks) in protectedWindows)
        {
            if (Native.Inspect(handle, out var bounds)?.Pid != pid) continue;
            try
            {
                var known = masks.Fields;
                var root = AutomationElement.FromHandle(handle);
                if (root.Current.ProcessId != pid) throw new ElementNotAvailableException();
                var items = root.FindAll(TreeScope.Descendants, new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.IsPasswordProperty, true),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)))
                    .Cast<AutomationElement>().Where(el => !el.Current.IsOffscreen).ToArray();
                var fields = new List<Rect>();
                bool login = false;
                foreach (var item in items)
                {
                    var id = BrowserCheck.Id(item);
                    if (item.Current.ControlType == ControlType.Document) continue;
                    if (item.Current.IsPassword || known.Any(f => f.Id == id)) login = true;
                    var box = item.Current.BoundingRectangle;
                    if (box.IsEmpty && known.Any(f => f.Id == id)) throw new ElementNotAvailableException();
                    if (!box.IsEmpty) fields.Add(box);
                }
                // While the login page remains, include remembered bounds even
                // during an accessibility tree refresh or a validation transition.
                var docs = items.Where(e => e.Current.ControlType == ControlType.Document).Select(BrowserCheck.Id).ToArray();
                if (docs.Length == 0) throw new ElementNotAvailableException();
                if (login || known.Any(f => docs.Contains(f.Document)))
                    fields.AddRange(known.Where(f => docs.Contains(f.Document)).Select(f => f.Box));
                else fields.Clear();
                fields.AddRange(Echoes(root, masks));
                result.Add(new(bounds, fields.ToArray()));
            }
            catch (Exception)
            {
                // If the provider disappears mid-frame, never expose a partly filled window.
                result.Add(new(bounds, [Rectangle(bounds)]));
            }
        }
        return result.ToArray();
    }

    static Rect Rectangle(Bounds r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    internal static void Mask(byte[] pixels, int width, int height, Bounds area, Region[] before, Region[] after)
    {
        if (before.Length == 0 && after.Length == 0) return;
        var view = Rectangle(area);
        double sx = width / view.Width, sy = height / view.Height;
        void Hide(Rect box)
        {
            box.Inflate(3, 3);
            box.Intersect(view);
            if (box.IsEmpty) return;
            int left = Math.Max(0, (int)Math.Floor((box.Left - view.Left) * sx) - 1);
            int top = Math.Max(0, (int)Math.Floor((box.Top - view.Top) * sy) - 1);
            int right = Math.Min(width, (int)Math.Ceiling((box.Right - view.Left) * sx) + 1);
            int bottom = Math.Min(height, (int)Math.Ceiling((box.Bottom - view.Top) * sy) + 1);
            for (int row = top; row < bottom; row++)
                pixels.AsSpan((row * width + left) * 4, (right - left) * 4).Fill(96);
        }
        if (before.Length != after.Length || !before.Select(r => r.Window).SequenceEqual(after.Select(r => r.Window)))
        {
            foreach (var region in before.Concat(after)) Hide(Rectangle(region.Window));
            return;
        }
        for (int i = 0; i < before.Length; i++)
        {
            if (!before[i].Fields.SequenceEqual(after[i].Fields)) Hide(Rectangle(before[i].Window));
            else foreach (var field in before[i].Fields) Hide(field);
        }
    }
}
