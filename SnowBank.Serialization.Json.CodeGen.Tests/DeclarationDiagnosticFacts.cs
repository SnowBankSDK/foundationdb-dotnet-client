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
	using System.Collections.Immutable;
	using Microsoft.CodeAnalysis;

	/// <summary>Declarations that the generator reports instead of generating code for them, or on top of the code it generates</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	public sealed class DeclarationDiagnosticFacts : SimpleTest
	{

		/// <summary>Attribute of a layer that turns the types it decorates into self-serializable types</summary>
		private const string MarkerSource = """
			namespace Probe
			{
				[SnowBank.Data.Json.CrystalJsonSelfSerializable]
				[System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct)]
				public sealed class MarkerAttribute : System.Attribute { }
			}

			""";

		private static (Compilation Output, string Generated, ImmutableArray<Diagnostic> Diagnostics) Run(string source)
		{
			var compilation = GeneratorProbeHarness.Compile(source);
			Assert.That(compilation.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "the probe source must compile on its own");

			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation);
			foreach (var diagnostic in diagnostics) { Log($"generator: {diagnostic}"); }
			return (output, string.Join("\n", output.SyntaxTrees.Skip(1)), diagnostics);
		}

		/// <summary>Checks that there is exactly one diagnostic, and that it is located on the expected source text</summary>
		private static void AssertSingle(ImmutableArray<Diagnostic> diagnostics, string id, DiagnosticSeverity severity, string sourceStartsWith, params string[] messageContains)
		{
			Assert.That(diagnostics.Select(static d => d.Id), Is.EqualTo(new[] { id }));
			var diagnostic = diagnostics[0];
			using (Assert.EnterMultipleScope())
			{
				Assert.That(diagnostic.Severity, Is.EqualTo(severity));
				Assert.That(diagnostic.Location.SourceTree?.ToString().Substring(diagnostic.Location.SourceSpan.Start), Does.StartWith(sourceStartsWith), "location of the diagnostic");
				foreach (var expected in messageContains)
				{
					Assert.That(diagnostic.GetMessage(), Does.Contain(expected));
				}
			}
		}

		[Test]
		public void Test_Container_Without_Any_Registered_Type_Is_A_Warning()
		{
			var (_, _, diagnostics) = Run("""
				namespace Probe
				{
					[SnowBank.Data.Json.CrystalJsonConverter]
					public static partial class EmptyHost { }
				}
				""");

			AssertSingle(diagnostics, "CJSON0002", DiagnosticSeverity.Warning, "[SnowBank.Data.Json.CrystalJsonConverter]", "Probe.EmptyHost", "[CrystalSerializable]");
		}

		[Test]
		public void Test_Self_Serializable_Type_That_Is_Not_Partial_Is_An_Error()
		{
			var (_, generated, diagnostics) = Run(MarkerSource + """
				namespace Probe
				{
					[Marker]
					public sealed record Widget
					{
						public string? Name { get; init; }
					}
				}
				""");

			AssertSingle(diagnostics, "CJSON0004", DiagnosticSeverity.Error, "[Marker]", "Probe.Widget", "'partial'");
			Assert.That(generated, Does.Not.Contain("Widget"), "no code can be added to this type");
		}

		[TestCase("[Marker] public sealed partial record Widget<T> { public T? Value { get; init; } }", "Probe.Widget<T>")]
		[TestCase("public static partial class Outer { [Marker] public sealed partial record Widget { public string? Name { get; init; } } }", "Probe.Outer.Widget")]
		public void Test_Self_Serializable_Type_That_Is_Generic_Or_Nested_Is_A_Warning(string declaration, string name)
		{
			var (output, generated, diagnostics) = Run(MarkerSource + "namespace Probe { " + declaration + " }");

			AssertSingle(diagnostics, "CJSON0005", DiagnosticSeverity.Warning, "[Marker]", name);
			Assert.That(generated, Does.Not.Contain("Widget"), "this type uses the runtime serialization");
			Assert.That(output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
		}

		[TestCase("public string? Json { get; init; }")]
		[TestCase("public static class Json { }")]
		public void Test_Self_Serializable_Type_With_A_Member_Named_Json_Is_An_Error(string member)
		{
			var (_, generated, diagnostics) = Run(MarkerSource + "namespace Probe { [Marker] public sealed partial record Widget { " + member + " } }");

			AssertSingle(diagnostics, "CJSON0006", DiagnosticSeverity.Error, "[Marker]", "Probe.Widget", "'Json'");
			Assert.That(generated, Does.Not.Contain("Widget"));
		}

		[Test]
		public void Test_Self_Serializable_Type_That_References_A_Type_Named_Like_A_Generated_Member_Is_A_Warning()
		{
			var (output, generated, diagnostics) = Run(MarkerSource + """
				namespace Probe
				{
					public sealed record Writable { public int Value { get; init; } }

					public sealed record Part { public int Weight { get; init; } }

					[Marker]
					public sealed partial record Widget
					{
						public Writable? Collides { get; init; }
						public Part? Main { get; init; }
					}
				}
				""");

			AssertSingle(diagnostics, "CJSON0007", DiagnosticSeverity.Warning, "[Marker]", "Probe.Writable", "Probe.Widget");
			Assert.That(output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error), Is.Empty, "the generated code must not declare two members with this name");
			Assert.That(generated, Does.Contain("IJsonConverter<global::Probe.Part>"), "the other referenced types still have a converter");
			Assert.That(generated, Does.Not.Contain("IJsonConverter<global::Probe.Writable>"));
		}

		[TestCase("int", true)]
		[TestCase("string", true)]
		[TestCase("bool", false)]
		[TestCase("bool?", false)]
		public void Test_Boolean_Literals_On_A_Member_Of_Another_Type_Is_An_Error(string type, bool reported)
		{
			var (_, _, diagnostics) = Run($$"""
				namespace Probe
				{
					public sealed record Dto
					{
						[SnowBank.Data.Json.JsonBooleanLiterals("0", "1")]
						public {{type}} Flag { get; init; }{{(type == "string" ? " = \"\";" : "")}}
					}

					[SnowBank.Data.Json.CrystalJsonConverter]
					[SnowBank.Data.CrystalSerializable(typeof(Dto))]
					public static partial class Host { }
				}
				""");

			if (reported)
			{
				AssertSingle(diagnostics, "CJSON0009", DiagnosticSeverity.Error, "Flag", "Flag", "JsonBooleanLiterals");
			}
			else
			{
				Assert.That(diagnostics, Is.Empty);
			}
		}

		[TestCase("OnSerializing", "void M()", false)]
		[TestCase("OnSerialized", "void M()", false)]
		[TestCase("OnDeserializing", "void M(SnowBank.Data.Json.JsonValue value)", false)]
		[TestCase("OnDeserialized", "void M(SnowBank.Data.Json.JsonObject value)", false)]
		[TestCase("OnDeserialized", "void M(SnowBank.Data.Json.JsonArray value)", false)]
		[TestCase("OnSerializing", "static void M()", true)]
		[TestCase("OnSerializing", "int M() => 0;", true)]
		[TestCase("OnSerializing", "void M(SnowBank.Data.Json.JsonValue value)", true)]
		[TestCase("OnDeserialized", "void M(SnowBank.Data.Json.JsonValue value, int other)", true)]
		[TestCase("OnDeserialized", "void M(string value)", true)]
		[TestCase("OnDeserialized", "void M(System.Runtime.Serialization.StreamingContext context)", true)]
		public void Test_Serialization_Callback_With_Another_Signature_Is_An_Error(string attribute, string method, bool reported)
		{
			var (output, _, diagnostics) = Run($$"""
				namespace Probe
				{
					public sealed record Dto
					{
						public int Value { get; set; }

						[System.Runtime.Serialization.{{attribute}}]
						internal {{method}}{{(method.EndsWith(';') ? "" : " { }")}}
					}

					[SnowBank.Data.Json.CrystalJsonConverter]
					[SnowBank.Data.CrystalSerializable(typeof(Dto))]
					public static partial class Host { }
				}
				""");

			if (reported)
			{
				AssertSingle(diagnostics, "CJSON0015", DiagnosticSeverity.Error, "M(", "M'", "JsonValue, JsonObject or JsonArray");
			}
			else
			{
				Assert.That(diagnostics, Is.Empty);
				Assert.That(output.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
			}
		}

	}

}
