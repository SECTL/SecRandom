using SecRandom.Core.Interfaces;
using SecRandom.Core.Models.Draw;

namespace SecRandom.Core.Services.Draw;

public class WeightedDrawEngine<TCandidate>
{
    private readonly IRandomSource _random;

    public WeightedDrawEngine(IRandomSource? random = null)
    {
        _random = random ?? new CryptoRandomSource();
    }

    public DrawResult<TCandidate> Draw(DrawRequest<TCandidate> request)
    {
        if (request.Count <= 0)
            return new DrawResult<TCandidate> { Status = DrawStatus.Failure };

        if (request.Candidates.Count == 0)
            return new DrawResult<TCandidate> { Status = DrawStatus.NoCandidates };

        if (request.Count > request.Candidates.Count)
            return new DrawResult<TCandidate> { Status = DrawStatus.Failure };

        if (request.Candidates.Any(c => c.Weight < 0 || double.IsNaN(c.Weight) || double.IsInfinity(c.Weight)))
            return new DrawResult<TCandidate> { Status = DrawStatus.InvalidWeight };

        if (request.Count > request.Candidates.Count(c => c.IsGuaranteed || c.Weight > 0))
            return new DrawResult<TCandidate> { Status = DrawStatus.NoEligibleCandidates };

        // Match the verification kernel. Only the places left after the first pass are sampled by weight.
        var guaranteed = request.Candidates.Where(c => c.IsGuaranteed).ToList();
        var onlyGuaranteed = guaranteed.Count >= request.Count;
        List<TCandidate> res = onlyGuaranteed ? [] : guaranteed.Select(c => c.Candidate).ToList();
        var candidates = onlyGuaranteed ? guaranteed : request.Candidates.Where(c => !c.IsGuaranteed && c.Weight > 0).ToList();
        var weights = candidates.Select(c => onlyGuaranteed ? 1.0 : c.Weight).ToList();
        for (var i = res.Count; i < request.Count; i++)
        {
            var index = WeightedSampling.SelectPositiveIndex(weights, _random);
            res.Add(candidates[index].Candidate);
            candidates.RemoveAt(index);
            weights.RemoveAt(index);
        }

        return new DrawResult<TCandidate>
        {
            Status = DrawStatus.Success,
            Result = res
        };
    }
}

internal static class WeightedSampling
{
    // Both callers supply only finite, positive weights. Recompute after each removal so a large
    // winner cannot cancel the entire remaining sum through floating-point subtraction.
    internal static int SelectPositiveIndex(List<double> weights, IRandomSource random)
    {
        var total = weights.Sum();
        var scale = 1d;
        if (!double.IsFinite(total))
        {
            scale = weights.Max();
            total = weights.Sum(weight => weight / scale);
        }

        var target = random.NextDouble() * total;
        for (var i = 0; i < weights.Count - 1; i++)
        {
            target -= weights[i] / scale;
            if (target < 0)
                return i;
        }
        // Rounding to the upper boundary still consumes exactly one positive ticket.
        return weights.Count - 1;
    }
}
