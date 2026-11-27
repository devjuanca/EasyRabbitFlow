using EasyRabbitFlow.Exceptions;
using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;

namespace EasyRabbitFlow.Tests;

public class PublishOutcomeTests
{
    private static readonly Exception Cancelled = new OperationCanceledException();

    private static readonly Exception ConnectionLost = new System.IO.IOException("connection reset");

    private static readonly Exception Unroutable = new RabbitFlowUnroutableMessageException("orders", "eu", 312, "NO_ROUTE");

    [Fact]
    public void NothingHandedToTheBroker_IsNotSent_WhateverTheError()
    {
        Assert.Equal(PublishOutcome.NotSent, RabbitFlowPublisher.ClassifyFailure(Cancelled, handedToBroker: false));
        Assert.Equal(PublishOutcome.NotSent, RabbitFlowPublisher.ClassifyFailure(ConnectionLost, handedToBroker: false));
        Assert.Equal(PublishOutcome.NotSent, RabbitFlowPublisher.ClassifyFailure(new InvalidOperationException("serialization"), handedToBroker: false));
    }

    [Fact]
    public void ReturnedMessage_IsReturned()
    {
        Assert.Equal(PublishOutcome.Returned, RabbitFlowPublisher.ClassifyFailure(Unroutable, handedToBroker: true));
    }

    [Fact]
    public void CancellationOrLostConnection_AfterHandingTheMessage_IsUnknown_NeverNotSent()
    {
        // The broker may have accepted the message before the confirmation was lost: claiming "not sent" here would
        // invite a retry that duplicates it.
        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyFailure(Cancelled, handedToBroker: true));
        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyFailure(ConnectionLost, handedToBroker: true));
        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyFailure(new TimeoutException(), handedToBroker: true));
    }

    [Theory]
    [InlineData(ChannelMode.Confirm)]
    [InlineData(ChannelMode.Transactional)]
    public void Batch_FailedBeforeSendingTheMessage_IsNotSent(ChannelMode mode)
    {
        Assert.Equal(PublishOutcome.NotSent, RabbitFlowPublisher.ClassifyBatchFailure(new ArgumentNullException("messages[3]"), failedBeforeSend: true, mode, commitStarted: false));
    }

    [Fact]
    public void TransactionalBatch_ThatNeverReachedTheCommit_IsNotSent_EvenAfterPublishing()
    {
        // Whatever was published inside the transaction is discarded with it.
        Assert.Equal(PublishOutcome.NotSent, RabbitFlowPublisher.ClassifyBatchFailure(ConnectionLost, failedBeforeSend: false, ChannelMode.Transactional, commitStarted: false));
        Assert.Equal(PublishOutcome.NotSent, RabbitFlowPublisher.ClassifyBatchFailure(Cancelled, failedBeforeSend: false, ChannelMode.Transactional, commitStarted: false));
    }

    [Fact]
    public void TransactionalBatch_WhoseCommitDidNotComplete_IsUnknown()
    {
        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyBatchFailure(Cancelled, failedBeforeSend: false, ChannelMode.Transactional, commitStarted: true));
        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyBatchFailure(ConnectionLost, failedBeforeSend: false, ChannelMode.Transactional, commitStarted: true));
    }

    [Fact]
    public void TransactionalBatch_CommittedWithAReturnedMessage_IsReturned()
    {
        Assert.Equal(PublishOutcome.Returned, RabbitFlowPublisher.ClassifyBatchFailure(Unroutable, failedBeforeSend: false, ChannelMode.Transactional, commitStarted: true));
    }

    [Fact]
    public void ConfirmBatch_FailureOfAMessageAlreadySent_FollowsTheSingleMessageRules()
    {
        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyBatchFailure(Cancelled, failedBeforeSend: false, ChannelMode.Confirm, commitStarted: false));
        Assert.Equal(PublishOutcome.Returned, RabbitFlowPublisher.ClassifyBatchFailure(Unroutable, failedBeforeSend: false, ChannelMode.Confirm, commitStarted: false));
    }

    [Theory]
    [InlineData(typeof(PublishResult))]
    [InlineData(typeof(BatchPublishResult))]
    public void ResultFactories_AreFoundByName(Type resultType)
    {
        // Applications fake publish results in their tests by calling these factories by name, because the result
        // types have no public constructor. A second method with the same name would make that lookup ambiguous.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;

        Assert.NotNull(resultType.GetMethod("Successful", flags));
        Assert.NotNull(resultType.GetMethod("Failed", flags));
    }

    [Fact]
    public void FailedFactoryWithoutAnOutcome_ReportsUnknown()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;

        var failed = (PublishResult)typeof(PublishResult).GetMethod("Failed", flags)!.Invoke(null, new object[] { "orders", "", "id-1", ConnectionLost })!;
        var succeeded = (PublishResult)typeof(PublishResult).GetMethod("Successful", flags)!.Invoke(null, new object[] { "orders", "", "id-1" })!;

        Assert.False(failed.Success);
        Assert.Equal(PublishOutcome.Unknown, failed.Outcome);
        Assert.True(succeeded.Success);
        Assert.Equal(PublishOutcome.Confirmed, succeeded.Outcome);
    }

    [Fact]
    public void PublicFactories_BuildSingleResults_AsThePublisherReturnsThem()
    {
        var confirmed = PublishResult.Confirmed("orders", "eu", "id-1");

        Assert.True(confirmed.Success);
        Assert.Equal(PublishOutcome.Confirmed, confirmed.Outcome);
        Assert.Equal("orders", confirmed.Destination);
        Assert.Equal("eu", confirmed.RoutingKey);
        Assert.Equal("id-1", confirmed.MessageId);
        Assert.Null(confirmed.Error);

        var failed = PublishResult.Failed("orders", "eu", "id-2", ConnectionLost, PublishOutcome.Unknown);

        Assert.False(failed.Success);
        Assert.Equal(PublishOutcome.Unknown, failed.Outcome);
        Assert.Same(ConnectionLost, failed.Error);
        Assert.Equal("id-2", failed.MessageId);
    }

    [Theory]
    [InlineData(PublishOutcome.Returned)]
    [InlineData(PublishOutcome.Rejected)]
    [InlineData(PublishOutcome.NotSent)]
    [InlineData(PublishOutcome.Unknown)]
    public void PublicFailedFactory_AcceptsEveryFailureOutcome(PublishOutcome outcome)
    {
        Assert.Equal(outcome, PublishResult.Failed("orders", "", "id", ConnectionLost, outcome).Outcome);
        Assert.Equal(outcome, BatchPublishResult.Failed("orders", "", ChannelMode.Confirm, 3, ConnectionLost, outcome).Outcome);
    }

    [Fact]
    public void PublicFailedFactory_RejectsTheConfirmedOutcome_AndAMissingError()
    {
        Assert.Throws<ArgumentException>(() => PublishResult.Failed("orders", "", "id", ConnectionLost, PublishOutcome.Confirmed));
        Assert.Throws<ArgumentNullException>(() => PublishResult.Failed("orders", "", "id", null!, PublishOutcome.Unknown));
        Assert.Throws<ArgumentException>(() => BatchPublishResult.Failed("orders", "", ChannelMode.Confirm, 3, ConnectionLost, PublishOutcome.Confirmed));
        Assert.Throws<ArgumentNullException>(() => BatchPublishResult.Failed("orders", "", ChannelMode.Confirm, 3, null!, PublishOutcome.Unknown));
    }

    [Fact]
    public void PublicFactories_BuildBatchResults_AsThePublisherReturnsThem()
    {
        var ids = new[] { "a", "b", "c" };

        var confirmed = BatchPublishResult.Confirmed("orders", "", ChannelMode.Transactional, ids);

        Assert.True(confirmed.Success);
        Assert.Equal(PublishOutcome.Confirmed, confirmed.Outcome);
        Assert.Equal(3, confirmed.MessageCount);
        Assert.Equal(ids, confirmed.MessageIds);
        Assert.Equal(ids, confirmed.ConfirmedMessageIds);
        Assert.Equal(ChannelMode.Transactional, confirmed.ChannelMode);

        var failed = BatchPublishResult.Failed("orders", "", ChannelMode.Confirm, 3, ConnectionLost, PublishOutcome.Rejected, ids, new[] { "a" });

        Assert.False(failed.Success);
        Assert.Equal(PublishOutcome.Rejected, failed.Outcome);
        Assert.Equal(3, failed.MessageCount);
        Assert.Equal(ids, failed.MessageIds);
        Assert.Equal(new[] { "a" }, failed.ConfirmedMessageIds);
        Assert.Same(ConnectionLost, failed.Error);

        var bare = BatchPublishResult.Failed("orders", "", ChannelMode.Confirm, 3, ConnectionLost, PublishOutcome.NotSent);

        Assert.Empty(bare.MessageIds);
        Assert.Empty(bare.ConfirmedMessageIds);
    }

    [Fact]
    public void WindowWithMixedFailures_ReportsTheUnknownOne_WhateverFailedFirst()
    {
        // A refused or returned message says something certain; a lost confirmation does not. One uncertain message
        // makes the whole batch uncertain.
        Assert.Same(ConnectionLost, RabbitFlowPublisher.MostUncertainFailure(Unroutable, ConnectionLost));
        Assert.Same(ConnectionLost, RabbitFlowPublisher.MostUncertainFailure(ConnectionLost, Unroutable));
        Assert.Same(Cancelled, RabbitFlowPublisher.MostUncertainFailure(Unroutable, Cancelled));
    }

    [Fact]
    public void WindowWithFailuresOfTheSameKind_KeepsTheEarliest()
    {
        var laterUnroutable = new RabbitFlowUnroutableMessageException("orders", "us", 312, "NO_ROUTE");

        Assert.Same(Unroutable, RabbitFlowPublisher.MostUncertainFailure(Unroutable, laterUnroutable));
        Assert.Same(ConnectionLost, RabbitFlowPublisher.MostUncertainFailure(ConnectionLost, Cancelled));
        Assert.Same(Unroutable, RabbitFlowPublisher.MostUncertainFailure(null, Unroutable));
    }

    [Fact]
    public void WindowWithARefusedMessageAndALostConfirmation_ClassifiesTheBatchAsUnknown()
    {
        var representative = RabbitFlowPublisher.MostUncertainFailure(Unroutable, ConnectionLost);

        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyBatchFailure(representative, failedBeforeSend: false, ChannelMode.Confirm, commitStarted: false));
    }

    // A negative acknowledgement from the broker, as the client reports it: a publish error that is not a return.
    private static readonly Exception Nacked = new RabbitMQ.Client.Exceptions.PublishException(7, isReturn: false);

    [Fact]
    public void NegativeAcknowledgement_IsRejected()
    {
        Assert.Equal(PublishOutcome.Rejected, RabbitFlowPublisher.ClassifyFailure(Nacked, handedToBroker: true));
        Assert.Equal(PublishOutcome.Returned, RabbitFlowPublisher.ClassifyFailure(new RabbitMQ.Client.Exceptions.PublishException(8, isReturn: true), handedToBroker: true));
    }

    [Fact]
    public void WindowWithANackAndALostConfirmation_ReportsUnknown_WhateverFailedFirst()
    {
        Assert.Same(ConnectionLost, RabbitFlowPublisher.MostUncertainFailure(Nacked, ConnectionLost));
        Assert.Same(ConnectionLost, RabbitFlowPublisher.MostUncertainFailure(ConnectionLost, Nacked));

        Assert.Equal(PublishOutcome.Unknown, RabbitFlowPublisher.ClassifyBatchFailure(
            RabbitFlowPublisher.MostUncertainFailure(Nacked, Cancelled), failedBeforeSend: false, ChannelMode.Confirm, commitStarted: false));
    }

    [Fact]
    public void WindowWithOnlyNacks_IsRejected_AndKeepsTheEarliest()
    {
        var laterNack = new RabbitMQ.Client.Exceptions.PublishException(9, isReturn: false);

        var representative = RabbitFlowPublisher.MostUncertainFailure(Nacked, laterNack);

        Assert.Same(Nacked, representative);
        Assert.Equal(PublishOutcome.Rejected, RabbitFlowPublisher.ClassifyBatchFailure(representative, failedBeforeSend: false, ChannelMode.Confirm, commitStarted: false));
    }

    [Fact]
    public void WindowWithANackAndAReturn_KeepsTheEarliest_BecauseBothAreCertain()
    {
        Assert.Same(Nacked, RabbitFlowPublisher.MostUncertainFailure(Nacked, Unroutable));
        Assert.Same(Unroutable, RabbitFlowPublisher.MostUncertainFailure(Unroutable, Nacked));
    }
}
