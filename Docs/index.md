# Stellar.JobSystem

job system of the engine: a pool of worker threads, a ready queue and a planner of dependencies

A `CoreModule` module of [StellarEngine](prometheus:stellar-engine). Its documentation is on the [docs site](prometheus:stellar-jobsystem), built from the Markdown files of `Docs/`; the whole engine, with every module, is on the [site of the engine](prometheus:stellar-engine).

## Using it

Add `Stellar.JobSystem` to `Dependencies` of your module or project descriptor, then:

```powershell
stellar modules sync
```

## Giving jobs

The module publishes one service, `IJobSystem`; its scheduler takes the jobs:

```csharp
IJobScheduler scheduler = services.Get<IJobSystem>().Scheduler;

var load = new Job(_ => LoadLevel());
var bake = new Job(_ => BakeLights()) { Dependencies = [load.UID], Priority = 10 };
var collide = new ParallelForJob(pairs.Length, (index, _) => Collide(pairs[index])) { Grain = 64 };

scheduler.Schedule([load, bake, collide]);
scheduler.WaitFor(bake.UID);
```

- A job runs once every job of `Dependencies` has completed, highest `Priority` first, on the threads of the pool.
- A job is a range of parts: `Job` has one, `ParallelForJob` runs its parts in pieces of `Grain` on several threads.
- A job that fails cancels the jobs that depend on it; each tells why (`JobState.CancelReasons`) and because of which
  job (`JobState.Cause`). `IJobSystem.Ended` tells every end; failures go to the failure system of the engine.
- A thread that waits (`WaitFor`, `WaitForCompletion`) runs jobs meanwhile: waiting inside a job never blocks.
  `WaitForOnly` helps with one job and the ones it depends on, so a long job of others never keeps the thread.
- A wait lasts until the handlers of `IJobSystem.Ended` are done with that job; what they do for other jobs does not
  hold it. A handler must not wait for the job it is told about, nor for one cancelled because of it.
- A job costs a few microseconds by itself, more with more threads. Give many small things as one `ParallelForJob`: a
  thousand tiny ones took 18-69 us that way, and 2-10 ms as a thousand of `Job`.
- A job may have a deadline, and the frame waits for it by itself: see [below](#jobs-and-frames).
- C++ jobs share the same threads and wait for C# ones: the native part implements the job contracts of the Kernel.

## Jobs and frames

A frame does not know about jobs unless they have a deadline: by when the frame needs them. The primary loop waits for
them right before that phase, and helps with them as `WaitForOnly` does.

```csharp
new ParallelForJob(count, Animate) { Deadline = JobDeadline.Render };  // before Render of this frame
new Job(_ => Sort()) { Deadline = JobDeadline.NextPhase };             // before whatever phase comes next
new Job(_ => LoadLevel()) { Deadline = JobDeadline.None };             // no frame waits: it may take seconds
```

A job that names none has the deadline of the setting `Deadline`: `None`, unless the game changes it. With `NextPhase`
every job is over before the next phase, and the long ones must say `None` themselves.

- A deadline that has passed when the job is given is the one of the next frame.
- A job with a deadline must not wait for the main thread (`IMainThreadDispatcher.InvokeAsync(...).Wait()`), nor may
  the handlers of its end: the main thread is waiting for them. `Post` is fine.
- Only the primary loop keeps deadlines. Jobs of C++ have none.

## Settings

The module has its own, in the `Runtime` section of `Stellar.JobSystem.stellar.project`, baked into the module. A game
changes them with keys `Stellar.JobSystem:<Setting>` in its own `Runtime` section, or on the command line
(`--stellar:Stellar.JobSystem:Threads=4`), which wins. A value that cannot be read is told in the log and left at its
default.

| Setting | Default | What it is |
|---|---|---|
| `Threads` | one per core, less the main thread | The worker threads |
| `Batch` | `8` | The pieces a thread takes from the queue at once |
| `Deadline` | `None` | By when a frame needs the jobs that do not say it themselves ([above](#jobs-and-frames)) |
| `History` | `4096` | The ended jobs remembered for jobs that depend on them later |

## Working on it

```powershell
stellar modules build Stellar.JobSystem --tests
```

See [the README](https://github.com/QuantumDevTeam/Stellar.JobSystem#readme) for the layout of the module.
