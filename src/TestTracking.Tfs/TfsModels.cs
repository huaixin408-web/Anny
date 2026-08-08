using TestTracking.Domain;

namespace TestTracking.Tfs;

public sealed record TfsConnectionOptions
{
    public TfsConnectionOptions(
        string baseUrl,
        string collection,
        string project,
        string? secretReference,
        string apiVersion = "6.0")
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
        {
            throw new ArgumentException("A valid absolute TFS base URL is required.", nameof(baseUrl));
        }

        if (string.IsNullOrWhiteSpace(collection))
        {
            throw new ArgumentException("A collection is required.", nameof(collection));
        }

        if (string.IsNullOrWhiteSpace(project))
        {
            throw new ArgumentException("A project is required.", nameof(project));
        }

        if (!string.Equals(apiVersion, "6.0", StringComparison.Ordinal))
        {
            throw new ArgumentException("Azure DevOps Server 2020/2022 use API version 6.0.", nameof(apiVersion));
        }

        BaseUrl = baseUrl;
        Collection = collection;
        Project = project;
        SecretReference = secretReference;
        ApiVersion = apiVersion;
    }

    public string BaseUrl { get; }
    public string Collection { get; }
    public string Project { get; }
    public string? SecretReference { get; }
    public string ApiVersion { get; }

    public Uri BaseUri => new(BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
}

public sealed record TfsScope
{
    public TfsScope(Guid collectionId, Guid projectId, string areaPath, string iterationPath, Guid? scopeId = null)
    {
        CollectionId = collectionId;
        ProjectId = projectId;
        AreaPath = areaPath;
        IterationPath = iterationPath;
        ScopeId = scopeId ?? DeterministicScopeId(collectionId, projectId, areaPath, iterationPath);
    }

    public TfsScope(string areaPath, string iterationPath)
        : this(Guid.Empty, Guid.Empty, areaPath, iterationPath)
    {
    }

    public Guid CollectionId { get; }
    public Guid ProjectId { get; }
    public string AreaPath { get; }
    public string IterationPath { get; }
    public Guid ScopeId { get; }

    private static Guid DeterministicScopeId(Guid collectionId, Guid projectId, string area, string iteration)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{collectionId:N}|{projectId:N}|{area}|{iteration}"));
        return new Guid(bytes[..16]);
    }
}

public sealed record TfsWorkItemLink(string Relation, TfsStableKey Target);

public sealed record TfsStory(
    TfsStableKey Key,
    string? Title,
    string? State,
    DateTimeOffset? ChangedDate,
    IReadOnlyDictionary<string, object?> Fields,
    IReadOnlyList<TfsWorkItemLink> Relations,
    IReadOnlyList<TfsStableKey> DirectTestCaseLinks,
    IReadOnlySet<Guid> ScopeIds,
    DateTimeOffset? EnteredMappedCompletedAt = null,
    TfsIterationDates? IterationDates = null,
    bool IsHistorical = false);

public sealed record TfsStoryRevision(
    int Revision,
    string? State,
    DateTimeOffset? ChangedDate,
    IReadOnlyDictionary<string, object?> Fields);

public sealed record TfsIterationDates(string Path, DateOnly? StartDate, DateOnly? FinishDate);

public sealed record TfsTestPlanSelection(int PlanId, Guid CollectionId, Guid ProjectId);

public sealed record TfsTestResult(
    TfsStableKey TestCaseKey,
    int TestPlanId,
    long ResultId,
    TestOutcome Outcome,
    DateTimeOffset? CompletedDate,
    int? TestCaseId = null);

public sealed record TfsCapabilities(
    bool IsSupported,
    string? ServerVersion,
    bool WorkItemEndpointAvailable,
    bool TestPlanEndpointAvailable,
    bool TestRunEndpointAvailable,
    bool ReadOnly,
    IReadOnlyList<string> MissingItems,
    string? ErrorCode = null)
{
    public static TfsCapabilities Unsupported(string code, IEnumerable<string> missing) =>
        new(false, null, false, false, false, false, missing.ToArray(), code);
}

public sealed record TfsReadResult(
    IReadOnlyList<TfsStory> Stories,
    IReadOnlyList<TfsStoryRevision> Revisions,
    IReadOnlyList<TfsTestResult> Results);
