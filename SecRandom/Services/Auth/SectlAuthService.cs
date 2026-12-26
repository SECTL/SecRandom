using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using SECTL.Sdk;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Services.Config;
using SecRandom.Shared;

namespace SecRandom.Services.Auth;

/// <summary>
///     Desktop SECTL OAuth session. It owns the access/refresh pair, the refresh policy, and the one
///     authorized-request boundary other SECTL APIs use.
///     The refresh endpoint rotates the refresh token on every success and invalidates the previous
///     one immediately, so this service must (1) persist the new pair atomically before the new
///     access token is used, (2) collapse concurrent refreshes into one flight, and (3) treat a
///     rejected refresh token as terminal instead of retrying it in a loop.
/// </summary>
public sealed class SectlAuthService(
    SectlTokenStore tokenStore,
    IHttpClientFactory httpClientFactory,
    DeviceUuidStore deviceUuidStore,
    ILogger<SectlAuthService> logger,
    IAuthRedirectBrokerFactory redirectBrokerFactory)
{
    public const string ClientId = "69c8cd6a0012dd3ea10a";
    public const string ApiBaseUrl = SectlClient.ApiOrigin;
    private const string OAuthScope = "user:read cloud:read cloud:write";

    private OAuthClient OAuth => new(httpClientFactory.CreateClient(), ClientId, BuildUserAgent());
    private static SectlToken ToToken(TokenPair pair) =>
        new(pair.AccessToken, pair.RefreshToken, pair.UserId, pair.ExpiresIn);

    /// <summary>Fallback access-token lifetime when the service omits <c>expires_in</c> entirely.</summary>
    private const int DefaultAccessTokenLifetimeSeconds = 3600;

    /// <summary>
    ///     Lifetime placeholder for a token that never expires by time. The service keeps
    ///     <c>ACCESS_TOKEN_TTL_SECONDS = REFRESH_TOKEN_TTL_SECONDS = -1</c> and reports
    ///     <c>expires_in = 315360000</c> (ten years) purely so a generic OAuth client can still compute
    ///     a far-away absolute expiry; a token is only ever invalidated by a logout, a revoked refresh
    ///     family, or a deleted account.
    /// </summary>
    private const int UnlimitedExpiresInSeconds = 315_360_000;

    /// <summary>Refresh this long before the access token expires so a request never carries a dying token.</summary>
    private static readonly TimeSpan AccessTokenRefreshLead = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan RefreshRequestTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RefreshLockTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromSeconds(65);
    private static readonly TimeSpan[] InitializationRetryDelays =
    [
        TimeSpan.Zero,
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1)
    ];

    private readonly object _refreshGate = new();
    private readonly string _tokenPath = tokenStore.Path;
    private Task<SectlRefreshOutcome>? _inflightRefresh;
    private SectlToken? _token;
    private int _sessionVersion;
    private bool _initialized;

    public SectlToken? Token => _token;
    public bool IsSignedIn => !string.IsNullOrWhiteSpace(_token?.AccessToken);
    public SectlUser? User { get; private set; }
    public byte[]? AvatarBytes { get; private set; }

    /// <summary>
    ///     Set when the server permanently refused the stored credentials (a reused, revoked, or
    ///     expired refresh token, a wrong client, or a revoked access token). The local session has
    ///     been cleared at that point and the user has to authorize again.
    /// </summary>
    public bool RequiresReauthorization { get; private set; }

    public event EventHandler? StateChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
            return;

        // 简洁模式下登录功能整体关闭：本地即使存着上次的登录态也不恢复，避免"自动登录"。
        // 这里只读开关本身（重启生效），不清除 token 文件，退出简洁模式重启后仍可继续使用原会话。
        if (IAppHost.TryGetService<IFeatureAvailabilityService>()?.IsSimpleModeEnabled == true)
        {
            _initialized = true;
            return;
        }

        try
        {
            _token = await tokenStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _token = null;
        }

        _initialized = true;

        // 本地登录状态必须先放行：账号资料与头像来自网络，而启动链路会在 Host 启动前等待本方法，
        // 设置窗口又等待该启动任务，慢网络下会把开窗卡到几十秒；资料改在后台补齐并由 StateChanged 刷新。
        StateChanged?.Invoke(this, EventArgs.Empty);
        if (IsSignedIn)
            _ = RefreshAccountDataAsync(cancellationToken);
        else
            _ = ResumePendingAuthorizationAsync(cancellationToken);
    }

    /// <summary>
    ///     Completes an authorization whose redirect arrived in an earlier process lifetime. Android and
    ///     iOS may reclaim a backgrounded app while the user is signing in, so the attempt recorded
    ///     before the browser opened is exchanged on the next start instead of asking the user to
    ///     authorize again. The broker has already matched the returned state against that attempt.
    /// </summary>
    public async Task ResumePendingAuthorizationAsync(CancellationToken cancellationToken = default)
    {
        if (IsSignedIn)
            return;

        try
        {
            using var broker = redirectBrokerFactory.Create();
            var redirect = await broker.TakePendingRedirectAsync(cancellationToken).ConfigureAwait(false);
            if (redirect is null)
                return;

            await CompleteAuthorizationAsync(redirect, expectedState: null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "恢复未完成的 SECTL 授权失败。");
        }
    }

    /// <summary>
    ///     后台拉取账号资料与头像。失败时保留已加载的 token，只清空资料，
    ///     并通过 <see cref="StateChanged" /> 让界面从「资料不可用」自行收敛。
    /// </summary>
    private async Task RefreshAccountDataAsync(CancellationToken cancellationToken)
    {
        try
        {
            // 令牌不按时间过期，会话被服务端结束的唯一方式是撤销；这一层校验只在后台进行，
            // 启动链路永远不等待它，校验本身失败也不会清掉本地会话。
            if (!await VerifyStoredSessionAsync(cancellationToken).ConfigureAwait(false))
                return;

            await InitializeAccountDataWithRetryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    ///     Confirms the stored session is still accepted. Tokens never expire by time, so revocation is
    ///     the only thing that can end one, and introspection is the endpoint that reports it as
    ///     <c>active: false</c>. A request that cannot produce an answer keeps the session.
    /// </summary>
    private async Task<bool> VerifyStoredSessionAsync(CancellationToken cancellationToken)
    {
        var introspection = await IntrospectAsync(cancellationToken).ConfigureAwait(false);
        if (introspection is null || introspection.Active)
            return true;

        logger.LogInformation("SECTL 令牌已被撤销，清除本地会话并要求重新授权。");
        ClearSession("session_revoked", requiresReauthorization: true);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return false;
    }

    /// <summary>
    ///     Asks the service whether the stored access token is still usable. It is best-effort by
    ///     design: an unreachable endpoint returns <see langword="null" />, so a flaky network can never
    ///     be mistaken for a revoked session. The response reports a token that has no time-based end
    ///     as <c>expires_at: "-1"</c>, which must never be parsed as a date (it would read as 2000-12-31
    ///     and make a freshly issued token look expired), so the raw value is handed back untouched.
    /// </summary>
    public async Task<SectlTokenIntrospection?> IntrospectAsync(CancellationToken cancellationToken = default)
    {
        var accessToken = _token?.AccessToken;
        if (string.IsNullOrWhiteSpace(accessToken))
            return null;

        try
        {
            var info = await OAuth.IntrospectAsync(accessToken, cancellationToken).ConfigureAwait(false);
            return new SectlTokenIntrospection(info.Active, info.UserId, info.ClientId, info.Scope,
                info.ExpiresAt, (long?)info.Exp, (long?)info.Iat);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "SECTL 令牌校验请求失败，保留本地会话。");
            return null;
        }
    }

    private async Task InitializeAccountDataWithRetryAsync(CancellationToken cancellationToken)
    {
        foreach (var delay in InitializationRetryDelays)
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken);

            try
            {
                var user = await GetUserInfoAsync(cancellationToken);
                if (user is null)
                    continue;

                User = user;
                AvatarBytes = await GetAvatarBytesAsync(user.ResolvedAvatarUrl, cancellationToken);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // A transient startup failure is retried below. The token is
                // retained so the account can still be signed out safely.
            }
        }

        User = null;
        AvatarBytes = null;
    }

    public async Task SignInAsync(CancellationToken cancellationToken = default)
    {
        using var broker = redirectBrokerFactory.Create();
        var login = OAuthClient.BeginLogin(broker.CreateRedirectUri());
        var attempt = new AuthRedirectAttempt(login.RedirectUri, login.State, login.CodeVerifier);
        await broker.PrepareAsync(attempt, cancellationToken).ConfigureAwait(false);
        var authorizeUrl = OAuth.GetAuthorizationUri(login, OAuthScope).AbsoluteUri;
        // 桌面与 Android 交给系统浏览器，回调通过 loopback 或自定义 scheme 深链回来；
        // iOS 用 ASWebAuthenticationSession，回调由该浏览器直接交回。
        if (!IAppHost.GetService<IAuthBrowser>().TryOpenAuthorization(authorizeUrl))
            throw new InvalidOperationException("无法打开浏览器。");

        AuthRedirectResult redirect;
        try
        {
            redirect = await broker.WaitForRedirectAsync(attempt, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 授权页被关掉或服务端拒绝了 redirect_uri 时，回调永远不会到达：给用户一个明确的结论，
            // 而不是让界面一直停在“登录中”。
            throw new InvalidOperationException("登录超时，请重试。");
        }

        await CompleteAuthorizationAsync(redirect, login.State, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     Exchanges an authorization code for the token pair. <paramref name="expectedState" /> is the
    ///     state this sign-in attempt generated; pass <see langword="null" /> only when the broker has
    ///     already matched the redirect against the attempt it recorded.
    /// </summary>
    internal async Task CompleteAuthorizationAsync(AuthRedirectResult redirect, string? expectedState,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(redirect.Error))
            throw new InvalidOperationException($"SECTL 授权失败：{redirect.Error}");
        var stateMatches = expectedState is null || string.Equals(expectedState, redirect.State, StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(redirect.Code) || !stateMatches)
            throw new InvalidOperationException("SECTL 授权回调无效。");

        var attempt = new LoginAttempt(redirect.RedirectUri, expectedState ?? redirect.State, redirect.CodeVerifier);
        var issued = ToToken(await OAuth.ExchangeAsync(attempt, redirect.Code, redirect.State,
            deviceUuidStore.GetOrCreate(), cancellationToken).ConfigureAwait(false));
        var authorizedAt = DateTimeOffset.UtcNow;
        var authorized = issued with
        {
            AccessTokenExpiresAt = authorizedAt.AddSeconds(ResolveAccessTokenLifetime(issued)),
            RefreshTokenIssuedAt = authorizedAt
        };

        await tokenStore.SaveAsync(authorized, cancellationToken);
        SetSession(authorized);
        await InitializeAccountDataWithRetryAsync(cancellationToken);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        if (IsSignedIn)
        {
            try { await OAuth.LogoutAsync(_token!.AccessToken, cancellationToken); } catch { }
        }

        ClearSession("signed_out", requiresReauthorization: false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Sends an authenticated SECTL API request: it refreshes the access token before the call
    ///     when the stored token is about to expire, and once more when the service rejects it.
    ///     Callers pass a request factory because a rejected request must be rebuilt for the retry;
    ///     token storage and refresh policy stay inside this service.
    /// </summary>
    public async Task<HttpResponseMessage> SendAuthorizedAsync(
        Func<HttpRequestMessage> createRequest,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(createRequest);
        var accessToken = await GetUsableAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException("SECTL 账号未登录。");

        var response = await SendWithTokenAsync(createRequest, accessToken, completionOption, cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
            return response;

        var description = await ReadErrorDescriptionAsync(response, cancellationToken).ConfigureAwait(false);
        if (IsAccessTokenRevoked(description))
        {
            // The access token was revoked server-side; a refresh cannot succeed, so end the local
            // session instead of rotating a refresh token that is already dead.
            logger.LogWarning("SECTL 访问令牌已被吊销，需要重新授权。");
            ClearSession("access_token_revoked", requiresReauthorization: true);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return response;
        }

        if (!await RefreshForRejectedTokenAsync(accessToken, cancellationToken).ConfigureAwait(false))
            return response;

        var retryToken = _token?.AccessToken;
        if (string.IsNullOrWhiteSpace(retryToken))
            return response;

        response.Dispose();
        return await SendWithTokenAsync(createRequest, retryToken, completionOption, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Returns the access token a non-HTTP transport should present as a bearer credential.
    /// </summary>
    /// <remarks>
    ///     The control node channel opens a WebSocket and puts the token in an <c>Authorization</c>
    ///     header (never a query parameter, which would land in access logs), so it cannot go through
    ///     <see cref="SendAuthorizedAsync" />. It still needs the same policy: refresh before the stored
    ///     expiry, and rotate once after the server rejects the token. Callers that get a rejected token
    ///     ask again with <paramref name="forceRefresh" /> set.
    /// </remarks>
    public async Task<string?> TryGetAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!forceRefresh)
            return await GetUsableAccessTokenAsync(cancellationToken).ConfigureAwait(false);

        var outcome = await RefreshSingleFlightAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        if (outcome.Status == SectlRefreshStatus.Ended)
            return null;
        if (outcome.Status == SectlRefreshStatus.Succeeded)
            return _token?.AccessToken;

        // A transient refresh failure must not drop a token that is still valid.
        var token = _token;
        return token is not null && !IsExpired(token) ? token.AccessToken : null;
    }

    private async Task<HttpResponseMessage> SendWithTokenAsync(Func<HttpRequestMessage> createRequest, string accessToken,
        HttpCompletionOption completionOption, CancellationToken cancellationToken)
    {
        var request = createRequest();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            return await httpClientFactory.CreateClient()
                .SendAsync(request, completionOption, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            request.Dispose();
        }
    }

    /// <summary>
    /// Reports the authenticated device as active. A rejected access token is refreshed once
    /// before retrying so a long-running desktop session does not stop reporting after expiry.
    /// </summary>
    public Task<bool> SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        return SendHeartbeatAsync(allowRefresh: true, cancellationToken);
    }

    private async Task<bool> SendHeartbeatAsync(bool allowRefresh, CancellationToken cancellationToken)
    {
        string? accessToken = await GetUsableAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken))
            return false;

        try
        {
            await OAuth.HeartbeatAsync(accessToken, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SectlApiException error)
        {
            if (error.StatusCode != HttpStatusCode.Unauthorized) return false;
            var description = error.Description;
            if (IsAccessTokenRevoked(description))
            {
                logger.LogWarning("SECTL 访问令牌已被吊销，需要重新授权。");
                ClearSession("access_token_revoked", requiresReauthorization: true);
                StateChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }

            if (allowRefresh && await RefreshForRejectedTokenAsync(accessToken, cancellationToken).ConfigureAwait(false))
                return await SendHeartbeatAsync(allowRefresh: false, cancellationToken).ConfigureAwait(false);

            return false;
        }

    }

    private async Task<SectlUser?> GetUserInfoAsync(CancellationToken cancellationToken, bool allowRefresh = true)
    {
        if (!IsSignedIn) return null;
        var accessToken = await GetUsableAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken)) return null;

        try
        {
            return SectlUser.TryParse(await OAuth.GetUserInfoAsync(accessToken, cancellationToken).ConfigureAwait(false));
        }
        catch (SectlApiException error)
        {
            if (error.StatusCode != HttpStatusCode.Unauthorized) return null;
            if (IsAccessTokenRevoked(error.Description))
            {
                ClearSession("access_token_revoked", requiresReauthorization: true);
                StateChanged?.Invoke(this, EventArgs.Empty);
                return null;
            }
            return allowRefresh && await RefreshForRejectedTokenAsync(accessToken, cancellationToken)
                ? await GetUserInfoAsync(cancellationToken, allowRefresh: false) : null;
        }
    }

    /// <summary>
    ///     Returns an access token that is not about to expire. A token inside the refresh lead
    ///     window is refreshed first; a transient refresh failure still returns the current token
    ///     while it is valid, because the session is not endangered by a short outage.
    /// </summary>
    private async Task<string?> GetUsableAccessTokenAsync(CancellationToken cancellationToken)
    {
        var token = _token;
        if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
            return null;
        if (!IsExpiringWithin(token, AccessTokenRefreshLead))
            return token.AccessToken;

        var outcome = await RefreshSingleFlightAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        if (outcome.Status == SectlRefreshStatus.Succeeded)
            return _token?.AccessToken;
        if (outcome.Status == SectlRefreshStatus.Ended)
            return null;
        return IsExpired(token) ? null : token.AccessToken;
    }

    /// <summary>
    ///     Refreshes after the service rejected an access token that had not reached its stored
    ///     expiry (the server may have revoked it early). Nothing is refreshed when another caller
    ///     already replaced that token.
    /// </summary>
    private async Task<bool> RefreshForRejectedTokenAsync(string rejectedAccessToken, CancellationToken cancellationToken)
    {
        // A session cleared by a concurrent terminal outcome has nothing left to retry with.
        if (string.IsNullOrWhiteSpace(_token?.AccessToken))
            return false;
        if (!string.Equals(_token.AccessToken, rejectedAccessToken, StringComparison.Ordinal))
            return true;

        var outcome = await RefreshSingleFlightAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return outcome.Status == SectlRefreshStatus.Succeeded
               && !string.IsNullOrWhiteSpace(_token?.AccessToken)
               && !string.Equals(_token.AccessToken, rejectedAccessToken, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Collapses every concurrent refresh into one flight. The shared flight deliberately does
    ///     not carry a caller token: one caller giving up must not abort a rotation the other
    ///     callers are waiting for. Callers observe their own cancellation while awaiting it.
    /// </summary>
    private Task<SectlRefreshOutcome> RefreshSingleFlightAsync()
    {
        lock (_refreshGate)
        {
            if (_inflightRefresh is { IsCompleted: false } running)
                return running;

            var flight = RefreshAsync();
            _inflightRefresh = flight;
            return flight;
        }
    }

    private async Task<SectlRefreshOutcome> RefreshAsync()
    {
        try
        {
            return await RefreshCoreAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "SECTL 令牌刷新出现未预期的错误。");
            return SectlRefreshOutcome.Unavailable("unexpected_error", retryable: false);
        }
        finally
        {
            lock (_refreshGate)
            {
                _inflightRefresh = null;
            }
        }
    }

    private async Task<SectlRefreshOutcome> RefreshCoreAsync()
    {
        var current = _token;
        var refreshToken = current?.RefreshToken;
        if (current is null || string.IsNullOrWhiteSpace(refreshToken))
        {
            // Without a refresh token there is nothing to rotate; the user has to authorize again.
            logger.LogWarning("SECTL 本地令牌缺少 refresh token，需要重新授权。");
            ClearSession("refresh_token_missing", requiresReauthorization: true);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return SectlRefreshOutcome.Ended("refresh_token_missing");
        }

        // Tokens never expire by time (`ACCESS_TOKEN_TTL_SECONDS = REFRESH_TOKEN_TTL_SECONDS = -1`), so
        // no local age check may end the session: a stored pair stays usable until the service revokes
        // it, which introspection reports and the refresh endpoint answers with `invalid_grant`.
        var sessionVersion = Volatile.Read(ref _sessionVersion);

        // Refreshing rotates a single-use token, so the whole read/rotate/write sequence holds a
        // cross-process lock: another window's process must never rotate the same token twice.
        var fileLock = await tokenStore.TryAcquireLockAsync(RefreshLockTimeout, CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            if (fileLock is null)
                logger.LogDebug("SECTL 刷新锁未取得，改用进程内单飞与磁盘重读保证一致性。");

            // Another process may have rotated the pair while this flight waited. Adopting the
            // token already on disk is exactly the recovery for an unknown network outcome.
            if (await AdoptRotatedTokenAsync(refreshToken).ConfigureAwait(false) is { } adopted)
                return adopted;

            for (var attempt = 1; ; attempt++)
            {
                var outcome = await SendRefreshRequestAsync(refreshToken).ConfigureAwait(false);
                if (outcome.Status == SectlRefreshStatus.Succeeded && outcome.Token is { } rotated)
                {
                    if (sessionVersion != Volatile.Read(ref _sessionVersion))
                        return SectlRefreshOutcome.Ended("session_changed");

                    await ApplyRotatedTokenAsync(rotated, current).ConfigureAwait(false);
                    return SectlRefreshOutcome.Success();
                }

                if (outcome.Status == SectlRefreshStatus.Ended)
                {
                    logger.LogWarning(
                        "SECTL refresh token 被服务端终态拒绝（{Code}）：{Description}；停止重试并要求重新授权。",
                        outcome.ErrorCode, outcome.Description);
                    ClearSession(outcome.ErrorCode ?? "invalid_grant", requiresReauthorization: true);
                    StateChanged?.Invoke(this, EventArgs.Empty);
                    return outcome;
                }

                var attemptLimit = outcome.NetworkUnknown ? 2 : 3;
                if (!outcome.Retryable || attempt >= attemptLimit)
                {
                    logger.LogWarning("SECTL 令牌刷新暂时不可用（{Code}），保留本地会话并等待下次重试。",
                        outcome.ErrorCode);
                    return outcome;
                }

                var delay = ComputeBackoff(outcome, attempt);
                logger.LogDebug("SECTL 令牌刷新暂不可用（{Code}），{DelayMs}ms 后重试第 {Attempt} 次。",
                    outcome.ErrorCode, (int)delay.TotalMilliseconds, attempt + 1);
                await Task.Delay(delay, CancellationToken.None).ConfigureAwait(false);

                if (await AdoptRotatedTokenAsync(refreshToken).ConfigureAwait(false) is { } rotatedAfterBackoff)
                    return rotatedAfterBackoff;
            }
        }
        finally
        {
            fileLock?.Dispose();
        }
    }

    /// <summary>
    ///     Adopts a newer pair written to the token file by another process, so two processes never
    ///     rotate the same single-use refresh token in sequence.
    /// </summary>
    private async Task<SectlRefreshOutcome?> AdoptRotatedTokenAsync(string usedRefreshToken)
    {
        var stored = await tokenStore.LoadAsync(CancellationToken.None).ConfigureAwait(false);
        if (stored is null || string.IsNullOrWhiteSpace(stored.AccessToken))
            return null;
        if (string.IsNullOrWhiteSpace(stored.RefreshToken)
            || string.Equals(stored.RefreshToken, usedRefreshToken, StringComparison.Ordinal))
            return null;

        SetSession(stored);
        logger.LogInformation("检测到其他进程已完成 SECTL 令牌轮换，复用磁盘上的新令牌。");
        return SectlRefreshOutcome.Success();
    }

    private async Task<SectlRefreshOutcome> SendRefreshRequestAsync(string refreshToken)
    {
        using var timeout = new CancellationTokenSource(RefreshRequestTimeout);
        try
        {
            var pair = await OAuth.RefreshAsync(refreshToken, deviceUuidStore.GetOrCreate(), timeout.Token)
                .ConfigureAwait(false);
            return SectlRefreshOutcome.Success(ToToken(pair));
        }
        catch (SectlApiException error)
        {
            return ClassifyRefreshFailure(error);
        }
        catch (JsonException)
        {
            return SectlRefreshOutcome.Unavailable("invalid_response");
        }
        catch (OperationCanceledException)
        {
            // The refresh request timed out: the server may or may not have rotated the pair.
            return SectlRefreshOutcome.NetworkFailure("timeout");
        }
        catch (HttpRequestException exception)
        {
            return SectlRefreshOutcome.NetworkFailure($"network_error: {exception.Message}");
        }
    }

    private static SectlRefreshOutcome ClassifyRefreshFailure(SectlApiException error)
    {
        var status = error.StatusCode!.Value;
        var code = error.Code;
        var description = error.Description;
        var retryAfter = error.RetryAfter;
        return status switch
        {
            // 400 invalid_grant means the stored refresh token was already used, revoked, or has
            // expired. Retrying the same value can never succeed, and doing so is what produces the
            // server-side reuse detection storm, so the session ends here.
            HttpStatusCode.BadRequest => SectlRefreshOutcome.Ended(code ?? "invalid_grant", description),
            HttpStatusCode.Unauthorized => SectlRefreshOutcome.Ended(code ?? "invalid_client", description),
            HttpStatusCode.TooManyRequests => SectlRefreshOutcome.RateLimited(code ?? "rate_limited", retryAfter),
            HttpStatusCode.ServiceUnavailable => SectlRefreshOutcome.ServiceUnavailable(code ?? "temporarily_unavailable", retryAfter),
            _ when (int)status >= 500 => SectlRefreshOutcome.ServiceUnavailable(code ?? $"http_{(int)status}", retryAfter),
            _ => SectlRefreshOutcome.Unavailable(code ?? $"http_{(int)status}")
        };
    }

    private async Task ApplyRotatedTokenAsync(SectlToken rotated, SectlToken previous)
    {
        var applied = rotated with
        {
            // A rotation always returns a new refresh token; falling back to the previous one keeps a
            // session alive if an older service build omits it.
            RefreshToken = string.IsNullOrWhiteSpace(rotated.RefreshToken) ? previous.RefreshToken : rotated.RefreshToken,
            UserId = rotated.UserId ?? previous.UserId,
            AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(ResolveAccessTokenLifetime(rotated)),
            RefreshTokenIssuedAt = previous.RefreshTokenIssuedAt
        };

        // 先落盘再用：刷新令牌单次使用，进程若在这两步之间崩溃，旧令牌已失效而新令牌尚未保存。
        try
        {
            await tokenStore.SaveAsync(applied).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The server has already rotated, so refusing the new pair would also cost this process
            // its session. Keep running on the in-memory pair and try to persist it again later.
            logger.LogError(exception, "SECTL 新令牌写入磁盘失败，本次仅在内存中继续使用。");
        }

        SetSession(applied);
        logger.LogInformation("SECTL 访问令牌已刷新并写入磁盘。");
    }

    private void SetSession(SectlToken token)
    {
        _token = token;
        RequiresReauthorization = false;
        Interlocked.Increment(ref _sessionVersion);
    }

    private void ClearSession(string reason, bool requiresReauthorization)
    {
        var wasSignedIn = _token is not null;
        Interlocked.Increment(ref _sessionVersion);
        _token = null;
        User = null;
        AvatarBytes = null;
        RequiresReauthorization = requiresReauthorization;
        tokenStore.Delete();
        if (wasSignedIn)
            logger.LogInformation("SECTL 会话已结束：{Reason}。", reason);
    }

    private static TimeSpan ComputeBackoff(SectlRefreshOutcome outcome, int attempt)
    {
        if (outcome.RetryAfter is { } hinted && hinted > TimeSpan.Zero)
            return hinted > MaximumBackoff ? MaximumBackoff : hinted;

        var baseDelay = outcome.ErrorCode is "rate_limited"
            ? TimeSpan.FromSeconds(1)
            : TimeSpan.FromMilliseconds(500);
        var scaled = baseDelay * Math.Pow(2, attempt - 1) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));
        return scaled > MaximumBackoff ? MaximumBackoff : scaled;
    }

    private static bool IsAccessTokenRevoked(string? description) =>
        description is not null && description.Contains("revoked", StringComparison.OrdinalIgnoreCase);

    private static int ResolveAccessTokenLifetime(SectlToken token) => token.ExpiresIn switch
    {
        // A negative lifetime is the service's own "never expires" constant; its documented response
        // already reports ten years instead, so this only guards a client that receives `-1` directly.
        < 0 => UnlimitedExpiresInSeconds,
        > 0 => token.ExpiresIn,
        _ => DefaultAccessTokenLifetimeSeconds
    };

    private static bool IsExpiringWithin(SectlToken token, TimeSpan lead) =>
        token.AccessTokenExpiresAt is { } expiresAt && expiresAt - DateTimeOffset.UtcNow <= lead;

    private static bool IsExpired(SectlToken token) =>
        token.AccessTokenExpiresAt is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow;

    /// <summary>
    ///     Reads the OAuth error body of a rejected request. The body is buffered by the content
    ///     implementation, so a caller that keeps the response can still read it afterwards.
    /// </summary>
    private static async Task<string?> ReadErrorDescriptionAsync(HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            return await OAuthClient.ReadErrorDescriptionAsync(response, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<byte[]?> GetAvatarBytesAsync(string? avatarUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(avatarUrl)
            || !Uri.TryCreate(avatarUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.GetLeftPart(UriPartial.Authority), ApiBaseUrl, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo))
            return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await httpClientFactory.CreateClient().SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        catch
        {
            return null;
        }
    }
    private static string BuildUserAgent() =>
        $"SecRandom/{GlobalConstants.Version} ({RuntimeInformation.OSDescription}; {Environment.MachineName})";

    /// <summary>How one refresh attempt ended, including whether retrying it can help.</summary>
    private enum SectlRefreshStatus
    {
        Succeeded,
        /// <summary>Rate limited or temporarily unavailable: back off and retry the same refresh.</summary>
        Transient,
        /// <summary>The credential is permanently refused: no retry can succeed.</summary>
        Ended
    }

    private readonly record struct SectlRefreshOutcome(
        SectlRefreshStatus Status,
        SectlToken? Token = null,
        string? ErrorCode = null,
        string? Description = null,
        bool Retryable = false,
        bool NetworkUnknown = false,
        TimeSpan? RetryAfter = null)
    {
        public static SectlRefreshOutcome Success(SectlToken? token = null) =>
            new(SectlRefreshStatus.Succeeded, Token: token);

        public static SectlRefreshOutcome Ended(string code, string? description = null) =>
            new(SectlRefreshStatus.Ended, ErrorCode: code, Description: description);

        public static SectlRefreshOutcome RateLimited(string code, TimeSpan? retryAfter) =>
            new(SectlRefreshStatus.Transient, ErrorCode: code, Retryable: true, RetryAfter: retryAfter);

        public static SectlRefreshOutcome ServiceUnavailable(string code, TimeSpan? retryAfter) =>
            new(SectlRefreshStatus.Transient, ErrorCode: code, Retryable: true, RetryAfter: retryAfter);

        public static SectlRefreshOutcome Unavailable(string code, bool retryable = true) =>
            new(SectlRefreshStatus.Transient, ErrorCode: code, Retryable: retryable);

        /// <summary>
        ///     The request never produced a usable answer (timeout or disconnect). The service may
        ///     already have rotated the pair, so the caller re-reads the token file before this
        ///     outcome is treated as a failure.
        /// </summary>
        public static SectlRefreshOutcome NetworkFailure(string code) =>
            new(SectlRefreshStatus.Transient, ErrorCode: code, Retryable: true, NetworkUnknown: true);
    }
}

public sealed record SectlToken(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("user_id")] string? UserId,
    [property: JsonPropertyName("expires_in")] int ExpiresIn)
{
    /// <summary>
    ///     Local expiry of <see cref="AccessToken" />, stamped when the pair is persisted. Files
    ///     written before this field existed leave it empty, which only means the token is refreshed
    ///     after a rejection instead of shortly before it expires.
    /// </summary>
    [JsonPropertyName("access_token_expires_at")]
    public DateTimeOffset? AccessTokenExpiresAt { get; init; }

    /// <summary>
    ///     When the pair was first authorized. Rotation keeps this value, because a rotation never
    ///     restarts the session; it is recorded for diagnostics only — the service expires nothing by
    ///     time, so it no longer bounds how long the client keeps refreshing.
    /// </summary>
    [JsonPropertyName("refresh_token_issued_at")]
    public DateTimeOffset? RefreshTokenIssuedAt { get; init; }
}

public sealed record SectlUser(
    [property: JsonPropertyName("user_id")] string? UserId,
    [property: JsonPropertyName("name")] string? UserName,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("avatar_url")] string? AvatarUrl)
{
    public string? ResolvedUserName => FirstNonBlank(UserName, Data?.UserName);
    public string? ResolvedUserId => FirstNonBlank(UserId, Data?.UserId);
    public string? ResolvedEmail => FirstNonBlank(Email, Data?.Email);
    public string? ResolvedAvatarUrl => FirstNonBlank(AvatarUrl, Data?.AvatarUrl);

    [JsonIgnore]
    public SectlUserData? Data { get; init; }

    public static SectlUser? TryParse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            return null;

        var data = payload.TryGetProperty("data", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? ReadFields(nested)
            : null;
        var direct = ReadFields(payload);
        return new SectlUser(direct.UserId, direct.UserName, direct.Email, direct.AvatarUrl)
        {
            Data = data
        };
    }

    private static SectlUserData ReadFields(JsonElement value) => new(
        ReadString(value, "user_id"),
        ReadString(value, "name"),
        ReadString(value, "email"),
        ReadString(value, "avatar_url"));

    private static string? ReadString(JsonElement value, string propertyName) =>
        value.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? FirstNonBlank(property.GetString())
            : null;

    private static string? FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
}

public sealed record SectlUserData(
    [property: JsonPropertyName("user_id")] string? UserId,
    [property: JsonPropertyName("name")] string? UserName,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("avatar_url")] string? AvatarUrl);
