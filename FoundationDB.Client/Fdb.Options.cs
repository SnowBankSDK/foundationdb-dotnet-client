#region Copyright (c) 2023-2026 SnowBank SAS, (c) 2005-2023 Doxense SAS
// All rights reserved.
// 
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions are met:
// 	* Redistributions of source code must retain the above copyright
// 	  notice, this list of conditions and the following disclaimer.
// 	* Redistributions in binary form must reproduce the above copyright
// 	  notice, this list of conditions and the following disclaimer in the
// 	  documentation and/or other materials provided with the distribution.
// 	* Neither the name of SnowBank nor the
// 	  names of its contributors may be used to endorse or promote products
// 	  derived from this software without specific prior written permission.
// 
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
// ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
// WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
// DISCLAIMED. IN NO EVENT SHALL SNOWBANK SAS BE LIABLE FOR ANY
// DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
// (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
// LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
// ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
// (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
// SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
#endregion

namespace FoundationDB.Client
{
	using System.IO;
	using FoundationDB.Client.Native;

	public static partial class Fdb
	{

		//REVIEW: consider changing this to an instance class so that we could do a Fluent API ? ex: Fdb.Options.WithFoo(...).WithBar(...).WithBaz(...)

		/// <summary>Global settings for the FoundationDB binding</summary>
		[PublicAPI]
		public static class Options
		{

			#region Native Library Preloading...

			/// <summary>Custom path from where to load the native C API library</summary>
			/// <remarks>
			/// <para>If <see langword="null"/> (the default), the library is loaded from the locations where the <c>FoundationDB.Client.Native</c> package deploys it (<c>runtimes/{rid}/native/</c> under the application folder, then the application folder), then from the location of the official client installer (<c>/usr/lib/libfdb_c.so</c>, <c>/usr/local/lib/libfdb_c.dylib</c>, <c>%ProgramFiles%\foundationdb\bin\fdb_c.dll</c>). The start fails with the list of these paths when none exists.</para>
			/// <para>If <see cref="string.Empty"/>, the runtime and the operating system search for the library. See <see cref="EnableNativeLibraryPreloading"/> for the risk.</para>
			/// <para>Otherwise, the library is loaded from this file, or from this folder with the file name of the platform.</para>
			/// </remarks>
			//REVIEW: change this into a get-only, and force people to call SetNativeLibPath(..)?
			public static string? NativeLibPath;

			/// <summary>Lets the runtime and the operating system search for the native C API library, instead of the fixed locations of the default</summary>
			/// <remarks>
			/// <para>Same as <see cref="EnableNativeLibraryPreloading"/>.</para>
			/// <para>This *must* be called before the start of the network thread, otherwise it won't have any effects.</para>
			/// </remarks>
			public static void DisableNativeLibraryPreloading()
			{
				Fdb.Options.NativeLibPath = string.Empty;
			}

			/// <summary>Lets the runtime and the operating system search for the native C API library, instead of the fixed locations of the default</summary>
			/// <remarks>
			/// <para>The search visits folders that other users or programs may be able to write to: the folders of <c>PATH</c> on Windows, of <c>LD_LIBRARY_PATH</c> on Linux, and the current directory on some systems. A file named like the native library in one of them is loaded into the process. Prefer the default (the <c>FoundationDB.Client.Native</c> package) or <see cref="SetNativeLibPath"/>.</para>
			/// <para>This *must* be called before the start of the network thread, otherwise it won't have any effects.</para>
			/// </remarks>
			public static void EnableNativeLibraryPreloading()
			{
				Fdb.Options.NativeLibPath = string.Empty;
			}

			/// <summary>Preload the native C API library from a specific path (relative of absolute) where the fdb_c.dll library is located</summary>
			/// <example>
			/// Fdb.Options.SetNativeLibPath(@".\libs\x64") will attempt to load ".\libs\x64\fdb_c.dll"
			/// Fdb.Options.SetNativeLibPath(@".\libs\x64\my_custom_fdb_c.dll") will attempt to load ".\libs\x64\my_custom_fdb_c.dll"
			/// </example>
			/// <remarks>
			/// This <b>*must*</b> be called before the start of the network thread, otherwise it won't have any effects.
			/// You can specify the path to a library with a custom file name by making sure that <paramref name="path"/> ends with ".dll". If not, then either <c>fdb_c.dll</c> (on Windows) or <c>fdb_c.so</c> (on Linux) will be appended to the path.
			/// </remarks>
			public static void SetNativeLibPath(string path)
			{
				Contract.NotNullOrWhiteSpace(path);

				// note: the file name MUST be "fdb_c" (with the proper extension on the platform, so for ex 'fdb_c.dll' on Windows)
				// or else the binding of the native methods will not recognize that the library has already been preloaded!

				// name must match what the binder will expect
				var expectedFileName = GetExpectedNativeLibraryName();
				var fileName = Path.GetFileName(path);

				if (File.Exists(path))
				{ // this is a file
					if (fileName != expectedFileName)
					{ 
						throw new ArgumentException($"The name of the file must match exactly '{expectedFileName}' but was '{fileName}'. If you need to handle multiple versions, they should be placed in a dedicated folder.");
					}
				}
				else if (global::System.IO.Directory.Exists(path))
				{ // this is a folder, add the expected file name
					path = Path.Combine(path, expectedFileName);
					if (!File.Exists(path))
					{
						throw new ArgumentException($"The specified folder must contain a file named '{expectedFileName}'.");
					}
				}
				else
				{ // path is not found
					throw new ArgumentException($"The path '{path}' must reference either a file with name '{expectedFileName}', or a folder that contains a file named '{expectedFileName}'.");
				}

				//TODO: throw if native library has already been loaded
				Fdb.Options.NativeLibPath = path;
			}

			/// <summary>Returns the expected native library file native for the current OS platform</summary>
			/// <returns><c>"fdb_c.dll"</c> on Windows, <c>"fdb_c.so"</c> on Linux, etc...</returns>
			public static string GetExpectedNativeLibraryName()
			{
#if NET5_0_OR_GREATER
				if (OperatingSystem.IsWindows())
				{
					return "fdb_c.dll";
				}
				if (OperatingSystem.IsMacOS())
				{
					return "libfdb_c.dylib";
				}
#else
				// the OperatingSystem helpers are not available, using RuntimeInformation.IsOSPlatform instead (which the analyzers don't understand, but is equivalent)
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				{
					return "fdb_c.dll";
				}
				if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
				{
					return "libfdb_c.dylib";
				}
#endif
				return "libfdb_c.so";
			}

			#endregion

			#region Trace Path...

			/// <summary>Default path to the network thread tracing file</summary>
			public static string? TracePath;

			/// <summary>Sets the custom path where the logs will be stored</summary>
			/// <remarks>This *must* be called before the start of the network thread, otherwise it won't have any effects.</remarks>
			public static void SetTracePath(string outputDirectory)
			{
				Fdb.Options.TracePath = outputDirectory;
			}

			#endregion

			#region Timer Resolution...

			/// <summary>Lets Windows 11 ignore the timer resolution that the native client requests (<c>false</c> by default)</summary>
			/// <remarks>
			/// <para>The native client requests a timer resolution of 1 ms, and waits on a timer before most read versions. Windows 11 can ignore this request when the process has no visible window: the resolution is then 15.6 ms, and a transaction that runs alone takes about 15 ms longer.</para>
			/// <para>By default, <see cref="Fdb.Start(int)"/> asks Windows to always respect the request, for the whole process. A policy that the application already set with <c>SetProcessInformation</c> is not changed.</para>
			/// <para>Set it to <c>true</c> to save power on a host where the latency of transactions does not matter. It has no effect on other operating systems.</para>
			/// <para>This *must* be set before the start of the network thread, otherwise it won't have any effects.</para>
			/// </remarks>
			public static bool AllowTimerThrottling { get; set; }

			#endregion

			#region Network Options...

			/// <summary>Network options that <see cref="Fdb.Start(int)"/> applies after the trace and TLS options, in the order they were added</summary>
			internal static readonly List<(FdbNetworkOption Option, object? Value)> NetworkOptions = [];

			/// <summary>Sets a network option that takes no parameter</summary>
			/// <param name="option">Option to set</param>
			/// <remarks>
			/// <para>The option is applied when the network thread starts, after the trace and TLS options. Options are applied in the order of the calls, and an option set twice is applied twice: <see cref="FdbNetworkOption.ExternalClientLibrary"/> loads one library per call.</para>
			/// <para>This *must* be called before the start of the network thread; afterward it throws <see cref="InvalidOperationException"/>.</para>
			/// <para>Applications that register the client with <c>AddFoundationDb</c> call <see cref="FoundationDB.DependencyInjection.FdbDatabaseProviderOptions.SetNetworkOption(FdbNetworkOption)"/> instead.</para>
			/// </remarks>
			public static void SetNetworkOption(FdbNetworkOption option) => AddNetworkOption(option, null);

			/// <summary>Sets a network option that takes a string parameter, for example a path</summary>
			/// <param name="option">Option to set</param>
			/// <param name="value">Value of the option</param>
			/// <remarks>
			/// <para>The multi-version client uses these options: <see cref="FdbNetworkOption.ExternalClientLibrary"/> and <see cref="FdbNetworkOption.ExternalClientDirectory"/> load other versions of the native library next to the primary one. All loaded libraries share one API version, so a 7.3 library next to a 7.4 one requires an API version of 730 or lower.</para>
			/// <para>See <see cref="SetNetworkOption(FdbNetworkOption)"/> for when and in which order the options are applied.</para>
			/// </remarks>
			public static void SetNetworkOption(FdbNetworkOption option, string value)
			{
				Contract.NotNull(value);
				AddNetworkOption(option, value);
			}

			/// <summary>Sets a network option that takes an integer parameter</summary>
			/// <param name="option">Option to set</param>
			/// <param name="value">Value of the option</param>
			/// <remarks>See <see cref="SetNetworkOption(FdbNetworkOption)"/> for when and in which order the options are applied.</remarks>
			public static void SetNetworkOption(FdbNetworkOption option, long value) => AddNetworkOption(option, value);

			internal static void AddNetworkOption(FdbNetworkOption option, object? value)
			{
				if (s_started) throw new InvalidOperationException($"The network option {option} must be set before the network thread starts.");
				NetworkOptions.Add((option, value));
			}

			#endregion

			#region TLS...

			/// <summary>Content of the TLS root and client certificates used for TLS connections (none by default)</summary>
			public static Slice TlsCertificateBytes { get; private set; }

			/// <summary>Path to the TLS root and client certificates used for TLS connections (none by default)</summary>
			public static string? TlsCertificatePath { get; private set; }

			/// <summary>Path to the Private Key used for TLS connections (none by default)</summary>
			public static Slice TlsPrivateKeyBytes { get; private set; }

			/// <summary>Path to the Private Key used for TLS connections (none by default)</summary>
			public static string? TlsPrivateKeyPath { get; private set; }

			/// <summary>Passphrase for encrypted TLS private key.</summary>
			public static string? TlsPassword { get; private set; }

			/// <summary>Pattern used to verify certificates of TLS peers (none by default)</summary>
			public static Slice TlsVerificationPattern { get; private set; }

			/// <summary>Content of the certificate authority bundle</summary>
			public static Slice TlsCaBytes { get; private set; }

			/// <summary>Path to the certificate authority bundle</summary>
			public static string? TlsCaPath { get; private set; }

			/// <summary>Sets the path to the root certificate and public key for TLS connections</summary>
			/// <remarks>This *must* be called before the start of the network thread, otherwise it won't have any effects.</remarks>
			public static void SetTlsCertificate(Slice bytes)
			{
				Fdb.Options.TlsCertificateBytes = bytes;
				Fdb.Options.TlsCertificatePath = null;
			}

			/// <summary>Sets the path to the root certificate and public key for TLS connections</summary>
			/// <remarks>This *must* be called before the start of the network thread, otherwise it won't have any effects.</remarks>
			public static void SetTlsCertificate(string path)
			{
				Fdb.Options.TlsCertificatePath = path;
				Fdb.Options.TlsCertificateBytes = Slice.Nil;
			}

			/// <summary>Sets the path to the private key for TLS connections</summary>
			/// <remarks>This must be called before the start of the network thread, otherwise it won't have any effects.</remarks>
			public static void SetTlsPrivateKey(Slice bytes, string? password = null)
			{
				Fdb.Options.TlsPrivateKeyBytes = bytes;
				Fdb.Options.TlsPrivateKeyPath = null;
				if (password != null) Fdb.Options.TlsPassword = password;
			}

			/// <summary>Sets the path to the private key for TLS connections</summary>
			/// <remarks>This must be called before the start of the network thread, otherwise it won't have any effects.</remarks>
			public static void SetTlsPrivateKey(string path, string? password = null)
			{
				Fdb.Options.TlsPrivateKeyPath = path;
				Fdb.Options.TlsPrivateKeyBytes = Slice.Nil;
				if (password != null) Fdb.Options.TlsPassword = password;
			}

			/// <summary>Sets the pattern with which to verify certificates of TLS peers</summary>
			/// <remarks>This must be called before the start of the network thread, otherwise it won't have any effects.</remarks>
			public static void SetTlsVerificationPattern(Slice pattern)
			{
				Fdb.Options.TlsVerificationPattern = pattern;
			}

			/// <summary>Use TLS to secure the connections to the cluster</summary>
			/// <param name="certificateBytes">Content of the root certificate and public key</param>
			/// <param name="privateKeyBytes">Content of the private key</param>
			/// <param name="verificationPattern">Verification with which to verify certificates of TLS peers (optional)</param>
			/// <param name="password">Passphrase for the encrypted private key (optional)</param>
			public static void UseTls(Slice certificateBytes, Slice privateKeyBytes, Slice verificationPattern = default, string? password = null)
			{
				Fdb.Options.TlsCertificateBytes = certificateBytes;
				Fdb.Options.TlsCertificatePath = null;
				Fdb.Options.TlsPrivateKeyBytes = privateKeyBytes;
				Fdb.Options.TlsPrivateKeyPath = null;
				Fdb.Options.TlsVerificationPattern = verificationPattern;
				Fdb.Options.TlsPassword = password;
			}

			/// <summary>Use TLS to secure the connections to the cluster</summary>
			/// <param name="certificatePath">Path to the root certificate and public key</param>
			/// <param name="privateKeyPath">Path to the private key</param>
			/// <param name="verificationPattern">Verification with which to verify certificates of TLS peers (optional)</param>
			/// <param name="password">Passphrase for the encrypted private key (optional)</param>
			public static void UseTls(string certificatePath, string privateKeyPath, Slice verificationPattern = default, string? password = null)
			{
				Fdb.Options.TlsCertificatePath = certificatePath;
				Fdb.Options.TlsCertificateBytes = Slice.Nil;
				Fdb.Options.TlsPrivateKeyPath = privateKeyPath;
				Fdb.Options.TlsPrivateKeyBytes = Slice.Nil;
				Fdb.Options.TlsVerificationPattern = verificationPattern;
				Fdb.Options.TlsPassword = password;
			}

			#endregion

		}

	}

}
