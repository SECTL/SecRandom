namespace SecRandom.Core.Enums.Configs;

/// <summary>
///     The one place that names a <see cref="DrawMode" /> for anything outside the app: the anonymous audit
///     payload submitted to <c>fair.sectl.cn</c> (<c>fairness.repeatMode</c>), the proof/verification page that
///     renders it, and the IPC/control-plane projection of the same setting.
/// </summary>
/// <remarks>
///     <para>
///         These strings are wire values, not display text: changing one invalidates every proof that already
///         carries it, and the verifier keeps its own fixed list that must stay byte-identical. They live here so
///         a token cannot be spelled two ways in two call sites, which is what previously made "which mode was
///         this draw" hard to answer across the app and the service.
///     </para>
///     <para>
///         <c>orchestrated</c> is not a repeat policy: the order was arranged before the draw. It therefore gets
///         its own token instead of pretending to be <c>no-repeat</c> — a reader of the proof has to be able to
///         tell that the draw was not sampled, and a verifier has to reject a repeat-limit reading of it.
///     </para>
/// </remarks>
public static class DrawModeCatalog
{
    public const string Repeat = "repeat";
    public const string NoRepeat = "no-repeat";
    public const string HalfRepeat = "half-repeat";
    public const string Orchestrated = "orchestrated";
    public const string Unknown = "unknown";

    // The combined choice is read only for existing rosters. New methods share the sequential proof protocol.
    public const string OrchestratedOptionId = "builtin.orchestrated";
    public const string OrderId = "builtin.order";
    public const string GuaranteeId = "builtin.guarantee";
    public const string DeferId = "builtin.defer";
    public const string ExcludeId = "builtin.exclude";

    public static bool IsScheduled(string id) => id is OrderId or GuaranteeId or DeferId or ExcludeId or OrchestratedOptionId;

    /// <summary>
    ///     Every token the audit protocol accepts, in declaration order. The verifier's allow-list mirrors this
    ///     list exactly; adding a fifth mode means adding it to both sides before a build emits it.
    /// </summary>
    public static IReadOnlyList<string> Tokens { get; } = [Repeat, NoRepeat, HalfRepeat, Orchestrated];

    /// <summary>The audit token for a mode; <c>unknown</c> for an undefined value, never a thrown exception.</summary>
    public static string ToToken(DrawMode mode) => mode switch
    {
        DrawMode.Repeat => Repeat,
        DrawMode.NoRepeat => NoRepeat,
        DrawMode.HalfRepeat => HalfRepeat,
        DrawMode.Orchestrated => Orchestrated,
        _ => Unknown
    };

    /// <summary>Reads a token back. Case-sensitive on purpose: the wire vocabulary is lowercase-only.</summary>
    public static bool TryParse(string? token, out DrawMode mode)
    {
        switch (token)
        {
            case Repeat:
                mode = DrawMode.Repeat;
                return true;
            case NoRepeat:
                mode = DrawMode.NoRepeat;
                return true;
            case HalfRepeat:
                mode = DrawMode.HalfRepeat;
                return true;
            case Orchestrated:
                mode = DrawMode.Orchestrated;
                return true;
            default:
                mode = default;
                return false;
        }
    }
}