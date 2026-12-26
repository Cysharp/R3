using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace R3.Tests.OperatorTests;

public class SubscribeAwaitTest
{
    [Fact]
    public void Switch_ReentrantCancellationKeepsNewestOperation()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        var values = new List<int>();
        var tokens = new Dictionary<int, CancellationToken>();
        using var subscription = subject.SubscribeAwait((value, token) =>
        {
            values.Add(value);
            tokens.Add(value, token);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            if (value == 1)
            {
                token.Register(() => subject.OnNext(3));
            }

            return new ValueTask(completion.Task);
        }, AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnNext(2); // Cancelling 1 synchronously publishes 3.

        values.ShouldBe([1, 3, 2]);

        subject.OnNext(4);

        tokens[3].IsCancellationRequested.ShouldBeTrue();
        tokens[2].IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public void Switch_CanceledOperationFinishingAfterSynchronousReplacementDoesNotStall()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        var firstCompletion = new TaskCompletionSource();
        var values = new List<int>();
        using var subscription = subject.SubscribeAwait((value, _) =>
        {
            values.Add(value);
            return value == 1 ? new ValueTask(firstCompletion.Task) : ValueTask.CompletedTask;
        }, AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnNext(2);
        firstCompletion.SetResult();
        subject.OnNext(3);

        values.ShouldBe([1, 2, 3]);
    }

    [Fact]
    public void Switch_DisposalFromCancellationCallbackDoesNotStartReplacement()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        IDisposable? subscription = null;
        var values = new List<int>();
        var firstCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        subscription = subject.SubscribeAwait((value, token) =>
        {
            values.Add(value);
            if (value == 1)
            {
                token.Register(() => subscription!.Dispose());
                return new ValueTask(firstCompletion.Task);
            }

            return ValueTask.CompletedTask;
        }, AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnNext(2);

        values.ShouldBe([1]);
        firstCompletion.SetResult();
    }

    [Fact]
    public async Task Switch_CompletionDuringCancellationWaitsForLatestOperationOnce()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        var firstCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downstreamCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completionCount = 0;
        using var subscription = subject.SubscribeAwait((value, token) =>
        {
            if (value == 1)
            {
                token.Register(subject.OnCompleted);
                return new ValueTask(firstCompletion.Task);
            }

            return new ValueTask(replacementCompletion.Task);
        }, _ =>
        {
            completionCount++;
            downstreamCompletion.SetResult();
        }, AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnNext(2);
        downstreamCompletion.Task.IsCompleted.ShouldBeFalse();

        replacementCompletion.SetResult();
        await downstreamCompletion.Task;

        completionCount.ShouldBe(1);
        subject.OnNext(3);
        completionCount.ShouldBe(1);
        firstCompletion.SetResult();
    }

    [Fact]
    public void Switch_CancellationCallbackExceptionDoesNotLeaveRunningStateStuck()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        var values = new List<int>();
        var errors = new List<Exception>();
        var firstCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = subject.SubscribeAwait((value, token) =>
        {
            values.Add(value);
            if (value == 1)
            {
                token.Register(() => throw new InvalidOperationException("cancel callback"));
                return new ValueTask(firstCompletion.Task);
            }

            return ValueTask.CompletedTask;
        }, errors.Add, _ => { }, AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnNext(2);
        subject.OnNext(3);

        values.ShouldBe([1, 2, 3]);
        errors.Count.ShouldBe(1);
        errors[0].ShouldBeOfType<AggregateException>();
        firstCompletion.SetResult();
    }

    [Fact]
    public void Switch_SynchronousCompletionAndExceptionResume()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        var values = new List<int>();
        var errors = new List<Exception>();
        var completed = false;
        using var subscription = subject.SubscribeAwait((value, _) =>
        {
            if (value == 1)
            {
                return ValueTask.FromException(new InvalidOperationException("expected"));
            }

            values.Add(value);
            return ValueTask.CompletedTask;
        }, errors.Add, _ => completed = true, AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnNext(2);
        subject.OnCompleted();

        errors.Count.ShouldBe(1);
        errors[0].Message.ShouldBe("expected");
        values.ShouldBe([2]);
        completed.ShouldBeTrue();
    }

    [Fact]
    public async Task Switch_AsynchronousCompletionWaitsForCurrentOperation()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downstreamCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = subject.SubscribeAwait((_, _) => new ValueTask(completion.Task),
            _ => downstreamCompletion.SetResult(), AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnCompleted();
        downstreamCompletion.Task.IsCompleted.ShouldBeFalse();

        completion.SetResult();
        await downstreamCompletion.Task;
    }

    [Fact]
    public void Switch_DisposalCancelsCurrentOperation()
    {
        SynchronizationContext.SetSynchronizationContext(null);

        var subject = new Subject<int>();
        var token = CancellationToken.None;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var subscription = subject.SubscribeAwait((_, cancellationToken) =>
        {
            calls++;
            token = cancellationToken;
            return new ValueTask(completion.Task);
        }, AwaitOperation.Switch);

        subject.OnNext(1);
        subscription.Dispose();
        subject.OnNext(2);

        token.IsCancellationRequested.ShouldBeTrue();
        calls.ShouldBe(1);
        completion.SetResult();
    }

    [Fact]
    public void Sequential()
    {
        SynchronizationContext.SetSynchronizationContext(null); // xUnit insert fucking SynchronizationContext so ignore it.

        var subject = new Subject<int>();
        var timeProvider = new FakeTimeProvider();

        var liveList = new List<int>();
        using var _ = subject
            .SubscribeAwait(async (x, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), timeProvider, ct);
                liveList.Add(x * 100);
            }, AwaitOperation.Sequential);

        subject.OnNext(1);
        subject.OnNext(2);

        liveList.ShouldBe([]);

        timeProvider.Advance(2);
        liveList.ShouldBe([]);

        timeProvider.Advance(1);
        liveList.ShouldBe([100]);

        timeProvider.Advance(2);
        liveList.ShouldBe([100]);

        subject.OnNext(3);

        timeProvider.Advance(1);
        liveList.ShouldBe([100, 200]);

        timeProvider.Advance(3);
        liveList.ShouldBe([100, 200, 300]);

        subject.OnCompleted();
    }

    [Fact]
    public void Drop()
    {
        SynchronizationContext.SetSynchronizationContext(null); // xUnit insert fucking SynchronizationContext so ignore it.

        var subject = new Subject<int>();
        var timeProvider = new FakeTimeProvider();

        var liveList = new List<int>();
        using var _ = subject
            .SubscribeAwait(async (x, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), timeProvider, ct);
                liveList.Add(x * 100);
            }, AwaitOperation.Drop);

        subject.OnNext(1);
        subject.OnNext(2);

        liveList.ShouldBe([]);

        timeProvider.Advance(2);
        liveList.ShouldBe([]);

        timeProvider.Advance(1);
        liveList.ShouldBe([100]);

        timeProvider.Advance(2);
        liveList.ShouldBe([100]);

        subject.OnNext(3);

        timeProvider.Advance(1);
        liveList.ShouldBe([100]);

        timeProvider.Advance(2);
        liveList.ShouldBe([100, 300]);

        subject.OnCompleted();
    }

    [Fact]
    public void Parallel()
    {
        SynchronizationContext.SetSynchronizationContext(null); // xUnit insert fucking SynchronizationContext so ignore it.

        var subject = new Subject<int>();
        var timeProvider = new FakeTimeProvider();

        var liveList = new List<int>();
        using var _ = subject
            .SubscribeAwait(async (x, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), timeProvider, ct);
                liveList.Add(x * 100);
            }, AwaitOperation.Parallel);

        subject.OnNext(1);
        subject.OnNext(2);

        liveList.ShouldBe([]);

        timeProvider.Advance(2);
        liveList.ShouldBe([]);

        timeProvider.Advance(1);
        liveList.ShouldBe([100, 200]);

        timeProvider.Advance(2);
        liveList.ShouldBe([100, 200]);

        subject.OnNext(3);

        timeProvider.Advance(1);
        liveList.ShouldBe([100, 200]);

        timeProvider.Advance(2);
        liveList.ShouldBe([100, 200, 300]);

        subject.OnCompleted();
    }

    [Fact]
    public void Switch()
    {
        SynchronizationContext.SetSynchronizationContext(null); // xUnit insert fucking SynchronizationContext so ignore it.

        var subject = new Subject<int>();
        var timeProvider = new FakeTimeProvider();

        var liveList = new List<int>();
        using var _ = subject
            .SubscribeAwait(async (x, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), timeProvider, ct);
                liveList.Add(x * 100);
            }, AwaitOperation.Switch);

        subject.OnNext(1);
        subject.OnNext(2); // disposed 1

        liveList.ShouldBe([]);

        timeProvider.Advance(2);
        liveList.ShouldBe([]);

        timeProvider.Advance(1);
        liveList.ShouldBe([200]);

        timeProvider.Advance(2);
        liveList.ShouldBe([200]);

        subject.OnNext(3);

        timeProvider.Advance(1);
        liveList.ShouldBe([200]);

        timeProvider.Advance(3);
        liveList.ShouldBe([200, 300]);

        subject.OnCompleted();
    }

    [Fact]
    public void ParallelLimit()
    {
        SynchronizationContext.SetSynchronizationContext(null); // xUnit insert fucking SynchronizationContext so ignore it.

        var subject = new Subject<int>();
        var timeProvider = new FakeTimeProvider();

        var liveList = new List<int>();
        using var _ = subject
            .SubscribeAwait(async (x, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), timeProvider, ct);
                liveList.Add(x * 100);
            }, AwaitOperation.Parallel, maxConcurrent: 2);

        subject.OnNext(1);
        subject.OnNext(2);
        subject.OnNext(3);

        liveList.ShouldBe([]);

        timeProvider.Advance(2);
        liveList.ShouldBe([]);

        timeProvider.Advance(1); // start 3
        liveList.ShouldBe([100, 200]);

        timeProvider.Advance(3);
        liveList.ShouldBe([100, 200, 300]);

        subject.OnCompleted();
    }

    [Fact]
    public void ThrottleFirstLast()
    {
        SynchronizationContext.SetSynchronizationContext(null); // xUnit insert fucking SynchronizationContext so ignore it.

        var subject = new Subject<int>();
        var timeProvider = new FakeTimeProvider();

        var liveList = new List<int>();
        using var _ = subject
            .SubscribeAwait(async (x, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3), timeProvider, ct);
                liveList.Add(x * 100);
            }, AwaitOperation.ThrottleFirstLast);

        subject.OnNext(1);
        subject.OnNext(2);
        subject.OnNext(3);
        subject.OnNext(4);
        subject.OnNext(5);

        liveList.ShouldBe([]);

        timeProvider.Advance(2);
        liveList.ShouldBe([]);

        timeProvider.Advance(1);
        liveList.ShouldBe([100]);

        timeProvider.Advance(3);
        liveList.ShouldBe([100,500]);

        subject.OnNext(6);
        subject.OnNext(7);
        subject.OnNext(8);
        subject.OnNext(9);

        timeProvider.Advance(3);
        liveList.ShouldBe([100,500,600]);

        timeProvider.Advance(3);
        liveList.ShouldBe([100,500,600,900]);

        subject.OnCompleted();
    }
}
