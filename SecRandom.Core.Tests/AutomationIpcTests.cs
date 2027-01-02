using System.Globalization;
using System.Text.Json;
using SecRandom.Services.ControlNode;
using SecRandom.Core.Services.Ipc;
using SecRandom.Services.Ipc;
using SecRandom.Services.Linkage;
using SecRandom.Shared.Models.Ipc;

namespace SecRandom.Core.Tests;

public class AutomationIpcTests
{
    [Theory]
    [InlineData(true, LinkageDrawGate.Allowed, null)]
    [InlineData(true, LinkageDrawGate.RequiresLocalVerification, null)]
    [InlineData(true, LinkageDrawGate.BlockedByClassTime, "blocked_by_class_time")]
    [InlineData(true, LinkageDrawGate.BlockedByRemoteLock, "draw_locked")]
    [InlineData(false, LinkageDrawGate.Allowed, "feature_disabled")]
    [InlineData(false, LinkageDrawGate.BlockedByClassTime, "feature_disabled")]
    public void IntegrationStatusReportsOnlyHardRestrictions(bool enabled, LinkageDrawGate gate, string? cause)
    {
        var status = JsonSerializer.SerializeToElement(AutomationCommandRegistry.QuickDrawStatus(enabled, gate));
        Assert.Equal(cause is null, status.GetProperty("enabled").GetBoolean());
        Assert.Equal(cause, status.GetProperty("cause").GetString());
        Assert.Equal(cause is null, string.IsNullOrWhiteSpace(status.GetProperty("message").GetString()));
    }

    [Theory]
    [InlineData("zh-CN", "本次抽取数量", "正在抽取")]
    [InlineData("en-US", "whole number", "in progress")]
    [InlineData("ja-JP", "抽選数", "抽選中")]
    public void DrawFailuresUseUiLanguageAndKeepProtocolDetails(string culture, string countText, string busyText)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var parameters = JsonSerializer.SerializeToElement(new { count = 0, list = "secret-list" });
            var exception = Assert.Throws<AutomationRpcException>(() =>
                AutomationCommandRegistry.ParseDrawRequest("roll_call", parameters));
            Assert.Equal(AutomationErrorCodes.InvalidParameter, exception.Code);
            Assert.Contains(countText, exception.Message);
            Assert.DoesNotContain("secret-list", exception.Message);
            Assert.Contains("invalid_value:count:out_of_range", JsonSerializer.Serialize(exception.Details));
            var range = AutomationCommandRegistry.OutcomeError(RemoteDrawOutcome.Invalid("invalid_value:count:out_of_range:1..7"));
            Assert.Contains(countText, range.Message);
            Assert.Contains("7", range.Message);
            var busy = AutomationCommandRegistry.OutcomeError(RemoteDrawOutcome.Busy());
            Assert.Equal(AutomationErrorCodes.Busy, busy.Code);
            Assert.Contains(busyText, busy.Message);
            Assert.True(busy.Retryable);
            var denied = AutomationCommandRegistry.OutcomeError(RemoteDrawOutcome.Denied("blocked_by_class_time"));
            var verification = AutomationCommandRegistry.OutcomeError(RemoteDrawOutcome.Denied("local_verification_required"));
            Assert.NotEqual(denied.Message, verification.Message);
            Assert.Equal(AutomationErrorCodes.FeatureDisabled, denied.Code);
            Assert.Equal(AutomationErrorCodes.LocalVerificationRequired, verification.Code);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("cooldown", AutomationErrorCodes.InvalidState, true)]
    [InlineData("no_candidate", AutomationErrorCodes.InvalidState, false)]
    [InlineData("default_list_required", AutomationErrorCodes.InvalidState, false)]
    [InlineData("lottery_disabled", AutomationErrorCodes.FeatureDisabled, false)]
    [InlineData("blocked_by_class_time", AutomationErrorCodes.FeatureDisabled, true)]
    [InlineData("local_verification_required", AutomationErrorCodes.LocalVerificationRequired, true)]
    public void DeniedDrawPreservesCauseAndUsesMatchingCode(string cause, string code, bool retryable)
    {
        var error = AutomationCommandRegistry.OutcomeError(RemoteDrawOutcome.Denied(cause));
        Assert.Equal(code, error.Code);
        Assert.Equal(retryable, error.Retryable);
        Assert.Equal(cause, JsonSerializer.SerializeToElement(error.Details).GetProperty("cause").GetString());
        Assert.DoesNotContain(cause, error.Message);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Theory]
    [InlineData("zh-CN", "必须是 JSON 对象")]
    [InlineData("en-US", "must be a JSON object")]
    [InlineData("ja-JP", "JSON オブジェクト")]
    public async Task MalformedDrawParametersUseUiLanguage(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var server = new AutomationIpcServer(null!, null!, null!, null!);
            var frame = await server.HandleFrameAsync(
                """{"version":2,"type":"rpc","method":"draw.rollCall.trigger","params":[]}""", TestContext.Current.CancellationToken);
            using var response = JsonDocument.Parse(frame!);
            var error = response.RootElement.GetProperty("error");
            Assert.Equal(IpcV2ErrorCodes.InvalidParameter, error.GetProperty("code").GetString());
            Assert.Contains(expected, error.GetProperty("message").GetString());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void V2Request_ParsesDocumentedEnvelope()
    {
        const string line = """
                           {"version":2,"type":"rpc","id":"7","method":"system.ping","params":{}}
                           """;

        var ok = IpcV2RequestEnvelope.TryRead(line, out var request, out var error);

        Assert.True(ok, error?.Message);
        Assert.NotNull(request);
        Assert.Equal("7", request!.Id);
        Assert.Equal("system.ping", request.Method);
    }

    [Fact]
    public void V2Request_RejectsV1AndUnknownTypes()
    {
        Assert.False(IpcV2RequestEnvelope.TryRead(
            """{"version":1,"type":"url","payload":{"url":"data/roll_call_list?name=a"}}""",
            out _, out var versionError));
        Assert.Equal(AutomationErrorCodes.UnsupportedVersion, versionError!.Code);

        Assert.False(IpcV2RequestEnvelope.TryRead(
            """{"version":2,"type":"event","event":"x"}""",
            out _, out var typeError));
        Assert.Equal(AutomationErrorCodes.InvalidRequest, typeError!.Code);
    }

    [Fact]
    public void V2Response_SerializesOkAndErrorBranches()
    {
        var success = JsonSerializer.Serialize(
            IpcV2ResponseEnvelope.Success("1", new { pong = true }),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"ok\":true", success);
        Assert.Contains("\"pong\":true", success);

        var failure = JsonSerializer.Serialize(
            IpcV2ResponseEnvelope.Failure("2", IpcV2ErrorEnvelope.Create("busy", "忙", true)),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"ok\":false", failure);
        Assert.Contains("\"retryable\":true", failure);
    }

    [Fact]
    public void CommandCatalog_IsUniqueAndStable()
    {
        var methods = AutomationCommandCatalog.Methods;
        Assert.Equal(38, methods.Count);
        Assert.Equal(methods.Count, methods.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(methods, m => Assert.False(string.IsNullOrWhiteSpace(m.Name)));
        Assert.NotNull(AutomationCommandCatalog.Find("draw.quick.trigger"));
        Assert.Null(AutomationCommandCatalog.Find("nope"));
    }

    [Theory]
    [InlineData("roster.read", "{roster_kind?,list_name?,include_disabled?}", "{roster_kind,lists}")]
    [InlineData("draw.quick.trigger", "{count?}", "{target,count,list,drawn}")]
    [InlineData("draw.await", "{target?,timeout_ms?}", "{target,students|prizes|student}")]
    [InlineData("history.table", "{kind,name,offset?}", "{rows,total}")]
    [InlineData("history.summary", "{kind?,name}", "{kind,name,rounds,count}")]
    public void CommandCatalog_DescribesWireFields(string method, string parameters, string result)
    {
        var descriptor = AutomationCommandCatalog.Find(method);
        Assert.NotNull(descriptor);
        Assert.Equal(parameters, descriptor.Params);
        Assert.Equal(result, descriptor.Result);
    }

    [Fact]
    public void DrawRequest_AcceptsSparseOverridesWithoutInventingNullFields()
    {
        var parameters = JsonSerializer.SerializeToElement(new { list = "A", count = 2 });
        var request = AutomationCommandRegistry.ParseDrawRequest("roll_call", parameters);
        Assert.Equal("A", request.ListName);
        Assert.Equal(2, request.Count);
        Assert.Null(request.Gender);
        Assert.Null(request.Conditions);
    }

    [Fact]
    public void DrawRequest_RejectsInvalidAndInapplicableOverrides()
    {
        var invalid = JsonSerializer.Deserialize<JsonElement>("""{"count":null}""");
        var lotteryGender = JsonSerializer.SerializeToElement(new { gender = "F" });
        Assert.Equal(AutomationErrorCodes.InvalidParameter,
            Assert.Throws<AutomationRpcException>(() => AutomationCommandRegistry.ParseDrawRequest("roll_call", invalid)).Code);
        Assert.Equal(AutomationErrorCodes.InvalidParameter,
            Assert.Throws<AutomationRpcException>(() => AutomationCommandRegistry.ParseDrawRequest("lottery", lotteryGender)).Code);
    }

    [Fact]
    public void DrawRequest_PreservesLotteryConditions()
    {
        var parameters = JsonSerializer.Deserialize<JsonElement>("""{"conditions":{"prize_tags":["gold"],"student_list":"A","group":"1"}}""");
        var request = AutomationCommandRegistry.ParseDrawRequest("lottery", parameters);
        Assert.NotNull(request.Conditions);
        Assert.Equal("A", request.Conditions.StudentList);
        Assert.Equal("1", request.Conditions.Group);
        Assert.Equal(["gold"], request.Conditions.PrizeTags);
    }

    [Fact]
    public void ErrorCodes_AreLowerCaseSnakeCase()
    {
        var codes = typeof(AutomationErrorCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.Contains(AutomationErrorCodes.IpcDisabled, codes);
        Assert.Contains(AutomationErrorCodes.UrlActivationForbidden, codes);
        Assert.All(codes, c => Assert.Matches("^[a-z][a-z0-9_]*$", c));
    }
}
