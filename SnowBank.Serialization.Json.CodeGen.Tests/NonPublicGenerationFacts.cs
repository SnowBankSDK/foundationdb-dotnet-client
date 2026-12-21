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

namespace SnowBank.Serialization.Json.CodeGen.Tests
{
	using System.IO;
	using System.Reflection;
	using Microsoft.CodeAnalysis;
	using Microsoft.CodeAnalysis.CSharp;

	/// <summary>Pins the two flavors of the non-public accessor thunks (<c>[UnsafeAccessor]</c> on modern TFMs, reflection accessors where the attribute is absent) and the <c>CJSON0012</c> internal-unannotated nudge</summary>
	/// <remarks>The runtime behavior of the thunks is pinned by <see cref="JsonIncludeProbeFacts"/>, which executes the REAL generated code of this test project; this fixture pins flavor selection and diagnostics through the in-process harness.</remarks>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	public sealed class NonPublicGenerationFacts : SimpleTest
	{

		private const string IncludeProbe = """
			namespace Probe
			{

				public sealed record ProbeDto
				{
					[System.Text.Json.Serialization.JsonInclude]
					private string? Secret { get; set; }

					public int Plain { get; set; }
				}

				[SnowBank.Data.Json.CrystalJsonConverter]
				[SnowBank.Data.CrystalSerializable(typeof(ProbeDto))]
				public static partial class ProbeConverters
				{
				}

			}
			""";

		[Test]
		public void Test_Modern_Targets_Use_UnsafeAccessor_Thunks()
		{
			var compilation = GeneratorProbeHarness.Compile(IncludeProbe);
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);

			Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "no diagnostic: the non-public member is supported (SYSLIB1038 is retired)");

			var generated = string.Join("\n", output.SyntaxTrees.Skip(1).Select(static t => t.ToString()));
			Assert.That(generated, Does.Contain("UnsafeAccessor"), "a compilation whose core library defines [UnsafeAccessor] gets the zero-cost thunks");
			Assert.That(generated, Does.Not.Contain("BindingFlags"), "no reflection fallback on a modern TFM");

			Assert.That(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "the emitted thunks must compile clean");
		}

		[Test]
		public void Test_Internal_Unannotated_Member_Gets_The_CJSON0012_Nudge()
		{
			var compilation = GeneratorProbeHarness.Compile("""
				namespace Probe
				{

					public sealed record ProbeDto
					{
						internal string? Hidden { get; set; }

						public int Plain { get; set; }
					}

					[SnowBank.Data.Json.CrystalJsonConverter]
					[SnowBank.Data.CrystalSerializable(typeof(ProbeDto))]
					public static partial class ProbeConverters
					{
					}

				}
				""");
			var (_, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);

			var nudge = diagnostics.SingleOrDefault(static d => d.Id == "CJSON0012");
			Assert.That(nudge, Is.Not.Null, "an internal member with no include/exclude signal diverges between the paths, and the divergence must be observable");
			Assert.That(nudge!.Severity, Is.EqualTo(DiagnosticSeverity.Warning), "a suppressible warning, not an error: existing generated outputs depend on the inclusion");
			var message = nudge.GetMessage();
			using (Assert.EnterMultipleScope())
			{
				Assert.That(message, Does.Contain("Hidden"), "the message names the member");
				Assert.That(message, Does.Contain("JsonInclude"), "the message names the include resolution");
				Assert.That(message, Does.Contain("JsonIgnore"), "the message names the exclude resolution");
			}
		}

		[Test]
		public void Test_Internal_Member_With_A_Pinned_Intent_Gets_No_Nudge()
		{
			var compilation = GeneratorProbeHarness.Compile("""
				namespace Probe
				{

					public sealed record ProbeDto
					{
						[System.Text.Json.Serialization.JsonInclude]
						internal string? Included { get; set; }

						[System.Text.Json.Serialization.JsonIgnore]
						internal string? Excluded { get; set; }

						public int Plain { get; set; }
					}

					[SnowBank.Data.Json.CrystalJsonConverter]
					[SnowBank.Data.CrystalSerializable(typeof(ProbeDto))]
					public static partial class ProbeConverters
					{
					}

				}
				""");
			var (_, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);
			Assert.That(diagnostics.Where(static d => d.Id == "CJSON0012"), Is.Empty, "an explicit signal pins the intent on both paths: nothing to nudge");
		}

#if CORE_NETSTANDARD_ENABLED

		[Test]
		public void Test_Downlevel_Targets_Fall_Back_To_Reflection_Accessors()
		{
			// a netstandard2.0 compilation has no [UnsafeAccessor], so the generated thunks use reflection accessors.
			// The netstandard2.0 build of SnowBank.Core has no proxy interfaces either, so no proxy is generated
			// (SupportsJsonProxies), and the whole generated output compiles against that build.
			var references = GetNetStandard20References();

			var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
			var compilation = CSharpCompilation.Create(
				"DownlevelProbe",
				syntaxTrees:
				[
					CSharpSyntaxTree.ParseText(IncludeProbe, parseOptions),
					CSharpSyntaxTree.ParseText(StructProbe, parseOptions),
					// netstandard2.0 has no System.Text.Json: consumers declare the attribute lookalike, matched by name
					CSharpSyntaxTree.ParseText("""
						namespace System.Text.Json.Serialization
						{
							[System.AttributeUsage(System.AttributeTargets.Property | System.AttributeTargets.Field)]
							public sealed class JsonIncludeAttribute : System.Attribute
							{
							}
						}
						""", parseOptions),
				],
				references,
				new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);
			Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "the reflection accessors are a supported form, with no diagnostic");

			var generated = string.Join("\n", output.SyntaxTrees.Skip(3).Select(static t => t.ToString()));
			Assert.That(generated, Does.Contain("TypeMapper"), "the generator must have produced the container code");
			Assert.That(generated, Does.Contain("BindingFlags"), "no [UnsafeAccessor] in the core library: the thunks use reflection accessors");
			Assert.That(generated, Does.Not.Contain("UnsafeAccessor"), "[UnsafeAccessor] does not exist on this target");

			var errors = output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToList();
			foreach (var diagnostic in errors)
			{
				Log(diagnostic.ToString());
			}
			Assert.That(errors, Is.Empty, "the whole generated output must compile against the netstandard2.0 build of SnowBank.Core");

			// the reflection accessors of a struct work on a boxed copy, which must be written back to the instance
			using var stream = new MemoryStream();
			Assert.That(output.Emit(stream).Success, Is.True);
			var assembly = Assembly.Load(stream.ToArray());
			var result = (string) assembly.GetType("Probe.StructRunner")!.GetMethod("Run")!.Invoke(null, null)!;
			Assert.That(result, Is.EqualTo("before:0/;after:4/hush"), "both callbacks, and the setter of the private member, change the instance that is returned");
		}

		private const string StructProbe = """
			namespace Probe
			{

				public struct StructDto
				{
					public int Level { get; set; }

					[System.Text.Json.Serialization.JsonInclude]
					private string? Secret { get; set; }

					public string? GetTrace() => this.Trace;

					private string? Trace;

					[System.Runtime.Serialization.OnDeserializing]
					private void BeforeRead() => this.Trace = "before:" + this.Level + "/" + this.Secret;

					[System.Runtime.Serialization.OnDeserialized]
					private void AfterRead() => this.Trace += ";after:" + this.Level + "/" + this.Secret;
				}

				[SnowBank.Data.Json.CrystalJsonConverter]
				[SnowBank.Data.CrystalSerializable(typeof(Probe.StructDto))]
				public static partial class StructConverters
				{
				}

				public static class StructRunner
				{
					public static string? Run() => StructConverters.StructDto.Deserialize("{ \"Level\": 4, \"Secret\": \"hush\" }").GetTrace();
				}

			}
			""";

#endif

		private const string MetadataDtoSource = """
			namespace Probe
			{

				[System.Runtime.Serialization.DataContract]
				public sealed class MetadataDto
				{
					[System.Runtime.Serialization.DataMember]
					private string? Secret { get; set; }

					[System.Runtime.Serialization.DataMember]
					public int Counted { get; private set; }

					[System.Runtime.Serialization.DataMember]
					public string? Plain { get; set; }
				}

			}
			""";

		private const string MetadataContainerSource = """
			namespace Probe
			{

				[SnowBank.Data.CrystalConverter]
				[SnowBank.Data.Json.CrystalJsonOutput(SnowBank.Data.Json.CrystalJsonSerializerDefaults.DataContractCompat)]
				[SnowBank.Data.Xml.CrystalXmlOutput]
				[SnowBank.Data.CrystalSerializable(typeof(Probe.MetadataDto))]
				public static partial class MetadataConverters
				{
				}

			}
			""";

		[Test]
		public void Test_A_Private_DataMember_In_A_Referenced_Assembly_Is_Generable()
		{
			// a certification host references the product as compiled assemblies, and Roslyn's default metadata
			// import drops private members: a private [DataMember] vanishes from the contract and a private setter
			// makes its property look read-only (CXML0013). The harness imports all members, and this fact is what
			// notices that option regressing.
			var dtoReference = GeneratorProbeHarness.CompileToReference(MetadataDtoSource, "ProbeDtoAssembly");

			var compilation = GeneratorProbeHarness.Compile(MetadataContainerSource, assemblyName: "ProbeConsumerAssembly").AddReferences(dtoReference);
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);

			Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "every member of the referenced contract is visible, so nothing is rejected and nothing nudges");

			var generated = string.Join("\n", output.SyntaxTrees.Skip(1).Select(static t => t.ToString()));
			Assert.That(generated, Does.Contain("Secret"), "the private [DataMember] of the referenced type must be part of the contract");
			Assert.That(generated, Does.Contain("Counted"), "the private-setter [DataMember] of the referenced type must be writable, not read-only");
			Assert.That(generated, Does.Contain("UnsafeAccessor"), "the non-public members go through the zero-cost thunks");

			Assert.That(output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error), Is.Empty, "the emitted thunks must compile clean against the metadata reference");
		}

		[Test]
		public void Test_The_Default_Metadata_Import_Serializes_A_Hidden_Setter_Member()
		{
			// a normal consumer build imports references with MetadataImportOptions.Public, which drops a non-public
			// setter: the private-setter property reads as read-only. The write-only DataContract XML format needs
			// only the getter, so the member is serialized from its getter, not rejected with CXML0013. A fully
			// private member stays invisible under the default import and cannot be generated at all.
			var dtoReference = GeneratorProbeHarness.CompileToReference(MetadataDtoSource, "ProbeDtoAssembly");

			var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
			var compilation = CSharpCompilation.Create(
				"ProbeConsumerAssembly",
				syntaxTrees: [ CSharpSyntaxTree.ParseText(MetadataContainerSource, parseOptions) ],
				references: [ ..GeneratorProbeHarness.References, dtoReference ],
				options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);

			Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "the private-setter member is serialized from its getter, not rejected: no diagnostic");

			var generated = string.Join("\n", output.SyntaxTrees.Skip(1).Select(static t => t.ToString()));
			Assert.That(generated, Does.Contain("Counted"), "the private-setter [DataMember] is serialized from its getter under the default import");
			Assert.That(generated, Does.Not.Contain("Secret"), "a fully private member is invisible under the default import and cannot be generated at all");
		}

		// A [DataContract] DTO whose [DataMember] properties are settable only through non-public setters (or a no-op
		// setter), plus one computed get-only member. It lives in a referenced assembly, so the default metadata
		// import of a consumer build hides the setters.
		private const string HiddenSetterDtoSource = """
			namespace Probe
			{

				[System.Runtime.Serialization.DataContract]
				public sealed class HiddenSetterDto
				{
					[System.Runtime.Serialization.DataMember]
					public string PublicSet { get; set; } = "";

					[System.Runtime.Serialization.DataMember]
					public string InternalSet { get; internal set; } = "";

					[System.Runtime.Serialization.DataMember]
					public string PrivateSet { get; private set; } = "";

					private string EmptyBacking = "";
					[System.Runtime.Serialization.DataMember]
					public string EmptySet { get { return this.EmptyBacking; } private set { } }

					[System.Runtime.Serialization.DataMember]
					public string GetOnlyComputed { get { return "computed"; } }
				}

			}
			""";

		private const string HiddenSetterContainerSource = """
			namespace Probe
			{

				[SnowBank.Data.CrystalConverter]
				[SnowBank.Data.Xml.CrystalXmlOutput(SnowBank.Data.Xml.CrystalXmlSerializerDefaults.DataContractCompat)]
				[SnowBank.Data.CrystalSerializable(typeof(Probe.HiddenSetterDto))]
				public static partial class HiddenSetterConverters
				{
				}

			}
			""";

		[Test]
		public void Test_Cross_Assembly_Hidden_Setter_DataMembers_Are_Serialized()
		{
			// a [CrystalXmlOutput(DataContract)] container in assembly B enrolling a [DataContract] DTO from
			// referenced assembly A, whose [DataMember] setters are non-public. The default import hides these
			// setters. The XML format is write-only, so each member is serialized from its getter, without CXML0013.
			var dtoReference = GeneratorProbeHarness.CompileToReference(HiddenSetterDtoSource, "HiddenSetterDtoAssembly");

			var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
			var compilation = CSharpCompilation.Create(
				"HiddenSetterConsumerAssembly",
				syntaxTrees: [ CSharpSyntaxTree.ParseText(HiddenSetterContainerSource, parseOptions) ],
				references: [ ..GeneratorProbeHarness.References, dtoReference ],
				options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);

			Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "every member is serializable from its getter: no rejection");

			var generated = string.Join("\n", output.SyntaxTrees.Skip(1).Select(static t => t.ToString()));
			using (Assert.EnterMultipleScope())
			{
				Assert.That(generated, Does.Contain("PublicSet"), "a public-setter member is written");
				Assert.That(generated, Does.Contain("InternalSet"), "an internal-setter member is written from its getter");
				Assert.That(generated, Does.Contain("PrivateSet"), "a private-setter member is written from its getter");
				Assert.That(generated, Does.Contain("EmptySet"), "a no-op-setter member is written from its getter");
				Assert.That(generated, Does.Contain("GetOnlyComputed"), "a computed get-only member is written from its getter");
			}

			var errors = output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToList();
			foreach (var d in errors) Log(d.ToString());
			Assert.That(errors, Is.Empty, "the generated write path reads getters only, so it compiles against the referenced DTO");
		}

		/// <summary>Returns the references of a netstandard2.0 consumer: the reference assemblies of netstandard2.0, and the netstandard2.0 build of SnowBank.Core with its dependencies</summary>
		/// <remarks>The project file of this test project builds SnowBank.Core for netstandard2.0, which also restores the <c>NETStandard.Library</c> package.</remarks>
		private static List<MetadataReference> GetNetStandard20References()
		{
			var packageFolders = typeof(NonPublicGenerationFacts).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(static x => x.Key == "NuGetPackageFolders").Value!;
			var frameworkDir = packageFolders.Split(';')
				.Select(static folder => Path.Combine(folder, "netstandard.library"))
				.Where(Directory.Exists)
				.SelectMany(static folder => Directory.GetDirectories(folder, "2.0.*"))
				.Select(static dir => Path.Combine(dir, "build", "netstandard2.0", "ref"))
				.First(Directory.Exists);

			// artifacts/bin/<TestProject>/debug_net10.0 -> artifacts/bin/SnowBank.Core/debug_netstandard2.0
			var outputDir = new DirectoryInfo(AppContext.BaseDirectory);
			var coreDir = Path.Combine(outputDir.Parent!.Parent!.FullName, "SnowBank.Core", outputDir.Name.Replace("_net10.0", "_netstandard2.0"));
			Assert.That(Path.Combine(coreDir, "SnowBank.Core.dll"), Does.Exist);

			return [ ..Directory.GetFiles(frameworkDir, "*.dll").Concat(Directory.GetFiles(coreDir, "*.dll")).Select(static path => MetadataReference.CreateFromFile(path)) ];
		}

	}

}
