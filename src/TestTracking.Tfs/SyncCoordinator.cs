using TestTracking.Domain;

namespace TestTracking.Tfs;

public sealed class SyncCoordinator
{
    private readonly ITfsReadClient _client;
    private readonly ISyncLeaseProvider _leaseProvider;
    private readonly ISyncSnapshotStore _store;
    private readonly Func<DateTimeOffset> _now;

    public SyncCoordinator(
        ITfsReadClient client,
        ISyncLeaseProvider leaseProvider,
        ISyncSnapshotStore store,
        Func<DateTimeOffset>? now = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _leaseProvider = leaseProvider ?? throw new ArgumentNullException(nameof(leaseProvider));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public Task<SyncRunResult> RetryAsync(
        TfsSyncConfiguration configuration,
        CancellationToken cancellationToken = default) => RunAsync(configuration, cancellationToken);

    public Task<SyncRunResult> RunScheduledAsync(
        TfsSyncConfiguration configuration,
        CancellationToken cancellationToken = default) => RunAsync(configuration, cancellationToken);

    public async Task<SyncRunResult> RunAsync(
        TfsSyncConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var runId = Guid.NewGuid();
        var attemptedAt = _now();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var running = new SyncRunRecord(runId, configuration.ConfigVersion, attemptedAt, null, SyncExecutionStatus.Running, null, counts);
        await _store.StartRunAsync(running, cancellationToken).ConfigureAwait(false);

        ISyncLease? lease = null;
        try
        {
            lease = await _leaseProvider.AcquireAsync(configuration.ConfigVersion, cancellationToken).ConfigureAwait(false);
            if (!lease.Acquired)
            {
                var skipped = running with { CompletedAt = _now(), Status = SyncExecutionStatus.Skipped };
                await _store.CompleteRunAsync(skipped, cancellationToken).ConfigureAwait(false);
                return new SyncRunResult(runId, SyncExecutionStatus.Skipped, configuration.ConfigVersion, null, null, counts);
            }

            var capabilities = await _client.ProbeCapabilities(configuration, cancellationToken).ConfigureAwait(false);
            if (!capabilities.IsSupported)
            {
                if (string.Equals(capabilities.ErrorCode, "CAPABILITY_TIMEOUT", StringComparison.Ordinal))
                {
                    throw new TfsTimeoutException("Capability probe timed out.");
                }

                throw new SyncStageException("CAPABILITIES");
            }

            var previousSnapshot = await _store.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
            var queriedStories = await _client.QueryStories(configuration.Scopes, cancellationToken).ConfigureAwait(false);
            var iterationDates = new Dictionary<Guid, TfsIterationDates?>();
            foreach (var scope in configuration.Scopes)
            {
                iterationDates[scope.ScopeId] = await _client.GetIterationDates(scope, cancellationToken).ConfigureAwait(false);
            }

            var stories = new List<TfsStory>(queriedStories.Count);
            foreach (var story in queriedStories)
            {
                var revisions = await _client.GetStoryRevisions(story.Key, cancellationToken).ConfigureAwait(false);
                stories.Add(story with
                {
                    EnteredMappedCompletedAt = FindMappedCompletion(revisions, configuration.MappedCompletedStates),
                    IterationDates = story.ScopeIds.Select(id => iterationDates.TryGetValue(id, out var dates) ? dates : null)
                        .FirstOrDefault(value => value is not null),
                });
            }

            stories = stories.Select(story => story with { IsHistorical = false }).ToList();
            var activeKeys = stories.Select(story => story.Key).ToHashSet();
            var historicalStories = previousSnapshot?.Stories
                .Where(story => !activeKeys.Contains(story.Key))
                .Select(story => story with { IsHistorical = true })
                .ToArray() ?? [];
            stories.AddRange(historicalStories);
            var historicalKeys = historicalStories.Select(story => story.Key).ToHashSet();

            var activeLinks = stories
                .Where(story => !story.IsHistorical)
                .SelectMany(story => story.DirectTestCaseLinks.Select(testCase => new StoryTestCaseLink(story.Key, testCase)))
                .ToArray();
            var historicalLinks = previousSnapshot?.Links
                .Where(link => historicalKeys.Contains(link.StoryKey))
                .ToArray() ?? [];
            var links = activeLinks
                .Concat(historicalLinks)
                .Distinct()
                .ToArray();
            counts["stories"] = stories.Count(story => !story.IsHistorical);
            counts["testCases"] = activeLinks.Select(link => link.TestCaseKey).Distinct().Count();

            var allResults = new List<TfsTestResult>();
            foreach (var plan in configuration.TestPlans.Distinct())
            {
                allResults.AddRange(await _client.GetTestResults(plan, cancellationToken).ConfigureAwait(false));
            }

            var fetchedResultCount = allResults.Count;
            var historicalTestCases = historicalLinks.Select(link => link.TestCaseKey).ToHashSet();
            if (previousSnapshot is not null && historicalTestCases.Count > 0)
            {
                allResults.AddRange(previousSnapshot.Results.Where(result => historicalTestCases.Contains(result.TestCaseKey)));
            }

            allResults = allResults
                .GroupBy(result => (result.TestCaseKey, result.TestPlanId, result.ResultId))
                .Select(group => group.First())
                .ToList();

            var configuredPlans = configuration.TestPlans.Select(plan => plan.PlanId).ToHashSet();
            var domainResults = allResults.Select(ToDomainResult).ToArray();
            var linksByStory = links
                .GroupBy(link => link.StoryKey)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<StoryTestCaseLink>)group.ToArray());
            var resultsByCase = domainResults
                .GroupBy(result => result.TestCaseKey)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<TestCaseResult>)group.ToArray());
            var aggregates = stories.Where(story => !story.IsHistorical).ToDictionary(story => story.Key, story =>
            {
                var storyLinks = linksByStory.TryGetValue(story.Key, out var scopedLinks)
                    ? scopedLinks
                    : [];
                var storyResults = storyLinks
                    .Select(link => resultsByCase.TryGetValue(link.TestCaseKey, out var scopedResults) ? scopedResults : [])
                    .SelectMany(value => value)
                    .ToArray();
                return TestCaseAggregator.Aggregate(story.Key, storyLinks, storyResults, configuredPlans);
            });
            counts["results"] = fetchedResultCount;

            var snapshotId = Guid.NewGuid();
            var staging = new SyncStagingData(snapshotId, runId, configuration.ConfigVersion, stories, links, allResults, aggregates,
                configuration.TestPlans.Select(plan => plan.PlanId).ToHashSet());
            await _store.StageAsync(staging, cancellationToken).ConfigureAwait(false);
            var completed = running with { CompletedAt = _now(), Status = SyncExecutionStatus.Succeeded };
            await _store.PublishAndCompleteAsync(runId, snapshotId, completed, cancellationToken).ConfigureAwait(false);
            try
            {
                // Publication is already committed; maintenance cleanup must not
                // turn a successful run into cancellation or failure.
                await _store.CleanupAsync(_now(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Maintenance cleanup is deliberately best effort after publication.
            }

            return new SyncRunResult(runId, SyncExecutionStatus.Succeeded, configuration.ConfigVersion, snapshotId, null, counts);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var cancelled = running with { CompletedAt = _now(), Status = SyncExecutionStatus.Cancelled };
            try
            {
                await _store.CompleteRunAsync(cancelled, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Cancellation is propagated even if best-effort run bookkeeping cannot complete.
            }

            throw;
        }
        catch (OperationCanceledException)
        {
            var timedOut = running with
            {
                CompletedAt = _now(),
                Status = SyncExecutionStatus.Failed,
                SanitizedError = TfsErrorSanitizer.Sanitize("SYNC", new TfsTimeoutException()),
            };
            try
            {
                await _store.CompleteRunAsync(timedOut, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Preserve the timeout result even if failure bookkeeping itself is unavailable.
            }

            return new SyncRunResult(runId, SyncExecutionStatus.Failed, configuration.ConfigVersion, null, timedOut.SanitizedError, counts);
        }
        catch (Exception exception)
        {
            var sanitized = TfsErrorSanitizer.Sanitize("SYNC", exception);
            var failed = running with { CompletedAt = _now(), Status = SyncExecutionStatus.Failed, SanitizedError = sanitized };
            await _store.CompleteRunAsync(failed, CancellationToken.None).ConfigureAwait(false);
            return new SyncRunResult(runId, SyncExecutionStatus.Failed, configuration.ConfigVersion, null, sanitized, counts);
        }
        finally
        {
            if (lease is not null)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static TestCaseResult ToDomainResult(TfsTestResult result) =>
        new(result.TestCaseKey, result.TestPlanId, result.ResultId, result.Outcome, result.CompletedDate);

    private static DateTimeOffset? FindMappedCompletion(
        IReadOnlyList<TfsStoryRevision> revisions,
        IReadOnlySet<string> mappedStates)
    {
        if (revisions.Count == 0 || mappedStates.Count == 0)
        {
            return null;
        }

        var ordered = revisions.OrderBy(value => value.Revision).ToArray();
        string? previous = null;
        foreach (var revision in ordered)
        {
            var isMapped = revision.State is not null && mappedStates.Contains(revision.State);
            var wasMapped = previous is not null && mappedStates.Contains(previous);
            if (isMapped && !wasMapped)
            {
                return revision.ChangedDate;
            }

            previous = revision.State;
        }

        return null;
    }
}
