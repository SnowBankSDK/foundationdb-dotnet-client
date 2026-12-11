---
name: foundationdb-aspire
description: How to run a FoundationDB cluster and connect to it from .NET — getting the IFdbDatabaseProvider that the keys/transactions/layers skills assume you already have. Covers the ways to get a provider (plain DI services.AddFoundationDb, FdbDatabaseProvider.Create, or Aspire), the Aspire AppHost integration (FoundationDB.Aspire.Hosting — builder.AddFoundationDb starts a Docker cluster, AddFoundationDbCluster connects to an existing one), the Aspire client integration (FoundationDB.Aspire — builder.AddFoundationDb reads the injected connection), wiring with WithReference and WaitFor, launching with the aspire CLI vs plain dotnet run plus launchSettings, the native client (libfdb_c via UseNativeClient, the platforms FoundationDB.Client.Native ships, and the macOS system-library fallback), and the client-vs-cluster version-compatibility rule (FoundationDB.Client.Native follows the cluster's major.minor, FoundationDB.Client is independent of it, apiVersion stays within what both the binding and the native client support). Use whenever code opens or connects to a cluster, registers AddFoundationDb, runs an Aspire host, or hits libfdb_c load failures or transactions that hang on a fresh cluster.
---

# FoundationDB — Running a cluster & connecting from .NET (Aspire, the native client)

The **`foundationdb-keys-and-layers`**, **`foundationdb-transactions`**, and **`foundationdb-advanced-layers`** skills all start from an `IFdbDatabase` / `IFdbDatabaseProvider` you already have. This skill is about getting there: standing up a cluster, loading the native client correctly, and connecting — including the .NET Aspire integration shipped in this repo (`FoundationDB.Aspire.Hosting` + `FoundationDB.Aspire`).

---

## 1. Getting an `IFdbDatabaseProvider`

Application code resolves an **`IFdbDatabaseProvider`** (then `await provider.GetDatabase(ct)` or, more commonly, the retry-loop methods). Three ways to create one:

| Way | API | When |
|---|---|---|
| **Plain DI** | `services.AddFoundationDb(apiVersion, opt => …)` → `IFdbDatabaseProviderBuilder` (registers `IFdbDatabaseProvider`) | a regular host, you supply the cluster file via config |
| **No DI** | `FdbDatabaseProvider.Create(new FdbDatabaseProviderOptions { ApiVersion = 730, … })` | tools/tests/standalone; call `provider.Start()` |
| **Aspire client** | `builder.AddFoundationDb("fdb", settings, options)` | the connection string is injected by an Aspire AppHost (see §3) |

`apiVersion` selects the client API level and **caps the features you can use**: `730` ⇒ FoundationDB 7.3 semantics, `740` ⇒ 7.4, `800` ⇒ 8.0. The binding on this branch (8.0) supports **610 up to 800** (the 7.4.x packages stop at 740); `Fdb.GetMaxSafeApiVersion()` returns the highest level that both the binding and the loaded native client support. `Fdb.GetDefaultApiVersion()` (the public accessor) returns **730**, which is why 730 appears in most examples. API 800 removes the tenant APIs: `GetTenant`/`OpenTenant` throw `NotSupportedException` and are `[Obsolete]` (diagnostic `FDB0800`), so store each tenant under its own directory subspace instead. Pick the level whose semantics you actually rely on, not the newest available: raising it is a behavior change, and it must stay ≤ the highest level of the binding and of the native client (§6). The provider also carries a **root** `FdbPath` (a directory-layer partition); everything else resolves relative to it.

Plain-DI / no-DI namespaces: `FoundationDB.DependencyInjection`. These all still need the **native client** loaded (§5).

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
| Native client loader | `FoundationDB.Client.Native/` (`FdbClientNativeExtensions.cs` → `UseNativeClient`; `runtimes/` holds the shipped libs) |
