// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Neolink.Notifications;

/// <summary>The webhook's "telegram" body mode: one Bot API call per alert,
/// carrying the GIF, else the snapshots, else plain text.</summary>
internal static class TelegramSender
{
    internal const string Mode = "telegram";
    internal const string DefaultApi = "https://api.telegram.org";
    internal const string DefaultTemplate = "<b>{title}</b>\n{message}\n{link}";
    internal const int CaptionMax = 1024;
    internal const int TextMax = 4096;
    /// <summary>The most photos one album (sendMediaGroup) takes.</summary>
    internal const int AlbumMax = 10;

    internal static bool Is(NotificationSettings s) =>
        string.Equals(s.WebhookBodyMode, Mode, StringComparison.OrdinalIgnoreCase);

    /// <summary>Digits, a colon, then the secret: anything else must not reach the URL path.</summary>
    internal static bool ValidToken(string token) =>
        Regex.IsMatch(token, @"\A[0-9]{1,20}:[A-Za-z0-9_-]{10,120}\z");

    /// <summary>A numeric chat ID (negative for groups) or a public @username.</summary>
    internal static bool ValidChat(string chat) =>
        Regex.IsMatch(chat, @"\A(-?[0-9]{1,20}|@[A-Za-z0-9_]{1,64})\z");

    /// <summary>One attempt; a text Telegram cannot parse as HTML is sent again as plain text.</summary>
    internal static async Task SendAsync(NotificationSettings s, string token, Alert alert, string serverName,
        HttpClient http, TimeSpan timeout, CancellationToken ct)
    {
        token = token.Trim();
        try
        {
            for (bool plain = false; ; plain = true)
            {
                using var req = BuildRequest(s, token, alert, serverName, plain);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                using var res = await http.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (res.IsSuccessStatusCode) return;
                var body = "";
                try { body = (await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false)).Trim(); }
                catch { }
                if (!plain && (int)res.StatusCode == 400
                    && body.Contains("parse entities", StringComparison.OrdinalIgnoreCase)) continue;
                // Blanked before Describe shortens the text, or a cut token would slip past.
                throw new IOException(Describe((int)res.StatusCode, Scrub(body, token)));
            }
        }
        // The bot token rides the URL path: no error text may carry it into a log or the UI.
        catch (Exception ex) when (ex is not OperationCanceledException && Scrub(Log.Flatten(ex), token) != Log.Flatten(ex))
        {
            throw new IOException(Scrub(Log.Flatten(ex), token));
        }
    }

    /// <summary>Blanks the token, and its secret half alone in case the colon came back encoded.</summary>
    internal static string Scrub(string text, string token)
    {
        if (token.Length == 0) return text;
        text = text.Replace(token, "(bot token)", StringComparison.Ordinal);
        var secret = token[(token.IndexOf(':') + 1)..];
        return secret.Length >= 10 ? text.Replace(secret, "(bot token)", StringComparison.Ordinal) : text;
    }

    /// <summary>The request for <paramref name="alert"/>; throws a message fit to show the user when the setup is incomplete.</summary>
    internal static HttpRequestMessage BuildRequest(NotificationSettings s, string token,
        Alert alert, string serverName, bool plain = false)
    {
        token = token.Trim();
        if (token.Length == 0) throw new InvalidOperationException("Set the bot token first.");
        if (!ValidToken(token))
            throw new InvalidOperationException("The bot token does not look like one from @BotFather (123456:ABC-DEF…).");
        var chat = s.TelegramChatId.Trim();
        if (chat.Length == 0) throw new InvalidOperationException("Set the Telegram chat ID first.");
        if (!ValidChat(chat))
            throw new InvalidOperationException("The chat ID must be a number (negative for groups) or a public @username.");

        var photos = (alert.Attachments ?? Array.Empty<EmailAttachment>())
            .Where(a => a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).ToList();
        bool media = alert.Animation != null || photos.Count > 0;
        var api = ApiBase(s);
        var (text, html) = Text(s, alert, serverName, media ? CaptionMax : TextMax, plain);

        var fields = new List<KeyValuePair<string, string>> { new("chat_id", chat) };
        if (s.TelegramTopicId > 0)
            fields.Add(new("message_thread_id", s.TelegramTopicId.ToString(CultureInfo.InvariantCulture)));

        string method;
        HttpContent content;
        if (!media)
        {
            method = "sendMessage";
            fields.Add(new("text", text));
            if (html) fields.Add(new("parse_mode", "HTML"));
            content = new FormUrlEncodedContent(fields);
        }
        else
        {
            var mp = new MultipartFormDataContent();
            foreach (var (name, value) in fields) mp.Add(new StringContent(value, Encoding.UTF8), name);
            if (alert.Animation is { } gif)
            {
                // The moving image is the better single picture, as in the ntfy shape.
                method = "sendAnimation";
                AddCaption(mp, text, html);
                mp.Add(FilePart(gif, "animation", "event.gif"));
            }
            else if (photos.Count == 1)
            {
                method = "sendPhoto";
                AddCaption(mp, text, html);
                mp.Add(FilePart(photos[0], "photo", "snapshot.jpg"));
            }
            else
            {
                method = "sendMediaGroup";
                var album = PickEvenly(photos, AlbumMax);
                // An album shows the first item's caption as its own.
                var items = album.Select((_, i) => new Dictionary<string, string>
                {
                    ["type"] = "photo",
                    ["media"] = $"attach://photo{i}",
                }).ToList();
                items[0]["caption"] = text;
                if (html) items[0]["parse_mode"] = "HTML";
                mp.Add(new StringContent(JsonSerializer.Serialize(items), Encoding.UTF8), "media");
                for (int i = 0; i < album.Count; i++)
                    mp.Add(FilePart(album[i], $"photo{i}", $"snapshot{i}.jpg"));
            }
            content = mp;
        }

        return new HttpRequestMessage(HttpMethod.Post, $"{api}/bot{token}/{method}") { Content = content };
    }

    /// <summary>Telegram's own Bot API, or the self-hosted server the settings name.</summary>
    internal static string ApiBase(NotificationSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.TelegramApiUrl)) return DefaultApi;
        if (!Uri.TryCreate(s.TelegramApiUrl.Trim(), UriKind.Absolute, out var own)
            || (own.Scheme != Uri.UriSchemeHttp && own.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("The Bot API server address must be an http or https URL.");
        return own.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>The rendered template as Telegram HTML; when that would not fit, as cut plain text instead.</summary>
    internal static (string Text, bool Html) Text(NotificationSettings s, Alert alert, string serverName, int max,
        bool forcePlain = false)
    {
        var template = string.IsNullOrWhiteSpace(s.WebhookBodyTemplate) ? DefaultTemplate : s.WebhookBodyTemplate;
        var link = WebhookSender.Link(s, alert);
        var html = WebhookSender.Render(template, alert, serverName, Escape, link).Trim();
        if (html.Length == 0) return (alert.Headline.Length > 0 ? alert.Headline : alert.Subject, false);
        if (html.Length <= max && !forcePlain) return (html, true);
        // Cutting HTML could split a tag, which Telegram rejects outright.
        var plain = WebhookSender.Render(Regex.Replace(template, "<[^>]*>", ""), alert, serverName, v => v, link).Trim();
        if (plain.Length == 0) return (alert.Headline.Length > 0 ? alert.Headline : alert.Subject, false);
        if (plain.Length <= max) return (plain, false);
        int cut = char.IsHighSurrogate(plain[max - 2]) ? max - 2 : max - 1;
        return (plain[..cut] + "…", false);
    }

    /// <summary>What Telegram answered, shortened to its own description, with a hint where the cause is known.</summary>
    internal static string Describe(int status, string body)
    {
        string description = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String)
                description = d.GetString() ?? "";
        }
        catch (JsonException) { }
        if (description.Length == 0) description = body;
        if (description.Length > 200) description = description[..200];
        string hint = status switch
        {
            401 or 404 => " (check the bot token)",
            400 when description.Contains("chat not found", StringComparison.OrdinalIgnoreCase) =>
                " (check the chat ID, and that the bot was started or added to that chat)",
            403 => " (the bot cannot write to that chat: start it, or add it to the group or channel)",
            _ => "",
        };
        return $"Telegram answered {status}" + (description.Length > 0 ? $": {description}" : "") + hint;
    }

    internal static string Escape(string v) =>
        v.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    internal static List<T> PickEvenly<T>(IReadOnlyList<T> all, int max)
    {
        if (all.Count <= max) return all.ToList();
        var picked = new List<T>(max);
        for (int i = 0; i < max; i++) picked.Add(all[(int)((long)i * (all.Count - 1) / (max - 1))]);
        return picked;
    }

    private static void AddCaption(MultipartFormDataContent mp, string text, bool html)
    {
        mp.Add(new StringContent(text, Encoding.UTF8), "caption");
        if (html) mp.Add(new StringContent("HTML", Encoding.UTF8), "parse_mode");
    }

    // Quoted name and filename: the Content-Disposition shape Telegram clients send.
    private static ByteArrayContent FilePart(EmailAttachment a, string name, string fileName)
    {
        var part = new ByteArrayContent(a.Data);
        part.Headers.ContentType = new MediaTypeHeaderValue(a.ContentType);
        part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = $"\"{name}\"",
            FileName = $"\"{fileName}\"",
        };
        return part;
    }
}
