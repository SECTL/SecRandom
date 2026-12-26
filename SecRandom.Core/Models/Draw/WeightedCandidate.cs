namespace SecRandom.Core.Models.Draw;

public class WeightedCandidate<TCandidate>
{
    public required TCandidate Candidate { get; init; }
    public double Weight { get; set; }
    // A fair batch that spans the first pass must include every remaining undrawn member.
    internal bool IsGuaranteed { get; init; }
}
