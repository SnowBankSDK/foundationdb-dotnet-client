---
name: foundationdb-aspire
description: How to run a FoundationDB cluster and connect to it from .NET — getting the IFdbDatabaseProvider that the keys/transactions/layers skills assume you already have. Covers the ways to get a provider (plain DI services.AddFoundationDb, FdbDatabaseProvider.Create, or Aspire), the Aspire AppHost integration (FoundationDB.Aspire.Hosting — builder.AddFoundationDb starts a Docker cluster, AddFoundationDbCluster connects to an existing one), the Aspire client integration (FoundationDB.Aspire — builder.AddFoundationDb reads the injected connection), wiring with WithReference and WaitFor, launching with the aspire CLI vs plain dotnet run plus launchSettings, the native client (libfdb_c via UseNativeClient, the platforms FoundationDB.Client.Native ships, and the macOS system-library fallback), and the client-vs-cluster version-compatibility rule (FoundationDB.Client.Native follows the cluster's major.minor, FoundationDB.Client is independent of it, apiVersion stays within what both the binding and the native client support). Use whenever code opens or connects to a cluster, registers AddFoundationDb, runs an Aspire host, or hits libfdb_c load failures or transactions that hang on a fresh cluster.
---

# FoundationDB — Running a cluster & connecting from .NET (Aspire, the native client)

The **`foundationdb-keys-and-layers`**, **`foundationdb-transactions`**, and **`foundationdb-advanced-layers`** skills all start from an `IFdbDatabase` / `IFdbDatabaseProvider` you already have. This skill is about getting there: standing up a cluster, loading the native client correctly, and connecting — including the .NET Aspire integration shipped in this repo (`FoundationDB.Aspire.Hosting` + `FoundationDB.Aspire`).

---

## 1. Getting an `IFdbDatabaseProvider`

Application code resolves an **`IFdbDatabaseProvider`** (then `await provider.GetDatabase(ct)` or, more commonly, the retry-loop methods). Five ways to create one:

| Way | API | When |
|---|---|---|
| **Plain DI** | `services.AddFoundationDb(apiVersion, opt => …)` → `IFdbDatabaseProviderBuilder` (registers `IFdbDatabaseProvider`) | a regular host, you supply the cluster file via config |
| **No DI** | `FdbDatabaseProvider.Create(new FdbDatabaseProviderOptions { ApiVersion = 730, … })` | tools/tests/standalone; call `provider.Start()` |
| **Aspire client** | `builder.AddFoundationDb("fdb", settings, options)` | the connection string is injected by an Aspire AppHost (see §3) |
| **FdbLite** | package `FoundationDB.FdbLite`: `services.AddFdbLite(730, path)` | no cluster: a single-process file or in-memory store for an edge node, a tool or local state (see §1b) |
| **FakeDb** | package `FoundationDB.FakeDb`: `services.AddFakeDb(730)` or `AddFakeDb(store)` | tests without a cluster: an in-memory emulator (see §1b) |

`apiVersion` selects the client API level and **caps the features you can use**: `730` ⇒ FoundationDB 7.3 semantics, `740` ⇒ 7.4, `800` ⇒ 8.0. The binding on this branch (8.0) supports **610 up to 800** (the 7.4.x packages stop at 740); `Fdb.GetMaxSafeApiVersion()` returns the highest level that both the binding and the loaded native client support. `Fdb.GetDefaultApiVersion()` (the public accessor) returns **730**, which is why 730 appears in most examples. API 800 removes the tenant APIs: `GetTenant`/`OpenTenant` throw `NotSupportedException` and are `[Obsolete]` (diagnostic `FDB0800`), so store each tenant under its own directory subspace instead. Pick the level whose semantics you actually rely on, not the newest available: raising it is a behavior change, and it must stay ≤ the highest level of the binding and of the native client (§6). The provider also carries a **root** `FdbPath` (a directory-layer partition); everything else resolves relative to it.

Plain-DI / no-DI namespaces: `FoundationDB.DependencyInjection`. These all still need the **native client** loaded (§5).

## 1b. Without a cluster: FdbLite and FakeDb

Both providers run the regular `IFdbDatabaseProvider` API (retry loops, layers, watches) in the current process, with no native client and no Docker. Both share one emulator core (`FdbEmulatedDatabase`): read-your-writes, snapshot reads, conflict detection, atomic mutations, versionstamps, key selectors, watches, and the retry loop with its idempotency support. Only the storage differs.

| | FdbLite | FakeDb |
|---|---|---|
| Package | `FoundationDB.FdbLite` (.NET 10+) | `FoundationDB.FakeDb` |
| For | edge nodes, tools, local durable state | tests |
| Storage | copy-on-write B+tree over a memory-mapped file, or a non-persistent in-memory store | in-memory only |
| Durability | file store: crash-safe commits (two-flush protocol), survives restarts | none, the data dies with the store |
| Old versions | keeps the current and the previous version, so the file stays bounded | keeps 5 seconds of versions by default, on the store's clock |
| DI | `AddFdbLite(apiVersion, path, root, configure)`, `AddFdbLite(apiVersion, root, configure)` (in memory unless `configure` sets `Path`), `AddFdbLite(store, root, configure)` | `AddFakeDb(apiVersion, root, configure, time)`, `AddFakeDb(store, root, configure)` |
| Shared store | `FdbLiteStore.OpenOrCreateFile(path, FdbLiteGeometry.Default, apiVersion: 730)` or `FdbLiteStore.CreateInMemory(FdbLiteGeometry.Default)` | `new FakeDbStore(730, time: ...)` |

- `root` is the root directory path of the database (`FdbPath.Root` when omitted). `configure` receives `FdbLiteProviderOptions` (`Path`, `Geometry`, `Retention`, `Time`, read-only, transaction logging) or `FakeDbProviderOptions` (`Retention`, `Time`, plus the common `FdbDatabaseProviderOptions`).
- **Sharing:** the overloads that take a store use it as is. The caller owns the store and disposes it. `Path`, `Geometry`, `Retention` and `Time` have no effect then: the creator of the store set them. Pass one `FakeDbStore` (or `FdbLiteStore`) to every host of a test, so that emulated processes see the same data. Starting a provider with an `apiVersion` above the store's fails.
- **FdbLite file:** one process opens a given file at a time (the file is opened with `FileShare.Read`). The geometry (default: 32 KiB pages) is fixed at creation and an existing file keeps its own. A missing parent directory is created. There is no network, no replication and no multi-tenant isolation: a real cluster stays the target for shared data.
- **API level:** the emulator supports 610 up to 730. A higher `apiVersion` fails when the store opens, and features of level 800 (for example the limit of `GetRangeSplitPoints`) throw `NotSupportedException`.

**What is emulated, and what is not.** The FakeDb README states that the emulator cannot replicate a live cluster 1 to 1 and should only be used to test application logic: validate against a real cluster before concluding anything. Beyond that:
- **Conflicts, retries, versionstamps, watches, automatic idempotency** (`AutomaticIdempotency`, `IdempotencyId`, from API 720): emulated, so a handler that is safe to run twice on a cluster is safe here, and one that is not fails here too. Watches may be spuriously fired or deferred under chaos (`store.Buggify.EnableChaos(name)`), and `store.Buggify.LoseNextCommitAck()` produces a `CommitUnknownResult`. Chaos is on by default in the dual-backend test harness of this repo.
- **Read versions:** a read at a version older than the retention window throws `TransactionTooOld`, as a cluster does after about 5 seconds. FakeDb measures that window on the store's clock, so a test that never advances a fake clock never ages out a version.
- **Not emulated** (no code path raises them): the key, value and transaction size limits (`KeyTooLarge`, `ValueTooLarge`, `TransactionTooLarge`) and the `Timeout` option (the value is stored and never read). A test cannot prove that a handler fits the 10 MB or 5-second budgets: design for them as the `foundationdb-transactions` skill says and check on a cluster.
- **Performance and latency:** no network round trip, so timings, round-trip counts and contention differ from a cluster. Draw no benchmark conclusion from them.

**A fresh store has no directories.** Business code that calls `location.Resolve(tr)` throws `InvalidOperationException` until a startup step has called `location.ResolveOrCreate(tr)` once (see the `foundationdb-keys-and-layers` skill, section 6). `TryResolve(tr)` returns `null`. This holds on a new cluster too, and shows up immediately on FdbLite and FakeDb because every test and every first start begins empty.

**Virtual time and retry back-off.** Pass a `TimeProvider` (a `FakeTimeProvider`, or a test clock that is also one) as the `time` argument of `new FakeDbStore(730, time: clock)` or `AddFakeDb(730, time: clock)`, or as `Time` of `FdbLiteProviderOptions`. Without an explicit value, the `TimeProvider` registered in DI applies, then the system clock. The retention window, the retry back-off and watch timeouts then follow virtual time. `store.RetryDelayMaximum` is `TimeSpan.Zero` by default, so a retryable error retries at once. Raise it (and `RetryDelayInitial`, default 1 ms) only for a test of recovery timing: the exponential delay then follows the store's clock and costs no real time under a fake clock.

**FdbLite sample** (adapted from `Sandbox/HelloWorld/HelloWorld.Agent`, an edge node with local state):

```csharp
// Program.cs: same IFdbDatabaseProvider as a cloud node gets from AddFoundationDb
builder.Services.AddFdbLite(730, localStorePath); // e.g. <LocalApplicationData>/HelloWorld/Agent/<node>/state.fdblite

// the state class: startup code creates the directory, readers use TryResolve
var location = provider.Root["Agent"];
await provider.WriteAsync(async tr =>
{
	var subspace = await location.ResolveOrCreate(tr); // a fresh file has no directories
	tr.Set(subspace.Key(1), FdbValue.ToJson(config));
}, ct);
```

**FakeDb sample** (adapted from `SnowBank.Sdk.Teleport.Tests`, two emulated hosts on one store with virtual time):

```csharp
var store = new FakeDbStore(730, time: clock as TimeProvider); // one store = one emulated cluster
services1.AddFakeDb(store, FdbPath.Absolute("Tests"));        // host 1
services2.AddFakeDb(store, FdbPath.Absolute("Tests"));        // host 2 sees the same data
store.RetryDelayMaximum = TimeSpan.FromSeconds(1);            // only for a recovery-timing test
```

**Dual-backend layer tests.** A layer suite is written once as `abstract XxxFacts : FdbTest` in `FoundationDB.Layers.Tests`, with two thin fixtures that pick the backend: `XxxFakeDbFacts` (`FakeDbTestBackend`) and `XxxFdbLiteFacts` (`FdbLiteTestBackend`, in `FdbLiteLayerHeads.cs`) run without Docker, and `XxxRealClusterFacts` (`[Explicit]`, category `RealCluster`) validates on a cluster. Model a new layer suite on `FullText/FdbTextIndexFacts.cs` (fixtures `FdbTextIndexFakeDbFacts` and `FdbTextIndexRealClusterFacts`). Iterate on the emulator fixtures, then run the real-cluster fixture before trusting the result.

---

---

## 2. The Aspire AppHost integration (`FoundationDB.Aspire.Hosting`)

On a `IDistributedApplicationBuilder` (the AppHost), namespace `Aspire.Hosting`:

```csharp
// starts a FoundationDB cluster as a Docker container, and emits a connection string named "fdb"
var fdb = builder.AddFoundationDb("fdb",
        apiVersion: 740,
        root: "/MyApp")                            // clusterVersion omitted: apiVersion 740 gives the 7.4.x image - see below
    .WithLifetime(ContainerLifetime.Persistent);   // reuse the container across runs (faster restarts)

builder.AddProject<Projects.MyApp>("app")
    .WithReference(fdb)                            // injects the "fdb" connection string into the app
    .WaitFor(fdb);                                 // hold the app until the cluster is healthy
```

- **Without `clusterVersion`, the image branch follows `apiVersion` only.** `AddFoundationDb` never reads the `FoundationDB.Client.Native` package. Any `apiVersion` below 800 starts the latest known 7.4.x image, and `800` starts the latest known 8.0.x image (the `FdbAspireHostingExtensions.LatestVersionNN` constants, refreshed from Docker Hub by `scripts/check-fdb-image-tags.ps1`). When the Native package has another major.minor than that branch, **pass `clusterVersion`** with the major.minor of the Native package: `"7.3.*"`, `"7.4.*"` or `"8.0.*"` (latest known patch of that branch). For example, `apiVersion: 730` with Native `7.3.*`, or `apiVersion: 740` with Native `8.0.*`, starts a 7.4.x server for a client that cannot talk to it, and transactions hang (§6). An exact tag such as `"7.4.6"` pins one image (`rollForward: FdbVersionPolicy.Exact`): it rots in your AppHost, so pin one only when you need a specific image.
- `AddFoundationDb(...)` → `IResourceBuilder<FdbClusterResource>` **runs a container**.
- **A fresh volume self-provisions.** On first start the integration runs `configure new single ssd` inside the container (a brand-new cluster has no database until then), and `WaitFor(fdb)` holds dependents until the database answers. An already-configured database is left untouched. Opt out with `.WithAutoProvisioning(false)`; run mode only.
- `AddFoundationDbCluster(name, apiVersion, root, clusterFile?, clusterVersion?)` → `IResourceBuilder<FdbConnectionResource>` instead **connects to an already-running cluster** (no container) given a cluster file.
- **The default host port 4550 is shared:** two AppHosts running on one machine both bind it, so pass `port:` to the second one.
- **Give each AppHost its own data volume** with `.WithDataVolume()` (name generated from the AppHost and the resource) or `.WithDataVolume("name")`. The default volume `fdb_data` is shared by every AppHost on the machine that keeps it: two clusters on it fail with "Unable to lock the file", and a 7.4 server upgrades 7.3 data files in place, beyond the reach of 7.3 servers.
- `FdbVersionPolicy` (`Exact`, etc.) lives in `Aspire.Hosting.ApplicationModel`. `.WithDefaults(timeout, retryLimit, tracing)` tunes the connection.
- **Interactive tools in the dashboard** (run mode only): `.WithFdbCli()` adds an "FdbCli" command that opens `fdbcli` inside the container, in the terminal dock. `.WithFdbShell()` adds an "FdbShell" command that runs the `FdbShell` .NET tool from NuGet (`dotnet tool exec`, no package reference) with the cluster's connection string, starting in the `root` folder; it runs the FdbShell of the same version as the hosting package (released together, so they agree on the `--aspire` contract), and FdbShell loads the `libfdb_c` of the cluster's branch from the AppHost's output: **the AppHost must reference `FoundationDB.Client.Native`** of the cluster's major.minor (same CPM version as the apps), or `WithFdbShell()` throws at startup with the fix (also on a branch mismatch). In a solution that holds the FdbShell source, `.WithFdbShell<Projects.FdbShell>()` runs the project instead (needs a `ProjectReference` to `FdbShell.csproj` pinned to the AppHost's TFM with `SetTargetFramework`). Do not add FdbShell as a project resource: it needs a terminal. Outside the AppHost, `fdbshell --aspire` / `fdbtop --aspire` read the same `ConnectionStrings__<name>` variable, and fail with an actionable error when it is missing.

**AppHost project setup:** `Sdk="Aspire.AppHost.Sdk/<ver>"`; reference `FoundationDB.Aspire.Hosting` with `IsAspireProjectResource="false"` (it's a *compile* dependency for `AddFoundationDb`); reference each app project normally (those are launched as resources — their TFM need not match the AppHost).

---

## 3. The Aspire client integration (`FoundationDB.Aspire`)

In the **app** (not the AppHost), on an `IHostApplicationBuilder`, namespace `Microsoft.Extensions.Hosting`:

```csharp
// reads the "fdb" connection string injected by WithReference(fdb) and registers IFdbDatabaseProvider
builder.AddFoundationDb("fdb",
    settings => { /* FdbClientSettings: tracing, health checks, … */ },
    options  => options.UseNativeClient());        // load libfdb_c (see §5)
```

The app references `FoundationDB.Aspire`. The injected connection string looks like `ApiVersion=740;Root=/MyApp;ClusterFileContents=…;ClusterVersion=7.4.6` (the `ClusterVersion` is whatever tag the AppHost resolved, so do not read the one in this example as a recommendation). Standalone (no AppHost), provide the cluster file via configuration instead.

> Don't confuse the two `AddFoundationDb`s: the **AppHost** one (`IDistributedApplicationBuilder`, starts the container) vs the **client** one (`IHostApplicationBuilder`, consumes the connection). They have different receivers, so they never collide.

---

## 4. Launching the AppHost

**Preferred: the `aspire` CLI** — it provisions the dashboard, OTLP, and ports for you:

```bash
dotnet tool install --global aspire.cli          # one-time
aspire start    --apphost path/to/MyApp.AppHost.csproj   # starts in the background, prints the dashboard URL with its login token
aspire describe --apphost path/to/MyApp.AppHost.csproj   # resource states
aspire stop     --apphost path/to/MyApp.AppHost.csproj
```

A persistent container (`ContainerLifetime.Persistent`) keeps running after `aspire stop`, with its data, for the next start.

**Fallback: plain `dotnet run`** (or IDE F5) on the AppHost. This requires a **`Properties/launchSettings.json`** providing the dashboard + OTLP endpoints, e.g.:

```json
{ "profiles": { "http": { "commandName": "Project",
  "applicationUrl": "http://localhost:15200",
  "environmentVariables": {
    "DOTNET_DASHBOARD_OTLP_ENDPOINT_URL": "http://localhost:19200",
    "DOTNET_RESOURCE_SERVICE_ENDPOINT_URL": "http://localhost:20200",
    "ASPIRE_ALLOW_UNSECURED_TRANSPORT": "true" } } } }
```

Without it, a bare `dotnet run` on the AppHost crashes at startup: *"Failed to configure dashboard resource because ASPNETCORE_URLS … was not set / … OTLP endpoint must be provided."* The `aspire` CLI does not need this file.

---

## 5. The native client (`libfdb_c`): where it loads from

The .NET client talks to the cluster through the native **`libfdb_c`** library. Since 7.4.7 the binding loads it from **fixed paths only**. With the default (`FdbDatabaseProviderOptions.NativeLibraryPath` left `null`), it checks, in this order:

1. `runtimes/{rid}/native/` under the application folder, then the application folder itself: where the `FoundationDB.Client.Native` package deploys the library;
2. the location of the official client installer: `%ProgramFiles%\foundationdb\bin\fdb_c.dll` (Windows), `/usr/lib/libfdb_c.so` (Linux), `/usr/local/lib/libfdb_c.dylib` (macOS).

It never searches `PATH` or `LD_LIBRARY_PATH` by default: those folders may be writable by other users or programs, and a library planted there would run inside the process. When none of the fixed paths holds the library, opening the database throws `DllNotFoundException`, and the message lists the paths it checked.

The three ways to provide the library:

- **Recommended: reference `FoundationDB.Client.Native`** with the major.minor of the cluster (`8.0.*` for an 8.0 cluster, `7.4.*` for 7.4, `7.3.*` for 7.3; see §6). It ships `libfdb_c` for `linux-arm64`, `linux-x64`, `win-x64`, `osx-arm64` and `osx-x64` (`osx-x64` only exists in Native 7.3.78 and later, 7.4.7 and later, and 8.0.x), so the default above finds it with no extra call. `options.UseNativeClient()` (an extension of that package) pins the load to the package copy only, and reports a missing library with `FileNotFoundException` while the services are configured, instead of when the database starts.
- **A library in another folder:** set its full path.
- **The operating-system search:** `options.UseSystemNativeClient()`, or `UseNativeClient(allowSystemFallback: true)` when the package copy is missing, restores the search of the runtime and the operating system, with the risk above. Use it only on a host you control.

```csharp
services.AddFoundationDb(740, options => options.UseNativeClient());                                       // package copy only
services.AddFoundationDb(740, options => options.NativeLibraryPath = "/opt/foundationdb/lib/libfdb_c.so"); // explicit path
services.AddFoundationDb(740, options => options.UseSystemNativeClient());                                 // OS search, with its risk
```

Without dependency injection, `Fdb.Options.SetNativeLibPath(path)` sets the path.

**Network options** (for example the directory of the other client versions of the multi-version client) are set where the provider is registered, and the Aspire `configureProvider` callback can call it too:

```csharp
services.AddFoundationDb(740, options => options
	.SetNetworkOption(FdbNetworkOption.ExternalClientDirectory, "/opt/foundationdb/clients")
);
```

They apply in the order of the calls, after the trace and TLS options. The network thread starts once per process, so the options of the **first** provider that starts apply to the whole process.

**Timer resolution on Windows 11 (7.4.8 and later):** the native client waits on a timer before most read versions, and Windows 11 can lower the timer resolution of a process without a visible window from 1 ms to 15.6 ms. A small transaction then takes about 16 ms instead of 1.5 ms. The client prevents this by default when it starts, for the whole process. Set `options.AllowTimerThrottling = true` (or `Fdb.Options.AllowTimerThrottling` before `Fdb.Start`) only to save power on a host where the latency does not matter. With an older client, a latency close to 16 ms for every small transaction on Windows is the sign of this problem.

---

## 6. Client ⇄ cluster version compatibility (the silent hang)

Three versions are in play (the .NET binding, the native client library, the cluster), and three rules decide which combinations connect:

1. `FoundationDB.Client.Native` (the `libfdb_c` library) has the same **major.minor** as the cluster. A 7.3 client **cannot** talk to a 7.4 cluster, nor a 7.4 client to an 8.0 cluster.
2. `apiVersion` ≤ the highest level of `FoundationDB.Client` (`740` in 7.4.x, `800` from 8.0).
3. `apiVersion` ≤ the highest level of the native client (`730` for 7.3, `740` for 7.4, `800` for 8.0).

The `FoundationDB.Client` version is **independent** of the cluster version: it can be newer than the native client (7.4.x binding with a 7.3 client at API 730) or older (7.4.x binding with an 8.0 client at API 740). The Native packages work with `FoundationDB.Client` 7.4.1 and later. Usually, take the latest `FoundationDB.Client`, the newest `FoundationDB.Client.Native` of the cluster's branch, and the highest API level that both support:

| Cluster | `FoundationDB.Client` | `FoundationDB.Client.Native` | `apiVersion` | AppHost `clusterVersion` |
|---|---|---|---|---|
| 7.3.x (not yet upgraded) | latest (8.0 on master, 7.4.x on the release branch) | `7.3.*` | `730` | `"7.3.*"` (required) |
| 7.4.x | latest | `7.4.*` | `740` | omitted, or `"7.4.*"` |
| 8.0.x | latest 8.0 (`800` needs `FoundationDB.Client` 8.0; a 7.4.x binding stops at `740`) | `8.0.*` | `800` (or `740`) | `"8.0.*"` (required with `740`, optional with `800`) |

**FoundationDB 8.0 is not yet a stable branch.** Choose it only for a new application that will reach production once 8.0 is stable; an existing production cluster stays on 7.4 (or 7.3 until it is upgraded).

```xml
<PackageReference Include="FoundationDB.Client" Version="7.4.*" />
<PackageReference Include="FoundationDB.Client.Native" Version="7.3.*" />
```

```csharp
services.AddFoundationDb(730, options => options.UseNativeClient()); // 7.4.x binding, 7.3 native client, 7.3 cluster
```

Upgrading the cluster to another major.minor changes the version of the Native package, then the API level if you want the features of the newer level. The `win-x64`, `osx-arm64` and `osx-x64` libraries of every branch (7.3, 7.4 and 8.0) come from the `SnowBankSDK/foundationdb-windows-build` releases, the Linux ones from the upstream releases.

- Symptom of a native/cluster mismatch: transactions **hang** (no exception); `fdbcli` against the cluster reports *"One or more processes … incompatible"* and *"database is unavailable"*, even though the cluster is internally healthy.
- Fix: make the AppHost `clusterVersion` (the Docker image tag) match the `libfdb_c` available to the app. Check the client with `fdbcli --version`, the server with `docker exec <container> fdbcli --version`. If you omitted `clusterVersion`, the image followed `apiVersion` only (7.4.x below 800, 8.0.x at 800), so a 7.3 or 8.0 Native package under another API level is the first suspect: pass `clusterVersion` (§2). A **system** `libfdb_c` shadowing the redistributed one (see §5) is the other usual cause.
- The `apiVersion` (e.g. `730`) must be ≤ the highest level of the binding and of the native client: rules 2 and 3 above.

For talking to **multiple** cluster versions from one process, FoundationDB's multi-version client loads several external `libfdb_c` libraries — but the simplest demo/dev setup is: one cluster version, one matching client library.

---

## 7. Golden rules & gotchas

✅ **DO**
- Pick the provider source by context: Aspire client integration under an AppHost; plain `services.AddFoundationDb(...)` / `FdbDatabaseProvider.Create(...)` otherwise.
- Launch the AppHost with `aspire start` (then `aspire describe`, `aspire stop --apphost <path>`); keep a `launchSettings.json` only as the `dotnet run`/F5 fallback.
- Keep the cluster image and the native client library on the **same major.minor** (7.4 with 7.4, 8.0 with 8.0). The `FoundationDB.Client` version does not take part in this rule. The hosting package does not read the Native package: omitted, `clusterVersion` follows `apiVersion` only (7.4.x below 800, 8.0.x at 800), so pass `clusterVersion` (`"7.3.*"`, `"7.4.*"`, `"8.0.*"`) whenever the Native major.minor is not the one `apiVersion` implies, and verify both sides with `fdbcli --version`.
- On macOS, the redistributed client covers `osx-arm64` and, for Native 7.3.78+, 7.4.7+ and 8.0.x, `osx-x64`, so `UseNativeClient(allowSystemFallback: false)` works; fall back to a system `libfdb_c.dylib` and `allowSystemFallback: true` only for an older pin without your RID.

⚠️ **GOTCHAS**
- **Transactions that hang on a brand-new cluster** are almost always a client/cluster **version mismatch**, not a deadlock — check versions first.
- **`DllNotFoundException: fdb_c`** ⇒ none of the fixed paths holds the native client; the message lists them. Add `FoundationDB.Client.Native` with the major.minor of the cluster, or set `NativeLibraryPath` (see §5). A library only found through `PATH` or `LD_LIBRARY_PATH` is no longer loaded by default.
- **AppHost `dotnet run` crash about ASPNETCORE_URLS / OTLP** ⇒ missing `launchSettings.json`, or just use `aspire start`.
- **`AddFoundationDb` "ambiguous" / wrong overload** ⇒ you imported the wrong namespace; the AppHost call is on `IDistributedApplicationBuilder` (`Aspire.Hosting`), the client call on `IHostApplicationBuilder` (`Microsoft.Extensions.Hosting`).
- `WithLifetime(ContainerLifetime.Persistent)` keeps the cluster's data across runs — handy in dev, but remember to `docker rm -f` it when you want a clean slate.

---

## 8. File map

| What | Where |
|---|---|
| Aspire AppHost integration | `FoundationDB.Aspire.Hosting/FdbAspireHostingExtensions.cs` (`AddFoundationDb`, `AddFoundationDbCluster`, `FdbVersionPolicy`) |
| Aspire client integration | `FoundationDB.Aspire/FdbAspireComponentExtensions.cs` (`AddFoundationDb`), `FdbClientSettings.cs` |
| Plain DI / no-DI provider | `FoundationDB.Client/DependencyInjection/FdbDatabaseServiceCollectionExtensions.cs`, `Implementation/FdbDatabaseProvider.cs` |
| FdbLite provider and store | `FoundationDB.FdbLite/Provider/FdbLiteProvider.cs` (`AddFdbLite`, `FdbLiteProviderOptions`), `FdbLiteStore.cs` (`OpenOrCreateFile`, `CreateInMemory`), `FdbLiteBackend.cs` (behavior differences), `Storage/` (engine, geometry) |
| FakeDb provider and store | `FoundationDB.FakeDb/FakeDbProvider.cs` (`AddFakeDb`, `FakeDbProviderOptions`), `FakeDbStore.cs` |
| Shared emulator core | `FoundationDB.Client/Storage/FdbEmulatedDatabase.cs` (`RetryDelayMaximum`, `Buggify`, retention, idempotency), `FdbSnapshotRetention.cs` |
| Dual-backend test fixtures | `FoundationDB.Layers.Tests/FakeDbTestBackend.cs`, `FdbLiteTestBackend.cs`, `FdbLiteLayerHeads.cs` |
| Native client loader | `FoundationDB.Client.Native/` (`FdbClientNativeExtensions.cs` → `UseNativeClient`; `runtimes/` holds the shipped libs) |
