namespace TestTracking.Domain;

public sealed record TfsStableKey
{
    private TfsStableKey(Guid collectionId, Guid projectId, int workItemId)
    {
        CollectionId = collectionId;
        ProjectId = projectId;
        WorkItemId = workItemId;
    }

    public Guid CollectionId { get; }

    public Guid ProjectId { get; }

    public int WorkItemId { get; }

    public static TfsStableKey Create(Guid collectionId, Guid projectId, int workItemId)
    {
        if (collectionId == Guid.Empty)
        {
            throw new ArgumentException("Collection ID cannot be empty.", nameof(collectionId));
        }

        if (projectId == Guid.Empty)
        {
            throw new ArgumentException("Project ID cannot be empty.", nameof(projectId));
        }

        if (workItemId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workItemId), "Work item ID must be positive.");
        }

        return new TfsStableKey(collectionId, projectId, workItemId);
    }
}
