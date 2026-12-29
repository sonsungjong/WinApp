using System;

namespace WPFWeb.Model
{
    public sealed class BookmarkItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

        public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;
    }
}

