using Stellar.Kernel.JobSystem;

namespace Stellar.JobSystem.Tests;

public sealed class QueueAndPoolTests
{
    [Fact]
    public void TryDequeue_TakesAJobThatHasNotStarted_AndItsDependentsAreCancelled()
    {
        using var test = new TestSystem();
        var job = new Job(_ => { });
        var dependent = new Job(_ => { }) { Dependencies = [job.UID] };
        test.Scheduler.Schedule([job, dependent]);
        test.System.Queue.JobCount.Should().Be(1, "the dependent is not ready");

        test.System.Queue.TryDequeue(out IJob taken).Should().BeTrue();

        taken.Should().BeSameAs(job);
        test.System.Queue.IsEmpty.Should().BeTrue();
        test.Scheduler.GetState(job.UID).CancelReasons.Should().Be(JobCancelReasons.Taken);
        test.Ended(dependent).CancelReasons.Should().Be(JobCancelReasons.DependencyCancelled | JobCancelReasons.Taken);
        test.System.Queue.TryDequeue(out _).Should().BeFalse();
    }

    [Fact]
    public void Enqueue_SkipsThePlanner()
    {
        using var test = new TestSystem();
        bool ran = false;
        // Would be cancelled by the planner: nobody knows this dependency
        var job = new Job(_ => ran = true) { Dependencies = [Kernel.Identifier.New()] };

        test.System.Queue.Enqueue(job);
        test.WaitAll();

        ran.Should().BeTrue();
    }

    [Fact]
    public void Clear_CancelsTheReadyJobs()
    {
        using var test = new TestSystem();
        var job = new Job(_ => { });
        test.Scheduler.Schedule(job);

        test.System.Queue.Clear();

        test.Ended(job).CancelReasons.Should().Be(JobCancelReasons.Cleared);
        test.System.PendingCount.Should().Be(0);
    }

    [Fact]
    public void Resize_ChangesTheThreads_AndKeepsTheQueue()
    {
        using var test = new TestSystem(2);
        test.System.Pool.Resize(3);
        test.System.Pool.ThreadCount.Should().Be(3);

        test.System.Pool.Stop();
        test.System.Pool.ThreadCount.Should().Be(0);
        test.System.Pool.IsRunning.Should().BeFalse();

        bool ran = false;
        test.Scheduler.Schedule(new Job(_ => ran = true));
        ran.Should().BeFalse("no thread takes it");
        test.System.Pool.Start(1);
        test.WaitAll();
        ran.Should().BeTrue();

        test.System.Pool.Invoking(pool => pool.Start(0)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task StartAsync_CompletesWhenTheSchedulerStops()
    {
        using var test = new TestSystem();
        Task running = test.Scheduler.StartAsync();

        SpinWait.SpinUntil(() => test.Scheduler.IsRunning, TimeSpan.FromSeconds(TestSystem.Timeout)).Should().BeTrue();
        test.System.Pool.ThreadCount.Should().Be(0, "the pool is left as it is");
        running.IsCompleted.Should().BeFalse();

        test.Scheduler.Stop();
        (await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(TestSystem.Timeout)))).Should().BeSameAs(running);
    }

    [Fact]
    public void Run_MakesTheCallerAWorker_UntilStop()
    {
        using var test = new TestSystem();
        int runner = 0;
        var thread = new Thread(() =>
        {
            runner = Environment.CurrentManagedThreadId;
            test.Scheduler.Run();
        });
        thread.Start();

        int ranOn = 0;
        var job = new Job(_ => ranOn = Environment.CurrentManagedThreadId);
        test.Scheduler.Schedule(job);
        SpinWait.SpinUntil(() => ranOn != 0, TimeSpan.FromSeconds(TestSystem.Timeout)).Should().BeTrue();

        test.Scheduler.Stop();
        thread.Join(TimeSpan.FromSeconds(TestSystem.Timeout)).Should().BeTrue();
        ranOn.Should().Be(runner);
    }

    [Fact]
    public void AWaitingThread_DoesNotRunTheJobBehind()
    {
        using var test = new TestSystem();
        bool ran = false;

        var quick = new Job((_) => { });
        var behind = new Job((_) => { ran = true; });

        test.Scheduler.Schedule([quick, behind]);

        test.Scheduler.WaitFor(quick.UID, TestSystem.Timeout).Should().BeTrue();
        ran.Should().BeFalse();
    }

    [Fact]
    public void WaitForOnly_LeavesAloneTheJobsBefore_WhateverTheirPriority()
    {
        using var test = new TestSystem();
        bool ran = false;
        var before = new Job(_ => ran = true);
        var urgent = new Job(_ => ran = true) { Priority = 10 };
        var mine = new Job(_ => { });
        test.Scheduler.Schedule([before, urgent, mine]);

        test.Scheduler.WaitForOnly(mine.UID, TestSystem.Timeout).Should().BeTrue();

        ran.Should().BeFalse("a frame that waits for its own job must not pick up a level being loaded");
        test.System.PendingCount.Should().Be(2);
        test.WaitAll();
        ran.Should().BeTrue("waiting for everything runs everything");
    }

    [Fact]
    public void WaitForOnly_RunsWhatTheJobWaitsFor_HoweverFar()
    {
        // No thread: without help the wait would never end
        using var test = new TestSystem();
        List<string> order = [];
        var other = new Job(_ => order.Add("other"));
        var root = new Job(_ => order.Add("root"));
        var left = new Job(_ => order.Add("left")) { Dependencies = [root.UID] };
        var right = new ParallelForJob(20, (index, _) =>
        {
            if (index == 0)
            {
                order.Add("right");
            }
        }) { Dependencies = [root.UID] };
        var end = new Job(_ => order.Add("end")) { Dependencies = [left.UID, right.UID] };
        test.Scheduler.Schedule([other, root, left, right, end]);

        test.Scheduler.WaitForOnly(end.UID, TestSystem.Timeout).Should().BeTrue();

        order.Should().HaveCount(4).And.StartWith("root").And.EndWith("end").And.NotContain("other");
    }

    [Fact]
    public void ALongJob_DoesNotHoldTheJobBehindIt()
    {
        using ManualResetEventSlim started = new();
        using ManualResetEventSlim release = new();
        using TestSystem test = new();

        var quick = new Job((_) => { });
        var slow = new Job((_) =>
        {
            started.Set();
            release.Wait();
        });

        test.Scheduler.Schedule([slow, quick]);
        test.System.Pool.Start(2);

        try
        {
            started.Wait(TimeSpan.FromSeconds(TestSystem.Timeout)).Should().BeTrue();
            test.Scheduler.WaitFor(quick.UID, 1).Should().BeTrue();
        }
        finally
        {
            release.Set();
        }
    }
}
