# Stellar.JobSystem

job system of the engine: a pool of worker threads, a ready queue and a planner of dependencies

| | |
|---|---|
| Level | `CoreModule` |
| Descriptor | `Stellar.JobSystem.stellar.module` |

## Layout

```
Stellar.JobSystem/
├── Stellar.JobSystem.stellar.module   what the engine knows about the module
├── src/Managed/Stellar.JobSystem/     the C# project
├── src/Native/                   native projects, if any: built first, their DLLs travel with the assembly
├── tests/                        test projects
├── Branding/Logo.svg             the icon of the module: a placeholder, replace it with your own
└── Docs/                         the documentation site of the module (docfx.json, published by .github/workflows/docs.yml)
```

## How it works

```
Schedule(job) ──► planner ──(dependencies completed)──► ready queue ──(batch of pieces)──► worker thread
                    ▲                                                                          │
                    └────────── a failed job cancels the jobs that depend on it ◄──────────────┘
```

- The core is native (`src/Native/Stellar.Native.JobSystem`, C ABI in `JobSystem/Abi.h` of the Kernel), so C# and C++ jobs
  share the threads and wait for each other. `src/Managed/Stellar.JobSystem` gives it C# jobs and implements the
  contracts of the Kernel: `JobThreadPool : IThreadPool`, `JobQueue : IJobQueue`, `JobScheduler : IJobScheduler`.
- The system is autonomous: its threads wait for work beside the main loop, and a scheduled job runs as soon as the
  jobs it depends on (`IJob.Dependencies`) have completed.
- `ParallelJob` / `ParallelForJob` run one job over a range of indices on several threads, in pieces of `Grain`.
- A thread that waits (`WaitForCompletion`, `WaitFor`) runs jobs meanwhile, so waiting inside a job never blocks.
- A job ends `Completed`, `Failed` or `Cancelled`. A cancelled one tells why (`JobCancelReasons` flags) and because of which
  job (`Cause`): C depends on B, B on A, A failed → C is `DependencyCancelled | DependencyFailed`, cause A.
- Settings: `JobThreads`, `JobBatch`, `JobHistory`.

## Working on it

```bash
stellar modules build Stellar.JobSystem --tests
```

A dependency on another module goes into `Dependencies` of the descriptor, then `stellar modules sync`: the
project gets the reference by itself.
