// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.JSInterop;

namespace Neolink.WebClient;

/// <summary>The read-only role on the pages: whether the signed-in account has it, and what it has opened.
/// The server refuses its writes whatever a page shows; this only keeps the controls out of sight.</summary>
public static class ViewerAccount
{
    /// <summary>The server's words, also the keys of their translations.</summary>
    public const string Refusal = "this account is read-only (viewer)", TalkRefusal = "this account may not talk to this camera";

    /// <summary>The account behind a session, as the server knows it now.</summary>
    public sealed record Role(string User, bool Viewer);

    /// <summary>The role from the auth status; null when the server did not say, so the caller keeps what it knew.</summary>
    public static async Task<Role?> AskAsync(HttpClient http, string apiBase, string? token)
    {
        if (string.IsNullOrEmpty(token)) return null; // no session, no account, no role
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{apiBase}/api/auth/status");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var res = await http.SendAsync(req, cts.Token);
            var st = res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<ApiAuthStatus>(cts.Token) : null;
            return st?.User == null ? null : new Role(st.User, st.Viewer);
        }
        catch { return null; }
    }
}

/// <summary>One page's role checks, which can overlap: an answer is dropped when a later check was answered
/// first, or when another account signed in meanwhile.</summary>
public sealed class RoleChecks
{
    private int _asked, _answered;

    public async Task<ViewerAccount.Role?> AskAsync(HttpClient http, string apiBase, Func<string?> token)
    {
        var mine = token();
        int number = ++_asked;
        var role = await ViewerAccount.AskAsync(http, apiBase, mine);
        if (role == null || number < _answered || mine != token()) return null;
        _answered = number;
        return role;
    }
}

/// <summary>Events a viewer has opened. "Reviewed" is shared by every account, so a viewer cannot set it;
/// this browser remembers instead, per account, or everything would look new to them forever.</summary>
public sealed class SeenEvents
{
    private const int Keep = 1000;
    private string _user = "";
    private List<string> _ids = new(); // oldest first, for trimming
    private HashSet<string> _set = new();

    private static string Key(string user) => $"neolink.seenEvents:{user}";

    public bool Contains(string id) => _set.Contains(id);

    /// <summary>Switches to this account's list. Another account's is gone at once, whatever the loading brings.</summary>
    public async Task LoadAsync(IJSRuntime js, string user)
    {
        if (user != _user)
        {
            _user = user;
            _ids = new();
            _set = new();
        }
        var stored = await StoredAsync(js, user);
        if (user == _user) Merge(stored);
    }

    public async Task AddAsync(IJSRuntime js, string id)
    {
        if (!_set.Add(id)) return;
        _ids.Add(id);
        var user = _user;
        var stored = await StoredAsync(js, user); // another tab may have added to it
        if (user != _user) return;
        stored.Remove(id);
        stored.Add(id); // the newest, so never the one trimmed
        Merge(stored);
        try { await js.InvokeVoidAsync("neolink.lsSet", Key(user), JsonSerializer.Serialize(_ids)); } catch { }
    }

    private static async Task<List<string>> StoredAsync(IJSRuntime js, string user)
    {
        try
        {
            var json = await js.InvokeAsync<string?>("neolink.lsGet", Key(user));
            return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<List<string>>(json) ?? new();
        }
        catch { return new(); }
    }

    /// <summary>The stored list, with what only this page knows in front of it, where trimming starts.</summary>
    private void Merge(List<string> stored)
    {
        _ids = _ids.Except(stored).Concat(stored).Distinct().TakeLast(Keep).ToList();
        _set = _ids.ToHashSet();
    }
}
