using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlassDock.Core;

namespace GlassDock.Widgets.Media;

/// <summary>
/// Optional Spotify Web API client using OAuth 2.0 PKCE (no client secret required).
/// Activated only when the user configures a Spotify Client ID in Settings.
/// Supports liking the currently playing track.
/// </summary>
public sealed class SpotifyPkceAuthService : IDisposable
{
    private const string RedirectUri = "http://127.0.0.1:43821/callback";
    private const string Scopes = "user-library-modify user-read-currently-playing";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private string? _accessToken;
    private DateTime _expiresAtUtc;
    private bool _disposed;

    public bool IsAuthenticated => !string.IsNullOrEmpty(_accessToken) && DateTime.UtcNow < _expiresAtUtc;

    public async Task<bool> SignInAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return false;

        try
        {
            string verifier = GenerateCodeVerifier();
            string challenge = ComputeCodeChallenge(verifier);
            string state = Guid.NewGuid().ToString("N");

            using var listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:43821/");
            listener.Start();

            string authUrl = "https://accounts.spotify.com/authorize"
                + $"?client_id={Uri.EscapeDataString(clientId.Trim())}"
                + "&response_type=code"
                + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
                + $"&scope={Uri.EscapeDataString(Scopes)}"
                + $"&state={state}"
                + "&code_challenge_method=S256"
                + $"&code_challenge={challenge}";

            Process.Start(new ProcessStartInfo { FileName = authUrl, UseShellExecute = true });

            var ctxTask = listener.GetContextAsync();
            var completed = await Task.WhenAny(ctxTask, Task.Delay(TimeSpan.FromMinutes(2), cancellationToken));
            if (completed != ctxTask)
            {
                listener.Stop();
                return false;
            }

            var ctx = await ctxTask;
            string? code = ctx.Request.QueryString["code"];
            string? returnedState = ctx.Request.QueryString["state"];

            byte[] html = Encoding.UTF8.GetBytes(
                "<html><body style='font-family:Segoe UI;background:#111;color:#fff;text-align:center;padding:48px'><h2>GlassDock connected to Spotify</h2><p>You can close this tab now.</p></body></html>");
            ctx.Response.ContentType = "text/html";
            ctx.Response.ContentLength64 = html.Length;
            await ctx.Response.OutputStream.WriteAsync(html, cancellationToken);
            ctx.Response.Close();
            listener.Stop();

            if (string.IsNullOrEmpty(code) || returnedState != state) return false;

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId.Trim(),
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["code_verifier"] = verifier
            });

            using var resp = await _http.PostAsync("https://accounts.spotify.com/api/token", form, cancellationToken);
            if (!resp.IsSuccessStatusCode || (int)resp.StatusCode == 204) return false;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancellationToken));
            _accessToken = doc.RootElement.GetProperty("access_token").GetString();
            int expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
            _expiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn - 60);

            return IsAuthenticated;
        }
        catch (Exception ex)
        {
            Logger.Error("Spotify PKCE authentication failed.", ex);
            return false;
        }
    }

    public async Task<bool> LikeCurrentTrackAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAuthenticated) return false;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.spotify.com/v1/me/player/currently-playing");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            using var resp = await _http.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode || (int)resp.StatusCode == 204) return false;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancellationToken));
            if (!doc.RootElement.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("type", out var type) || type.GetString() != "track"
                || !item.TryGetProperty("id", out var idEl))
            {
                return false;
            }

            string? trackId = idEl.GetString();
            if (string.IsNullOrWhiteSpace(trackId)) return false;

            using var likeReq = new HttpRequestMessage(HttpMethod.Put, $"https://api.spotify.com/v1/me/tracks?ids={Uri.EscapeDataString(trackId)}");
            likeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            using var likeResp = await _http.SendAsync(likeReq, cancellationToken);
            return likeResp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            Logger.Error("Failed liking current Spotify track.", ex);
            return false;
        }
    }

    private static string GenerateCodeVerifier()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(64);
        return Base64UrlEncode(bytes);
    }

    private static string ComputeCodeChallenge(string verifier)
    {
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Base64UrlEncode(hash);
    }

    private static string Base64UrlEncode(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}
