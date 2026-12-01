# FoundationDB.Client.Native

This package will redistribute the native client libraries required to connect to a FoundationDB cluster from a .NET application.

## Why is it needed

The .NET FoundationDB Binding (`FoundationDB.Client`) is a managed .NET assembly that contains the APIs and other facilities to query a FoundationDB cluster from your .NET application.

But like all other bindings, it requires a native library called `FDB Client Library` (usually `libfdb_c.so` or `fdb_c.dll`) to communicate with a compatible FoundationDB cluster.

A native client library connects only to clusters of its own major.minor version: the 7.4.x library connects to 7.4.x clusters,
and the 8.0.x library connects to 8.0.x clusters. Neither connects to an older or a newer cluster (7.3.x, 7.5.x, 8.1.x, ...).
This package is published once per FoundationDB branch (7.3.x, 7.4.x and 8.0.x): pick the version that matches your cluster.

## Which versions to pick

Three versions are in play, and three rules decide which combinations connect:

- This package has the same `major.minor` as the cluster.
- The API level you select is at most the highest level of `FoundationDB.Client` (`740` in 7.4.x). This package works with `FoundationDB.Client` 7.4.1 and later.
- The API level you select is at most the highest level of the native client (`730` for 7.3, `740` for 7.4, `800` for 8.0).

Usually, take the latest `FoundationDB.Client`, the newest version of this package for your cluster's branch, and the highest API level that both support:

| Cluster | `FoundationDB.Client` | `FoundationDB.Client.Native` | API level |
|---|---|---|---|
| `7.3.x` | latest (7.4.x) | `7.3.*` | `730` |
| `7.4.x` | latest (7.4.x) | `7.4.*` | `740` |
| `8.0.x` | latest (7.4.x) | `8.0.*` | `740` (`800` needs `FoundationDB.Client` 8.0) |

FoundationDB 8.0 is not yet a stable branch: choose it only for a new application that will reach production once 8.0 is stable.

```xml
<ItemGroup>
	<PackageReference Include="FoundationDB.Client" Version="7.4.*" />
	<PackageReference Include="FoundationDB.Client.Native" Version="7.3.*" /> <!-- the major.minor of the cluster -->
</ItemGroup>
```

```csharp
builder.Services.AddFoundationDb(730, options => options.UseNativeClient()); // a 7.3 native client supports API level 730 at most
```

Upgrading the cluster to another `major.minor` means changing the version of this package, then raising the API level if you want the features of the newer level.

The `fdb_c` libraries for `win-x64`, `osx-arm64` and `osx-x64` come from the [`SnowBankSDK/foundationdb-windows-build`](https://github.com/SnowBankSDK/foundationdb-windows-build/releases) releases, which build them for the 7.3, 7.4 and 8.0 branches. The `linux-x64` and `linux-arm64` libraries are the upstream release files.

## What it does

Your application must have access to a build of the FoundationDB Client library ("fdb_c") at runtime, in order to connect to your FoundationDB cluster.

This package includes the `fdb_c` client library, built for the following supported platforms:
- `win-x64`
- `linux-x64` (requires a CPU with AVX, see below)
- `linux-arm64` (aka `aarch64`)
- `osx-arm64`
- `osx-x64`

Since FoundationDB 7.4.5, the upstream `linux-x64` client library is compiled with AVX instructions.
On an x86-64 host without AVX (a virtual machine on the `qemu64`, `kvm64` or `x86-64-v2` CPU model, or hardware older than 2011),
the process is killed by an illegal-instruction signal the first time the library runs, before any transaction.
Any CPU at the `x86-64-v3` level or above has AVX. The `win-x64`, `linux-arm64`, `osx-arm64` and `osx-x64` libraries have no such requirement.

The assembly redistributed in the package contains a mini loader that will locate and use the correct library at runtime.

## How to use it

This package can be used in two ways:

- Via a `PackageReference` to the `FoundationDB.Client.Native` NuGet package, if you are also referencing the `FoundationDB.Client` NuGet package.
- Via a `ProjectReference` with custom `.targets` to a local copy of `FoundationDB.Client.Native.csproj`, if you are compiling the .NET Binding as part of your application.

### Referencing in your project file

#### Via NuGet

If you are not compiling the source of FoundationDB.Client, but instead are referencing it via the NuGet package, then you should instead add a reference to the FoundationDB.Client.Native package:

```msbuild_build_script
<ItemGroup>
	<PackageReference Include="FoundationDB.Client" Version="x.y.z" /> <!-- the latest: independent of the cluster version -->
	<PackageReference Include="FoundationDB.Client.Native" Version="8.0.*" /> <!-- the major.minor of your cluster: 7.3.*, 7.4.* or 8.0.* -->
</ItemGroup>
```

The package will automatically copy the native libraries during build, pack or publish.

#### Via Source compilation

Let's assume that you have created a git submodule called "FoundationDB" at the root of your solution folder.

To include this package in your project, simply add the following at the end of your `.csproj` file:

```msbuild_build_script
<ItemGroup>
	<ProjectReference Include="..\Path\To\FoundationDB.Client\FoundationDB.Client.csproj" />
	<ProjectReference Include="..\Path\To\FoundationDB.Client.Native\FoundationDB.Client.Native.csproj" />
</ItemGroup>

<Import Project="..\Path\To\FoundationDB.Client.Native\build\FoundationDB.Client.Native.targets" />
```

The imported target will automatically copy the native libraries to your project's output folder.

To check that this is working properly, navigate to your `bin/debug/net##.0/` folder,
and check that it contains the expected folder structure.

For example, when building for .NET 10.0 in Debug configuration:
```
bin\debug\net10.0\
- YourApp.exe
  ...
- FoundationDB.Client.dll
- FoundationDB.Client.Native.dll
  ...
- runtimes\
  - win-x64\
    - native\
      - fdb_c.dll
  - linux-x64\
    - native\
      - libfdb_c.so
  - linux-arm64\
    - native\
      - libfdb_c.so
  - osx-arm64\
    - native\
      - libfdb_c.dylib
  - osx-x64\
    - native\
      - libfdb_c.dylib
```

### Loading the native libraries at runtime

The packge contains a small loader that will locate the native library and set the `FdbDatabaseProviderOptions.NativeLibraryPath` property automatically.

In order for the loader to find the libraries at runtime, locate in your application startup logic the call to `AddFoundationDB(...)`,
and inject a call to `UseNativeClient()` like so:

```csharp
builder.AddFoundationDb(740, options =>
{
	// load the native library that was distributed by the 'FoundationDB.Client.Native' package
	options.UseNativeClient();

	// set any other options you require...
});
```

By default, this will probe for the location of the native libraries on disk.

This operation may fail if no compatible library is found, which could happen if the application is running on a non-supported platform,
or if the files were not properly bundled with the application (invalid name or location, not readable by the process, ...).
	
Specifying `UseNativeClient(allowSystemFallback: true)` will allow the loader to fall back
to the native resolution mechanism of your operating system, if must deploy them to a different location.

_Note: The call to UseNativeClient() MUST NOT be trimmed during publishing,
otherwise the linker may consider that the reference `FoundationDB.Client.Native` is unused,
and may not copy the native libraries to the build output folder!_

## Publishing / Packing

The package supports both Framework-Dependent vs Self-Contained, and Portable vs Platform-specific modes.

When publishing for a specific runtime, for example `linux-x64` or `win-x64`, only the files for this platform will copied to the same folder as your executable.

When publishing a portable application that could run on any platform, all native libraries for all supported platforms will be copied under the relevant `runtimes/{rid}/native` sub-folders,
which could cause a significant increase in the size of your redistributable package!

The native client loader will look - at runtime - for a file with the expected name for the current platform (`fdb_c.dll` on Windows, `libfdb_c.so` on Linux, `libfdb_c.dylib` on macOS)
by looking first in the working directory of your application, and then under the `runtimes/{rid}/native` subfolder that matches the runtime platform.

If you are building a Docker image, you should target `linux-x64` or `linux-arm64`, in order to only include the library for this specific platform, and reduce the overall size of your image.

## Alternatives

You can also redistribute the native libraries via a separate mechanism, and either let the operating system find the library, or manually specify the path via the `NativeLibraryPath` option.
