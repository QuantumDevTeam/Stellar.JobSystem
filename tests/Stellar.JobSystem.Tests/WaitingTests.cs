using Stellar.Kernel;

// Every job of a test has ended before what it captured is disposed
// ReSharper disable AccessToDisposedClosure
namespace Stellar.JobSystem.Tests;

/// <summary>
/// Whom a waiting thread waits for, and which threads wake up for new work.
/// </summary>
public sealed class WaitingTests
{
    private const int ThreadCount = 4;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(TestSystem.Timeout);

    private static bool Wait(JobScheduler scheduler, Identifier job, bool only, double seconds)
    {
        return only ? scheduler.WaitForOnly(job, seconds) : scheduler.WaitFor(job, seconds);
    }

    /// <summary>
    /// A job that ends only when <see cref="ThreadCount"/> of them run at once: with a thread left asleep it fails.
    /// </summary>
    private static Job Meeting(Barrier barrier, CountdownEvent met, params Identifier[] dependencies)
    {
        return new Job(_ =>
        {
            if (barrier.SignalAndWait(Timeout))
            {
                met.Signal();
            }
        }) { Dependencies = dependencies };
    }

    [Fact]
    public void AWaitOfNoTime_RunsWhatIsReady_WithoutAnyThreads()
    {
        using var test = new TestSystem();
        int parts = 0;
        var first = new ParallelForJob(100, (_, _) => parts++) { Grain = 10 };
        var second = new Job(_ => parts++) { Dependencies = [first.UID] };
        test.Scheduler.Schedule(first);
        test.Scheduler.Schedule(second);

        test.Scheduler.WaitForOnly(second.UID, 0).Should().BeTrue();

        parts.Should().Be(101);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWait_IsNotHeldByTheHandlerOfAnotherJob(bool only)
    {
        using var inHandler = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var test = new TestSystem(2);
        var other = new Job(_ => { });
        test.System.Ended += state =>
        {
            if (state.Job != other.UID)
            {
                return;
            }

            inHandler.Set();
            release.Wait();
        };

        try
        {
            test.Scheduler.Schedule(other);
            inHandler.Wait(Timeout).Should().BeTrue();
            var mine = new Job(_ => { });
            test.Scheduler.Schedule(mine);

            Wait(test.Scheduler, mine.UID, only, 2).Should().BeTrue("only the other job is still being told");
        }
        finally
        {
            release.Set();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWait_LastsUntilTheHandlerOfItsJobIsDone(bool only)
    {
        using var inHandler = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var test = new TestSystem(1);
        var mine = new Job(_ => { });
        test.System.Ended += _ =>
        {
            inHandler.Set();
            release.Wait();
        };

        try
        {
            test.Scheduler.Schedule(mine);
            inHandler.Wait(Timeout).Should().BeTrue();

            Wait(test.Scheduler, mine.UID, only, 0.05).Should().BeFalse("whoever waits may read what the handler did");
            test.Scheduler.WaitForCompletion(0.05).Should().BeFalse("it waits for every handler");
        }
        finally
        {
            release.Set();
        }

        Wait(test.Scheduler, mine.UID, only, TestSystem.Timeout).Should().BeTrue();
        test.WaitAll();
    }

    [Fact]
    public void AHandler_MayWaitForAnotherJob()
    {
        using var test = new TestSystem(2);
        using var done = new ManualResetEventSlim();
        var next = new Job(_ => { });
        var job = new Job(_ => { });
        test.System.Ended += state =>
        {
            if (state.Job == job.UID && test.Scheduler.WaitFor(next.UID, TestSystem.Timeout))
            {
                done.Set();
            }
        };

        test.Scheduler.Schedule([job, next]);

        done.Wait(Timeout).Should().BeTrue("the news of its own job must not hold it");
    }

    [Fact]
    public void AsManyThreadsWakeUp_AsThereArePieces()
    {
        using var barrier = new Barrier(ThreadCount);
        using var started = new CountdownEvent(ThreadCount);
        using var met = new CountdownEvent(ThreadCount);
        using var test = new TestSystem(ThreadCount);

        // Until every thread has started, the first one takes the pieces of all
        for (int index = 0; index < ThreadCount; index++)
        {
            test.Scheduler.Schedule(Meeting(barrier, started));
        }

        started.Wait(Timeout).Should().BeTrue();

        test.Scheduler.Schedule(new ParallelForJob(ThreadCount, (_, _) =>
        {
            if (barrier.SignalAndWait(Timeout))
            {
                met.Signal();
            }
        }));

        met.Wait(Timeout).Should().BeTrue("every piece needs a thread of its own");
    }

    [Fact]
    public void AThreadWakesUp_ForEachJobGiven_AndForEachOneThatBecomesReady()
    {
        using var barrier = new Barrier(ThreadCount);
        using var given = new CountdownEvent(ThreadCount);
        using var released = new CountdownEvent(ThreadCount);
        using var test = new TestSystem(ThreadCount);

        for (int index = 0; index < ThreadCount; index++)
        {
            test.Scheduler.Schedule(Meeting(barrier, given));
        }

        given.Wait(Timeout).Should().BeTrue("each job given wakes a thread");

        var root = new Job(_ => { });
        test.Scheduler.Schedule(
            [root, .. Enumerable.Range(0, ThreadCount).Select(_ => Meeting(barrier, released, root.UID))]);

        released.Wait(Timeout).Should().BeTrue("the end of one job made several ready");
    }

    [Fact]
    public void NoJobIsForgotten_WhenManyThreadsGiveThem()
    {
        const int givers = 4;
        const int jobs = 2000;
        using var ran = new CountdownEvent(givers * jobs * 2);
        using var test = new TestSystem(ThreadCount);

        Parallel.For(0, givers, new ParallelOptions { MaxDegreeOfParallelism = givers }, _ =>
        {
            for (int index = 0; index < jobs; index++)
            {
                var first = new Job(_ => ran.Signal());
                test.Scheduler.Schedule([first, new Job(_ => ran.Signal()) { Dependencies = [first.UID] }]);

                // Lets the threads fall asleep now and then: a lost wake-up shows itself only then
                if (index % 100 == 0)
                {
                    Thread.Sleep(1);
                }
            }
        });

        // Not WaitForCompletion: it would run the forgotten ones itself
        ran.Wait(Timeout).Should().BeTrue($"{ran.CurrentCount} jobs were left in the queue");
    }

    [Fact]
    public async Task AJobGivenWhileThePoolStops_IsRunByTheThreadThatStays()
    {
        using var test = new TestSystem();
        Task running = test.Scheduler.StartAsync();
        SpinWait.SpinUntil(() => test.Scheduler.IsRunning, Timeout).Should().BeTrue();

        for (int round = 0; round < 50; round++)
        {
            using var ran = new ManualResetEventSlim();
            test.System.Pool.Start(ThreadCount);
            Task stop = Task.Run(() => test.System.Pool.Stop());
            test.Scheduler.Schedule(new Job(_ => ran.Set()));

            ran.Wait(Timeout).Should().BeTrue("a thread that leaves must not take the wake-up with it");
            await stop.WaitAsync(Timeout);
        }

        running.IsCompleted.Should().BeFalse();
    }
}
