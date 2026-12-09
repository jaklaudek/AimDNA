using System.Collections.Concurrent;
using System.Runtime.Versioning;
using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.GC;
using SteamKit2.GC.CSGO.Internal;
using SteamKit2.Internal;

namespace AimDNA.Ingest;

/// <summary>Credentials for a short SteamKit GC session (typically the main CS2 account; only while the game is closed).</summary>
public sealed record Cs2GcCredentials(
    string Username,
    string? Password,
    string? AccessToken,
    string? AuthCode,
    string? TwoFactorCode);

public sealed record Cs2GcResolveResult(bool Ok, string? DemoUrl, string? Message, string? NewAccessToken);

/// <summary>
/// Resolves a CS2 share code to a <c>replay*.valve.net</c> demo URL via Game Coordinator
/// (<c>MatchListRequestFullGameInfo</c>). Game Auth Code alone yields share codes; the CDN URL needs GC.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Cs2GcDemoResolver
{
    public const uint Cs2AppId = 730;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WelcomeTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(25);

    private readonly SemaphoreSlim _gate = new(1, 1);

    public static bool HasStoredSession(SecretStore secrets) =>
        !string.IsNullOrWhiteSpace(secrets.Get(SecretKeys.SteamGcUsername)) &&
        !string.IsNullOrWhiteSpace(secrets.Get(SecretKeys.SteamGcAccessToken));

    public static Cs2GcCredentials? TryReadStored(SecretStore secrets)
    {
        var user = secrets.Get(SecretKeys.SteamGcUsername);
        var token = secrets.Get(SecretKeys.SteamGcAccessToken);
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        return new Cs2GcCredentials(user, Password: null, AccessToken: token, AuthCode: null, TwoFactorCode: null);
    }

    public static void StoreSession(SecretStore secrets, string username, string refreshToken)
    {
        secrets.Set(SecretKeys.SteamGcUsername, username);
        secrets.Set(SecretKeys.SteamGcAccessToken, refreshToken);
    }

    public static void ClearSession(SecretStore secrets)
    {
        secrets.Set(SecretKeys.SteamGcUsername, null);
        secrets.Set(SecretKeys.SteamGcAccessToken, null);
    }

    /// <summary>
    /// Interactive Steam login (password + Steam Guard via console). Stores the refresh token in DPAPI.
    /// </summary>
    public async Task<(bool Ok, string Message)> LoginAndStoreAsync(
        SecretStore secrets,
        string username,
        string password,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => LoginBlocking(secrets, username, password, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<Cs2GcResolveResult> ResolveShareCodeAsync(
        string shareCode,
        Cs2GcCredentials credentials,
        CancellationToken ct = default)
    {
        if (!ShareCode.TryDecode(shareCode, out var data))
        {
            return Task.FromResult(new Cs2GcResolveResult(false, null, "Niepoprawny share code.", null));
        }

        return ResolveAsync(data, credentials, ct);
    }

    public async Task<Cs2GcResolveResult> ResolveAsync(
        ShareCodeData data,
        Cs2GcCredentials credentials,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ResolveBlocking(data, credentials, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static (bool Ok, string Message) LoginBlocking(
        SecretStore secrets,
        string username,
        string password,
        CancellationToken ct)
    {
        var client = new SteamClient();
        var manager = new CallbackManager(client);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? fatal = null;

        using var regs = new CallbackBag();
        regs.Add(manager.Subscribe<SteamClient.ConnectedCallback>(_ => connected.TrySetResult()));
        regs.Add(manager.Subscribe<SteamClient.DisconnectedCallback>(_ =>
        {
            fatal ??= "Rozłączono ze Steam CM.";
            connected.TrySetCanceled();
        }));

        client.Connect();
        try
        {
            PumpUntil(manager, connected.Task, ConnectTimeout, ct, "Steam CM");
        }
        catch (Exception ex)
        {
            client.Disconnect();
            return (false, fatal ?? ex.Message);
        }

        try
        {
            var auth = client.Authentication!;
            var session = auth.BeginAuthSessionViaCredentialsAsync(new AuthSessionDetails
            {
                Username = username,
                Password = password,
                IsPersistentSession = true,
                Authenticator = new UserConsoleAuthenticator(),
            }).GetAwaiter().GetResult();

            var poll = session.PollingWaitForResultAsync().GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(poll.RefreshToken))
            {
                client.Disconnect();
                return (false, "Steam nie zwrócił refresh tokenu.");
            }

            StoreSession(secrets, poll.AccountName ?? username, poll.RefreshToken);
            client.Disconnect();
            return (true, "Zapisano sesję GC (DPAPI) dla konta " + (poll.AccountName ?? username) + ".");
        }
        catch (Exception ex)
        {
            try { client.Disconnect(); } catch { /* ignore */ }
            return (false, "Logowanie Steam: " + ex.Message);
        }
    }

    private static Cs2GcResolveResult ResolveBlocking(
        ShareCodeData data,
        Cs2GcCredentials credentials,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(credentials.Username))
        {
            return new Cs2GcResolveResult(false, null, "Brak nazwy konta Steam do sesji GC.", null);
        }

        if (string.IsNullOrWhiteSpace(credentials.AccessToken) && string.IsNullOrWhiteSpace(credentials.Password))
        {
            return new Cs2GcResolveResult(false, null,
                "Brak sesji GC — uruchom: AimDNA.Starter.exe ingest gc-login --user <konto>", null);
        }

        var client = new SteamClient();
        var manager = new CallbackManager(client);
        var user = client.GetHandler<SteamUser>()!;
        var gc = client.GetHandler<SteamGameCoordinator>()!;

        string? accessToken = credentials.AccessToken;
        string? fatal = null;
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loggedOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var welcomed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var demoUrl = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var regs = new CallbackBag();
        regs.Add(manager.Subscribe<SteamClient.ConnectedCallback>(_ =>
        {
            user.LogOn(new SteamUser.LogOnDetails
            {
                Username = credentials.Username,
                Password = credentials.Password,
                AccessToken = credentials.AccessToken,
                AuthCode = credentials.AuthCode,
                TwoFactorCode = credentials.TwoFactorCode,
                ShouldRememberPassword = true,
            });
            connected.TrySetResult();
        }));
        regs.Add(manager.Subscribe<SteamClient.DisconnectedCallback>(cb =>
        {
            if (!loggedOn.Task.IsCompleted)
            {
                fatal ??= cb.UserInitiated ? "Rozłączono ze Steam przed logowaniem." : "Utrata połączenia ze Steam CM.";
                loggedOn.TrySetCanceled();
            }

            welcomed.TrySetCanceled();
            demoUrl.TrySetCanceled();
        }));
        regs.Add(manager.Subscribe<SteamUser.LoggedOnCallback>(cb =>
        {
            if (cb.Result != EResult.OK)
            {
                fatal = $"Logowanie Steam: {cb.Result}";
                loggedOn.TrySetCanceled();
                return;
            }

            var play = new ClientMsgProtobuf<CMsgClientGamesPlayed>(EMsg.ClientGamesPlayed);
            play.Body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed { game_id = Cs2AppId });
            client.Send(play);

            var hello = new ClientGCMsgProtobuf<SteamKit2.GC.CSGO.Internal.CMsgClientHello>(
                (uint)EGCBaseClientMsg.k_EMsgGCClientHello);
            hello.Body.version = 2000244;
            gc.Send(hello, Cs2AppId);
            loggedOn.TrySetResult();
        }));
        regs.Add(manager.Subscribe<SteamGameCoordinator.MessageCallback>(cb =>
        {
            if (cb.AppID != Cs2AppId)
            {
                return;
            }

            var msg = cb.Message;
            var type = msg.MsgType & ~0x80000000u;
            if (type == (uint)EGCBaseClientMsg.k_EMsgGCClientWelcome)
            {
                welcomed.TrySetResult();
                return;
            }

            if (type != (uint)ECsgoGCMsg.k_EMsgGCCStrike15_v2_MatchList || !msg.IsProto)
            {
                return;
            }

            try
            {
                var parsed = new ClientGCMsgProtobuf<CMsgGCCStrike15_v2_MatchList>(msg);
                demoUrl.TrySetResult(Cs2MatchListDemoUrl.Extract(parsed.Body));
            }
            catch (Exception ex)
            {
                demoUrl.TrySetException(ex);
            }
        }));

        client.Connect();
        try
        {
            PumpUntil(manager, connected.Task, ConnectTimeout, ct, "Steam CM");
            PumpUntil(manager, loggedOn.Task, ConnectTimeout, ct, "logowanie Steam");
            PumpUntil(manager, welcomed.Task, WelcomeTimeout, ct, "GC ClientWelcome");
        }
        catch (Exception ex)
        {
            TryLogOff(user, client);
            return new Cs2GcResolveResult(false, null,
                fatal ?? ("Sesja Steam/GC: " + ex.Message +
                          ". Użyj konta z CS2; nie łącz GC gdy gra działa na tym samym koncie."),
                accessToken);
        }

        var req = new ClientGCMsgProtobuf<CMsgGCCStrike15_v2_MatchListRequestFullGameInfo>(
            (uint)ECsgoGCMsg.k_EMsgGCCStrike15_v2_MatchListRequestFullGameInfo);
        req.Body.matchid = data.MatchId;
        req.Body.outcomeid = data.ReservationId;
        req.Body.token = data.Token;
        gc.Send(req, Cs2AppId);

        string? url;
        try
        {
            url = PumpUntil(manager, demoUrl.Task, MatchTimeout, ct, "MatchList z GC");
        }
        catch (Exception ex)
        {
            TryLogOff(user, client);
            return new Cs2GcResolveResult(false, null, "GC nie zwrócił MatchList: " + ex.Message, accessToken);
        }

        TryLogOff(user, client);

        return url is null
            ? new Cs2GcResolveResult(false, null, "GC nie zwrócił URL demo (mecz wygasł albo zła odpowiedź).", accessToken)
            : new Cs2GcResolveResult(true, url, null, accessToken);
    }

    private static T PumpUntil<T>(CallbackManager manager, Task<T> task, TimeSpan timeout, CancellationToken ct, string what)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!task.IsCompleted)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timeout: " + what);
            }

            manager.RunWaitCallbacks(TimeSpan.FromMilliseconds(200));
        }

        if (task.IsCanceled)
        {
            throw new OperationCanceledException("Anulowano: " + what);
        }

        if (task.IsFaulted)
        {
            throw task.Exception!.GetBaseException();
        }

        return task.Result;
    }

    private static void PumpUntil(CallbackManager manager, Task task, TimeSpan timeout, CancellationToken ct, string what) =>
        PumpUntil(manager, task.ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                throw t.Exception!.GetBaseException();
            }

            if (t.IsCanceled)
            {
                throw new OperationCanceledException();
            }

            return true;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default), timeout, ct, what);

    private static void TryLogOff(SteamUser user, SteamClient client)
    {
        try { user.LogOff(); } catch { /* ignore */ }
        try { client.Disconnect(); } catch { /* ignore */ }
    }

    private sealed class CallbackBag : IDisposable
    {
        private readonly ConcurrentBag<IDisposable> _items = new();
        public void Add(IDisposable d) => _items.Add(d);
        public void Dispose()
        {
            foreach (var d in _items)
            {
                d.Dispose();
            }
        }
    }
}
