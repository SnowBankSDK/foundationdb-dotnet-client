#region Copyright (c) 2023-2027 SnowBank SAS, (c) 2005-2023 Doxense SAS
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

namespace ConversionProbes
{
	using SnowBank.Serialization.Json.CodeGen.Tests;

	/// <summary>Type with an implicit conversion from a string</summary>
	public sealed record DefaultUserId
	{
		public string? Value { get; set; }

		public static implicit operator DefaultUserId(string value) => new() { Value = value };
	}

	/// <summary>Struct with an explicit conversion from an integer</summary>
	public readonly record struct DefaultMoney
	{
		public DefaultMoney(int cents) => this.Cents = cents;

		public int Cents { get; }

		public static explicit operator DefaultMoney(int value) => new(value);
	}

	/// <summary>Struct with an explicit conversion from a real number, and a conversion to another type</summary>
	public readonly record struct DefaultTemperature(double Degrees)
	{
		public static explicit operator DefaultTemperature(double value) => new(value);

		public static explicit operator double(DefaultTemperature value) => value.Degrees;
	}

	/// <summary>Struct with several conversions: the closest type is used</summary>
	public readonly record struct DefaultAmount(string Source)
	{
		public static implicit operator DefaultAmount(byte value) => new("byte " + value);

		public static implicit operator DefaultAmount(long value) => new("long " + value);

		public static explicit operator DefaultAmount(double value) => new("double " + value);

		public static explicit operator DefaultAmount(DefaultShade value) => new("shade " + value);
	}

}

namespace SnowBank.Serialization.Json.CodeGen.Tests
{
	using ConversionProbes;
	using System.Collections.Immutable;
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

#pragma warning disable CJSON0033 // the default value loses its fraction
	/// <summary>Members whose declared default is converted with a cast</summary>
	public sealed record CastDefaults
	{
		[JsonProperty(DefaultValue = "abc")] public DefaultUserId? User { get; set; }
		[JsonProperty(DefaultValue = 5)] public DefaultMoney Money { get; set; }
		[JsonProperty(DefaultValue = 5)] public DefaultMoney? MaybeMoney { get; set; }
		[JsonProperty(DefaultValue = (short) 5)] public DefaultMoney ShortMoney { get; set; }
		[JsonProperty(DefaultValue = 'c')] public DefaultMoney CharMoney { get; set; }
		[JsonProperty(DefaultValue = -5L)] public DefaultMoney LongMoney { get; set; }
		[JsonProperty(DefaultValue = 5.7)] public DefaultMoney RealMoney { get; set; }
		[JsonProperty(DefaultValue = 21.5)] public DefaultTemperature Temperature { get; set; }
		[JsonProperty(DefaultValue = 21.5)] public DefaultTemperature? MaybeTemperature { get; set; }
		[JsonProperty(DefaultValue = 21)] public DefaultTemperature WholeTemperature { get; set; }
		[JsonProperty(DefaultValue = 21.5f)] public DefaultTemperature SingleTemperature { get; set; }
		[JsonProperty(DefaultValue = (byte) 7)] public DefaultAmount ByteAmount { get; set; }
		[JsonProperty(DefaultValue = 7)] public DefaultAmount IntAmount { get; set; }
		[JsonProperty(DefaultValue = 300)] public DefaultAmount LargeAmount { get; set; }
		[JsonProperty(DefaultValue = 7L)] public DefaultAmount LongAmount { get; set; }
		[JsonProperty(DefaultValue = 'c')] public DefaultAmount CharAmount { get; set; }
		[JsonProperty(DefaultValue = 7.5f)] public DefaultAmount SingleAmount { get; set; }
		[JsonProperty(DefaultValue = DefaultShade.Green)] public DefaultAmount ShadeAmount { get; set; }
		[JsonProperty(DefaultValue = 'c')] public int CharNumber { get; set; }
		[JsonProperty(DefaultValue = 'c')] public long? MaybeCharNumber { get; set; }
		[JsonProperty(DefaultValue = '5')] public int DigitNumber { get; set; }
		[JsonProperty(DefaultValue = 'c')] public double CharReal { get; set; }
		[JsonProperty(DefaultValue = 'a')] public DayOfWeek CharDay { get; set; }
		[JsonProperty(DefaultValue = 1.5)] public DayOfWeek RealDay { get; set; }
		[JsonProperty(DefaultValue = 1.5)] public DayOfWeek? MaybeRealDay { get; set; }
		[JsonProperty(DefaultValue = 2.7)] public int? Truncated { get; set; }
		[JsonProperty(DefaultValue = -2.7f)] public long TruncatedNegative { get; set; }
		[JsonProperty(DefaultValue = -0.7)] public uint? TruncatedZero { get; set; }
		[JsonProperty(DefaultValue = 5)] public nint Native { get; set; }
		[JsonProperty(DefaultValue = 5)] public nuint? MaybeNative { get; set; }
		[JsonProperty(DefaultValue = 5)] public System.Numerics.BigInteger Big { get; set; }
		[JsonProperty(DefaultValue = 1.5)] public Half Half { get; set; }
		[JsonProperty(DefaultValue = 5)] public JsonValue? Json { get; set; }
		[JsonProperty(DefaultValue = 5)] public IComparable? Comparable { get; set; }
	}
#pragma warning restore CJSON0033

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(CastDefaults))]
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
					MaybeUid = expected.MaybeUid, Token = expected.Token, Stamp = expected.Stamp, Timeout = expected.Timeout, ShadeName = expected.ShadeName, Letter = 'a',
					Link = expected.Link, Version = expected.Version, Literal = expected.Literal, Any = expected.Any,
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

		[Test]
		public void Test_A_Declared_Default_Is_Converted_With_A_Cast()
		{
#pragma warning disable CS0221, CS0652 // constant value cannot be converted
			var expected = new CastDefaults()
			{
				User = "abc", Money = (DefaultMoney) 5, MaybeMoney = (DefaultMoney?) 5, ShortMoney = (DefaultMoney) (short) 5, CharMoney = (DefaultMoney) 'c', LongMoney = (DefaultMoney) (-5L), RealMoney = (DefaultMoney) 5.7,
				Temperature = (DefaultTemperature) 21.5, MaybeTemperature = (DefaultTemperature?) 21.5, WholeTemperature = (DefaultTemperature) 21, SingleTemperature = (DefaultTemperature) 21.5f,
				ByteAmount = (DefaultAmount) (byte) 7, IntAmount = (DefaultAmount) 7, LargeAmount = (DefaultAmount) 300, LongAmount = (DefaultAmount) 7L, CharAmount = (DefaultAmount) 'c', SingleAmount = (DefaultAmount) 7.5f, ShadeAmount = (DefaultAmount) DefaultShade.Green,
				CharNumber = (int) 'c', MaybeCharNumber = (long?) 'c', DigitNumber = (int) '5', CharReal = (double) 'c', CharDay = (DayOfWeek) 'a', RealDay = (DayOfWeek) 1.5, MaybeRealDay = (DayOfWeek?) 1.5,
				Truncated = (int?) 2.7, TruncatedNegative = (long) -2.7f, TruncatedZero = (uint?) -0.7,
				Native = 5, MaybeNative = 5, Big = 5, Half = (Half) 1.5, Json = 5, Comparable = 5,
			};
#pragma warning restore CS0221, CS0652
			Assert.That((expected.ByteAmount.Source, expected.IntAmount.Source, expected.LargeAmount.Source, expected.SingleAmount.Source), Is.EqualTo(("byte 7", "byte 7", "long 300", "double 7.5")));
			using (Assert.EnterMultipleScope())
			{
				var runtime = CrystalJson.Deserialize<CastDefaults>("{}");
				var generated = DefaultValueConverters.CastDefaults.Deserialize("{}");
				var definition = CrystalJson.Deserialize<List<CastDefaults>>("[{}]", CrystalJsonSettings.Json, DefaultValueConverters.GetResolver())[0];
				foreach (var property in typeof(CastDefaults).GetProperties())
				{
					Assert.That(property.GetValue(runtime), Is.EqualTo(property.GetValue(expected)), $"runtime: {property.Name}");
					Assert.That(property.GetValue(generated), Is.EqualTo(property.GetValue(expected)), $"generated: {property.Name}");
					Assert.That(property.GetValue(definition), Is.EqualTo(property.GetValue(expected)), $"generated definition: {property.Name}");
				}
				Assert.That(CrystalJson.Serialize(expected, Hide), Is.EqualTo("{}"));
				Assert.That(DefaultValueConverters.CastDefaults.ToJsonText(expected, Hide), Is.EqualTo("{}"));
				Assert.That(generated.User, Is.Not.SameAs(DefaultValueConverters.CastDefaults.Deserialize("{}").User), "each object has its own instance");
				Assert.That(runtime.User, Is.Not.SameAs(CrystalJson.Deserialize<CastDefaults>("{}").User), "each object has its own instance");
			}
		}

		/// <summary>Runs the generator on a type with a member that declares a default value</summary>
		private static (Compilation Output, ImmutableArray<Diagnostic> Diagnostics) CompileDefault(string type, string value)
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
			return GeneratorProbeHarness.RunGenerator(compilation, GeneratorProbeHarness.ParseOptions);
		}

		[TestCase("int?", "2.7")]
		[TestCase("int", "2.7")]
		[TestCase("System.DayOfWeek", "1.5")]
		[TestCase("int[]", "new[] { 1.5 }")]
		public void Test_A_Declared_Default_That_Loses_Its_Fraction_Is_A_Warning(string type, string value)
		{
			var (output, diagnostics) = CompileDefault(type, value);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(diagnostics.Select(static d => (d.Id, d.Severity)), Is.EqualTo(new[] { ("CJSON0033", DiagnosticSeverity.Warning) }));
				Assert.That(diagnostics.Select(static d => d.GetMessage()), Is.All.Contains("Broken"));
				Assert.That(diagnostics.Select(static d => d.Location.IsInSource), Is.All.True);
				Assert.That(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "the generated code compiles");
			}
		}

		[TestCase("int?", "2.0")]
		[TestCase("int", "'c'")]
		[TestCase("System.DayOfWeek", "'a'")]
		[TestCase("System.Half", "2.5")]
		public void Test_A_Declared_Default_With_The_Same_Value_Has_No_Warning(string type, string value)
		{
			var (output, diagnostics) = CompileDefault(type, value);
			Assert.That(diagnostics, Is.Empty);
			Assert.That(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, "the generated code compiles");
		}

		private static IEnumerable<TestCaseData> InvalidDefaults()
		{
			foreach (var (type, value) in ((string, string)[]) [
				("System.Guid", "\"nope\""), ("System.Guid", "3"), ("System.DayOfWeek", "\"nope\""), ("System.DayOfWeek", "3e10"),
				("System.DateTime?", "\"nope\""), ("System.TimeSpan", "\"nope\""), ("int", "\"nope\""), ("int", "3e10"), ("int", "double.NaN"), ("byte", "300"), ("byte", "300.5"), ("byte", "'\u1234'"), ("uint", "-1"), ("float", "1e300"),
				("int[]", "\"nope\""), ("byte[]", "\"nope!\""), ("int[]", "new[] { 3e10 }"), ("List<int>", "new[] { \"nope\" }"), ("int[]", "new object?[] { null }"), ("Dictionary<string, int>", "\"nope\""),
				("Root", "\"nope\""),
			])
			{
				yield return new TestCaseData(type, value).SetArgDisplayNames(type, value);
			}
		}

		[TestCaseSource(nameof(InvalidDefaults))]
		public void Test_A_Declared_Default_That_Cannot_Be_Converted_Is_Reported(string type, string value)
		{
			var (output, diagnostics) = CompileDefault(type, value);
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
