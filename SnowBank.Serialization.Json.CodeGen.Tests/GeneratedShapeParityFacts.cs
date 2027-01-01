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


namespace SnowBank.Serialization.Json.CodeGen.Tests
{
	using System.Collections.ObjectModel;
	using System.Reflection;
	using System.ComponentModel.DataAnnotations;
	using System.Globalization;
	using System.Net;
	using System.Runtime.Serialization;
	using NodaTime;
	using STJ = System.Text.Json.Serialization;

	#region Types...

	public sealed record ShapePart
	{
		public required string Label { get; init; }

		public int Weight { get; init; }
	}

	public readonly record struct ShapePoint
	{
		public int X { get; init; }

		public int Y { get; init; }
	}

	public enum ShapeColor
	{
		Red,
		Green,
		Blue,
	}

	/// <summary>Type that reads and writes its own format (an array of two numbers)</summary>
#pragma warning disable CJSON0025 // no proxy for this type
	public sealed record ShapeRange(int Begin, int End) : IJsonSerializable, IJsonPackable, IJsonDeserializable<ShapeRange>
	{
		public void JsonSerialize(CrystalJsonWriter writer) => this.JsonPack(writer.Settings, writer.Resolver).JsonSerialize(writer);

		public JsonValue JsonPack(CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver) => JsonArray.Create(this.Begin, this.End);

		public static ShapeRange JsonDeserialize(JsonValue value, ICrystalJsonTypeResolver? resolver = null)
		{
			var items = value.AsArray();
			return new(items.Get<int>(0), items.Get<int>(1));
		}
	}
#pragma warning restore CJSON0025

	public sealed class ShapePartCollection : Collection<ShapePart>;

	/// <summary>One required member per form that the generator reads in a different way</summary>
	public sealed record ShapeRequired
	{
		public required bool Flag { get; init; }
		public required int Count { get; init; }
		public required double Ratio { get; init; }
		public required string Text { get; init; }
		public required string? NullableText { get; init; }
		public required int? NullableCount { get; init; }
		public required Guid Uid { get; init; }
		public required Instant Seen { get; init; }
		public required ShapeColor Color { get; init; }
		public required IPAddress Address { get; init; }
		public required ShapePart Part { get; init; }
		public required ShapePart? NullablePart { get; init; }
		public required ShapePoint Point { get; init; }
		public required ShapeRange Range { get; init; }
		public required string[] Strings { get; init; }
		public required int[] Ints { get; init; }
		public required long[] Longs { get; init; }
		public required double[] Doubles { get; init; }
		public required Guid[] Uids { get; init; }
		public required Uuid128[] LongIds { get; init; }
		public required List<string> StringList { get; init; }
		public required List<int> IntList { get; init; }
		public required List<Guid> UidList { get; init; }
		public required ShapePart[] Parts { get; init; }
		public required List<ShapePart> PartList { get; init; }
		public required ShapePartCollection PartCollection { get; init; }
		public required IReadOnlyList<ShapePart> PartSequence { get; init; }
		public required HashSet<string> StringSet { get; init; }
		public required Dictionary<string, string> TextByName { get; init; }
		public required Dictionary<int, string> TextByIndex { get; init; }
		public required Dictionary<Guid, string> TextByUid { get; init; }
		public required Dictionary<int, string[]> TextsByIndex { get; init; }
		public required IReadOnlyDictionary<string, string[]> ReadOnlyTexts { get; init; }
		public required Dictionary<string, ShapePart> PartByName { get; init; }
		public required Dictionary<int, ShapePart> PartByIndex { get; init; }
		public required Dictionary<string, ShapePart[]> PartsByName { get; init; }
		public required JsonObject Object { get; init; }
		public required JsonArray Array { get; init; }
		public required JsonValue Value { get; init; }
	}

	/// <summary>Hierarchy with integer discriminators, and an abstract type between the root and a leaf</summary>
	[STJ.JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
	[STJ.JsonDerivedType(typeof(ShapeCat), 1)]
	[STJ.JsonDerivedType(typeof(ShapePet), 2)]
	[STJ.JsonDerivedType(typeof(ShapeDog), 3)]
	public abstract record ShapeAnimal
	{
		public string? Name { get; init; }
	}

	public sealed record ShapeCat : ShapeAnimal
	{
		public int Lives { get; init; }
	}

	public abstract record ShapePet : ShapeAnimal
	{
		public string? Owner { get; init; }
	}

	public sealed record ShapeDog : ShapePet
	{
		public bool Barks { get; init; }
	}

	public sealed record ShapeZoo
	{
		public ShapeAnimal? Star { get; init; }

		public ShapePet? Mascot { get; init; }

		public List<ShapeAnimal>? Animals { get; init; }

		public Dictionary<string, ShapeAnimal>? ByName { get; init; }
	}

	/// <summary>Members that are left out because of their accessibility, and members that are included by an attribute</summary>
	public sealed record ShapeAccess
	{
		public const string KIND = "access";

		public static string? Shared { get; set; } = "shared";

		public string? Name { get; set; }

		public string? PrivateGetter { private get; set; }

		[STJ.JsonInclude]
		public string? IncludedPrivateGetter { private get; set; }

		public string? PrivateSetter { get; private set; }

		[STJ.JsonInclude]
		public string? IncludedPrivateSetter { get; private set; }

		private string? PrivateField;

		[STJ.JsonInclude]
		private string? IncludedPrivateField;

		private string? PrivateProperty { get; set; }

		public string? ReadIncluded() => this.IncludedPrivateGetter;

		public string? ReadIncludedField() => this.IncludedPrivateField;

		public string? ReadPrivateField() => this.PrivateField;

		public string? ReadPrivateProperty() => this.PrivateProperty;

		public static ShapeAccess Create() => new() { Name = "a", PrivateGetter = "b", IncludedPrivateGetter = "c", PrivateSetter = "d", IncludedPrivateSetter = "e", PrivateField = "f", IncludedPrivateField = "g", PrivateProperty = "h" };
	}

	/// <summary>A constructor without parameters is used before a constructor that matches the members</summary>
	public sealed record ShapeTwoConstructors
	{
		public ShapeTwoConstructors() { }

		public ShapeTwoConstructors(string? name) { this.Name = name; this.Origin = "parameters"; }

		public string? Name { get; set; }

		[STJ.JsonIgnore]
		public string Origin { get; } = "empty";
	}

	/// <summary>Each condition of <c>[JsonIgnore]</c>, on a reference type, a value type and a nullable value type</summary>
	public sealed record ShapeConditions
	{
		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public string? NeverText { get; init; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public int NeverNumber { get; init; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public int? NeverNullable { get; init; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingNull)]
		public string? NullText { get; init; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingNull)]
		public int? NullNullable { get; init; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingDefault)]
		public string? DefaultText { get; init; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingDefault)]
		public int DefaultNumber { get; init; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingDefault)]
		public int? DefaultNullable { get; init; }
	}

	public record struct ShapeSpot
	{
		public int X { get; set; }
	}

	/// <summary>Members with a declared default value, or with a type that has a default value</summary>
	public sealed record ShapeDeclaredDefaults
	{
		[JsonProperty(DefaultValue = 7)]
		public int Level { get; init; } = 7;

		[JsonProperty(DefaultValue = 7)]
		public long Big { get; init; } = 7;

		[JsonProperty(DefaultValue = 7)]
		public int? Maybe { get; init; } = 7;

		[JsonProperty(DefaultValue = -1)]
		public double Ratio { get; init; } = -1;

		[JsonProperty(DefaultValue = 7)]
		public decimal? Price { get; init; } = 7;

		[JsonProperty(DefaultValue = "none")]
		public string? Label { get; init; } = "none";

		[JsonProperty(DefaultValue = true)]
		public bool Active { get; init; } = true;

		[JsonProperty(DefaultValue = ShapeColor.Green)]
		public ShapeColor Color { get; init; } = ShapeColor.Green;

		[JsonProperty(DefaultValue = ShapeColor.Green, EnumFormat = JsonEnumFormat.Number)]
		public ShapeColor? Code { get; init; } = ShapeColor.Green;

		[JsonProperty(DefaultValue = 7, NumberFormat = JsonNumberFormat.String)]
		public int Digits { get; init; } = 7;

		[JsonProperty(DefaultValue = "none")]
		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingDefault)]
		public string? Condition { get; init; } = "none";

		public int Count { get; init; }

		public byte Small { get; init; }

		public ShapeColor PlainColor { get; init; }

		[JsonProperty(EnumFormat = JsonEnumFormat.Number)]
		public ShapeColor PlainCode { get; init; }

		[JsonProperty(NumberFormat = JsonNumberFormat.String)]
		public long PlainDigits { get; init; }

		[JsonBooleanLiterals("0", "1")]
		public bool Flag { get; init; }

		public ShapeSpot Spot { get; init; }

		public (int, int) Pair { get; init; }

		public TimeSpan Delay { get; init; }

		public Guid Token { get; init; }

		public string? Note { get; init; }

		[JsonProperty(EnumFormat = JsonEnumFormat.Number)]
		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public ShapeColor NeverCode { get; init; }

		[JsonProperty(NumberFormat = JsonNumberFormat.String)]
		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public int? NeverDigits { get; init; }
	}

	/// <summary>Members with a declared default, and no initializer that gives them the same value</summary>
	public sealed record ShapeReadDefaults
	{
		[JsonProperty(DefaultValue = 7)]
		public long Big { get; set; }

		[JsonProperty(DefaultValue = 1.5)]
		public double Ratio { get; set; }

		[JsonProperty(DefaultValue = true)]
		public bool Active { get; set; } = true;

		[JsonProperty(DefaultValue = "none")]
		public string Label { get; set; } = "";

		[JsonProperty(DefaultValue = ShapeColor.Green)]
		public ShapeColor Color { get; init; }

		[JsonProperty(DefaultValue = 7)]
		public int? Maybe { get; set; } = 7;

		[JsonProperty(DefaultValue = "none")]
		public string? Note { get; set; } = "none";

		[JsonProperty(DefaultValue = ShapeColor.Green, EnumFormat = JsonEnumFormat.Number)]
		public ShapeColor? Code { get; init; }

		[JsonProperty(DefaultValue = true)]
		[JsonBooleanLiterals("0", "1")]
		public bool? Flag { get; set; }

		[JsonProperty(DefaultValue = 7)]
		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.WhenWritingDefault)]
		public int? Condition { get; set; }
	}

	/// <summary>The declared default of a member is not the default of the constructor parameter</summary>
	public sealed record ShapeReadParameters(
		[property: JsonProperty(DefaultValue = 7)] int Level = 3,
		[property: JsonProperty(DefaultValue = 7)] int? Maybe = 3,
		[property: JsonProperty(DefaultValue = "none")] string? Label = null
	);

	public sealed record ShapeCamelItem
	{
		public string? FirstName { get; init; }
	}

	/// <summary>A type of the container in each kind of collection, where the naming policy only applies if the generated converter of the item is used</summary>
	public sealed record ShapeCamel
	{
		public ShapeCamelItem? Single { get; init; }

		public ShapeCamelItem[]? Array { get; init; }

		public List<ShapeCamelItem>? List { get; init; }

		public Dictionary<string, ShapeCamelItem>? ByName { get; init; }

		public Dictionary<int, ShapeCamelItem>? ByNumber { get; init; }

		public int lower { get; init; }
	}

	/// <summary>Collection with its own format, which the generated converters do not replace</summary>
	[JsonConvertWith(typeof(Converter))]
	public sealed class ShapeCustomList : List<ShapePart>
	{
		public sealed class Converter : IJsonMemberConverter<ShapeCustomList>
		{
			public JsonValue Pack(ref CrystalJsonPackContext context, ShapeCustomList instance) => JsonString.Return(string.Join("+", instance.Select(x => x.Label)));

			public ShapeCustomList Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver)
			{
				var res = new ShapeCustomList();
				res.AddRange(value.Required<string>().Split('+').Select(x => new ShapePart() { Label = x }));
				return res;
			}
		}
	}

	/// <summary>A type that is only used inside a nested collection</summary>
	public sealed record ShapeHidden
	{
		public string? FirstName { get; init; }
	}

	/// <summary>Collections of generated types, nested or without a dedicated method in the generated converters</summary>
	public sealed record ShapeNested
	{
		public ShapePart[][]? ArrayOfArrays { get; set; }
		public List<ShapePart>[]? ArrayOfLists { get; set; }
		public List<ShapePart[]>? ListOfArrays { get; set; }
		public List<ShapePart?[]?>? ListOfNullableArrays { get; set; }
		public IReadOnlyList<HashSet<ShapePart>>? SequenceOfSets { get; set; }
		public List<Dictionary<string, ShapePart>>? ListOfMaps { get; set; }
		public Dictionary<string, ShapePart[]>? ArrayByName { get; set; }
		public Dictionary<string, List<ShapePart?>?>? ListByName { get; set; }
		public Dictionary<string, Dictionary<int, ShapePart>>? MapByName { get; set; }
		public Dictionary<int, ShapePart[]>? ArrayByNumber { get; set; }
		public Dictionary<int, List<ShapePart>>? ListByNumber { get; set; }
		public Dictionary<Guid, List<ShapePart>>? ListByUid { get; set; }
		public IReadOnlyDictionary<string, IReadOnlyList<ShapePart>>? ReadOnlyByName { get; set; }
		public Dictionary<string, List<ShapeHidden[]>>? ThreeLevels { get; set; }
		public List<ShapePoint[]>? ListOfStructs { get; set; }

		public IList<ShapePart>? AsList { get; set; }
		public ICollection<ShapePart>? AsCollection { get; set; }
		public IEnumerable<ShapePart>? AsEnumerable { get; set; }
		public IReadOnlyList<ShapePart>? AsReadOnlyList { get; set; }
		public ISet<ShapePart>? AsSet { get; set; }
		public Queue<ShapePart>? AsQueue { get; set; }
		public Stack<ShapePart>? AsStack { get; set; }
		public System.Collections.Immutable.ImmutableList<ShapePart>? AsImmutable { get; set; }
		public SortedDictionary<string, ShapePart>? Sorted { get; set; }
		public IReadOnlyDictionary<string, ShapePart>? ReadOnlyMap { get; set; }
		public IDictionary<int, ShapePart>? ByNumber { get; set; }
		public Dictionary<long, ShapePart>? ByLong { get; set; }
		public Dictionary<Guid, ShapePart>? ByUid { get; set; }
	}

	public sealed record ShapeNestedCustom
	{
		public List<ShapeCustomList>? Lists { get; set; }
	}

	/// <summary>Required members, and members that are written when they are null</summary>
	public sealed record ShapeNestedRequired
	{
		public required List<ShapePart[]> Required { get; set; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public ShapePart? AlwaysSingle { get; set; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public ShapePoint? AlwaysPoint { get; set; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public List<ShapePart>? AlwaysList { get; set; }

		[STJ.JsonIgnore(Condition = STJ.JsonIgnoreCondition.Never)]
		public Dictionary<string, ShapePart[]>? AlwaysNested { get; set; }
	}

	/// <summary>Collections of generated types with null items, where the type of the item is annotated as nullable or not</summary>
	public sealed record ShapeNullItems
	{
		public ShapePart[]? Array { get; set; }
		public ShapePart?[]? NullableArray { get; set; }
		public List<ShapePart>? List { get; set; }
		public List<ShapePart?>? NullableList { get; set; }
		public System.Collections.ObjectModel.Collection<ShapePart?>? Collection { get; set; }
		public IReadOnlyList<ShapePart?>? Sequence { get; set; }
		public System.Collections.Immutable.ImmutableList<ShapePart?>? Immutable { get; set; }
		public Dictionary<string, ShapePart>? ByName { get; set; }
		public Dictionary<string, ShapePart?>? NullableByName { get; set; }
		public Dictionary<int, ShapePart?>? ByNumber { get; set; }
		public Dictionary<Guid, ShapePart?>? ByUid { get; set; }
		public List<ShapePart?[]?>? Nested { get; set; }
	}

	public sealed record ShapeNullStructs
	{
		public ShapePoint[]? Array { get; set; }
		public List<ShapePoint>? List { get; set; }
		public Dictionary<string, ShapePoint>? ByName { get; set; }
		public Dictionary<int, ShapePoint>? ByNumber { get; set; }
	}

	/// <summary>A type that is only used as the nullable item of a list</summary>
	public sealed record ShapeOnlyInList
	{
		public string? FirstName { get; init; }
	}

	/// <summary>A type that is only used as the nullable value of a dictionary</summary>
	public sealed record ShapeOnlyInMap
	{
		public string? FirstName { get; init; }
	}

	public sealed record ShapeNullableItems
	{
		public List<ShapeOnlyInList?>? List { get; set; }
		public Dictionary<string, ShapeOnlyInMap?>? ByName { get; set; }
	}

	// the same type is registered twice, and has a single converter
	[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
	[CrystalSerializable(typeof(ShapeNested))]
	[CrystalSerializable(typeof(ShapeNestedRequired))]
	[CrystalSerializable(typeof(ShapeNestedCustom))]
	[CrystalSerializable(typeof(ShapeNullItems))]
	[CrystalSerializable(typeof(ShapeNullStructs))]
	[CrystalSerializable(typeof(ShapeNullableItems))]
	[CrystalSerializable(typeof(ShapeCamel))]
	[CrystalSerializable(typeof(ShapeCamel))]
	public static partial class ShapeCamelConverters;

	/// <summary>One member per scalar type that both paths support, in its plain and nullable forms</summary>
	public sealed record ShapeScalars
	{
		public bool BoolValue { get; init; }
		public char CharValue { get; init; }
		public sbyte SbyteValue { get; init; }
		public byte ByteValue { get; init; }
		public short ShortValue { get; init; }
		public ushort UshortValue { get; init; }
		public int IntValue { get; init; }
		public uint UintValue { get; init; }
		public long LongValue { get; init; }
		public ulong UlongValue { get; init; }
		public float FloatValue { get; init; }
		public double DoubleValue { get; init; }
		public decimal DecimalValue { get; init; }
		public Guid GuidValue { get; init; }
		public Uuid128 Uuid128Value { get; init; }
		public Uuid96 Uuid96Value { get; init; }
		public DateTime DateTimeValue { get; init; }
		public DateTimeOffset DateTimeOffsetValue { get; init; }
		public DateOnly DateOnlyValue { get; init; }
		public TimeSpan TimeSpanValue { get; init; }
		public Instant InstantValue { get; init; }
		public Duration DurationValue { get; init; }
		public ShapeColor ShapeColorValue { get; init; }

		public bool? NullableBoolValue { get; init; }
		public char? NullableCharValue { get; init; }
		public sbyte? NullableSbyteValue { get; init; }
		public byte? NullableByteValue { get; init; }
		public short? NullableShortValue { get; init; }
		public ushort? NullableUshortValue { get; init; }
		public int? NullableIntValue { get; init; }
		public uint? NullableUintValue { get; init; }
		public long? NullableLongValue { get; init; }
		public ulong? NullableUlongValue { get; init; }
		public float? NullableFloatValue { get; init; }
		public double? NullableDoubleValue { get; init; }
		public decimal? NullableDecimalValue { get; init; }
		public Guid? NullableGuidValue { get; init; }
		public Uuid128? NullableUuid128Value { get; init; }
		public Uuid96? NullableUuid96Value { get; init; }
		public DateTime? NullableDateTimeValue { get; init; }
		public DateTimeOffset? NullableDateTimeOffsetValue { get; init; }
		public DateOnly? NullableDateOnlyValue { get; init; }
		public TimeSpan? NullableTimeSpanValue { get; init; }
		public Instant? NullableInstantValue { get; init; }
		public Duration? NullableDurationValue { get; init; }
		public ShapeColor? NullableShapeColorValue { get; init; }
		public string? Text { get; init; }
		public Uri? Address { get; init; }
		public Version? Version { get; init; }
	}

	/// <summary>Same members as <see cref="ShapeRequired"/>, nullable and not required</summary>
	public sealed record ShapeOptional
	{
		public bool? Flag { get; init; }
		public int? Count { get; init; }
		public double? Ratio { get; init; }
		public string? Text { get; init; }
		public Guid? Uid { get; init; }
		public Instant? Seen { get; init; }
		public ShapeColor? Color { get; init; }
		public IPAddress? Address { get; init; }
		public ShapePart? Part { get; init; }
		public ShapePoint? Point { get; init; }
		public ShapeRange? Range { get; init; }
		public string[]? Strings { get; init; }
		public int[]? Ints { get; init; }
		public long[]? Longs { get; init; }
		public double[]? Doubles { get; init; }
		public Guid[]? Uids { get; init; }
		public Uuid128[]? LongIds { get; init; }
		public List<string>? StringList { get; init; }
		public List<int>? IntList { get; init; }
		public List<Guid>? UidList { get; init; }
		public ShapePart[]? Parts { get; init; }
		public List<ShapePart>? PartList { get; init; }
		public ShapePartCollection? PartCollection { get; init; }
		public IReadOnlyList<ShapePart>? PartSequence { get; init; }
		public HashSet<string>? StringSet { get; init; }
		public Dictionary<string, string>? TextByName { get; init; }
		public Dictionary<int, string>? TextByIndex { get; init; }
		public Dictionary<Guid, string>? TextByUid { get; init; }
		public Dictionary<int, string[]>? TextsByIndex { get; init; }
		public IReadOnlyDictionary<string, string[]>? ReadOnlyTexts { get; init; }
		public Dictionary<string, ShapePart>? PartByName { get; init; }
		public Dictionary<int, ShapePart>? PartByIndex { get; init; }
		public Dictionary<string, ShapePart[]>? PartsByName { get; init; }
		public JsonObject? Object { get; init; }
		public JsonArray? Array { get; init; }
		public JsonValue? Value { get; init; }
	}

	/// <summary>Struct with a required member, a member behind an accessor, and callbacks</summary>
	public record struct ShapeStruct
	{
		public ShapeStruct() { }

		public required string Name { get; set; }

		public int Level { get; set; }

		public ShapePart? Part { get; set; }

		[STJ.JsonInclude]
		private int Secret { get; set; }

		[STJ.JsonInclude]
		public int HalfOpen { get; private set; }

		[STJ.JsonIgnore]
		public string Trace { get; private set; } = "";

		public static ShapeStruct Create(string name, int level, int secret, int halfOpen, ShapePart? part) => new() { Name = name, Level = level, Secret = secret, HalfOpen = halfOpen, Part = part };

		[OnDeserialized]
		private void AfterRead() => this.Trace += "read;";
	}

	/// <summary>Struct with a private member, and a callback before and after the members are read</summary>
	public struct ShapeMutableStruct
	{
		public int Level { get; set; }

		[STJ.JsonInclude]
		private string? Secret { get; set; }

		[STJ.JsonIgnore]
		public string? Trace { get; private set; }

		public static ShapeMutableStruct Create(int level, string? secret) => new() { Level = level, Secret = secret };

		public readonly string? GetSecret() => this.Secret;

		[OnDeserializing]
		private void BeforeRead() => this.Trace = $"before:{this.Level};";

		[OnDeserialized]
		private void AfterRead() => this.Trace += $"after:{this.Level}";
	}

	/// <summary>Members whose getter, or both accessors, are private</summary>
	public sealed class ShapePrivateAccessors
	{
		[STJ.JsonInclude]
		public string? WriteOnlyForOthers { private get; set; }

		[STJ.JsonInclude]
		private int Hidden { get; set; }

		[STJ.JsonInclude]
		private string? HiddenField;

		public string? GetHiddenField() => this.HiddenField;

		public int Visible { get; set; }

		public static ShapePrivateAccessors Create(string? text, int hidden, string? field, int visible) => new() { WriteOnlyForOthers = text, Hidden = hidden, HiddenField = field, Visible = visible };
	}

	/// <summary>Constructor parameters with a default value of each kind of literal</summary>
	public sealed record ShapeDefaults(
		string Name,
		string Text = "a\"b",
		bool Flag = true,
		char Letter = 'x',
		int Count = -3,
		long Big = 4_000_000_000L,
		float Ratio = 0.5f,
		double Precise = 1e100,
		decimal Price = 1.5m,
		ShapeColor Color = ShapeColor.Blue,
		int? Maybe = 5,
		ShapeColor? MaybeColor = ShapeColor.Green,
		string? None = null
	);

	/// <summary>The identifier is not the first member that is declared</summary>
	public sealed record ShapeIdLast
	{
		public string? Name { get; init; }

		public int Level { get; init; }

		public string? Id { get; init; }
	}

	/// <summary>Members that can be changed, with a key, a declared default, and custom boolean literals</summary>
	public sealed record ShapeEditable
	{
		[Key]
		public string Id { get; set; } = "";

		[JsonProperty(DefaultValue = 7)]
		public int Level { get; set; } = 7;

		[JsonProperty(DefaultValue = "none")]
		public string Label { get; set; } = "none";

		[JsonBooleanLiterals("0", "1")]
		public bool Flag { get; set; }

		public string? Note { get; set; }

		public long Big { get; set; }

		public bool Active { get; set; }

		public int? Maybe { get; set; }

		public Guid Token { get; set; }

		public DateTime Date { get; set; }

		public DateTimeOffset Instant { get; set; }

		public ShapeColor Color { get; set; }

		public List<int> Numbers { get; set; } = [ ];

		public ShapePart? Part { get; set; }
	}

	/// <summary>Member that must be present in the document</summary>
	[DataContract]
	public sealed record ShapeContract
	{
		[DataMember(IsRequired = true)]
		public string? Needed { get; set; }

		[DataMember]
		public string? Optional { get; set; }
	}

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(ShapeScalars))]
	[CrystalSerializable(typeof(ShapeNested))]
	[CrystalSerializable(typeof(ShapeNullItems))]
	[CrystalSerializable(typeof(ShapeNestedRequired))]
	[CrystalSerializable(typeof(ShapeAnimal))]
	[CrystalSerializable(typeof(ShapeZoo))]
	[CrystalSerializable(typeof(ShapeAccess))]
	[CrystalSerializable(typeof(ShapeTwoConstructors))]
	[CrystalSerializable(typeof(ShapeConditions))]
	[CrystalSerializable(typeof(ShapeDeclaredDefaults))]
	[CrystalSerializable(typeof(ShapeReadDefaults))]
	[CrystalSerializable(typeof(ShapeReadParameters))]
	[CrystalSerializable(typeof(ShapeRequired))]
	[CrystalSerializable(typeof(ShapeOptional))]
	[CrystalSerializable(typeof(ShapeStruct))]
	[CrystalSerializable(typeof(ShapeMutableStruct))]
	[CrystalSerializable(typeof(ShapePrivateAccessors))]
	[CrystalSerializable(typeof(ShapeDefaults))]
	[CrystalSerializable(typeof(ShapeIdLast))]
	[CrystalSerializable(typeof(ShapeEditable))]
	[CrystalSerializable(typeof(ShapeContract))]
	public static partial class ShapeConverters
	{
		// generated code goes here!
	}

	#endregion

	/// <summary>Compares the generated converters with the reflection path, on every form of member that the generator reads or writes in a different way</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	public sealed class GeneratedShapeParityFacts : SimpleTest
	{

		private static ShapePart MakePart(string label) => new() { Label = label, Weight = label.Length };

		private static ShapeRequired MakeRequired() => new()
		{
			Flag = true, Count = 42, Ratio = 1.5, Text = "hello", NullableText = "world", NullableCount = 7,
			Uid = Guid.Parse("b6a16abe-e30c-4198-8358-5f0d8fd9c283"), Seen = Instant.FromUtc(2024, 10, 12, 17, 37, 42), Color = ShapeColor.Green, Address = IPAddress.Parse("192.168.1.2"),
			Part = MakePart("one"), NullablePart = MakePart("three"), Point = new() { X = 1, Y = 2 }, Range = new(10, 20),
			Strings = [ "a", "b" ], Ints = [ 1, 2 ], Longs = [ 3, 4 ], Doubles = [ 0.5, 1.5 ], Uids = [ Guid.Parse("781b6235-f401-41a8-8d18-7a5b51e0465f") ],
			LongIds = [ Uuid128.Parse("e0ec5a2a-4d3b-4a4f-9d6b-7b4a0a3a6f0e") ], StringList = [ "c" ], IntList = [ 5 ], UidList = [ Guid.Parse("f512fdd2-c306-4158-9a0a-31d4c0c70f40") ],
			Parts = [ MakePart("x"), MakePart("yy") ], PartList = [ MakePart("zzz") ], PartCollection = [ MakePart("w") ], PartSequence = [ MakePart("v") ], StringSet = [ "s" ],
			TextByName = new() { ["k"] = "v" }, TextByIndex = new() { [1] = "v" }, TextByUid = new() { [Guid.Parse("781b6235-f401-41a8-8d18-7a5b51e0465f")] = "v" },
			TextsByIndex = new() { [2] = [ "v" ] }, ReadOnlyTexts = new Dictionary<string, string[]>() { ["k"] = [ "v" ] },
			 PartByName = new() { ["p"] = MakePart("p") }, PartByIndex = new() { [12] = MakePart("q") }, PartsByName = new() { ["r"] = [ MakePart("r") ] },
			Object = JsonObject.Create("foo", 1), Array = JsonArray.Create(1, 2), Value = JsonString.Return("any"),
		};

		/// <summary>Reads a document, and returns the outcome in a form that can be compared: the name of the exception, or the document written from the result</summary>
		private static string Read<T>(Func<T> read)
		{
			try
			{
				return CrystalJson.Serialize(read(), CrystalJsonSettings.JsonCompact.WithNullMembers());
			}
			catch (Exception e)
			{
				return e.GetType().Name;
			}
		}

		/// <summary>Checks that both paths write the same document, and that they read it the same way with each of its members left out, or set to null</summary>
		private static void VerifyParity<T>(IJsonConverter<T> converter, T value, bool withNulls = true)
			where T : notnull
		{
			var expected = JsonObject.Parse(CrystalJson.Serialize(value, CrystalJsonSettings.JsonCompact));
			Log($"{typeof(T).Name}: {expected:C}");

			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonValue.Parse(CrystalJson.Serialize(value, converter, CrystalJsonSettings.JsonCompact)), IsJson.EqualTo(expected), "text");
				Assert.That(converter.Pack(value), IsJson.EqualTo(expected), "Pack");
				Assert.That(Read(() => converter.Unpack(expected, null)), Is.EqualTo(Read(() => value)), "Unpack");

				foreach (var name in expected.Keys)
				{
					var without = expected.Copy(); without.Remove(name);
					Assert.That(Read(() => converter.Unpack(without, null)), Is.EqualTo(Read(() => CrystalJson.Deserialize<T>(without.ToJsonText()))), $"without {name}");

					if (!withNulls) continue;
					var withNull = expected.Copy(); withNull[name] = JsonNull.Null;
					Assert.That(Read(() => converter.Unpack(withNull, null)), Is.EqualTo(Read(() => CrystalJson.Deserialize<T>(withNull.ToJsonText()))), $"null {name}");
				}
			}
		}

		private static ShapeScalars MakeScalars() => new()
		{
			BoolValue = true, NullableBoolValue = true,
			CharValue = 'z', NullableCharValue = 'z',
			SbyteValue = -8, NullableSbyteValue = -8,
			ByteValue = 200, NullableByteValue = 200,
			ShortValue = -1600, NullableShortValue = -1600,
			UshortValue = 60000, NullableUshortValue = 60000,
			IntValue = -32, NullableIntValue = -32,
			UintValue = 4_000_000_000, NullableUintValue = 4_000_000_000,
			LongValue = -5_000_000_000, NullableLongValue = -5_000_000_000,
			UlongValue = 18_000_000_000_000_000_000, NullableUlongValue = 18_000_000_000_000_000_000,
			FloatValue = 1.5f, NullableFloatValue = 1.5f,
			DoubleValue = -2.5e100, NullableDoubleValue = -2.5e100,
			DecimalValue = 12.50m, NullableDecimalValue = 12.50m,
			GuidValue = Guid.Parse("781b6235-f401-41a8-8d18-7a5b51e0465f"), NullableGuidValue = Guid.Parse("781b6235-f401-41a8-8d18-7a5b51e0465f"),
			Uuid128Value = Uuid128.Parse("e0ec5a2a-4d3b-4a4f-9d6b-7b4a0a3a6f0e"), NullableUuid128Value = Uuid128.Parse("e0ec5a2a-4d3b-4a4f-9d6b-7b4a0a3a6f0e"),
			Uuid96Value = Uuid96.MaxValue, NullableUuid96Value = Uuid96.MaxValue,
			DateTimeValue = new(2024, 10, 12, 17, 37, 42, DateTimeKind.Utc), NullableDateTimeValue = new(2024, 10, 12, 17, 37, 42, DateTimeKind.Utc),
			DateTimeOffsetValue = new(2024, 10, 12, 17, 37, 42, TimeSpan.FromHours(2)), NullableDateTimeOffsetValue = new(2024, 10, 12, 17, 37, 42, TimeSpan.FromHours(2)),
			DateOnlyValue = new(2024, 10, 12), NullableDateOnlyValue = new(2024, 10, 12),
			TimeSpanValue = TimeSpan.FromSeconds(12.5), NullableTimeSpanValue = TimeSpan.FromSeconds(12.5),
			InstantValue = Instant.FromUtc(2024, 10, 12, 17, 37, 42), NullableInstantValue = Instant.FromUtc(2024, 10, 12, 17, 37, 42),
			DurationValue = Duration.FromSeconds(90), NullableDurationValue = Duration.FromSeconds(90),
			ShapeColorValue = ShapeColor.Blue, NullableShapeColorValue = ShapeColor.Blue,
			Text = "hello", Address = new("https://example.org/foo"), Version = new(1, 2, 3),
		};

		[Test]
		public void Test_Scalar_Members()
		{
			VerifyParity(ShapeConverters.ShapeScalars.Default, MakeScalars());
			// the NUL character is null in the text, and a string in the DOM
			VerifyParity(ShapeConverters.ShapeScalars.Default, new ShapeScalars() { CharValue = 'a' });
		}

		/// <summary>Reads every member through both proxies, then copies every member into an empty document through the setters</summary>
		private static void VerifyProxies(IJsonReadOnlyProxy readOnly, IJsonWritableProxy writable, IJsonWritableProxy target, JsonObject expected)
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var name in expected.Keys)
				{
					var value = readOnly.GetType().GetProperty(name)!.GetValue(readOnly);
					Assert.That(JsonValue.FromValue(value), IsJson.EqualTo(expected[name]), $"read-only {name}");

					var property = writable.GetType().GetProperty(name)!;
					value = property.GetValue(writable);
					Assert.That(JsonValue.FromValue(value), IsJson.EqualTo(expected[name]), $"writable {name}");

					property.SetValue(target, value);
					Assert.That(target.ToJsonValue()[name], IsJson.EqualTo(expected[name]), $"JSON written by the setter of {name}");
				}
				Assert.That(target.ToJsonValue(), IsJson.EqualTo(expected));
			}
		}

		[Test]
		public void Test_Scalar_Members_Through_The_Proxies()
		{
			var value = MakeScalars();
			var expected = JsonObject.Parse(CrystalJson.Serialize(value));
			VerifyProxies(ShapeConverters.ShapeScalars.ToReadOnly(value), ShapeConverters.ShapeScalars.ToMutable(value), ShapeConverters.ShapeScalars.ToMutable(new JsonObject()), expected);
		}

		[Test]
		public void Test_Required_Members_Through_The_Proxies()
		{
			var value = MakeRequired();
			var expected = JsonObject.Parse(CrystalJson.Serialize(value));
			VerifyProxies(ShapeConverters.ShapeRequired.ToReadOnly(value), ShapeConverters.ShapeRequired.ToMutable(value), ShapeConverters.ShapeRequired.ToMutable(new JsonObject()), expected);
		}

		[Test]
		public void Test_Optional_Members_Through_The_Proxies()
		{
			// same members, without the nullable twins
			var expected = JsonObject.Parse(CrystalJson.Serialize(MakeRequired()));
			foreach (var name in (string[]) [ "NullableText", "NullableCount", "NullablePart" ]) expected.Remove(name);
			VerifyProxies(ShapeConverters.ShapeOptional.ToReadOnly(expected), ShapeConverters.ShapeOptional.ToMutable(expected.Copy()), ShapeConverters.ShapeOptional.ToMutable(new JsonObject()), expected);

			// a member that is not in the document reads as null, or as a proxy of a missing value
			var empty = ShapeConverters.ShapeOptional.ToReadOnly(JsonObject.ReadOnly.Empty);
			var emptyWritable = ShapeConverters.ShapeOptional.ToMutable(new JsonObject());
			using (Assert.EnterMultipleScope())
			{
				foreach (var property in typeof(ShapeOptional).GetProperties())
				{
					Assert.That(JsonValue.FromValue(empty.GetType().GetProperty(property.Name)!.GetValue(empty)).IsNullOrMissing(), Is.True, $"read-only {property.Name}");
					Assert.That(JsonValue.FromValue(emptyWritable.GetType().GetProperty(property.Name)!.GetValue(emptyWritable)).IsNullOrMissing(), Is.True, $"writable {property.Name}");
				}
			}
		}


		[Test]
		public void Test_Required_Members() => VerifyParity(ShapeConverters.ShapeRequired.Default, MakeRequired());

		[Test]
		public void Test_Required_Member_Missing_From_The_Document_Throws()
		{
			// only the non-nullable members: a missing nullable member reads as null
			var json = ShapeConverters.ShapeRequired.Pack(MakeRequired()).AsObject();
			Assert.That(json, Has.Count.EqualTo(typeof(ShapeRequired).GetProperties().Length));
			using (Assert.EnterMultipleScope())
			{
				foreach (var name in json.Keys)
				{
					var without = json.Copy(); without.Remove(name);
					Assert.That(() => ShapeConverters.ShapeRequired.Unpack(without), name.StartsWith("Nullable") ? Throws.Nothing : Throws.InstanceOf<JsonBindingException>().With.Message.Contains(name), name);
				}
			}
		}

		[Test]
		public void Test_Optional_Members()
		{
			var all = MakeRequired();
			VerifyParity(ShapeConverters.ShapeOptional.Default, new ShapeOptional()
			{
				Flag = all.Flag, Count = all.Count, Ratio = all.Ratio, Text = all.Text, Uid = all.Uid, Seen = all.Seen, Color = all.Color, Address = all.Address, Part = all.Part, Point = all.Point, Range = all.Range,
				Strings = all.Strings, Ints = all.Ints, Longs = all.Longs, Doubles = all.Doubles, Uids = all.Uids, LongIds = all.LongIds, StringList = all.StringList, IntList = all.IntList, UidList = all.UidList,
				Parts = all.Parts, PartList = all.PartList, PartCollection = all.PartCollection, PartSequence = all.PartSequence, StringSet = all.StringSet,
				TextByName = all.TextByName, TextByIndex = all.TextByIndex, TextByUid = all.TextByUid, TextsByIndex = all.TextsByIndex, ReadOnlyTexts = all.ReadOnlyTexts, PartByName = all.PartByName, PartByIndex = all.PartByIndex, PartsByName = all.PartsByName, Object = all.Object, Array = all.Array, Value = all.Value,
			});
			VerifyParity(ShapeConverters.ShapeOptional.Default, new ShapeOptional());
		}

		[Test]
		public void Test_Struct_With_Private_Members_And_Callbacks()
		{
			VerifyParity(ShapeConverters.ShapeStruct.Default, ShapeStruct.Create("foo", 1, 2, 3, MakePart("bar")));
			VerifyParity(ShapeConverters.ShapeMutableStruct.Default, ShapeMutableStruct.Create(4, "hush"));

			var decoded = ShapeConverters.ShapeStruct.Deserialize("""{ "Name": "foo", "Level": 1, "Secret": 2, "HalfOpen": 3 }""");
			Assert.That(decoded.Trace, Is.EqualTo("read;"), "the callback runs on the instance that is returned, not on a copy");

			var mutable = ShapeConverters.ShapeMutableStruct.Deserialize("""{ "Level": 4, "Secret": "hush" }""");
			Assert.That(mutable.Trace, Is.EqualTo("before:0;after:4"));
			Assert.That(mutable.GetSecret(), Is.EqualTo("hush"));
		}

		[Test]
		public void Test_Private_Accessors() => VerifyParity(ShapeConverters.ShapePrivateAccessors.Default, ShapePrivateAccessors.Create("a", 1, "b", 2));

		[Test]
		public void Test_Constructor_Parameters_With_A_Default_Value()
		{
			var expected = new ShapeDefaults("foo");
			Assert.That(ShapeConverters.ShapeDefaults.Deserialize("""{ "Name": "foo" }"""), Is.EqualTo(expected));
			Assert.That(CrystalJson.Deserialize<ShapeDefaults>("""{ "Name": "foo" }"""), Is.EqualTo(expected));

			VerifyParity(ShapeConverters.ShapeDefaults.Default, new ShapeDefaults("bar", "t", true, 'z', 1, 2, 3, 4, 5, ShapeColor.Green, 6, ShapeColor.Blue, "some"));
		}

		[Test]
		public void Test_Polymorphic_Types_With_Integer_Discriminators()
		{
			var cat = new ShapeCat() { Name = "Felix", Lives = 9 };
			var dog = new ShapeDog() { Name = "Rex", Owner = "Bob", Barks = true };

			VerifyParity<ShapeAnimal>(ShapeConverters.ShapeAnimal.Default, cat);
			VerifyParity<ShapeAnimal>(ShapeConverters.ShapeAnimal.Default, dog);
			VerifyParity(ShapeConverters.ShapeCat.Default, cat);
			VerifyParity(ShapeConverters.ShapeDog.Default, dog);
			Assert.That(ShapeConverters.ShapeAnimal.ToJsonText(dog, CrystalJsonSettings.JsonCompact), Does.StartWith("{\"kind\":3,"));

			var zoo = new ShapeZoo() { Star = cat, Mascot = dog, Animals = [ dog, cat ], ByName = new() { ["f"] = cat } };
			VerifyParity(ShapeConverters.ShapeZoo.Default, zoo);
			var decoded = ShapeConverters.ShapeZoo.Unpack(ShapeConverters.ShapeZoo.Pack(zoo));
			Assert.That(decoded.Animals, Is.EqualTo(new ShapeAnimal[] { dog, cat }), "each item has its own type");
		}

		[Test]
		public void Test_Accessibility_Of_Members()
		{
			var value = ShapeAccess.Create();
			var expected = JsonObject.Create([ ("Name", "a"), ("IncludedPrivateGetter", "c"), ("PrivateSetter", "d"), ("IncludedPrivateSetter", "e"), ("IncludedPrivateField", "g") ]);

			Assert.That(JsonValue.FromValue(value), Is.EqualTo(expected), "reflection");
			Assert.That(ShapeConverters.ShapeAccess.Pack(value), Is.EqualTo(expected), "Pack");
			Assert.That(JsonValue.Parse(ShapeConverters.ShapeAccess.ToJsonText(value)), Is.EqualTo(expected), "Serialize");

			var reflected = expected.Required<ShapeAccess>();
			var decoded = ShapeConverters.ShapeAccess.Unpack(expected);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(decoded, Is.EqualTo(reflected));
				Assert.That(decoded.ReadIncluded(), Is.EqualTo("c"));
				Assert.That(decoded.IncludedPrivateSetter, Is.EqualTo("e"));
				Assert.That(decoded.ReadIncludedField(), Is.EqualTo("g"));
				Assert.That(decoded.ReadPrivateField(), Is.Null);
				Assert.That(decoded.ReadPrivateProperty(), Is.Null);
			}
		}

		[Test]
		public void Test_The_Constructor_Without_Parameters_Comes_First()
		{
			var expected = new ShapeTwoConstructors() { Name = "a" };
			var document = JsonObject.Create([ ("Name", "a") ]);
			Assert.That(document.Required<ShapeTwoConstructors>(), Is.EqualTo(expected), "reflection");
			Assert.That(ShapeConverters.ShapeTwoConstructors.Unpack(document), Is.EqualTo(expected), "generated");
		}

		[Test]
		public void Test_The_Definition_Of_Each_Type_Matches_The_Reflection_Path()
		{
			var resolver = ShapeConverters.GetResolver();
			// each generated scope has the name of its type
			var types = typeof(ShapeConverters).GetNestedTypes().Select(static t => typeof(ShapeConverters).Assembly.GetType($"{typeof(ShapeConverters).Namespace}.{t.Name}")).OfType<Type>().Where(t => resolver.TryGetConverterFor(t, out _)).ToArray();
			Assert.That(types, Does.Contain(typeof(ShapeScalars)).And.Contain(typeof(ShapeRequired)));

			using (Assert.EnterMultipleScope())
			{
				foreach (var type in types)
				{
					Assert.That(resolver.TryResolveTypeDefinition(type, out var generated), Is.True, type.Name);
					Assert.That(CrystalJson.DefaultResolver.TryResolveTypeDefinition(type, out var reflected), Is.True, type.Name);

					Assert.That(generated!.Type, Is.EqualTo(type), type.Name);
					Assert.That(generated.TypeDiscriminatorProperty?.Value, Is.EqualTo(reflected!.TypeDiscriminatorProperty?.Value), $"discriminator property of {type.Name}");
					Assert.That(generated.TypeDiscriminatorValue, Is.EqualTo(reflected.TypeDiscriminatorValue), $"discriminator value of {type.Name}");
					Assert.That(generated.DerivedTypeMap?.Select(static kv => $"{kv.Key}:{kv.Value.Name}"), reflected.DerivedTypeMap is null ? Is.Null : Is.EquivalentTo(reflected.DerivedTypeMap.Select(static kv => $"{kv.Key}:{kv.Value.Name}")), $"derived types of {type.Name}");

					Assert.That(generated.Members.Select(static m => m.Name), Is.EquivalentTo(reflected.Members.Select(static m => m.Name)), type.Name);
					foreach (var actual in generated.Members)
					{
						var expected = reflected.Members.FirstOrDefault(m => m.Name == actual.Name);
						if (expected is null) continue;
						var name = $"{type.Name}.{actual.Name}";
						Assert.That(actual.Type, Is.EqualTo(expected.Type), name);
						Assert.That(actual.OriginalName, Is.EqualTo(expected.OriginalName), name);
						Assert.That(actual.EncodedName.Value, Is.EqualTo(expected.EncodedName.Value), name);
						Assert.That(actual.NullableOfType, Is.EqualTo(expected.NullableOfType), name);
						// the default value of a constructor parameter is the default value of the generated member
						var defaultValue = expected.DefaultValue;
						var defaultFlag = expected.Flags & CrystalJsonMemberFlags.NonZeroDefault;
						if (defaultFlag == 0 && GetParameterDefaultValue(type, expected.OriginalName) is { } parameterDefault)
						{
							defaultValue = expected.NullableOfType is { IsEnum: true } enumType ? Enum.ToObject(enumType, parameterDefault) : parameterDefault;
							defaultFlag = CrystalJsonMemberFlags.NonZeroDefault;
						}
						Assert.That(actual.DefaultValue, Is.EqualTo(defaultValue), name);
						// the generated converter calls the constructor itself, and does not need to flag its members
						const CrystalJsonMemberFlags IGNORED = CrystalJsonMemberFlags.SourceGenerated | CrystalJsonMemberFlags.ConstructorBound;
						Assert.That(actual.Flags & ~IGNORED, Is.EqualTo((expected.Flags & ~IGNORED) | defaultFlag), name);
						Assert.That(actual.Setter is null, Is.EqualTo(actual.IsReadOnly || actual.IsInitOnly), $"setter of {name}");
					}
				}
			}

			static object? GetParameterDefaultValue(Type type, string name)
			{
				if (type.IsValueType || type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) is not null) return null;
				var parameter = type.GetConstructors().SelectMany(static c => c.GetParameters()).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
				return parameter is { HasDefaultValue: true } ? parameter.DefaultValue : null;
			}
		}

		[Test]
		public void Test_The_Accessors_Of_A_Definition_Match_The_Reflection_Path()
		{
			var resolver = ShapeConverters.GetResolver();
			Assert.That(resolver.TryResolveTypeDefinition<ShapeEditable>(out var generated), Is.True);
			Assert.That(CrystalJson.DefaultResolver.TryResolveTypeDefinition<ShapeEditable>(out var reflected), Is.True);

			var source = new ShapeEditable()
			{
				Id = "a", Level = 3, Label = "b", Flag = true, Note = "c", Big = 4_000_000_000L, Active = true, Maybe = 5,
				Token = Guid.Parse("6ae8a5b5-0d7c-4b7d-8a57-0d0f7d6b2c11"), Date = new(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc), Instant = new(2024, 2, 3, 4, 5, 6, TimeSpan.FromHours(2)),
				Color = ShapeColor.Blue, Numbers = [ 1, 2 ], Part = MakePart("d"),
			};
			var json = (JsonObject) JsonValue.FromValue(source);

			var target = new ShapeEditable();
			var filled = new ShapeEditable();
			using (Assert.EnterMultipleScope())
			{
				foreach (var actual in generated!.Members)
				{
					var expected = reflected!.Members.Single(m => m.Name == actual.Name);
					Assert.That(actual.Getter(source), Is.EqualTo(expected.Getter(source)), $"getter of {actual.Name}");

					if (actual.Name != nameof(ShapeEditable.Flag))
					{ // the custom literals are read by the converter of the member
						Assert.That(actual.Binder(json[actual.Name], actual.Type, CrystalJson.DefaultResolver), Is.EqualTo(expected.Binder(json[actual.Name], expected.Type, CrystalJson.DefaultResolver)), $"binder of {actual.Name}");
					}

					actual.Setter!(filled, actual.Getter(source));

					// a null value gives the default of the member
					actual.Setter(target, actual.Getter(source));
					actual.Setter(target, null);
				}

				Assert.That(filled with { Numbers = source.Numbers }, Is.EqualTo(source));
				Assert.That(filled.Numbers, Is.EqualTo(source.Numbers));
				Assert.That(target with { Numbers = source.Numbers }, Is.EqualTo(new ShapeEditable() { Numbers = source.Numbers }));
				Assert.That(target.Numbers, Is.Empty);
			}
		}

		[Test]
		public void Test_Custom_Boolean_Literals_Are_Written_For_Both_Values()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var (flag, literal) in new[] { (false, "0"), (true, "1") })
				{
					var value = new ShapeEditable() { Flag = flag };
					Assert.That(ShapeConverters.ShapeEditable.Pack(value)["Flag"], Is.EqualTo(JsonString.Return(literal)));
					Assert.That(JsonValue.Parse(ShapeConverters.ShapeEditable.ToJsonText(value))["Flag"], Is.EqualTo(JsonString.Return(literal)));
					Assert.That(JsonValue.FromValue(value)["Flag"], Is.EqualTo(JsonString.Return(literal)));
				}
			}
		}

		[Test]
		public void Test_Conditions_On_Members()
		{
			foreach (var settings in new[] { CrystalJsonSettings.JsonCompact, CrystalJsonSettings.JsonCompact.WithNullMembers(), CrystalJsonSettings.JsonCompact.WithoutDefaultValues() })
			{
				var empty = new ShapeConditions();
				Assert.That(ShapeConverters.ShapeConditions.ToJsonText(empty, settings), Is.EqualTo("""{"NeverText":null,"NeverNumber":0,"NeverNullable":null}"""), $"{settings}");
				Assert.That(CrystalJson.Serialize(empty, settings), Is.EqualTo("""{"NeverText":null,"NeverNumber":0,"NeverNullable":null}"""), $"{settings}");
				Assert.That(ShapeConverters.ShapeConditions.Pack(empty, settings).ToJsonText(CrystalJsonSettings.JsonCompact.WithNullMembers()), Is.EqualTo("""{"NeverText":null,"NeverNumber":0,"NeverNullable":null}"""), $"{settings}");
			}

			// the runtime writes the items of a list from the definition of the type
			foreach (var settings in new[] { CrystalJsonSettings.JsonCompact, CrystalJsonSettings.JsonCompact.WithNullMembers() })
			{
				var list = new List<ShapeConditions>() { new() };
				Assert.That(CrystalJson.Serialize(list, settings, ShapeConverters.GetResolver()), Is.EqualTo("""[{"NeverText":null,"NeverNumber":0,"NeverNullable":null}]"""), $"{settings}");
			}

			VerifyParity(ShapeConverters.ShapeConditions.Default, new ShapeConditions() { NeverText = "a", NeverNumber = 1, NeverNullable = 0, NullText = "b", NullNullable = 0, DefaultText = "", DefaultNumber = 2, DefaultNullable = 0 });
		}

		[Test]
		public void Test_Default_Values_Are_Omitted_Without_Default_Values()
		{
			var defaults = new ShapeDeclaredDefaults();
			// the default value of each type, which is not the declared default of the first members
			var zeros = new ShapeDeclaredDefaults() { Level = 0, Big = 0, Maybe = null, Ratio = 0, Price = null, Label = null, Active = false, Color = ShapeColor.Red, Code = null, Digits = 0, Condition = null };
			var others = new ShapeDeclaredDefaults()
			{
				Level = 1, Big = 1, Maybe = 0, Ratio = 1, Price = 0, Label = "", Active = false, Color = ShapeColor.Blue, Code = ShapeColor.Red, Digits = 1, Condition = "",
				Count = 1, Small = 1, PlainColor = ShapeColor.Blue, PlainCode = ShapeColor.Blue, PlainDigits = 1, Flag = true, Spot = new() { X = 1 }, Pair = (1, 0), Delay = TimeSpan.FromSeconds(1),
				Token = Guid.Parse("781b6235-f401-41a8-8d18-7a5b51e0465f"), Note = "", NeverCode = ShapeColor.Blue, NeverDigits = 1,
			};

			using (Assert.EnterMultipleScope())
			{
				var hide = CrystalJsonSettings.JsonCompact.WithoutDefaultValues();
				Verify(defaults, hide, """{"NeverCode":0,"NeverDigits":null}""");
				Verify(zeros, hide, """{"Level":0,"Big":0,"Ratio":0,"Active":false,"Color":"Red","Digits":"0","NeverCode":0,"NeverDigits":null}""");
				Verify(others, hide, """{"Level":1,"Big":1,"Maybe":0,"Ratio":1,"Price":0,"Label":"","Active":false,"Color":"Blue","Code":0,"Digits":"1","Condition":"","Count":1,"Small":1,"PlainColor":"Blue","PlainCode":2,"PlainDigits":"1","Flag":"1","Spot":{"X":1},"Pair":[1,0],"Delay":1,"Token":"781b6235-f401-41a8-8d18-7a5b51e0465f","Note":"","NeverCode":2,"NeverDigits":"1"}""");
				Verify(defaults, hide.WithNullMembers(), """{"NeverCode":0,"NeverDigits":null}""");

				Verify(defaults, CrystalJsonSettings.JsonCompact, """{"Level":7,"Big":7,"Maybe":7,"Ratio":-1,"Price":7,"Label":"none","Active":true,"Color":"Green","Code":1,"Digits":"7","Count":0,"Small":0,"PlainColor":"Red","PlainCode":0,"PlainDigits":"0","Flag":"0","Spot":{"X":0},"Pair":[0,0],"Delay":0,"Token":null,"NeverCode":0,"NeverDigits":null}""");
				Verify(zeros, CrystalJsonSettings.JsonCompact, """{"Level":0,"Big":0,"Ratio":0,"Active":false,"Color":"Red","Digits":"0","Count":0,"Small":0,"PlainColor":"Red","PlainCode":0,"PlainDigits":"0","Flag":"0","Spot":{"X":0},"Pair":[0,0],"Delay":0,"Token":null,"NeverCode":0,"NeverDigits":null}""");
			}

			static void Verify(ShapeDeclaredDefaults value, CrystalJsonSettings settings, string expected)
			{
				var dom = CrystalJsonSettings.JsonCompact.WithNullMembers();
				Assert.That(CrystalJson.Serialize(value, settings), Is.EqualTo(expected), $"runtime text, {settings}");
				Assert.That(JsonValue.FromValue(value, settings).ToJsonText(dom), Is.EqualTo(expected), $"runtime DOM, {settings}");
				Assert.That(ShapeConverters.ShapeDeclaredDefaults.ToJsonText(value, settings), Is.EqualTo(expected), $"generated text, {settings}");
				Assert.That(ShapeConverters.ShapeDeclaredDefaults.Pack(value, settings).ToJsonText(dom), Is.EqualTo(expected), $"generated Pack, {settings}");
				Assert.That(CrystalJson.Serialize(new List<ShapeDeclaredDefaults>() { value }, settings, ShapeConverters.GetResolver()), Is.EqualTo("[" + expected + "]"), $"runtime text with the generated definitions, {settings}");
			}
		}

		/// <summary>Checks that a value reads back from its text and its DOM, with the runtime serializer, the generated converter, and the generated definitions</summary>
		/// <param name="readBack">Expected value, if it is not <paramref name="value"/>: a null reads back as the default value of its member</param>
		private static void VerifyReadsBack<T>(IJsonConverter<T> converter, T value, CrystalJsonSettings settings, T? readBack = null)
			where T : class
		{
			readBack ??= value;
			var json = CrystalJson.Serialize(value, settings);
			Assert.That(CrystalJson.Deserialize<T>(json), Is.EqualTo(readBack), $"runtime reader: {json}");
			Assert.That(JsonValue.FromValue(value, settings).Required<T>(), Is.EqualTo(readBack), $"runtime reader of the DOM: {json}");
			Assert.That(converter.Unpack(JsonValue.Parse(CrystalJson.Serialize(value, converter, settings)), null), Is.EqualTo(readBack), $"generated reader: {json}");
			Assert.That(converter.Unpack(converter.Pack(value, settings), null), Is.EqualTo(readBack), $"generated reader of the DOM: {json}");
			Assert.That(CrystalJson.Deserialize<List<T>>("[" + json + "]", CrystalJsonSettings.Json, ShapeConverters.GetResolver()), Is.EqualTo(new[] { readBack }), $"runtime reader with the generated definitions: {json}");
		}

		[Test]
		public void Test_A_Declared_Default_Reads_Back()
		{
			var hide = CrystalJsonSettings.JsonCompact.WithoutDefaultValues();
			var defaults = new ShapeReadDefaults() { Big = 7, Ratio = 1.5, Active = true, Label = "none", Color = ShapeColor.Green, Maybe = 7, Note = "none", Code = ShapeColor.Green, Flag = true, Condition = 7 };
			var zeros = new ShapeReadDefaults() { Big = 0, Ratio = 0, Active = false, Label = "", Color = ShapeColor.Red, Maybe = null, Note = null, Code = null, Flag = null, Condition = null };
			var others = new ShapeReadDefaults() { Big = 1, Ratio = 1, Active = true, Label = "x", Color = ShapeColor.Blue, Maybe = 0, Note = "", Code = ShapeColor.Red, Flag = false, Condition = 0 };

			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Serialize(defaults, hide), Is.EqualTo("{}"));

				foreach (var settings in (CrystalJsonSettings[]) [ hide, CrystalJsonSettings.JsonCompact, CrystalJsonSettings.JsonCompact.WithNullMembers() ])
				{
					VerifyReadsBack(ShapeConverters.ShapeReadDefaults.Default, defaults, settings);
					VerifyReadsBack(ShapeConverters.ShapeReadDefaults.Default, zeros, settings, zeros with { Maybe = 7, Note = "none", Code = ShapeColor.Green, Flag = true, Condition = 7 });
					VerifyReadsBack(ShapeConverters.ShapeReadDefaults.Default, others, settings);

					VerifyReadsBack(ShapeConverters.ShapeReadParameters.Default, new(7, 7, "none"), settings);
					VerifyReadsBack(ShapeConverters.ShapeReadParameters.Default, new(3, 3, "x"), settings);
					VerifyReadsBack(ShapeConverters.ShapeReadParameters.Default, new(0, null, null), settings, new(0, 7, "none"));
				}
				foreach (var settings in (CrystalJsonSettings[]) [ hide, CrystalJsonSettings.JsonCompact ])
				{
					var declared = new ShapeDeclaredDefaults();
					VerifyReadsBack(ShapeConverters.ShapeDeclaredDefaults.Default, declared, settings);
					VerifyReadsBack(ShapeConverters.ShapeDeclaredDefaults.Default, new() { Level = 0, Big = 0, Maybe = null, Ratio = 0, Price = null, Label = null, Active = false, Color = ShapeColor.Red, Code = null, Digits = 0, Condition = null }, settings, declared with { Level = 0, Big = 0, Ratio = 0, Active = false, Color = ShapeColor.Red, Digits = 0 });
				}
			}
		}

		[Test]
		public void Test_A_Declared_Default_Reads_Back_Through_The_Proxies()
		{
			var hide = CrystalJsonSettings.JsonCompact.WithoutDefaultValues();
			var defaults = new ShapeReadDefaults() { Big = 7, Ratio = 1.5, Active = true, Label = "none", Color = ShapeColor.Green, Maybe = 7, Note = "none", Code = ShapeColor.Green, Flag = true, Condition = 7 };
			var zeros = new ShapeReadDefaults() { Big = 0, Ratio = 0, Active = false, Label = "", Color = ShapeColor.Red, Maybe = null, Note = null, Code = null, Flag = null, Condition = null };

			using (Assert.EnterMultipleScope())
			{
				foreach (var (value, readBack) in ((ShapeReadDefaults, ShapeReadDefaults)[]) [ (defaults, defaults), (zeros, zeros with { Maybe = 7, Note = "none", Code = ShapeColor.Green, Flag = true, Condition = 7 }) ])
				{
					var json = ShapeConverters.ShapeReadDefaults.Pack(value, hide);
					object readOnly = ShapeConverters.ShapeReadDefaults.ToReadOnly(json);
					object writable = ShapeConverters.ShapeReadDefaults.ToMutable(json);
					foreach (var property in typeof(ShapeReadDefaults).GetProperties())
					{
						var expected = property.GetValue(readBack);
						Assert.That(readOnly.GetType().GetProperty(property.Name)!.GetValue(readOnly), Is.EqualTo(expected), $"read-only {property.Name}: {json}");
						Assert.That(writable.GetType().GetProperty(property.Name)!.GetValue(writable), Is.EqualTo(expected), $"writable {property.Name}: {json}");
					}
				}
			}
		}

		[Test]
		public void Test_The_Naming_Policy_Applies_Inside_Collections()
		{
			ShapeCamelItem a = new() { FirstName = "a" }, b = new() { FirstName = "b" };
			var value = new ShapeCamel() { Single = a, Array = [ a, b ], List = [ b ], ByName = new() { ["Key"] = a }, ByNumber = new() { [7] = b }, lower = 1 };
			const string EXPECTED = """{"single":{"firstName":"a"},"array":[{"firstName":"a"},{"firstName":"b"}],"list":[{"firstName":"b"}],"byName":{"Key":{"firstName":"a"}},"byNumber":{"7":{"firstName":"b"}},"lower":1}""";

			Assert.That(ShapeCamelConverters.ShapeCamel.ToJsonText(value, CrystalJsonSettings.JsonCompact), Is.EqualTo(EXPECTED));
			Assert.That(ShapeCamelConverters.ShapeCamel.Pack(value).ToJsonText(CrystalJsonSettings.JsonCompact), Is.EqualTo(EXPECTED));

			var decoded = ShapeCamelConverters.ShapeCamel.Deserialize(EXPECTED);
			Assert.That(ShapeCamelConverters.ShapeCamel.ToJsonText(decoded, CrystalJsonSettings.JsonCompact), Is.EqualTo(EXPECTED), "each item is read with the names that were written");
		}

		private static ShapeNested MakeNested()
		{
			ShapePart a = new() { Label = "a", Weight = 1 }, b = new() { Label = "b" };
			var uid = Guid.Parse("7f3c1f0e-93c1-4d3b-9e0f-3f1f5b2f6a10");
			return new()
			{
				ArrayOfArrays = [ [ a, b ], [ ] ],
				ArrayOfLists = [ [ a ], [ b ] ],
				ListOfArrays = [ [ a ], [ b ] ],
				ListOfNullableArrays = [ [ a, null ], null ],
				SequenceOfSets = [ [ a ] ],
				ListOfMaps = [ new() { ["k"] = a } ],
				ArrayByName = new() { ["k"] = [ a, b ] },
				ListByName = new() { ["k"] = [ a, null ], ["n"] = null },
				MapByName = new() { ["k"] = new() { [1] = a } },
				ArrayByNumber = new() { [1] = [ a ] },
				ListByNumber = new() { [-1] = [ a ] },
				ListByUid = new() { [uid] = [ a ] },
				ReadOnlyByName = new Dictionary<string, IReadOnlyList<ShapePart>>() { ["k"] = [ a ] },
				ThreeLevels = new() { ["k"] = [ [ new() { FirstName = "c" } ] ] },
				ListOfStructs = [ [ new() { X = 1, Y = 2 } ] ],
				AsList = [ a, b ],
				AsCollection = [ a, b ],
				AsEnumerable = [ a, b ],
				AsReadOnlyList = [ a, b ],
				AsSet = new HashSet<ShapePart>() { a },
				AsQueue = new([ a, b ]),
				AsStack = new([ a, b ]),
				AsImmutable = [ a, b ],
				Sorted = new() { ["k"] = a },
				ReadOnlyMap = new Dictionary<string, ShapePart>() { ["k"] = a },
				ByNumber = new Dictionary<int, ShapePart>() { [1] = a },
				ByLong = new() { [1L << 40] = a },
				ByUid = new() { [uid] = a },
			};
		}

		private static ShapeNestedRequired MakeNestedRequired() => new()
		{
			Required = [ [ new() { Label = "a" } ] ],
			AlwaysSingle = new() { Label = "b" },
			AlwaysPoint = new() { X = 1 },
			AlwaysList = [ new() { Label = "c" } ],
			AlwaysNested = new() { ["k"] = [ new() { Label = "d" } ] },
		};

		/// <summary>Returns the output of the runtime serializer, with the names of the members in camelCase (the keys of the dictionaries are all in lowercase)</summary>
		private static JsonObject InCamelCase(object value)
			=> JsonObject.Parse(System.Text.RegularExpressions.Regex.Replace(CrystalJson.Serialize(value, value.GetType(), CrystalJsonSettings.JsonCompact), "\"([A-Z])([A-Za-z]*)\":", static (m) => $"\"{m.Groups[1].Value.ToLowerInvariant()}{m.Groups[2].Value}\":"));

		[Test]
		public void Test_Nested_Collections_Match_The_Runtime_Serializer()
		{
			VerifyParity(ShapeConverters.ShapeNested.Default, MakeNested());
			VerifyParity(ShapeConverters.ShapeNestedRequired.Default, MakeNestedRequired(), withNulls: false);
		}

		[Test]
		public void Test_The_Naming_Policy_Applies_Inside_Nested_Collections()
		{
			Verify(ShapeCamelConverters.ShapeNested.Default, MakeNested());
			Verify(ShapeCamelConverters.ShapeNestedRequired.Default, MakeNestedRequired());

			static void Verify<T>(IJsonConverter<T> converter, T value) where T : notnull
			{
				var expected = InCamelCase(value);
				Log($"{expected:C}");
				Assert.That(expected.ToJsonText(), Does.Contain("\"label\"").And.Not.Contain("\"Label\""));

				using (Assert.EnterMultipleScope())
				{
					var text = JsonObject.Parse(CrystalJson.Serialize(value, converter, CrystalJsonSettings.JsonCompact));
					var packed = (JsonObject) converter.Pack(value);
					var decoded = InCamelCase(converter.Unpack(expected, null)!);
					Assert.That(text.Keys, Is.EquivalentTo(expected.Keys));
					foreach (var (name, item) in expected)
					{
						Assert.That(text[name], IsJson.EqualTo(item), $"text of {name}");
						Assert.That(packed[name], IsJson.EqualTo(item), $"Pack of {name}");
						Assert.That(decoded[name], IsJson.EqualTo(item), $"Unpack of {name}");
					}
				}
			}
		}

		[Test]
		public void Test_The_Naming_Policy_Applies_Inside_The_Proxies_Of_Nested_Collections()
		{
			var value = MakeNested();
			var document = InCamelCase(value);

			var readOnly = ShapeCamelConverters.ShapeNested.ToReadOnly(document.ToReadOnly());
			var writable = ShapeCamelConverters.ShapeNested.ToMutable(value);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(readOnly.ArrayOfArrays[0], Is.EqualTo(value.ArrayOfArrays![0]));
				Assert.That(readOnly.ListOfNullableArrays[0], Is.EqualTo(value.ListOfNullableArrays![0]));
				Assert.That(readOnly.ArrayByName["k"], Is.EqualTo(value.ArrayByName!["k"]));
				Assert.That(readOnly.ListByName["k"], Is.EqualTo(value.ListByName!["k"]));
				Assert.That(readOnly.ListByNumber[-1], Is.EqualTo(value.ListByNumber![-1]));
				Assert.That(readOnly.ListByUid, Is.EqualTo(value.ListByUid));
				Assert.That(readOnly.ReadOnlyMap, Is.EqualTo(value.ReadOnlyMap));

				Assert.That(writable.ListOfArrays, Is.EqualTo(value.ListOfArrays));
				Assert.That(writable.ListByName, Is.EqualTo(value.ListByName));
				Assert.That(writable.ListByUid, Is.EqualTo(value.ListByUid));
			}

			ShapePart c = new() { Label = "c" };
			writable.ListOfArrays = [ [ c ] ];
			writable.ListByName = new() { ["z"] = [ c ] };
			writable.ByUid = null;
			writable.ArrayByNumber = new() { [3] = [ c ] };
			var changed = writable.ToJsonValue();
			using (Assert.EnterMultipleScope())
			{
				Assert.That(changed["listOfArrays"], IsJson.EqualTo(JsonArray.Parse("""[ [ { "label": "c", "weight": 0 } ] ]""")));
				Assert.That(changed["listByName"], IsJson.EqualTo(JsonObject.Parse("""{ "z": [ { "label": "c", "weight": 0 } ] }""")));
				Assert.That(changed["arrayByNumber"], IsJson.EqualTo(JsonObject.Parse("""{ "3": [ { "label": "c", "weight": 0 } ] }""")));
				Assert.That(changed["byUid"].IsNullOrMissing(), Is.True);
			}
		}

		[Test]
		public void Test_Dictionaries_Without_String_Keys_Follow_The_Naming_Policy_In_Writable_Proxies()
		{
			var writable = ShapeCamelConverters.ShapeCamel.ToMutable(new ShapeCamel());
			writable.ByNumber = new() { [7] = new() { FirstName = "b" } };
			Assert.That(writable.ToJsonValue()["byNumber"], IsJson.EqualTo(JsonObject.Parse("""{ "7": { "firstName": "b" } }""")));
		}

		[Test]
		public void Test_A_Nested_Collection_With_Its_Own_Converter_Has_Its_Own_Format()
		{
			var value = new ShapeNestedCustom() { Lists = [ [ new() { Label = "a" }, new() { Label = "b" } ] ] };
			var text = ShapeCamelConverters.ShapeNestedCustom.ToJsonText(value, CrystalJsonSettings.JsonCompact);
			Assert.That(text, Is.EqualTo("""{"lists":["a+b"]}"""));
			Assert.That(ShapeCamelConverters.ShapeNestedCustom.Deserialize(text).Lists, Is.EqualTo(value.Lists));
		}

		[Test]
		public void Test_Nested_Dictionaries_Are_Written_As_Pairs()
		{
			var value = new ShapeNested()
			{
				MapByName = new() { ["k"] = new() { [1] = new() { Label = "a" } } },
				ByLong = new() { [2] = new() { Label = "b" } },
			};
			var settings = CrystalJsonSettings.JsonCompact.WithDictionariesAsPairArrays();
			var text = ShapeCamelConverters.ShapeNested.ToJsonText(value, settings);
			Assert.That(text, Is.EqualTo("""{"mapByName":[{"Key":"k","Value":[{"Key":1,"Value":{"label":"a","weight":0}}]}],"byLong":[{"Key":2,"Value":{"label":"b","weight":0}}]}"""));

			var decoded = ShapeCamelConverters.ShapeNested.Deserialize(text);
			Assert.That(ShapeCamelConverters.ShapeNested.ToJsonText(decoded, settings), Is.EqualTo(text));
		}

		[Test]
		public void Test_Nested_Collections_Are_Read_Only_When_The_Settings_Ask_For_It()
		{
			var packed = ShapeCamelConverters.ShapeNested.Pack(MakeNested(), CrystalJsonSettings.JsonReadOnly);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(packed["arrayByName"].IsReadOnly, Is.True);
				Assert.That(packed["arrayByName"]["k"].IsReadOnly, Is.True);
				Assert.That(packed["mapByName"]["k"].IsReadOnly, Is.True);
				Assert.That(packed["byUid"].IsReadOnly, Is.True);
			}
		}

		[Test]
		public void Test_Nested_Collections_With_The_Wrong_Shape_Throw()
		{
			Assert.That(() => ShapeCamelConverters.ShapeNested.Deserialize("""{ "listOfArrays": { "a": 1 } }"""), Throws.InstanceOf<JsonBindingException>());
			Assert.That(() => ShapeCamelConverters.ShapeNested.Deserialize("""{ "listOfArrays": [ { "a": 1 } ] }"""), Throws.InstanceOf<JsonBindingException>());
			Assert.That(() => ShapeCamelConverters.ShapeNested.Deserialize("""{ "mapByName": { "a": 1 } }"""), Throws.InstanceOf<JsonBindingException>());
			Assert.That(() => ShapeCamelConverters.ShapeNestedRequired.Deserialize("{ }"), Throws.InstanceOf<JsonBindingException>());
		}

		private static ShapeNullItems MakeNullItems()
		{
			var part = MakePart("a");
			return new()
			{
				Array = [ part, null! ], NullableArray = [ null, part ],
				List = [ part, null! ], NullableList = [ null, part ],
				Collection = [ null, part ], Sequence = [ null, part ], Immutable = [ null, part ],
				ByName = new() { ["k"] = null!, ["p"] = part }, NullableByName = new() { ["k"] = null, ["p"] = part },
				ByNumber = new() { [1] = null, [2] = part }, ByUid = new() { [Guid.Parse("781b6235-f401-41a8-8d18-7a5b51e0465f")] = null },
				Nested = [ null, [ null, part ] ],
			};
		}

		[Test]
		public void Test_Null_Items_Match_The_Runtime_Serializer()
		{
			VerifyParity(ShapeConverters.ShapeNullItems.Default, MakeNullItems());
		}

		[Test]
		public void Test_Null_Values_Are_Read_From_A_Dictionary_Written_As_Pairs()
		{
			var decoded = ShapeConverters.ShapeNullItems.Deserialize("""{ "ByName": [ { "Key": "k", "Value": null } ], "ByUid": [ { "Key": "781b6235-f401-41a8-8d18-7a5b51e0465f", "Value": null } ] }""");
			using (Assert.EnterMultipleScope())
			{
				Assert.That(decoded.ByName, Is.EqualTo(new Dictionary<string, ShapePart?>() { ["k"] = null }));
				Assert.That(decoded.ByUid, Is.EqualTo(new Dictionary<Guid, ShapePart?>() { [Guid.Parse("781b6235-f401-41a8-8d18-7a5b51e0465f")] = null }));
			}
		}

		[Test]
		public void Test_A_Null_Item_Reads_As_The_Default_Value_Of_A_Struct()
		{
			var decoded = ShapeCamelConverters.ShapeNullStructs.Deserialize("""{ "array": [ null, { "x": 1 } ], "list": [ null, { "x": 1 } ], "byName": { "k": null }, "byNumber": { "1": null } }""");
			using (Assert.EnterMultipleScope())
			{
				Assert.That(decoded.Array, Is.EqualTo(new ShapePoint[] { default, new() { X = 1 } }));
				Assert.That(decoded.List, Is.EqualTo(new ShapePoint[] { default, new() { X = 1 } }));
				Assert.That(decoded.ByName, Is.EqualTo(new Dictionary<string, ShapePoint>() { ["k"] = default }));
				Assert.That(decoded.ByNumber, Is.EqualTo(new Dictionary<int, ShapePoint>() { [1] = default }));
			}
		}

		[Test]
		public void Test_Null_Items_In_Proxies()
		{
			var value = MakeNullItems();
			var part = MakePart("a");
			var readOnly = ShapeConverters.ShapeNullItems.ToReadOnly(value);
			var writable = ShapeConverters.ShapeNullItems.ToMutable(value);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(readOnly.ByName.ToDictionary(), Is.EqualTo(value.ByName));
				Assert.That(readOnly.ByNumber.ToDictionary()["1"], Is.Null);
				Assert.That(readOnly.ToValue().List, Is.EqualTo(value.List));

				Assert.That(writable.Array.ToArray(), Is.EqualTo(value.Array));
				Assert.That(writable.List.ToList(), Is.EqualTo(value.List));
				Assert.That(writable.ByName.ToDictionary(), Is.EqualTo(value.ByName));
			}

			// proxies that return the items as values
			var converter = ShapeConverters.ShapePart.Default;
			var items = JsonArray.ReadOnly.Parse("""[ null, { "Label": "a", "Weight": 1 } ]""");
			var entries = JsonObject.ReadOnly.Parse("""{ "1": null, "2": { "Label": "a", "Weight": 1 } }""");
			var array = new JsonReadOnlyProxyArray<ShapePart>(ObservableJsonValue.Untracked(items), converter);
			var byName = new JsonReadOnlyProxyDictionary<ShapePart>(ObservableJsonValue.Untracked(entries), converter);
			var byNumber = new JsonReadOnlyProxyInt32Dictionary<ShapePart>(ObservableJsonValue.Untracked(entries), converter);
			var writableArray = new JsonWritableProxyArray<ShapePart>(MutableJsonValue.Untracked(items), converter);
			var writableByName = new JsonWritableProxyDictionary<ShapePart>(MutableJsonValue.Untracked(entries), converter);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(array.AsEnumerable(), Is.EqualTo(new[] { null, part }));
				Assert.That(byName.Select(kv => kv.Value), Is.EqualTo(new[] { null, part }));
				Assert.That(byNumber.Select(kv => kv.Value), Is.EqualTo(new[] { null, part }));
				Assert.That(writableArray.AsEnumerable(), Is.EqualTo(new[] { null, part }));
				Assert.That(writableByName.Select(kv => kv.Value), Is.EqualTo(new[] { null, part }));

				Assert.That(byName["1"], Is.Null);
				Assert.That(byName["1".AsMemory()], Is.Null);
				Assert.That(byNumber[1], Is.Null);
				Assert.That(writableArray[0], Is.Null);
				Assert.That(writableByName["1"], Is.Null);

				Assert.That(() => byName["3"], Throws.InstanceOf<JsonBindingException>(), "a missing entry is not a null entry");
				Assert.That(() => byNumber[3], Throws.InstanceOf<JsonBindingException>());
				Assert.That(() => writableByName["3"], Throws.InstanceOf<JsonBindingException>());
			}
		}

		[Test]
		public void Test_The_Naming_Policy_Applies_To_Types_That_Are_Only_Nullable_Items()
		{
			var value = new ShapeNullableItems() { List = [ null, new() { FirstName = "a" } ], ByName = new() { ["k"] = new() { FirstName = "b" } } };
			const string EXPECTED = """{"list":[null,{"firstName":"a"}],"byName":{"k":{"firstName":"b"}}}""";
			Assert.That(ShapeCamelConverters.ShapeNullableItems.ToJsonText(value, CrystalJsonSettings.JsonCompact), Is.EqualTo(EXPECTED));
			Assert.That(ShapeCamelConverters.ShapeNullableItems.Pack(value), IsJson.EqualTo(JsonObject.Parse(EXPECTED)));

			var decoded = ShapeCamelConverters.ShapeNullableItems.Deserialize(EXPECTED);
			Assert.That(decoded.List, Is.EqualTo(value.List));
			Assert.That(decoded.ByName, Is.EqualTo(value.ByName));
		}

		[Test]
		public void Test_The_Id_Is_Written_First()
		{
			var value = new ShapeIdLast() { Name = "foo", Level = 1, Id = "bar" };
			VerifyParity(ShapeConverters.ShapeIdLast.Default, value);
			Assert.That(ShapeConverters.ShapeIdLast.ToJsonText(value, CrystalJsonSettings.JsonCompact), Is.EqualTo("""{"Id":"bar","Name":"foo","Level":1}"""));
		}

	}

}
