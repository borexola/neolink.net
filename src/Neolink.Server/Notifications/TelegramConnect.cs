// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Neolink.Notifications;

/// <summary>Why a Connect attempt ended: Kind picks the UI's sentence, the message is Telegram's own text.</summary>
internal sealed class TelegramConnectException(string kind, string detail) : Exception(detail)
{
    public string Kind { get; } = kind;
    public int RetryAfter { get; init; }
}

/// <summary>Finds the chat ID for the admin: a one-time code, read from the bot's
/// updates inside a short window. Nothing reads the bot's messages outside it.</summary>
internal sealed class TelegramConnect(string serverName)
{
    /// <summary>Code is what the admin sends the bot, as "/start CODE".</summary>
    internal sealed record Started(string Id, string BotName, string BotUsername, string Code, int Seconds);

    /// <summary>Strays counts the messages that came without the code; StrayFrom, StrayType, StrayWrong
    /// (it carried a wrong code) and StrayStart (a bare /start in a private chat: a new bot's Start button) describe the latest.</summary>
    internal sealed record Status(string State, string Kind, string Detail, string ChatId, string ChatTitle,
        string ChatType, int TopicId, int SecondsLeft, string StrayFrom, string StrayType, bool StrayWrong, bool StrayStart, int Strays);

    internal sealed record Chat(string Id, string Title, string Type, int TopicId);

    /// <summary>One message to the bot: Said is the code it offers in upper case ("" for none), From its sender,
    /// Bare a /start with nothing after it.</summary>
    internal sealed record Heard(Chat Chat, long ChatId, string Said, string From, bool Start, bool Bare);

    /// <summary>The code's letters: none that reads as another (no 0 O 1 I L).</summary>
    internal const string CodeAlphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    internal const int CodeLength = 6;

    private sealed class Session
    {
        public required string Id, Code, Api, BotUsername;
        public required string Token;
        /// <summary>Environment.TickCount64 at which the window closes.</summary>
        public required long Deadline;
        public readonly CancellationTokenSource Cts = new();
        public bool Cancelled;
        public string State = "waiting", Kind = "", Detail = "";
        public Chat? Chat;
        /// <summary>The next update to read: what the bot held before the code existed is behind it.</summary>
        public long? Offset;
        public string StrayFrom = "", StrayType = "";
        public bool StrayWrong, StrayStart;
        public int Strays, WrongCodes;
        /// <summary>Chats already told that their message had no code.</summary>
        public readonly HashSet<long> Told = new();
    }

    private static readonly Status None = new("none", "", "", "", "", "", 0, 0, "", "", false, false, 0);

    internal TimeSpan Window = TimeSpan.FromMinutes(5);
    /// <summary>The wait ends when the settings screen has not asked about it for this long.</summary>
    internal TimeSpan Abandon = TimeSpan.FromSeconds(20);
    /// <summary>Long-poll length per getUpdates call, seconds.</summary>
    internal int PollSeconds = 25;
    internal TimeSpan RetryPause = TimeSpan.FromSeconds(2);
    /// <summary>Wrong codes that end an attempt: a guesser gets this many tries in 739 million, whatever their pace.</summary>
    internal int MaxWrongCodes = 10;
    /// <summary>Chats one attempt tells "that had no code".</summary>
    internal int MaxHints = 10;

    private readonly object _gate = new();
    private Session? _session;
    /// <summary>Moves with every Connect, Disconnect and Cancel: a Connect still checking its token then gives up.</summary>
    private int _turn;

    /// <summary>Checks the token (getMe), refuses a bot whose updates go elsewhere, then waits for the code in the background.</summary>
    public async Task<Started> StartAsync(NotificationSettings s, string token, HttpClient http, CancellationToken ct)
    {
        token = token.Trim();
        if (!TelegramSender.ValidToken(token)) throw new TelegramConnectException("token", "");
        string api;
        try { api = TelegramSender.ApiBase(s); }
        catch (InvalidOperationException ex) { throw new TelegramConnectException("telegram", ex.Message); }
        int turn;
        lock (_gate)
        {
            Stop(_session);
            turn = ++_turn;
        }

        var me = await CallAsync(http, api, token, "getMe", null, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        var username = Str(me, "username");
        if (!Regex.IsMatch(username, @"\A[A-Za-z0-9_]{3,64}\z"))
            throw new TelegramConnectException("telegram", "The bot has no username.");

        // Asked first, so the two silent causes of "no code ever arrives" are named instead of timing out.
        var hook = await CallAsync(http, api, token, "getWebhookInfo", null, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        if (Str(hook, "url").Length > 0) throw new TelegramConnectException("webhook", "");
        if (hook.ValueKind == JsonValueKind.Object && hook.TryGetProperty("allowed_updates", out var allowed)
            && allowed.ValueKind == JsonValueKind.Array
            && !allowed.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.String && a.GetString() == "message"))
            throw new TelegramConnectException("filtered", "");

        // What the bot already holds was sent before the code existed: offset -1 forgets all but the last, which is stepped over.
        long? offset = null;
        var old = await GetUpdatesAsync(http, api, token, -1, 1, 0, ct).ConfigureAwait(false);
        if (old.ValueKind != JsonValueKind.Array)
            throw new TelegramConnectException("telegram", "getUpdates did not answer with a list.");
        foreach (var update in old.EnumerateArray())
            if (Num(update, "update_id") is { } id) offset = id + 1;

        var session = new Session
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)),
            Code = NewCode(),
            Api = api,
            Token = token,
            BotUsername = username,
            Deadline = Environment.TickCount64 + (long)Window.TotalMilliseconds,
            Offset = offset,
        };
        var started = new Started(session.Id, Cut(Str(me, "first_name"), 80), username, session.Code, (int)Window.TotalSeconds);
        lock (_gate)
        {
            if (turn != _turn) throw new TelegramConnectException("cancelled", "");
            Stop(_session);
            _session = session;
            session.Cts.CancelAfter(Window < Abandon ? Window : Abandon);
        }
        Log.Info($"Telegram connect: waiting up to {Window.TotalMinutes:0.#} min for the code on @{username}");
        _ = Task.Run(() => PollAsync(session, http));
        return started;
    }

    private static string NewCode()
    {
        string code;
        do code = RandomNumberGenerator.GetString(CodeAlphabet, CodeLength); while (!Shaped(code));
        return code;
    }

    /// <summary>Whether text could be a code: six of its letters, a digit and a letter among them, so no word or number is.</summary>
    internal static bool Shaped(string said) => said.Length == CodeLength && said.All(CodeAlphabet.Contains)
        && said.Any(char.IsAsciiDigit) && said.Any(char.IsAsciiLetter);

    /// <summary>Where the attempt <paramref name="id"/> stands; "none" for any other. Asking keeps the wait alive.</summary>
    public Status Current(string? id)
    {
        lock (_gate)
        {
            if (_session is not { } x || x.Id != id) return None;
            long ms = Math.Max(0, x.Deadline - Environment.TickCount64);
            int left = x.State == "waiting" ? (int)Math.Ceiling(ms / 1000.0) : 0;
            if (x.State == "waiting") x.Cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(ms, Abandon.TotalMilliseconds)));
            return new Status(x.State, x.Kind, x.Detail, x.Chat?.Id ?? "", x.Chat?.Title ?? "", x.Chat?.Type ?? "",
                x.Chat?.TopicId ?? 0, left, x.StrayFrom, x.StrayType, x.StrayWrong, x.StrayStart, x.Strays);
        }
    }

    /// <summary>Ends the running attempt (only <paramref name="id"/>'s when one is named): the polling stops at once.</summary>
    public void Cancel(string? id = null)
    {
        lock (_gate)
        {
            if (id == null) _turn++;
            if (id == null || _session?.Id == id) Stop(_session);
        }
    }

    private static void Stop(Session? x)
    {
        if (x is not { State: "waiting" }) return;
        x.Cancelled = true;
        x.State = "cancelled";
        x.Token = "";
        x.Cts.Cancel();
    }

    private async Task PollAsync(Session x, HttpClient http)
    {
        var ct = x.Cts.Token;
        var token = x.Token;
        long? offset = x.Offset;
        int failures = 0;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                double left = (x.Deadline - Environment.TickCount64) / 1000.0;
                int wait = (int)Math.Clamp(Math.Ceiling(left), 1, PollSeconds);
                JsonElement updates;
                try
                {
                    updates = await GetUpdatesAsync(http, x.Api, token, offset, 100, wait, ct).ConfigureAwait(false);
                    failures = 0;
                }
                // A flood limit is waited out when the window still allows it; a hiccup gets two more tries.
                catch (TelegramConnectException ex) when (ex.RetryAfter > 0 ? ex.RetryAfter < left
                                                              : ex.Kind == "unreachable" && ++failures < 3)
                {
                    await Task.Delay(ex.RetryAfter > 0 ? TimeSpan.FromSeconds(ex.RetryAfter) : RetryPause, ct)
                        .ConfigureAwait(false);
                    continue;
                }
                if (updates.ValueKind != JsonValueKind.Array)
                    throw new TelegramConnectException("telegram", "getUpdates did not answer with a list.");
                foreach (var update in updates.EnumerateArray())
                {
                    if (Num(update, "update_id") is not { } id) continue;
                    offset = id + 1;
                    if (Hear(update, x.BotUsername) is not { } heard) continue;
                    var chat = heard.Chat;
                    if (!Same(heard.Said, x.Code))
                    {
                        bool tell;
                        lock (_gate)
                        {
                            x.Strays++;
                            x.StrayFrom = heard.From;
                            x.StrayType = chat.Type;
                            x.StrayWrong = Shaped(heard.Said);
                            x.StrayStart = heard.Bare && chat.Type == "private";
                            if (x.StrayWrong && ++x.WrongCodes >= MaxWrongCodes) throw new TelegramConnectException("guesses", "");
                            // A private chat, or a /start in a group: never a channel, never a group's own talk.
                            tell = (chat.Type == "private" || (heard.Start && chat.Type != "channel"))
                                   && x.Told.Count < MaxHints && x.Told.Add(heard.ChatId);
                        }
                        if (!tell) continue;
                        Log.Info($"Telegram connect: a message without the code came from a {chat.Type} chat");
                        try
                        {
                            await SayAsync(http, x, token, chat, "Neolink is waiting for its setup code. "
                                + "Send the message shown on the Neolink settings screen.", ct).ConfigureAwait(false);
                        }
                        catch (TelegramConnectException) { }
                        continue;
                    }
                    // Confirms the updates read so far, the code's included; later ones stay for whoever reads the bot next.
                    try { await GetUpdatesAsync(http, x.Api, token, id + 1, 1, 0, ct).ConfigureAwait(false); }
                    catch (TelegramConnectException) { }
                    try
                    {
                        await SayAsync(http, x, token, chat,
                            $"Connected to Neolink ({serverName}). Save the notification settings there to finish.", ct).ConfigureAwait(false);
                    }
                    catch (TelegramConnectException ex)
                    {
                        Finish(x, "failed", "reply", ex.Message, chat);
                        return;
                    }
                    Finish(x, "connected", "", "", chat);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Out of time, or the screen that was waiting stopped asking.
            bool expired = Environment.TickCount64 >= x.Deadline - 500;
            if (!x.Cancelled) Finish(x, expired ? "failed" : "cancelled", expired ? "timeout" : "abandoned", "", null);
        }
        catch (TelegramConnectException ex)
        {
            Finish(x, "failed", ex.Kind, ex.Message, null);
        }
        catch (Exception ex)
        {
            Finish(x, "failed", "telegram", Cut(Scrub(Log.Flatten(ex), token), 200), null);
        }
        finally
        {
            lock (_gate) x.Cts.Dispose();
        }
    }

    private static Task SayAsync(HttpClient http, Session x, string token, Chat chat, string text, CancellationToken ct)
    {
        var reply = new List<KeyValuePair<string, string>> { new("chat_id", chat.Id), new("text", text) };
        if (chat.TopicId > 0) reply.Add(new("message_thread_id", chat.TopicId.ToString(CultureInfo.InvariantCulture)));
        return CallAsync(http, x.Api, token, "sendMessage", reply, TimeSpan.FromSeconds(15), ct);
    }

    private void Finish(Session x, string state, string kind, string detail, Chat? chat)
    {
        lock (_gate)
        {
            if (x.State != "waiting") return;
            x.State = state;
            x.Kind = kind;
            x.Detail = detail;
            x.Chat = chat;
            x.Token = "";
        }
        Log.Info(state == "connected"
            ? $"Telegram connect: a {chat!.Type} chat sent the code to @{x.BotUsername}"
            : $"Telegram connect ended without a chat ({kind}{(detail.Length > 0 ? $": {detail}" : "")})");
    }

    private static long? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetInt64(out var n) ? n : null;

    private static string Scrub(string text, string token) => TelegramSender.Scrub(text, token);

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    /// <summary>The chat whose message carries the code, else null.</summary>
    internal static Chat? Match(JsonElement update, string code, string botUsername) =>
        Hear(update, botUsername) is { } heard && Same(heard.Said, code) ? heard.Chat : null;

    private static bool Same(string said, string code) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(said), Encoding.UTF8.GetBytes(code));

    /// <summary>A new message or channel post for this bot, else null: "/start CODE", "/start@bot CODE",
    /// "start CODE" and "CODE" all offer CODE. Service messages and commands for another bot are not heard.</summary>
    internal static Heard? Hear(JsonElement update, string botUsername)
    {
        if (update.ValueKind != JsonValueKind.Object
            || (!update.TryGetProperty("message", out var m) && !update.TryGetProperty("channel_post", out m))
            || m.ValueKind != JsonValueKind.Object) return null;
        if (!m.TryGetProperty("chat", out var chat) || Num(chat, "id") is not { } id) return null;
        string text = Str(m, "text"), said = "";
        bool start = false;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            if (!Content.Any(kind => m.TryGetProperty(kind, out _))) return null;
        }
        else
        {
            int skip = 0;
            if (words[0][0] == '/')
            {
                var command = words[0].Split('@', 2);
                if (command.Length == 2 && !command[1].Equals(botUsername, StringComparison.OrdinalIgnoreCase)) return null;
                start = command[0].Equals("/start", StringComparison.OrdinalIgnoreCase);
                skip = 1;
            }
            else if (words.Length == 2 && words[0].Equals("start", StringComparison.OrdinalIgnoreCase)) skip = 1;
            if (words.Length == skip + 1 && (skip == 0 || start || words[0][0] != '/')) said = words[skip].ToUpperInvariant();
        }
        var type = Str(chat, "type");
        var title = Str(chat, "title");
        if (title.Length == 0) title = Name(chat);
        var from = m.TryGetProperty("from", out var sender) ? Name(sender) : "";
        // A code sent inside a forum topic picks that topic.
        int topic = type == "supergroup"
            && m.TryGetProperty("is_topic_message", out var isTopic) && isTopic.ValueKind == JsonValueKind.True
            && Num(m, "message_thread_id") is > 0 and <= int.MaxValue and var t ? (int)t : 0;
        return new Heard(new Chat(id.ToString(CultureInfo.InvariantCulture), Plain(title, 100), Cut(type, 20), topic),
            id, said, from.Length > 0 ? from : Plain(title, 64), start, start && words.Length == 1);
    }

    /// <summary>What a person can send besides text; anything else without text is a service message.</summary>
    private static readonly string[] Content =
        ["photo", "sticker", "voice", "video", "video_note", "animation", "audio", "document", "location", "contact", "poll", "dice", "venue"];

    /// <summary>"First Last (@username)" of a user or chat, as much of it as there is.</summary>
    private static string Name(JsonElement who)
    {
        string name = $"{Str(who, "first_name")} {Str(who, "last_name")}".Trim(), username = Str(who, "username");
        if (username.Length > 0) name = name.Length > 0 ? $"{name} (@{username})" : $"@{username}";
        return Plain(name, 64);
    }

    /// <summary>A name from Telegram made fit to show: no control or direction characters (joiners stay),
    /// at most <paramref name="max"/> long without splitting a pair.</summary>
    internal static string Plain(string name, int max)
    {
        name = new string(name.Where(c => c is '\u200C' or '\u200D' || char.GetUnicodeCategory(c) is not (UnicodeCategory.Control
            or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)).ToArray()).Trim();
        if (name.Length > max) name = name[..(char.IsHighSurrogate(name[max - 1]) ? max - 1 : max)];
        return name;
    }

    // No allowed_updates: naming a list would rewrite the bot's stored setting for every other program using it.
    private static Task<JsonElement> GetUpdatesAsync(HttpClient http, string api, string token, long? offset,
        int limit, int waitSeconds, CancellationToken ct)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("timeout", waitSeconds.ToString(CultureInfo.InvariantCulture)),
            new("limit", limit.ToString(CultureInfo.InvariantCulture)),
        };
        if (offset is { } o) fields.Add(new("offset", o.ToString(CultureInfo.InvariantCulture)));
        return CallAsync(http, api, token, "getUpdates", fields, TimeSpan.FromSeconds(waitSeconds + 15), ct);
    }

    /// <summary>One Bot API call; returns its "result", or throws with the cause classified and the token blanked.</summary>
    private static async Task<JsonElement> CallAsync(HttpClient http, string api, string token, string method,
        IEnumerable<KeyValuePair<string, string>>? fields, TimeSpan timeout, CancellationToken ct)
    {
        int status;
        string body;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{api}/bot{token}/{method}")
            {
                Content = new FormUrlEncodedContent(fields ?? Array.Empty<KeyValuePair<string, string>>()),
            };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var res = await http.SendAsync(req, cts.Token).ConfigureAwait(false);
            status = (int)res.StatusCode;
            body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new TelegramConnectException("unreachable", "no answer in time"); }
        catch (Exception ex) { throw new TelegramConnectException("unreachable", Cut(Scrub(Log.Flatten(ex), token), 200)); }

        JsonElement root = default;
        try
        {
            using var doc = JsonDocument.Parse(body);
            root = doc.RootElement.Clone();
        }
        catch (JsonException) { }
        if (status is >= 200 and < 300 && root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
            && root.TryGetProperty("result", out var result)) return result;

        var description = Str(root, "description");
        // Blanked before the cut, or a shortened token would slip past.
        description = Cut(Scrub(description.Length > 0 ? description : body.Trim(), token), 200);
        int retry = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("parameters", out var p)
            ? (int)Math.Clamp(Num(p, "retry_after") ?? 0, 0, 86400) : 0;
        string kind = status switch
        {
            401 or 404 => "token",
            409 => description.Contains("webhook", StringComparison.OrdinalIgnoreCase) ? "webhook" : "conflict",
            >= 500 => "unreachable",
            _ => "telegram",
        };
        throw new TelegramConnectException(kind, description.Length > 0 ? description : $"HTTP {status}") { RetryAfter = retry };
    }
}
