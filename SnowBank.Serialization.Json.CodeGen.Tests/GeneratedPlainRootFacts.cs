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
	using STJ = System.Text.Json.Serialization;

	#region Types...

	/// <summary>Type that lists its derived types, but not itself</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(PlainDog), "dog")]
	[STJ.JsonDerivedType(typeof(PlainPuppy), "puppy")]
	[STJ.JsonDerivedType(typeof(PlainCat), "cat")]
	[STJ.JsonDerivedType(typeof(PlainBird), "bird")]
	[STJ.JsonDerivedType(typeof(PlainOwl), "owl")]
	public class PlainAnimal
	{
		public string? Name { get; set; }

		public int NumLegs { get; set; }

		public PlainAnimal? Friend { get; set; }
	}

	public class PlainDog : PlainAnimal
	{
		public int BarkLevel { get; set; }
	}

	public sealed class PlainPuppy : PlainDog
	{
		public int AgeInDays { get; set; }
	}

	public sealed class PlainCat : PlainAnimal
	{
		public int MeowLevel { get; set; }
	}

	public abstract class PlainBird : PlainAnimal
	{
		public int WingSpan { get; set; }
	}

	public sealed class PlainOwl : PlainBird
	{
		public bool IsAwake { get; set; }
	}

	/// <summary>Type that is missing from the list of <see cref="PlainAnimal"/></summary>
	public sealed class PlainFish : PlainAnimal;

	/// <summary>Type that lists its derived types with <c>[JsonDerivedType]</c> only</summary>
	[STJ.JsonDerivedType(typeof(PlainWheel), "wheel")]
	public class PlainPart
	{
		public string? Name { get; set; }

		public required int Weight { get; set; }
	}

	public sealed class PlainWheel : PlainPart
	{
		public int Radius { get; set; }
	}

	/// <summary>Type with an integer discriminator, and with callbacks</summary>
	[STJ.JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
	[STJ.JsonDerivedType(typeof(PlainCircle), 1)]
	public record PlainShape
	{
		public string? Name { get; init; }

		[STJ.JsonIgnore]
		public List<string> Calls { get; } = [ ];

		[System.Runtime.Serialization.OnSerializing]
		public void BeforeWrite() => this.Calls.Add("before write");

		[System.Runtime.Serialization.OnSerialized]
		public void AfterWrite() => this.Calls.Add("after write");

		[System.Runtime.Serialization.OnDeserialized]
		public void AfterRead() => this.Calls.Add("after read");
	}

	public sealed record PlainCircle : PlainShape
	{
		public int Radius { get; init; }
	}

	/// <summary>Type whose derived type also lists its own derived types</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(PlainCar), "car")]
	public class PlainVehicle
	{
		public int NumWheels { get; set; }
	}

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(PlainTaxi), "taxi")]
	public class PlainCar : PlainVehicle
	{
		public int NumDoors { get; set; }
	}

	public sealed class PlainTaxi : PlainCar
	{
		public string? Company { get; set; }
	}

	/// <summary>Type that is created with the parameters of its constructor</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(PlainNote), "note")]
	public record PlainMessage(string Text);

	public sealed record PlainNote(string Text, string Author) : PlainMessage(Text);

	/// <summary>Type with a private constructor without parameters</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(PlainMemo), "memo")]
	public class PlainLetter
	{
		private PlainLetter() { }

		public PlainLetter(string text) => this.Text = text;

		public string? Text { get; set; }
	}

	public sealed class PlainMemo(string text) : PlainLetter(text);

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(PlainFile), "file")]
	public abstract class PlainItem
	{
		public string? Name { get; set; }
	}

	public sealed class PlainFile : PlainItem;

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(PlainUser), "user")]
	public interface IPlainOwner
	{
		string? Name { get; }
	}

	public sealed class PlainUser : IPlainOwner
	{
		public string? Name { get; set; }
	}

	/// <summary>Members with the same type in every position</summary>
	public class PlainHolder<T>
	{
		public T? One { get; set; }

		public List<T>? Many { get; set; }

		public T[]? Array { get; set; }

		public Dictionary<string, T>? ByName { get; set; }

		public List<List<T>>? Nested { get; set; }

		public Dictionary<string, List<T>>? Groups { get; set; }
	}

	public sealed class PlainAnimalHolder : PlainHolder<PlainAnimal>;

	#endregion

	#region Containers...

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(PlainAnimalHolder))]
	[CrystalSerializable(typeof(PlainPart))]
	[CrystalSerializable(typeof(PlainShape))]
	[CrystalSerializable(typeof(PlainVehicle))]
	[CrystalSerializable(typeof(PlainMessage))]
	[CrystalSerializable(typeof(PlainLetter))]
	[CrystalSerializable(typeof(PlainItem))]
	[CrystalSerializable(typeof(IPlainOwner))]
	public static partial class PlainRootConverters;

	[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
	[CrystalSerializable(typeof(PlainAnimalHolder))]
	public static partial class PlainRootWebConverters;

	#endregion

	/// <summary>Values of a type that lists its derived types with <c>[JsonDerivedType]</c>, but that does not list itself</summary>
	[TestFixture]
	[Parallelizable(ParallelScope.All)]
	public class GeneratedPlainRootFacts : SimpleTest
	{

		private static PlainAnimal MakeAnimal() => new() { Name = "Rex", NumLegs = 4, Friend = new() { Name = "Max", Friend = new PlainDog { Name = "Rex", BarkLevel = 7 } } };

		private static PlainAnimalHolder Fill(params PlainAnimal[] animals) => new()
		{
			One = animals[0],
			Many = [ ..animals ],
			Array = [ ..animals ],
			ByName = animals.Select(static (x, i) => (Key: $"Foo{i}", Value: x)).ToDictionary(static x => x.Key, static x => x.Value),
			Nested = [ [ ..animals ], [ ], [ ..animals ] ],
			Groups = new() { ["Bar"] = [ ..animals ] },
		};

		/// <summary>Describes the result of a call: the runtime type and the members of the value, or the type of the exception</summary>
		private static string Describe(Func<object?> call)
		{
			object? value;
			try
			{
				value = call();
			}
			catch (Exception e)
			{
				return $"throws {e.GetType().Name}";
			}
			return Describe(value);
		}

		private static string Describe(object? value) => value switch
		{
			null => "null",
			string or int or bool => $"{value}",
			System.Collections.IDictionary map => "{ " + string.Join(", ", map.Keys.Cast<object>().Select(key => $"{key}: {Describe(map[key])}")) + " }",
			System.Collections.IEnumerable items => "[ " + string.Join(", ", items.Cast<object?>().Select(Describe)) + " ]",
			_ => $"{value.GetType().Name}( " + string.Join(", ", value.GetType().GetProperties().Where(static p => p.Name != "Calls" && p.GetIndexParameters().Length == 0).OrderBy(static p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}: {Describe(p.GetValue(value))}")) + " )",
		};

		private static IEnumerable<CrystalJsonSettings> Settings()
		{
			yield return CrystalJsonSettings.Json;
			yield return CrystalJsonSettings.JsonCompact;
			yield return CrystalJsonSettings.Json.WithNullMembers();
			yield return CrystalJsonSettings.Json.WithoutDefaultValues();
			yield return CrystalJsonSettings.Json.Canonical();
			yield return CrystalJsonSettings.JsonReadOnly;
			yield return CrystalJsonSettings.DataContractCompat;
		}

		/// <summary>Compares a generated converter with the runtime serializer, in both directions</summary>
		private static void Verify<T>(T value, IJsonConverter<T> converter)
			where T : notnull
		{
			foreach (var resolver in new[] { null, PlainRootConverters.GetResolver() })
			{
				foreach (var settings in Settings())
				{
					var expected = JsonValue.Parse(CrystalJson.Serialize(value, settings));
					Assert.That(JsonValue.Parse(CrystalJson.Serialize(value, converter, settings, resolver)), Is.EqualTo(expected), $"text {settings}");
					var packed = converter.Pack(value, settings, resolver);
					Assert.That(packed, Is.EqualTo(JsonValue.FromValue(value, settings)), $"DOM {settings}");
					Assert.That(packed.IsReadOnly, Is.EqualTo(settings.ReadOnly), $"DOM {settings}");
				}
			}
			VerifyRead(converter, CrystalJson.Serialize(value));
		}

		/// <summary>Compares the value that a generated converter reads with the one that the runtime serializer reads</summary>
		/// <returns>Description of the value, or of the exception</returns>
		private static string VerifyRead<T>(IJsonConverter<T> converter, string json)
			where T : notnull
		{
			var expected = Describe(() => CrystalJson.Deserialize<T>(json));
			Assert.That(Describe(() => CrystalJson.Deserialize<T>(json, converter)), Is.EqualTo(expected), $"text {typeof(T).Name} {json}");
			Assert.That(Describe(() => converter.Unpack(JsonValue.Parse(json), null)), Is.EqualTo(expected), $"DOM {typeof(T).Name} {json}");
			Assert.That(Describe(() => CrystalJson.Deserialize<T>(json, null, PlainRootConverters.GetResolver())), Is.EqualTo(expected), $"resolver {typeof(T).Name} {json}");
			return expected;
		}

		[Test]
		public void Test_A_Plain_Value_Is_Written_Like_The_Runtime_Serializer()
		{
			var plain = MakeAnimal();
			using (Assert.EnterMultipleScope())
			{
				var expected = JsonObject.Create([ ("Name", "Rex"), ("NumLegs", 4) ]);
				var rex = new PlainAnimal { Name = "Rex", NumLegs = 4 };
				Assert.That(JsonValue.Parse(PlainRootConverters.PlainAnimal.ToJsonText(rex)), Is.EqualTo(expected));
				Assert.That(PlainRootConverters.PlainAnimal.Pack(rex), Is.EqualTo(expected));

				Verify(plain, PlainRootConverters.PlainAnimal.Default);
				Verify(Fill(plain), PlainRootConverters.PlainAnimalHolder.Default);
				Verify(Fill(new PlainDog { BarkLevel = 1 }, plain, new PlainPuppy { AgeInDays = 2 }, new PlainOwl { WingSpan = 3 }), PlainRootConverters.PlainAnimalHolder.Default);
				Verify(new PlainPart { Weight = 1 }, PlainRootConverters.PlainPart.Default);
				Verify(new PlainShape { Name = "Foo" }, PlainRootConverters.PlainShape.Default);
				Verify(new PlainLetter("Foo"), PlainRootConverters.PlainLetter.Default);
			}
		}

		/// <summary>Documents, and the value that both serializers read as a <see cref="PlainAnimal"/></summary>
		private static IEnumerable<TestCaseData> AnimalDocuments()
		{
			const string PLAIN = "PlainAnimal( Friend: null, Name: Rex, NumLegs: 0 )";
			yield return Case("""{ "Name": "Rex" }""", PLAIN, "no discriminator");
			yield return Case("""{ "$type": null, "Name": "Rex" }""", PLAIN, "null");
			yield return Case("""{ "$type": "nope", "Name": "Rex" }""", PLAIN, "unknown");
			yield return Case("""{ "$type": "DOG", "Name": "Rex" }""", PLAIN, "wrong case");
			yield return Case("""{ "$type": "", "Name": "Rex" }""", PLAIN, "empty");
			yield return Case("""{ "$type": 1, "Name": "Rex" }""", PLAIN, "number");
			yield return Case("""{ "$type": "dog", "Name": "Rex", "BarkLevel": 7 }""", "PlainDog( BarkLevel: 7, Friend: null, Name: Rex, NumLegs: 0 )", "derived type");
			yield return Case("""{ "$type": "puppy", "Name": "Rex" }""", "PlainPuppy( AgeInDays: 0, BarkLevel: 0, Friend: null, Name: Rex, NumLegs: 0 )", "derived type of a derived type");
			yield return Case("""{ "$type": "bird", "Name": "Rex" }""", "throws JsonBindingException", "abstract type");

			static TestCaseData Case(string json, string expected, string label) => new TestCaseData(json, expected).SetArgDisplayNames(label);
		}

		[TestCaseSource(nameof(AnimalDocuments))]
		public void Test_A_Plain_Value_Is_Read_Like_The_Runtime_Serializer(string json, string expected)
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(VerifyRead(PlainRootConverters.PlainAnimal.Default, json), Is.EqualTo(expected));

				foreach (var holder in new[] { $$"""{ "One": {{json}} }""", $$"""{ "Many": [ {{json}}, {{json}} ] }""", $$"""{ "Array": [ {{json}} ] }""", $$"""{ "ByName": { "Foo": {{json}} } }""", $$"""{ "Nested": [ [ ], [ {{json}} ] ] }""", $$"""{ "Groups": { "Bar": [ {{json}} ] } }""" })
				{
					Assert.That(VerifyRead(PlainRootConverters.PlainAnimalHolder.Default, holder), expected.StartsWith("throws") ? Is.EqualTo(expected) : Does.Contain(expected));
				}
			}
		}

		[Test]
		public void Test_A_Type_With_Only_JsonDerivedType_Reads_Back()
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(VerifyRead(PlainRootConverters.PlainPart.Default, """{ "Weight": 1 }"""), Is.EqualTo("PlainPart( Name: null, Weight: 1 )"));
				Assert.That(VerifyRead(PlainRootConverters.PlainPart.Default, """{ "$type": "nope", "Weight": 1 }"""), Is.EqualTo("PlainPart( Name: null, Weight: 1 )"));
				Assert.That(VerifyRead(PlainRootConverters.PlainPart.Default, """{ "Name": "Foo" }"""), Is.EqualTo("throws JsonBindingException"), "the required member is missing");
			}
		}

		[Test]
		public void Test_An_Integer_Discriminator_Can_Be_Written_As_A_String()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var kind in new[] { "1", "1.0", "\"1\"" })
				{
					Assert.That(VerifyRead(PlainRootConverters.PlainShape.Default, $$"""{ "kind": {{kind}}, "Radius": 2 }"""), Is.EqualTo("PlainCircle( Name: null, Radius: 2 )"));
				}
				foreach (var kind in new[] { "2", "\"2\"", "\"nope\"", "null" })
				{
					Assert.That(VerifyRead(PlainRootConverters.PlainShape.Default, $$"""{ "kind": {{kind}}, "Radius": 2 }"""), Is.EqualTo("PlainShape( Name: null )"));
				}
			}
		}

		[Test]
		public void Test_A_Derived_Type_That_Also_Lists_Derived_Types_Has_No_Discriminator()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var vehicle in new[] { new PlainVehicle { NumWheels = 2 }, new PlainCar { NumWheels = 4, NumDoors = 5 }, new PlainTaxi { NumDoors = 3, Company = "Foo" } })
				{
					Verify(vehicle, PlainRootConverters.PlainVehicle.Default);
					if (vehicle is PlainCar car) Verify(car, PlainRootConverters.PlainCar.Default);
				}
				Assert.That(PlainRootConverters.PlainVehicle.Pack(new PlainCar { NumWheels = 4, NumDoors = 5 }), Is.EqualTo(JsonObject.Create([ ("NumWheels", 4), ("NumDoors", 5) ])));

				foreach (var json in new[] { "{ }", """{ "$type": "car" }""", """{ "$type": "taxi" }""", """{ "$type": "nope" }""" })
				{
					VerifyRead(PlainRootConverters.PlainVehicle.Default, json);
					VerifyRead(PlainRootConverters.PlainCar.Default, json);
				}
			}
		}

		[Test]
		public void Test_A_Type_Without_A_Default_Constructor_Is_Read_Back()
		{
			using (Assert.EnterMultipleScope())
			{
				Verify(new PlainMessage("Foo"), PlainRootConverters.PlainMessage.Default);
				Verify(new PlainNote("Foo", "Bar"), PlainRootConverters.PlainMessage.Default);
				Assert.That(VerifyRead(PlainRootConverters.PlainMessage.Default, """{ "Text": "Foo" }"""), Is.EqualTo("PlainMessage( Text: Foo )"));
				Assert.That(VerifyRead(PlainRootConverters.PlainMessage.Default, """{ "$type": "nope", "Text": "Foo" }"""), Is.EqualTo("PlainMessage( Text: Foo )"));
				Assert.That(VerifyRead(PlainRootConverters.PlainMessage.Default, """{ "$type": "note", "Text": "Foo", "Author": "Bar" }"""), Is.EqualTo("PlainNote( Author: Bar, Text: Foo )"));
			}
		}

		[Test]
		public void Test_An_Abstract_Type_Is_Not_Read_Without_A_Discriminator()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var json in new[] { """{ "Name": "Foo" }""", """{ "$type": null, "Name": "Foo" }""", """{ "$type": "nope", "Name": "Foo" }""" })
				{
					Assert.That(VerifyRead(PlainRootConverters.PlainItem.Default, json), Is.EqualTo("throws JsonBindingException"));
					Assert.That(VerifyRead(PlainRootConverters.IPlainOwner.Default, json), Is.EqualTo("throws JsonBindingException"));
				}
				Assert.That(VerifyRead(PlainRootConverters.PlainItem.Default, """{ "$type": "file", "Name": "Foo" }"""), Is.EqualTo("PlainFile( Name: Foo )"));
				Assert.That(VerifyRead(PlainRootConverters.IPlainOwner.Default, """{ "$type": "user", "Name": "Foo" }"""), Is.EqualTo("PlainUser( Name: Foo )"));
			}
		}

		[Test]
		public void Test_A_Derived_Type_Is_Read_When_It_Is_The_Declared_Type()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var json in new[] { """{ "Name": "Foo" }""", """{ "$type": "nope", "Name": "Foo" }""" })
				{
					Assert.That(CrystalJson.Deserialize<PlainDog>(json), Is.TypeOf<PlainDog>().With.Property("Name").EqualTo("Foo"));
					Assert.That(PlainRootConverters.PlainDog.Deserialize(json), Is.TypeOf<PlainDog>().With.Property("Name").EqualTo("Foo"));
					Assert.That(VerifyRead(PlainRootConverters.PlainBird.Default, json), Is.EqualTo("throws JsonBindingException"));
					Assert.That(() => PlainRootConverters.PlainBird.Deserialize(json), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("PlainBird"));
				}
				Assert.That(PlainRootConverters.PlainDog.Deserialize("""{ "$type": "dog" }"""), Is.TypeOf<PlainDog>());
				Assert.That(PlainRootConverters.PlainDog.Deserialize("""{ "$type": "puppy" }"""), Is.TypeOf<PlainPuppy>());
				Assert.That(PlainRootConverters.PlainBird.Deserialize("""{ "$type": "owl" }"""), Is.TypeOf<PlainOwl>());
			}
		}

		[Test]
		public void Test_A_Derived_Type_Missing_From_The_List_Is_Not_Written()
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(() => CrystalJson.Serialize<PlainAnimal>(new PlainFish()), Throws.InstanceOf<InvalidOperationException>());
				Assert.That(() => PlainRootConverters.PlainAnimal.ToJsonText(new PlainFish()), Throws.InstanceOf<JsonSerializationException>().With.Message.Contains("PlainFish"));
				Assert.That(() => PlainRootConverters.PlainAnimal.Pack(new PlainFish()), Throws.InstanceOf<JsonSerializationException>().With.Message.Contains("PlainFish"));
			}
		}

		[Test]
		public void Test_The_Members_Of_A_Plain_Value_Follow_The_Naming_Policy()
		{
			var expected = JsonValue.Parse("""{ "name": "Rex", "numLegs": 4, "friend": { "name": "Max", "numLegs": 0, "friend": { "$type": "dog", "name": "Rex", "numLegs": 0, "barkLevel": 7 } } }""");
			var holder = Fill(MakeAnimal());
			var packed = PlainRootWebConverters.PlainAnimalHolder.Pack(holder);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonValue.Parse(PlainRootWebConverters.PlainAnimalHolder.ToJsonText(holder)), Is.EqualTo(packed));
				Assert.That(packed["one"], Is.EqualTo(expected));
				Assert.That(packed["array"][0], Is.EqualTo(expected));
				Assert.That(packed["byName"]["Foo0"], Is.EqualTo(expected));
				Assert.That(packed["nested"][2][0], Is.EqualTo(expected));
				Assert.That(packed["groups"]["Bar"][0], Is.EqualTo(expected));
				Assert.That(Describe(PlainRootWebConverters.PlainAnimalHolder.Unpack(packed)), Is.EqualTo(Describe(holder)));
			}
		}

		[Test]
		public void Test_The_Callbacks_Of_A_Plain_Value_Run_Once()
		{
			var shape = new PlainShape { Name = "Foo" };
			_ = PlainRootConverters.PlainShape.ToJsonText(shape);
			Assert.That(shape.Calls, Is.EqualTo(new[] { "before write", "after write" }));
			_ = PlainRootConverters.PlainShape.Pack(shape);
			Assert.That(shape.Calls, Is.EqualTo(new[] { "before write", "after write", "before write", "after write" }));
			Assert.That(PlainRootConverters.PlainShape.Deserialize("""{ "Name": "Foo" }""").Calls, Is.EqualTo(new[] { "after read" }));
		}

		[Test]
		public void Test_A_Cycle_Through_A_Plain_Value_Throws()
		{
			var animal = new PlainAnimal();
			animal.Friend = new PlainDog { Friend = animal };
			using (Assert.EnterMultipleScope())
			{
				Assert.That(() => PlainRootConverters.PlainAnimal.ToJsonText(animal), Throws.InstanceOf<JsonSerializationException>());
				Assert.That(() => PlainRootConverters.PlainAnimal.Pack(animal), Throws.InstanceOf<JsonSerializationException>());
			}
		}

		[Test]
		public void Test_The_Proxies_Of_A_Plain_Value()
		{
			var proxy = PlainRootConverters.PlainAnimalHolder.ToReadOnly(Fill(MakeAnimal()));
			var writable = proxy.ToMutable();
			writable.One.Name = "Bob";
			using (Assert.EnterMultipleScope())
			{
				Assert.That(proxy.One.Name, Is.EqualTo("Rex"));
				Assert.That(Describe(proxy.One.ToValue()), Is.EqualTo(Describe(MakeAnimal())));
				Assert.That(writable.One.ToValue(), Is.TypeOf<PlainAnimal>().With.Property("Name").EqualTo("Bob"));
			}
		}

		[Test]
		public void Test_Polymorphic_Types_Compile_At_The_Language_Floor()
		{
			const string SOURCE = """
				using System.Text.Json.Serialization;
				using SnowBank.Data;
				using SnowBank.Data.Json;

				namespace Probe
				{
					[JsonPolymorphic, JsonDerivedType(typeof(Dog), "dog"), JsonDerivedType(typeof(Bird), "bird"), JsonDerivedType(typeof(Owl), "2")]
					public class Animal { public string? Name { get; set; } public Animal? Friend { get; set; } }
					public class Dog : Animal { public int A { get; set; } }
					public abstract class Bird : Animal { public int B { get; set; } }
					public class Owl : Bird { public int C { get; set; } }

					[JsonDerivedType(typeof(Circle), 1)]
					public record Shape { public int A { get; init; } }
					public record Circle : Shape { public int B { get; init; } }

					[JsonPolymorphic, JsonDerivedType(typeof(Note), "note")]
					public record Message(string Text);
					public record Note(string Text, string Author) : Message(Text);

					[JsonPolymorphic, JsonDerivedType(typeof(Pen), "pen")]
					public class Tool { public int A { get; set; } }
					public abstract class Pen : Tool { public int B { get; set; } }

					[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
					[CrystalSerializable(typeof(Animal))]
					[CrystalSerializable(typeof(Shape))]
					[CrystalSerializable(typeof(Message))]
					[CrystalSerializable(typeof(Tool))]
					public static partial class Converters { }
				}
				""";
			using (Assert.EnterMultipleScope())
			{
				foreach (var options in new[] { GeneratorProbeHarness.ParseOptions, GeneratorProbeHarness.FloorParseOptions })
				{
					var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(GeneratorProbeHarness.Compile(SOURCE, options), options);
					Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty);
					Assert.That(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, options.LanguageVersion.ToString());
				}
			}
		}
	}

}
