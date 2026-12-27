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

namespace SnowBank.Data.Json.Tests
{
	using System.Collections;
	using System.Collections.Concurrent;
	using System.Collections.ObjectModel;
	using System.Collections.Specialized;
	using System.Globalization;
	using System.Numerics;
	using System.Runtime.CompilerServices;
	using System.Runtime.Serialization.Json;

	/// <summary>Values that <see cref="DataContractJsonSerializer"/> writes in a form of its own: <see cref="CrystalJsonSettings.DataContractCompat"/> writes the same form, and it is read with any settings</summary>
	/// <remarks>Each expected output comes from the legacy serializer itself.</remarks>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	[SetInvariantCulture]
	public sealed class CrystalJsonDcjsValueFormsFacts : SimpleTest
	{

		private static string DcjsSerialize<T>(T dto)
		{
			var serializer = new DataContractJsonSerializer(typeof(T));
			using var ms = new MemoryStream();
			serializer.WriteObject(ms, dto);
			return System.Text.Encoding.UTF8.GetString(ms.ToArray());
		}

		private static T DcjsDeserialize<T>(string json)
		{
			var serializer = new DataContractJsonSerializer(typeof(T));
			using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
			return (T) serializer.ReadObject(ms)!;
		}

		/// <summary>Host with a second member, to detect a value that is not read to its end</summary>
		public sealed class Host<T>
		{
			public int After { get; set; }

			public T? Value { get; set; }
		}

		public sealed class Point
		{
			public int X { get; set; }
		}

		private static readonly DateTime Date = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

		private static TestCaseData Case<T>(string name, T value) => new TestCaseData(value) { TypeArgs = [ typeof(T) ] }.SetArgDisplayNames(name);

		/// <summary>Values that have the same text with both serializers</summary>
		public static IEnumerable<TestCaseData> SameText()
		{
			yield return Case("char", 'c');
			yield return Case("char zero", '\0');
			yield return Case("sbyte", (sbyte) -5);
			yield return Case("ulong", ulong.MaxValue);
			yield return Case("decimal", 1.50m);
			yield return Case("double", 0.1);
			yield return Case("NaN", double.NaN);
			yield return Case("infinity", double.PositiveInfinity);
			yield return Case("negative infinity", float.NegativeInfinity);
			yield return Case("infinities", new[] { double.PositiveInfinity, double.NegativeInfinity, double.NaN });
			yield return Case("DateTime", Date);
			yield return Case("DateTimeOffset", new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)));
			yield return Case("DateTimeOffset west", new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromMinutes(-210)));
			yield return Case("DateTimeOffset min", DateTimeOffset.MinValue);
			yield return Case("DateTimeOffset?", (DateTimeOffset?) new DateTimeOffset(Date));
			yield return Case("List<DateTimeOffset>", new List<DateTimeOffset> { new(Date) });
			yield return Case("TimeSpan", new TimeSpan(1, 2, 3, 4, 5));
			yield return Case("TimeSpan negative", -new TimeSpan(1, 2, 3, 4, 5));
			yield return Case("Guid", new Guid("00112233-4455-6677-8899-aabbccddeeff"));
			yield return Case("Guid empty", Guid.Empty);
			yield return Case("Guid?[]", new Guid?[] { Guid.Empty, null });
			yield return Case("Uri", new Uri("http://example.org/a%20b"));
			yield return Case("Uri relative", new Uri("a/b", UriKind.Relative));
			yield return Case("enum", DayOfWeek.Friday);
			yield return Case("Version", new Version(1, 2));
			yield return Case("Version 4", new Version(1, 2, 3, 4));
			yield return Case("List<Version>", new List<Version> { new(1, 2, 3) });
			yield return Case("BigInteger", new BigInteger(-12345));
#if !NET11_0_OR_GREATER // the legacy serializer of .NET 11 throws for a value that does not fit in 32 bits
			yield return Case("BigInteger int.MinValue", new BigInteger(int.MinValue));
			yield return Case("BigInteger large", BigInteger.Pow(10, 30));
			yield return Case("BigInteger large negative", -BigInteger.Pow(10, 70));
#endif
			yield return Case("Complex", new Complex(1, 2));
			yield return Case("byte[]", new byte[] { 1, 2, 3 });
			yield return Case("byte[] empty", Array.Empty<byte>());
			yield return Case("byte[][]", new[] { new byte[] { 1, 2 }, [ 3 ] });
			yield return Case("List<byte[]>", new List<byte[]> { new byte[] { 1 } });
			yield return Case("ArraySegment<byte>", new ArraySegment<byte>([ 1, 2, 3 ]));
			yield return Case("ArraySegment<int>", new ArraySegment<int>([ 1, 2, 3 ]));
			yield return Case("ArraySegment without an array", default(ArraySegment<int>));
			yield return Case("ReadOnlyCollection<int>", new ReadOnlyCollection<int>([ 1, 2 ]));
			yield return Case("ReadOnlyCollection<byte>", new ReadOnlyCollection<byte>([ 1, 2 ]));
			yield return Case("ReadOnlyCollection<Point>", new ReadOnlyCollection<Point>([ new() { X = 1 } ]));
			yield return Case("List<ReadOnlyCollection>", new List<ReadOnlyCollection<int>> { new([ 1 ]) });
			yield return Case("ArrayList", new ArrayList { 1, "a" });
			yield return Case("StringCollection", new StringCollection { "a" });
			yield return Case("KeyValuePair<string,int>", new KeyValuePair<string, int>("a", 1));
			yield return Case("KeyValuePair<string,string>", new KeyValuePair<string, string?>("a", null));
			yield return Case("KeyValuePair<long,long>", new KeyValuePair<long, long>(1, 2));
			yield return Case("KeyValuePair<Guid,DateTimeOffset>", new KeyValuePair<Guid, DateTimeOffset>(Guid.Empty, new(Date)));
			yield return Case("List<KeyValuePair>", new List<KeyValuePair<string, int>> { new("a", 1) });
			yield return Case("Tuple<int,string>", Tuple.Create(1, "a"));
			yield return Case("Tuple with null", Tuple.Create((string?) null, 1));
			yield return Case("Tuple of nulls", Tuple.Create((string?) null, (string?) null));
			yield return Case("Tuple of forms", Tuple.Create(new byte[] { 1 }, Guid.Empty, new KeyValuePair<int, int>(1, 2)));
		}

		/// <summary>Dictionaries, which the DOM always holds as objects</summary>
		public static IEnumerable<TestCaseData> Dictionaries()
		{
			yield return Case("Dictionary<string,byte[]>", new Dictionary<string, byte[]> { ["a"] = [ 1, 2 ] });
			yield return Case("Dictionary<string,KeyValuePair>", new Dictionary<string, KeyValuePair<string, int>> { ["x"] = new("a", 1) });
			yield return Case("Dictionary<string,Guid>", new Dictionary<string, Guid> { ["x"] = Guid.Empty });
			yield return Case("Dictionary<Guid,int>", new Dictionary<Guid, int> { [Guid.Empty] = 1 });
			yield return Case("Dictionary<DayOfWeek,int>", new Dictionary<DayOfWeek, int> { [DayOfWeek.Friday] = 1 });
			yield return Case("Dictionary<DateTime,int>", new Dictionary<DateTime, int> { [Date] = 1 });
			yield return Case("Dictionary<double,double>", new Dictionary<double, double> { [1.5] = double.PositiveInfinity });
			yield return Case("SortedDictionary", new SortedDictionary<string, int> { ["b"] = 2, ["a"] = 1 });
			yield return Case("ConcurrentDictionary", new ConcurrentDictionary<string, int> { ["a"] = 1 });
			yield return Case("IDictionary<string,int>", (IDictionary<string, int>) new Dictionary<string, int> { ["a"] = 1 });
			yield return Case("Hashtable", new Hashtable { ["a"] = 1 });
			yield return Case("IDictionary", (IDictionary) new Hashtable { ["a"] = 1 });
			yield return Case("OrderedDictionary", new OrderedDictionary { ["a"] = 1 });
		}

		/// <summary>Queues and stacks, whose text also has the version and the free space with the legacy serializer</summary>
		public static IEnumerable<TestCaseData> QueuesAndStacks()
		{
			yield return Case("Queue<int>", new Queue<int>([ 1, 2, 3 ]));
			yield return Case("Queue<int> empty", new Queue<int>());
			yield return Case("Queue<byte[]>", new Queue<byte[]>([ [ 1, 2 ], [ ] ]));
			yield return Case("Queue", new Queue(new[] { "a", "b" }));
			yield return Case("Stack<int>", new Stack<int>([ 1, 2, 3 ]));
			yield return Case("Stack<Guid>", new Stack<Guid>([ Guid.Empty ]));
			yield return Case("Stack", new Stack(new[] { "a", "b" }));
			yield return Case("List<Queue<int>>", new List<Queue<int>> { new([ 1, 2 ]), new() });
			yield return Case("Dictionary<string,Stack<int>>", new Dictionary<string, Stack<int>> { ["a"] = new([ 1, 2 ]) });
			yield return Case("List<double?>", new List<double?> { double.NegativeInfinity, null });
			yield return Case("char?[]", new char?[] { '\0', null, 'c' });
			yield return Case("Guid?", (Guid?) Guid.Empty);
			yield return Case("Complex?", (Complex?) new Complex(1, -2));
			yield return Case("BigInteger[]", new BigInteger[] { 0, -1, BigInteger.Pow(2, 100) });
			yield return Case("ArraySegment range", new ArraySegment<int>([ 1, 2, 3, 4 ], 1, 2));
			yield return Case("ArraySegment empty", new ArraySegment<byte>([ ]));
			yield return Case("ReadOnlyCollection empty", new ReadOnlyCollection<string>([ ]));
			yield return Case("Dictionary<Version,Version>", new Dictionary<Version, Version> { [new(1, 2)] = new(1, 2, 3) });
			yield return Case("IList<byte>", (IList<byte>) new byte[] { 1, 2 });
			yield return Case("Tuple<Tuple>", Tuple.Create(Tuple.Create(new Version(1, 2), DateTimeOffset.MinValue)));
		}

		[TestCaseSource(nameof(SameText))]
		[TestCaseSource(nameof(Dictionaries))]
		[TestCaseSource(nameof(QueuesAndStacks))]
		public void Test_The_Value_Reads_Back<T>(T value)
			where T : notnull
		{
			var host = new Host<T> { Value = value, After = 1 };
			var compat = CrystalJsonSettings.DataContractCompat;
			var text = CrystalJson.Serialize(host, compat);
			var packed = JsonValue.FromValue(host, compat);

			using (Assert.EnterMultipleScope())
			{
				Verify(CrystalJson.Deserialize<Host<T>>(text, compat), "text");
				Verify(CrystalJson.Deserialize<Host<T>>(text), "text, default settings");
				Verify(packed.Required<Host<T>>(), "DOM");
				Verify(CrystalJson.Deserialize<Host<T>>(packed.ToJsonText(compat), compat), "text of the DOM");

				Assert.That(Describe(CrystalJson.Deserialize<T>(CrystalJson.Serialize(value, compat), compat)), Is.EqualTo(Describe(value)), "root");
				Assert.That(Describe(CrystalJson.Deserialize<List<T>>(CrystalJson.Serialize(new List<T> { value }, compat), compat)), Is.EqualTo($"[ {Describe(value)} ]"), "item");
			}

			void Verify(Host<T> actual, string label)
			{
				Assert.That(Describe(actual.Value), Is.EqualTo(Describe(value)), label);
				if (!typeof(T).IsInterface) Assert.That(actual.Value?.GetType(), Is.EqualTo(value.GetType()), label);
				Assert.That(actual.After, Is.EqualTo(1), label);
			}
		}

		/// <summary>Writes a value as text without the JSON serializer. Two dates with the same instant and different offsets have different texts.</summary>
		private static string Describe(object? value)
		{
			switch (value)
			{
				case null: return "null";
				case string s: return "'" + s + "'";
				case char c: return "char " + (int) c;
				case double d: return d.ToString("R", CultureInfo.InvariantCulture);
				case float f: return f.ToString("R", CultureInfo.InvariantCulture);
				case DateTime or DateTimeOffset: return ((IFormattable) value).ToString("O", CultureInfo.InvariantCulture);
				case Uri uri: return uri.OriginalString;
				case Point point: return "X=" + point.X;
				case ArraySegment<int> { Array: null }: return "no array";
				case ITuple tuple: return "( " + string.Join(", ", Enumerable.Range(0, tuple.Length).Select(i => Describe(tuple[i]))) + " )";
				case DictionaryEntry entry: return Describe(entry.Key) + ": " + Describe(entry.Value);
				case IEnumerable items: return "[ " + string.Join(", ", items.Cast<object?>().Select(Describe)) + " ]";
			}

			var type = value.GetType();
			if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
			{
				return Describe(type.GetProperty("Key")!.GetValue(value)) + ": " + Describe(type.GetProperty("Value")!.GetValue(value));
			}
			return value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value.ToString()!;
		}

		[TestCaseSource(nameof(SameText))]
		[TestCaseSource(nameof(Dictionaries))]
		public void Test_The_Text_Is_The_Text_Of_The_Legacy_Serializer<T>(T value)
		{
			var host = new Host<T> { Value = value, After = 1 };
			var legacy = DcjsSerialize(host);
			var settings = CrystalJsonSettings.DataContractCompat.Compacted();

			using (Assert.EnterMultipleScope())
			{
				Assert.That(Normalize(CrystalJson.Serialize(host, settings)), Is.EqualTo(Normalize(legacy)), "same text");
				Assert.That(Normalize(CrystalJson.Serialize(CrystalJson.Deserialize<Host<T>>(legacy), settings)), Is.EqualTo(Normalize(legacy)), "the legacy text is read");
			}
		}

		[TestCaseSource(nameof(SameText))]
		public void Test_The_Packed_Value_Has_The_Same_Form<T>(T value)
		{
			var host = new Host<T> { Value = value, After = 1 };
			var settings = CrystalJsonSettings.DataContractCompat.Compacted();

			using (Assert.EnterMultipleScope())
			{
				var packed = JsonValue.FromValue(host, settings);
				Assert.That(Normalize(packed.ToJsonText(settings)), Is.EqualTo(Normalize(DcjsSerialize(host))));

				var frozen = JsonValue.ReadOnly.FromValue(host, settings);
				Assert.That(frozen.ToJsonText(settings), Is.EqualTo(packed.ToJsonText(settings)));
				Assert.That(IsFrozen(frozen), Is.True, "read-only at any depth");
			}
		}

		/// <summary>Same value, whatever the order of the members and the escaping of the slashes</summary>
		private static string Normalize(string json)
		{
			return SortMembers(JsonObject.Parse(json)).ToJsonText(CrystalJsonSettings.JsonCompact);

			static JsonValue SortMembers(JsonValue value) => value switch
			{
				JsonObject obj => JsonObject.Create(obj.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new KeyValuePair<string, JsonValue>(kv.Key, SortMembers(kv.Value)))),
				JsonArray array => JsonArray.FromValues(array.Select(SortMembers)),
				_ => value,
			};
		}

		private static bool IsFrozen(JsonValue value) => value.IsReadOnly && value switch
		{
			JsonObject obj => obj.Values.All(IsFrozen),
			JsonArray array => array.All(IsFrozen),
			_ => true,
		};

		[Test]
		public void Test_The_Legacy_Serializer_Reads_Queues_And_Stacks()
		{
			// the version and the free space of these collections are not in our output
			var settings = CrystalJsonSettings.DataContractCompat;
			int[] items = [ 1, 2, 3 ];

			using (Assert.EnterMultipleScope())
			{
				var queue = new Host<Queue<int>> { Value = new(items) };
				Assert.That(DcjsDeserialize<Host<Queue<int>>>(CrystalJson.Serialize(queue, settings)).Value, Is.EqualTo(items));
				Assert.That(DcjsDeserialize<Host<Queue<int>>>(JsonValue.FromValue(queue, settings).ToJsonText(settings)).Value, Is.EqualTo(items));

				var stack = new Host<Stack<int>> { Value = new(items) };
				Assert.That(DcjsDeserialize<Host<Stack<int>>>(CrystalJson.Serialize(stack, settings)).Value, Is.EqualTo(stack.Value));
				Assert.That(DcjsDeserialize<Host<Stack<int>>>(JsonValue.FromValue(stack, settings).ToJsonText(settings)).Value, Is.EqualTo(stack.Value));

				var queue2 = DcjsDeserialize<Host<Queue>>(CrystalJson.Serialize(new Host<Queue> { Value = new(items) }, settings)).Value!;
				Assert.That(queue2, Is.EqualTo(items));
				queue2.Enqueue(4);
				Assert.That(queue2, Is.EqualTo((int[]) [ 1, 2, 3, 4 ]), "the queue can grow");

				Assert.That(DcjsDeserialize<Host<Stack>>(CrystalJson.Serialize(new Host<Stack> { Value = new(items) }, settings)).Value, Is.EqualTo((int[]) [ 3, 2, 1 ]));
			}
		}

		[Test]
		public void Test_The_Legacy_Text_Of_Queues_And_Stacks_Is_Read()
		{
			// the first item is not at the start of the array, and the last items are before it
			var queue = new Queue<int>([ 1, 2, 3, 4 ]);
			queue.Dequeue();
			queue.Dequeue();
			queue.Enqueue(5);

			var stack = new Stack<int>([ 1, 2, 3 ]);
			stack.Pop();

			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Deserialize<Host<Queue<int>>>(DcjsSerialize(new Host<Queue<int>> { Value = queue })).Value, Is.EqualTo((int[]) [ 3, 4, 5 ]));
				Assert.That(CrystalJson.Deserialize<Host<Stack<int>>>(DcjsSerialize(new Host<Stack<int>> { Value = stack })).Value, Is.EqualTo((int[]) [ 2, 1 ]));
				Assert.That(CrystalJson.Deserialize<Host<Queue>>(DcjsSerialize(new Host<Queue> { Value = new Queue(queue) })).Value, Is.EqualTo((int[]) [ 3, 4, 5 ]));
				Assert.That(CrystalJson.Deserialize<Host<Stack>>(DcjsSerialize(new Host<Stack> { Value = new Stack(new[] { 1, 2 }) })).Value, Is.EqualTo((int[]) [ 2, 1 ]));
				Assert.That(CrystalJson.Deserialize<Host<Queue<int>>>(DcjsSerialize(new Host<Queue<int>> { Value = new() })).Value, Is.Empty);
			}
		}

		[Test]
		public void Test_An_Object_With_Other_Fields_Is_Not_A_Collection()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var type in (Type[]) [ typeof(Queue<int>), typeof(Stack<int>), typeof(ReadOnlyCollection<int>), typeof(ArraySegment<int>), typeof(Version), typeof(Tuple<int>), typeof(Complex), typeof(BigInteger), typeof(List<int>), typeof(HashSet<int>), typeof(Collection<int>) ])
				{
					Assert.That(() => JsonObject.Parse("""{ "X": 1 }""").Bind(type), Throws.InstanceOf<JsonBindingException>(), type.Name);
				}
				Assert.That(() => JsonObject.Parse("""{ "_array": [ 1 ], "_head": 5, "_size": 1 }""").Bind(typeof(Queue<int>)), Throws.InstanceOf<JsonBindingException>(), "the head is outside the array");
				Assert.That(() => JsonObject.Parse("""{ "_array": [ 1 ], "_size": 2 }""").Bind(typeof(Stack<int>)), Throws.InstanceOf<JsonBindingException>(), "more items than the array");
			}
		}

		[Test]
		public void Test_A_Collection_In_A_Member_With_An_Interface_Type_Is_An_Array()
		{
			var json = CrystalJson.Serialize(new Host<IEnumerable<int>> { Value = new Queue<int>([ 1, 2 ]) }, CrystalJsonSettings.DataContractCompat);
			Assert.That(JsonObject.Parse(json)["Value"], IsJson.EqualTo((int[]) [ 1, 2 ]));
		}

		[Test]
		public void Test_The_Default_Output_Has_No_Legacy_Form()
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Serialize(new byte[] { 1, 2, 3 }), Is.EqualTo("\"AQID\""));
				Assert.That(CrystalJson.Serialize(new KeyValuePair<string, int>("a", 1)), Is.EqualTo("""[ "a", 1 ]"""));
				Assert.That(CrystalJson.Serialize(Tuple.Create(1, "a")), Is.EqualTo("""{ "Item1": 1, "Item2": "a" }"""));
				Assert.That(CrystalJson.Serialize(new Version(1, 2, 3)), Is.EqualTo("\"1.2.3\""));
				Assert.That(CrystalJson.Serialize(new Queue<int>([ 1, 2 ])), Is.EqualTo("[ 1, 2 ]"));
				Assert.That(CrystalJson.Serialize(double.PositiveInfinity), Is.EqualTo("Infinity"));
				Assert.That(CrystalJson.Serialize(new BigInteger(12345)), Is.EqualTo("12345"));

				var settings = CrystalJsonSettings.Json.WithDataContractValues();
				Assert.That(settings.DataContractValues, Is.True);
				Assert.That(CrystalJson.Serialize(new byte[] { 1, 2, 3 }, settings), Is.EqualTo("[ 1, 2, 3 ]"));
				Assert.That(settings.WithoutDataContractValues(), Is.SameAs(CrystalJsonSettings.Json));
			}
		}

	}

}
