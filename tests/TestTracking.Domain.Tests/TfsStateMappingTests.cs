using TestTracking.Domain;

namespace TestTracking.Domain.Tests;

public sealed class TfsStateMappingTests
{
    [Fact]
    public void Stable_key_has_value_equality()
    {
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();

        Assert.Equal(
            new TfsStableKey(collection, project, 42),
            new TfsStableKey(collection, project, 42));
    }

    [Fact]
    public void Mapping_uses_only_explicit_configured_states()
    {
        var mapping = new TfsStateMapping(new Dictionary<string, WorkStatus>
        {
            ["New"] = WorkStatus.NotStarted,
            ["Doing"] = WorkStatus.InProgress,
            ["Done"] = WorkStatus.Completed,
        });

        Assert.Equal(WorkStatus.InProgress, mapping.Map("Doing").Status);
        Assert.Equal(WorkStatus.InProgress, mapping.Map(" doing ").Status);

        var unknown = mapping.Map("Almost Done");
        Assert.True(unknown.IsUnmapped);
        Assert.Null(unknown.Status);
    }

    [Fact]
    public void Mapping_rejects_a_value_outside_the_local_status_enum()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TfsStateMapping(new Dictionary<string, WorkStatus>
            {
                ["Bad configuration"] = (WorkStatus)999,
            }));
    }
}
