namespace TestTracking.Domain;

public enum TestOutcome
{
    Passed,
    Failed,
    Blocked,
    NotApplicable,
    NotRun,
    Paused,
    Unspecified,
}

public readonly record struct StoryTestCaseLink(TfsStableKey StoryKey, TfsStableKey TestCaseKey);

public readonly record struct TestCaseResult(
    TfsStableKey TestCaseKey,
    int TestPlanId,
    long ResultId,
    TestOutcome Outcome,
    DateTimeOffset? CompletedDate);

public sealed record TestCaseSummary(
    int Total,
    int Executed,
    int Passed,
    int Failed,
    int Blocked,
    int NotApplicable,
    int NotRun,
    decimal? PassRate);
