using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models.Verification;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Verification;
using SecRandom.Shared.Models.Profile;
using SecRandom.Shared.Models.Verification;

namespace SecRandom.Services.Verification;

/// <summary>
///     One played-back candidate: the proof's record id plus the two visible fields the draw pages render.
/// </summary>
/// <remarks>
///     The number and the name stay separate because a proof carries no user text — they are restored from the
///     roster afterwards. Collapsing both into a single string is what made a playback print the name in the
///     student-number slot of the "number + name" display format.
/// </remarks>
public sealed record ProofPlaybackCandidate(Guid RecordId, string Id, string Name);

public sealed record ProofPlaybackResult(Guid RecordId, string Id, string Name, uint OccurrenceIndex);

public sealed class ProofPlaybackDocument
{
    public required string Path { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required Guid ProofId { get; init; }
    public required string Format { get; init; }
    public required VerificationDrawKind Kind { get; init; }
    public required string MainPageId { get; init; }
    public string? RosterName { get; init; }
    public int RosterEntryCount { get; init; }
    public required string AlgorithmProfile { get; init; }
    public required string AlgorithmId { get; init; }
    public required int RequestedCount { get; init; }
    public required IReadOnlyList<ProofPlaybackCandidate> Candidates { get; init; }
    public required IReadOnlyList<ProofPlaybackResult> Results { get; init; }

    /// <summary>
    ///     The spin animation recorded in the proof (0-based indexes into <see cref="Candidates" />), or
    ///     null for proofs exported before recording existed — those fall back to the derived rotation.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<int>>? PlaybackFrames { get; init; }

    public required bool IsLocallyVerified { get; init; }
    public string? VerificationError { get; init; }
}

public sealed record ProofPlaybackSummary(
    string Path,
    DateTimeOffset CreatedAtUtc,
    Guid ProofId,
    VerificationDrawKind Kind,
    string AlgorithmProfile,
    string AlgorithmId,
    int CandidateCount,
    int ResultCount)
{
    internal string? RosterMethod { get; init; }
}

public sealed record ProofPlaybackDateGroup(DateOnly Date, IReadOnlyList<ProofPlaybackSummary> Documents)
{
    public string DateText => Date.ToString("yyyy-MM-dd");
}

/// <summary>
/// Reads proof files and performs the same deterministic replay used by the draw kernel. It deliberately does not
/// write history or alter the active profile; playback is a temporary presentation of an existing proof.
/// </summary>
public sealed class ProofPlaybackService(
    DrawProofExportService proofExporter,
    IVerificationKernel kernel,
    IProfileCatalogManager profileCatalog,
    ILogger<ProofPlaybackService> logger)
{
    /// <summary>
    /// Loads only the data needed to render the proof list. Replay and roster lookups are deliberately deferred
    /// until the user starts playback so opening the page does not run the verification kernel for every file.
    /// </summary>
    public Task<IReadOnlyList<ProofPlaybackDateGroup>> LoadDateGroupsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => LoadDateGroups(cancellationToken), cancellationToken);

    public IReadOnlyList<ProofPlaybackDateGroup> LoadDateGroups(CancellationToken cancellationToken = default)
    {
        var documents = proofExporter.EnumerateProofPaths()
            .Select(path =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return TryLoadSummary(path);
            })
            .Where(document => document is not null)
            .Cast<ProofPlaybackSummary>()
            .OrderByDescending(document => document.CreatedAtUtc)
            .ToArray();

        return documents
            .GroupBy(document => DateOnly.FromDateTime(document.CreatedAtUtc.LocalDateTime))
            .OrderByDescending(group => group.Key)
            .Select(group => new ProofPlaybackDateGroup(group.Key, group.ToArray()))
            .ToArray();
    }

    /// <summary>Loads and verifies one proof for playback after the user has selected it.</summary>
    public ProofPlaybackDocument? TryLoad(string path)
    {
        try
        {
            if (!proofExporter.TryRead(path, out var proof) || proof is null)
                return null;

            var payload = WitnessClient.FromBase64Url(proof.Payload);
            var auditPayload = WitnessClient.FromBase64Url(proof.AuditPayload);
            var decoded = VerificationWireCodec.DecodeProofPayload(payload, auditPayload);
            var replay = kernel.Draw(decoded.Input, decoded.Seed);
            var payloadMatches = replay.Winners.SequenceEqual(decoded.Result.Winners);
            var proofMatches = replay.Winners.Select(winner => winner.RecordId)
                .SequenceEqual(proof.Result.WinnerRecordIds);
            var inputHashMatches = WitnessClient.ToBase64Url(
                VerificationWireCodec.ComputeInputHash(decoded.Input)) == proof.InputHash;
            var poolMatches = proof.CandidatePoolCommitment is null
                || proof.CandidatePoolCommitment == VerificationWireCodec.ComputeCandidatePoolCommitment(decoded.Input);
            var signed = ValidateWitnessBinding(proof, payload, auditPayload);
            var verified = payloadMatches && proofMatches && inputHashMatches && poolMatches && signed;
            var (identities, rosterName) = verified
                ? LoadDisplayData(decoded.Input.Kind, decoded.Input.Candidates, decoded.Input.AuditPayload)
                : (new Dictionary<Guid, ProofPlaybackIdentity>(), null);

            return new ProofPlaybackDocument
            {
                Path = path,
                CreatedAtUtc = proof.CreatedAtUtc,
                ProofId = proof.ProofId,
                Format = proof.Format,
                Kind = decoded.Input.Kind,
                MainPageId = decoded.Input.Kind == VerificationDrawKind.Prize ? "main.lottery" : "main.rollCall",
                RosterName = rosterName,
                RosterEntryCount = proof.Context?.Roster?.EntryCount ?? 0,
                AlgorithmProfile = proof.Context?.AlgorithmProfile ?? string.Empty,
                AlgorithmId = proof.AlgorithmId,
                RequestedCount = proof.Result.WinnerRecordIds.Count,
                Candidates = decoded.Input.Candidates
                    .Select(candidate => CreateCandidate(candidate.RecordId, identities))
                    .ToArray(),
                Results = replay.Winners
                    .Select(winner => CreateResult(winner, identities))
                    .ToArray(),
                PlaybackFrames = proof.PlaybackFrames,
                IsLocallyVerified = verified,
                VerificationError = verified
                    ? null
                    : "证明中的输入、候选池、种子、结果或签名与本地验证不一致"
            };
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取证明演示文件失败：文件={Path}。", path);
            return null;
        }
    }

    private ProofPlaybackSummary? TryLoadSummary(string path)
    {
        try
        {
            if (!proofExporter.TryRead(path, out var proof) || proof is null)
                return null;

            var payload = WitnessClient.FromBase64Url(proof.Payload);
            var decoded = VerificationWireCodec.DecodeProofPayload(payload, []);

            return new ProofPlaybackSummary(path, proof.CreatedAtUtc, proof.ProofId, decoded.Input.Kind,
                proof.Context?.AlgorithmProfile ?? string.Empty, proof.AlgorithmId,
                decoded.Input.Candidates.Count, decoded.Result.Winners.Count)
            {
                RosterMethod = decoded.Input.SamplingMode == VerificationSamplingMode.SequentialOrder
                    ? ReadRosterMethod(proof.AuditPayload) : null
            };
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取证明摘要失败：文件={Path}。", path);
            return null;
        }
    }

    private static string? ReadRosterMethod(string payload)
    {
        using var audit = JsonDocument.Parse(WitnessClient.FromBase64Url(payload));
        return audit.RootElement.TryGetProperty("fairness", out var fairness) &&
               fairness.TryGetProperty("orchestration", out var rules) && rules.TryGetProperty("method", out var method)
            ? method.GetString() : null;
    }

    private static bool ValidateWitnessBinding(DrawProof proof, byte[] payload, byte[] auditPayload)
    {
        if (proof.Witness?.Receipt is not { Length: > 0 } receiptToken)
            return proof.Mode == VerificationProofMode.OfflineReproducible;

        try
        {
            var receipt = WitnessClient.VerifyToken<WitnessReceipt>(receiptToken);
            return receipt.ProofId == proof.ProofId
                && receipt.InputHash == proof.InputHash
                && receipt.PayloadHash == WitnessClient.ToBase64Url(SHA256.HashData(payload))
                && receipt.AuditPayloadHash == WitnessClient.ToBase64Url(SHA256.HashData(auditPayload))
                && receipt.ProofHash == WitnessClient.ComputeAttestedProofHash(proof)
                && (proof.Format != DrawProof.FormatV3 || proof.Witness.Challenge is { Length: > 0 });
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static ProofPlaybackCandidate CreateCandidate(
        Guid recordId,
        IReadOnlyDictionary<Guid, ProofPlaybackIdentity> identities)
    {
        var identity = ResolveIdentity(recordId, identities);
        return new ProofPlaybackCandidate(recordId, identity.Id, identity.Name);
    }

    private static ProofPlaybackResult CreateResult(
        VerificationWinner winner,
        IReadOnlyDictionary<Guid, ProofPlaybackIdentity> identities)
    {
        var identity = ResolveIdentity(winner.RecordId, identities);
        return new ProofPlaybackResult(winner.RecordId, identity.Id, identity.Name, winner.OccurrenceIndex);
    }

    /// <summary>
    ///     The record id only ever fills the number slot: the proof stores no user text, so a candidate whose
    ///     roster is gone has no name left, and repeating the id in both slots would print it twice.
    /// </summary>
    private static ProofPlaybackIdentity ResolveIdentity(
        Guid recordId,
        IReadOnlyDictionary<Guid, ProofPlaybackIdentity> identities) =>
        identities.TryGetValue(recordId, out var identity)
            ? identity
            : new ProofPlaybackIdentity(recordId.ToString("N"), string.Empty);

    private (Dictionary<Guid, ProofPlaybackIdentity> Identities, string? RosterName) LoadDisplayData(
        VerificationDrawKind kind,
        IReadOnlyList<VerificationCandidate> candidates,
        byte[] auditPayload)
    {
        var identities = new Dictionary<Guid, ProofPlaybackIdentity>();
        var candidateIds = candidates.Select(candidate => candidate.RecordId).ToHashSet();
        string? rosterName = null;

        if (kind == VerificationDrawKind.Number)
        {
            // A number ticket is not stored in any roster: its visible text is the integer the record id was
            // derived from, so the proof's own range is the only place it can be recovered.
            LoadNumberIdentities(candidateIds, auditPayload, identities);
            return (identities, null);
        }

        if (kind == VerificationDrawKind.Student)
        {
            foreach (var name in profileCatalog.GetStudentListNames())
            {
                var list = profileCatalog.LoadStudentList(name);
                if (list is null)
                    continue;

                foreach (var student in list.Students)
                    identities.TryAdd(student.RecordId,
                        new ProofPlaybackIdentity(student.Id.Trim(), student.Name.Trim()));

                if (rosterName is null && candidateIds.All(id => list.Students.Any(student => student.RecordId == id)))
                    rosterName = name;
            }
        }
        else if (kind == VerificationDrawKind.Prize)
        {
            foreach (var name in profileCatalog.GetPrizeListNames())
            {
                var list = profileCatalog.LoadPrizeList(name);
                if (list is null)
                    continue;

                foreach (var prize in list.Prizes)
                    identities.TryAdd(prize.RecordId,
                        new ProofPlaybackIdentity(prize.Id.Trim(), prize.Name.Trim()));

                if (rosterName is null && candidateIds.All(id => list.Prizes.Any(prize => prize.RecordId == id)))
                    rosterName = name;
            }
        }

        return (identities, rosterName);
    }

    private void LoadNumberIdentities(
        IReadOnlySet<Guid> candidateIds,
        byte[] auditPayload,
        Dictionary<Guid, ProofPlaybackIdentity> identities)
    {
        if (auditPayload.Length == 0)
            return;

        try
        {
            using var audit = JsonDocument.Parse(auditPayload);
            if (!audit.RootElement.TryGetProperty("numberRange", out var range)
                || !range.TryGetProperty("start", out var startElement)
                || !range.TryGetProperty("end", out var endElement)
                || !startElement.TryGetInt32(out var rangeStart)
                || !endElement.TryGetInt32(out var rangeEnd)
                || !NumberTickets.IsValidRange(rangeStart, rangeEnd))
                return;

            for (var number = rangeStart; number <= rangeEnd; number++)
            {
                var recordId = NumberTickets.CreateRecordId(rangeStart, rangeEnd, number);
                if (!candidateIds.Contains(recordId))
                    continue;

                // A number ticket's number and name are the same integer, so the draw pages print it once
                // instead of "7 7" — the same shape a live number draw produces.
                var text = number.ToString(CultureInfo.InvariantCulture);
                identities[recordId] = new ProofPlaybackIdentity(text, text);
            }
        }
        catch (JsonException exception)
        {
            logger.LogDebug(exception, "证明审计载荷中的数字范围不可读，数字票只能按记录标识显示。");
        }
    }

    /// <summary>The two visible fields a draw page renders, restored from the roster the proof was drawn from.</summary>
    private readonly record struct ProofPlaybackIdentity(string Id, string Name);

}
