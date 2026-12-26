using Gander.Api.Data;

namespace Gander.Api.Alerts;

/// <summary>Builds the body each service expects. Titles come from pull requests, so none of the text may be read as markup.</summary>
public static class AlertMessage
{
    private const string LinkText = "Open";

    public static object For(AlertService service, Alert alert) => service == AlertService.Slack ? Slack(alert) : Teams(alert);

    private static object Slack(Alert alert)
    {
        var lines = alert.Lines.Select(Escape).Prepend($"*{Escape(alert.Title)}*");
        if (alert.Url is not null) lines = lines.Append($"<{Escape(alert.Url)}|{LinkText}>");
        return new { text = string.Join('\n', lines), unfurl_links = false };

        // Without this, "<!channel>" in a title would notify everyone.
        static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }

    private static Dictionary<string, object> Teams(Alert alert)
    {
        var card = new Dictionary<string, object>
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = alert.Lines.Select(l => Text(l)).Prepend(Text(alert.Title, bold: true)).ToList(),
        };
        if (alert.Url is not null) card["actions"] = new[] { new { type = "Action.OpenUrl", title = LinkText, url = alert.Url } };
        return new() { ["type"] = "message", ["attachments"] = new[] { new { contentType = "application/vnd.microsoft.card.adaptive", content = card } } };

        // A TextBlock would render Markdown links. A TextRun shows the text as it is.
        static object Text(string text, bool bold = false) => new { type = "RichTextBlock", inlines = new[] { new { type = "TextRun", text, weight = bold ? "Bolder" : "Default" } } };
    }
}
