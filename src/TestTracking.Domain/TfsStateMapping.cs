namespace TestTracking.Domain;

public readonly record struct TfsStateMappingResult(WorkStatus? Status)
{
    public bool IsUnmapped => Status is null;

    public static TfsStateMappingResult Unmapped => new(null);
}

public sealed class TfsStateMapping
{
    private readonly IReadOnlyDictionary<string, WorkStatus> _states;

    public TfsStateMapping(IReadOnlyDictionary<string, WorkStatus> states)
    {
        ArgumentNullException.ThrowIfNull(states);

        var configuredStates = new Dictionary<string, WorkStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in states)
        {
            var rawState = pair.Key.Trim();
            if (rawState.Length == 0)
            {
                throw new ArgumentException("Mapped TFS states cannot be blank.", nameof(states));
            }

            if (!Enum.IsDefined(pair.Value))
            {
                throw new ArgumentOutOfRangeException(nameof(states), pair.Value, "Mapped status must be a legal local work status.");
            }

            if (!configuredStates.TryAdd(rawState, pair.Value))
            {
                throw new ArgumentException($"TFS state '{rawState}' is configured more than once.", nameof(states));
            }
        }

        _states = configuredStates;
    }

    public TfsStateMappingResult Map(string rawState)
    {
        ArgumentNullException.ThrowIfNull(rawState);
        return _states.TryGetValue(rawState.Trim(), out var status)
            ? new TfsStateMappingResult(status)
            : TfsStateMappingResult.Unmapped;
    }
}
