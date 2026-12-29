using Stellar.Kernel;
using Stellar.Kernel.JobSystem;
using Stellar.Kernel.Lifecycle;

namespace Stellar.JobSystem.Jobs;

/// <summary>
/// The jobs a frame waits for, from the moment they are given until they end. Safe from any thread.
/// </summary>
/// <param name="fallback">The deadline of the jobs that name none.</param>
internal sealed class JobDeadlines(JobDeadline fallback)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Identifier, JobDeadline> _jobs = [];

    // Read without the lock: most frames and most jobs have nothing here
    private volatile int _count;

    private static JobDeadline Of(PipelineStage stage)
    {
        return stage switch
        {
            PipelineStage.PreUpdate => JobDeadline.PreUpdate,
            PipelineStage.FixedUpdate => JobDeadline.FixedUpdate,
            PipelineStage.Update => JobDeadline.Update,
            PipelineStage.PostUpdate => JobDeadline.PostUpdate,
            PipelineStage.PreRender => JobDeadline.PreRender,
            PipelineStage.Render => JobDeadline.Render,
            PipelineStage.PostRender => JobDeadline.PostRender,
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Not a stage of a pipeline")
        };
    }

    /// <summary>
    /// Remembers a job, if a frame waits for it.
    /// </summary>
    /// <returns>Whether it was added: not for a job without a deadline, nor for one that is here already.</returns>
    public bool Add(IJob job)
    {
        JobDeadline deadline = job.Deadline == JobDeadline.Default ? fallback : job.Deadline;
        if (deadline is JobDeadline.None or JobDeadline.Default)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_jobs.TryAdd(job.UID, deadline))
            {
                return false;
            }

            _count = _jobs.Count;
            return true;
        }
    }

    /// <summary>
    /// Forgets a job: it has ended, or was not taken.
    /// </summary>
    public void Remove(Identifier job)
    {
        if (_count == 0)
        {
            return;
        }

        lock (_gate)
        {
            _jobs.Remove(job);
            _count = _jobs.Count;
        }
    }

    /// <summary>
    /// Finds a job that must have ended before a stage.
    /// </summary>
    public bool TryFind(PipelineStage stage, out Identifier job)
    {
        job = default;
        if (_count == 0)
        {
            return false;
        }

        JobDeadline before = Of(stage);
        lock (_gate)
        {
            foreach ((Identifier id, JobDeadline deadline) in _jobs)
            {
                if (deadline != before && deadline != JobDeadline.NextPhase)
                {
                    continue;
                }

                job = id;
                return true;
            }
        }

        return false;
    }
}
