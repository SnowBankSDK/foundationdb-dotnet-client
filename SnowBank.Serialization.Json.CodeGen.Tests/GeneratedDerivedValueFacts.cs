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
	using System.Runtime.Serialization;
	using Microsoft.CodeAnalysis;

	#region Types...

	/// <summary>Type with derived types, and without any attribute that lists them</summary>
	public class DerivedAnimal
	{
		public int NumLegs { get; set; }

		[JsonProperty("Kind_Name")]
		public string? Species { get; set; }

		public DerivedTag? HomeTag { get; set; }

		public List<DerivedAnimal>? Friends { get; set; }

		public Dictionary<string, int>? Scores { get; set; }
	}

	public sealed class DerivedTag
	{
		public string? LabelText { get; set; }
	}

	/// <summary>Type that is not registered in any container</summary>
	public class DerivedDog : DerivedAnimal
	{
		public int BarkLevel { get; set; }

		[JsonProperty("Owner_Name")]
		public string? Owner { get; set; }

		public DerivedTag? NeckTag { get; set; }
	}

#pragma warning disable CJSON0025 // one of the containers has its own format for this type

	/// <summary>Type that is registered in the containers</summary>
	public class DerivedCat : DerivedAnimal
	{
		public int MeowLevel { get; set; }
	}

#pragma warning restore CJSON0025

	/// <summary>Type that is registered in the containers, and that derives from another registered type</summary>
	public class DerivedLion : DerivedCat
	{
		public int RoarLevel { get; set; }
	}

	/// <summary>Type that is not registered, and that derives from a registered type</summary>
	public sealed class DerivedPuma : DerivedCat
	{
		public int JumpLevel { get; set; }
	}

	/// <summary>Type that is not registered, and that writes its own format</summary>
	public sealed class DerivedFish : DerivedAnimal, IJsonSerializable, IJsonPackable
	{
		public void JsonSerialize(CrystalJsonWriter writer) => writer.WriteValue("fish");

		public JsonValue JsonPack(CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver) => "fish";
	}

	/// <summary>Type that is not registered, and that has callbacks</summary>
	public sealed class DerivedBird : DerivedAnimal
	{
		[System.Text.Json.Serialization.JsonIgnore]
		public List<string> Calls { get; } = [ ];

		[OnSerializing]
		public void Before() => this.Calls.Add("before");

		[OnSerialized]
		public void After() => this.Calls.Add("after");
	}

	public abstract class DerivedShape
	{
		public int NumSides { get; set; }
	}

	public sealed class DerivedSquare : DerivedShape
	{
		public int SideLength { get; set; }
	}

	public interface IDerivedNamed
	{
		string? FirstName { get; }
	}

	public interface IDerivedPerson : IDerivedNamed
	{
		int BirthYear { get; }
	}

	/// <summary>Type that is not registered</summary>
	public sealed class DerivedEmployee : IDerivedPerson
	{
		public string? FirstName { get; set; }

		public int BirthYear { get; set; }

		public string? JobTitle { get; set; }
	}

	/// <summary>Type that is not registered, and that writes its own format</summary>
	public sealed class DerivedGhost : IDerivedPerson, IJsonSerializable, IJsonPackable
	{
		public string? FirstName => "Casper";

		public int BirthYear => 1945;

		public void JsonSerialize(CrystalJsonWriter writer) => writer.WriteValue("ghost");

		public JsonValue JsonPack(CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver) => "ghost";
	}

	/// <summary>Value type that is registered in the containers</summary>
	public struct DerivedBadge : IDerivedPerson
	{
		public string? FirstName { get; set; }

		public int BirthYear { get; set; }
	}

#pragma warning disable CJSON0023 // DerivedShape and IDerivedPerson do not declare their derived types

	public abstract class DerivedHolder<T>
	{
		public T? One { get; set; }

		public List<T>? Many { get; set; }

		public T[]? Array { get; set; }

		public Dictionary<string, T>? ByName { get; set; }

		public List<List<T>>? Nested { get; set; }

		public Dictionary<string, List<T>>? Groups { get; set; }
	}

#pragma warning restore CJSON0023

	public sealed class DerivedAnimalHolder : DerivedHolder<DerivedAnimal>;

	public sealed class DerivedShapeHolder : DerivedHolder<DerivedShape>;

	public sealed class DerivedPersonHolder : DerivedHolder<IDerivedPerson>;

	#endregion

	#region Containers...

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(DerivedAnimalHolder))]
	[CrystalSerializable(typeof(DerivedShapeHolder))]
	[CrystalSerializable(typeof(DerivedPersonHolder))]
	[CrystalSerializable(typeof(DerivedCat))]
	[CrystalSerializable(typeof(DerivedLion))]
	[CrystalSerializable(typeof(DerivedBadge))]
	public static partial class DerivedValueConverters;

	[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
	[CrystalSerializable(typeof(DerivedAnimalHolder))]
	[CrystalSerializable(typeof(DerivedShapeHolder))]
	[CrystalSerializable(typeof(DerivedPersonHolder))]
	[CrystalSerializable(typeof(DerivedCat))]
	[CrystalSerializable(typeof(DerivedLion))]
	[CrystalSerializable(typeof(DerivedBadge))]
	public static partial class DerivedValueWebConverters;

	/// <summary>Container with its own format for a derived type</summary>
	[CrystalJsonConverter]
	[CrystalSerializable(typeof(DerivedAnimalHolder))]
	[CrystalSerializable(typeof(SnowBank.Serialization.Json.CodeGen.Tests.DerivedCat))]
	public static partial class DerivedValueHookConverters
	{
		public static partial class DerivedCat
		{
			public static void Serialize(CrystalJsonWriter writer, SnowBank.Serialization.Json.CodeGen.Tests.DerivedCat instance) => writer.WriteValue("cat");

			public static JsonValue Pack(SnowBank.Serialization.Json.CodeGen.Tests.DerivedCat instance, CrystalJsonSettings? settings = default, ICrystalJsonTypeResolver? resolver = default) => "cat";
		}
	}

	#endregion

	/// <summary>Values whose runtime type derives from the type of the generated converter, when no attribute lists the derived types</summary>
	[TestFixture]
	[Parallelizable(ParallelScope.All)]
	public class GeneratedDerivedValueFacts : SimpleTest
	{

		private static THolder Fill<THolder, T>(T value)
			where THolder : DerivedHolder<T>, new()
			=> new()
			{
				One = value,
				Many = [ value, value ],
				Array = [ value ],
				ByName = new() { ["Foo"] = value },
				Nested = [ [ value ], [ value, value ] ],
				Groups = new() { ["Bar"] = [ value ] },
			};

		private static DerivedDog MakeDog() => new()
		{
			NumLegs = 4,
			Species = "dog",
			HomeTag = new() { LabelText = "home" },
			Friends = [ new() { NumLegs = 2 }, new DerivedDog { NumLegs = 3, BarkLevel = 1 }, new DerivedLion { NumLegs = 4, RoarLevel = 9 } ],
			Scores = new() { ["Speed"] = 5 },
			BarkLevel = 7,
			Owner = "Alice",
			NeckTag = new() { LabelText = "neck" },
		};

		private static IEnumerable<TestCaseData> Animals()
		{
			yield return new TestCaseData(new DerivedAnimal { NumLegs = 2, Species = "none" }).SetArgDisplayNames("base type");
			yield return new TestCaseData(MakeDog()).SetArgDisplayNames("not registered");
			yield return new TestCaseData(new DerivedCat { NumLegs = 4, MeowLevel = 3 }).SetArgDisplayNames("registered");
			yield return new TestCaseData(new DerivedLion { NumLegs = 4, MeowLevel = 3, RoarLevel = 8 }).SetArgDisplayNames("registered below another registered type");
			yield return new TestCaseData(new DerivedPuma { NumLegs = 4, MeowLevel = 3, JumpLevel = 8 }).SetArgDisplayNames("not registered below a registered type");
			yield return new TestCaseData(new DerivedFish { NumLegs = 0 }).SetArgDisplayNames("own format");
		}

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

		/// <summary>Compares the output of a generated converter with the output of the runtime serializer</summary>
		private static void VerifyWrite<THolder>(THolder holder, IJsonConverter<THolder> converter, CrystalJsonSettings settings, ICrystalJsonTypeResolver? resolver = null)
		{
			var expected = JsonValue.Parse(CrystalJson.Serialize(holder, settings));
			var text = CrystalJson.Serialize(holder, converter, settings, resolver);
			Assert.That(JsonValue.Parse(text), Is.EqualTo(expected), $"text {settings}");
			var packed = converter.Pack(holder, settings, resolver);
			Assert.That(JsonValue.Parse(packed.ToJsonText()), Is.EqualTo(JsonValue.Parse(JsonValue.FromValue(holder, settings).ToJsonText())), "DOM");
			if (settings.ReadOnly) Assert.That(packed.IsReadOnly, Is.True);
		}

		[TestCaseSource(nameof(Animals))]
		public void Test_A_Derived_Value_Is_Written_Like_The_Runtime_Serializer(DerivedAnimal animal)
		{
			var holder = Fill<DerivedAnimalHolder, DerivedAnimal>(animal);
			using (Assert.EnterMultipleScope())
			{
				foreach (var settings in Settings())
				{
					// the runtime serializer calls JsonSerialize in this form of a dictionary, and writes the members everywhere else
					if (animal is DerivedFish && settings.DictionariesAsPairArrays) continue;

					VerifyWrite(holder, DerivedValueConverters.DerivedAnimalHolder.Default, settings);
					VerifyWrite(holder, DerivedValueConverters.DerivedAnimalHolder.Default, settings, DerivedValueConverters.GetResolver());
					VerifyWrite(animal, DerivedValueConverters.DerivedAnimal.Default, settings);
				}
			}
		}

		[Test]
		public void Test_A_Derived_Value_Has_All_Its_Members()
		{
			var json = DerivedValueConverters.DerivedAnimal.ToJsonText(new DerivedDog { NumLegs = 4, BarkLevel = 7 });
			Assert.That(JsonValue.Parse(json), Is.EqualTo(JsonObject.Create([ ("NumLegs", 4), ("BarkLevel", 7) ])));
		}

		[Test]
		public void Test_A_Derived_Value_Of_An_Abstract_Type_Is_Written_Like_The_Runtime_Serializer()
		{
			var shapes = Fill<DerivedShapeHolder, DerivedShape>(new DerivedSquare { NumSides = 4, SideLength = 2 });
			var people = Fill<DerivedPersonHolder, IDerivedPerson>(new DerivedEmployee { FirstName = "Alice", BirthYear = 1990, JobTitle = "Pilot" });
			var ghosts = Fill<DerivedPersonHolder, IDerivedPerson>(new DerivedGhost());
			var badges = Fill<DerivedPersonHolder, IDerivedPerson>(new DerivedBadge { FirstName = "Bob", BirthYear = 1980 });
			using (Assert.EnterMultipleScope())
			{
				foreach (var settings in Settings())
				{
					VerifyWrite(shapes, DerivedValueConverters.DerivedShapeHolder.Default, settings);
					VerifyWrite(people, DerivedValueConverters.DerivedPersonHolder.Default, settings);
					VerifyWrite(ghosts, DerivedValueConverters.DerivedPersonHolder.Default, settings);
					VerifyWrite(badges, DerivedValueConverters.DerivedPersonHolder.Default, settings);
				}
				Assert.That(DerivedValueConverters.DerivedShapeHolder.ToJsonText(shapes), Does.Contain("SideLength"));
				Assert.That(DerivedValueConverters.DerivedPersonHolder.ToJsonText(people), Does.Contain("JobTitle"));
			}
		}

		[Test]
		public void Test_A_Derived_Value_Is_Read_As_The_Declared_Type()
		{
			var holder = Fill<DerivedAnimalHolder, DerivedAnimal>(MakeDog());
			var json = DerivedValueConverters.DerivedAnimalHolder.ToJsonText(holder);
			var expected = CrystalJson.Deserialize<DerivedAnimalHolder>(json);
			var decoded = DerivedValueConverters.DerivedAnimalHolder.Deserialize(json);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(decoded.One, Is.TypeOf<DerivedAnimal>());
				Assert.That(decoded.One!.NumLegs, Is.EqualTo(4));
				Assert.That(decoded.Nested![1][0], Is.TypeOf<DerivedAnimal>());
				Assert.That(JsonValue.FromValue(decoded), Is.EqualTo(JsonValue.FromValue(expected)));
			}
		}

		[Test]
		public void Test_A_Derived_Value_Of_An_Abstract_Type_Cannot_Be_Read()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var json in new[] { """{ "One": { "NumSides": 4 } }""", """{ "Many": [ { } ] }""", """{ "Array": [ { } ] }""", """{ "ByName": { "a": { } } }""", """{ "Nested": [ [ { } ] ] }""", """{ "Groups": { "a": [ { } ] } }""" })
				{
					Assert.That(() => CrystalJson.Deserialize<DerivedShapeHolder>(json), Throws.InstanceOf<JsonBindingException>(), $"runtime {json}");
					Assert.That(() => DerivedValueConverters.DerivedShapeHolder.Deserialize(json), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("DerivedShape"), json);
					Assert.That(() => DerivedValueConverters.DerivedPersonHolder.Deserialize(json), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("IDerivedPerson"), json);
				}

				// there is nothing to create
				Assert.That(DerivedValueConverters.DerivedShapeHolder.Deserialize("""{ "One": null, "Many": [ ] }""").Many, Is.Empty);
			}
		}

		[Test]
		public void Test_The_Members_Of_A_Derived_Value_Follow_The_Naming_Policy()
		{
			var expected = JsonValue.Parse("""
				{
					"numLegs": 4, "Kind_Name": "dog", "homeTag": { "labelText": "home" }, "scores": { "Speed": 5 },
					"friends": [ { "numLegs": 2 }, { "numLegs": 3, "barkLevel": 1 }, { "numLegs": 4, "meowLevel": 0, "roarLevel": 9 } ],
					"barkLevel": 7, "Owner_Name": "Alice", "neckTag": { "labelText": "neck" }
				}
				""");
			var dog = MakeDog();
			var holder = Fill<DerivedAnimalHolder, DerivedAnimal>(dog);
			var resolver = DerivedValueWebConverters.GetResolver();
			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonValue.Parse(DerivedValueWebConverters.DerivedAnimal.ToJsonText(dog)), Is.EqualTo(expected));
				Assert.That(DerivedValueWebConverters.DerivedAnimal.Pack(dog), Is.EqualTo(expected));
				Assert.That(DerivedValueWebConverters.DerivedAnimal.Pack(dog, resolver: resolver), Is.EqualTo(expected));
				Assert.That(JsonValue.Parse(CrystalJson.Serialize(dog, DerivedValueWebConverters.DerivedAnimal.Default, null, resolver)), Is.EqualTo(expected));
				Assert.That(JsonValue.Parse(CrystalJson.Serialize(dog, DerivedValueWebConverters.DerivedAnimal.Default, CrystalJsonSettings.Json.Canonical())), Is.EqualTo(expected));

				var packed = DerivedValueWebConverters.DerivedAnimalHolder.Pack(holder);
				Assert.That(JsonValue.Parse(DerivedValueWebConverters.DerivedAnimalHolder.ToJsonText(holder)), Is.EqualTo(packed));
				Assert.That(packed["one"], Is.EqualTo(expected));
				Assert.That(packed["many"][1], Is.EqualTo(expected));
				Assert.That(packed["byName"]["Foo"], Is.EqualTo(expected));
				Assert.That(packed["nested"][1][1], Is.EqualTo(expected));
				Assert.That(packed["groups"]["Bar"][0], Is.EqualTo(expected));

				// the members of the declared type are found by the converter that wrote them
				var decoded = DerivedValueWebConverters.DerivedAnimal.Unpack(expected)!;
				Assert.That(decoded.NumLegs, Is.EqualTo(4));
				Assert.That(decoded.Species, Is.EqualTo("dog"));
				Assert.That(decoded.HomeTag?.LabelText, Is.EqualTo("home"));
				Assert.That(decoded.Scores, Is.EqualTo(dog.Scores));
				Assert.That(decoded.Friends?.Select(static x => x.NumLegs), Is.EqualTo(new[] { 2, 3, 4 }));

				Assert.That(DerivedValueWebConverters.DerivedShape.Pack(new DerivedSquare { NumSides = 4, SideLength = 2 }), Is.EqualTo(JsonObject.Create([ ("numSides", 4), ("sideLength", 2) ])));
				Assert.That(DerivedValueWebConverters.IDerivedPerson.Pack(new DerivedEmployee { FirstName = "Alice", BirthYear = 1990 }), Is.EqualTo(JsonObject.Create([ ("firstName", "Alice"), ("birthYear", 1990) ])));
				Assert.That(DerivedValueWebConverters.IDerivedPerson.Pack(new DerivedBadge { FirstName = "Bob", BirthYear = 1980 }), Is.EqualTo(JsonObject.Create([ ("firstName", "Bob"), ("birthYear", 1980) ])));
			}

			// the policy of the container does not change the output of the same type outside of it
			Assert.That(JsonValue.FromValue(new DerivedDog { BarkLevel = 1 }), Is.EqualTo(JsonObject.Create([ ("NumLegs", 0), ("BarkLevel", 1) ])));
		}

		[Test]
		public void Test_The_Values_After_A_Derived_Value_Have_The_Settings_Of_The_Writer()
		{
			var writer = new CrystalJsonWriter(0, CrystalJsonSettings.JsonCompact, CrystalJson.DefaultResolver);
			var state = writer.BeginArray();
			writer.WriteFieldSeparator();
			DerivedValueWebConverters.DerivedAnimal.Default.Serialize(writer, new DerivedDog { BarkLevel = 1 });
			writer.WriteFieldSeparator();
			Assert.That(() => DerivedValueWebConverters.DerivedAnimal.Default.Serialize(writer, new DerivedThrowing()), Throws.Exception);
			Assert.That(writer.Settings, Is.EqualTo(CrystalJsonSettings.JsonCompact));
		}

		private sealed class DerivedThrowing : DerivedAnimal
		{
			public int Value => throw new InvalidOperationException("no value");
		}

		[Test]
		public void Test_A_Registered_Derived_Type_Is_Written_By_Its_Converter()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var cat in new DerivedAnimal[] { new DerivedCat(), new DerivedLion() })
				{
					var holder = Fill<DerivedAnimalHolder, DerivedAnimal>(cat);
					var expected = JsonValue.Parse("""{ "One": "cat", "Many": [ "cat", "cat" ], "Array": [ "cat" ], "ByName": { "Foo": "cat" }, "Nested": [ [ "cat" ], [ "cat", "cat" ] ], "Groups": { "Bar": [ "cat" ] } }""");
					Assert.That(JsonValue.Parse(DerivedValueHookConverters.DerivedAnimalHolder.ToJsonText(holder)), Is.EqualTo(expected));
					Assert.That(DerivedValueHookConverters.DerivedAnimalHolder.Pack(holder), Is.EqualTo(expected));
				}
			}
		}

		[Test]
		public void Test_The_Callbacks_Of_A_Derived_Value_Run_Once()
		{
			var bird = new DerivedBird();
			_ = DerivedValueConverters.DerivedAnimal.ToJsonText(bird);
			Assert.That(bird.Calls, Is.EqualTo(new[] { "before", "after" }));
			_ = DerivedValueConverters.DerivedAnimal.Pack(bird);
			Assert.That(bird.Calls, Is.EqualTo(new[] { "before", "after", "before", "after" }));
		}

		[Test]
		public void Test_A_Cycle_Through_A_Derived_Value_Throws()
		{
			var dog = new DerivedDog();
			dog.Friends = [ new DerivedAnimal { Friends = [ dog ] } ];
			using (Assert.EnterMultipleScope())
			{
				foreach (var resolver in new[] { null, DerivedValueConverters.GetResolver() })
				{
					foreach (var settings in new[] { CrystalJsonSettings.Json, CrystalJsonSettings.Json.WithoutObjectTracking() })
					{
						Assert.That(() => CrystalJson.Serialize(dog, DerivedValueConverters.DerivedAnimal.Default, settings, resolver), Throws.InstanceOf<JsonSerializationException>());
						Assert.That(() => DerivedValueConverters.DerivedAnimal.Pack(dog, settings, resolver), Throws.InstanceOf<JsonSerializationException>());
						Assert.That(() => DerivedValueConverters.DerivedAnimal.Pack(dog.Friends[0], settings, resolver), Throws.InstanceOf<JsonSerializationException>());
					}
				}
			}
		}

		[Test]
		public void Test_The_Proxies_Of_An_Abstract_Type_Expose_The_Declared_Members()
		{
			var shapes = Fill<DerivedShapeHolder, DerivedShape>(new DerivedSquare { NumSides = 4, SideLength = 2 });
			var proxy = DerivedValueConverters.DerivedShapeHolder.ToReadOnly(shapes);
			var writable = DerivedValueConverters.DerivedShapeHolder.ToMutable(shapes);
			writable.One.NumSides = 5;
			using (Assert.EnterMultipleScope())
			{
				Assert.That(proxy.One.NumSides, Is.EqualTo(4));
				Assert.That(proxy.One.ToJsonValue(), Is.EqualTo(JsonObject.Create([ ("NumSides", 4), ("SideLength", 2) ])));
				Assert.That(() => proxy.One.ToValue(), Throws.InstanceOf<JsonBindingException>());
				Assert.That(writable.ToJsonValue()["One"], Is.EqualTo(JsonObject.Create([ ("NumSides", 5), ("SideLength", 2) ])));
			}
		}

		[Test]
		public void Test_A_Derived_Type_Missing_From_The_Declared_List_Is_Not_Written()
		{
			var hexagon = new ItemHexagon { Radius = 1 };
			using (Assert.EnterMultipleScope())
			{
				Assert.That(() => CrystalJson.Serialize<ItemShape>(hexagon), Throws.Exception);
				Assert.That(() => ItemShapeConverters.ItemShape.ToJsonText(hexagon), Throws.Exception);
				Assert.That(() => ItemShapeConverters.ItemShape.Pack(hexagon), Throws.Exception);
				Assert.That(() => ItemShapeConverters.ItemCircle.ToJsonText(hexagon), Throws.Exception);
				Assert.That(() => ItemShapeConverters.ItemCircle.Pack(hexagon), Throws.Exception);
			}
		}

		private sealed record ItemHexagon : ItemCircle;

		[Test]
		public void Test_Abstract_Types_Compile_At_The_Language_Floor()
		{
			const string SOURCE = """
				using System.Collections.Generic;
				using SnowBank.Data;
				using SnowBank.Data.Json;

				namespace Probe
				{
					public abstract class Shape { public int A { get; set; } public abstract int B { get; } }
					public interface INamed { string? Name { get; set; } }
					public interface IPerson : INamed { int Age { get; } }
					public abstract class Box<T> { public T? Value { get; set; } }
					public class Open { public int A { get; set; } }
					public class Closed : Open, IPerson { public string? Name { get; set; } public int Age { get; set; } }
					public struct Badge : IPerson { public string? Name { get; set; } public int Age { get; set; } }

					public class Root
					{
						public Shape? One { get; set; }
						public List<IPerson>? People { get; set; }
						public Dictionary<string, INamed[]>? Named { get; set; }
						public List<Box<int>>? Boxes { get; set; }
						public Open? Open { get; set; }
						public Closed? Closed { get; set; }
						public Badge Badge { get; set; }
					}

					[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
					[CrystalSerializable(typeof(Root))]
					[CrystalSerializable(typeof(Shape))]
					[CrystalSerializable(typeof(INamed))]
					public static partial class Converters { }
				}
				""";
			using (Assert.EnterMultipleScope())
			{
				foreach (var options in new[] { GeneratorProbeHarness.ParseOptions, GeneratorProbeHarness.FloorParseOptions })
				{
					var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(GeneratorProbeHarness.Compile(SOURCE, options), options);
					Assert.That(diagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning).Select(static d => d.Id), Is.All.EqualTo("CJSON0023"));
					Assert.That(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty, options.LanguageVersion.ToString());
				}
			}
		}

	}

}
