using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Auth;

/// <summary>
/// Authentication state backed by <c>GET /api/auth/me</c> (specs/04-ui-ux-blazor.md). The browser never sees
/// the auth cookie (HttpOnly), so the server is asked who we are. The answer is cached until
/// <see cref="Refresh"/> (after login, logout or setup) or until an API call reports the session has ended.
/// </summary>
public sealed class ApiAuthenticationStateProvider : AuthenticationStateProvider, IDisposable
{
    private static readonly AuthenticationState Anonymous = new(new ClaimsPrincipal(new ClaimsIdentity()));

    private readonly HttpClient _http;
    private readonly AuthSession _session;
    private Task<AuthenticationState>? _state;

    public ApiAuthenticationStateProvider(HttpClient http, AuthSession session)
    {
        _http = http;
        _session = session;
        _session.SessionEnded += OnSessionEnded;
    }

    /// <summary>The signed-in user's details (Instapaper state etc.), or null when anonymous.</summary>
    public MeResponse? CurrentUser { get; private set; }

    public override Task<AuthenticationState> GetAuthenticationStateAsync() => _state ??= LoadAsync();

    /// <summary>Re-asks the server and notifies the UI. Await the result before navigating somewhere protected.</summary>
    public Task<AuthenticationState> Refresh()
    {
        _state = LoadAsync();
        NotifyAuthenticationStateChanged(_state);
        return _state;
    }

    private void OnSessionEnded()
    {
        if (CurrentUser is null)
        {
            return; // already anonymous (e.g. the 401 came from /api/auth/me itself)
        }

        CurrentUser = null;
        _state = Task.FromResult(Anonymous);
        NotifyAuthenticationStateChanged(_state);
    }

    private async Task<AuthenticationState> LoadAsync()
    {
        try
        {
            // 401 = signed out; 428 = not provisioned yet (nobody can be signed in). Both mean anonymous.
            using var response = await _http.GetAsync("api/auth/me");
            CurrentUser = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<MeResponse>() : null;
        }
        catch (HttpRequestException)
        {
            CurrentUser = null;
        }

        return CurrentUser is null ? Anonymous : new AuthenticationState(ToPrincipal(CurrentUser));
    }

    internal static ClaimsPrincipal ToPrincipal(MeResponse me) =>
        new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, me.UserId.ToString()),
                new Claim(ClaimTypes.Name, me.Username),
                new Claim(ClaimTypes.Role, me.Role),
            ],
            authenticationType: "ServerCookie",
            nameType: ClaimTypes.Name,
            roleType: ClaimTypes.Role));

    public void Dispose() => _session.SessionEnded -= OnSessionEnded;
}
