using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.Verification;
using SecRandom.Services.Config;
using SecRandom.Shared.Models.Verification;

namespace SecRandom.Services.Verification;

public sealed class WitnessClient(
    HttpClient httpClient,
    DeviceUuidStore deviceUuidStore,
    ILogger<WitnessClient> logger) : IWitnessClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) }
    };

    // 正式公证是抽取链路上唯一一次同步等待服务端签名的调用：服务端本身只需几十毫秒，但公网 TLS 握手偶尔要 6-8 秒，
    // 所以单次请求给 10 秒，并对“连接/超时/5xx/429”这类可重试失败整体最多试 3 次。锁定请求按 proofId 幂等，
    // 重试只会拿回同一份已锁定的证明，不会重复占用名额。
    private static readonly TimeSpan NotarizationAttemptTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AttestationAttemptTimeout = TimeSpan.FromSeconds(20);
    private const int NotarizationAttempts = 3;

    public async Task<WitnessAttestationResult> AttestAsync(
        DrawProof proof,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(WitnessServiceUrl), "v1/proofs/attest"))
        {
            Content = JsonContent.Create(proof, options: JsonOptions)
        };
        AddClientId(request);
        using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attemptTimeout.CancelAfter(AttestationAttemptTimeout);
        using var response = await httpClient.SendAsync(request, attemptTimeout.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Witness attestation failed with {(int)response.StatusCode}: {error}", null, response.StatusCode);
        }
        var envelope = await response.Content.ReadFromJsonAsync<WitnessAttestationResponse>(JsonOptions, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidDataException("Witness service returned an empty attestation response.");
        var receipt = VerifyToken<WitnessReceipt>(envelope.Token);
        if (receipt.ProofId != proof.ProofId || receipt.InputHash != proof.InputHash ||
            receipt.PayloadHash != ToBase64Url(SHA256.HashData(FromBase64Url(proof.Payload))) ||
            receipt.AuditPayloadHash != ToBase64Url(SHA256.HashData(FromBase64Url(proof.AuditPayload))) ||
            receipt.ProofHash != ComputeAttestedProofHash(proof) ||
            receipt.Mode != proof.Mode)
            throw new InvalidDataException("Server attestation is not bound to this proof.");

        return new WitnessAttestationResult(envelope.Token);
    }

    public async Task<DrawProof> NotarizeAsync(
        FormalNotarizationRequest request,
        CancellationToken cancellationToken)
    {
        var lockedRequest = FromBase64Url(request.ZeroSeedRequest);
        if (lockedRequest.Length < 49 || !lockedRequest.AsSpan(17, 32).SequenceEqual(new byte[32])
            || VerificationWireCodec.ComputeCandidatePoolCommitmentFromRequest(lockedRequest) != request.CandidatePoolCommitment)
            throw new InvalidDataException("Formal notarization request is not the committed zero-seed candidate pool.");
        if (lockedRequest.Length >= 17 && lockedRequest.AsSpan(0, 4).SequenceEqual("SRDQ"u8))
        {
            logger.LogDebug(
                "提交正式公证锁定请求：ProofId={ProofId}，协议版本={Version}，抽取种类={DrawKind}，抽样策略={SamplingMode}，算法配置={AlgorithmProfile}，请求数量={Count}，候选数={CandidateCount}，帧长度={FrameLength}。",
                request.ProofId,
                BinaryPrimitives.ReadUInt16LittleEndian(lockedRequest[4..]),
                lockedRequest[6],
                lockedRequest[7],
                lockedRequest[8],
                BinaryPrimitives.ReadUInt32LittleEndian(lockedRequest[9..]),
                BinaryPrimitives.ReadUInt32LittleEndian(lockedRequest[13..]),
                lockedRequest.Length);
        }

        var envelope = await SendNotarizationAsync(request, cancellationToken).ConfigureAwait(false);
        var proof = envelope.Proof;
        var receipt = VerifyToken<WitnessReceipt>(proof.Witness?.Receipt
            ?? throw new InvalidDataException("Formal notarization did not include a receipt."));
        if (proof.Format != DrawProof.FormatV3
            || proof.ProofId != request.ProofId || proof.ParentProofId != request.ParentProofId || proof.Mode != VerificationProofMode.OnlineWitnessed
            || proof.InputHash != request.InputHash || proof.AlgorithmSpecId != request.AlgorithmSpecId
            || proof.AlgorithmSpecHash != request.AlgorithmSpecHash
            || proof.CandidatePoolCommitment != request.CandidatePoolCommitment
            || proof.AlgorithmId != request.AlgorithmId
            || proof.AlgorithmEngineVersion != request.AlgorithmEngineVersion
            || proof.Context is null
            || proof.Context.CandidatePoolCommitment != request.CandidatePoolCommitment
            || receipt.Role != "server-notary"
            || receipt.ProofId != proof.ProofId || receipt.InputHash != proof.InputHash
            || receipt.PayloadHash != ToBase64Url(SHA256.HashData(FromBase64Url(proof.Payload)))
            || receipt.AuditPayloadHash != ToBase64Url(SHA256.HashData(FromBase64Url(proof.AuditPayload)))
            || receipt.ProofHash != ComputeAttestedProofHash(proof)
            || receipt.AlgorithmSpecId != request.AlgorithmSpecId
            || receipt.AlgorithmSpecHash != request.AlgorithmSpecHash
            || receipt.CandidatePoolCommitment != request.CandidatePoolCommitment
            || receipt.RosterDigest != request.RosterDigest
            || receipt.Mode != proof.Mode)
            throw new InvalidDataException("Server notarization is not bound to the locked draw.");

        var payload = FromBase64Url(proof.Payload);
        if (payload.Length < 49 || !payload.AsSpan(0, 4).SequenceEqual("SRDQ"u8)
            || !FromBase64Url(proof.AuditPayload).AsSpan().SequenceEqual(FromBase64Url(request.AuditPayload))
            || !MatchesLockedRequest(payload, FromBase64Url(request.ZeroSeedRequest)))
            throw new InvalidDataException("Server notarization does not match the locked input frame.");

        var challenge = VerifyToken<FormalLockReceipt>(proof.Witness?.Challenge
            ?? throw new InvalidDataException("Formal notarization did not include a lock receipt."));
        if (challenge.Role != "server-notary-lock" || challenge.KeyId != proof.Witness.KeyId
            || challenge.ProofId != request.ProofId || challenge.ParentProofId != request.ParentProofId
            || challenge.InputHash != request.InputHash || challenge.ClientNonce != request.ClientNonce
            || challenge.RequestHash != ToBase64Url(SHA256.HashData(FromBase64Url(request.ZeroSeedRequest)))
            || challenge.AuditPayloadHash != ToBase64Url(SHA256.HashData(FromBase64Url(request.AuditPayload)))
            || challenge.CandidatePoolCommitment != request.CandidatePoolCommitment
            || challenge.RosterDigest != request.RosterDigest
            || challenge.AlgorithmSpecId != request.AlgorithmSpecId
            || challenge.AlgorithmSpecHash != request.AlgorithmSpecHash
            || challenge.AlgorithmEngineVersion != request.AlgorithmEngineVersion
            || challenge.AlgorithmId != request.AlgorithmId
            || challenge.ContextHash != ComputeContextHash(request.Context)
            || FromBase64Url(challenge.ServerNonce).Length != 32)
            throw new InvalidDataException("Formal notarization lock receipt is not bound to this request.");

        if (receipt.LockReceiptHash != ToBase64Url(SHA256.HashData(Encoding.UTF8.GetBytes(proof.Witness.Challenge)))
            || receipt.ClientNonce != challenge.ClientNonce
            || receipt.ServerNonce != challenge.ServerNonce)
            throw new InvalidDataException("Formal notarization signature does not bind its lock receipt nonce.");

        return proof;
    }

    /// <summary>
    /// 发送正式公证请求，只对“连接失败 / 单次超时 / 5xx / 429”这类可重试失败重试。锁定请求按 proofId 幂等，
    /// 所以响应在网络上丢失后重发不会重复占号；服务端明确的 4xx 拒绝属于真实业务错误，立即抛出、不重试。
    /// </summary>
    private async Task<FormalNotarizationResponse> SendNotarizationAsync(
        FormalNotarizationRequest request,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(new Uri(WitnessServiceUrl), "v1/notarizations");
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HttpResponseMessage response;
            try
            {
                using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptTimeout.CancelAfter(NotarizationAttemptTimeout);
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = JsonContent.Create(request, options: JsonOptions)
                };
                AddClientId(httpRequest);
                // 默认的 ResponseContentRead 会在 SendAsync 返回前读完响应体，因此单次超时也覆盖了读包体。
                response = await httpClient.SendAsync(httpRequest, attemptTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < NotarizationAttempts)
            {
                logger.LogWarning(
                    "正式公证请求在 {Timeout} 秒内未完成，准备重试（第 {Attempt}/{TotalAttempts} 次）。",
                    NotarizationAttemptTimeout.TotalSeconds, attempt, NotarizationAttempts);
                await DelayBeforeNotarizationRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (HttpRequestException exception) when (attempt < NotarizationAttempts)
            {
                logger.LogWarning(
                    exception, "正式公证请求连接失败，准备重试（第 {Attempt}/{TotalAttempts} 次）。",
                    attempt, NotarizationAttempts);
                await DelayBeforeNotarizationRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                continue;
            }

            using (response)
            {
                if (IsRetriableStatus(response.StatusCode) && attempt < NotarizationAttempts)
                {
                    logger.LogWarning(
                        "正式公证服务暂时不可用（HTTP {StatusCode}），准备重试（第 {Attempt}/{TotalAttempts} 次）。",
                        (int)response.StatusCode, attempt, NotarizationAttempts);
                    await DelayBeforeNotarizationRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    throw new HttpRequestException(
                        $"Formal notarization failed with {(int)response.StatusCode}: {error}", null, response.StatusCode);
                }

                return await response.Content.ReadFromJsonAsync<FormalNotarizationResponse>(JsonOptions, cancellationToken)
                    .ConfigureAwait(false) ?? throw new InvalidDataException("Witness service returned an empty notarization response.");
            }
        }
    }

    private static bool IsRetriableStatus(HttpStatusCode statusCode) =>
        (int)statusCode >= 500 || statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    private static Task DelayBeforeNotarizationRetryAsync(int attempt, CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromMilliseconds(400 * attempt * attempt), cancellationToken);

    internal static byte[] DeriveFormalSeed(DrawProof proof)
    {
        var lockReceipt = VerifyToken<FormalLockReceipt>(proof.Witness?.Challenge
            ?? throw new InvalidDataException("Formal proof does not include a lock receipt."));
        return VerificationSeedDerivation.DeriveOnline(
            FromBase64Url(proof.InputHash), lockReceipt.TicketId,
            FromBase64Url(lockReceipt.ClientNonce), FromBase64Url(lockReceipt.ServerNonce));
    }

    private static bool MatchesLockedRequest(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> lockedRequest)
    {
        if (lockedRequest.Length < 49 || !lockedRequest[..4].SequenceEqual("SRDQ"u8))
            return false;

        var candidateCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[13..]);
        var requestLength = checked(49 + (int)candidateCount * 45);
        if (requestLength != lockedRequest.Length || payload.Length <= requestLength)
            return false;

        var finalizedRequest = payload[..requestLength].ToArray();
        finalizedRequest.AsSpan(17, 32).Clear();
        return finalizedRequest.AsSpan().SequenceEqual(lockedRequest);
    }

    private static string ComputeContextHash(DrawProofContext? context) =>
        ToBase64Url(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(context, JsonOptions))));

    private void AddClientId(HttpRequestMessage request)
    {
        var clientId = deviceUuidStore.GetOrCreate();
        request.Headers.Add("X-SecRandom-Client-Id", clientId.ToString("D"));
    }

    internal static T VerifyToken<T>(string token)
    {
        var parts = token.Split('.', StringSplitOptions.None);
        if (parts.Length != 2)
            throw new InvalidDataException("Witness token has an invalid format.");

        var payload = FromBase64Url(parts[0]);
        var signature = FromBase64Url(parts[1]);
        var publicKey = FromBase64Url(WitnessPublicKey);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
        if (bytesRead != publicKey.Length || !verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new CryptographicException("Witness token signature is invalid.");

        return JsonSerializer.Deserialize<T>(payload, JsonOptions)
            ?? throw new InvalidDataException("Witness token payload is invalid.");
    }

    internal static string ToBase64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes)
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');

    internal static byte[] FromBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');
        return Convert.FromBase64String(normalized);
    }

    internal static string ComputeAttestedProofHash(DrawProof proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(proof.Result);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendString(hash, proof.Format);
        AppendString(hash, proof.ProofId.ToString("N"));
        AppendString(hash, proof.ParentProofId?.ToString("N"));
        AppendInt32(hash, (int)proof.Mode);
        AppendInt64(hash, proof.CreatedAtUtc.UtcDateTime.Ticks);
        AppendString(hash, proof.AlgorithmId);
        AppendString(hash, proof.AlgorithmEngineVersion);
        if (!string.IsNullOrEmpty(proof.AlgorithmSpecId)
            || !string.IsNullOrEmpty(proof.AlgorithmSpecHash)
            || !string.IsNullOrEmpty(proof.CandidatePoolCommitment))
        {
            AppendInt32(hash, 0x53504543);
            AppendString(hash, proof.AlgorithmSpecId);
            AppendString(hash, proof.AlgorithmSpecHash);
            AppendString(hash, proof.CandidatePoolCommitment);
        }
        AppendString(hash, proof.LegacyKernelVersion);
        AppendString(hash, proof.InputHash);
        AppendString(hash, proof.Payload);
        AppendString(hash, proof.AuditPayload);
        AppendInt32(hash, proof.Result.WinnerRecordIds.Count);
        foreach (var winnerRecordId in proof.Result.WinnerRecordIds)
            AppendString(hash, winnerRecordId.ToString("N"));
        AppendString(hash, proof.Witness?.Challenge);
        AppendString(hash, proof.Witness?.KeyId);
        // v2 commits the readable draw context, so the receipt covers what the file says the draw was, not only the
        // replay material. The field order below is the wire contract: the service appends exactly these values in
        // exactly this order, and a mismatch only shows up as an "attestation is not bound to this proof" failure.
        if (proof.Format is DrawProof.FormatV2 or DrawProof.FormatV3)
            AppendContext(hash, proof.Context);
        return ToBase64Url(hash.GetHashAndReset());
    }

    private static void AppendContext(IncrementalHash hash, DrawProofContext? context)
    {
        // A v2 proof without a context still has to hash deterministically, so "no context" gets its own marker
        // instead of silently shortening the stream (which would let a stripped block read as an older proof).
        if (context is null)
        {
            AppendInt32(hash, -1);
            return;
        }

        AppendInt32(hash, 0);
        AppendString(hash, context.Channel);
        AppendString(hash, context.SettingsType);
        AppendString(hash, context.DrawMode);
        AppendString(hash, context.SamplingMode);
        AppendString(hash, context.AlgorithmProfile);
        AppendInt32(hash, context.RequestedCount);
        // Every sub-object is read null-safely and a missing one hashes as zeros, exactly like the verifier's
        // AppendProofContext: a hand-edited file must produce the same digest on both sides, not an exception on
        // one and a digest on the other.
        AppendInt32(hash, context.Pool?.CandidateCount ?? 0);
        AppendInt32(hash, context.Pool?.DrawableCount ?? 0);
        AppendInt32(hash, context.Pool?.ZeroWeightCount ?? 0);
        AppendInt32(hash, context.Pool?.GuaranteedCount ?? 0);
        AppendInt32(hash, context.Pool?.ExcludedCount ?? 0);
        AppendString(hash, context.Scope?.History);
        AppendInt32(hash, context.Scope?.FilterKinds?.Count ?? 0);
        foreach (var filterKind in context.Scope?.FilterKinds ?? [])
            AppendString(hash, filterKind);
        AppendInt32(hash, context.Orchestration?.Round ?? -1);
        AppendInt32(hash, context.Orchestration?.RoundCount ?? -1);
        AppendString(hash, context.Roster?.Kind);
        AppendInt32(hash, context.Roster?.EntryCount ?? 0);
        AppendString(hash, context.Roster?.DigestFormat);
        AppendString(hash, context.Roster?.Digest);
        // Appended only when present, so a v2 proof written before the salted digest existed still hashes to the
        // same digest: v3 proofs carry no salt and therefore no extra segment at all.
        if (!string.IsNullOrEmpty(context.Roster?.DigestSalt))
            AppendString(hash, context.Roster.DigestSalt);
        if (!string.IsNullOrEmpty(context.CandidatePoolCommitment))
            AppendString(hash, context.CandidatePoolCommitment);
        AppendString(hash, context.Environment?.AppVersion);
        AppendString(hash, context.Environment?.PlatformFamily);
        AppendInt32(hash, context.Environment?.TimeZoneOffsetMinutes ?? 0);
        AppendString(hash, context.SessionId.ToString("N"));
    }

    private static void AppendString(IncrementalHash hash, string? value)
    {
        if (value is null)
        {
            AppendInt32(hash, -1);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private static void AppendInt64(IncrementalHash hash, long value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private const string WitnessServiceUrl = "https://fair.sectl.cn/";
    private const string WitnessPublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEcoho+hm/avirZMgRdkQak/ZpGuZtZWnXdFjvKTLj+dGa5jfkA7nsEg3H+t/ytDooxHFpWQ0I07u+CtZXgwMbog==";
}
