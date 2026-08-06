namespace TestTracking.Domain;

public readonly record struct TfsStableKey(Guid CollectionId, Guid ProjectId, int WorkItemId);
