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

        var testCases = links
            .Where(link => link.StoryKey == storyKey)
            .Select(link => link.TestCaseKey)
            .Distinct()
            .ToArray();
        var testCaseSet = testCases.ToHashSet();

        var latestByTestCase = new Dictionary<TfsStableKey, TestCaseResult>();
        foreach (var result in results)
        {
            if (!testCaseSet.Contains(result.TestCaseKey) ||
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
            testCases.Length,
            executed,
            passed,
            failed,
            blocked,
            notApplicable,
            testCases.Length - executed,
            executed == 0 ? null : decimal.Divide(passed, executed));
    }
}
