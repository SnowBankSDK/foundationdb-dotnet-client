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
	using System.Collections.Immutable;
	using System.Collections.ObjectModel;
	using System.Diagnostics.CodeAnalysis;
	using System.Net;
	using System.Numerics;
	using NodaTime;

	/// <summary>Every value has one JSON form, whatever the writer (text or DOM) and the place (root, item, dictionary value, member), and each reader returns the original value</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	[SetInvariantCulture]
	public sealed class CrystalJsonValueRoundTripFacts : SimpleTest
	{

		public sealed class Holder<T>
		{
			public T? Value { get; set; }
		}

		/// <summary>Writes an enum as text that differs from the name of the value</summary>
		public sealed class ShadeConverter : IJsonMemberConverter<Shade>
		{
			public JsonValue Pack(ref CrystalJsonPackContext context, Shade value) => JsonString.Return("#" + value);

			public Shade Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver)
				=> (Shade) Enum.Parse(typeof(Shade), value.ToString().Substring(1));
		}

		[JsonConvertWith(typeof(ShadeConverter))]
		public enum Shade
		{
			Light,
			Dark,
		}

		/// <summary>Writes an enum as an object</summary>
		public sealed class LevelConverter : IJsonMemberConverter<Level>
		{
			public JsonValue Pack(ref CrystalJsonPackContext context, Level value) => JsonObject.Create([ ("level", (int) value) ]);

			public Level Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => (Level) value["level"].Required<int>();
		}

		[JsonConvertWith(typeof(LevelConverter))]
		public enum Level
		{
			Low,
			High,
		}

		public static IEnumerable<TestCaseData> Values()
		{
			static TestCaseData Case<T>(T value, string json) where T : notnull => new TestCaseData(value, json) { TypeArgs = [ typeof(T) ] }.SetArgDisplayNames(typeof(T).Name, json);

			yield return Case(true, "true");
			yield return Case('c', "\"c\"");
			yield return Case((sbyte) -5, "-5");
			yield return Case((byte) 5, "5");
			yield return Case((short) -5, "-5");
			yield return Case((ushort) 5, "5");
			yield return Case(-5, "-5");
			yield return Case(5U, "5");
			yield return Case(-5L, "-5");
			yield return Case(5UL, "5");
			yield return Case(1.5f, "1.5");
			yield return Case(1.5d, "1.5");
			yield return Case(1.5m, "1.5");
			yield return Case((nint) 42, "42");
			yield return Case((nuint) 42, "42");
#if NET8_0_OR_GREATER
			yield return Case((Half) 1.5, "1.5");
			yield return Case(Int128.MaxValue, "170141183460469231731687303715884105727");
			yield return Case(Int128.MinValue, "-170141183460469231731687303715884105728");
			yield return Case(UInt128.MaxValue, "340282366920938463463374607431768211455");
			yield return Case(new DateOnly(2024, 1, 2), "\"2024-01-02\"");
			yield return Case(new TimeOnly(3, 4, 5), "11045");
#endif
			yield return Case(new Uuid48(5), "5");
			yield return Case(Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), "\"00112233-4455-6677-8899-aabbccddeeff\"");
			yield return Case(DayOfWeek.Friday, "\"Friday\"");
			yield return Case(Shade.Dark, "\"#Dark\"");
			yield return Case(Level.High, "{ \"level\": 1 }");
			yield return Case(TimeSpan.FromSeconds(90.5), "90.5");
			yield return Case(new LocalDate(2024, 1, 2), "\"2024-01-02\"");
			yield return Case(Slice.FromString("hello"), "\"aGVsbG8=\"");
			yield return Case(new byte[] { 1, 2, 3 }, "\"AQID\"");
			yield return Case(new Uri("a/b", UriKind.Relative), "\"a/b\"");
			yield return Case(new BigInteger(-12345), "-12345");
			yield return Case(BigInteger.Pow(10, 62), "1" + new string('0', 62));
			yield return Case(BigInteger.Pow(10, 63), "\"1" + new string('0', 63) + "\"");
			yield return Case(new Complex(3, 0), "{ \"Real\": 3, \"Imaginary\": 0, \"Magnitude\": 3, \"Phase\": 0 }");
			yield return Case(Tuple.Create(1, "a"), "{ \"Item1\": 1, \"Item2\": \"a\" }");
			yield return Case(new Uri("http://example.org/a%20b"), "\"http://example.org/a%20b\"");
			yield return Case(new Version(1, 2, 3), "\"1.2.3\"");
			yield return Case(IPAddress.Parse("10.0.0.1"), "\"10.0.0.1\"");
		}

#if NET8_0_OR_GREATER

		private static IEnumerable<TestCaseData> KeyMakers()
		{
			yield return new TestCaseData((Func<int, int>) (static i => i - 500)).SetArgDisplayNames("int");
			yield return new TestCaseData((Func<int, uint>) (static i => (uint) i)).SetArgDisplayNames("uint");
			yield return new TestCaseData((Func<int, long>) (static i => i * -10_000_000_000L)).SetArgDisplayNames("long");
			yield return new TestCaseData((Func<int, ulong>) (static i => (ulong) i)).SetArgDisplayNames("ulong");
			yield return new TestCaseData((Func<int, short>) (static i => (short) -i)).SetArgDisplayNames("short");
			yield return new TestCaseData((Func<int, ushort>) (static i => (ushort) i)).SetArgDisplayNames("ushort");
			yield return new TestCaseData((Func<int, Guid>) (static i => new Guid(i, 0, 0, new byte[8]))).SetArgDisplayNames("Guid");
		}

		[TestCaseSource(nameof(KeyMakers))]
		public void Test_The_Key_Of_A_Dictionary_Is_Read_Without_A_Temporary_String<TKey>(Func<int, TKey> makeKey)
			where TKey : notnull
		{
			const int COUNT = 1_000;
			var value = Enumerable.Range(0, COUNT).ToDictionary(makeKey, static _ => 1);
			var json = JsonValue.Parse(CrystalJson.Serialize(value));
			Assert.That(json.Required<Dictionary<TKey, int>>(), Is.EqualTo(value));

			long allocated = Measure(() => json.Required<Dictionary<TKey, int>>());
			// the same work, with the keys already parsed
			long expected = Measure(() =>
			{
				IDictionary items = new Dictionary<TKey, int>();
				foreach (var key in value.Keys)
				{
					items.Add(key, 1);
				}
				return items;
			});
			// the reader takes 24 bytes more for each entry, and 48 bytes with a JsonString for the key
			Assert.That(allocated - expected, Is.LessThan(COUNT * 36));

			static long Measure(Func<object> action)
			{
				action();
				long before = GC.GetAllocatedBytesForCurrentThread();
				action();
				return GC.GetAllocatedBytesForCurrentThread() - before;
			}
		}

		[Test]
		public void Test_An_Immutable_Dictionary_Is_Read_Without_A_Temporary_Dictionary()
		{
			const int COUNT = 1_000;
			var numbers = Enumerable.Range(0, COUNT).ToImmutableDictionary(static i => i, static i => i);
			var names = Enumerable.Range(0, COUNT).ToImmutableDictionary(static i => "key" + i, static i => i);

			using (Assert.EnterMultipleScope())
			{
				Verify(numbers);
				Verify(names);
			}

			static void Verify<TKey>(ImmutableDictionary<TKey, int> value) where TKey : notnull
			{
				var json = JsonValue.Parse(CrystalJson.Serialize(value));
				Assert.That(json.Required<ImmutableDictionary<TKey, int>>(), Is.EqualTo(value));

				long allocated = Measure(() => json.Required<ImmutableDictionary<TKey, int>>());
				long expected = Measure(() =>
				{
					var items = ImmutableDictionary.CreateBuilder<TKey, int>();
					foreach (var item in value) items.Add(item.Key, item.Value);
					return items.ToImmutable();
				});
				// a debug build boxes the key (24 bytes), and a temporary dictionary takes 22 bytes more for each entry
				Assert.That(allocated - expected, Is.LessThan(COUNT * 36), typeof(TKey).Name);
			}

			static long Measure(Func<object> action)
			{
				action();
				long before = GC.GetAllocatedBytesForCurrentThread();
				action();
				return GC.GetAllocatedBytesForCurrentThread() - before;
			}
		}

		[Test]
		public void Test_Two_Item_Types_With_The_Same_Full_Name_Are_Distinct()
		{ // for example, two versions of a plugin that are loaded side by side
			using (Assert.EnterMultipleScope())
			{
				for (int i = 0; i < 2; i++)
				{
					var itemType = System.Reflection.Emit.AssemblyBuilder
						.DefineDynamicAssembly(new($"SameName{i}"), System.Reflection.Emit.AssemblyBuilderAccess.Run)
						.DefineDynamicModule("Main")
						.DefineType("SameName.Item", System.Reflection.TypeAttributes.Public)
						.CreateType();
					foreach (var type in (Type[]) [ typeof(List<>).MakeGenericType(itemType), itemType.MakeArrayType(), typeof(HashSet<>).MakeGenericType(itemType) ])
					{
						Assert.That(JsonValue.Parse("[ { } ]").Bind(type), Is.InstanceOf(type), $"{type.Name} #{i}");
					}
				}
			}
		}

#endif

		[Test]
		public void Test_The_Largest_Integer_That_Is_A_Dictionary_Key_Is_Read()
		{
			var largest = BigInteger.Pow(10, 10_000) - 1;

			using (Assert.EnterMultipleScope())
			{
				foreach (var key in (BigInteger[]) [ largest, -largest ])
				{
					var value = new Dictionary<BigInteger, int> { [key] = 1 };
					Assert.That(CrystalJson.Deserialize<Dictionary<BigInteger, int>>(CrystalJson.Serialize(value)), Is.EqualTo(value));
					Assert.That(JsonValue.FromValue(value).Required<Dictionary<BigInteger, int>>(), Is.EqualTo(value));
				}

				foreach (var key in (BigInteger[]) [ largest + 1, -largest - 1 ])
				{
					static NUnit.Framework.Constraints.IResolveConstraint TooLarge() => Throws.InstanceOf<JsonSerializationException>().With.Message.Contains("10000 digits");
					var numbers = new Dictionary<BigInteger, int> { [key] = 1 };
					var names = new Dictionary<BigInteger, string> { [key] = "one" };
					Assert.That(() => CrystalJson.Serialize(numbers), TooLarge());
					Assert.That(() => JsonValue.FromValue(numbers), TooLarge());
					Assert.That(() => CrystalJson.Serialize(names), TooLarge());
					Assert.That(() => JsonValue.FromValue(names), TooLarge());
					Assert.That(() => CrystalJson.Serialize(numbers.ToImmutableDictionary()), TooLarge());
					Assert.That(() => JsonValue.FromValue(new Holder<Dictionary<BigInteger, int>> { Value = numbers }), TooLarge());
				}
			}
		}

		[Test]
		public void Test_The_Largest_Integer_That_Is_Written_Is_Read()
		{
			var compat = CrystalJsonSettings.DataContractCompat;
			var largest = BigInteger.Pow(10, 10_000) - 1;

			using (Assert.EnterMultipleScope())
			{
				foreach (var value in (BigInteger[]) [ largest, -largest ])
				{
					Assert.That(CrystalJson.Deserialize<BigInteger>(CrystalJson.Serialize(value)), Is.EqualTo(value));
					Assert.That(JsonValue.FromValue(value).Required<BigInteger>(), Is.EqualTo(value));
					Assert.That(CrystalJson.Deserialize<BigInteger>(CrystalJson.Serialize(value, compat)), Is.EqualTo(value));
					Assert.That(JsonValue.FromValue(value, compat).Required<BigInteger>(), Is.EqualTo(value));
				}

				foreach (var value in (BigInteger[]) [ largest + 1, -largest - 1 ])
				{
					static NUnit.Framework.Constraints.IResolveConstraint TooLarge() => Throws.InstanceOf<JsonSerializationException>().With.Message.Contains("10000 digits");
					Assert.That(() => CrystalJson.Serialize(value), TooLarge());
					Assert.That(() => JsonValue.FromValue(value), TooLarge());
					Assert.That(() => CrystalJson.Serialize(value, compat), TooLarge());
					Assert.That(() => JsonValue.FromValue(value, compat), TooLarge());
				}
			}
		}

		[Test]
		public void Test_A_Very_Large_Integer_Is_Not_Read()
		{
			static string Words(int count, uint word) => "{ \"_bits\": [ " + string.Join(", ", Enumerable.Repeat(word, count)) + " ], \"_sign\": 1 }";
			var text = "\"1" + new string('0', 10_000) + "\"";

			using (Assert.EnterMultipleScope())
			{
				static NUnit.Framework.Constraints.IResolveConstraint TooLong() => Throws.InstanceOf<JsonBindingException>().With.Message.Contains("10001 digits").And.Message.Contains("10000");
				Assert.That(() => CrystalJson.Deserialize<BigInteger>(text), TooLong());
				Assert.That(() => CrystalJson.Deserialize<BigInteger>("\"-" + text.Substring(1)), TooLong());
				Assert.That(() => JsonValue.Parse(text).As<BigInteger?>(), TooLong());
				Assert.That(() => CrystalJson.Deserialize<List<BigInteger>>("[ " + text + " ]"), TooLong());
				Assert.That(() => CrystalJson.Deserialize<Holder<BigInteger>>("{ \"Value\": " + text + " }"), TooLong());

				Assert.That(CrystalJson.Deserialize<BigInteger>(Words(1_039, uint.MaxValue)), Is.EqualTo(BigInteger.Pow(2, 1_039 * 32) - 1));
				Assert.That(() => CrystalJson.Deserialize<BigInteger>(Words(1_040, 0)), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("1040 words"));
				Assert.That(() => CrystalJson.Deserialize<Holder<BigInteger>>("{ \"Value\": " + Words(1_040, 0) + " }"), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("1040 words"));
			}
		}

		/// <summary>Types that hold bytes, with a document where <c>$</c> is the place of the bytes</summary>
		public static IEnumerable<TestCaseData> ByteHolders()
		{
			static TestCaseData Case<T>(string json, Func<T, IEnumerable<byte>?> reader) => new TestCaseData(json, reader) { TypeArgs = [ typeof(T) ] }.SetArgDisplayNames(typeof(T).ToString(), json);

			yield return Case<byte[]>("$", static x => x);
			yield return Case<ArraySegment<byte>>("$", static x => x.ToArray());
			yield return Case<ImmutableArray<byte>>("$", static x => x.ToArray());
			yield return Case<IEnumerable<byte>>("$", static x => x);
			yield return Case<ICollection<byte>>("$", static x => x);
			yield return Case<IList<byte>>("$", static x => x);
			yield return Case<IReadOnlyCollection<byte>>("$", static x => x);
			yield return Case<IReadOnlyList<byte>>("$", static x => x);
			yield return Case<Holder<byte[]>>("{ \"Value\": $ }", static x => x.Value);
			yield return Case<Holder<IList<byte>>>("{ \"Value\": $ }", static x => x.Value);
			yield return Case<byte[][]>("[ $ ]", static x => x[0]);
			yield return Case<List<byte[]>>("[ null, $ ]", static x => x[1]);
			yield return Case<List<List<byte[]>>>("[ [ $ ] ]", static x => x[0][0]);
			yield return Case<List<IReadOnlyList<byte>>>("[ $ ]", static x => x[0]);
			yield return Case<Queue<byte[]>>("[ $ ]", static x => x.Peek());
			yield return Case<Dictionary<string, byte[]>>("{ \"k\": $ }", static x => x["k"]);
			yield return Case<Dictionary<string, byte[]>>("[ { \"Key\": \"k\", \"Value\": $ } ]", static x => x["k"]);
			yield return Case<Dictionary<int, byte[]>>("{ \"1\": $ }", static x => x[1]);
			yield return Case<Dictionary<string, List<byte[]>>>("{ \"k\": [ $ ] }", static x => x["k"][0]);
			yield return Case<IReadOnlyDictionary<string, byte[]>>("{ \"k\": $ }", static x => x["k"]);
			yield return Case<ImmutableDictionary<string, byte[]>>("{ \"k\": $ }", static x => x["k"]);
			yield return Case<KeyValuePair<string, byte[]>>("[ \"k\", $ ]", static x => x.Value);
			yield return Case<Tuple<byte[], int>>("{ \"Item1\": $, \"Item2\": 1 }", static x => x.Item1);
		}

		[TestCaseSource(nameof(ByteHolders))]
		public void Test_Bytes_Are_Read_From_Base64_And_From_An_Array_Of_Numbers<T>(string json, Func<T, IEnumerable<byte>?> reader)
			where T : notnull
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var (form, expected) in ((string, byte[])[]) [ ("\"AQL/\"", [ 1, 2, 255 ]), ("[ 1, 2, 255 ]", [ 1, 2, 255 ]), ("\"\"", [ ]), ("[ ]", [ ]) ])
				{
					var text = json.Replace("$", form);
					Assert.That(reader(CrystalJson.Deserialize<T>(text)), Is.EqualTo(expected), text);
					Assert.That(reader(CrystalJson.Deserialize<T>(text, CrystalJsonSettings.DataContractCompat)), Is.EqualTo(expected), "compat: " + text);
					Assert.That(reader(JsonValue.Parse(text).Required<T>()), Is.EqualTo(expected), "DOM: " + text);
				}
			}
		}

		[Test]
		public void Test_Bytes_Are_Cast_From_Base64_And_From_An_Array_Of_Numbers()
		{
			byte[] expected = [ 1, 2, 255 ];
			using (Assert.EnterMultipleScope())
			{
				foreach (var json in (string[]) [ "\"AQL/\"", "[ 1, 2, 255 ]" ])
				{
					Assert.That((byte[]?) JsonValue.Parse(json), Is.EqualTo(expected), json);
					Assert.That(((ArraySegment<byte>) JsonValue.Parse(json)).ToArray(), Is.EqualTo(expected), json);
				}
				Assert.That(() => JsonValue.Parse("[ 1, 256 ]").Required<byte[]>(), Throws.InstanceOf<OverflowException>());
				Assert.That(() => (byte[]?) JsonValue.Parse("{ }"), Throws.InstanceOf<JsonBindingException>());
			}
		}

		[Test]
		public void Test_Bytes_In_A_Member_With_An_Interface_Type_Are_Base64()
		{
			using (Assert.EnterMultipleScope())
			{
				var value = new Holder<IList<byte>> { Value = new byte[] { 1, 2, 3 } };
				Assert.That(CrystalJson.Serialize(value), Is.EqualTo("{ \"Value\": \"AQID\" }"));
				Assert.That(JsonValue.FromValue(value).ToJsonText(), Is.EqualTo("{ \"Value\": \"AQID\" }"));
				Assert.That(CrystalJson.Serialize(CrystalJson.Deserialize<Holder<IList<byte>>>("{ \"Value\": \"AQID\" }")), Is.EqualTo("{ \"Value\": \"AQID\" }"));

				value.Value = new List<byte> { 1, 2, 3 };
				Assert.That(CrystalJson.Serialize(value), Is.EqualTo("{ \"Value\": [ 1, 2, 3 ] }"));
			}
		}

		[Test]
		public void Test_A_Name_That_Is_Not_A_Valid_Key_Throws()
		{
			static void Verify<TDictionary>(params string[] keys) where TDictionary : notnull
			{
				foreach (var key in keys)
				{
					foreach (var json in (string[]) [ $"{{ \"{key}\": 1 }}", $"[ {{ \"Key\": \"{key}\", \"Value\": 1 }} ]" ])
					{
						Assert.That(() => CrystalJson.Deserialize<TDictionary>(json), Throws.InstanceOf<JsonBindingException>(), $"{typeof(TDictionary)}: {json}");
						Assert.That(() => JsonValue.Parse(json).Required<TDictionary>(), Throws.InstanceOf<JsonBindingException>(), $"{typeof(TDictionary)}, DOM: {json}");
						Assert.That(() => CrystalJson.Deserialize<Holder<TDictionary>>($"{{ \"Value\": {json} }}"), Throws.InstanceOf<JsonBindingException>(), $"{typeof(TDictionary)}, member: {json}");
					}
				}
			}

			using (Assert.EnterMultipleScope())
			{
				Verify<Dictionary<int, int>>("abc", "1.5", "0x1", "null", "99999999999999999999");
				Verify<Dictionary<uint, int>>("abc", "-1");
				Verify<Dictionary<long, int>>("abc", "1.5");
				Verify<Dictionary<byte, int>>("abc", "256");
				Verify<Dictionary<Guid, int>>("abc");
				Verify<Dictionary<DayOfWeek, int>>("abc");
				Verify<Dictionary<DateTime, int>>("abc");
				Verify<Dictionary<double, int>>("abc");
				Verify<Dictionary<BigInteger, int>>("abc", "1.5");
				Verify<IDictionary<int, int>>("abc");
				Verify<IReadOnlyDictionary<int, int>>("abc");
				Verify<SortedDictionary<int, int>>("abc");
				Verify<ImmutableDictionary<int, int>>("abc");
				Assert.That(() => CrystalJson.Deserialize<Dictionary<int, int>>("[ { \"Key\": null, \"Value\": 1 } ]"), Throws.InstanceOf<JsonBindingException>());
			}
		}

		[Test]
		public void Test_A_Tuple_Of_Nulls_Reads_Back()
		{
			var value = Tuple.Create((string?) null, (Version?) null);
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Deserialize<Tuple<string?, Version?>>(CrystalJson.Serialize(value)), Is.EqualTo(value));
				Assert.That(JsonValue.FromValue(value).Required<Tuple<string?, Version?>>(), Is.EqualTo(value));
				Assert.That(CrystalJson.Deserialize<Holder<Tuple<string?, Version?>>>(CrystalJson.Serialize(new Holder<Tuple<string?, Version?>> { Value = value })).Value, Is.EqualTo(value));
			}
		}

		[Test]
		public void Test_A_Very_Small_Number_Reads_Back()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var value in (double[]) [ 1E-27, 1E-28, 5E-29, 1E-30, -1E-30, 1.5E-30, 1E-300, 5E-324, 2.2250738585072014E-308, 1E+28, 1E+29, 1E+300 ])
				{
					var json = CrystalJson.Serialize(value);
					Assert.That(CrystalJson.Deserialize<double>(json), Is.EqualTo(value), json);
					Assert.That(JsonValue.Parse(json).ToJsonText(), Is.EqualTo(json));
				}
				Assert.That(CrystalJson.Deserialize<float>(CrystalJson.Serialize(1E-30f)), Is.EqualTo(1E-30f));
				Assert.That(JsonValue.Parse("0E-50").ToDouble(), Is.Zero);
				Assert.That(JsonValue.Parse("1E-28").ToDecimal(), Is.EqualTo(1E-28m));
			}
		}

		[Test]
		public void Test_A_Decimal_Has_All_The_Digits_Of_Its_Literal()
		{
			var rnd = new Random(20261227);
			var failures = new List<string>();

			void Verify(string literal)
			{
				var expected = decimal.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture);
				var actual = CrystalJson.Deserialize<decimal>(literal);
				if (actual != expected) failures.Add($"{literal}: expected {expected}, got {actual}");
				if (JsonValue.Parse(literal).ToJsonText() != literal) failures.Add($"{literal}: written as {JsonValue.Parse(literal).ToJsonText()}");
			}

			Verify("21281515826350069E-1");
			Verify("-8868402856728781641026E-3");
			for (int i = 0; i < 50_000; i++)
			{
				var digits = new char[rnd.Next(1, 29)];
				for (int j = 0; j < digits.Length; j++) digits[j] = (char) ('0' + rnd.Next(j == 0 ? 1 : 0, 10));
				var mantissa = new string(digits);
				string sign = rnd.Next(2) == 0 ? "" : "-";

				Verify($"{sign}{mantissa}E-{rnd.Next(1, 33)}");
				int point = rnd.Next(1, digits.Length + 1);
				if (point < digits.Length) Verify($"{sign}{mantissa.Substring(0, point)}.{mantissa.Substring(point)}");
			}
			Assert.That(failures, Is.Empty, $"{failures.Count} failures: {string.Join("; ", failures.Take(5))}");
		}

		[TestCaseSource(nameof(Values))]
		public void Test_A_Value_Has_One_Json_Form<T>(T value, string json)
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Serialize<T>(value), Is.EqualTo(json));
				Assert.That(CrystalJson.Serialize((object?) value, typeof(object)), Is.EqualTo(json), "as object");
				Assert.That(CrystalJson.Serialize(new List<T> { value }), Is.EqualTo($"[ {json} ]"), "list");
				Assert.That(CrystalJson.Serialize(new[] { value }), Is.EqualTo(value is byte ? "\"BQ==\"" : $"[ {json} ]"), "array"); // an array of bytes is written in Base64
				Assert.That(CrystalJson.Serialize(new Dictionary<string, T> { ["k"] = value }), Is.EqualTo($"{{ \"k\": {json} }}"), "dictionary");
				Assert.That(CrystalJson.Serialize(new Holder<T> { Value = value }), Is.EqualTo($"{{ \"Value\": {json} }}"), "member");

				Assert.That(JsonValue.FromValue<T>(value).ToJsonText(), Is.EqualTo(json), "DOM");
				Assert.That(JsonValue.FromValue((object?) value).ToJsonText(), Is.EqualTo(json), "DOM, as object");
				Assert.That(JsonValue.FromValue(new List<T> { value }).ToJsonText(), Is.EqualTo($"[ {json} ]"), "DOM, list");
				Assert.That(JsonValue.FromValue(new Dictionary<string, T> { ["k"] = value }).ToJsonText(), Is.EqualTo($"{{ \"k\": {json} }}"), "DOM, dictionary");
				Assert.That(JsonValue.FromValue(new Holder<T> { Value = value }).ToJsonText(), Is.EqualTo($"{{ \"Value\": {json} }}"), "DOM, member");
			}
		}

		[TestCaseSource(nameof(Values))]
		public void Test_A_Value_Reads_Back<T>(T value, string json)
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Deserialize<T?>(json, default), Is.EqualTo(value));
				Assert.That(JsonValue.Parse(json).Bind(typeof(T)), Is.EqualTo(value), "Bind(Type)");
				Assert.That(JsonValue.Parse(json).As<T>(), Is.EqualTo(value), "As<T>");
				Assert.That(CrystalJson.Deserialize<List<T>>($"[ {json} ]"), Is.EqualTo(new[] { value }), "list");
				Assert.That(CrystalJson.Deserialize<T[]>($"[ {json} ]"), Is.EqualTo(new[] { value }), "array");
				Assert.That(CrystalJson.Deserialize<Dictionary<string, T>>($"{{ \"k\": {json} }}")["k"], Is.EqualTo(value), "dictionary");
				Assert.That(CrystalJson.Deserialize<Holder<T>>($"{{ \"Value\": {json} }}").Value, Is.EqualTo(value), "member");
			}
		}

		public static IEnumerable<TestCaseData> Keys()
		{
			static TestCaseData Case<T>(T key, string name) where T : notnull => new TestCaseData(key, name) { TypeArgs = [ typeof(T) ] }.SetArgDisplayNames(typeof(T).Name, name);

			yield return Case(true, "True");
			yield return Case('c', "c");
			yield return Case((byte) 5, "5");
			yield return Case(-5, "-5");
			yield return Case(5UL, "5");
			yield return Case(1.5d, "1.5");
			yield return Case(1.5m, "1.5");
			yield return Case(Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), "00112233-4455-6677-8899-aabbccddeeff");
			yield return Case(DayOfWeek.Friday, "Friday");
			yield return Case(Shade.Dark, "Dark"); // the name of the value, even with a converter
			yield return Case(new LocalDate(2024, 1, 2), "2024-01-02");
			yield return Case(Slice.FromString("hello"), "aGVsbG8=");
			yield return Case(new Uri("http://example.org/a%20b"), "http://example.org/a%20b");
			yield return Case(new Version(1, 2, 3), "1.2.3");
#if NET8_0_OR_GREATER
			yield return Case(Int128.MaxValue, "170141183460469231731687303715884105727");
			yield return Case(new DateOnly(2024, 1, 2), "2024-01-02");
#endif
		}

		[TestCaseSource(nameof(Keys))]
		public void Test_A_Dictionary_Key_Reads_Back<T>(T key, string name) where T : notnull
		{
			var items = new Dictionary<T, int> { [key] = 7 };
			var json = $"{{ \"{name}\": 7 }}";
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Serialize(items), Is.EqualTo(json));
				Assert.That(JsonValue.FromValue(items).ToJsonText(), Is.EqualTo(json), "DOM");
				Assert.That(CrystalJson.Deserialize<Dictionary<T, int>>(json), Is.EqualTo(items));
				Assert.That(CrystalJson.Deserialize<IReadOnlyDictionary<T, int>>(json), Is.EqualTo(items), "read-only interface");
				Assert.That(CrystalJson.Deserialize<ReadOnlyDictionary<T, int>>(json), Is.EqualTo(items), "read-only");
				Assert.That(CrystalJson.Deserialize<ImmutableDictionary<T, int>>(json), Is.EqualTo(items), "immutable");
				var pairs = CrystalJson.Serialize(items, CrystalJsonSettings.Json.WithDictionariesAsPairArrays());
				Assert.That(CrystalJson.Deserialize<Dictionary<T, int>>(pairs), Is.EqualTo(items), "legacy pairs");
			}
		}

		[Test]
		public void Test_A_Name_That_Is_Not_A_Key_Throws()
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(() => CrystalJson.Deserialize<Dictionary<int, int>>("""{ "zz": 1 }"""), Throws.InstanceOf<JsonBindingException>());
				Assert.That(() => CrystalJson.Deserialize<Dictionary<Guid, int>>("""{ "zz": 1 }"""), Throws.InstanceOf<JsonBindingException>());
				Assert.That(() => CrystalJson.Deserialize<Dictionary<DayOfWeek, int>>("""{ "zz": 1 }"""), Throws.InstanceOf<JsonBindingException>());
			}
		}

		/// <summary>Dictionary that implements the generic interface only</summary>
		public sealed class Registry : IDictionary<int, string?>
		{
			private Dictionary<int, string?> Items { get; } = [ ];

			public string? this[int key] { get => this.Items[key]; set => this.Items[key] = value; }

			public ICollection<int> Keys => this.Items.Keys;

			public ICollection<string?> Values => this.Items.Values;

			public int Count => this.Items.Count;

			public bool IsReadOnly => false;

			public void Add(int key, string? value) => this.Items.Add(key, value);

			public void Add(KeyValuePair<int, string?> item) => this.Items.Add(item.Key, item.Value);

			public void Clear() => this.Items.Clear();

			public bool Contains(KeyValuePair<int, string?> item) => this.Items.Contains(item);

			public bool ContainsKey(int key) => this.Items.ContainsKey(key);

			public void CopyTo(KeyValuePair<int, string?>[] array, int arrayIndex) => ((ICollection<KeyValuePair<int, string?>>) this.Items).CopyTo(array, arrayIndex);

			public bool Remove(int key) => this.Items.Remove(key);

			public bool Remove(KeyValuePair<int, string?> item) => this.Items.Remove(item.Key);

			public bool TryGetValue(int key, out string? value) => this.Items.TryGetValue(key, out value);

			public IEnumerator<KeyValuePair<int, string?>> GetEnumerator() => this.Items.GetEnumerator();

			IEnumerator IEnumerable.GetEnumerator() => this.Items.GetEnumerator();
		}

		/// <summary>Dictionary that cannot be filled after its creation</summary>
		public sealed class Snapshot : IReadOnlyDictionary<string, int>
		{
			public Snapshot() : this([ ]) { }

			public Snapshot(Dictionary<string, int> items) => this.Items = items;

			private Dictionary<string, int> Items { get; }

			public int this[string key] => this.Items[key];

			public IEnumerable<string> Keys => this.Items.Keys;

			public IEnumerable<int> Values => this.Items.Values;

			public int Count => this.Items.Count;

			public bool ContainsKey(string key) => this.Items.ContainsKey(key);

			public bool TryGetValue(string key, out int value) => this.Items.TryGetValue(key, out value);

			public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => this.Items.GetEnumerator();

			IEnumerator IEnumerable.GetEnumerator() => this.Items.GetEnumerator();
		}

		/// <summary>Dictionary whose type arguments are in a different order than the ones of its base class</summary>
		public sealed class Inverted<TValue, TKey> : Dictionary<TKey, TValue> where TKey : notnull;

		private static void VerifyWriters(object value, string json)
		{
			Assert.That(CrystalJson.Serialize(value, value.GetType()), Is.EqualTo(json));
			Assert.That(JsonValue.FromValue(value).ToJsonText(), Is.EqualTo(json), "DOM");
			Assert.That(JsonValue.ReadOnly.FromValue(value).IsReadOnly, Is.True);
		}

		[Test]
		public void Test_A_Dictionary_With_Only_The_Generic_Interface()
		{
			VerifyWriters(new Registry { [1] = "one", [2] = null }, """{ "1": "one", "2": null }""");
			VerifyWriters(new Registry(), "{ }");

			var settings = CrystalJsonSettings.Json.WithDictionariesAsPairArrays();
			Assert.That(CrystalJson.Serialize(new Registry { [1] = "one" }, settings), Is.EqualTo("""[ { "Key": 1, "Value": "one" } ]"""));

			Assert.That(CrystalJson.Deserialize<Registry>("""{ "1": "one", "2": null }"""), Is.EqualTo(new Dictionary<int, string?> { [1] = "one", [2] = null }));
			Assert.That(CrystalJson.Deserialize<Registry>("""[ { "Key": 1, "Value": "one" } ]"""), Is.EqualTo(new Dictionary<int, string?> { [1] = "one" }));
			Assert.That(CrystalJson.Deserialize<Holder<Registry>>("""{ "Value": { "1": "one" } }""").Value, Is.EqualTo(new Dictionary<int, string?> { [1] = "one" }));
		}

		[Test]
		public void Test_A_Read_Only_Dictionary_Class_Is_Written_But_Not_Read()
		{
			VerifyWriters(new Snapshot(new() { ["a"] = 1 }), """{ "a": 1 }""");

			Assert.That(() => CrystalJson.Deserialize<Snapshot>("""{ "a": 1 }"""), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("IReadOnlyDictionary"));
			Assert.That(CrystalJson.Deserialize<Snapshot?>("null", null), Is.Null);
		}

		[Test]
		public void Test_A_Dictionary_With_Swapped_Type_Arguments()
		{
			VerifyWriters(new Inverted<string, int> { [1] = "one" }, """{ "1": "one" }""");
			VerifyWriters(new Inverted<int, string> { ["one"] = 1 }, """{ "one": 1 }""");
			Assert.That(CrystalJson.Deserialize<Inverted<string, int>>("""{ "1": "one" }"""), Is.EqualTo(new Dictionary<int, string> { [1] = "one" }));
		}

		[Test]
		public void Test_Null_Dictionary_Values_Are_Written()
		{
			VerifyWriters(new Dictionary<string, string?> { ["a"] = null, ["b"] = "x" }, """{ "a": null, "b": "x" }""");
			VerifyWriters(new Dictionary<int, string?> { [1] = null }, """{ "1": null }""");
			VerifyWriters(new Dictionary<string, object?> { ["a"] = null }, """{ "a": null }""");
		}

		[Test]
		public void Test_Immutable_Arrays()
		{
			VerifyWriters(default(ImmutableArray<int>), "[ ]");
			VerifyWriters(new Holder<ImmutableArray<int>?> { Value = [ 1, 2 ] }, """{ "Value": [ 1, 2 ] }""");
			VerifyWriters(ImmutableArray.Create<byte>(1, 2, 3), "\"AQID\"");

			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Deserialize<Holder<ImmutableArray<int>?>>("""{ "Value": [ 1, 2 ] }""").Value, Is.EqualTo(new[] { 1, 2 }));
				Assert.That(CrystalJson.Deserialize<Holder<ImmutableArray<int>?>>("""{ "Value": null }""").Value, Is.Null);
				Assert.That(CrystalJson.Deserialize<ImmutableArray<byte>>("\"AQID\""), Is.EqualTo(new byte[] { 1, 2, 3 }));
			}
		}

		#region Resolver...

		public sealed record Part
		{
			public string? Label { get; set; }
		}

		public sealed record Assembly
		{
			public int Id { get; set; }

			public Part? Main { get; set; }

			public List<Part>? Others { get; set; }
		}

		/// <summary>Writes the label under another name</summary>
		private sealed class PartConverter : IJsonConverter<Part>
		{
			public Type GetTargetType() => typeof(Part);

			public CrystalJsonTypeDefinition? GetDefinition() => null;

			public bool TryMapMemberToPropertyName(string memberName, [MaybeNullWhen(false)] out string propertyName) { propertyName = null; return false; }

			public bool TryMapPropertyToMemberName(string propertyName, [MaybeNullWhen(false)] out string memberName) { memberName = null; return false; }

			public object? BindJsonValue(JsonValue value, ICrystalJsonTypeResolver? resolver) => this.Unpack(value, resolver);

			public void Serialize(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer) => this.Serialize(writer, (Part?) value);

			public void Serialize(CrystalJsonWriter writer, Part? instance)
			{
				if (instance is null) { writer.WriteNull(); return; }
				var context = new CrystalJsonPackContext();
				this.Pack(ref context, instance).JsonSerialize(writer);
			}

			public JsonValue Pack(ref CrystalJsonPackContext context, Part instance) => JsonObject.Create([ ("tag", instance.Label) ]);

			public Part Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => new() { Label = value["tag"].As<string>() };
		}

		/// <summary>Resolver that only knows <see cref="Part"/>, like the resolver of a generated container</summary>
		private sealed class PartResolver : ICrystalJsonTypeResolver
		{
			private PartConverter Converter { get; } = new();

			public bool TryGetConverterFor(Type type, [MaybeNullWhen(false)] out IJsonConverter converter)
			{
				converter = type == typeof(Part) ? this.Converter : null;
				return converter is not null;
			}

			public bool TryGetConverterFor<T>([MaybeNullWhen(false)] out IJsonConverter<T> converter)
			{
				converter = this.Converter as IJsonConverter<T>;
				return converter is not null;
			}

			public bool TryResolveTypeDefinition(Type type, [MaybeNullWhen(false)] out CrystalJsonTypeDefinition definition) { definition = null; return false; }

			public bool TryResolveTypeDefinition<T>([MaybeNullWhen(false)] out CrystalJsonTypeDefinition definition) { definition = null; return false; }
		}

		[Test]
		public void Test_A_Custom_Resolver_Applies_Inside_Collections_And_Other_Types()
		{
			var resolver = new PartResolver();
			var settings = CrystalJsonSettings.Json;
			var part = new Part { Label = "x" };

			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Deserialize<List<Part>>("""[ { "tag": "x" } ]""", settings, resolver), Is.EqualTo(new[] { part }));
				Assert.That(CrystalJson.Deserialize<Part[]>("""[ { "tag": "x" } ]""", settings, resolver), Is.EqualTo(new[] { part }));
				Assert.That(CrystalJson.Deserialize<ImmutableArray<Part>>("""[ { "tag": "x" } ]""", settings, resolver), Is.EqualTo(new[] { part }));
				Assert.That(CrystalJson.Deserialize<Dictionary<int, List<Part>>>("""{ "1": [ { "tag": "x" } ] }""", settings, resolver)[1], Is.EqualTo(new[] { part }));

				const string JSON = """{ "Id": 1, "Main": { "tag": "x" }, "Others": [ { "tag": "x" } ] }""";
				var assembly = CrystalJson.Deserialize<Assembly>(JSON, settings, resolver);
				Assert.That(assembly.Main, Is.EqualTo(part));
				Assert.That(assembly.Others, Is.EqualTo(new[] { part }));
				Assert.That(JsonValue.FromValue(assembly, settings, resolver).ToJsonText(), Is.EqualTo(JSON));
			}
		}

		#endregion

		[Test]
		public void Test_Large_Integers_Keep_All_Their_Digits()
		{
			var value = JsonValue.Parse("340282366920938463463374607431768211455");
			Assert.That(value, Is.InstanceOf<JsonNumber>());
			Assert.That(value.ToJsonText(), Is.EqualTo("340282366920938463463374607431768211455"));
		}

	}

}
