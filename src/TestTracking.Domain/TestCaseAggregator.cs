namespace TestTracking.Domain;

public static class TestCaseAggregator
{
    public static TestCaseSummary Aggregate(
        TfsStableKey storyKey,
        IEnumerable<StoryTestCaseLink> links,
        IEnumerable<TestCaseResult> results,
        IReadOnlySet<int> configuredTestPlanIds)
    {
        ArgumentNullException.ThrowIfNull(storyKey);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(configuredTestPlanIds);

        var testCases = new HashSet<TfsStableKey>();
        foreach (var link in links)
        {
            if (link.StoryKey is null || link.TestCaseKey is null)
            {
                throw new ArgumentException("Story and test case keys cannot be null.", nameof(links));
            }

            if (link.StoryKey == storyKey)
            {
                testCases.Add(link.TestCaseKey);
            }
        }

        var latestByTestCase = new Dictionary<TfsStableKey, TestCaseResult>();
        foreach (var result in results)
        {
            if (result.TestCaseKey is null)
            {
                throw new ArgumentException("Test case key cannot be null.", nameof(results));
            }

            if (!testCases.Contains(result.TestCaseKey) ||
                !configuredTestPlanIds.Contains(result.TestPlanId) ||
                result.CompletedDate is null)
            {
                continue;
            }

            if (!latestByTestCase.TryGetValue(result.TestCaseKey, out var current) ||
                result.CompletedDate > current.CompletedDate ||
                result.CompletedDate == current.CompletedDate && result.ResultId > current.ResultId)
            {
                latestByTestCase[result.TestCaseKey] = result;
            }
        }

        var passed = 0;
        var failed = 0;
        var blocked = 0;
        var notApplicable = 0;

        foreach (var result in latestByTestCase.Values)
        {
            switch (result.Outcome)
            {
                case TestOutcome.Passed:
                    passed++;
                    break;
                case TestOutcome.Failed:
                    failed++;
                    break;
                case TestOutcome.Blocked:
                    blocked++;
                    break;
                case TestOutcome.NotApplicable:
                    notApplicable++;
                    break;
                case TestOutcome.NotRun:
                case TestOutcome.Paused:
                case TestOutcome.Unspecified:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(results), result.Outcome, "Unknown test outcome.");
            }
        }

        var executed = passed + failed + blocked + notApplicable;
        return new TestCaseSummary(
            testCases.Count,
            executed,
            passed,
            failed,
            blocked,
            notApplicable,
            testCases.Count - executed,
            executed == 0 ? null : decimal.Divide(passed, executed));
    }
}
