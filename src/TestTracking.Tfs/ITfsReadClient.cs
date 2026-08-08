using TestTracking.Domain;

namespace TestTracking.Tfs;

/// <summary>Read-only surface for Azure DevOps Server/TFS. No mutation operation is exposed.</summary>
public interface ITfsReadClient
{
    Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default);
    Task<TfsCapabilities> ProbeCapabilities(
        TfsSyncConfiguration configuration,
        CancellationToken cancellationToken = default) => ProbeCapabilities(cancellationToken);
    Task<IReadOnlyList<TfsStory>> QueryStories(
        IReadOnlyCollection<TfsScope> scopes,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisions(
        TfsStableKey storyKey,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCases(
        IReadOnlyCollection<TfsStableKey> storyKeys,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TfsTestResult>> GetTestResults(
        TfsTestPlanSelection plan,
        CancellationToken cancellationToken = default);
    Task<TfsIterationDates?> GetIterationDates(
        TfsScope scope,
        CancellationToken cancellationToken = default);

    Task<TfsCapabilities> ProbeCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        ProbeCapabilities(cancellationToken);

    Task<TfsCapabilities> ProbeCapabilitiesAsync(
        TfsSyncConfiguration configuration,
        CancellationToken cancellationToken = default) =>
        ProbeCapabilities(configuration, cancellationToken);

    Task<IReadOnlyList<TfsStory>> QueryStoriesAsync(
        IReadOnlyCollection<TfsScope> scopes,
        CancellationToken cancellationToken = default) => QueryStories(scopes, cancellationToken);

    Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisionsAsync(
        TfsStableKey storyKey,
        CancellationToken cancellationToken = default) => GetStoryRevisions(storyKey, cancellationToken);

    Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCasesAsync(
        IReadOnlyCollection<TfsStableKey> storyKeys,
        CancellationToken cancellationToken = default) => GetLinkedTestCases(storyKeys, cancellationToken);

    Task<IReadOnlyList<TfsTestResult>> GetTestResultsAsync(
        TfsTestPlanSelection plan,
        CancellationToken cancellationToken = default) => GetTestResults(plan, cancellationToken);

    Task<TfsIterationDates?> GetIterationDatesAsync(
        TfsScope scope,
        CancellationToken cancellationToken = default) => GetIterationDates(scope, cancellationToken);
}
