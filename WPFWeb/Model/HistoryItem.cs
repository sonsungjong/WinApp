using System;

namespace WPFWeb.Model
{
    public sealed class HistoryItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public DateTimeOffset VisitedAt { get; set; } = DateTimeOffset.Now;

        public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;
        public string VisitedAtText => VisitedAt.ToLocalTime().ToString("MM-dd HH:mm");
    }
}

