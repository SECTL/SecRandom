using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.ControlNode;
using SecRandom.Shared.Models.ControlNode;

namespace SecRandom.Mobile.Tests;

public sealed class ControlLockScreenHandlerTests
{
    private static readonly JsonElement Request = JsonSerializer.SerializeToElement(new { mode = "system" });
    private readonly StateStore _state = new();
    private readonly SessionLock _session = new();

    private ControlLockScreenHandler Handler => new(_state, NullLogger<ControlLockScreenHandler>.Instance, _session);

    [Fact]
    public void OnlySupportedDesktopsAdvertiseBothCapabilitiesAndOnlyTheCommandIsExecutable()
    {
        static ControlCommandDispatcher Dispatcher(ControlLockScreenHandler handler) =>
            new(null!, handler, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);

        var unavailable = Dispatcher(new ControlLockScreenHandler(_state, NullLogger<ControlLockScreenHandler>.Instance));
        Assert.DoesNotContain(ControlCapabilities.LockScreen, unavailable.DeclaredCapabilities);
        Assert.DoesNotContain(ControlCapabilities.LockScreenSystem, unavailable.DeclaredCapabilities);
        Assert.False(unavailable.CanExecute(ControlCapabilities.LockScreen));

        var dispatcher = Dispatcher(Handler);
        Assert.Equal(ControlCapabilities.Known.Order(), dispatcher.DeclaredCapabilities.Order());
        Assert.True(dispatcher.CanExecute(ControlCapabilities.LockScreen));
        Assert.False(dispatcher.CanExecute(ControlCapabilities.LockScreenSystem));
        _session.IsSupported = false;
        Assert.Equal(unavailable.DeclaredCapabilities, dispatcher.DeclaredCapabilities);
        Assert.False(dispatcher.CanExecute(ControlCapabilities.LockScreen));
        Assert.True(dispatcher.CanExecute(ControlCapabilities.DrawTrigger));
        Assert.Equal(0, _session.Calls);
    }

    [Fact]
    public void RequestsSystemLockOnceAndDoesNotClaimCompletion()
    {
        var outcome = Handler.Execute(Request, TestContext.Current.CancellationToken);
        Assert.True(outcome.Ok);
        Assert.True(outcome.Payload!.Value.GetProperty("system_lock_requested").GetBoolean());
        Assert.Single(outcome.Payload.Value.EnumerateObject());
        _state.Update(s => s with { DrawLocked = false, RemoteControlEnabled = false });
        Assert.Equal(1, _session.Calls);
    }

    [Fact]
    public void UnsupportedDisabledCancelledAndLegacyCommandsDoNotReachPlatform()
    {
        var handler = Handler;
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(ControlRejectReasons.InvalidCommand, handler.Execute(null, token).Reason);
        _session.IsSupported = false;
        Assert.False(handler.IsSupported);
        Assert.Equal(ControlRejectReasons.CapabilityUnsupported, handler.Execute(Request, token).Reason);
        _session.IsSupported = true;
        Assert.Throws<OperationCanceledException>(() => handler.Execute(Request, new CancellationToken(true)));
        _state.Update(s => s with { RemoteControlEnabled = false });
        Assert.Equal(ControlRejectReasons.LocalRemoteDisabled, handler.Execute(Request, token).Reason);
        Assert.Equal(0, _session.Calls);
    }

    [Fact]
    public void RejectedSystemLockFailsWithoutFallback()
    {
        _session.Accept = false;
        var outcome = Handler.Execute(Request, TestContext.Current.CancellationToken);
        Assert.False(outcome.Ok);
        Assert.Equal(ControlRejectReasons.ExecutionFailed, outcome.Reason);
        Assert.Null(outcome.Payload);
        Assert.Equal(1, _session.Calls);
    }

    private sealed class SessionLock : IPlatformSessionLock
    {
        public bool IsSupported { get; set; } = true;
        public bool Accept { get; set; } = true;
        public int Calls { get; private set; }

        public bool TryRequestLock()
        {
            Calls++;
            return Accept;
        }
    }

    private sealed class StateStore : IControlNodeStateStore
    {
        public ControlNodeState Current { get; private set; } = new() { RemoteControlEnabled = true };
        public event EventHandler<ControlNodeState>? Changed;
        public void Update(Func<ControlNodeState, ControlNodeState> mutate)
        {
            Current = mutate(Current);
            Changed?.Invoke(this, Current);
        }
    }
}
