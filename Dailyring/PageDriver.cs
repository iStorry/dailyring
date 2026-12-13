using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Dailyring;

/// <summary>Small helpers for driving a real page in WebView2: navigate, run a script, wait for something to appear.</summary>
public sealed class PageDriver(CoreWebView2 web)
{
    public CoreWebView2 Web => web;

    public async Task<bool> NavigateAsync(string url, TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource<bool>();
        void Handler(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs e) => tcs.TrySetResult(e.IsSuccess);

        web.NavigationCompleted += Handler;
        try
        {
            web.Navigate(url);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout));
            return done == tcs.Task && tcs.Task.Result;
        }
        finally
        {
            web.NavigationCompleted -= Handler;
        }
    }

    public async Task<T?> EvalAsync<T>(string script)
    {
        var raw = await web.ExecuteScriptAsync(script);
        try { return JsonSerializer.Deserialize<T>(raw); }
        catch (JsonException) { return default; }
    }

    public async Task<bool> WaitForAsync(string condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await EvalAsync<bool>(condition)) return true;
            await Task.Delay(500);
        }
        return false;
    }

    /// <summary>
    /// GETs JSON from inside the page, with the page's own sign-in, exactly like the page's scripts do.
    /// <paramref name="urlExpression"/> is a JavaScript expression that evaluates to the URL.
    /// </summary>
    public async Task<JsonElement?> FetchJsonAsync(string urlExpression, TimeSpan? timeout = null)
    {
        string key = "__dc_" + Guid.NewGuid().ToString("N");
        await web.ExecuteScriptAsync($$"""
            (() => {
              window['{{key}}'] = null;
              fetch({{urlExpression}}, { credentials: 'include' })
                .then(r => r.json())
                .then(j => { window['{{key}}'] = JSON.stringify(j); })
                .catch(e => { window['{{key}}'] = JSON.stringify({ dcError: String(e) }); });
              return true;
            })()
            """);

        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(300);
            var raw = await web.ExecuteScriptAsync($"window['{key}'] ?? null");
            if (raw == "null") continue;
            try
            {
                using var doc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(raw)!);
                return doc.RootElement.TryGetProperty("dcError", out _) ? null : doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Quotes a C# string as a JavaScript string literal.</summary>
    public static string Js(string s) => JsonSerializer.Serialize(s);
}

/// <summary>
/// Listens to the answers the page itself gets from its site, for URLs containing one of the given parts,
/// so the app can read them instead of asking the site again. It sends nothing itself.
/// </summary>
public sealed class ResponseWatch : IDisposable
{
    readonly CoreWebView2 _web;
    readonly string[] _parts;
    readonly Dictionary<string, (JsonElement Json, int Seq)> _latest = [];
    readonly Dictionary<string, (int Status, int Seq)> _status = [];
    int _seq;

    public ResponseWatch(CoreWebView2 web, params string[] parts)
    {
        _web = web;
        _parts = parts;
        _web.WebResourceResponseReceived += OnResponse;
    }

    /// <summary>Goes up by one with every answer seen, so callers can wait for a newer one.</summary>
    public int Seq => _seq;

    async void OnResponse(CoreWebView2 sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        string uri = e.Request.Uri;
        string? part = _parts.FirstOrDefault(p => uri.Contains(p, StringComparison.Ordinal));
        if (part is null || e.Request.Method == "OPTIONS") return;
        _status[part] = (e.Response.StatusCode, ++_seq);

        try
        {
            using var content = await e.Response.GetContentAsync();
            if (content is null) return;
            using var stream = content.AsStreamForRead();
            using var doc = await JsonDocument.ParseAsync(stream);
            _latest[part] = (doc.RootElement.Clone(), ++_seq);
        }
        catch
        {
            // Not JSON, or the body is no longer available: the caller falls back to asking itself.
        }
    }

    public JsonElement? Latest(string part) => _latest.TryGetValue(part, out var v) ? v.Json : null;

    /// <summary>Waits for an answer for <paramref name="part"/> seen after <paramref name="afterSeq"/>.</summary>
    public async Task<JsonElement?> WaitAsync(string part, TimeSpan timeout, int afterSeq = 0)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (_latest.TryGetValue(part, out var v) && v.Seq > afterSeq) return v.Json;
            if (DateTime.UtcNow >= deadline) return null;
            await Task.Delay(200);
        }
    }

    /// <summary>Waits for the HTTP status of an answer for <paramref name="part"/> (200, 401, …).</summary>
    public async Task<int?> WaitStatusAsync(string part, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (_status.TryGetValue(part, out var v)) return v.Status;
            if (DateTime.UtcNow >= deadline) return null;
            await Task.Delay(200);
        }
    }

    public void Dispose() => _web.WebResourceResponseReceived -= OnResponse;
}
