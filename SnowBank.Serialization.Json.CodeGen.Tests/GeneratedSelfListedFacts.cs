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
	using Microsoft.CodeAnalysis;
	using SnowBank.Data.Xml;
	using STJ = System.Text.Json.Serialization;

	#region Types...

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(ListedTool), "tool")]
	[STJ.JsonDerivedType(typeof(ListedPen), "pen")]
	public class ListedTool
	{
		public string? Name { get; set; }
	}

	public sealed class ListedPen : ListedTool
	{
		public int Width { get; set; }
	}

	[CrystalConverter]
	[CrystalXmlOutput]
	[CrystalSerializable(typeof(ListedTool))]
	public static partial class ListedXmlConverters;

	[CrystalConverter]
	[CrystalXmlOutput(CrystalXmlSerializerDefaults.DataContractCompat, OmitNamespaces = true)]
	[CrystalSerializable(typeof(ListedTool))]
	public static partial class ListedCompatXmlConverters;

	#endregion

	/// <summary>Code that is generated for a type that lists itself in its own <c>[JsonDerivedType]</c> attributes</summary>
	[TestFixture]
	[Parallelizable(ParallelScope.All)]
	public class GeneratedSelfListedFacts : SimpleTest
	{

		private const string Types = """
			using System.Text.Json.Serialization;
			using SnowBank.Data;
			using SnowBank.Data.Json;
			using SnowBank.Data.Xml;

			namespace Probe
			{
				[JsonPolymorphic, JsonDerivedType(typeof(Animal), "animal"), JsonDerivedType(typeof(Dog), "dog")]
				public class Animal { public string? Name { get; set; } }
				public class Dog : Animal { public int A { get; set; } }

				[JsonPolymorphic, JsonDerivedType(typeof(Only), 1)]
				public class Only { public object? Any { get; set; } }

				[JsonDerivedType(typeof(Alone))]
				public class Alone { public int A { get; set; } }

				[JsonPolymorphic, JsonDerivedType(typeof(Item), "item")]
				public abstract class Item { public int A { get; set; } }

				[JsonPolymorphic, JsonDerivedType(typeof(IOwner), "owner")]
				public interface IOwner { int A { get; } }

				[JsonPolymorphic, JsonDerivedType(typeof(Message), "message"), JsonDerivedType(typeof(Message), 1)]
				public record Message(string Text);

				@@OUTPUT@@
				[CrystalSerializable(typeof(Animal))]
				[CrystalSerializable(typeof(Only))]
				[CrystalSerializable(typeof(Alone))]
				[CrystalSerializable(typeof(Item))]
				[CrystalSerializable(typeof(IOwner))]
				[CrystalSerializable(typeof(Message))]
				public static partial class Converters { }
			}
			""";

		[TestCase("[CrystalJsonConverter]")]
		[TestCase("[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]")]
		[TestCase("[CrystalXmlConverter]")]
		[TestCase("[CrystalXmlConverter(CrystalXmlSerializerDefaults.DataContractCompat)]")]
		public void Test_A_Converter_Does_Not_Call_Itself(string output)
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var options in new[] { GeneratorProbeHarness.ParseOptions, GeneratorProbeHarness.FloorParseOptions })
				{
					var (compilation, diagnostics) = GeneratorProbeHarness.RunGenerator(GeneratorProbeHarness.Compile(Types.Replace("@@OUTPUT@@", output), options), options);
					Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty);
					Assert.That(compilation.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, options.LanguageVersion.ToString());

					var code = string.Join("\n", compilation.SyntaxTrees.Select(static tree => tree.ToString()));
					Assert.That(code, Does.Contain("case global::Probe.Dog x:"), "the derived type has its own case");
					Assert.That(code, Does.Not.Contain("case global::Probe.Animal x:"));
					Assert.That(code, Does.Not.Contain("case global::Probe.Only x:"));
					Assert.That(code, Does.Not.Contain("case global::Probe.Alone x:"));

					if (output.StartsWith("[CrystalJson", StringComparison.Ordinal))
					{
						foreach (var (name, expected) in new[] { ("Animal", "\"animal\""), ("Dog", "\"dog\""), ("Only", "1"), ("Message", "\"message\""), ("Alone", null), ("Item", null), ("IOwner", null) })
						{
							var file = compilation.SyntaxTrees.Single(tree => tree.FilePath.EndsWith($"Converters.{name}.g.cs", StringComparison.Ordinal)).ToString();
							Assert.That(file, expected is null ? Does.Not.Contain(" _TypeDiscriminatorValue_ = \"") : Does.Contain($" _TypeDiscriminatorValue_ = {expected};"), name);
							Assert.That(file.Contains("writer.WriteField(PropertyEncodedNames._TypeDiscriminatorProperty_, "), Is.EqualTo(expected is not null), name);
							Assert.That(file.Contains("obj[PropertyNames._TypeDiscriminatorProperty_] = "), Is.EqualTo(expected is not null), name);
						}
					}
				}
			}
		}

		[Test]
		public void Test_A_Type_That_Lists_Itself_In_Xml()
		{
			using (Assert.EnterMultipleScope())
			{
				// same results as a type that does not list itself
				Assert.That(() => ListedXmlConverters.ListedTool.ToXmlText(new ListedTool { Name = "Foo" }), Throws.InstanceOf<CrystalXmlUnknownTypeException>());
				Assert.That(ListedXmlConverters.ListedTool.ToXmlText(new ListedPen { Name = "Foo", Width = 1 }), Does.Contain("type=\"pen\""));
				Assert.That(ListedCompatXmlConverters.ListedTool.ToXmlText(new ListedTool { Name = "Foo" }), Is.EqualTo("<ListedTool><Name>Foo</Name></ListedTool>"));
			}
		}

	}

}
