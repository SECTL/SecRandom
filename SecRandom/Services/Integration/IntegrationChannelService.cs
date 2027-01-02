using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Services.Notification;
using SecRandom.Shared;
using NotificationResources = SecRandom.Langs.SettingsPages.Notification.Resources;

namespace SecRandom.Services.Integration;

/// <summary>
///     Official SDK discovery and result delivery. The service owns only local IPC and persistence;
///     newly discovered channels are exposed to the settings page for explicit matching.
/// </summary>
public sealed class IntegrationChannelService(
    IPluginEventBus eventBus,
    ILogger<IntegrationChannelService> logger,
    MainConfigHandler configHandler) : IHostedService, IDisposable
{
    internal const string OfficialPackageId = "SecRandom.Integration.Client";
    private const string AppId = "secrandom.app";
    private const int NotificationAnimationDurationMs = 900;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly object _gate = new();
    private readonly object _saveGate = new();
    private readonly string _directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SecRandom", "integrations");
    private readonly string _channelsPath = Utils.GetFilePath("config", "integration-channels.json");
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, IntegrationChannel> _channels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IntegrationChannel> _pendingChannels = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenInstances = new(StringComparer.Ordinal);
    private readonly HashSet<string> _offlineChannels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkageLeaseRequest> _leases = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, Task<bool>> _pendingResults = new(StringComparer.Ordinal);
    private readonly Func<IntegrationChannel, JsonElement, Task<bool>>? _resultSender;
    private IDisposable? _drawSubscription;
    private Task? _serverTask;
    private Task? _discoveryTask;
    private string? _hostManifestPath;
    private int _discoveryRunning;

    internal IntegrationChannelService(IPluginEventBus eventBus, ILogger<IntegrationChannelService> logger,
        MainConfigHandler configHandler, string discoveryDirectory, string channelsPath,
        Func<IntegrationChannel, JsonElement, Task<bool>>? resultSender = null)
        : this(eventBus, logger, configHandler)
    {
        _directory = discoveryDirectory;
        _channelsPath = channelsPath;
        _resultSender = resultSender;
    }

    public string HostPipeName { get; } = "SecRandom_Integration_Host_" + Guid.NewGuid().ToString("N")[..16];
    public event Action? Changed;
    public event Action<IntegrationChannel>? ChannelDiscovered;
    public IReadOnlyList<IntegrationChannel> Channels
    {
        get { lock (_gate) return _channels.Values.OrderBy(x => x.EffectiveName, StringComparer.CurrentCultureIgnoreCase).ToArray(); }
    }

    public IReadOnlyList<IntegrationChannel> PendingChannels
    {
        get { lock (_gate) return _pendingChannels.Values.OrderBy(x => x.EffectiveName, StringComparer.CurrentCultureIgnoreCase).ToArray(); }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        LoadChannels();
        WriteHostManifest();
        _drawSubscription = eventBus.Subscribe<HostEvents.DrawCompleted>(OnDrawCompleted);
        _serverTask = Task.Run(() => HostPipeLoopAsync(_cts.Token), CancellationToken.None);
        _discoveryTask = Task.Run(() => DiscoveryLoopAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _drawSubscription?.Dispose();
        _drawSubscription = null;
        _cts.Cancel();
        Task[] pending;
        lock (_gate) pending = [.. _pendingResults.Values];
        try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException) { }
        if (_serverTask is not null)
        {
            try { await _serverTask.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException) { }
        }
        if (_discoveryTask is not null)
        {
            try { await _discoveryTask.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException) { }
        }
        if (_hostManifestPath is not null)
        {
            try { File.Delete(_hostManifestPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        ReleaseAllLeases();
    }

    public void Dispose() => _cts.Dispose();

    public void DiscoverNow()
    {
        if (Interlocked.Exchange(ref _discoveryRunning, 1) != 0)
            return;

        try
        {
            var changed = false;
            var pendingChanged = false;
            var now = DateTimeOffset.UtcNow;
            foreach (var manifest in ReadManifests())
            {
                if (!VerifyOfficialManifest(manifest))
                    continue;

                IntegrationChannel? discovered = null;
                lock (_gate)
                {
                    if (_channels.TryGetValue(manifest.AppId, out var approved))
                    {
                        var pendingKey = GetInstanceKey(manifest.AppId, manifest.InstanceId);
                        pendingChanged |= _pendingChannels.Remove(pendingKey);
                        changed |= approved.ProcessId != manifest.ProcessId
                                   || !string.Equals(approved.InstanceId, manifest.InstanceId, StringComparison.Ordinal)
                                   || !string.Equals(approved.Endpoint, manifest.Endpoint, StringComparison.Ordinal)
                                   || !string.Equals(approved.DisplayName, manifest.DisplayName, StringComparison.Ordinal)
                                   || !string.Equals(approved.SdkVersion, manifest.SdkVersion, StringComparison.Ordinal)
                                   || !(approved.Capabilities ?? []).SequenceEqual(GetCapabilities(manifest), StringComparer.Ordinal);
                        changed |= _offlineChannels.Remove(manifest.AppId);
                        _channels[manifest.AppId] = approved with
                        {
                            DisplayName = manifest.DisplayName,
                            Endpoint = manifest.Endpoint,
                            ProcessId = manifest.ProcessId,
                            InstanceId = manifest.InstanceId,
                            SdkVersion = manifest.SdkVersion,
                            Capabilities = GetCapabilities(manifest),
                            LastSeen = now
                        };
                        continue;
                    }

                    var key = GetInstanceKey(manifest.AppId, manifest.InstanceId);
                    if (_pendingChannels.TryGetValue(key, out var pending))
                    {
                        pendingChanged |= pending.DisplayName != manifest.DisplayName
                                          || pending.SdkVersion != manifest.SdkVersion
                                          || pending.Endpoint != manifest.Endpoint
                                          || pending.ProcessId != manifest.ProcessId
                                          || !(pending.Capabilities ?? []).SequenceEqual(GetCapabilities(manifest), StringComparer.Ordinal);
                        _pendingChannels[key] = pending with
                        {
                            DisplayName = manifest.DisplayName,
                            SdkVersion = manifest.SdkVersion,
                            Endpoint = manifest.Endpoint,
                            ProcessId = manifest.ProcessId,
                            Capabilities = GetCapabilities(manifest),
                            LastSeen = now
                        };
                        continue;
                    }

                    if (!_seenInstances.Add(key))
                        continue;

                    foreach (var pendingKey in _pendingChannels.Keys
                                 .Where(pendingKey => pendingKey.StartsWith(manifest.AppId + "\n", StringComparison.Ordinal))
                                 .ToArray())
                        _pendingChannels.Remove(pendingKey);

                    discovered = new IntegrationChannel(manifest.AppId, manifest.DisplayName, manifest.SdkVersion,
                        manifest.Endpoint, manifest.ProcessId, manifest.InstanceId, now, now)
                    {
                        Capabilities = GetCapabilities(manifest)
                    };
                    _pendingChannels[key] = discovered;
                    pendingChanged = true;
                }

                ChannelDiscovered?.Invoke(discovered!);
            }

            lock (_gate)
            {
                foreach (var channel in _channels.Values)
                {
                    if (now - channel.LastSeen > TimeSpan.FromSeconds(8))
                        changed |= _offlineChannels.Add(channel.AppId);
                }

                foreach (var entry in _pendingChannels
                             .Where(entry => now - entry.Value.LastSeen > TimeSpan.FromSeconds(8))
                             .ToArray())
                {
                    _pendingChannels.Remove(entry.Key);
                    _seenInstances.Remove(entry.Key);
                    pendingChanged = true;
                }
            }

            if (changed)
                SaveChannels();

            if (changed || pendingChanged)
                Changed?.Invoke();
        }
        finally
        {
            Volatile.Write(ref _discoveryRunning, 0);
        }
    }

    public bool ApprovePending(IntegrationChannel channel)
    {
        var manifest = ReadManifests().FirstOrDefault(candidate =>
            candidate.AppId == channel.AppId
            && candidate.ProcessId == channel.ProcessId
            && candidate.InstanceId == channel.InstanceId
            && candidate.Endpoint == channel.Endpoint
            && candidate.SdkVersion == channel.SdkVersion
            && candidate.DisplayName == channel.DisplayName
            && GetCapabilities(candidate).SequenceEqual(channel.Capabilities, StringComparer.Ordinal));
        if (manifest is null || !VerifyOfficialManifest(manifest))
            return false;

        var approvedAt = DateTimeOffset.UtcNow;
        var approvedChannel = channel with
        {
            DisplayName = manifest.DisplayName,
            Capabilities = GetCapabilities(manifest),
            ApprovedAt = approvedAt,
            LastSeen = approvedAt
        };

        lock (_gate)
        {
            var key = GetInstanceKey(channel.AppId, channel.InstanceId);
            if (!_pendingChannels.TryGetValue(key, out var pending)
                || pending.ProcessId != channel.ProcessId
                || pending.Endpoint != channel.Endpoint
                || pending.SdkVersion != channel.SdkVersion)
                return false;

            _channels[channel.AppId] = approvedChannel;
            _pendingChannels.Remove(key);
            // Only dismissed instances should stay hidden if the user unpairs a running app.
            _seenInstances.Remove(key);
        }
        SaveChannels();
        Changed?.Invoke();
        return true;
    }

    public bool DismissPending(IntegrationChannel channel)
    {
        bool removed;
        lock (_gate)
            removed = _pendingChannels.Remove(GetInstanceKey(channel.AppId, channel.InstanceId));

        if (removed)
            Changed?.Invoke();
        return removed;
    }

    public bool Remove(string appId)
    {
        bool removed;
        lock (_gate)
        {
            removed = _channels.Remove(appId);
            _offlineChannels.Remove(appId);
        }
        if (removed)
        {
            ReleaseLeasesFor(appId);
            SaveChannels();
            Changed?.Invoke();
        }
        return removed;
    }

    public bool SetEnabled(string appId, bool enabled)
    {
        var changed = false;
        lock (_gate)
        {
            if (!_channels.TryGetValue(appId, out var channel))
                return false;
            if (channel.Enabled != enabled)
            {
                _channels[appId] = channel with { Enabled = enabled };
                changed = true;
            }
        }

        if (changed)
        {
            SaveChannels();
            Changed?.Invoke();
        }
        return true;
    }

    public bool SetLinkageEnabled(string appId, bool enabled)
    {
        var changed = false;
        lock (_gate)
        {
            if (!_channels.TryGetValue(appId, out var channel))
                return false;
            if (channel.LinkageEnabled != enabled)
            {
                _channels[appId] = channel with { LinkageEnabled = enabled };
                changed = true;
            }
        }

        if (!enabled)
            ReleaseLeasesFor(appId);
        if (changed)
        {
            SaveChannels();
            Changed?.Invoke();
        }
        return true;
    }

    public bool SetCustomName(string appId, string? customName)
    {
        var changed = false;
        lock (_gate)
        {
            if (!_channels.TryGetValue(appId, out var channel))
                return false;

            var normalized = NormalizeCustomName(customName);
            if (!string.Equals(channel.CustomName, normalized, StringComparison.Ordinal))
            {
                _channels[appId] = channel with { CustomName = normalized };
                changed = true;
            }
        }

        if (changed)
        {
            SaveChannels();
            Changed?.Invoke();
        }
        return true;
    }

    public bool IsOnline(IntegrationChannel channel) =>
        IsProcessAlive(channel.ProcessId)
        && DateTimeOffset.UtcNow - channel.LastSeen <= TimeSpan.FromSeconds(8);

    public bool SupportsFloatingWindowButton(string appId)
    {
        lock (_gate)
            return _channels.TryGetValue(appId, out var channel) && channel.SupportsFloatingWindowButton;
    }

    public async Task<bool> InvokeFloatingWindowButtonAsync(string appId)
    {
        IntegrationChannel? channel;
        lock (_gate)
            _channels.TryGetValue(appId, out channel);

        if (channel is null || !channel.SupportsFloatingWindowButton || !IsOnline(channel))
            return false;

        try
        {
            var manifest = ReadManifests().FirstOrDefault(candidate =>
                string.Equals(candidate.AppId, channel.AppId, StringComparison.Ordinal)
                && candidate.ProcessId == channel.ProcessId
                && string.Equals(candidate.InstanceId, channel.InstanceId, StringComparison.Ordinal)
                && string.Equals(candidate.Endpoint, channel.Endpoint, StringComparison.Ordinal));
            if (manifest is null
                || !VerifyOfficialManifest(manifest)
                || !HasCapability(manifest.Capabilities, IntegrationProtocol.FloatingButtonInvoke))
                return false;

            return await SendRequestAsync(manifest, IntegrationProtocol.FloatingButtonInvoke, null, _cts.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "Floating-window button invocation failed for {AppId}.", appId);
            return false;
        }
    }

    private async Task DiscoveryLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                DiscoverNow();
                RemoveDeadLeases();
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogDebug(exception, "Integration discovery failed."); }
        }
    }

    private async Task HostPipeLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(HostPipeName, PipeDirection.InOut, 8,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                await HandleHostRequestAsync(server, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (IOException) { }
            catch (Exception exception) { logger.LogDebug(exception, "Integration host pipe failed."); }
        }
    }

    private async Task HandleHostRequestAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(server, StrictUtf8, false, 4096, true);
        await using var writer = new StreamWriter(server, StrictUtf8, 4096, true);
        var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (line is null || Encoding.UTF8.GetByteCount(line) > IntegrationProtocol.MaxFrameBytes)
        {
            await WriteResponseAsync(writer, null, null, new IntegrationError("invalid_request", "Invalid frame.")).ConfigureAwait(false);
            return;
        }

        IntegrationFrame? request;
        try { request = JsonSerializer.Deserialize<IntegrationFrame>(line, IntegrationJson.Options); }
        catch (JsonException) { request = null; }
        if (request is null || request.Version != IntegrationProtocol.Version || request.Type != "rpc")
        {
            await WriteResponseAsync(writer, request?.Id, null, new IntegrationError("invalid_request", "Invalid request.")).ConfigureAwait(false);
            return;
        }

        if (request.Method is "system.ping")
        {
            await WriteResponseAsync(writer, request.Id, new { pong = true }, null).ConfigureAwait(false);
            return;
        }

        if (request.Method is "linkage.acquire" or "linkage.release"
            && request.Params is { ValueKind: JsonValueKind.Object } parameters)
        {
            var linkage = parameters.Deserialize<LinkageLeaseRequest>(IntegrationJson.Options);
            if (linkage is null || string.IsNullOrWhiteSpace(linkage.LeaseId))
            {
                await WriteResponseAsync(writer, request.Id, null,
                    new IntegrationError("invalid_request", "A linkage lease is required.")).ConfigureAwait(false);
                return;
            }

            if (request.Method == "linkage.acquire")
            {
                if (!IsPipeClientProcess(server, linkage.ProcessId))
                {
                    await WriteResponseAsync(writer, request.Id, null,
                        new IntegrationError("authorization_denied", "The SDK channel is not approved.")).ConfigureAwait(false);
                    return;
                }

                bool approved;
                lock (_gate)
                {
                    approved = IsApprovedRequester(linkage);
                    if (approved)
                    {
                        _leases[linkage.LeaseId] = linkage;
                        // Queue acquisition under the same gate as removal/revocation so their
                        // UI dispatcher callbacks preserve the lease's state transition order.
                        App.AcquireIntegrationLinkage(linkage.LeaseId);
                    }
                }
                if (!approved)
                {
                    await WriteResponseAsync(writer, request.Id, null,
                        new IntegrationError("authorization_denied", "The SDK channel is not approved.")).ConfigureAwait(false);
                    return;
                }
            }
            else
            {
                if (!IsOwnedLease(linkage) || !IsPipeClientProcess(server, linkage.ProcessId))
                {
                    await WriteResponseAsync(writer, request.Id, null,
                        new IntegrationError("authorization_denied", "The linkage lease does not belong to this process.")).ConfigureAwait(false);
                    return;
                }
                lock (_gate) _leases.Remove(linkage.LeaseId);
                App.ReleaseIntegrationLinkage(linkage.LeaseId);
            }

            await WriteResponseAsync(writer, request.Id, new { accepted = true }, null).ConfigureAwait(false);
            return;
        }

        await WriteResponseAsync(writer, request.Id, null,
            new IntegrationError("unsupported_method", "The method is not supported.")).ConfigureAwait(false);
    }

    private void OnDrawCompleted(HostEvents.DrawCompleted completed) => _ = ForwardDrawCompletedAsync(completed);

    internal async Task<bool> ForwardDrawCompletedAsync(HostEvents.DrawCompleted completed)
    {
        var type = ResolveNotificationSettingsType(completed);
        if (type is null) return false;
        var config = configHandler.Data;
        var basic = config.GetOverrideNotificationSettings(type.Value, OverridableNotificationSettingsType.Basic);
        var service = config.GetOverrideNotificationSettings(type.Value, OverridableNotificationSettingsType.Service);
        var result = CreateResult(completed, type.Value, basic, service);
        if (result is null) return false;

        var delivered = await SendResultToSelectedChannelsAsync(service, result).ConfigureAwait(false);
        if (!delivered && !_cts.IsCancellationRequested && service.UseBuiltInOnServiceFailure
            && !service.UsesBuiltInNotificationService && !service.UsesFullscreenNotificationService
            && !service.UsesCapsuleNotificationService)
        {
            var names = result.Members.Select(member => member.Name).ToArray();
            Dispatcher.UIThread.Post(() => IAppHost.TryGetService<NotificationService>()?
                .ShowIntegrationFallback(type.Value, names, basic, service));
        }
        return delivered;
    }

    private static IntegrationResult? CreateResult(HostEvents.DrawCompleted completed,
        NotificationSettingsType type, NotificationChannelSettings basic, NotificationChannelSettings service)
    {
        var lottery = type == NotificationSettingsType.Lottery ||
                      type == NotificationSettingsType.QuickDraw && completed.Prizes.Count > 0;
        var count = lottery ? completed.Prizes.Count : completed.Students.Count;
        if (count == 0 || !service.HasIntegrationNotificationTargets || !basic.Enabled
            || service.UseMainWindowWhenExceedThreshold && count > Math.Clamp(service.MainWindowDisplayThreshold, 1, 100))
            return null;

        // 动画仅为展示提示，接收端只拿到本次已提交的结果，不传候选池或中间帧。
        var members = lottery
            ? completed.Prizes.Select(p => new IntegrationMember(p.RecordId.ToString("N"),
                string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name, null, null, p.Exists, p.Weight)).ToArray()
            : completed.Students.Select(s => new IntegrationMember(s.RecordId.ToString("N"),
                string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name, s.Gender, s.Group, s.Exists, 1)).ToArray();
        return new IntegrationResult(completed.RoundId,
            completed.IsNumberDraw ? NumberTickets.RecordScope : lottery ? completed.PrizeListName : completed.ListName,
            completed.IsNumberDraw ? 0 : completed.DrawType switch { DrawType.Random => 0, DrawType.Fair => 1, _ => null },
            members, new DateTimeOffset(completed.DrawTime).ToUniversalTime(), completed.RoundId, AppId,
            lottery ? 1 : 0, basic.Animation ? new IntegrationAnimation(NotificationAnimationDurationMs, completed.IsNumberDraw) : null,
            completed.IsNumberDraw ? "number" : type switch
            {
                NotificationSettingsType.QuickDraw => "quick",
                NotificationSettingsType.Lottery => "lottery",
                _ => "roll_call"
            });
    }

    internal Task<bool> SendTestNotificationAsync(NotificationSettingsType type, NotificationChannelSettings service,
        IReadOnlyList<string> names, bool animate)
    {
        var id = "test-" + Guid.NewGuid().ToString("N");
        var members = names.Select(name => new IntegrationMember(Guid.NewGuid().ToString("N"), name,
            null, null, true, 1)).ToArray();
        var result = new IntegrationResult(id, NotificationResources.M_NotificationTestClass, 0, members,
            DateTimeOffset.UtcNow, id, AppId, type == NotificationSettingsType.Lottery ? 1 : 0,
            animate ? new IntegrationAnimation(NotificationAnimationDurationMs, false) : null, "test");
        return SendResultToSelectedChannelsAsync(service, result);
    }

    private async Task<bool> SendResultToSelectedChannelsAsync(NotificationChannelSettings serviceSettings,
        IntegrationResult result)
    {
        // The legacy selection contains only built-in destinations. Pairing alone never selects a receiver.
        var targets = serviceSettings.EffectiveNotificationServiceTargets.ToHashSet(StringComparer.Ordinal);
        var channels = Channels.Where(channel => channel.Enabled && channel.SupportsNotificationResults
            && targets.Contains(NotificationChannelSettings.GetIntegrationNotificationTarget(channel.AppId))).ToArray();
        if (channels.Length == 0)
            return false;

        var payload = JsonSerializer.SerializeToElement(result, IntegrationJson.Options);
        var receipts = await Task.WhenAll(channels.Select(channel => EnqueueResultAsync(channel, payload)))
            .ConfigureAwait(false);
        return receipts.Any(accepted => accepted);
    }

    private async Task<bool> EnqueueResultAsync(IntegrationChannel channel, JsonElement payload)
    {
        // 进程模块枚举、程序集验签和管道连接都不能占用抽取线程。同一接收端按提交顺序送达。
        Task<bool> delivery;
        lock (_gate)
        {
            if (_cts.IsCancellationRequested) return false;
            var previous = _pendingResults.GetValueOrDefault(channel.AppId);
            var token = _cts.Token;
            delivery = Task.Run(async () =>
            {
                try
                {
                    if (previous is not null) await previous.ConfigureAwait(false);
                    if (token.IsCancellationRequested) return false;
                    var send = _resultSender is null
                        ? VerifyAndSendResultAsync(channel, payload, token)
                        : _resultSender(channel, payload);
                    return await send.ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    logger.LogDebug(exception, "Integration result delivery failed for {AppId}.", channel.AppId);
                    return false;
                }
            });
            _pendingResults[channel.AppId] = delivery;
        }
        try { return await delivery.ConfigureAwait(false); }
        finally
        {
            lock (_gate)
                if (_pendingResults.GetValueOrDefault(channel.AppId) == delivery)
                    _pendingResults.Remove(channel.AppId);
        }
    }

    private Task<bool> VerifyAndSendResultAsync(IntegrationChannel channel, JsonElement payload, CancellationToken token)
    {
        var manifest = ReadManifests().FirstOrDefault(candidate =>
            candidate.AppId == channel.AppId && candidate.ProcessId == channel.ProcessId
            && candidate.InstanceId == channel.InstanceId && candidate.Endpoint == channel.Endpoint);
        if (manifest is null || !VerifyOfficialManifest(manifest)
            || !HasCapability(manifest.Capabilities, IntegrationProtocol.NotificationResult))
            return Task.FromResult(false);

        return SendRequestAsync(manifest, IntegrationProtocol.NotificationResult, payload, token);
    }

    private static async Task<bool> SendRequestAsync(IntegrationManifest manifest, string method, JsonElement? payload,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var pipe = new NamedPipeClientStream(".", manifest.Endpoint, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        if (!TryGetPipePeerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), localIsServer: false,
                out var serverProcessId)
            || serverProcessId != (uint)manifest.ProcessId)
            throw new IOException("The SDK pipe belongs to a different process.");

        var requestId = Guid.NewGuid().ToString("N");
        using var writer = new StreamWriter(pipe, StrictUtf8, 4096, true);
        using var reader = new StreamReader(pipe, StrictUtf8, false, 4096, true);
        var request = new IntegrationFrame(IntegrationProtocol.Version, "rpc", requestId, method, payload);
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IntegrationJson.Options).AsMemory(), timeout.Token)
            .ConfigureAwait(false);
        await writer.FlushAsync(timeout.Token).ConfigureAwait(false);
        var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
        if (line is null || Encoding.UTF8.GetByteCount(line) > IntegrationProtocol.MaxFrameBytes)
            return false;

        var response = JsonSerializer.Deserialize<IntegrationFrame>(line, IntegrationJson.Options);
        return response is { Version: IntegrationProtocol.Version, Type: "rpc", Error: null }
               && string.Equals(response.Id, requestId, StringComparison.Ordinal)
               && response.Result is JsonElement result
               && result.ValueKind == JsonValueKind.Object
               && result.TryGetProperty("accepted", out var accepted)
               && accepted.ValueKind == JsonValueKind.True;
    }

    private static NotificationSettingsType? ResolveNotificationSettingsType(HostEvents.DrawCompleted completed) =>
        completed.Channel switch
        {
            DrawPresentationChannel.RollCall => NotificationSettingsType.RollCall,
            DrawPresentationChannel.QuickDraw => NotificationSettingsType.QuickDraw,
            DrawPresentationChannel.Lottery => NotificationSettingsType.Lottery,
            DrawPresentationChannel.RemoteDraw or DrawPresentationChannel.MobileDraw =>
                completed.Prizes.Count > 0 ? NotificationSettingsType.Lottery : NotificationSettingsType.RollCall,
            _ => null
        };

    private static IReadOnlyList<string> GetCapabilities(IntegrationManifest manifest) =>
        manifest.Capabilities?.Where(capability => !string.IsNullOrWhiteSpace(capability))
            .Distinct(StringComparer.Ordinal).ToArray() ?? [];

    private static bool HasCapability(IReadOnlyList<string>? capabilities, string capability) =>
        capabilities?.Contains(capability, StringComparer.Ordinal) == true;

    private void RemoveDeadLeases()
    {
        string[] dead;
        lock (_gate) dead = _leases.Values.Where(x => !IsProcessAlive(x.ProcessId)).Select(x => x.LeaseId).ToArray();
        foreach (var leaseId in dead)
        {
            lock (_gate) _leases.Remove(leaseId);
            App.ReleaseIntegrationLinkage(leaseId);
        }
    }

    private void ReleaseAllLeases()
    {
        string[] leases;
        lock (_gate) { leases = _leases.Keys.ToArray(); _leases.Clear(); }
        foreach (var lease in leases) App.ReleaseIntegrationLinkage(lease);
    }

    private IReadOnlyList<IntegrationManifest> ReadManifests()
    {
        if (!Directory.Exists(_directory)) return [];
        var manifests = new List<IntegrationManifest>();
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            if (string.Equals(Path.GetFileName(file), "host.json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var manifest = JsonSerializer.Deserialize<IntegrationManifest>(File.ReadAllText(file), IntegrationJson.Options);
                if (manifest is not null) manifests.Add(manifest);
            }
            catch (Exception exception) when (exception is IOException or JsonException) { }
        }
        return manifests;
    }

    private bool VerifyOfficialManifest(IntegrationManifest manifest)
    {
        if (manifest.Protocol != IntegrationProtocol.Name || string.IsNullOrWhiteSpace(manifest.AppId)
            || string.IsNullOrWhiteSpace(manifest.DisplayName) || string.IsNullOrWhiteSpace(manifest.InstanceId)
            || string.IsNullOrWhiteSpace(manifest.Endpoint) || !IsValidEndpoint(manifest.Endpoint)
            || !IsProcessAlive(manifest.ProcessId) || string.IsNullOrWhiteSpace(manifest.PublisherProof))
            return false;
        try
        {
            var proof = JsonSerializer.Deserialize<OfficialSdkProof>(manifest.PublisherProof, IntegrationJson.Options);
            if (proof is null || proof.PackageId != OfficialPackageId || proof.SdkVersion != manifest.SdkVersion)
                return false;
            var key = typeof(IntegrationChannelService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(x => x.Key == "SecRandomIntegrationPublicKey")?.Value;
            if (!VerifyProof(proof, key)) return false;
            using var process = Process.GetProcessById(manifest.ProcessId);
            // Check the usual SDK file first. A renamed assembly still needs the same signed digest.
            foreach (var module in process.Modules.Cast<ProcessModule>().OrderByDescending(module =>
                         string.Equals(module.ModuleName, OfficialPackageId + ".dll", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(module.FileName)) continue;
                    using var file = File.OpenRead(module.FileName);
                    if (Convert.ToHexString(SHA256.HashData(file)).Equals(
                            proof.AssemblySha256, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException or CryptographicException
                                             or ArgumentException or InvalidOperationException or NotSupportedException
                                             or System.ComponentModel.Win32Exception)
        {
            logger.LogDebug(exception, "SDK manifest verification failed for {AppId}.", manifest.AppId);
        }
        return false;
    }

    internal static bool VerifyProof(OfficialSdkProof proof, string? publicKey)
    {
        if (proof.PackageId != OfficialPackageId || string.IsNullOrWhiteSpace(proof.SdkVersion)
            || string.IsNullOrWhiteSpace(proof.AssemblySha256) || string.IsNullOrWhiteSpace(proof.Signature)
            || string.IsNullOrWhiteSpace(publicKey) || proof.AssemblySha256.Length != 64 ||
            proof.AssemblySha256.Any(x => !Uri.IsHexDigit(x))) return false;
        var canonical = $"secrandom.integration-sdk/v1\n{proof.PackageId}\n{proof.SdkVersion}\n{proof.AssemblySha256.ToLowerInvariant()}";
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return ecdsa.VerifyData(Encoding.UTF8.GetBytes(canonical), Convert.FromBase64String(proof.Signature), HashAlgorithmName.SHA256);
        }
        catch (FormatException) { return false; }
        catch (CryptographicException) { return false; }
    }

    private void LoadChannels()
    {
        try
        {
            var loaded = File.Exists(_channelsPath)
                ? JsonSerializer.Deserialize<List<IntegrationChannel>>(File.ReadAllText(_channelsPath), IntegrationJson.Options)
                : null;
            if (loaded is null) return;
            lock (_gate) foreach (var channel in loaded.Where(x => !string.IsNullOrWhiteSpace(x.AppId))) _channels[channel.AppId] = channel;
        }
        catch (Exception exception) when (exception is IOException or JsonException) { logger.LogWarning(exception, "Unable to load integration channels."); }
    }

    private void SaveChannels()
    {
        lock (_saveGate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_channelsPath)!);
                IntegrationChannel[] channels;
                lock (_gate) channels = _channels.Values.ToArray();
                var temporary = _channelsPath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(channels, IntegrationJson.Options));
                File.Move(temporary, _channelsPath, true);
            }
            catch (IOException exception) { logger.LogWarning(exception, "Unable to save integration channels."); }
        }
    }

    private void WriteHostManifest()
    {
        var manifest = new { app_id = AppId, endpoint = HostPipeName, pid = Environment.ProcessId,
            instance_id = _instanceId, protocol = IntegrationProtocol.Name };
        _hostManifestPath = Path.Combine(_directory, "host.json");
        var temporary = _hostManifestPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(manifest, IntegrationJson.Options));
        File.Move(temporary, _hostManifestPath, true);
    }

    private static bool IsProcessAlive(int processId)
    {
        if (processId <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private bool IsApprovedRequester(LinkageLeaseRequest request)
    {
        lock (_gate)
            return _channels.TryGetValue(request.AppId, out var channel)
                   && channel.ProcessId == request.ProcessId
                   && string.Equals(channel.InstanceId, request.InstanceId, StringComparison.Ordinal)
                   && channel.SupportsWindowLinkage && channel.LinkageEnabled
                   && DateTimeOffset.UtcNow - channel.LastSeen < TimeSpan.FromSeconds(8)
                   && IsProcessAlive(request.ProcessId);
    }

    private bool IsOwnedLease(LinkageLeaseRequest request)
    {
        lock (_gate)
            return _leases.TryGetValue(request.LeaseId, out var lease)
                   && lease.ProcessId == request.ProcessId
                   && string.Equals(lease.AppId, request.AppId, StringComparison.Ordinal)
                   && string.Equals(lease.InstanceId, request.InstanceId, StringComparison.Ordinal);
    }

    private void ReleaseLeasesFor(string appId)
    {
        string[] leases;
        lock (_gate)
        {
            leases = _leases.Values.Where(x => string.Equals(x.AppId, appId, StringComparison.Ordinal))
                .Select(x => x.LeaseId)
                .ToArray();
            foreach (var lease in leases)
                _leases.Remove(lease);
        }

        foreach (var lease in leases)
            App.ReleaseIntegrationLinkage(lease);
    }

    private static string? NormalizeCustomName(string? customName)
    {
        var value = customName?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        return value.Length <= 64 ? value : value[..64];
    }

    private static bool IsPipeClientProcess(NamedPipeServerStream server, int expectedProcessId)
    {
        return TryGetPipePeerProcessId(server.SafePipeHandle.DangerousGetHandle(), localIsServer: true,
                   out var processId)
               && processId == (uint)expectedProcessId;
    }

    private static bool TryGetPipePeerProcessId(IntPtr pipeHandle, bool localIsServer, out uint processId)
    {
        if (OperatingSystem.IsWindows())
            return localIsServer
                ? GetNamedPipeClientProcessId(pipeHandle, out processId)
                : GetNamedPipeServerProcessId(pipeHandle, out processId);

        if (OperatingSystem.IsLinux())
        {
            var length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<UnixPeerCredentials>();
            UnixPeerCredentials credentials;
            if (GetSocketOption(pipeHandle.ToInt32(), 1, 17, out credentials, ref length) == 0
                && credentials.ProcessId > 0)
            {
                processId = (uint)credentials.ProcessId;
                return true;
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            var length = (uint)sizeof(int);
            int peerProcessId;
            if (GetSocketOption(pipeHandle.ToInt32(), 0, 2, out peerProcessId, ref length) == 0
                && peerProcessId > 0)
            {
                processId = (uint)peerProcessId;
                return true;
            }
        }

        processId = 0;
        return false;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct UnixPeerCredentials
    {
        public int ProcessId;
        public uint UserId;
        public uint GroupId;
    }

    private static string GetInstanceKey(string appId, string instanceId) => appId + "\n" + instanceId;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int GetSocketOption(int socket, int level, int option,
        out UnixPeerCredentials value, ref uint optionLength);

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int GetSocketOption(int socket, int level, int option,
        out int value, ref uint optionLength);

    private static bool IsValidEndpoint(string endpoint) => endpoint.StartsWith("SecRandom_Integration_", StringComparison.Ordinal)
        && endpoint.Length <= 96
        && endpoint.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    private static async Task WriteResponseAsync(StreamWriter writer, string? id, object? result, IntegrationError? error)
    {
        var response = new IntegrationFrame(IntegrationProtocol.Version, "rpc", id, null, null, result, error);
        await writer.WriteLineAsync(JsonSerializer.Serialize(response, IntegrationJson.Options)).ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
    }
}
