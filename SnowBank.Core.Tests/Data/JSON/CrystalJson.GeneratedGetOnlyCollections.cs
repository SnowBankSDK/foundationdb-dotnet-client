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

namespace SnowBank.Data.Json.Tests
{

	/// <summary>A type whose collections have no setter: the constructor creates them, and a reader adds the items</summary>
	public sealed class GenGetOnlyBag
	{
		public string? Name { get; set; }

		public List<int> Numbers { get; } = new();

		public Dictionary<string, int> Counts { get; } = new();

		public HashSet<string> Tags { get; } = new();

		public List<GenGetOnlyItem> Items { get; } = new();

		public ICollection<string> Labels { get; } = new List<string>();

		/// <summary>Starts with one item, which a reader keeps</summary>
		public List<string> Seeded { get; } = new() { "seed" };

		/// <summary>Starts with one entry</summary>
		public Dictionary<string, int> SeededCounts { get; } = new() { ["seed"] = 1 };

		/// <summary>The getter of this property returns a fixed-size collection</summary>
		public int[] Fixed { get; } = new int[2];

		/// <summary>The getter of this property returns null</summary>
		public List<int>? Absent { get; }
	}

	public sealed record GenGetOnlyItem
	{
		public required string Id { get; init; }
	}

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(GenGetOnlyBag))]
	[CrystalSerializable(typeof(GenGetOnlyItem))]
	public static partial class GenGetOnlyConverters { }

	/// <summary>A generated converter fills a collection that has no setter, as the runtime serializer does</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	[SetInvariantCulture]
	public sealed class CrystalJsonGeneratedGetOnlyCollectionFacts : SimpleTest
	{

		private const string Document = """{ "Name": "bag", "Numbers": [ 5, 6 ], "Counts": { "a": 1, "b": 2 }, "Tags": [ "x", "y" ], "Items": [ { "Id": "i1" } ], "Labels": [ "l1" ], "Seeded": [ "more" ] }""";

		private static void AssertFilled(GenGetOnlyBag bag)
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(bag.Name, Is.EqualTo("bag"));
				Assert.That(bag.Numbers, Is.EqualTo(new[] { 5, 6 }));
				Assert.That(bag.Counts, Is.EquivalentTo(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }));
				Assert.That(bag.Tags, Is.EquivalentTo(new[] { "x", "y" }));
				Assert.That(bag.Items.Select(x => x.Id), Is.EqualTo(new[] { "i1" }));
				Assert.That(bag.Labels, Is.EqualTo(new[] { "l1" }));
				Assert.That(bag.Seeded, Is.EqualTo(new[] { "seed", "more" }));
				Assert.That(bag.Absent, Is.Null);
			}
		}

		[Test]
		public void Test_Runtime_Fills_Collections_Without_A_Setter()
		{
			AssertFilled(CrystalJson.Deserialize<GenGetOnlyBag>(Document)!);
		}

		[Test]
		public void Test_Generated_Unpack_Fills_Collections_Without_A_Setter()
		{
			AssertFilled(GenGetOnlyConverters.GenGetOnlyBag.Unpack(JsonValue.Parse(Document)));
		}

		[Test]
		public void Test_Generated_Round_Trip_Keeps_The_Items()
		{
			var bag = new GenGetOnlyBag { Name = "bag" };
			bag.Numbers.AddRange([ 5, 6 ]);
			bag.Counts["a"] = 1;
			bag.Counts["b"] = 2;
			bag.Tags.Add("x");
			bag.Tags.Add("y");
			bag.Items.Add(new() { Id = "i1" });
			bag.Labels.Add("l1");
			bag.Seeded.Clear();
			bag.SeededCounts.Clear();
			bag.Seeded.Add("more");

			var json = GenGetOnlyConverters.GenGetOnlyBag.ToJsonText(bag);
			Log(json);
			var decoded = GenGetOnlyConverters.GenGetOnlyBag.Unpack(JsonValue.Parse(json));
			AssertFilled(decoded);
			Assert.That(decoded.Fixed, Is.EqualTo(new[] { 0, 0 }), "a fixed-size collection is left as the constructor made it");
		}

		[Test]
		public void Test_Generated_Unpack_Leaves_A_Collection_Alone_When_Its_Value_Is_Missing_Or_Null()
		{
			var decoded = GenGetOnlyConverters.GenGetOnlyBag.Unpack(JsonValue.Parse("""{ "Name": "bag", "Numbers": null }"""));
			var expected = CrystalJson.Deserialize<GenGetOnlyBag>("""{ "Name": "bag", "Numbers": null }""")!;
			using (Assert.EnterMultipleScope())
			{
				Assert.That(decoded.Numbers, Is.Empty);
				Assert.That(decoded.Counts, Is.Empty);
				Assert.That(decoded.Seeded, Is.EqualTo(new[] { "seed" }));
				Assert.That(decoded.Seeded, Is.EqualTo(expected.Seeded));
				Assert.That(decoded.Numbers, Is.EqualTo(expected.Numbers));
			}
		}


		[Test]
		public void Test_Generated_Unpack_Throws_Like_The_Runtime_For_A_Key_That_The_Collection_Holds()
		{
			const string DOCUMENT = """{ "SeededCounts": { "other": 2, "seed": 3 } }""";

			var expected = Assert.Throws<JsonBindingException>(() => CrystalJson.Deserialize<GenGetOnlyBag>(DOCUMENT))!;
			var actual = Assert.Throws<JsonBindingException>(() => GenGetOnlyConverters.GenGetOnlyBag.Unpack(JsonValue.Parse(DOCUMENT)))!;
			Log(expected.Message);
			Log(actual.Message);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(actual.Message, Is.EqualTo(expected.Message));
				Assert.That(actual.InnerException, Is.InstanceOf(expected.InnerException!.GetType()));
				Assert.That(actual.Path, Is.EqualTo(expected.Path));
				Assert.That(actual.TargetType, Is.EqualTo(expected.TargetType));
			}

			// a key that the collection does not hold is added
			var bag = GenGetOnlyConverters.GenGetOnlyBag.Unpack(JsonValue.Parse("""{ "SeededCounts": { "other": 2 } }"""));
			Assert.That(bag.SeededCounts, Is.EquivalentTo(new Dictionary<string, int> { ["seed"] = 1, ["other"] = 2 }));
		}

	}

}
