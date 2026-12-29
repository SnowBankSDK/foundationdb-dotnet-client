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

// union types need the runtime markers of net11.0
#if NET11_0_OR_GREATER

// ReSharper disable InconsistentNaming

namespace SnowBank.Data.Json.Tests
{
	using System.Text.Json.Serialization;
	using STJ = System.Text.Json;

	public union URText(int, string, bool);

	public union URList(int, List<string>);

	public union URNullable(int?, string);

	public union URAmbiguousNumber(int, double);

	public union URAmbiguousText(Guid, string);

	public union UREnum(DayOfWeek, bool);

	public union UREnumOrText(DayOfWeek, string);

	public union URDuration(TimeSpan, bool);

	public union URBytes(byte[], int);

	public union URDate(DateTime, int);

	public union URMap(Dictionary<string, int>, int);

	public union URTuple((int X, string Y), bool);

	public sealed record URPlainCat { public string? Name { get; init; } }

	public sealed record URPlainDog { public int Legs { get; init; } }

	public union URPlainOrText(URPlainCat, string);

	public union URPlainPets(URPlainCat, URPlainDog);

	[JsonDerivedType(typeof(URCat), "cat")]
	public sealed record URCat { public string? Name { get; init; } }

	[JsonDerivedType(typeof(URDog), "dog")]
	public sealed record URDog { public int Legs { get; init; } }

	public union URPets(URCat, URDog, string);

	/// <summary>Only one of the two classes has a type discriminator</summary>
	public union URHalfTagged(URCat, URPlainDog);

	[JsonDerivedType(typeof(UROtherCat), "cat")]
	public sealed record UROtherCat { public int Lives { get; init; } }

	/// <summary>Both classes use the same type discriminator</summary>
	public union URSameTag(URCat, UROtherCat);

	[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
	[JsonDerivedType(typeof(URCircle), "circle")]
	[JsonDerivedType(typeof(URSquare), 2)]
	public abstract record URShape { public string? Color { get; init; } }

	public sealed record URCircle : URShape { public int Radius { get; init; } }

	public sealed record URSquare : URShape { public int Side { get; init; } }

	/// <summary>One case is a hierarchy with its own discriminator property, the other a class with "$type"</summary>
	public union URShapeOrCat(URShape, URCat);

	/// <summary>Both cases can hold a circle</summary>
	public union URShapeOrCircle(URShape, URCircle);

#pragma warning disable CJSON0025 // the generated converter calls the methods of the type
	/// <summary>Reads its own document, which can be any kind of JSON value</summary>
	public sealed record URMoney(decimal Amount) : IJsonSerializable, IJsonPackable, IJsonDeserializable<URMoney>
	{
		public void JsonSerialize(CrystalJsonWriter writer) => writer.WriteValue(this.Amount + " EUR");
		public JsonValue JsonPack(CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver) => this.Amount + " EUR";
		public static URMoney JsonDeserialize(JsonValue value, ICrystalJsonTypeResolver? resolver = null) => new(decimal.Parse(value.ToString().Replace(" EUR", ""), CultureInfo.InvariantCulture));
	}

#pragma warning restore CJSON0025

	public union URMoneyOrCat(URMoney, URPlainCat);

	public union URTime(TimeOnly, int);

	public union URCharsOrStrings(char[], string[]);

	public union URCharsOrNumber(char[], int);

	public union URJsonObject(JsonObject, string);

	public union URJsonArray(JsonArray, JsonObject);

	/// <summary>The converter is for System.Text.Json only</summary>
	[JsonConverter(typeof(JsonStringEnumConverter<URMood>))]
	public enum URMood { Good, Bad }

	public union URMoodOrFlag(URMood, bool);

	/// <summary>The converter is for System.Text.Json only</summary>
	[JsonConverter(typeof(URForeignConverter))]
	public sealed record URForeign { public string? Name { get; init; } }

	public sealed class URForeignConverter : JsonConverter<URForeign>
	{
		public override URForeign Read(ref STJ.Utf8JsonReader reader, Type typeToConvert, STJ.JsonSerializerOptions options) => throw new NotSupportedException();
		public override void Write(STJ.Utf8JsonWriter writer, URForeign value, STJ.JsonSerializerOptions options) => throw new NotSupportedException();
	}

	public union URForeignOrText(URForeign, string);

	/// <summary>Has a read method, but not the interface</summary>
	public sealed record URDuckUnpack
	{
		public string? Name { get; init; }
		public static URDuckUnpack JsonUnpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => new() { Name = value.ToString() };
	}

	public union URDuckUnpackOrText(URDuckUnpack, string);

	/// <summary>Has a constructor that reads the document</summary>
	public sealed class URDuckConstructor
	{
		public URDuckConstructor() { }
		public URDuckConstructor(JsonValue value) { this.Name = value.ToString(); }
		public string? Name { get; set; }
	}

	public union URDuckConstructorOrText(URDuckConstructor, string);

	public static class URFirst
	{
		[JsonDerivedType(typeof(Inner), "i1")]
		public sealed record Inner { public int A { get; init; } }
	}

	public static class URSecond
	{
		[JsonDerivedType(typeof(Inner), "i2")]
		public sealed record Inner { public int B { get; init; } }
	}

	/// <summary>Both classes have the same name</summary>
	public union URSameName(URFirst.Inner, URSecond.Inner, int);

	/// <summary>The first case can hold the values of the others</summary>
	public union URObjectOrNumber(object, int);

	public union URSequences(IEnumerable<int>, List<int>, string);

	public sealed record URHolder
	{
		public URText Choice { get; init; }
		public URText? Maybe { get; init; }
		public List<URPets>? Pets { get; init; }
		public Dictionary<string, URList>? Map { get; init; }
	}

	/// <summary>The items have no proxy, because their type reads its own document</summary>
	public sealed record URPrices { public List<URMoney>? Items { get; init; } }

	/// <summary>Union whose case has a member of the type of the union</summary>
	public union URTree(int, URNode);

	public sealed record URNode { public List<URTree>? Children { get; init; } }

	/// <summary>Union declared as a class</summary>
	[System.Runtime.CompilerServices.Union]
	public sealed class URClassUnion : System.Runtime.CompilerServices.IUnion
	{
		public URClassUnion(int value) { this.Value = value; }
		public URClassUnion(string value) { this.Value = value; }
		public object? Value { get; }
	}

#pragma warning disable CJSON0031 // two cases have the same name on purpose
	[CrystalJsonConverter]
	[CrystalSerializable(typeof(URText))]
	[CrystalSerializable(typeof(URList))]
	[CrystalSerializable(typeof(URNullable))]
	[CrystalSerializable(typeof(URAmbiguousNumber))]
	[CrystalSerializable(typeof(URAmbiguousText))]
	[CrystalSerializable(typeof(UREnum))]
	[CrystalSerializable(typeof(UREnumOrText))]
	[CrystalSerializable(typeof(URDuration))]
	[CrystalSerializable(typeof(URBytes))]
	[CrystalSerializable(typeof(URDate))]
	[CrystalSerializable(typeof(URMap))]
	[CrystalSerializable(typeof(URTuple))]
	[CrystalSerializable(typeof(URPlainOrText))]
	[CrystalSerializable(typeof(URPlainPets))]
	[CrystalSerializable(typeof(URPets))]
	[CrystalSerializable(typeof(URHalfTagged))]
	[CrystalSerializable(typeof(URSameTag))]
	[CrystalSerializable(typeof(URShapeOrCat))]
	[CrystalSerializable(typeof(URShapeOrCircle))]
	[CrystalSerializable(typeof(URMoneyOrCat))]
	[CrystalSerializable(typeof(URTime))]
	[CrystalSerializable(typeof(URCharsOrStrings))]
	[CrystalSerializable(typeof(URCharsOrNumber))]
	[CrystalSerializable(typeof(URJsonObject))]
	[CrystalSerializable(typeof(URJsonArray))]
	[CrystalSerializable(typeof(URMoodOrFlag))]
	[CrystalSerializable(typeof(URForeignOrText))]
	[CrystalSerializable(typeof(URDuckUnpackOrText))]
	[CrystalSerializable(typeof(URDuckConstructorOrText))]
	[CrystalSerializable(typeof(URSameName))]
	[CrystalSerializable(typeof(URObjectOrNumber))]
	[CrystalSerializable(typeof(URSequences))]
	[CrystalSerializable(typeof(URHolder))]
	[CrystalSerializable(typeof(URPrices))]
	[CrystalSerializable(typeof(URTree))]
	[CrystalSerializable(typeof(URClassUnion))]
	public static partial class UnionReadConverters { }
#pragma warning restore CJSON0031

	/// <summary>Reads unions with the runtime serializer and with the generated converters, which must return the same result</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	public class CrystalJsonUnionReadFacts : SimpleTest
	{

		/// <summary>Reads a document with each serializer, and checks the active case</summary>
		private static void CheckReads<T>(IJsonConverter<T> converter, string json, object? expected) where T : System.Runtime.CompilerServices.IUnion
		{
			var value = JsonValue.Parse(json);
			CheckCase("runtime, text", CrystalJson.Deserialize<T?>(json, default));
			CheckCase("runtime, value", value.As<T>());
			CheckCase("generated", converter.Unpack(value, null));

			void CheckCase(string path, T? actual)
			{
				Assert.That(actual?.Value, Is.EqualTo(expected), $"{path}: {json}");
				if (expected is not null) Assert.That(actual?.Value, Is.InstanceOf(expected.GetType()), $"{path}: {json}");
			}
		}

		/// <summary>Writes a union, reads it back, and checks that both serializers write the same text</summary>
		private static void CheckRoundTrip<T>(IJsonConverter<T> converter, T union, string json, bool ambiguous = false) where T : System.Runtime.CompilerServices.IUnion
		{
			Assert.That(CrystalJson.Serialize(union, CrystalJsonSettings.JsonCompact), Is.EqualTo(json), "runtime, text");
			Assert.That(JsonValue.FromValue(union).ToJsonTextCompact(), Is.EqualTo(json), "runtime, value");
			Assert.That(CrystalJson.Serialize(union, converter, CrystalJsonSettings.JsonCompact), Is.EqualTo(json), "generated, text");
			Assert.That(converter.Pack(union).ToJsonTextCompact(), Is.EqualTo(json), "generated, value");
			if (ambiguous) CheckFails(converter, json, "several of them"); else CheckReads(converter, json, union.Value);
		}

		private static void CheckFails<T>(IJsonConverter<T> converter, string json, params string[] messages) where T : System.Runtime.CompilerServices.IUnion
		{
			var value = JsonValue.Parse(json);
			Check("runtime, text", () => CrystalJson.Deserialize<T?>(json, default));
			Check("runtime, value", () => value.As<T>());
			Check("generated", () => converter.Unpack(value, null));

			void Check(string path, Func<T?> read)
			{
				var ex = Assert.Throws<JsonBindingException>(() => read(), $"{path}: {json}")!;
				foreach (var message in messages) Assert.That(ex.Message, Does.Contain(message), path);
			}
		}

		[Test]
		public void Test_The_Kind_Of_Value_Selects_The_Case()
		{
			CheckRoundTrip(UnionReadConverters.URText.Default, new URText(42), "42");
			CheckRoundTrip(UnionReadConverters.URText.Default, new URText("hello"), "\"hello\"");
			CheckRoundTrip(UnionReadConverters.URText.Default, new URText("42"), "\"42\"");
			CheckRoundTrip(UnionReadConverters.URText.Default, new URText(true), "true");
			CheckRoundTrip(UnionReadConverters.URText.Default, new URText(false), "false");
			CheckReads(UnionReadConverters.URText.Default, "\"\"", "");
			CheckReads(UnionReadConverters.URText.Default, "0", 0);

			CheckRoundTrip(UnionReadConverters.URList.Default, new URList(7), "7");
			CheckRoundTrip(UnionReadConverters.URList.Default, new URList([ "a", "b" ]), "[\"a\",\"b\"]");
			CheckReads(UnionReadConverters.URList.Default, "[]", new List<string>());

			CheckReads(UnionReadConverters.URNullable.Default, "7", 7);
			CheckReads(UnionReadConverters.URDate.Default, "\"2026-12-29T10:11:12Z\"", new DateTime(2026, 12, 29, 10, 11, 12, DateTimeKind.Utc));
			CheckReads(UnionReadConverters.URMap.Default, "{\"a\":1}", new Dictionary<string, int> { ["a"] = 1 });
			CheckReads(UnionReadConverters.URTuple.Default, "[1,\"b\"]", (1, "b"));
			CheckReads(UnionReadConverters.URPlainOrText.Default, "{\"Name\":\"Felix\"}", new URPlainCat { Name = "Felix" });
			CheckReads(UnionReadConverters.URPlainOrText.Default, "\"Felix\"", "Felix");
		}

		[Test]
		public void Test_Null_Or_Missing_Is_The_Empty_Union()
		{
			CheckReads(UnionReadConverters.URText.Default, "null", null);
			CheckReads(UnionReadConverters.URPets.Default, "null", null);
			CheckReads(UnionReadConverters.URClassUnion.Default, "null", null);
			Assert.That(JsonNull.Missing.As<URText>().Value, Is.Null);
			Assert.That(UnionReadConverters.URText.Default.Unpack(JsonNull.Missing).Value, Is.Null);
		}

		[Test]
		public void Test_Values_With_Two_Forms()
		{
			// an enum can be a name or a number, a duration can be a number of seconds or a text
			CheckReads(UnionReadConverters.UREnum.Default, "\"Monday\"", DayOfWeek.Monday);
			CheckReads(UnionReadConverters.UREnum.Default, "1", DayOfWeek.Monday);
			CheckReads(UnionReadConverters.UREnum.Default, "true", true);
			CheckReads(UnionReadConverters.URDuration.Default, "90", TimeSpan.FromSeconds(90));
			CheckReads(UnionReadConverters.URDuration.Default, "\"00:01:30\"", TimeSpan.FromSeconds(90));
			CheckRoundTrip(UnionReadConverters.URBytes.Default, new URBytes([ 1, 2, 3 ]), "\"AQID\"");
			CheckReads(UnionReadConverters.URBytes.Default, "3", 3);
			// some services write a byte[] as an array of numbers
			CheckReads(UnionReadConverters.URBytes.Default, "[1,2,3]", new byte[] { 1, 2, 3 });

			CheckReads(UnionReadConverters.UREnumOrText.Default, "1", DayOfWeek.Monday);
			CheckFails(UnionReadConverters.UREnumOrText.Default, "\"Monday\"", "UREnumOrText", "DayOfWeek", "string");
		}

		[Test]
		public void Test_Several_Cases_With_The_Same_Kind_Throw()
		{
			CheckFails(UnionReadConverters.URAmbiguousNumber.Default, "1", "URAmbiguousNumber", "int", "double");
			CheckFails(UnionReadConverters.URAmbiguousText.Default, "\"abc\"", "URAmbiguousText", "Guid", "string");
			CheckFails(UnionReadConverters.URPlainPets.Default, "{\"Legs\":4}", "URPlainPets", "URPlainCat", "URPlainDog", "JsonDerivedType");
		}

		[Test]
		public void Test_No_Case_For_The_Kind_Of_Value_Throws()
		{
			CheckFails(UnionReadConverters.URText.Default, "[1]", "URText", "int", "string", "bool");
			CheckFails(UnionReadConverters.URText.Default, "{\"Value\":1}", "URText");
			CheckFails(UnionReadConverters.URList.Default, "\"abc\"", "URList");
			CheckFails(UnionReadConverters.URList.Default, "true", "URList");
		}

		[Test]
		public void Test_The_Type_Discriminator_Selects_The_Class()
		{
			CheckRoundTrip(UnionReadConverters.URPets.Default, new URPets(new URCat { Name = "Felix" }), "{\"$type\":\"cat\",\"Name\":\"Felix\"}");
			CheckRoundTrip(UnionReadConverters.URPets.Default, new URPets(new URDog { Legs = 4 }), "{\"$type\":\"dog\",\"Legs\":4}");
			CheckRoundTrip(UnionReadConverters.URPets.Default, new URPets("Rex"), "\"Rex\"");
			CheckReads(UnionReadConverters.URPets.Default, "{\"Legs\":4,\"$type\":\"dog\"}", new URDog { Legs = 4 });

			CheckFails(UnionReadConverters.URPets.Default, "{\"Legs\":4}", "URPets", "JsonDerivedType");
			CheckFails(UnionReadConverters.URPets.Default, "{\"$type\":\"bird\",\"Legs\":2}", "URPets");
			CheckFails(UnionReadConverters.URPets.Default, "{\"$type\":null,\"Legs\":2}", "URPets");
			CheckFails(UnionReadConverters.URPets.Default, "{\"$type\":{},\"Legs\":2}", "URPets");

			CheckReads(UnionReadConverters.URHalfTagged.Default, "{\"$type\":\"cat\",\"Name\":\"Felix\"}", new URCat { Name = "Felix" });
			CheckFails(UnionReadConverters.URHalfTagged.Default, "{\"Legs\":4}", "URHalfTagged");
			CheckFails(UnionReadConverters.URSameTag.Default, "{\"$type\":\"cat\",\"Lives\":9}", "URSameTag");
		}

		[Test]
		public void Test_A_Case_Can_Be_A_Class_Hierarchy()
		{
			CheckReads(UnionReadConverters.URShapeOrCat.Default, "{\"kind\":\"circle\",\"Radius\":3}", new URCircle { Radius = 3 });
			CheckReads(UnionReadConverters.URShapeOrCat.Default, "{\"kind\":2,\"Side\":3}", new URSquare { Side = 3 });
			CheckReads(UnionReadConverters.URShapeOrCat.Default, "{\"$type\":\"cat\",\"Name\":\"Felix\"}", new URCat { Name = "Felix" });
			CheckReads(UnionReadConverters.URShapeOrCircle.Default, "{\"kind\":\"circle\",\"Radius\":3}", new URCircle { Radius = 3 });
			CheckReads(UnionReadConverters.URShapeOrCircle.Default, "{\"kind\":2,\"Side\":3}", new URSquare { Side = 3 });
			CheckFails(UnionReadConverters.URShapeOrCat.Default, "{\"Radius\":3}", "URShapeOrCat");
		}

		[Test]
		public void Test_A_Case_That_Reads_Its_Own_Document()
		{
			CheckReads(UnionReadConverters.URMoneyOrCat.Default, "\"12.50 EUR\"", new URMoney(12.50m));
			CheckFails(UnionReadConverters.URMoneyOrCat.Default, "{\"Name\":\"Felix\"}", "URMoneyOrCat");
		}

		[Test]
		public void Test_The_Written_Form_Of_A_Type_Gives_The_Kind()
		{
			CheckRoundTrip(UnionReadConverters.URTime.Default, new URTime(new TimeOnly(1, 2, 3)), "3723", ambiguous: true);
			CheckReads(UnionReadConverters.URTime.Default, "\"01:02:03\"", new TimeOnly(1, 2, 3));

			CheckRoundTrip(UnionReadConverters.URCharsOrStrings.Default, new URCharsOrStrings([ 'a', 'b' ]), "[\"a\",\"b\"]", ambiguous: true);
			CheckRoundTrip(UnionReadConverters.URCharsOrNumber.Default, new URCharsOrNumber([ 'a', 'b' ]), "[\"a\",\"b\"]");

			CheckRoundTrip(UnionReadConverters.URJsonObject.Default, new URJsonObject("a"), "\"a\"");
			CheckReads(UnionReadConverters.URJsonObject.Default, "{\"a\":1}", JsonObject.Parse("{\"a\":1}"));
			CheckReads(UnionReadConverters.URJsonArray.Default, "{\"a\":1}", JsonObject.Parse("{\"a\":1}"));
			CheckReads(UnionReadConverters.URJsonArray.Default, "[1,2]", JsonArray.Parse("[1,2]"));
		}

		[Test]
		public void Test_Both_Serializers_Agree_On_The_Types_That_Read_Themselves()
		{
			// the converters of System.Text.Json are ignored
			CheckReads(UnionReadConverters.URMoodOrFlag.Default, "true", true);
			CheckReads(UnionReadConverters.URMoodOrFlag.Default, "\"Bad\"", URMood.Bad);
			CheckReads(UnionReadConverters.URForeignOrText.Default, "\"a\"", "a");
			CheckReads(UnionReadConverters.URForeignOrText.Default, "{\"Name\":\"a\"}", new URForeign { Name = "a" });

			// the methods and constructors that the runtime serializer finds by name are not
			CheckFails(UnionReadConverters.URDuckUnpackOrText.Default, "\"a\"", "URDuckUnpackOrText");
			CheckFails(UnionReadConverters.URDuckConstructorOrText.Default, "\"a\"", "URDuckConstructorOrText");
		}

		[Test]
		public void Test_Classes_With_The_Same_Name()
		{
			CheckReads(UnionReadConverters.URSameName.Default, "{\"$type\":\"i1\",\"A\":3}", new URFirst.Inner { A = 3 });
			CheckReads(UnionReadConverters.URSameName.Default, "{\"$type\":\"i2\",\"B\":3}", new URSecond.Inner { B = 3 });
			CheckReads(UnionReadConverters.URSameName.Default, "3", 3);
		}

		[Test]
		public void Test_A_Case_Can_Hold_The_Values_Of_Another()
		{
			CheckRoundTrip(UnionReadConverters.URObjectOrNumber.Default, new URObjectOrNumber(42), "42", ambiguous: true);
			CheckRoundTrip(UnionReadConverters.URObjectOrNumber.Default, new URObjectOrNumber((object) "abc"), "\"abc\"");
			CheckRoundTrip(UnionReadConverters.URSequences.Default, new URSequences([ 1, 2 ]), "[1,2]", ambiguous: true);
			CheckRoundTrip(UnionReadConverters.URSequences.Default, new URSequences("abc"), "\"abc\"");
		}

		[Test]
		public void Test_Unions_In_Members_And_Collections()
		{
			const string JSON = "{\"Choice\":42,\"Maybe\":\"yes\",\"Pets\":[{\"$type\":\"cat\",\"Name\":\"Felix\"},\"Rex\",{\"$type\":\"dog\",\"Legs\":3}],\"Map\":{\"a\":1,\"b\":[\"x\"]}}";

			foreach (var holder in new[] { CrystalJson.Deserialize<URHolder>(JSON), UnionReadConverters.URHolder.Default.Unpack(JsonValue.Parse(JSON)) })
			{
				Assert.That(holder.Choice.Value, Is.EqualTo(42));
				Assert.That(holder.Maybe?.Value, Is.EqualTo("yes"));
				Assert.That(holder.Pets!.Select(x => x.Value), Is.EqualTo(new object[] { new URCat { Name = "Felix" }, "Rex", new URDog { Legs = 3 } }));
				Assert.That(holder.Map!["a"].Value, Is.EqualTo(1));
				Assert.That(holder.Map!["b"].Value, Is.EqualTo(new[] { "x" }));
				Assert.That(CrystalJson.Serialize(holder, CrystalJsonSettings.JsonCompact), Is.EqualTo(JSON));
				Assert.That(UnionReadConverters.URHolder.ToJsonText(holder, CrystalJsonSettings.JsonCompact), Is.EqualTo(JSON));
			}

			foreach (var holder in new[] { CrystalJson.Deserialize<URHolder>("{}"), UnionReadConverters.URHolder.Default.Unpack(JsonObject.ReadOnly.Empty) })
			{
				Assert.That(holder.Choice.Value, Is.Null);
				Assert.That(holder.Maybe, Is.Null);
			}
		}

		[Test]
		public void Test_Unions_In_Generated_Proxies()
		{
			var json = JsonObject.Parse("{\"Choice\":42,\"Maybe\":\"yes\",\"Pets\":[\"Rex\",{\"$type\":\"dog\",\"Legs\":3}],\"Map\":{\"b\":[\"x\"]}}");

			var view = UnionReadConverters.URHolder.Default.ToReadOnly(json);
			Assert.That(view.Choice.Value, Is.EqualTo(42));
			Assert.That(view.Maybe?.Value, Is.EqualTo("yes"));
			Assert.That(view.ToValue().Pets!.Select(x => x.Value), Is.EqualTo(new object[] { "Rex", new URDog { Legs = 3 } }));

			var changed = view.With(m => { m.Choice = new URText("new"); m.Maybe = null; });
			Assert.That(changed.Choice.Value, Is.EqualTo("new"));
			Assert.That(changed.ToValue().Maybe, Is.Null);
			Assert.That(changed.ToJsonValue()["Choice"], IsJson.EqualTo("new"));

			var prices = UnionReadConverters.URPrices.Default.ToReadOnly(JsonObject.Parse("{\"Items\":[\"3 EUR\"]}"));
			Assert.That(prices.With(m => m.Items = [ new URMoney(5) ]).ToValue().Items, Is.EqualTo(new[] { new URMoney(5) }));
		}

		[Test]
		public void Test_A_Case_Can_Hold_The_Union()
		{
			const string JSON = "{\"Children\":[1,{\"Children\":[2]}]}";
			foreach (var tree in new[] { CrystalJson.Deserialize<URTree>(JSON), UnionReadConverters.URTree.Default.Unpack(JsonValue.Parse(JSON)) })
			{
				var root = (URNode) tree.Value!;
				Assert.That(root.Children![0].Value, Is.EqualTo(1));
				Assert.That(((URNode) root.Children![1].Value!).Children![0].Value, Is.EqualTo(2));
			}
		}

		[Test]
		public void Test_A_Union_Can_Be_A_Class()
		{
			CheckRoundTrip(UnionReadConverters.URClassUnion.Default, new URClassUnion(42), "42");
			CheckRoundTrip(UnionReadConverters.URClassUnion.Default, new URClassUnion("hello"), "\"hello\"");
		}

		[Test]
		public void Test_Reads_What_System_Text_Json_Writes()
		{
			CheckReads(UnionReadConverters.URText.Default, STJ.JsonSerializer.Serialize(new URText("a")), "a");
			CheckReads(UnionReadConverters.URList.Default, STJ.JsonSerializer.Serialize(new URList([ "a" ])), new List<string> { "a" });
			CheckReads(UnionReadConverters.UREnum.Default, STJ.JsonSerializer.Serialize(new UREnum(DayOfWeek.Monday)), DayOfWeek.Monday);
			CheckReads(UnionReadConverters.URDuration.Default, STJ.JsonSerializer.Serialize(new URDuration(TimeSpan.FromSeconds(90))), TimeSpan.FromSeconds(90));
			CheckReads(UnionReadConverters.URBytes.Default, STJ.JsonSerializer.Serialize(new URBytes([ 1, 2, 3 ])), new byte[] { 1, 2, 3 });
			CheckReads(UnionReadConverters.URShapeOrCat.Default, STJ.JsonSerializer.Serialize<URShape>(new URCircle { Radius = 3 }), new URCircle { Radius = 3 });
		}

	}

}

#endif
