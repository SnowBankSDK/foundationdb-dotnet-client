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
	using System.Collections;
	using System.Collections.Concurrent;
	using System.Collections.Frozen;
	using System.Collections.Immutable;
	using System.Collections.ObjectModel;
	using System.Numerics;
	using System.Text;
	using Microsoft.CodeAnalysis;
	using Microsoft.CodeAnalysis.CSharp;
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

	/// <summary>Collections that are created from all their items at once</summary>
	public sealed record ItemSequences
	{
		public ImmutableQueue<ItemPart>? Queue { get; set; }
		public IImmutableQueue<ItemPart>? AnyQueue { get; set; }
		public ImmutableStack<ItemPart>? Stack { get; set; }
		public IImmutableStack<ItemPart>? AnyStack { get; set; }
		public ImmutableStack<ItemPoint?>? Points { get; set; }
		public FrozenSet<ItemPart>? FixedSet { get; set; }
		public IProducerConsumerCollection<ItemPart>? Shared { get; set; }
		public ArraySegment<ItemPart> Segment { get; set; }
		public Dictionary<string, ImmutableQueue<ItemPart>>? QueueByName { get; set; }
		public ImmutableQueue<int>? Numbers { get; set; }
		public ImmutableStack<int>? NumberStack { get; set; }
		public FrozenSet<string>? Names { get; set; }
#if NET9_0_OR_GREATER
		public ReadOnlySet<ItemPart>? LockedSet { get; set; }
		public ReadOnlySet<int>? ReadOnlyNumbers { get; set; }
#endif
	}

	public sealed record ItemSegments
	{
		public ArraySegment<ItemPart> Parts { get; set; }
		public ArraySegment<int> Numbers { get; set; }
	}

	/// <summary>Values that <c>DataContractJsonSerializer</c> writes in a form of its own</summary>
	public sealed record ItemLegacyValues
	{
		public byte[]? Data { get; set; }
		public byte[]? NoData { get; set; }
		public List<byte[]>? Chunks { get; set; }
		public Guid Id { get; set; }
		public Guid EmptyId { get; set; }
		public Guid? EmptyIdOrNull { get; set; }
		public Guid? NoId { get; set; }
		public Guid[]? Ids { get; set; }
		public DateTimeOffset Date { get; set; }
		public DateTimeOffset MinDate { get; set; }
		public DateTimeOffset? DateOrNull { get; set; }
		public List<DateTimeOffset>? Dates { get; set; }
		public KeyValuePair<string, int> Pair { get; set; }
		public List<KeyValuePair<string, Guid>>? Pairs { get; set; }
		public TimeSpan Delay { get; set; }
		public TimeSpan? DelayOrNull { get; set; }
		public TimeSpan[]? Delays { get; set; }
		public Tuple<int, string>? Tuple { get; set; }
		public Version? Version { get; set; }
		public double Infinity { get; set; }
		public float[]? Numbers { get; set; }
		public BigInteger Big { get; set; }
		public Complex Complex { get; set; }
		public char Nul { get; set; }
	}

	/// <summary>Collections that <c>DataContractJsonSerializer</c> writes as an object with their private fields</summary>
	public sealed record ItemLegacyCollections
	{
		public Queue<int>? Numbers { get; set; }
		public Queue<ItemPart>? Queue { get; set; }
		public Queue<ItemPart>? NoQueue { get; set; }
		public Stack<int>? Steps { get; set; }
		public Stack<ItemPart>? Stack { get; set; }
		public ReadOnlyCollection<string>? Names { get; set; }
		public ReadOnlyCollection<ItemPart>? Parts { get; set; }
		public ReadOnlyCollection<byte>? Octets { get; set; }
		public ArraySegment<int> Range { get; set; }
		public ArraySegment<byte> Bytes { get; set; }
		public ArraySegment<ItemPart> PartRange { get; set; }
		public ArraySegment<ItemPart> NoRange { get; set; }
		public List<Queue<ItemPart>>? Queues { get; set; }
		public Dictionary<string, Stack<int>>? StepsByName { get; set; }
		public IEnumerable<int>? Sequence { get; set; }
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

	/// <summary>Bytes in every kind of member</summary>
	public sealed record ItemByteForms
	{
		public byte[]? Data { get; set; }
		public required byte[] Key { get; set; }
		public byte[][]? Arrays { get; set; }
		public List<byte[]?>? Items { get; set; }
		public List<List<byte[]>>? Nested { get; set; }
		public Queue<byte[]>? Queue { get; set; }
		public Dictionary<string, byte[]>? ByName { get; set; }
		public Dictionary<int, byte[]>? ByNumber { get; set; }
		public ImmutableDictionary<string, byte[]>? Fixed { get; set; }
		public Tuple<byte[], int>? Tuple { get; set; }
		public ItemContent? Content { get; set; }
		public List<ItemContent>? Contents { get; set; }
		public IEnumerable<byte>? Sequence { get; set; }
		public ICollection<byte>? Collection { get; set; }
		public IList<byte>? Editable { get; set; }
		public IReadOnlyList<byte>? View { get; set; }
		public List<IList<byte>>? EditableItems { get; set; }
	}

	public sealed record ItemContent(byte[] Data, int Size);

	/// <summary>Dictionaries whose keys are not strings</summary>
	public sealed record ItemKeys
	{
		public Dictionary<int, int>? Numbers { get; set; }
		public Dictionary<int, ItemPart>? Parts { get; set; }
		public Dictionary<uint, int>? Unsigned { get; set; }
		public Dictionary<long, string>? Names { get; set; }
		public Dictionary<Guid, int>? Ids { get; set; }
		public Dictionary<DayOfWeek, ItemPart>? Days { get; set; }
		public IReadOnlyDictionary<int, ItemPart>? View { get; set; }
		public ImmutableDictionary<int, int>? Fixed { get; set; }
		public List<Dictionary<int, int>>? Items { get; set; }
	}

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(ItemForms))]
	[CrystalSerializable(typeof(ItemSequences))]
	[CrystalSerializable(typeof(ItemLegacyValues))]
	[CrystalSerializable(typeof(ItemLegacyCollections))]
	[CrystalSerializable(typeof(ItemSegments))]
	[CrystalSerializable(typeof(ItemByteForms))]
	[CrystalSerializable(typeof(ItemKeys))]
	public static partial class ItemFormsConverters;

	[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
	[CrystalSerializable(typeof(ItemForms))]
	[CrystalSerializable(typeof(ItemBytes))]
	[CrystalSerializable(typeof(ItemSequences))]
	public static partial class ItemFormsWebConverters;

	[CrystalJsonConverter(CrystalJsonSerializerDefaults.DataContractCompat)]
	[CrystalSerializable(typeof(ItemBytes))]
	[CrystalSerializable(typeof(ItemLegacyValues))]
	[CrystalSerializable(typeof(ItemLegacyCollections))]
	[CrystalSerializable(typeof(ItemByteForms))]
	[CrystalSerializable(typeof(ItemKeys))]
	public static partial class ItemBytesCompatConverters;

	[System.Text.Json.Serialization.JsonPolymorphic]
	[System.Text.Json.Serialization.JsonDerivedType(typeof(ItemCircle), "circle")]
	[System.Text.Json.Serialization.JsonDerivedType(typeof(ItemRing), "ring")]
	public abstract record ItemShape;

	public record ItemCircle : ItemShape
	{
		public int Radius { get; init; }
	}

	public sealed record ItemRing : ItemCircle
	{
		public int Width { get; init; }
	}

	public sealed record ItemCircles
	{
		public List<ItemCircle>? Items { get; init; }
		public List<List<ItemCircle>>? Groups { get; init; }
	}

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(ItemShape))]
	[CrystalSerializable(typeof(ItemCircles))]
	public static partial class ItemShapeConverters;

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

		private static ItemLegacyValues MakeLegacyValues()
		{
			var date = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
			return new ItemLegacyValues
			{
				Data = [ 1, 2, 3 ],
				Chunks = [ [ 1 ], [ ] ],
				Id = new("b8c5f1a0-6c3e-4a54-9b7d-0d6a8f5a1c11"),
				Ids = [ Guid.Empty ],
				Date = date,
				DateOrNull = date,
				Dates = [ date ],
				Pair = new("a", 1),
				Pairs = [ new("a", Guid.Empty) ],
				Delay = TimeSpan.FromSeconds(90),
				DelayOrNull = TimeSpan.FromSeconds(90),
				Delays = [ TimeSpan.FromSeconds(90) ],
				Tuple = System.Tuple.Create(1, "a"),
				Version = new(1, 2, 3),
				Infinity = double.NegativeInfinity,
				Numbers = [ float.PositiveInfinity, float.NaN ],
				Big = 12345,
				Complex = new(1, 2),
			};
		}

		private static ItemLegacyCollections MakeLegacyCollections()
		{
			ItemPart a = new() { ItemName = "a" }, b = new() { ItemName = "b" };
			return new ItemLegacyCollections
			{
				Numbers = new([ 1, 2 ]),
				Queue = new([ a, b ]),
				Steps = new([ 1, 2 ]),
				Stack = new([ a, b ]),
				Names = new([ "x", "y" ]),
				Parts = new([ a, b ]),
				Octets = new([ 1, 2 ]),
				Range = new([ 1, 2, 3, 4 ], 1, 2),
				Bytes = new([ 1, 2, 3 ]),
				PartRange = new([ a, b ]),
				Queues = [ new([ a ]), new() ],
				StepsByName = new() { ["s"] = new([ 1, 2 ]) },
				Sequence = new Queue<int>([ 1, 2 ]),
			};
		}

		/// <summary>Tests that the members of two instances have equal values, including the offset of the dates</summary>
		private static void VerifySameValues<T>(T actual, T expected, string label)
		{
			foreach (var property in typeof(T).GetProperties())
			{
				var x = property.GetValue(actual);
				var y = property.GetValue(expected);
				if (y is ArraySegment<ItemPart> { Array: null })
				{
					Assert.That(((ArraySegment<ItemPart>) x!).Array, Is.Null, $"{label}: {property.Name}");
					continue;
				}
				Assert.That(x, Is.EqualTo(y), $"{label}: {property.Name}");
				if (y is DateTimeOffset date) Assert.That(((DateTimeOffset) x!).Offset, Is.EqualTo(date.Offset), $"{label}: {property.Name}");
				if (y is List<DateTimeOffset> dates) Assert.That(((List<DateTimeOffset>) x!).Select(d => d.Offset), Is.EqualTo(dates.Select(d => d.Offset)), $"{label}: {property.Name}");
				if (property.PropertyType is { IsInterface: false }) Assert.That(x?.GetType(), Is.EqualTo(y?.GetType()), $"{label}: {property.Name}");
			}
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

		private static ItemByteForms MakeByteForms() => new()
		{
			Data = [ 1, 2, 3 ],
			Key = [ 1, 2, 3 ],
			Arrays = [ [ 1, 2, 3 ], [ ] ],
			Items = [ [ 1, 2, 3 ], null ],
			Nested = [ [ [ 1, 2, 3 ] ] ],
			Queue = new([ [ 1, 2, 3 ] ]),
			ByName = new() { ["a"] = [ 1, 2, 3 ] },
			ByNumber = new() { [1] = [ 1, 2, 3 ] },
			Fixed = ImmutableDictionary<string, byte[]>.Empty.Add("a", [ 1, 2, 3 ]),
			Tuple = System.Tuple.Create<byte[], int>([ 1, 2, 3 ], 1),
			Content = new([ 1, 2, 3 ], 3),
			Contents = [ new([ 1, 2, 3 ], 3) ],
			Sequence = new byte[] { 1, 2, 3 },
			Collection = new byte[] { 1, 2, 3 },
			Editable = new byte[] { 1, 2, 3 },
			View = new byte[] { 1, 2, 3 },
			EditableItems = [ new byte[] { 1, 2, 3 } ],
		};

		[Test]
		public void Test_Bytes_Are_Base64_In_Every_Kind_Of_Member()
		{
			var value = MakeByteForms();
			using (Assert.EnterMultipleScope())
			{
				var expected = CrystalJson.Serialize(value);
				Assert.That(expected, Does.Not.Contain("[ 1, 2, 3 ]"));
				VerifySameMembers(ItemFormsConverters.ItemByteForms.ToJsonText(value), expected, "text");
				VerifySameMembers(ItemFormsConverters.ItemByteForms.Pack(value).ToJsonText(), expected, "Pack");

				var legacy = CrystalJson.Serialize(value, CrystalJsonSettings.DataContractCompat);
				Assert.That(legacy, Does.Not.Contain("AQID"));
				VerifySameMembers(ItemBytesCompatConverters.ItemByteForms.ToJsonText(value), legacy, "compat text");
				VerifySameMembers(ItemBytesCompatConverters.ItemByteForms.Pack(value).ToJsonText(CrystalJsonSettings.DataContractCompat), JsonValue.FromValue(value, CrystalJsonSettings.DataContractCompat).ToJsonText(CrystalJsonSettings.DataContractCompat), "compat Pack");

				// a list of bytes is an array of numbers
				value.Editable = new List<byte> { 1, 2, 3 };
				Assert.That(JsonObject.Parse(ItemFormsConverters.ItemByteForms.ToJsonText(value))["Editable"].ToJsonText(), Is.EqualTo("[ 1, 2, 3 ]"));
				Assert.That(ItemFormsConverters.ItemByteForms.Pack(value)["Editable"].ToJsonText(), Is.EqualTo("[ 1, 2, 3 ]"));
			}
		}

		[Test]
		public void Test_Bytes_Are_Read_From_Base64_And_From_An_Array_Of_Numbers()
		{
			var value = MakeByteForms();
			var base64 = CrystalJson.Serialize(value);
			var numbers = base64.Replace("\"AQID\"", "[ 1, 2, 3 ]").Replace("\"\"", "[ ]");
			Assert.That(numbers, Is.Not.EqualTo(base64));

			using (Assert.EnterMultipleScope())
			{
				foreach (var (form, json) in ((string, string)[]) [ ("Base64", base64), ("numbers", numbers), ("legacy", CrystalJson.Serialize(value, CrystalJsonSettings.DataContractCompat)) ])
				{
					Verify(CrystalJson.Deserialize<ItemByteForms>(json), form + ", runtime");
					Verify(ItemFormsConverters.ItemByteForms.Deserialize(json), form + ", text");
					Verify(ItemFormsConverters.ItemByteForms.Unpack(JsonObject.Parse(json)), form + ", DOM");
					Verify(ItemFormsConverters.ItemByteForms.ToReadOnly(JsonObject.ReadOnly.Parse(json)).ToValue(), form + ", read-only proxy");
					Verify(ItemFormsConverters.ItemByteForms.ToMutable(JsonObject.Parse(json)).ToValue(), form + ", writable proxy");
					Verify(ItemBytesCompatConverters.ItemByteForms.Deserialize(json), form + ", compat text");
					Verify(ItemBytesCompatConverters.ItemByteForms.Unpack(JsonObject.Parse(json)), form + ", compat DOM");

					var view = ItemFormsConverters.ItemByteForms.ToReadOnly(JsonObject.ReadOnly.Parse(json));
					Assert.That(view.Data, Is.EqualTo(value.Data), form);
					Assert.That(view.Key, Is.EqualTo(value.Key), form);
					Assert.That(view.Sequence, Is.EqualTo(value.Sequence), form);
					Assert.That(view.Editable, Is.EqualTo(value.Editable), form);
					Assert.That(view.View, Is.EqualTo(value.View), form);
					Assert.That(view.Content.Data, Is.EqualTo(value.Data), form);
				}

				var mutable = ItemFormsConverters.ItemByteForms.ToMutable(value);
				mutable.Data = [ 1 ];
				mutable.Editable = new byte[] { 2 };
				Assert.That(mutable.Data, Is.EqualTo((byte[]) [ 1 ]));
				Assert.That(mutable.ToJsonValue()["Data"].ToJsonText(), Is.EqualTo("\"AQ==\""));
				Assert.That(mutable.ToJsonValue()["Editable"].ToJsonText(), Is.EqualTo("\"Ag==\""));
			}

			void Verify(ItemByteForms actual, string label)
			{
				foreach (var property in typeof(ItemByteForms).GetProperties())
				{
					if (property.Name is nameof(ItemByteForms.Content) or nameof(ItemByteForms.Contents)) continue; // the equality of the record is the equality of the references
					Assert.That(property.GetValue(actual), Is.EqualTo(property.GetValue(value)), $"{label}: {property.Name}");
				}
				Assert.That(actual.Content?.Data, Is.EqualTo(value.Content!.Data), label);
				Assert.That(actual.Contents?.Single().Data, Is.EqualTo(value.Content.Data), label);
			}
		}

		[Test]
		public void Test_A_Name_That_Is_Not_A_Valid_Key_Throws()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var property in typeof(ItemKeys).GetProperties())
				{
					var item = property.Name is nameof(ItemKeys.Numbers) or nameof(ItemKeys.Unsigned) or nameof(ItemKeys.Ids) or nameof(ItemKeys.Fixed) or nameof(ItemKeys.Items) ? "1" : property.Name is nameof(ItemKeys.Names) ? "\"a\"" : "{ \"ItemName\": \"a\" }";
					foreach (var key in (string[]) [ "abc", "1.5", "99999999999999999999", "" ])
					{
						foreach (var entries in (string[]) [ $"{{ \"{key}\": {item} }}", $"[ {{ \"Key\": \"{key}\", \"Value\": {item} }} ]" ])
						{
							if (key == "" && entries[0] == '[') continue; // an empty string is the default value of the key
							var json = $"{{ \"{property.Name}\": {(property.Name is nameof(ItemKeys.Items) ? "[ " + entries + " ]" : entries)} }}";
							Assert.That(() => CrystalJson.Deserialize<ItemKeys>(json), Throws.InstanceOf<JsonBindingException>(), "runtime: " + json);
							Assert.That(() => ItemFormsConverters.ItemKeys.Deserialize(json), Throws.InstanceOf<JsonBindingException>(), "text: " + json);
							Assert.That(() => ItemFormsConverters.ItemKeys.Unpack(JsonObject.Parse(json)), Throws.InstanceOf<JsonBindingException>(), "DOM: " + json);
							Assert.That(() => ItemFormsConverters.ItemKeys.ToReadOnly(JsonObject.ReadOnly.Parse(json)).ToValue(), Throws.InstanceOf<JsonBindingException>(), "proxy: " + json);
							Assert.That(() => ItemBytesCompatConverters.ItemKeys.Deserialize(json), Throws.InstanceOf<JsonBindingException>(), "compat: " + json);
						}
					}
				}
			}
		}

		[Test]
		public void Test_The_Values_With_A_Legacy_Form_Read_Back()
		{
			var compat = CrystalJsonSettings.DataContractCompat;
			using (Assert.EnterMultipleScope())
			{
				var values = MakeLegacyValues() with { EmptyIdOrNull = Guid.Empty };
				foreach (var json in (string[]) [ ItemBytesCompatConverters.ItemLegacyValues.ToJsonText(values), ItemBytesCompatConverters.ItemLegacyValues.Pack(values).ToJsonText(compat), CrystalJson.Serialize(values, compat) ])
				{
					VerifySameValues(ItemBytesCompatConverters.ItemLegacyValues.Deserialize(json), values, "compat container");
					VerifySameValues(ItemFormsConverters.ItemLegacyValues.Deserialize(json), values, "default container");
					VerifySameValues(ItemBytesCompatConverters.ItemLegacyValues.ToReadOnly(JsonObject.ReadOnly.Parse(json)).ToValue(), values, "proxy");
					VerifySameValues(CrystalJson.Deserialize<ItemLegacyValues>(json, compat), values, "runtime");
				}
				VerifySameValues(ItemBytesCompatConverters.ItemLegacyValues.Unpack(ItemBytesCompatConverters.ItemLegacyValues.Pack(values)), values, "DOM");

				var collections = MakeLegacyCollections();
				foreach (var json in (string[]) [ ItemBytesCompatConverters.ItemLegacyCollections.ToJsonText(collections), ItemBytesCompatConverters.ItemLegacyCollections.Pack(collections).ToJsonText(compat), CrystalJson.Serialize(collections, compat) ])
				{
					VerifySameValues(ItemBytesCompatConverters.ItemLegacyCollections.Deserialize(json), collections, "compat container");
					VerifySameValues(ItemFormsConverters.ItemLegacyCollections.Deserialize(json), collections, "default container");
					VerifySameValues(ItemBytesCompatConverters.ItemLegacyCollections.ToReadOnly(JsonObject.ReadOnly.Parse(json)).ToValue(), collections, "proxy");
					VerifySameValues(CrystalJson.Deserialize<ItemLegacyCollections>(json, compat), collections, "runtime");
				}
				VerifySameValues(ItemBytesCompatConverters.ItemLegacyCollections.Unpack(ItemBytesCompatConverters.ItemLegacyCollections.Pack(collections)), collections, "DOM");
			}
		}

		[Test]
		public void Test_Immutable_Queues_Stacks_And_Sets_Read_Back()
		{
			ItemPart a = new() { ItemName = "a" }, b = new() { ItemName = "b" };
			var value = new ItemSequences
			{
				Queue = [ a, b ],
				AnyQueue = [ a, b ],
				Stack = ImmutableStack.Create(a, b),
				AnyStack = ImmutableStack.Create(a, b),
				Points = ImmutableStack.Create<ItemPoint?>(null, new() { PosX = 1 }),
				FixedSet = new[] { a, b }.ToFrozenSet(),
				Shared = new ConcurrentQueue<ItemPart>([ a, b ]),
				Segment = new([ a, b, a ], 0, 2),
				QueueByName = new() { ["x"] = [ a, b ] },
				Numbers = [ 1, 2 ],
				NumberStack = ImmutableStack.Create(1, 2),
				Names = new[] { "x" }.ToFrozenSet(),
#if NET9_0_OR_GREATER
				LockedSet = new(new HashSet<ItemPart> { a, b }),
				ReadOnlyNumbers = new(new HashSet<int> { 1, 2 }),
#endif
			};

			using (Assert.EnterMultipleScope())
			{
				var json = CrystalJson.Serialize(value);
				VerifySameMembers(ItemFormsConverters.ItemSequences.ToJsonText(value), json, "text");
				VerifySameMembers(ItemFormsConverters.ItemSequences.Pack(value).ToJsonText(), json, "Pack");
				VerifySameMembers(CrystalJson.Serialize(CrystalJson.Deserialize<ItemSequences>(json)), json, "runtime");

				var back = ItemFormsConverters.ItemSequences.Deserialize(json);
				VerifySameMembers(CrystalJson.Serialize(back), json, "generated");
				Assert.That(back.Queue, Is.EqualTo(new[] { a, b }));
				Assert.That(back.Stack, Is.EqualTo(new[] { b, a }), "the last item that was pushed is the top");
				Assert.That(back.Shared, Is.InstanceOf<ConcurrentQueue<ItemPart>>());

				var web = ItemFormsWebConverters.ItemSequences.Pack(value).AsObject();
				Assert.That(web["queue"].ToJsonText(), Is.EqualTo("""[ { "itemName": "a" }, { "itemName": "b" } ]"""));
				Assert.That(web["stack"].ToJsonText(), Is.EqualTo("""[ { "itemName": "b" }, { "itemName": "a" } ]"""));
				VerifySameMembers(CrystalJson.Serialize(ItemFormsWebConverters.ItemSequences.Unpack(web)), json, "naming policy");

				var proxy = ItemFormsWebConverters.ItemSequences.ToReadOnly(value);
				Assert.That(proxy.Queue[1].ItemName, Is.EqualTo("b"));
				Assert.That(proxy.Stack[0].ItemName, Is.EqualTo("b"));
				VerifySameMembers(CrystalJson.Serialize(proxy.ToValue()), json, "proxy");
			}
		}

		[Test]
		public void Test_Array_Segments_Without_An_Array()
		{
			var value = new ItemSegments();
			using (Assert.EnterMultipleScope())
			{
				var json = CrystalJson.Serialize(value);
				Assert.That(ItemFormsConverters.ItemSegments.ToJsonText(value), Is.EqualTo(json));
				Assert.That(ItemFormsConverters.ItemSegments.Pack(value)["Parts"], IsJson.Null);
				Assert.That(JsonValue.FromValue(value)["Parts"], IsJson.Null);
				Assert.That(ItemFormsConverters.ItemSegments.Deserialize(json).Parts.Array, Is.Null);
				Assert.That(CrystalJson.Deserialize<ItemSegments>(json).Parts.Array, Is.Null);
			}
		}

		[Test]
		public void Test_The_Output_Follows_The_Settings_For_The_Values_With_A_Legacy_Form()
		{
			var value = MakeLegacyValues();

			using (Assert.EnterMultipleScope())
			{
				foreach (var settings in (CrystalJsonSettings[]) [ CrystalJsonSettings.Json, CrystalJsonSettings.DataContractCompat ])
				{
					var expected = CrystalJson.Serialize(value, settings);
					var packed = JsonValue.FromValue(value, settings).ToJsonText(settings);
					var label = settings.DataContractValues ? "compat" : "default";
					VerifySameMembers(ItemFormsConverters.ItemLegacyValues.ToJsonText(value, settings), expected, label + " text");
					VerifySameMembers(ItemFormsConverters.ItemLegacyValues.Pack(value, settings).ToJsonText(settings), packed, label + " Pack");
					VerifySameMembers(ItemBytesCompatConverters.ItemLegacyValues.ToJsonText(value, settings), expected, label + " text of a compat container");
					VerifySameMembers(ItemBytesCompatConverters.ItemLegacyValues.Pack(value, settings).ToJsonText(settings), packed, label + " Pack of a compat container");
					VerifySameMembers(CrystalJson.Serialize(ItemFormsConverters.ItemLegacyValues.Deserialize(expected), settings), expected, label + " read");
					VerifySameMembers(CrystalJson.Serialize(CrystalJson.Deserialize<ItemLegacyValues>(expected), settings), expected, label + " runtime read");
				}

				value = value with { EmptyIdOrNull = Guid.Empty };
				var legacy = CrystalJson.Serialize(value, CrystalJsonSettings.DataContractCompat);
				VerifySameMembers(ItemBytesCompatConverters.ItemLegacyValues.ToJsonText(value), legacy, "profile");
				VerifySameMembers(ItemBytesCompatConverters.ItemLegacyValues.Pack(value).ToJsonText(CrystalJsonSettings.DataContractCompat), legacy, "packed with the profile");
			}
		}

		[Test]
		public void Test_The_Output_Follows_The_Settings_For_The_Collections_With_A_Legacy_Form()
		{
			var value = MakeLegacyCollections();

			using (Assert.EnterMultipleScope())
			{
				foreach (var settings in (CrystalJsonSettings[]) [ CrystalJsonSettings.Json, CrystalJsonSettings.DataContractCompat ])
				{
					var expected = CrystalJson.Serialize(value, settings);
					var packed = JsonValue.FromValue(value, settings).ToJsonText(settings);
					var label = settings.DataContractValues ? "compat" : "default";
					VerifySameMembers(ItemFormsConverters.ItemLegacyCollections.ToJsonText(value, settings), expected, label + " text");
					VerifySameMembers(ItemFormsConverters.ItemLegacyCollections.Pack(value, settings).ToJsonText(settings), packed, label + " Pack");
					VerifySameMembers(ItemBytesCompatConverters.ItemLegacyCollections.ToJsonText(value, settings), expected, label + " text of a compat container");
					VerifySameMembers(ItemBytesCompatConverters.ItemLegacyCollections.Pack(value, settings).ToJsonText(settings), packed, label + " Pack of a compat container");
					foreach (var json in (string[]) [ expected, packed ])
					{
						VerifySameMembers(CrystalJson.Serialize(ItemFormsConverters.ItemLegacyCollections.Deserialize(json), settings), expected, label + " read");
						VerifySameMembers(CrystalJson.Serialize(CrystalJson.Deserialize<ItemLegacyCollections>(json), settings), expected, label + " runtime read");
					}
				}

				var legacy = JsonObject.Parse(ItemBytesCompatConverters.ItemLegacyCollections.ToJsonText(value));
				Assert.That(legacy["Stack"], IsJson.EqualTo(JsonObject.Parse("""{ "_array": [ { "ItemName": "a" }, { "ItemName": "b" } ], "_size": 2, "_version": 0 }""")));
				Assert.That(legacy["Range"], IsJson.EqualTo(JsonObject.Parse("""{ "_array": [ 2, 3 ], "_count": 2, "_offset": 0 }""")));
				Assert.That(legacy["Sequence"], IsJson.EqualTo(JsonArray.Parse("[ 1, 2 ]")), "the declared type is an interface");

				var proxy = ItemBytesCompatConverters.ItemLegacyCollections.ToReadOnly(value);
				VerifySameMembers(CrystalJson.Serialize(proxy.ToValue()), CrystalJson.Serialize(value), "proxy");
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

		/// <summary>Types that the generator cannot handle, when they are only used inside a nested collection</summary>
		private static IEnumerable<TestCaseData> UnsupportedItems()
		{
			yield return Case("interface", "public interface X { int A { get; } }");
			yield return Case("abstract class", "public abstract class X { public int A { get; set; } }");
			yield return Case("no matching constructor", "public class X { public X(int a, string other) { this.A = a; } public int A { get; } }");
			yield return Case("member with an interface type", "public class X { public Y? A { get; set; } } public interface Y { int B { get; } }");
			yield return Case("member with an abstract type", "public class X { public List<Y>? A { get; set; } } public abstract class Y { public int B { get; set; } }");
			yield return Case("member without a matching constructor", "public class X { public Y? A { get; set; } } public class Y { public Y(int other) { } public int B { get; } }");
			yield return Case("own format", "public class X : IJsonPackable { public JsonValue JsonPack(CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver) => 1; }");
			yield return Case("internal member", "public class X { internal int A { get; set; } }");
			yield return Case("legacy callback", "public class X { [System.Runtime.Serialization.OnDeserialized] public void Done(System.Runtime.Serialization.StreamingContext context) { } }");
			yield return Case("same generated name", "public class X { public Box<int?, List<int>>? A { get; set; } public Box<int?, List<string>>? B { get; set; } } public class Box<T, U> { public T? First { get; set; } public U? Second { get; set; } }");
			yield return Case("reserved type name", "public class Default { public int A { get; set; } } public class X : Default { public Default? B { get; set; } }");
			yield return Case("reserved member name", "public class X { public int Set { get; set; } public int Create { get; set; } }");
			yield return Case("keyword", "public class X { public int @class { get; set; } }");
			yield return Case("presence method", "public class X { public required int A { get; set; } public bool HasA { get; set; } }");
			yield return Case("dynamic", "public class X { public List<dynamic>? A { get; set; } }");
			yield return Case("multi-dimensional array", "public class X { public int[,]? A { get; set; } }");
			yield return Case("ref struct", "public class X { public System.ReadOnlySpan<char> A => default; }");
			yield return Case("obsolete member", "public class X { [System.Obsolete(\"no\", true)] public int A { get; set; } }");

			static TestCaseData Case(string name, string types) => new TestCaseData(types).SetArgDisplayNames(name);
		}

		[TestCaseSource(nameof(UnsupportedItems))]
		public void Test_An_Unsupported_Item_Type_Is_Left_To_The_Runtime(string types)
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var member in (string[]) [ "List<List<X>>", "X[][]", "IReadOnlyDictionary<string, X>", "Dictionary<string, Dictionary<string, X>>" ])
				{
					var (ids, problems) = Generate(types + " public class Root { public " + member + "? Items { get; set; } public List<Root[]>? Others { get; set; } }");
					Assert.That(ids, Is.Empty, member);
					Assert.That(problems, Is.Empty, member);
				}
			}
		}

		[Test]
		public void Test_An_Unsupported_Item_Type_Does_Not_Remove_The_Others()
		{
			var compilation = GeneratorProbeHarness.Compile("""
				using System.Collections.Generic;
				using SnowBank.Data;
				using SnowBank.Data.Json;

				namespace Probe
				{
					public interface IThing { int A { get; } }
					public class Bad { public IThing? Thing { get; set; } public List<List<Lost>>? Items { get; set; } public Shared? Shared { get; set; } }
					public class Lost { public int A { get; set; } }
					public class Shared { public int A { get; set; } }
					public class Good { public List<List<Better>>? Items { get; set; } }
					public class Better { public int A { get; set; } }

					public class Root
					{
						public List<List<Bad>>? Bads { get; set; }
						public List<List<Good>>? Goods { get; set; }
						public List<List<Shared>>? Shareds { get; set; }
					}

					[CrystalJsonConverter]
					[CrystalSerializable(typeof(Root))]
					public static partial class Converters { }
				}
				""");
			var (containers, diagnostics) = GeneratorProbeHarness.RunGeneratorAndCaptureContainers(compilation);
			Assert.That(diagnostics, Is.Empty);
			Assert.That(containers["Converters"].IncludedTypes.Select(static t => t.Name), Is.EquivalentTo(new[] { "Root", "Good", "Better", "Shared" }));
		}

		/// <summary>Pairs of a member with an item type, and of an unrelated member that uses the same types in another position</summary>
		[Test]
		public void Test_A_Derived_Type_Can_Have_Derived_Types()
		{
			var circle = new ItemCircle { Radius = 1 };
			var ring = new ItemRing { Radius = 1, Width = 2 };

			using (Assert.EnterMultipleScope())
			{
				Assert.That(ItemShapeConverters.ItemCircle.Deserialize(ItemShapeConverters.ItemCircle.ToJsonText(circle)), Is.EqualTo(circle));
				Assert.That(ItemShapeConverters.ItemCircle.Deserialize(ItemShapeConverters.ItemCircle.ToJsonText(ring)), Is.EqualTo(ring));
				Assert.That(ItemShapeConverters.ItemShape.Deserialize(ItemShapeConverters.ItemShape.ToJsonText(circle)), Is.EqualTo(circle));
				Assert.That(ItemShapeConverters.ItemCircle.Deserialize("{ \"$type\": \"square\" }"), Is.TypeOf<ItemCircle>(), "the discriminator of a sibling type is ignored");

				var circles = new ItemCircles { Items = [ circle, ring ], Groups = [ [ ring, circle ] ] };
				var expected = JsonValue.Parse(CrystalJson.Serialize(circles));
				Assert.That(JsonValue.Parse(ItemShapeConverters.ItemCircles.ToJsonText(circles)), Is.EqualTo(expected));
				Assert.That(ItemShapeConverters.ItemCircles.Pack(circles), Is.EqualTo(expected));
				var again = ItemShapeConverters.ItemCircles.Deserialize(expected.ToJsonText());
				Assert.That(again.Items, Is.EqualTo(circles.Items));
				Assert.That(again.Groups, Is.EqualTo(circles.Groups));
			}
		}

		private static IEnumerable<TestCaseData> UnrelatedMembers()
		{
			const string KEYWORD = "public class Kw { public int @class { get; set; } } public class Wrapper<T> { public T? Value { get; set; } public int ExtraNum { get; set; } } ";
			yield return Case("item excluded first", KEYWORD, "List<Wrapper<Kw>>", "List<List<Kw>>");
			yield return Case("item excluded first in a dictionary", KEYWORD, "IReadOnlyDictionary<string, Wrapper<Kw>>", "Kw[][]");
			yield return Case("item excluded with its owner", KEYWORD + "public class Owner { public List<List<Kw>>? A { get; set; } public Kw? B { get; set; } } ", "List<Wrapper<Kw>>", "List<List<Owner>>");

			const string INTERNAL = "public class X { public int Num { get; set; } internal int Other { get; set; } } public class Host { public class Inner { public int Num { get; set; } internal int Other { get; set; } } } ";
			yield return Case("type with a warning as a member", INTERNAL, "List<List<X>>", "X", "CJSON0012");
			yield return Case("type with a warning as an item", INTERNAL, "Dictionary<string, X[]>[]", "List<X>", "CJSON0012");
			yield return Case("nested type with a warning", INTERNAL, "List<Host.Inner>", "Host.Inner", "CJSON0012");

			const string HOSTS = "public class A { public class Item { public int Num { get; set; } } } public class B { public class Item { public int Num { get; set; } } } ";
			yield return Case("same name as another item", HOSTS, "List<B.Item>", "List<A.Item>");
			yield return Case("same name as a member", HOSTS, "List<B.Item>", "A.Item");
			yield return Case("same name in its owner", HOSTS + "public class Owner { public A.Item? First { get; set; } public int Num { get; set; } } ", "List<List<B.Item>>", "List<List<Owner>>");

			const string SHAPES = "[System.Text.Json.Serialization.JsonPolymorphic] [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), \"circle\")] public abstract class Shape { public int Num { get; set; } } public class Circle : Shape { public int Radius { get; set; } } ";
			yield return Case("derived type", SHAPES, "List<List<Circle>>", "List<List<Shape>>");

			static TestCaseData Case(string name, string types, string member, string unrelated, string? diagnostic = null) => new TestCaseData(types, member, unrelated, diagnostic).SetArgDisplayNames(name);
		}

		[TestCaseSource(nameof(UnrelatedMembers))]
		public void Test_The_Format_Of_An_Item_Does_Not_Depend_On_The_Other_Members(string types, string member, string unrelated, string? diagnostic)
		{
			var item = $"public {member}? Items {{ get; set; }}";
			var other = $"public {unrelated}? Unrelated {{ get; set; }}";
			var expected = Run(item);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(expected, Does.Contain("7"), "control: the value is written");
				Assert.That(Run(item + other), Is.EqualTo(expected), "unrelated member after");
				Assert.That(Run(other + item), Is.EqualTo(expected), "unrelated member before");
			}

			string Run(string members)
			{
				var compilation = GeneratorProbeHarness.Compile($$"""
					using System.Collections.Generic;
					using SnowBank.Data;
					using SnowBank.Data.Json;

					namespace Probe
					{
						{{types}}
						public class Root { {{members}} }

						[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
						[CrystalSerializable(typeof(Root))]
						public static partial class Converters { }

						public static class Program
						{
							public static string Run()
							{
								var root = new Root();
								var property = typeof(Root).GetProperty("Items")!;
								property.SetValue(root, Create(property.PropertyType));
								var text = Converters.Root.ToJsonText(root);
								var packed = Converters.Root.Pack(root).ToJsonText();
								var again = Converters.Root.ToJsonText(Converters.Root.Deserialize(text));
								return text == packed && text == again ? text : text + " / " + packed + " / " + again;
							}

							private static object Create(System.Type type)
							{
								if (type == typeof(string)) return "k";
								if (type == typeof(int)) return 7;
								if (type.IsArray)
								{
									var array = System.Array.CreateInstance(type.GetElementType()!, 1);
									array.SetValue(Create(type.GetElementType()!), 0);
									return array;
								}
								if (type.IsGenericType && type.Namespace == "System.Collections.Generic")
								{
									var args = type.GetGenericArguments();
									var concrete = args.Length == 2 ? typeof(Dictionary<,>).MakeGenericType(args) : type;
									var items = System.Activator.CreateInstance(concrete)!;
									if (args.Length == 2) ((System.Collections.IDictionary) items).Add(Create(args[0]), Create(args[1]));
									else ((System.Collections.IList) items).Add(Create(args[0]));
									return items;
								}
								var instance = System.Activator.CreateInstance(type)!;
								foreach (var property in type.GetProperties()) property.SetValue(instance, Create(property.PropertyType));
								return instance;
							}
						}
					}
					""", $"ProbeAssembly_{Guid.NewGuid():N}"); // the assemblies are loaded, and must have distinct names
				var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation, GeneratorProbeHarness.ParseOptions);
				Assert.That(diagnostics.Select(static d => d.Id).Where(id => id != diagnostic), Is.Empty, members);
				Assert.That(output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Id != diagnostic), Is.Empty, members);

				using var stream = new MemoryStream();
				Assert.That(output.Emit(stream).Success, Is.True, members);
				return (string) System.Reflection.Assembly.Load(stream.ToArray()).GetType("Probe.Program")!.GetMethod("Run")!.Invoke(null, null)!;
			}
		}

		[TestCase("public List<List<Item?>>? A { get; set; } public List<List<Item>>? B { get; set; }")]
		[TestCase("public List<List<Item>>? B { get; set; } public List<List<Item?>>? A { get; set; }")]
		public void Test_The_Signatures_Of_An_Item_Type_Do_Not_Depend_On_The_First_Reference(string members)
		{
			var compilation = GeneratorProbeHarness.Compile($$"""
				using System.Collections.Generic; using SnowBank.Data; using SnowBank.Data.Json;
				namespace Probe
				{
					public class Item { public int A { get; set; } }
					public class Root { {{members}} }
					[CrystalJsonConverter] [CrystalSerializable(typeof(Root))] public static partial class Converters { }
				}
				""", GeneratorProbeHarness.ParseOptions);
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation, GeneratorProbeHarness.ParseOptions);
			Assert.That(diagnostics, Is.Empty);
			var method = output.GetTypeByMetadataName("Probe.Converters+Item")!.GetMembers("ToJsonText").OfType<IMethodSymbol>().First();
			Assert.That(method.Parameters[0].NullableAnnotation, Is.EqualTo(NullableAnnotation.NotAnnotated));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void Test_The_Cost_Of_A_Container_Is_Proportional_To_Its_Size(bool isUnsupported)
		{
			// the allocated memory is a stable measure of the work, and the time is not
			_ = Measure(50);
			long small = Measure(100);
			long large = Measure(400);
			Log($"100 types: {small:N0} bytes, 400 types: {large:N0} bytes");
			Assert.That(large, Is.LessThan(small * 6), "4 times more types");

			long Measure(int count)
			{
				var sb = new StringBuilder("using System.Collections.Generic; using SnowBank.Data; using SnowBank.Data.Json; namespace Probe {\n");
				for (int i = 0; i < count; i++)
				{ // each type refers to all the others
					sb.AppendLine($"public class T{i} {{ public int A {{ get; set; }} public List<T{(i + 1) % count}>? Next {{ get; set; }} public List<List<T{(i + 13) % count}>>? Items {{ get; set; }} }}");
				}
				if (isUnsupported)
				{ // the last type of a chain is not supported, and neither are the ones that lead to it
					for (int i = 0; i < count; i++) sb.AppendLine($"public class U{i} {{ public List<List<U{i + 1}>>? Items {{ get; set; }} public U{i + 1}? Next {{ get; set; }} }}");
					sb.AppendLine($"public class U{count} {{ public int @class {{ get; set; }} }}");
					sb.Append("public class Root { ");
					for (int i = 0; i < count; i++) sb.Append($"public List<List<U{i}>>? M{i} {{ get; set; }} ");
					sb.AppendLine("}");
				}
				sb.AppendLine($"[CrystalJsonConverter] [CrystalSerializable(typeof(T0))] {(isUnsupported ? "[CrystalSerializable(typeof(Root))]" : "")} public static partial class Converters {{ }} }}");

				var compilation = GeneratorProbeHarness.Compile(sb.ToString(), GeneratorProbeHarness.ParseOptions);
				GeneratorDriver driver = CSharpGeneratorDriver.Create([ new CrystalJsonSourceGenerator().AsSourceGenerator() ], parseOptions: GeneratorProbeHarness.ParseOptions);
				long before = GC.GetAllocatedBytesForCurrentThread();
				var result = driver.RunGenerators(compilation).GetRunResult();
				long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
				Assert.That(result.Diagnostics, Is.Empty);
				Assert.That(result.GeneratedTrees, Has.Length.GreaterThanOrEqualTo(count));
				return allocated;
			}
		}

		[Test]
		public void Test_An_Item_Type_With_A_Larger_Instance_Of_Itself_Is_Left_To_The_Runtime()
		{
			var (ids, problems) = Generate("""
				public class Growing<T> { public T? Value { get; set; } public Growing<Growing<T>>? Next { get; set; } }
				public class Nested<T> { public T? Value { get; set; } public List<List<Nested<Nested<T>>>>? Next { get; set; } }
				public class Root { public List<Growing<int>>? One { get; set; } public List<Nested<int>>? Two { get; set; } }
				""");
			Assert.That(ids, Is.Empty);
			Assert.That(problems, Is.Empty);
		}

		[Test]
		public void Test_Nullable_Type_Arguments_Compile_Without_Warnings()
		{
			var (ids, problems) = Generate("""
				public class P
				{
					public (int A, P? B) T { get; set; }
					public KeyValuePair<string, P?> K { get; set; }
					public KeyValuePair<string, P?>? L { get; set; }
					public (int, List<P?>)? M { get; set; }
					public KeyValuePair<string, List<string?>> N { get; set; }
					public required KeyValuePair<string, P?> O { get; set; }
					public List<string?> Q { get; set; } = new();
					public HashSet<string?>? R { get; set; }
					public string?[]? S { get; set; }
					public Dictionary<string, P?> U { get; set; } = new();
				}
				public class Root { public List<List<P>>? Items { get; set; } public P? Direct { get; set; } }
				""");
			Assert.That(ids, Is.Empty);
			Assert.That(problems, Is.Empty);
		}

		[Test]
		public void Test_Two_Member_Types_With_The_Same_Name_Are_Reported()
		{
			const string HOSTS = """
				public class A { public class Item { public int X { get; set; } } }
				public class B { public class Item { public int Y { get; set; } } }
				""";
			var (ids, problems) = Generate(HOSTS + "public class Root { public A.Item? First { get; set; } public B.Item? Second { get; set; } }");
			Assert.That(ids, Is.EqualTo(new[] { "CJSON0031" }));
			Assert.That(problems, Is.Empty);

			// an item type has another generated name
			(ids, problems) = Generate(HOSTS + "public class Root { public List<A.Item>? First { get; set; } public List<B.Item>? Second { get; set; } }");
			Assert.That(ids, Is.Empty);
			Assert.That(problems, Is.Empty);

			// control: one of the two types alone is not reported
			(ids, problems) = Generate(HOSTS + "public class Root { public List<A.Item>? First { get; set; } }");
			Assert.That(ids, Is.Empty);
			Assert.That(problems, Is.Empty);
		}

		[Test]
		public void Test_Two_Registered_Types_With_The_Same_Name_Have_Their_Own_Converter()
		{
			var compilation = GeneratorProbeHarness.Compile("""
				using SnowBank.Data;
				using SnowBank.Data.Json;

				namespace Probe.A { public class Item { public int X { get; set; } } }
				namespace Probe.B { public class Item { public string? Y { get; set; } } }
				namespace Probe
				{
					public class Root { public A.Item? First { get; set; } public B.Item? Second { get; set; } }

					[CrystalJsonConverter(CrystalJsonSerializerDefaults.Web)]
					[CrystalSerializable(typeof(A.Item))]
					[CrystalSerializable(typeof(B.Item))]
					[CrystalSerializable(typeof(Root))]
					public static partial class Converters { }
				}
				""", GeneratorProbeHarness.ParseOptions);
			var (output, diagnostics) = GeneratorProbeHarness.RunGenerator(compilation, GeneratorProbeHarness.ParseOptions);
			Assert.That(diagnostics.Select(static d => d.Id), Is.Empty);
			Assert.That(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning), Is.Empty);

			// each holder of the container packs one type
			var packed = output.GetTypeByMetadataName("Probe.Converters")!.GetTypeMembers()
				.ToDictionary(
					static holder => holder.Name,
					static holder => holder.GetMembers("Pack").OfType<IMethodSymbol>().Select(static m => m.Parameters[0].Type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString()).FirstOrDefault()
				);
			Assert.That(packed, Does.ContainKey("Item").WithValue("Probe.A.Item"), "the first registration keeps the simple name");
			Assert.That(packed, Does.ContainKey("Probe_B_Item").WithValue("Probe.B.Item"));
			Assert.That(packed, Does.ContainKey("Root").WithValue("Probe.Root"));
		}

		[Test]
		public void Test_Collections_Without_A_Setter_Compile_Without_Warnings()
		{
			var (ids, problems) = Generate("""
				public class Item { public int X { get; set; } }
				public class Root
				{
					public List<int> Numbers { get; } = new();
					public List<string> Names { get; } = new();
					public List<string?> NamesOrNull { get; } = new();
					public List<List<int>> Nested { get; } = new();
					public List<int[]> Arrays { get; } = new();
					public List<object> Things { get; } = new();
					public List<System.Uri> Links { get; } = new();
					public List<Item> Items { get; } = new();
					public List<Item?> ItemsOrNull { get; } = new();
					public HashSet<string> Tags { get; } = new();
					public ICollection<string> Labels { get; } = new List<string>();
					public Dictionary<string, int> Counts { get; } = new();
					public Dictionary<string, string> Texts { get; } = new();
					public Dictionary<string, Item> ByName { get; } = new();
					public Dictionary<string, Item?> ByNameOrNull { get; } = new();
					public Dictionary<int, List<string>> Groups { get; } = new();
					public List<int>? Absent { get; }
				}
				""");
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
