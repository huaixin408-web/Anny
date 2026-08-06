using TestTracking.Domain;

namespace TestTracking.Domain.Tests;

public sealed class TestCaseAggregatorTests
{
    private readonly TfsStableKey _story = TfsStableKey.Create(Guid.NewGuid(), Guid.NewGuid(), 100);
    private readonly TfsStableKey _otherStory = TfsStableKey.Create(Guid.NewGuid(), Guid.NewGuid(), 200);

    [Fact]
    public void Direct_story_test_cases_are_deduplicated_and_total_ignores_plan_scope()
    {
        var caseOne = Key(1);
        var caseTwo = Key(2);
        var links = new[]
        {
            new StoryTestCaseLink(_story, caseOne),
            new StoryTestCaseLink(_story, caseOne),
            new StoryTestCaseLink(_story, caseTwo),
            new StoryTestCaseLink(_otherStory, Key(3)),
        };

        var summary = TestCaseAggregator.Aggregate(_story, links, [], new HashSet<int> { 10 });

        Assert.Equal(2, summary.Total);
        Assert.Equal(2, summary.NotRun);
    }

    [Fact]
    public void Latest_completed_result_is_selected_only_within_configured_plans()
    {
        var testCase = Key(1);
        var links = new[] { new StoryTestCaseLink(_story, testCase) };
        var earlier = new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.FromHours(8));
        var latest = earlier.AddHours(1);
        var results = new[]
        {
            new TestCaseResult(testCase, 10, 1, TestOutcome.Failed, earlier),
            new TestCaseResult(testCase, 99, 2, TestOutcome.Failed, latest.AddHours(1)),
            new TestCaseResult(testCase, 10, 3, TestOutcome.Passed, latest),
        };

        var summary = TestCaseAggregator.Aggregate(_story, links, results, new HashSet<int> { 10 });

        Assert.Equal(1, summary.Passed);
        Assert.Equal(0, summary.Failed);
        Assert.Equal(1, summary.Executed);
        Assert.Equal(1m, summary.PassRate);
    }

    [Fact]
    public void Result_id_breaks_completed_date_ties()
    {
        var testCase = Key(1);
        var completed = new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.FromHours(8));
        var results = new[]
        {
            new TestCaseResult(testCase, 10, 10, TestOutcome.Passed, completed),
            new TestCaseResult(testCase, 10, 11, TestOutcome.Blocked, completed),
        };

        var summary = TestCaseAggregator.Aggregate(
            _story,
            [new StoryTestCaseLink(_story, testCase)],
            results,
            new HashSet<int> { 10 });

        Assert.Equal(1, summary.Blocked);
        Assert.Equal(0, summary.Passed);
    }

    [Fact]
    public void Executed_counts_four_outcomes_and_zero_denominator_has_null_pass_rate()
    {
        var cases = Enumerable.Range(1, 5).Select(Key).ToArray();
        var links = cases.Select(testCase => new StoryTestCaseLink(_story, testCase)).ToArray();
        var completed = new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.FromHours(8));
        var results = new[]
        {
            new TestCaseResult(cases[0], 10, 1, TestOutcome.Passed, completed),
            new TestCaseResult(cases[1], 10, 2, TestOutcome.Failed, completed),
            new TestCaseResult(cases[2], 10, 3, TestOutcome.Blocked, completed),
            new TestCaseResult(cases[3], 10, 4, TestOutcome.NotApplicable, completed),
        };

        var summary = TestCaseAggregator.Aggregate(_story, links, results, new HashSet<int> { 10 });

        Assert.Equal(4, summary.Executed);
        Assert.Equal(1, summary.NotRun);
        Assert.Equal(0.25m, summary.PassRate);

        var noExecution = TestCaseAggregator.Aggregate(_story, links, [], new HashSet<int> { 10 });
        Assert.Null(noExecution.PassRate);
    }

    [Fact]
    public void Latest_non_executing_result_keeps_each_case_not_run()
    {
        var cases = Enumerable.Range(1, 3).Select(Key).ToArray();
        var links = cases.Select(testCase => new StoryTestCaseLink(_story, testCase)).ToArray();
        var earlier = new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.FromHours(8));
        var later = earlier.AddHours(1);
        var results = new[]
        {
            new TestCaseResult(cases[0], 10, 1, TestOutcome.Passed, earlier),
            new TestCaseResult(cases[0], 10, 2, TestOutcome.NotRun, later),
            new TestCaseResult(cases[1], 10, 3, TestOutcome.Paused, later),
            new TestCaseResult(cases[2], 10, 4, TestOutcome.Unspecified, later),
        };

        var summary = TestCaseAggregator.Aggregate(_story, links, results, new HashSet<int> { 10 });

        Assert.Equal(3, summary.Total);
        Assert.Equal(0, summary.Executed);
        Assert.Equal(3, summary.NotRun);
        Assert.Null(summary.PassRate);
    }

    [Fact]
    public void Aggregate_rejects_null_inputs_and_unknown_outcome()
    {
        Assert.Throws<ArgumentNullException>(() =>
            TestCaseAggregator.Aggregate(null!, [], [], new HashSet<int>()));
        Assert.Throws<ArgumentNullException>(() =>
            TestCaseAggregator.Aggregate(_story, null!, [], new HashSet<int>()));
        Assert.Throws<ArgumentNullException>(() =>
            TestCaseAggregator.Aggregate(_story, [], null!, new HashSet<int>()));
        Assert.Throws<ArgumentNullException>(() =>
            TestCaseAggregator.Aggregate(_story, [], [], null!));

        var testCase = Key(1);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TestCaseAggregator.Aggregate(
                _story,
                [new StoryTestCaseLink(_story, testCase)],
                [new TestCaseResult(testCase, 10, 1, (TestOutcome)999, DateTimeOffset.UtcNow)],
                new HashSet<int> { 10 }));
    }

    [Fact]
    public void Aggregate_rejects_links_with_null_or_default_keys()
    {
        var testCase = Key(1);
        var plans = new HashSet<int> { 10 };

        Assert.Throws<ArgumentException>(() =>
            TestCaseAggregator.Aggregate(
                _story,
                [new StoryTestCaseLink(null!, testCase)],
                [],
                plans));
        Assert.Throws<ArgumentException>(() =>
            TestCaseAggregator.Aggregate(
                _story,
                [new StoryTestCaseLink(_story, null!)],
                [],
                plans));
        Assert.Throws<ArgumentException>(() =>
            TestCaseAggregator.Aggregate(_story, [default], [], plans));
    }

    [Fact]
    public void Aggregate_rejects_results_with_null_or_default_test_case_key()
    {
        var testCase = Key(1);
        var links = new[] { new StoryTestCaseLink(_story, testCase) };
        var plans = new HashSet<int> { 10 };

        Assert.Throws<ArgumentException>(() =>
            TestCaseAggregator.Aggregate(
                _story,
                links,
                [new TestCaseResult(null!, 10, 1, TestOutcome.Passed, DateTimeOffset.UtcNow)],
                plans));
        Assert.Throws<ArgumentException>(() =>
            TestCaseAggregator.Aggregate(_story, links, [default], plans));
    }

    [Fact]
    public void Results_are_enumerated_once()
    {
        var testCase = Key(1);
        var results = new SingleEnumerationEnumerable<TestCaseResult>(
        [
            new TestCaseResult(testCase, 10, 1, TestOutcome.Failed, DateTimeOffset.UtcNow),
            new TestCaseResult(testCase, 10, 2, TestOutcome.Passed, DateTimeOffset.UtcNow.AddMinutes(1)),
        ]);

        var summary = TestCaseAggregator.Aggregate(
            _story,
            [new StoryTestCaseLink(_story, testCase)],
            results,
            new HashSet<int> { 10 });

        Assert.Equal(1, results.EnumerationCount);
        Assert.Equal(1, summary.Passed);
    }

    private TfsStableKey Key(int id) => TfsStableKey.Create(_story.CollectionId, _story.ProjectId, id);

    private sealed class SingleEnumerationEnumerable<T>(IEnumerable<T> source) : IEnumerable<T>
    {
        public int EnumerationCount { get; private set; }

        public IEnumerator<T> GetEnumerator()
        {
            EnumerationCount++;
            if (EnumerationCount > 1)
            {
                throw new InvalidOperationException("Sequence was enumerated more than once.");
            }

            return source.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
