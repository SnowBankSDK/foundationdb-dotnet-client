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
	using System.Collections;
	using System.Collections.Frozen;
	using System.Collections.Immutable;
	using Microsoft.CodeAnalysis;
	using NodaTime;

	#region Types...

	/// <summary>Types that are declared inside another type</summary>
	public static class ItemHost
	{
		public sealed record Inner
		{
			public string? FirstName { get; set; }
		}

		public sealed record Leaf
		{
			public int DeepValue { get; set; }
		}
	}

	public sealed record ItemPart
	{
		public string? ItemName { get; set; }
	}

	public record struct ItemPoint
	{
		public int PosX { get; set; }
	}

	public sealed record ItemBox<T>
	{
		public T? BoxValue { get; set; }

		public ItemHost.Leaf? TheLeaf { get; set; }
	}

	/// <summary>Collection whose items have the type of the collection</summary>
	public sealed class ItemTree : List<ItemTree>;

	/// <summary>Dictionary whose values have the type of the dictionary</summary>
	public sealed class ItemMap : Dictionary<string, ItemMap>;

	/// <summary>Dictionary that implements the generic interface only</summary>
	public sealed class ItemRegistry : IDictionary<int, ItemPart?>
	{
		private Dictionary<int, ItemPart?> Items { get; } = [ ];

		public ItemPart? this[int key] { get => this.Items[key]; set => this.Items[key] = value; }

		public ICollection<int> Keys => this.Items.Keys;

		public ICollection<ItemPart?> Values => this.Items.Values;

		public int Count => this.Items.Count;

		public bool IsReadOnly => false;

		public void Add(int key, ItemPart? value) => this.Items.Add(key, value);

		public void Add(KeyValuePair<int, ItemPart?> item) => this.Items.Add(item.Key, item.Value);

		public void Clear() => this.Items.Clear();

		public bool Contains(KeyValuePair<int, ItemPart?> item) => this.Items.Contains(item);

		public bool ContainsKey(int key) => this.Items.ContainsKey(key);

		public void CopyTo(KeyValuePair<int, ItemPart?>[] array, int arrayIndex) => ((ICollection<KeyValuePair<int, ItemPart?>>) this.Items).CopyTo(array, arrayIndex);

		public bool Remove(int key) => this.Items.Remove(key);

		public bool Remove(KeyValuePair<int, ItemPart?> item) => this.Items.Remove(item.Key);

		public bool TryGetValue(int key, out ItemPart? value) => this.Items.TryGetValue(key, out value);

		public IEnumerator<KeyValuePair<int, ItemPart?>> GetEnumerator() => this.Items.GetEnumerator();

		IEnumerator IEnumerable.GetEnumerator() => this.Items.GetEnumerator();
	}

	/// <summary>Writes an enum as an object</summary>
	public sealed class ItemLevelConverter : IJsonMemberConverter<ItemLevel>
	{
		public JsonValue Pack(ref CrystalJsonPackContext context, ItemLevel value) => JsonObject.Create([ ("level", (int) value) ]);

		public ItemLevel Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => (ItemLevel) value["level"].Required<int>();
	}

	[JsonConvertWith(typeof(ItemLevelConverter))]
	public enum ItemLevel
	{
		Low,
		High,
	}

	/// <summary>One member per form of item, key or value that the generator handles in a different way</summary>
	public sealed record ItemForms
	{
		public List<ItemHost.Inner>? Nested { get; set; }
		public Dictionary<string, ItemHost.Inner[]>? NestedByName { get; set; }
		public List<ItemBox<string>>? Boxes { get; set; }
		public List<ItemBox<ItemPart>>? PartBoxes { get; set; }
		public ImmutableArray<ItemPart> Fixed { get; set; }
		public ImmutableArray<ItemPart> FixedDefault { get; set; }
		public ImmutableArray<ItemPart>? FixedOrNull { get; set; }
		public List<ImmutableArray<ItemPart>>? FixedLists { get; set; }
		public List<ItemPoint?>? Points { get; set; }
		public ItemPoint?[]? PointArray { get; set; }
		public Dictionary<string, ItemPoint?>? PointByName { get; set; }
		public Dictionary<DayOfWeek, ItemPart>? ByDay { get; set; }
		public Dictionary<DateOnly, ItemPart>? ByDate { get; set; }
		public Dictionary<Int128, ItemPart>? ByNumber { get; set; }
		public Dictionary<LocalDate, ItemPart>? ByLocalDate { get; set; }
		public Dictionary<Uri, ItemPart>? ByUri { get; set; }
		public ImmutableSortedDictionary<string, ItemPart>? Sorted { get; set; }
		public FrozenDictionary<string, ItemPart>? Frozen { get; set; }
		public IImmutableDictionary<int, ItemPart>? Immutable { get; set; }
		public ImmutableSortedSet<int>? SortedNumbers { get; set; }
		public Dictionary<string, ItemPart?>? WithNulls { get; set; }
		public ItemRegistry? Registry { get; set; }
		public ItemTree? Tree { get; set; }
		public ItemMap? Map { get; set; }
		public ItemLevel Level { get; set; }
		public List<ItemLevel>? Levels { get; set; }
		public Dictionary<ItemLevel, ItemLevel>? LevelByLevel { get; set; }
		public byte[]? Bytes { get; set; }
		public ImmutableArray<byte> FixedBytes { get; set; }
		public byte[][]? Chunks { get; set; }
		public Uuid48 Id { get; set; }
		public Half Ratio { get; set; }
		public Int128 Signed { get; set; }
		public UInt128 Unsigned { get; set; }
		public UIntPtr Handle { get; set; }
		public TimeOnly Time { get; set; }
	}

	public sealed record ItemOwner
	{
		public int Rank { get; set; }

		public ItemPart? Main { get; set; }

		public List<ItemPart>? Others { get; set; }
	}

	public sealed record ItemBytes
	{
		public byte[]? Data { get; set; }
	}

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(ItemForms))]
	public static partial class ItemFormsConverters;

	[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
	[CrystalSerializable(typeof(ItemForms))]
	[CrystalSerializable(typeof(ItemBytes))]
	public static partial class ItemFormsWebConverters;

	[CrystalJsonConverter(CrystalJsonSerializerDefaults.DataContractCompat)]
	[CrystalSerializable(typeof(ItemBytes))]
	public static partial class ItemBytesCompatConverters;

	#endregion

	/// <summary>Generated converters for the items, keys and values of collections: same output as the runtime serializer, and the names follow the policy of the container at any depth</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	public sealed class GeneratedItemTypeFacts : SimpleTest
	{

		private static ItemForms MakeForms()
		{
			var part = new ItemPart { ItemName = "n" };
			var inner = new ItemHost.Inner { FirstName = "f" };
			var point = new ItemPoint { PosX = 1 };
			return new()
			{
				Nested = [ inner ],
				NestedByName = new() { ["k"] = [ inner ] },
				Boxes = [ new() { BoxValue = "b", TheLeaf = new() { DeepValue = 3 } } ],
				PartBoxes = [ new() { BoxValue = part } ],
				Fixed = [ part ],
				FixedOrNull = [ part ],
				FixedLists = [ [ part ], [ ] ],
				Points = [ point, null ],
				PointArray = [ null, point ],
				PointByName = new() { ["a"] = point, ["b"] = null },
				ByDay = new() { [DayOfWeek.Friday] = part },
				ByDate = new() { [new(2024, 1, 2)] = part },
				ByNumber = new() { [Int128.MaxValue] = part },
				ByLocalDate = new() { [new(2024, 1, 2)] = part },
				ByUri = new() { [new("http://example.org/a%20b")] = part },
				Sorted = ImmutableSortedDictionary<string, ItemPart>.Empty.Add("k", part),
				Frozen = new Dictionary<string, ItemPart> { ["k"] = part }.ToFrozenDictionary(),
				Immutable = ImmutableDictionary<int, ItemPart>.Empty.Add(1, part),
				SortedNumbers = [ 2, 1 ],
				WithNulls = new() { ["a"] = null, ["b"] = part },
				Registry = new() { [1] = part, [2] = null },
				Tree = [ [ ], [ [ ] ] ],
				Map = new() { ["a"] = new() { ["b"] = [ ] } },
				Level = ItemLevel.High,
				Levels = [ ItemLevel.High, ItemLevel.Low ],
				LevelByLevel = new() { [ItemLevel.High] = ItemLevel.Low },
				Bytes = [ 1, 2, 3 ],
				FixedBytes = [ 1, 2, 3 ],
				Chunks = [ [ 1 ], [ 2, 3 ] ],
				Id = new Uuid48(5),
				Ratio = (Half) 1.5,
				Signed = Int128.MinValue,
				Unsigned = UInt128.MaxValue,
				Handle = 7,
				Time = new(3, 4, 5),
			};
		}

		private static void VerifySameMembers(string actual, string expected, string label)
		{
			var x = JsonObject.Parse(actual);
			var y = JsonObject.Parse(expected);
			Assert.That(x.Keys, Is.EquivalentTo(y.Keys), label);
			foreach (var key in y.Keys)
			{
				Assert.That(x[key].ToJsonText(), Is.EqualTo(y[key].ToJsonText()), $"{label}: {key}");
			}
		}

		[Test]
		public void Test_The_Generated_Output_Is_The_Output_Of_The_Runtime_Serializer()
		{
			var forms = MakeForms();
			var expected = CrystalJson.Serialize(forms);
			using (Assert.EnterMultipleScope())
			{
				VerifySameMembers(ItemFormsConverters.ItemForms.ToJsonText(forms), expected, "text");
				VerifySameMembers(ItemFormsConverters.ItemForms.Pack(forms).ToJsonText(), expected, "Pack");
				VerifySameMembers(JsonValue.FromValue(forms).ToJsonText(), expected, "FromValue");
			}
		}

		[Test]
		public void Test_Every_Member_Reads_Back()
		{
			var forms = MakeForms();
			using (Assert.EnterMultipleScope())
			{
				var json = ItemFormsConverters.ItemForms.ToJsonText(forms);
				VerifySameMembers(ItemFormsConverters.ItemForms.ToJsonText(ItemFormsConverters.ItemForms.Deserialize(json)), json, "generated");
				VerifySameMembers(CrystalJson.Serialize(CrystalJson.Deserialize<ItemForms>(json)), json, "runtime");

				json = ItemFormsWebConverters.ItemForms.ToJsonText(forms);
				VerifySameMembers(ItemFormsWebConverters.ItemForms.ToJsonText(ItemFormsWebConverters.ItemForms.Deserialize(json)), json, "naming policy");
			}
		}

		[Test]
		public void Test_The_Naming_Policy_Applies_To_Every_Item_Type()
		{
			var obj = ItemFormsWebConverters.ItemForms.Pack(MakeForms()).AsObject();
			using (Assert.EnterMultipleScope())
			{
				Assert.That(obj["nested"].ToJsonText(), Is.EqualTo("""[ { "firstName": "f" } ]"""));
				Assert.That(obj["nestedByName"].ToJsonText(), Is.EqualTo("""{ "k": [ { "firstName": "f" } ] }"""));
				Assert.That(obj["boxes"].ToJsonText(), Is.EqualTo("""[ { "boxValue": "b", "theLeaf": { "deepValue": 3 } } ]"""));
				Assert.That(obj["partBoxes"].ToJsonText(), Is.EqualTo("""[ { "boxValue": { "itemName": "n" } } ]"""));
				Assert.That(obj["fixed"].ToJsonText(), Is.EqualTo("""[ { "itemName": "n" } ]"""));
				Assert.That(obj["fixedOrNull"].ToJsonText(), Is.EqualTo("""[ { "itemName": "n" } ]"""));
				Assert.That(obj["points"].ToJsonText(), Is.EqualTo("""[ { "posX": 1 }, null ]"""));
				Assert.That(obj["byDate"].ToJsonText(), Is.EqualTo("""{ "2024-01-02": { "itemName": "n" } }"""));
				Assert.That(obj["frozen"].ToJsonText(), Is.EqualTo("""{ "k": { "itemName": "n" } }"""));
				Assert.That(obj["immutable"].ToJsonText(), Is.EqualTo("""{ "1": { "itemName": "n" } }"""));
				Assert.That(obj["registry"].ToJsonText(), Is.EqualTo("""{ "1": { "itemName": "n" }, "2": null }"""));

				// no name with an upper case initial remains at any depth, except the names of the dictionary keys
				Assert.That(obj.ToJsonText(), Does.Not.Contain("\"ItemName\"").And.Not.Contain("\"FirstName\"").And.Not.Contain("\"DeepValue\"").And.Not.Contain("\"PosX\""));
			}
		}

		[Test]
		public void Test_An_Enum_Converter_Applies_To_Members_And_Items()
		{
			var obj = ItemFormsConverters.ItemForms.Pack(MakeForms()).AsObject();
			using (Assert.EnterMultipleScope())
			{
				Assert.That(obj["Level"].ToJsonText(), Is.EqualTo("""{ "level": 1 }"""));
				Assert.That(obj["Levels"].ToJsonText(), Is.EqualTo("""[ { "level": 1 }, { "level": 0 } ]"""));
				Assert.That(obj["LevelByLevel"].ToJsonText(), Is.EqualTo("""{ "High": { "level": 0 } }"""), "a key is the name of the value");
			}
		}

		[Test]
		public void Test_Bytes_Are_Base64_Except_In_A_Compat_Container()
		{
			var value = new ItemBytes { Data = [ 1, 2, 3 ] };
			using (Assert.EnterMultipleScope())
			{
				Assert.That(ItemFormsWebConverters.ItemBytes.ToJsonText(value), Is.EqualTo("""{ "data": "AQID" }"""));
				Assert.That(ItemFormsWebConverters.ItemBytes.Pack(value).ToJsonText(), Is.EqualTo("""{ "data": "AQID" }"""));
				Assert.That(ItemBytesCompatConverters.ItemBytes.ToJsonText(value), Is.EqualTo("""{ "Data": [ 1, 2, 3 ] }"""));
				Assert.That(ItemBytesCompatConverters.ItemBytes.Pack(value).ToJsonText(), Is.EqualTo("""{ "Data": [ 1, 2, 3 ] }"""));

				// both forms are read
				foreach (var json in (string[]) [ """{ "data": "AQID" }""", """{ "data": [ 1, 2, 3 ] }""" ])
				{
					Assert.That(ItemFormsWebConverters.ItemBytes.Deserialize(json).Data, Is.EqualTo(value.Data), json);
					Assert.That(ItemFormsWebConverters.ItemBytes.ToReadOnly(JsonObject.ReadOnly.Parse(json)).Data, Is.EqualTo(value.Data), json);
				}
				foreach (var json in (string[]) [ """{ "Data": "AQID" }""", """{ "Data": [ 1, 2, 3 ] }""" ])
				{
					Assert.That(ItemBytesCompatConverters.ItemBytes.Deserialize(json).Data, Is.EqualTo(value.Data), json);
				}
			}
		}

		[Test]
		public void Test_A_Generated_Resolver_Applies_Inside_Collections_And_Unregistered_Types()
		{
			var resolver = ItemFormsWebConverters.GetResolver();
			var settings = CrystalJsonSettings.Json;
			var part = new ItemPart { ItemName = "a" };
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Deserialize<List<ItemPart>>("""[ { "itemName": "a" } ]""", settings, resolver), Is.EqualTo(new[] { part }));
				Assert.That(CrystalJson.Deserialize<ItemPart[]>("""[ { "itemName": "a" } ]""", settings, resolver), Is.EqualTo(new[] { part }));
				Assert.That(CrystalJson.Deserialize<Dictionary<int, List<ItemPart>>>("""{ "1": [ { "itemName": "a" } ] }""", settings, resolver)[1], Is.EqualTo(new[] { part }));

				const string JSON = """{ "Rank": 1, "Main": { "itemName": "a" }, "Others": [ { "itemName": "a" } ] }""";
				var owner = CrystalJson.Deserialize<ItemOwner>(JSON, settings, resolver);
				Assert.That(owner.Main, Is.EqualTo(part));
				Assert.That(owner.Others, Is.EqualTo(new[] { part }));
				Assert.That(CrystalJson.Serialize(owner, settings, resolver), Is.EqualTo(JSON));
				Assert.That(JsonValue.FromValue(owner, settings, resolver).ToJsonText(), Is.EqualTo(JSON));
			}
		}

		#region Diagnostics...

		private static (List<string> Ids, List<Diagnostic> Problems) Generate(string types, Microsoft.CodeAnalysis.CSharp.CSharpParseOptions? options = null)
		{
			options ??= GeneratorProbeHarness.ParseOptions;
			var compilation = GeneratorProbeHarness.Compile($$"""
				using System.Collections.Generic;
				using System.Collections.Immutable;
				using SnowBank.Data;
				using SnowBank.Data.Json;

				namespace Probe
				{
					{{types}}

					[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
					[CrystalSerializable(typeof(Root))]
					public static partial class Converters { }
				}
				""", options);
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation, options);
			return (diagnostics.Select(static d => d.Id).ToList(), output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning).ToList());
		}

		[Test]
		public void Test_Two_Item_Types_With_The_Same_Name_Are_Reported()
		{
			const string HOSTS = """
				public class A { public class Item { public int X { get; set; } } }
				public class B { public class Item { public int Y { get; set; } } }
				""";
			var (ids, problems) = Generate(HOSTS + "public class Root { public List<A.Item>? First { get; set; } public List<B.Item>? Second { get; set; } }");
			Assert.That(ids, Is.EqualTo(new[] { "CJSON0031" }));
			Assert.That(problems, Is.Empty);

			// control: one of the two types alone is not reported
			(ids, problems) = Generate(HOSTS + "public class Root { public List<A.Item>? First { get; set; } }");
			Assert.That(ids, Is.Empty);
			Assert.That(problems, Is.Empty);
		}

		[Test]
		public void Test_A_Collection_Of_Itself_Compiles()
		{
			var (ids, problems) = Generate("""
				public class Tree : List<Tree> { }
				public class Growing<T> : List<Growing<Growing<T>>> { }
				public class Root
				{
					public Tree? One { get; set; }
					public List<Tree>? Many { get; set; }
					public Growing<int>? Deep { get; set; }
					public List<Root>? Children { get; set; }
				}
				""");
			Assert.That(ids, Is.Empty);
			Assert.That(problems, Is.Empty);
		}

		[Test]
		public void Test_Item_Forms_Compile_At_The_Language_Floor()
		{
			var (ids, problems) = Generate("""
				public class Host { public class Inner { public int X { get; set; } } }
				public class Box<T> { public T? Value { get; set; } }
				public struct Point { public int X { get; set; } }
				public class Root
				{
					public List<Host.Inner>? Nested { get; set; }
					public List<Box<string>>? Boxes { get; set; }
					public List<Point?>? Points { get; set; }
					public Point?[]? PointArray { get; set; }
					public ImmutableArray<Point> Fixed { get; set; }
					public ImmutableArray<Point>? FixedOrNull { get; set; }
					public Dictionary<System.DayOfWeek, Point?>? ByDay { get; set; }
					public Dictionary<string, string?>? Texts { get; set; }
					public byte[]? Bytes { get; set; }
				}
				""", GeneratorProbeHarness.FloorParseOptions);
			Assert.That(ids, Does.Not.Contain("CJSON0031"));
			Assert.That(problems, Is.Empty);
		}

		#endregion

	}

}
