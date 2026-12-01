# Stellar.JobSystem

job system of the engine: a pool of worker threads, a ready queue and a planner of dependencies

A `CoreModule` module of [StellarEngine](prometheus:stellar-engine). Its documentation is on the [docs site](prometheus:stellar-jobsystem), built from the Markdown files of `Docs/`; the whole engine, with every module, is on the [site of the engine](prometheus:stellar-engine).

## Using it

Add `Stellar.JobSystem` to `Dependencies` of your module or project descriptor, then:

```powershell
stellar modules sync
```

## Working on it

```powershell
stellar modules build Stellar.JobSystem --tests
```

See [the README](../README.md) for the layout of the module.
