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

namespace SnowBank.Serialization.Json.CodeGen.Tests
{
	using System.Collections.Immutable;
	using System.Reflection;
	using System.Runtime.Serialization;
	using SnowBank.Data;
	using SnowBank.Data.Json;
	using STJ = System.Text.Json.Serialization;

	public enum NullShade
	{
		Red,
		Green,
		Blue,
	}

	public sealed record NullItem
	{
		public string? Name { get; init; }
	}

	public record struct NullPoint
	{
		public int X { get; set; }
	}

#pragma warning disable CJSON0025 // no proxy for this type
	/// <summary>Type that reads its own format</summary>
	public sealed record NullToken(string Text) : IJsonPackable, IJsonDeserializable<NullToken>
	{
		public JsonValue JsonPack(CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver) => JsonString.Return(this.Text);

		public static NullToken JsonDeserialize(JsonValue value, ICrystalJsonTypeResolver? resolver = null) => new(value.Required<string>());
	}
#pragma warning restore CJSON0025

	public sealed class NullLevelConverter : IJsonMemberConverter<int>
	{
		public JsonValue Pack(ref CrystalJsonPackContext context, int value) => JsonNumber.Return(value - 1);

		public int Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver = null) => value.Required<int>() + 1;
	}

	/// <summary>Members that declare a default value, with an initializer that sets another value</summary>
	public sealed record NullDeclared
	{
		[JsonProperty(DefaultValue = 30)] public int Number { get; set; } = 1;
		[JsonProperty(DefaultValue = 30)] public int? MaybeNumber { get; set; } = 1;
		[JsonProperty(DefaultValue = 0)] public int? MaybeZero { get; set; } = 1;
		[JsonProperty(DefaultValue = "abc")] public string Text { get; set; } = "x";
		[JsonProperty(DefaultValue = "abc")] public string? MaybeText { get; set; } = "x";
		[JsonProperty(DefaultValue = true)] public bool Flag { get; set; }
		[JsonProperty(DefaultValue = true)] public bool? MaybeFlag { get; set; }
		[JsonProperty(DefaultValue = 'x')] public char Letter { get; set; }
		[JsonProperty(DefaultValue = 'x')] public char? MaybeLetter { get; set; }
		[JsonProperty(DefaultValue = "12.50")] public decimal Price { get; set; }
		[JsonProperty(DefaultValue = "12.50")] public decimal? MaybePrice { get; set; }
		[JsonProperty(DefaultValue = "Green")] public NullShade Shade { get; set; }
		[JsonProperty(DefaultValue = NullShade.Green)] public NullShade? MaybeShade { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] public Guid Uid { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] public Guid? MaybeUid { get; set; }
		[JsonProperty(DefaultValue = "2024-01-02")] public DateTime Date { get; set; }
		[JsonProperty(DefaultValue = "2024-01-02")] public DateTime? MaybeDate { get; set; }
		[JsonProperty(DefaultValue = "2024-01-02T03:04:05Z")] public DateTimeOffset Instant { get; set; }
		[JsonProperty(DefaultValue = 3)] public TimeSpan Delay { get; set; }
		[JsonProperty(DefaultValue = 3)] public TimeSpan? MaybeDelay { get; set; }
		[JsonProperty(DefaultValue = "http://example.com/")] public Uri? Link { get; set; }
		[JsonProperty(DefaultValue = new[] { 1, 2 })] public int[] Numbers { get; set; } = [ ];
		[JsonProperty(DefaultValue = new[] { 1, 2 })] public int[]? MaybeNumbers { get; set; }
		[JsonProperty(DefaultValue = new[] { "a" })] public List<string>? Names { get; set; }
		[JsonProperty(DefaultValue = "AQID")] public byte[]? Bytes { get; set; }
		[JsonProperty(DefaultValue = "a")] public object? Any { get; set; }

		[JsonProperty(DefaultValue = 30)] [JsonConvertWith(typeof(NullLevelConverter))] public int Level { get; set; }
		[JsonProperty(DefaultValue = 30)] [JsonConvertWith(typeof(NullLevelConverter))] public int? MaybeLevel { get; set; }
		[JsonProperty(DefaultValue = true)] [JsonBooleanLiterals("no", "yes")] public bool? Literal { get; set; }
		[JsonProperty(DefaultValue = NullShade.Green, EnumFormat = JsonEnumFormat.Number)] public NullShade? Code { get; set; }
		[JsonProperty(DefaultValue = 30, NumberFormat = JsonNumberFormat.String)] public int? Digits { get; set; }

		[JsonProperty(DefaultValue = 30)] [STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingNull)] public int? WhenNull { get; set; }
		[JsonProperty(DefaultValue = 30)] [STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingDefault)] public int? WhenDefault { get; set; }
	}

	/// <summary>Members that are bound to a constructor parameter with a default value</summary>
	public sealed record NullParameters(
		int Number = 30,
		int? MaybeNumber = 30,
		int? MaybeZero = 0,
		string Text = "abc",
		string? MaybeText = "abc",
		bool Flag = true,
		bool? MaybeFlag = true,
		char Letter = 'x',
		decimal Price = 12.5m,
		NullShade Shade = NullShade.Green,
		NullShade? MaybeShade = NullShade.Green,
		Guid Uid = default,
		Guid? MaybeUid = null,
		int NoDefault = 0,
		int? MaybeNoDefault = null,
		string? NoText = null,
		int[]? Numbers = null,
		[property: JsonProperty(DefaultValue = 7)] int? Declared = 3,
		[property: JsonProperty(DefaultValue = "Green")] NullShade DeclaredShade = NullShade.Blue
	);

	/// <summary>Members that are bound to a constructor parameter without a default value</summary>
	public sealed record NullPlainParameters(int Number, int? MaybeNumber, string? Text, NullShade Shade, Guid Uid, DateTime Date, int[]? Numbers, NullPoint Point, [property: JsonProperty(DefaultValue = 30)] int? Declared);

	/// <summary>Members without a default value</summary>
	public sealed record NullPlain
	{
		public string? Field;
		public int Number { get; set; }
		public int? MaybeNumber { get; set; }
		public string? Text { get; set; }
		public bool Flag { get; set; }
		public bool? MaybeFlag { get; set; }
		public char Letter { get; set; }
		public decimal Price { get; set; }
		public NullShade Shade { get; set; }
		public NullShade? MaybeShade { get; set; }
		public Guid Uid { get; set; }
		public Guid? MaybeUid { get; set; }
		public Uuid128 Key { get; set; }
		public Slice Bytes { get; set; }
		public DateTime Date { get; set; }
		public DateTime? MaybeDate { get; set; }
		public DateTimeOffset Instant { get; set; }
		public TimeSpan Delay { get; set; }
		public Uri? Link { get; set; }
		public NullPoint Point { get; set; }
		public NullPoint? MaybePoint { get; set; }
		public NullItem? Part { get; set; }
		public NullToken? Token { get; set; }
		public (int, int) Pair { get; set; }
		public int[]? Numbers { get; set; }
		public byte[]? Blob { get; set; }
		public List<string>? Names { get; set; }
		public HashSet<int>? UniqueNumbers { get; set; }
		public ImmutableArray<int>? Immutable { get; set; }
		public NullItem[]? Items { get; set; }
		public List<NullItem>? ItemList { get; set; }
		public List<List<NullItem>>? Nested { get; set; }
		public Dictionary<string, int>? Counts { get; set; }
		public Dictionary<string, NullItem>? ItemMap { get; set; }
		public Dictionary<int, NullItem>? ItemByNumber { get; set; }
		public object? Any { get; set; }
		public JsonValue? Json { get; set; }
		public JsonObject? JsonObject { get; set; }
		public JsonArray? JsonArray { get; set; }
		public JsonString? JsonText { get; set; }
		public JsonNumber? JsonNumber { get; set; }
		[JsonConvertWith(typeof(NullLevelConverter))] public int Level { get; set; }
		[JsonConvertWith(typeof(NullLevelConverter))] public int? MaybeLevel { get; set; }
	}

	/// <summary>Members with an initializer, and no declared default value</summary>
	public sealed record NullInitialized
	{
		public int Number { get; set; } = 30;
		public int? MaybeNumber { get; set; } = 30;
		public string? Text { get; set; } = "abc";
		public NullShade? Shade { get; set; } = NullShade.Green;
		public int[]? Numbers { get; set; } = [ 1, 2 ];
	}

	/// <summary>Members of a nullable type with the <c>required</c> keyword</summary>
	public sealed record NullRequiredNullable
	{
		public required int? Number { get; init; }
		public required string? Text { get; init; }
		public required NullShade? Shade { get; init; }
		public required Guid? Uid { get; init; }
		public required NullPoint? Point { get; init; }
		public required NullItem? Part { get; init; }
		public required int[]? Numbers { get; init; }
		public required List<NullItem>? Items { get; init; }
		public required Dictionary<string, NullItem>? ItemMap { get; init; }
		public required JsonValue? Json { get; init; }
		[JsonProperty(DefaultValue = 30)] public required int? Declared { get; init; }
		[JsonConvertWith(typeof(NullLevelConverter))] public required int? Level { get; init; }
	}

	/// <summary>Members of a non-nullable type with the <c>required</c> keyword</summary>
	public sealed record NullRequired
	{
		public required int Number { get; init; }
		public required string Text { get; init; }
		public required NullShade Shade { get; init; }
		public required Guid Uid { get; init; }
		public required DateTime Date { get; init; }
		public required NullPoint Point { get; init; }
		public required NullItem Part { get; init; }
		public required NullToken Token { get; init; }
		public required int[] Numbers { get; init; }
		public required List<NullItem> Items { get; init; }
		public required Dictionary<string, NullItem> ItemMap { get; init; }
		public required JsonValue Json { get; init; }
		public required JsonObject JsonObject { get; init; }
		public required JsonArray JsonArray { get; init; }
		[JsonProperty(DefaultValue = 30)] public required int Declared { get; init; }
		[JsonProperty(DefaultValue = "abc")] public required string DeclaredText { get; init; }
		[JsonConvertWith(typeof(NullLevelConverter))] public required int Level { get; init; }
	}

	/// <summary>Members with a declared default value, of the types that write their zero value as <c>null</c></summary>
	public sealed record NullZero(char Parameter = 'x', char? MaybeParameter = 'x', char ZeroParameter = '\0')
	{
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] public Guid Uid { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] public Guid? MaybeUid { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] public required Guid RequiredUid { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] public Uuid128 Key128 { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] public Uuid128? MaybeKey128 { get; set; }
		[JsonProperty(DefaultValue = "11111111-22222222-33333333")] public Uuid96 Key96 { get; set; }
		[JsonProperty(DefaultValue = "11111111-22222222-33333333")] public Uuid96? MaybeKey96 { get; set; }
		[JsonProperty(DefaultValue = "1111-22222222-33333333")] public Uuid80 Key80 { get; set; }
		[JsonProperty(DefaultValue = "1111-22222222-33333333")] public Uuid80? MaybeKey80 { get; set; }
		[JsonProperty(DefaultValue = "11111111-22222222")] public Uuid64 Key64 { get; set; }
		[JsonProperty(DefaultValue = "11111111-22222222")] public Uuid64? MaybeKey64 { get; set; }
		[JsonProperty(DefaultValue = "AQID")] public Slice Bytes { get; set; }
		[JsonProperty(DefaultValue = "AQID")] public Slice? MaybeBytes { get; set; }
		[JsonProperty(DefaultValue = 'x')] public char Letter { get; set; }
		[JsonProperty(DefaultValue = 'x')] public char? MaybeLetter { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] [STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)] public Guid Always { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] [STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingNull)] public Guid? WhenNull { get; set; }
		[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")] [STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingDefault)] public Guid? WhenDefault { get; set; }
	}

	/// <summary>Members of the same types, where the default value is the zero value</summary>
	public sealed record NullZeroPlain
	{
		public Guid Uid { get; set; }
		public Guid? MaybeUid { get; set; }
		public Uuid128 Key128 { get; set; }
		public Uuid64? MaybeKey64 { get; set; }
		public Slice Bytes { get; set; }
		public char Letter { get; set; }
		[JsonProperty(DefaultValue = "00000000-0000-0000-0000-000000000000")] public Guid DeclaredUid { get; set; }
		[JsonProperty(DefaultValue = '\0')] public char DeclaredLetter { get; set; }
	}

	/// <summary>Members that must be present in the document, where an explicit null is valid</summary>
	[DataContract]
	public sealed record NullPresence
	{
		[DataMember(IsRequired = true)] public int Number { get; set; }
		[DataMember(IsRequired = true)] public string? Text { get; set; }
		[DataMember(IsRequired = true)] [JsonProperty(DefaultValue = 30)] public int? Declared { get; set; }
	}

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(NullDeclared))]
	[CrystalSerializable(typeof(NullParameters))]
	[CrystalSerializable(typeof(NullPlainParameters))]
	[CrystalSerializable(typeof(NullPlain))]
	[CrystalSerializable(typeof(NullInitialized))]
	[CrystalSerializable(typeof(NullRequiredNullable))]
	[CrystalSerializable(typeof(NullRequired))]
	[CrystalSerializable(typeof(NullPresence))]
	[CrystalSerializable(typeof(NullZero))]
	[CrystalSerializable(typeof(NullZeroPlain))]
	public static partial class NullConverters { }

	/// <summary>A missing field and an explicit null have the same value for every kind of member, with every reader</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	[SetInvariantCulture]
	public class MissingAndNullFacts : SimpleTest
	{

		private static readonly CrystalJsonSettings Hide = CrystalJsonSettings.JsonCompact.WithoutDefaultValues();

		/// <summary>Reads a document with each reader of a type</summary>
		private static IEnumerable<(string Label, bool Generated, Func<JsonObject, object> Read)> GetReaders<T, TReadOnly, TWritable>(IJsonConverter<T, TReadOnly, TWritable> converter)
			where T : notnull
			where TReadOnly : IJsonReadOnlyProxy<T>
			where TWritable : IJsonWritableProxy<T>
		{
			var resolver = NullConverters.GetResolver();
			yield return ("runtime text", false, static json => CrystalJson.Deserialize<T>(json.ToJsonText(CrystalJsonSettings.Json.WithNullMembers())));
			yield return ("runtime DOM", false, static json => json.Required<T>());
			yield return ("generated text", true, json => converter.Unpack(JsonValue.Parse(json.ToJsonText(CrystalJsonSettings.Json.WithNullMembers())), null));
			yield return ("generated DOM", true, json => converter.Unpack(json, resolver));
			yield return ("generated converter of the resolver", true, json => CrystalJson.Deserialize<List<T>>("[" + json.ToJsonText(CrystalJsonSettings.Json.WithNullMembers()) + "]", CrystalJsonSettings.Json, resolver)[0]);
			yield return ("value of the read-only proxy", true, json => converter.ToReadOnly(json).ToValue());
			yield return ("value of the writable proxy", true, json => converter.ToMutable(json).ToValue());
			yield return ("read-only proxy", true, json => converter.ToReadOnly(json));
			yield return ("writable proxy", true, json => converter.ToMutable(json));
		}

		private static IEnumerable<string> GetNames(Type type) => type.GetProperties().Select(static p => p.Name).Concat(type.GetFields().Select(static f => f.Name));

		private static Type GetMemberType(Type type, string name) => type.GetProperty(name)?.PropertyType ?? type.GetField(name)!.FieldType;

		private static object? GetMemberValue(object instance, string name)
		{
			var property = instance.GetType().GetProperty(name);
			if (property is null) return instance.GetType().GetField(name)!.GetValue(instance);
			try
			{
				return property.GetValue(instance);
			}
			catch (TargetInvocationException e) when (e.InnerException is not null)
			{
				throw e.InnerException;
			}
		}

		/// <summary>Returns the value of a member, or the name of the type of the error</summary>
		private static object? TryGetMemberValue(object instance, string name)
		{
			try
			{
				return GetMemberValue(instance, name);
			}
			catch (JsonBindingException e)
			{
				return e.GetType().Name;
			}
		}

		/// <summary>Checks the value of each member that is missing or an explicit null, with each reader</summary>
		/// <param name="expected">Expected value of each member</param>
		/// <param name="generated">Expected value of each member with the generated readers, when they do not run the initializers of the type</param>
		private static void VerifySameValue<T, TReadOnly, TWritable>(IJsonConverter<T, TReadOnly, TWritable> converter, T expected, T? generated = default)
			where T : notnull
			where TReadOnly : IJsonReadOnlyProxy<T>
			where TWritable : IJsonWritableProxy<T>
		{
			var names = GetNames(typeof(T)).ToArray();
			var missing = new JsonObject();
			var nulls = JsonObject.Create(names.Select(static name => new KeyValuePair<string, JsonValue>(name, JsonNull.Null)));
			Assert.That(nulls, Has.Count.EqualTo(names.Length));

			foreach (var (label, isGenerated, read) in GetReaders(converter))
			{
				var fromMissing = read(missing);
				var fromNull = read(nulls);
				int compared = 0;
				foreach (var name in names)
				{
					if (fromMissing is not T && fromMissing.GetType().GetProperty(name)?.PropertyType != GetMemberType(typeof(T), name))
					{ // the proxy returns another proxy for this member
						continue;
					}
					++compared;
					var value = GetMemberValue(fromMissing, name);
					Assert.That(GetMemberValue(fromNull, name), Is.EqualTo(value), $"{label}, {typeof(T).Name}.{name}: null and missing");
					Assert.That(value, Is.EqualTo(GetMemberValue(isGenerated && generated is not null ? generated : expected, name)), $"{label}, {typeof(T).Name}.{name}: missing");
				}
				Assert.That(compared, fromMissing is T ? Is.EqualTo(names.Length) : Is.GreaterThan(names.Length / 3), $"{label}, {typeof(T).Name}: number of members compared");
			}
		}

		[Test]
		public void Test_Missing_And_Null_Have_The_Same_Value()
		{
			var declared = new NullDeclared()
			{
				Number = 30, MaybeNumber = 30, MaybeZero = 0, Text = "abc", MaybeText = "abc", Flag = true, MaybeFlag = true, Letter = 'x', MaybeLetter = 'x', Price = 12.5m, MaybePrice = 12.5m,
				Shade = NullShade.Green, MaybeShade = NullShade.Green, Uid = Guid.Parse("11111111-2222-3333-4444-555555555555"), MaybeUid = Guid.Parse("11111111-2222-3333-4444-555555555555"),
				Date = new(2024, 1, 2), MaybeDate = new(2024, 1, 2), Instant = new(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), Delay = TimeSpan.FromSeconds(3), MaybeDelay = TimeSpan.FromSeconds(3), Link = new("http://example.com/"),
				Numbers = [ 1, 2 ], MaybeNumbers = [ 1, 2 ], Names = [ "a" ], Bytes = [ 1, 2, 3 ], Any = "a",
				Level = 30, MaybeLevel = 30, Literal = true, Code = NullShade.Green, Digits = 30, WhenNull = 30, WhenDefault = 30,
			};
			using (Assert.EnterMultipleScope())
			{
				VerifySameValue(NullConverters.NullDeclared.Default, declared);
				VerifySameValue(NullConverters.NullParameters.Default, new NullParameters() with { Declared = 7, DeclaredShade = NullShade.Green });
				VerifySameValue(NullConverters.NullPlainParameters.Default, new NullPlainParameters(0, null, null, NullShade.Red, Guid.Empty, default, null, default, 30));
				VerifySameValue(NullConverters.NullPlain.Default, new NullPlain());
				VerifySameValue(NullConverters.NullRequiredNullable.Default, new NullRequiredNullable() { Number = null, Text = null, Shade = null, Uid = null, Point = null, Part = null, Numbers = null, Items = null, ItemMap = null, Json = null, Declared = 30, Level = null });
				// the generated readers replace the value of an initializer
				VerifySameValue(NullConverters.NullInitialized.Default, new NullInitialized(), new NullInitialized() { Number = 0, MaybeNumber = null, Text = null, Shade = null, Numbers = null });
			}
		}

		/// <summary>Writes a value with each writer of a type</summary>
		private static IEnumerable<(string Label, JsonObject Json)> GetWrites<T, TReadOnly, TWritable>(IJsonConverter<T, TReadOnly, TWritable> converter, T value, CrystalJsonSettings settings)
			where T : notnull
			where TReadOnly : IJsonReadOnlyProxy<T>
			where TWritable : IJsonWritableProxy<T>
		{
			var resolver = NullConverters.GetResolver();
			yield return ("runtime text", JsonObject.Parse(CrystalJson.Serialize(value, settings)));
			yield return ("runtime DOM", JsonValue.FromValue(value, settings).AsObject());
			yield return ("generated text", JsonObject.Parse(converter.ToJson(value, settings)));
			yield return ("generated DOM", converter.Pack(value, settings, null).AsObject());
			yield return ("runtime text with the generated converters", JsonObject.Parse(CrystalJson.Serialize(value, settings, resolver)));
			yield return ("runtime DOM with the generated converters", JsonValue.FromValue(value, settings, resolver).AsObject());
		}

		[Test]
		public void Test_A_Zero_Value_Is_Not_Written_As_Null_If_The_Default_Is_Another_Value()
		{
			var zero = new NullZero('\0', '\0', '\0')
			{
				RequiredUid = Guid.Empty, MaybeUid = Guid.Empty, MaybeKey128 = Uuid128.Empty, MaybeKey96 = Uuid96.Empty, MaybeKey80 = Uuid80.Empty, MaybeKey64 = Uuid64.Empty,
				Bytes = Slice.Empty, MaybeBytes = Slice.Empty, MaybeLetter = '\0', WhenNull = Guid.Empty, WhenDefault = Guid.Empty,
			};
			using (Assert.EnterMultipleScope())
			{
				foreach (var settings in (CrystalJsonSettings[]) [ CrystalJsonSettings.Json, CrystalJsonSettings.Json.WithNullMembers(), CrystalJsonSettings.Json.WithoutDefaultValues(), CrystalJsonSettings.DataContractCompat ])
				{
					foreach (var (label, json) in GetWrites(NullConverters.NullZero.Default, zero, settings))
					{
						foreach (var name in GetNames(typeof(NullZero)))
						{
							if (name is nameof(NullZero.ZeroParameter)) continue;
							Assert.That(json[name], Is.Not.InstanceOf<JsonNull>(), $"{label}, {settings}: {name} in {json}");
						}
						Assert.That(json["Uid"], IsJson.EqualTo("00000000-0000-0000-0000-000000000000"), $"{label}, {settings}");
						Assert.That(json["Letter"], IsJson.EqualTo("\0"), $"{label}, {settings}");
						Assert.That(json["Bytes"], IsJson.EqualTo(""), $"{label}, {settings}");
						foreach (var (reader, _, read) in GetReaders(NullConverters.NullZero.Default))
						{
							if (read(json) is not NullZero back) continue;
							foreach (var name in GetNames(typeof(NullZero)))
							{
								if (name is nameof(NullZero.MaybeBytes)) continue; // an empty string reads as null for a Slice?
								Assert.That(GetMemberValue(back, name), Is.EqualTo(GetMemberValue(zero, name)), $"{label}, {settings}, {reader}: {name}");
							}
						}
					}
				}

				var proxy = NullConverters.NullZero.Default.ToMutable(new JsonObject());
				foreach (var name in GetNames(typeof(NullZero)))
				{
					var property = proxy.GetType().GetProperty(name)!;
					Assert.That(property.PropertyType, Is.EqualTo(GetMemberType(typeof(NullZero), name)), name);
					property.SetValue(proxy, GetMemberValue(zero, name));
					if (name is nameof(NullZero.MaybeBytes)) continue;
					Assert.That(property.GetValue(proxy), Is.EqualTo(GetMemberValue(zero, name)), $"writable proxy: {name}");
				}
				Assert.That(proxy.ToValue() with { MaybeBytes = Slice.Empty }, Is.EqualTo(zero), "writable proxy");
				Assert.That(NullConverters.NullZero.Pack(zero with { Bytes = Slice.Nil })["Bytes"], IsJson.EqualTo(""));
				Assert.That(JsonValue.FromValue(zero with { Bytes = Slice.Nil })["Bytes"], IsJson.EqualTo(""));
				Assert.That(JsonValue.Parse(NullConverters.NullZero.ToJsonText(zero with { Bytes = Slice.Nil }))["Bytes"], IsJson.EqualTo(""));
				Assert.That(JsonValue.Parse(CrystalJson.Serialize(zero with { Bytes = Slice.Nil }))["Bytes"], IsJson.EqualTo(""));
			}
		}

		[Test]
		public void Test_A_Zero_Value_Is_Written_As_Null_If_It_Is_The_Default()
		{
			var value = new NullZeroPlain() { MaybeUid = Guid.Empty, MaybeKey64 = Uuid64.Empty };
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Serialize(value), Is.EqualTo("""{ "Uid": null, "MaybeUid": null, "Key128": null, "MaybeKey64": null, "Bytes": null, "Letter": null, "DeclaredUid": null, "DeclaredLetter": null }"""));
				Assert.That(NullConverters.NullZeroPlain.ToJsonText(value), Is.EqualTo(CrystalJson.Serialize(value)));
				Assert.That(NullConverters.NullZeroPlain.Pack(value with { MaybeUid = null, MaybeKey64 = null }), IsJson.EqualTo(JsonValue.FromValue(value with { MaybeUid = null, MaybeKey64 = null })));
				Assert.That(NullConverters.NullZeroPlain.Pack(value)["DeclaredUid"], Is.InstanceOf<JsonNull>());
			}
		}

		[Test]
		public void Test_A_Required_Member_Of_A_Non_Nullable_Type_Is_An_Error_If_Missing_Or_Null()
		{
			var value = new NullRequired()
			{
				Number = 1, Text = "a", Shade = NullShade.Green, Uid = Guid.Parse("11111111-2222-3333-4444-555555555555"), Date = new(2024, 1, 2), Point = new() { X = 1 }, Part = new() { Name = "a" }, Token = new("a"),
				Numbers = [ 1 ], Items = [ new() ], ItemMap = new() { ["a"] = new() }, Json = 1, JsonObject = new(), JsonArray = new(), Declared = 1, DeclaredText = "a", Level = 1,
			};
			var json = NullConverters.NullRequired.Pack(value).AsObject();
			using (Assert.EnterMultipleScope())
			{
				foreach (var name in GetNames(typeof(NullRequired)))
				{
					var missing = json.Copy();
					Assert.That(missing.Remove(name), Is.True, name);
					var nulls = json.Copy();
					nulls[name] = JsonNull.Null;
					foreach (var (label, _, read) in GetReaders(NullConverters.NullRequired.Default))
					{
						var result = read(json);
						if (result is NullRequired)
						{
							Assert.That(result.ToString(), Is.EqualTo(value.ToString()), $"{label}: control");
							Assert.That(() => read(missing), Throws.InstanceOf<JsonBindingException>().With.Message.Contains(name), $"{label}, {name}: missing");
							Assert.That(() => read(nulls), Throws.InstanceOf<JsonBindingException>().With.Message.Contains(name), $"{label}, {name}: null");
						}
						else if (result.GetType().GetProperty(name)!.PropertyType == GetMemberType(typeof(NullRequired), name))
						{
							var fromMissing = TryGetMemberValue(read(missing), name);
							Assert.That(TryGetMemberValue(read(nulls), name), Is.EqualTo(fromMissing), $"{label}, {name}: null and missing");
							// a writable proxy can start from an empty document, and returns the default of the type for a scalar
							if (label == "read-only proxy") Assert.That(fromMissing, Is.EqualTo(nameof(JsonBindingException)), $"{label}, {name}: missing");
						}
					}
				}
			}
		}

		[Test]
		public void Test_A_Member_With_Required_Presence_Accepts_An_Explicit_Null()
		{
			var nulls = JsonObject.Parse("""{ "Number": null, "Text": null, "Declared": null }""");
			using (Assert.EnterMultipleScope())
			{
				foreach (var (label, _, read) in GetReaders(NullConverters.NullPresence.Default).Where(static r => !r.Label.EndsWith("only proxy") && !r.Label.EndsWith("writable proxy") || r.Label.StartsWith("value")))
				{
					Assert.That(read(nulls), Is.EqualTo(new NullPresence() { Number = 0, Text = null, Declared = 30 }), label);
					foreach (var name in nulls.Keys)
					{
						var missing = nulls.Copy();
						missing.Remove(name);
						Assert.That(() => read(missing), Throws.InstanceOf<JsonBindingException>().With.Message.Contains(name), $"{label}, {name}");
					}
				}
			}
		}

		/// <summary>Checks that both serializers write the same document, and that all the readers return the same value for an omitted member as for an explicit null</summary>
		private static void VerifyOutput<T, TReadOnly, TWritable>(IJsonConverter<T, TReadOnly, TWritable> converter, T value, T readBack, string expected, string? expectedHidden = null, string? expectedWithNulls = null)
			where T : notnull
			where TReadOnly : IJsonReadOnlyProxy<T>
			where TWritable : IJsonWritableProxy<T>
		{
			var dom = CrystalJsonSettings.JsonCompact.WithNullMembers();
			foreach (var (settings, output) in ((CrystalJsonSettings, string?)[]) [ (CrystalJsonSettings.JsonCompact, expected), (Hide, expectedHidden ?? expected), (dom, expectedWithNulls) ])
			{
				var text = CrystalJson.Serialize(value, settings);
				if (output is not null) Assert.That(text, Is.EqualTo(output), $"runtime text, {settings}");
				Assert.That(CrystalJson.Serialize(value, converter, settings), Is.EqualTo(text), $"generated text, {settings}");
				Assert.That(JsonValue.FromValue(value, settings).ToJsonText(dom), Is.EqualTo(text), $"runtime DOM, {settings}");
				Assert.That(converter.Pack(value, settings).ToJsonText(dom), Is.EqualTo(text), $"generated DOM, {settings}");
				Assert.That(CrystalJson.Serialize(new List<T>() { value }, settings, NullConverters.GetResolver()), Is.EqualTo("[" + text + "]"), $"runtime text with the generated definitions, {settings}");
				foreach (var (label, _, read) in GetReaders(converter))
				{
					if (read(JsonObject.Parse(text)) is T result)
					{
						foreach (var name in GetNames(typeof(T))) Assert.That(GetMemberValue(result, name), Is.EqualTo(GetMemberValue(readBack, name)), $"{label}, {name}: {text}");
					}
				}
			}
		}

		[Test]
		public void Test_A_Null_Is_Omitted_And_Reads_Back_As_The_Default()
		{
			using (Assert.EnterMultipleScope())
			{
				var parameters = new NullParameters() with { Declared = 7, DeclaredShade = NullShade.Green };
				VerifyOutput(
					NullConverters.NullParameters.Default,
					parameters with { MaybeNumber = null, MaybeZero = null, MaybeText = null, MaybeFlag = null, MaybeShade = null, Declared = null },
					parameters,
					"""{"Number":30,"Text":"abc","Flag":true,"Letter":"x","Price":12.5,"Shade":"Green","Uid":null,"NoDefault":0,"DeclaredShade":"Green"}""",
					"{}",
					"""{"Number":30,"MaybeNumber":null,"MaybeZero":null,"Text":"abc","MaybeText":null,"Flag":true,"MaybeFlag":null,"Letter":"x","Price":12.5,"Shade":"Green","MaybeShade":null,"Uid":null,"MaybeUid":null,"NoDefault":0,"MaybeNoDefault":null,"NoText":null,"Numbers":null,"Declared":null,"DeclaredShade":"Green"}"""
				);

				var required = new NullRequiredNullable() { Number = null, Text = null, Shade = null, Uid = null, Point = null, Part = null, Numbers = null, Items = null, ItemMap = null, Json = null, Declared = 30, Level = null };
				VerifyOutput(NullConverters.NullRequiredNullable.Default, required with { Declared = null }, required, "{}");

				var declared = CrystalJson.Deserialize<NullDeclared>("{}");
				var nulls = declared with
				{
					MaybeNumber = null, MaybeZero = null, MaybeText = null, MaybeFlag = null, MaybeLetter = null, MaybePrice = null, MaybeShade = null, MaybeUid = null, MaybeDate = null, MaybeDelay = null, Link = null,
					MaybeNumbers = null, Names = null, Bytes = null, Any = null, MaybeLevel = null, Literal = null, Code = null, Digits = null, WhenNull = null, WhenDefault = null,
				};
				var output = CrystalJson.Serialize(nulls, CrystalJsonSettings.JsonCompact);
				Assert.That(output, Does.Not.Contain("null"));
				Assert.That(JsonObject.Parse(output), Has.Count.EqualTo(12));
				VerifyOutput(NullConverters.NullDeclared.Default, nulls, declared, output, """{"Numbers":[1,2]}""");

				// a null does not have to be written, even if the document without the member cannot be read
				var presence = new NullPresence();
				Assert.That(CrystalJson.Serialize(presence, CrystalJsonSettings.JsonCompact), Is.EqualTo("""{"Number":0}"""));
				Assert.That(CrystalJson.Serialize(presence, Hide), Is.EqualTo("""{"Number":0}"""));
				Assert.That(NullConverters.NullPresence.ToJsonText(presence, Hide), Is.EqualTo("""{"Number":0}"""));
				Assert.That(NullConverters.NullPresence.Pack(presence, Hide).ToJsonText(CrystalJsonSettings.JsonCompact.WithNullMembers()), Is.EqualTo("""{"Number":0}"""));
			}
		}

		[Test]
		public void Test_A_Value_Is_Only_Omitted_If_A_Missing_Field_Has_The_Same_Value()
		{
			var declared = new NullDeclared()
			{ // the default value of each type, which is not the declared default
				Number = 0, MaybeNumber = 0, MaybeZero = 0, Text = "", MaybeText = "", Flag = false, MaybeFlag = false, Letter = 'a', MaybeLetter = 'a', Price = 0, MaybePrice = 0, Shade = 0, MaybeShade = 0,
				Uid = Guid.Parse("11111111-2222-3333-4444-555555555556"), MaybeUid = Guid.Parse("11111111-2222-3333-4444-555555555556"), Date = default, MaybeDate = new(2024, 1, 3), Instant = default, Delay = default, MaybeDelay = TimeSpan.Zero,
				Link = new("http://example.com/x"), Numbers = [ ], MaybeNumbers = [ ], Names = [ ], Bytes = [ ], Any = "",
				Level = 1, MaybeLevel = 1, Literal = false, Code = 0, Digits = 0, WhenNull = 0, WhenDefault = 0,
			};
			var plain = new NullPlain() { Letter = 'a', MaybeNumber = 0, Text = "", MaybeFlag = false, MaybeShade = 0, Point = default, MaybePoint = default(NullPoint), Json = JsonNumber.Zero, Any = 0, Level = 1, MaybeLevel = 1 };
			var zeros = new NullParameters(0, 0, 0, "", "", false, false, 'a', 0, 0, 0, Guid.Empty, null, 0, 0, "", [ ], 0, 0);
			using (Assert.EnterMultipleScope())
			{
				VerifyOutput(NullConverters.NullDeclared.Default, declared, declared, CrystalJson.Serialize(declared, CrystalJsonSettings.JsonCompact), CrystalJson.Serialize(declared with { MaybeZero = null }, CrystalJsonSettings.JsonCompact));
				VerifyOutput(NullConverters.NullParameters.Default, zeros, zeros, CrystalJson.Serialize(zeros, CrystalJsonSettings.JsonCompact), CrystalJson.Serialize(zeros, Hide));
				VerifyOutput(NullConverters.NullPlain.Default, plain, plain, CrystalJson.Serialize(plain, CrystalJsonSettings.JsonCompact), CrystalJson.Serialize(plain, Hide));
			}
		}

		[Test]
		public void Test_A_Null_Set_Through_A_Proxy_Reads_As_The_Default()
		{
			var proxy = NullConverters.NullDeclared.ToMutable(new JsonObject());
			using (Assert.EnterMultipleScope())
			{
				proxy.MaybeNumber = 1;
				proxy.MaybeText = "x";
				proxy.MaybeShade = NullShade.Blue;
				Assert.That((proxy.MaybeNumber, proxy.MaybeText, proxy.MaybeShade), Is.EqualTo((1, "x", NullShade.Blue)));
				proxy.MaybeNumber = null;
				proxy.MaybeText = null;
				proxy.MaybeShade = null;
				Assert.That((proxy.MaybeNumber, proxy.MaybeText, proxy.MaybeShade), Is.EqualTo((30, "abc", NullShade.Green)));
				Assert.That(proxy.ToValue().MaybeNumber, Is.EqualTo(30));
			}
		}

	}

}
