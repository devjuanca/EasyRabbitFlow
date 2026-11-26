using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using EasyRabbitFlow.Tests.Helpers;

namespace EasyRabbitFlow.Tests;

public class ConsumerStateTrackerTests
{
    private static ConsumerRuntimeState Snapshot(ConsumerStateTracker tracker, int activeHandlers = 0)
        => tracker.Snapshot("orders", typeof(TestConsumer), "orders-consumer", activeHandlers, 5);

    [Fact]
    public void Snapshot_CarriesIdentityAndHandlerCounts()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Starting);

        var state = Snapshot(tracker, activeHandlers: 3);

        Assert.Equal("orders", state.QueueName);
        Assert.Equal(typeof(TestConsumer), state.ConsumerType);
        Assert.Equal("orders-consumer", state.ConsumerId);
        Assert.Equal(ConsumerStatus.Starting, state.Status);
        Assert.Equal(3, state.ActiveHandlers);
        Assert.Equal(5, state.MaxConcurrentHandlers);
        Assert.Equal(0, state.RecoveryCount);
        Assert.Null(state.LastError);
        Assert.Null(state.LastErrorUtc);
    }

    [Fact]
    public void Set_ChangesStatus_AndMovesStatusSince()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Starting);
        var before = Snapshot(tracker).StatusSinceUtc;

        Assert.True(tracker.Set(ConsumerStatus.Running));

        var state = Snapshot(tracker);
        Assert.Equal(ConsumerStatus.Running, state.Status);
        Assert.True(state.StatusSinceUtc >= before);
    }

    [Fact]
    public void Set_ToTheSameStatus_IsANoOp_AndKeepsStatusSince()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Running);
        var since = Snapshot(tracker).StatusSinceUtc;

        Assert.False(tracker.Set(ConsumerStatus.Running));

        Assert.Equal(since, Snapshot(tracker).StatusSinceUtc);
    }

    [Fact]
    public void TrySet_OnlyMovesFromTheExpectedStatus()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Starting);
        tracker.Set(ConsumerStatus.Recovering);

        // The initial setup finishing late must not hide a recovery that started meanwhile.
        Assert.False(tracker.TrySet(ConsumerStatus.Starting, ConsumerStatus.Running));
        Assert.Equal(ConsumerStatus.Recovering, tracker.Status);

        Assert.True(tracker.TrySet(ConsumerStatus.Recovering, ConsumerStatus.Running));
        Assert.Equal(ConsumerStatus.Running, tracker.Status);
    }

    [Fact]
    public void RecoverySucceeded_ReportsRunning_AndCountsEachRecovery()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Running);

        tracker.Set(ConsumerStatus.Recovering);
        tracker.RecoverySucceeded();
        tracker.Set(ConsumerStatus.Recovering);
        tracker.RecoverySucceeded();

        var state = Snapshot(tracker);
        Assert.Equal(ConsumerStatus.Running, state.Status);
        Assert.Equal(2, state.RecoveryCount);
    }

    [Fact]
    public void RecordError_KeepsTheLastError_WithoutChangingStatus()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Recovering);

        tracker.RecordError("Connection shutdown: 320 CONNECTION_FORCED");
        tracker.RecordError(new InvalidOperationException("broker unreachable"));

        var state = Snapshot(tracker);
        Assert.Equal(ConsumerStatus.Recovering, state.Status);
        Assert.Equal("InvalidOperationException: broker unreachable", state.LastError);
        Assert.NotNull(state.LastErrorUtc);
    }

    [Theory]
    [InlineData(ConsumerStatus.Running)]
    [InlineData(ConsumerStatus.Recovering)]
    [InlineData(ConsumerStatus.Faulted)]
    [InlineData(ConsumerStatus.Starting)]
    public void OnceStopping_OnlyStoppedIsAccepted(ConsumerStatus late)
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Running);
        tracker.Set(ConsumerStatus.Stopping);

        Assert.False(tracker.Set(late));
        Assert.Equal(ConsumerStatus.Stopping, tracker.Status);

        Assert.True(tracker.Set(ConsumerStatus.Stopped));
        Assert.Equal(ConsumerStatus.Stopped, tracker.Status);
    }

    [Fact]
    public void RecoveryFinishingAfterStop_DoesNotReportRunning_NorCount()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Recovering);
        tracker.Set(ConsumerStatus.Stopping);
        tracker.Set(ConsumerStatus.Stopped);

        tracker.RecoverySucceeded();

        var state = Snapshot(tracker);
        Assert.Equal(ConsumerStatus.Stopped, state.Status);
        Assert.Equal(0, state.RecoveryCount);
    }

    [Fact]
    public void Disabled_NeverChanges()
    {
        var tracker = new ConsumerStateTracker(ConsumerStatus.Disabled);

        Assert.False(tracker.Set(ConsumerStatus.Running));
        Assert.False(tracker.Set(ConsumerStatus.Stopped));

        Assert.Equal(ConsumerStatus.Disabled, tracker.Status);
    }
}
