using Stellar.Kernel;
using Stellar.Kernel.JobSystem;
using Stellar.Kernel.Lifecycle;

namespace Stellar.JobSystem.Tests;

/// <summary>
/// What a frame waits for. Without threads nothing runs unless the waiting thread runs it, so every test is exact.
/// </summary>
public sealed class DeadlineTests
{
    private readonly List<string> _ran = [];

    private Job Named(string name, JobDeadline deadline = JobDeadline.Default, params Identifier[] dependencies)
    {
        return new Job(_ => _ran.Add(name)) { Deadline = deadline, Dependencies = dependencies };
    }

    [Fact]
    public void AStage_WaitsForTheJobsOfItsDeadline_AndForNoOthers()
    {
        using var test = new TestSystem();
        test.Scheduler.Schedule([
            Named("loading"), Named("sounds", JobDeadline.None),
            Named("animation", JobDeadline.Render), Named("physics", JobDeadline.Update)
        ]);

        test.Scheduler.WaitForDeadline(PipelineStage.PreUpdate, TestSystem.Timeout).Should().BeTrue();
        _ran.Should().BeEmpty();

        test.Scheduler.WaitForDeadline(PipelineStage.Update, TestSystem.Timeout).Should().BeTrue();
        _ran.Should().Equal("physics");

        test.Scheduler.WaitForDeadline(PipelineStage.Render, TestSystem.Timeout).Should().BeTrue();
        _ran.Should().Equal("physics", "animation");
    }

    [Theory]
    [InlineData(PipelineStage.PreUpdate)]
    [InlineData(PipelineStage.FixedUpdate)]
    [InlineData(PipelineStage.Update)]
    [InlineData(PipelineStage.PostUpdate)]
    [InlineData(PipelineStage.PreRender)]
    [InlineData(PipelineStage.Render)]
    [InlineData(PipelineStage.PostRender)]
    public void NextPhase_IsWhateverStageComes_AndEveryStageHasItsDeadline(PipelineStage stage)
    {
        using var test = new TestSystem();
        test.Scheduler.Schedule([
            Named("next", JobDeadline.NextPhase), Named("own", Enum.Parse<JobDeadline>($"{stage}"))
        ]);

        test.Scheduler.WaitForDeadline(stage, TestSystem.Timeout).Should().BeTrue();

        _ran.Should().BeEquivalentTo("next", "own");
    }

    [Fact]
    public void TheDeadlineOfTheSystem_IsForTheJobsThatNameNone()
    {
        using var test = new TestSystem(deadline: JobDeadline.NextPhase);
        test.Scheduler.Schedule(
            [Named("silent"), Named("loading", JobDeadline.None), Named("late", JobDeadline.Render)]);

        test.Scheduler.WaitForDeadline(PipelineStage.Update, TestSystem.Timeout).Should().BeTrue();

        _ran.Should().Equal("silent");
    }

    [Fact]
    public void WhatTheJobWaitsFor_IsRunToo()
    {
        using var test = new TestSystem();
        Job root = Named("root");
        test.Scheduler.Schedule([root, Named("end", JobDeadline.Render, root.UID)]);

        test.Scheduler.WaitForDeadline(PipelineStage.Render, TestSystem.Timeout).Should().BeTrue();

        _ran.Should().Equal("root", "end");
    }

    [Fact]
    public void AJobOutOfTime_IsStillWaitedForTheNextTime()
    {
        using var release = new ManualResetEventSlim();
        using var test = new TestSystem();
        using var started = new ManualResetEventSlim();
        test.Scheduler.Schedule(new Job(_ =>
        {
            started.Set();
            release.Wait();
        }) { Deadline = JobDeadline.Render });
        test.System.Pool.Start(1);
        started.Wait(TimeSpan.FromSeconds(TestSystem.Timeout)).Should().BeTrue();

        test.Scheduler.WaitForDeadline(PipelineStage.Render, 0.05).Should().BeFalse();
        release.Set();
        test.Scheduler.WaitForDeadline(PipelineStage.Render, TestSystem.Timeout).Should().BeTrue();
    }

    [Fact]
    public void AJobTakenAway_Cancelled_OrRefused_IsNotWaitedFor()
    {
        using var test = new TestSystem();
        Job taken = Named("taken", JobDeadline.Render);
        test.Scheduler.Schedule(taken);
        test.System.Queue.TryDequeue(out _).Should().BeTrue();

        test.Scheduler.Schedule(Named("cancelled", JobDeadline.Render));
        test.Scheduler.Reset();

        Job twice = Named("twice");
        test.Scheduler.Schedule(twice);
        var same = new Job(_ => { }) { UID = twice.UID, Deadline = JobDeadline.Render };
        test.Scheduler.Invoking(it => it.Schedule(same)).Should().Throw<InvalidOperationException>();

        test.Scheduler.WaitForDeadline(PipelineStage.Render, 0).Should().BeTrue();
        _ran.Should().BeEmpty();
    }
}
