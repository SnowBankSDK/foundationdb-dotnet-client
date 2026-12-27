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

// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace SnowBank.Serialization.Json.CodeGen.Tests
{
	using System.Collections.ObjectModel;
	using System.Runtime.Serialization;
	using Microsoft.CodeAnalysis;
	using SnowBank.Data;
	using SnowBank.Data.Json;

	public enum DefaultShade : byte
	{
		Red,
		Green,
		[EnumMember(Value = "dark-blue")]
		Blue,
	}

	[Flags]
	public enum DefaultRights
	{
		None = 0,
		Read = 1,
		Write = 2,
	}

	/// <summary>Members whose declared default does not have the type of the member</summary>
	public sealed record ConvertedDefaults
	{
		public int A { get; set; }

		[JsonProperty("g", DefaultValue = "11111111-2222-3333-4444-555555555555")]
		public Guid Uid { get; set; }

		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")]
		public Guid? MaybeUid { get; set; }

		[JsonProperty(DefaultValue = "green")]
		public DefaultShade Shade { get; set; }

		[JsonProperty(DefaultValue = "dark-blue")]
		public DefaultShade? Token { get; set; }

		[JsonProperty(DefaultValue = "Read, Write")]
		public DefaultRights Rights { get; set; }

		[JsonProperty(DefaultValue = 1)]
		public DefaultShade Code { get; set; }

		[JsonProperty(DefaultValue = "2024-01-02")]
		public DateTime Date { get; set; }

		[JsonProperty(DefaultValue = "2024-01-02T03:04:05.678Z")]
		public DateTime? Stamp { get; set; }

		[JsonProperty(DefaultValue = "2024-01-02T03:04:05+02:00")]
		public DateTime Shifted { get; set; }

		[JsonProperty(DefaultValue = 86400)]
		public DateTime Epoch { get; set; }

		[JsonProperty(DefaultValue = "2024-01-02T03:04:05+02:00")]
		public DateTimeOffset Instant { get; set; }

		[JsonProperty(DefaultValue = 3)]
		public TimeSpan Delay { get; set; }

		[JsonProperty(DefaultValue = 1.5)]
		public TimeSpan Pause { get; set; }

		[JsonProperty(DefaultValue = "00:01:30")]
		public TimeSpan? Timeout { get; set; }

		[JsonProperty(DefaultValue = "PT1M")]
		public TimeSpan Period { get; set; }

		[JsonProperty(DefaultValue = "12.50")]
		public decimal Price { get; set; }

		[JsonProperty(DefaultValue = "-7")]
		public long Offset { get; set; }

		[JsonProperty(DefaultValue = 7)]
		public float Ratio { get; set; }

		[JsonProperty(DefaultValue = 7)]
		public string Text { get; set; } = "";

		[JsonProperty(DefaultValue = DefaultShade.Blue)]
		public string? ShadeName { get; set; }

		[JsonProperty(DefaultValue = DefaultShade.Blue)]
		public int Number { get; set; }

		[JsonProperty(DefaultValue = "true")]
		public bool Active { get; set; }

		[JsonProperty(DefaultValue = "x")]
		public char Letter { get; set; }

		[JsonProperty(DefaultValue = "http://example.com/a%20b")]
		public Uri? Link { get; set; }

		[JsonProperty(DefaultValue = "1.2.3")]
		public Version? Version { get; set; }

		[JsonProperty(DefaultValue = "2024-01-02")]
		public DateOnly Day { get; set; }

		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")]
		public Uuid128 Key { get; set; }

		[JsonProperty(DefaultValue = "no")]
		[JsonBooleanLiterals("no", "yes")]
		public bool? Literal { get; set; }

		[JsonProperty(DefaultValue = "a")]
		public object? Any { get; set; }
	}

	public sealed record ConvertedParameters(int A, [property: JsonProperty(DefaultValue = "Green")] DefaultShade Shade, [property: JsonProperty(DefaultValue = 3)] TimeSpan? Delay = null);

	public sealed class CollectionDefaults
	{
		public int A { get; set; }

		[JsonProperty(DefaultValue = new[] { 1, 2 })]
		public int[] Numbers { get; set; } = [ ];

		[JsonProperty(DefaultValue = new[] { 1, 2 })]
		public long[]? Longs { get; set; }

		[JsonProperty(DefaultValue = new[] { "a", null })]
		public List<string?>? Names { get; set; }

		[JsonProperty(DefaultValue = new[] { "Green" })]
		public HashSet<DefaultShade>? Shades { get; set; }

		[JsonProperty(DefaultValue = new[] { 1, 2 })]
		public IReadOnlyList<int>? Items { get; set; }

		[JsonProperty(DefaultValue = new[] { 1, 2 })]
		public Collection<int>? Bag { get; set; }

		[JsonProperty(DefaultValue = "AQID")]
		public byte[]? Bytes { get; set; }

		[JsonProperty(DefaultValue = new[] { 1, 2 })]
		public object? Any { get; set; }
	}

	public sealed record RequiredDefaults
	{
		public required int Count { get; init; }
		public required bool Active { get; init; }
		public required DateTime Date { get; init; }
		public required DefaultShade Shade { get; init; }
		public required int? Maybe { get; init; }
		[JsonProperty(DefaultValue = 7)]
		public required int Level { get; init; }
		[JsonProperty(DefaultValue = "none")]
		public required string Label { get; init; }
		public int Other { get; init; }
	}

	[DataContract]
	public sealed record RequiredPresenceDefaults
	{
		[DataMember(IsRequired = true)]
		public int Count { get; set; }

		[DataMember(IsRequired = true)]
		public string? Label { get; set; }

		[DataMember]
		public int Other { get; set; }
	}

	public sealed record DefaultToy(string Name, int Size = 3, DefaultShade Shade = DefaultShade.Green, DefaultShade? Token = DefaultShade.Green, string? Note = "none", int? Maybe = 5, Guid Uid = default, decimal Price = 1.5m, bool Active = true, char Letter = 'x', int? Zero = 0);

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(ConvertedDefaults))]
	[CrystalSerializable(typeof(ConvertedParameters))]
	[CrystalSerializable(typeof(CollectionDefaults))]
	[CrystalSerializable(typeof(RequiredDefaults))]
	[CrystalSerializable(typeof(RequiredPresenceDefaults))]
	[CrystalSerializable(typeof(DefaultToy))]
	public static partial class DefaultValueConverters { }

	/// <summary>A generated converter reads an absent member as its default, and only omits a member that reads back as the value that was omitted, like the runtime serializer</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	[SetInvariantCulture]
	public class GeneratedDefaultValueFacts : SimpleTest
	{

		private static readonly CrystalJsonSettings Hide = CrystalJsonSettings.JsonCompact.WithoutDefaultValues();

		/// <summary>Checks that both serializers have the same output, and that all the readers return the same value</summary>
		/// <param name="readBack">Expected value, if it is not <paramref name="value"/>: a null reads back as the default value of its member</param>
		private static void VerifyReadsBack<T>(IJsonConverter<T> converter, T value, T? readBack = null)
			where T : class
		{
			readBack ??= value;
			var resolver = DefaultValueConverters.GetResolver();
			foreach (var settings in (CrystalJsonSettings[]) [ CrystalJsonSettings.JsonCompact, Hide, CrystalJsonSettings.JsonCompact.WithNullMembers() ])
			{
				var json = CrystalJson.Serialize(value, settings);
				Assert.That(CrystalJson.Serialize(value, converter, settings), Is.EqualTo(json), "generated text");
				Assert.That(CrystalJson.Serialize(new List<T>() { value }, settings, resolver), Is.EqualTo("[" + json + "]"), "runtime text with the generated definitions");

				var packed = converter.Pack(value, settings);
				Assert.That(packed.ToJsonText(CrystalJsonSettings.JsonCompact), Is.EqualTo(JsonValue.FromValue(value, settings).ToJsonText(CrystalJsonSettings.JsonCompact)), "DOM");
				Assert.That(() => CrystalJson.Deserialize<T>(json), Is.EqualTo(readBack), $"runtime reader: {json}");
				Assert.That(() => converter.Unpack(JsonValue.Parse(json), null), Is.EqualTo(readBack), $"generated reader: {json}");
				Assert.That(() => converter.Unpack(packed, null), Is.EqualTo(readBack), $"generated reader of the DOM: {packed}");
			}
		}

		/// <summary>Checks that the proxies return the same values as the object</summary>
		private static void VerifyProxies(object value, object readOnly, object writable, string label)
		{
			foreach (var property in value.GetType().GetProperties())
			{
				var expected = property.GetValue(value);
				Assert.That(readOnly.GetType().GetProperty(property.Name)!.GetValue(readOnly), Is.EqualTo(expected), $"read-only {property.Name}: {label}");
				Assert.That(writable.GetType().GetProperty(property.Name)!.GetValue(writable), Is.EqualTo(expected), $"writable {property.Name}: {label}");
			}
		}

		[Test]
		public void Test_A_Declared_Default_Is_Converted_Into_The_Type_Of_The_Member()
		{
			var expected = CrystalJson.Deserialize<ConvertedDefaults>("{\"A\":1}");
			Assert.That(expected, Is.EqualTo(new ConvertedDefaults()
			{
				A = 1,
				Uid = Guid.Parse("11111111-2222-3333-4444-555555555555"),
				MaybeUid = Guid.Parse("11111111-2222-3333-4444-555555555555"),
				Shade = DefaultShade.Green,
				Token = DefaultShade.Blue,
				Rights = DefaultRights.Read | DefaultRights.Write,
				Code = DefaultShade.Green,
				Date = new(2024, 1, 2),
				Stamp = new(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
				Shifted = new DateTime(2024, 1, 2, 1, 4, 5, DateTimeKind.Utc).ToLocalTime(),
				Epoch = new(1970, 1, 2, 0, 0, 0, DateTimeKind.Utc),
				Instant = new(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)),
				Delay = TimeSpan.FromSeconds(3),
				Pause = TimeSpan.FromSeconds(1.5),
				Timeout = TimeSpan.FromSeconds(90),
				Period = TimeSpan.FromMinutes(1),
				Price = 12.50m,
				Offset = -7,
				Ratio = 7,
				Text = "7",
				ShadeName = "dark-blue",
				Number = 2,
				Active = true,
				Letter = 'x',
				Link = new("http://example.com/a%20b"),
				Version = new(1, 2, 3),
				Day = new(2024, 1, 2),
				Key = Uuid128.Parse("11111111-2222-3333-4444-555555555555"),
				Literal = false,
				Any = "a",
			}));

			using (Assert.EnterMultipleScope())
			{
				var decoded = DefaultValueConverters.ConvertedDefaults.Deserialize("{\"A\":1}");
				Assert.That(decoded, Is.EqualTo(expected));
				Assert.That(decoded.Date.Kind, Is.EqualTo(expected.Date.Kind));
				Assert.That(decoded.Stamp!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
				Assert.That(decoded.Epoch.Kind, Is.EqualTo(expected.Epoch.Kind));
				Assert.That(decoded.Instant.Offset, Is.EqualTo(expected.Instant.Offset));
				Assert.That(CrystalJson.Serialize(expected, Hide), Is.EqualTo("{\"A\":1}"));

				var json = JsonObject.Parse("{\"A\":1}");
				VerifyProxies(expected, DefaultValueConverters.ConvertedDefaults.ToReadOnly(json), DefaultValueConverters.ConvertedDefaults.ToMutable(json), "absent");

				Assert.That(DefaultValueConverters.ConvertedParameters.Deserialize("{\"A\":1}"), Is.EqualTo(new ConvertedParameters(1, DefaultShade.Green, TimeSpan.FromSeconds(3))));

				VerifyReadsBack(DefaultValueConverters.ConvertedDefaults.Default, expected);
				VerifyReadsBack(DefaultValueConverters.ConvertedDefaults.Default, new ConvertedDefaults() { Letter = 'a' }, new ConvertedDefaults()
				{ // the members that are written as null
					Uid = expected.Uid, MaybeUid = expected.MaybeUid, Token = expected.Token, Stamp = expected.Stamp, Timeout = expected.Timeout, ShadeName = expected.ShadeName, Letter = 'a',
					Link = expected.Link, Version = expected.Version, Key = expected.Key, Literal = expected.Literal, Any = expected.Any,
				});
				VerifyReadsBack(DefaultValueConverters.ConvertedParameters.Default, new ConvertedParameters(0, DefaultShade.Red), new ConvertedParameters(0, DefaultShade.Red, TimeSpan.FromSeconds(3)));
				VerifyReadsBack(DefaultValueConverters.ConvertedParameters.Default, new ConvertedParameters(0, DefaultShade.Green, TimeSpan.Zero));
			}
		}

		[Test]
		public void Test_Each_Object_Has_Its_Own_Copy_Of_A_Declared_Collection()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var json in (string[]) [ "{\"A\":1}", "{\"A\":1,\"Numbers\":null}" ])
				{
					for (int i = 0; i < 2; i++)
					{ // the changes made to the first object do not apply to the second
						var value = DefaultValueConverters.CollectionDefaults.Deserialize(json);
						Assert.That(value.Numbers, Is.EqualTo(new[] { 1, 2 }));
						Assert.That(value.Longs, Is.EqualTo(new[] { 1L, 2L }));
						Assert.That(value.Names, Is.EqualTo(new[] { "a", null }));
						Assert.That(value.Shades, Is.EqualTo(new[] { DefaultShade.Green }));
						Assert.That(value.Items, Is.EqualTo(new[] { 1, 2 }));
						Assert.That(value.Bag, Is.EqualTo(new[] { 1, 2 }));
						Assert.That(value.Bytes, Is.EqualTo(new byte[] { 1, 2, 3 }));
						Assert.That(value.Any, Is.EqualTo(new[] { 1, 2 }));
						value.Numbers[0] = 9;
						value.Longs![0] = 9;
						value.Names!.Add("c");
						value.Shades!.Clear();
						value.Bag!.Clear();
						value.Bytes![0] = 9;
						((int[]) value.Any!)[0] = 9;
					}
				}

				var defaults = DefaultValueConverters.CollectionDefaults.Deserialize("{\"A\":1}");
				var copy = DefaultValueConverters.CollectionDefaults.Deserialize(DefaultValueConverters.CollectionDefaults.ToJsonText(defaults, Hide));
				Assert.That(copy.Numbers, Is.EqualTo(new[] { 1, 2 }));
				Assert.That(copy.Names, Is.EqualTo(new[] { "a", null }));
				Assert.That(CrystalJson.Serialize(copy, Hide), Is.EqualTo(DefaultValueConverters.CollectionDefaults.ToJsonText(copy, Hide)));
			}
		}

		[Test]
		public void Test_A_Value_Is_Only_Omitted_If_It_Is_Read_Back()
		{
			using (Assert.EnterMultipleScope())
			{
				var required = new RequiredDefaults() { Count = 0, Active = false, Date = default, Shade = DefaultShade.Red, Maybe = null, Level = 7, Label = "none" };
				const string EXPECTED = """{"Count":0,"Active":false,"Date":"","Shade":"Red","Level":7,"Label":"none"}""";
				Assert.That(DefaultValueConverters.RequiredDefaults.ToJsonText(required, Hide), Is.EqualTo(EXPECTED));
				Assert.That(DefaultValueConverters.RequiredDefaults.Pack(required, Hide).ToJsonText(CrystalJsonSettings.JsonCompact), Is.EqualTo(EXPECTED));
				VerifyReadsBack(DefaultValueConverters.RequiredDefaults.Default, required);

				VerifyReadsBack(DefaultValueConverters.RequiredPresenceDefaults.Default, new RequiredPresenceDefaults() { Label = "" });
				Assert.That(DefaultValueConverters.RequiredPresenceDefaults.ToJsonText(new(), Hide), Is.EqualTo("""{"Count":0}"""));
				Assert.That(DefaultValueConverters.RequiredPresenceDefaults.Pack(new(), Hide).ToJsonText(CrystalJsonSettings.JsonCompact), Is.EqualTo("""{"Count":0}"""));

				Assert.That(DefaultValueConverters.DefaultToy.ToJsonText(new("a"), Hide), Is.EqualTo("""{"Name":"a"}"""));
				Assert.That(DefaultValueConverters.DefaultToy.ToJsonText(new("a", 0), Hide), Is.EqualTo("""{"Name":"a","Size":0}"""));
				foreach (var (toy, readBack) in ((DefaultToy, DefaultToy?)[]) [
					(new("a"), null),
					(new("a", 0), null),
					(new("a", 1, DefaultShade.Red, DefaultShade.Red, "", 0, Guid.NewGuid(), 0, false, 'a', 1), null),
					(new("a", 1, DefaultShade.Red, null, null, null, Guid.Empty, 1.5m, true, 'x', null), new("a", 1, DefaultShade.Red)),
				])
				{
					VerifyReadsBack(DefaultValueConverters.DefaultToy.Default, toy, readBack);
					var json = DefaultValueConverters.DefaultToy.Pack(toy, Hide);
					VerifyProxies(readBack ?? toy, DefaultValueConverters.DefaultToy.ToReadOnly(json), DefaultValueConverters.DefaultToy.ToMutable(json), json.ToJsonText());
				}
			}
		}

		private static IEnumerable<TestCaseData> InvalidDefaults()
		{
			foreach (var (type, value) in ((string, string)[]) [
				("System.Guid", "\"nope\""), ("System.Guid", "3"), ("System.DayOfWeek", "\"nope\""), ("System.DayOfWeek", "300.5"),
				("System.DateTime?", "\"nope\""), ("System.TimeSpan", "\"nope\""), ("int", "\"nope\""), ("int", "300.5"), ("byte", "300"), ("uint", "-1"), ("float", "1e300"),
				("int[]", "\"nope\""), ("byte[]", "\"nope!\""), ("int[]", "new[] { 1.5 }"), ("List<int>", "new[] { \"nope\" }"), ("int[]", "new object?[] { null }"), ("Dictionary<string, int>", "\"nope\""),
				("Root", "\"nope\""),
			])
			{
				yield return new TestCaseData(type, value).SetArgDisplayNames(type, value);
			}
		}

		[TestCaseSource(nameof(InvalidDefaults))]
		public void Test_A_Declared_Default_That_Cannot_Be_Converted_Is_Reported(string type, string value)
		{
			var compilation = GeneratorProbeHarness.Compile($$"""
				using System.Collections.Generic;
				using SnowBank.Data;
				using SnowBank.Data.Json;

				namespace Probe
				{
					public class Root
					{
						public int Valid { get; set; }

						[JsonProperty(DefaultValue = {{value}})]
						public {{type}} Broken { get; set; } = default!;
					}

					[CrystalJsonConverter]
					[CrystalSerializable(typeof(Root))]
					public static partial class Converters { }
				}
				""", GeneratorProbeHarness.ParseOptions);
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation, GeneratorProbeHarness.ParseOptions);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(diagnostics.Select(static d => d.Id), Is.EqualTo(new[] { "CJSON0032" }));
				Assert.That(diagnostics.Select(static d => d.Severity), Is.All.EqualTo(DiagnosticSeverity.Error));
				Assert.That(diagnostics.Select(static d => d.GetMessage()), Is.All.Contains("Broken"));
				Assert.That(diagnostics.Select(static d => d.Location.IsInSource), Is.All.True);
				Assert.That(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "the generated code compiles");
			}
		}

	}

}
