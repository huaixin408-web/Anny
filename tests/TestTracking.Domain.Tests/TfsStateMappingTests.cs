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
            TfsStableKey.Create(collection, project, 42),
            TfsStableKey.Create(collection, project, 42));
    }

    [Fact]
    public void Stable_key_rejects_empty_ids_and_non_positive_work_item_id()
    {
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => TfsStableKey.Create(Guid.Empty, project, 42));
        Assert.Throws<ArgumentException>(() => TfsStableKey.Create(collection, Guid.Empty, 42));
        Assert.Throws<ArgumentOutOfRangeException>(() => TfsStableKey.Create(collection, project, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TfsStableKey.Create(collection, project, -1));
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

    [Fact]
    public void Mapping_rejects_null_or_invalid_configuration_input()
    {
        Assert.Throws<ArgumentNullException>(() => new TfsStateMapping(null!));
        Assert.Throws<ArgumentException>(() =>
            new TfsStateMapping(new Dictionary<string, WorkStatus> { [" "] = WorkStatus.NotStarted }));
        Assert.Throws<ArgumentException>(() =>
            new TfsStateMapping(new Dictionary<string, WorkStatus>
            {
                ["New"] = WorkStatus.NotStarted,
                [" new "] = WorkStatus.InProgress,
            }));

        var mapping = new TfsStateMapping(new Dictionary<string, WorkStatus>());
        Assert.Throws<ArgumentNullException>(() => mapping.Map(null!));
    }
}
