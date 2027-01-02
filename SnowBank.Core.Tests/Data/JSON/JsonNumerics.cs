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

#nullable disable

// ReSharper disable StringLiteralTypo
// ReSharper disable CommentTypo

namespace SnowBank.Data.Json.Tests
{
	using SnowBank.Data.Json.Binary;
	using SnowBank.Data.Tuples;
#if NET8_0_OR_GREATER
	using System.Numerics;
#endif

	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	public class JsonNumericsFacts : SimpleTest
	{

		[Test]
		public void Test_Decimal_Scale_Survives_Parse_And_Bind()
		{
			// a decimal literal carries its scale: "1.100" must bind to the decimal 1.100m (scale 3), not 1.1m, so
			// that a money value renders with the same digits after a round-trip through the DOM

			var value = CrystalJson.Parse("1.100").As<decimal>();
			Assert.That(value, Is.EqualTo(1.100m));
			Assert.That(value.ToString(System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo("1.100"), "the scale of the literal must be preserved");

			Assert.That(CrystalJson.Serialize(CrystalJson.Parse("""{ "price": 1.100 }""").Bind(typeof(PriceDto))), Is.EqualTo("""{ "price": 1.100 }"""));

			// exponent literals stay convertible, and integers keep scale 0
			Assert.That(CrystalJson.Parse("1E-07").As<decimal>(), Is.EqualTo(0.0000001m));
			Assert.That(CrystalJson.Parse("5").As<decimal>().ToString(System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo("5"));
		}

		public sealed class PriceDto
		{
			[JsonProperty("price")]
			public decimal Price { get; set; }
		}

		[Test]
		public void Test_JsonNumber_IsDecimal_By_Kind()
		{
			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonNumber.Create(19L).IsDecimal, Is.False, "long");
				Assert.That(JsonNumber.Create(ulong.MaxValue).IsDecimal, Is.False, "ulong");
				Assert.That(JsonNumber.Create(19.99).IsDecimal, Is.True, "double");
				Assert.That(JsonNumber.Create(19.0).IsDecimal, Is.True, "whole double");
				Assert.That(JsonNumber.Create(19.99m).IsDecimal, Is.True, "decimal");
				Assert.That(JsonNumber.Create(19m).IsDecimal, Is.True, "whole decimal");
				Assert.That(((JsonNumber) JsonValue.FromValue(19.99m)).IsDecimal, Is.True, "FromValue(decimal)");
				Assert.That(((JsonNumber) CrystalJson.Parse("5e-1")).IsDecimal, Is.True, "5e-1");
			}
		}

		[Test]
		public void Test_Decimal_Has_The_Key_Of_The_Same_Double()
		{
			static Slice Key(JsonValue value) => TuPack.Pack(JsonValueCodec.Append(STuple.Empty, value));

			using (Assert.EnterMultipleScope())
			{
				Assert.That(Key(19.99m), Is.EqualTo(TuPack.EncodeKey(19.99d)));
				Assert.That(Key(19.50m), Is.EqualTo(TuPack.EncodeKey(19.5d)));
				Assert.That(Key(19.50m), Is.Not.EqualTo(Key(19.99m)));
				Assert.That(Key(19.5m), Is.EqualTo(Key(19.5d)), "one JSON number has one key");
				Assert.That(Key(19m), Is.EqualTo(Key(19)), "a whole decimal keeps the integer key");
				Assert.That(Key(19.00m), Is.EqualTo(Key(19)));
				Assert.That(Key(-0.25m), Is.EqualTo(Key(-0.25d)));
				Assert.That(JsonValueCodec.Append(STuple.Empty, 19.99m).Get<double>(0), Is.EqualTo(19.99d));

				// a decimal with more digits than a double holds has the key of the double that the same text parses to
				var rnd = new Random(1234);
				for (int i = 0; i < 1000; i++)
				{
					var d = new decimal(rnd.Next(), rnd.Next(), rnd.Next(0, 1 << 20), rnd.Next(2) == 0, (byte) rnd.Next(0, 29));
					var text = d.ToString(System.Globalization.CultureInfo.InvariantCulture);
					var parsed = CrystalJson.Parse(text);
					if (parsed is JsonNumber { IsDecimal: true })
					{
						Assert.That(Key(d), Is.EqualTo(Key(parsed)), text);
					}
				}

				// the keys of doubles and integers stay as they were
				Assert.That(Key(19.5d), Is.EqualTo(TuPack.EncodeKey(19.5d)));
				Assert.That(Key(19), Is.EqualTo(TuPack.EncodeKey(19)));
			}
		}

		[Test]
		public void Test_Decimal_Has_The_Same_Key_After_Store_And_Read()
		{
			static Slice Key(JsonValue value) => TuPack.Pack(JsonValueCodec.Append(STuple.Empty, value));

			decimal[] values =
			[
				0m, -0.0m, 1m, -1m, 19m, 19.0m, 19.00m, 19.5m, 19.50m, 19.99m, -0.25m, 0.1m, 1e-10m, 100m, 1_000_000.000m,
				int.MaxValue, long.MaxValue, long.MinValue, (decimal) long.MaxValue + 1, ulong.MaxValue, (decimal) ulong.MaxValue + 1, (decimal) long.MinValue - 1,
				(decimal) long.MaxValue + 0.5m, 9007199254740993m, 9007199254740993.5m, 1234567.891234567891m, decimal.MaxValue, decimal.MinValue,
				// whole values with a scale: the text has a fraction of zeros, and reads back as an integer only when a double holds the value
				9007199254740992.0m, 9007199254740993.0m, 9007199254740994.0m, -9007199254740993.00m, 4611686018427387904.00m, 9223372036854775807.0m, -9223372036854775808.0m, 9223372036854775808.0m, 18446744073709551615.0m, 123456789012345678.0m,
			];

			using (Assert.EnterMultipleScope())
			{
				foreach (var value in values)
				{
					var number = JsonNumber.Create(value);
					var key = Key(number);
					var text = number.ToJsonText();
					Log($"{value,32} => {text,32} => {key:X}");
					Assert.That(Key(JsonValue.Parse(text)), Is.EqualTo(key), $"{value} as text {text}");
					Assert.That(Key(JsonValue.Parse(CrystalJson.Serialize(value))), Is.EqualTo(key), $"{value} serialized");
					Assert.That(Key(JsonObject.Parse(JsonObject.Create("v", number).ToJsonText(CrystalJsonSettings.JsonCompact))["v"]), Is.EqualTo(key), $"{value} in a document");
					if (Math.Abs(value) <= 999_999_999_999_999m)
					{ // a binary document holds a decimal of more than 15 digits as a double
						Assert.That(Key(Jsonb.Decode(Jsonb.Encode(JsonObject.Create("v", number)))["v"]), Is.EqualTo(key), $"{value} in a jsonb document");
						Assert.That(Key(JsonPack.Decode(JsonPack.Encode(JsonObject.Create("v", number)))["v"]), Is.EqualTo(key), $"{value} in a packed document");
					}
				}

				Assert.That(Key(19m), Is.EqualTo(TuPack.EncodeKey(19)));
				Assert.That(Key(-1m), Is.EqualTo(TuPack.EncodeKey(-1)));
				Assert.That(Key((decimal) ulong.MaxValue), Is.EqualTo(TuPack.EncodeKey(ulong.MaxValue)));
				Assert.That(Key(19.5m), Is.EqualTo(TuPack.EncodeKey(19.5d)));
			}
		}

		[Test]
		public void Test_Decimal_Survives_JsonPack()
		{
			var obj = JsonObject.Create([ ("price", 19.99m), ("rate", 1.5m), ("whole", 7m) ]);
			var decoded = JsonPack.Decode(JsonPack.Encode(obj));
			Assert.That(decoded["price"].ToDecimal(), Is.EqualTo(19.99m));
			Assert.That(decoded["rate"].ToDecimal(), Is.EqualTo(1.5m));
			Assert.That(decoded["whole"].ToDecimal(), Is.EqualTo(7m));

			// a whole decimal keeps every digit
			foreach (var value in (decimal[]) [ 2147483647m, 9007199254740993m, 9007199254740993.0m, long.MaxValue, long.MinValue, 1000000.000m ])
			{
				Assert.That(JsonPack.Decode(JsonPack.Encode(JsonObject.Create("v", value)))["v"].ToDecimal(), Is.EqualTo(value), value.ToString(System.Globalization.CultureInfo.InvariantCulture));
			}
		}

		[Test]
		public void Test_Decimal_Equals_Its_Jsonb_Form()
		{
			var buffer = Jsonb.Encode(JsonObject.Create("d", 5.5m));
			Assert.That(Jsonb.Test(buffer, "d", JsonNumber.Create(5.5m)), Is.True);
			Assert.That(Jsonb.Test(buffer, "d", JsonNumber.Create(5.25m)), Is.False);
		}

#if NET8_0_OR_GREATER

		[Test]
		public void Test_Decimal_Survives_SystemTextJson_Write()
		{
			var obj = JsonObject.Create([ ("price", 19.99m), ("big", 1234567.891234567891m), ("n", 19) ]);
			Assert.That(System.Text.Json.JsonSerializer.Serialize<JsonValue>(obj), Is.EqualTo("""{"price":19.99,"big":1234567.891234567891,"n":19}"""));
		}

#endif

		[Test]
		public void Test_JsonNumber_Operators_Match_Decimal_Arithmetic()
		{
			// one value of each kind of storage: signed, unsigned, double, decimal
			JsonNumber[] values =
			[
				JsonNumber.Create(10), JsonNumber.Create(-3), JsonNumber.Create(1), JsonNumber.Create(4),
				JsonNumber.Create(5000UL), JsonNumber.Create(70000UL),
				JsonNumber.Create(0.5), JsonNumber.Create(4.0), JsonNumber.Create(-2.5),
				JsonNumber.Create(1.5m), JsonNumber.Create(5m), JsonNumber.Create(6.5m), JsonNumber.Create(2m),
			];

			static bool IsInteger(JsonNumber n) => !n.IsDecimal;

			using (Assert.EnterMultipleScope())
			{
				foreach (var x in values)
				{
					foreach (var y in values)
					{
						decimal a = x.ToDecimal();
						decimal b = y.ToDecimal();
						Assert.That((x + y).ToDecimal(), Is.EqualTo(a + b), $"{x} + {y}");
						Assert.That((x - y).ToDecimal(), Is.EqualTo(a - b), $"{x} - {y}");
						if (Math.Abs(a) < 1_000_000_000_000m && Math.Abs(b) < 1_000_000_000_000m)
						{
							Assert.That((x * y).ToDecimal(), Is.EqualTo(a * b), $"{x} * {y}");
						}
						// two integers divide as integers
						decimal quotient = IsInteger(x) && IsInteger(y) ? decimal.Truncate(a / b) : a / b;
						Assert.That((double) (x / y).ToDecimal(), Is.EqualTo((double) quotient).Within(1e-12), $"{x} / {y}");
					}
				}
			}
		}

		[Test]
		public void Test_JsonNumber_Operators_With_A_Decimal_And_A_Double_Outside_The_Decimal_Range()
		{
			// a double that a decimal cannot hold gives the result of the double arithmetic
			double[] doubles = [ 1e300, -1e300, 1e29, double.NaN, double.PositiveInfinity, double.NegativeInfinity ];
			decimal[] decimals = [ 1m, -2.5m, 19.99m ];

			using (Assert.EnterMultipleScope())
			{
				foreach (var d in doubles)
				{
					foreach (var m in decimals)
					{
						var x = JsonNumber.Create(d);
						var y = JsonNumber.Create(m);
						double md = (double) m;
						Assert.That((x + y).ToDouble(), Is.EqualTo(d + md), $"{d} + {m}m");
						Assert.That((y + x).ToDouble(), Is.EqualTo(md + d), $"{m}m + {d}");
						Assert.That((x - y).ToDouble(), Is.EqualTo(d - md), $"{d} - {m}m");
						Assert.That((y - x).ToDouble(), Is.EqualTo(md - d), $"{m}m - {d}");
						Assert.That((x * y).ToDouble(), Is.EqualTo(d * md), $"{d} * {m}m");
						Assert.That((y * x).ToDouble(), Is.EqualTo(md * d), $"{m}m * {d}");
						Assert.That((x / y).ToDouble(), Is.EqualTo(d / md), $"{d} / {m}m");
						Assert.That((y / x).ToDouble(), Is.EqualTo(md / d), $"{m}m / {d}");
						Assert.That((y - d).ToDouble(), Is.EqualTo(md - d), $"{m}m - {d} (double operand)");
						Assert.That((y / d).ToDouble(), Is.EqualTo(md / d), $"{m}m / {d} (double operand)");
						Assert.That((x - m).ToDouble(), Is.EqualTo(d - md), $"{d} - {m}m (decimal operand)");
					}
				}

				// a double inside the range keeps the decimal arithmetic
				Assert.That((JsonNumber.Create(0.5) + JsonNumber.Create(19.99m)).ToDecimal(), Is.EqualTo(20.49m));
				Assert.That((JsonNumber.Create(19.99m) - JsonNumber.Create(0.5)).ToDecimal(), Is.EqualTo(19.49m));
			}
		}

		[Test]
		public void Test_JsonNumber_Operators_Keep_The_Order_Of_The_Operands()
		{
			using (Assert.EnterMultipleScope())
			{
				var ten = JsonNumber.Create(10);
				Assert.That((ten - 3L).ToDecimal(), Is.EqualTo(7m));
				Assert.That((ten - 3UL).ToDecimal(), Is.EqualTo(7m));
				Assert.That((ten - 0.5).ToDecimal(), Is.EqualTo(9.5m));
				Assert.That((ten - 0.5f).ToDecimal(), Is.EqualTo(9.5m));
				Assert.That((ten - 0.5m).ToDecimal(), Is.EqualTo(9.5m));
				Assert.That((ten / 2L).ToDecimal(), Is.EqualTo(5m));
				Assert.That((ten / 2UL).ToDecimal(), Is.EqualTo(5m));
				Assert.That((ten / 4.0).ToDecimal(), Is.EqualTo(2.5m));
				Assert.That((ten / 4.0f).ToDecimal(), Is.EqualTo(2.5m));
				Assert.That((ten / 4m).ToDecimal(), Is.EqualTo(2.5m));

				Assert.That((JsonNumber.Create(10.0) / JsonNumber.Create(4)).ToDecimal(), Is.EqualTo(2.5m));
				Assert.That((JsonNumber.Create(10.5m) / JsonNumber.Create(2)).ToDecimal(), Is.EqualTo(5.25m));
				Assert.That((JsonNumber.One / JsonNumber.Create(4)).ToDecimal(), Is.EqualTo(0m), "two integers divide as integers");
				Assert.That(JsonNumber.Create(4) / JsonNumber.One, Is.EqualTo(JsonNumber.Create(4)));

				Assert.That((ten + JsonNumber.Create(5m)).ToDecimal(), Is.EqualTo(15m));
				Assert.That((ten - JsonNumber.Create(5m)).ToDecimal(), Is.EqualTo(5m));
				Assert.That((JsonNumber.Create(5000UL) + JsonNumber.Create(1.5m)).ToDecimal(), Is.EqualTo(5001.5m));
				Assert.That((JsonNumber.Create(5000UL) * JsonNumber.Create(1.5m)).ToDecimal(), Is.EqualTo(7500m));
				Assert.That((JsonNumber.Create(1.5m) - JsonNumber.Create(6.5m)).ToDecimal(), Is.EqualTo(-5m));

				var big = JsonNumber.Create(9223372036854775900UL);
				Assert.That((big / JsonNumber.Create(-2)).ToDecimal(), Is.EqualTo(-4611686018427387950m));
				Assert.That((big / JsonNumber.Create(2)).ToDecimal(), Is.EqualTo(4611686018427387950m));
				Assert.That((big - JsonNumber.Create(100)).ToDecimal(), Is.EqualTo(9223372036854775800m));
			}
		}

		[Test]
		public void Test_JsonValue_Logical_And_Or()
		{
			var obj = JsonObject.Create([ ("T", true), ("F", false), ("T2", true), ("F2", false) ]);

			static bool And(JsonValue a, JsonValue b) => a && b ? true : false;
			static bool Or(JsonValue a, JsonValue b) => a || b ? true : false;

			using (Assert.EnterMultipleScope())
			{
				Assert.That(And(obj["T"], obj["T2"]), Is.True);
				Assert.That(And(obj["T"], obj["F"]), Is.False);
				Assert.That(And(obj["F"], obj["T"]), Is.False);
				Assert.That(And(obj["F"], obj["F2"]), Is.False);
				Assert.That(And(obj["T"], obj["missing"]), Is.False);
				Assert.That(Or(obj["T"], obj["T2"]), Is.True);
				Assert.That(Or(obj["T"], obj["F"]), Is.True);
				Assert.That(Or(obj["F"], obj["T"]), Is.True);
				Assert.That(Or(obj["F"], obj["F2"]), Is.False);
			}
		}

		public enum LongEnum : long { None = 0, Big = 5_000_000_000 }

		public enum ByteEnum : byte { None = 0, Two = 2 }

		[Test]
		public void Test_JsonNumber_ToEnum()
		{
			Assert.That(JsonNumber.Create(1).ToEnum<DayOfWeek>(), Is.EqualTo(DayOfWeek.Monday));
			Assert.That(JsonNumber.Create(2).ToEnum<ByteEnum>(), Is.EqualTo(ByteEnum.Two));
			Assert.That(JsonNumber.Create(5_000_000_000).ToEnum<LongEnum>(), Is.EqualTo(LongEnum.Big));
			Assert.That(JsonNumber.Create(1).ToEnum<DayOfWeek>(), Is.EqualTo(JsonNumber.Create(1).As<DayOfWeek>()));
		}

		[Test]
		public void Test_JsonNumber_INumber_Additions()
		{
			// Validate the INumber<T> arithmetic for addition

			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonNumber.Zero + JsonNumber.Zero, Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.Zero + JsonNumber.One, Is.EqualTo(JsonNumber.One));
				Assert.That(JsonNumber.One + JsonNumber.Zero, Is.EqualTo(JsonNumber.One));
				Assert.That(JsonNumber.One + JsonNumber.One, Is.EqualTo(JsonNumber.Return(2)));

				Assert.That(JsonNumber.Create(123) + JsonNumber.Create(456), Is.EqualTo(579));
				Assert.That(JsonNumber.Create(-123) + JsonNumber.Create(123), Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.Create(+123) + JsonNumber.Create(-123), Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.Create(0) + JsonNumber.Create(long.MaxValue), Is.EqualTo(JsonNumber.Create(long.MaxValue)));
				Assert.That(JsonNumber.Create(0) + JsonNumber.Create(ulong.MaxValue), Is.EqualTo(JsonNumber.Create(ulong.MaxValue)));
				Assert.That(JsonNumber.Create(1) + JsonNumber.Create(long.MaxValue), Is.EqualTo(JsonNumber.Create(9223372036854775808UL)));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(0), Is.EqualTo(JsonNumber.Create(long.MaxValue)));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(1), Is.EqualTo(JsonNumber.Create(9223372036854775808UL)));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(long.MaxValue), Is.EqualTo(JsonNumber.Create(2UL * long.MaxValue)));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(-long.MaxValue), Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.Create(ulong.MaxValue) + JsonNumber.Create(0), Is.EqualTo(JsonNumber.Create(ulong.MaxValue)));
				Assert.That(JsonNumber.Create(ulong.MaxValue) + JsonNumber.Create(-1), Is.EqualTo(JsonNumber.Create(ulong.MaxValue - 1)));
				Assert.That(JsonNumber.Create(ulong.MaxValue) + JsonNumber.Create(-1), Is.EqualTo(JsonNumber.Create(ulong.MaxValue - 1)));

				Assert.That(JsonNumber.Zero + JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.One + JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.Create(2) + JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.Zero, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.One, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.Create(2), Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
			}

			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonNumber.Zero + JsonNumber.Zero, IsJson.EqualTo(0));
				Assert.That(JsonNumber.Zero + JsonNumber.One, IsJson.EqualTo(1));
				Assert.That(JsonNumber.One + JsonNumber.Zero, IsJson.EqualTo(1));
				Assert.That(JsonNumber.One + JsonNumber.One, IsJson.EqualTo(2));

				Assert.That(JsonNumber.Create(123) + JsonNumber.Create(456), IsJson.EqualTo(579));
				Assert.That(JsonNumber.Create(-123) + JsonNumber.Create(123), IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(+123) + JsonNumber.Create(-123), IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(0) + JsonNumber.Create(long.MaxValue), IsJson.EqualTo(long.MaxValue));
				Assert.That(JsonNumber.Create(0) + JsonNumber.Create(ulong.MaxValue), IsJson.EqualTo(ulong.MaxValue));
				Assert.That(JsonNumber.Create(1) + JsonNumber.Create(long.MaxValue), IsJson.EqualTo(9223372036854775808UL));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(0), IsJson.EqualTo(long.MaxValue));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(1), IsJson.EqualTo(9223372036854775808UL));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(long.MaxValue), IsJson.EqualTo(2UL * long.MaxValue));
				Assert.That(JsonNumber.Create(long.MaxValue) + JsonNumber.Create(-long.MaxValue), IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(ulong.MaxValue) + JsonNumber.Create(0), IsJson.EqualTo(ulong.MaxValue));
				Assert.That(JsonNumber.Create(ulong.MaxValue) + JsonNumber.Create(-1), IsJson.EqualTo(ulong.MaxValue - 1));
				Assert.That(JsonNumber.Create(ulong.MaxValue) + JsonNumber.Create(-1), IsJson.EqualTo(ulong.MaxValue - 1));

				Assert.That(JsonNumber.Zero + JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.One + JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.Create(2) + JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.Zero, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.One, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.Create(2), IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN + JsonNumber.NaN, IsJson.EqualTo(double.NaN));

			}
		}

		[Test]
		public void Test_JsonNumber_INumber_Subtractions()
		{
			// Validate the INumber<T> arithmetic for subtraction

			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonNumber.Zero - JsonNumber.Zero, IsJson.EqualTo(0));
				Assert.That(JsonNumber.Zero - JsonNumber.One, IsJson.EqualTo(-1));
				Assert.That(JsonNumber.One - JsonNumber.Zero, IsJson.EqualTo(1));
				Assert.That(JsonNumber.One - JsonNumber.One, IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(456) - JsonNumber.Create(123), IsJson.EqualTo(333));
				Assert.That(JsonNumber.Create(123) - JsonNumber.Create(456), IsJson.EqualTo(-333));
				Assert.That(JsonNumber.Create(+123) - JsonNumber.Create(+123), IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(+123) - JsonNumber.Create(-123), IsJson.EqualTo(246));
				Assert.That(JsonNumber.Create(-123) - JsonNumber.Create(+123), IsJson.EqualTo(-246));
				Assert.That(JsonNumber.Create(-123) - JsonNumber.Create(-123), IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(0) - JsonNumber.Create(long.MaxValue), IsJson.EqualTo(-9223372036854775807));
				Assert.That(JsonNumber.Create(-1) - JsonNumber.Create(long.MaxValue), IsJson.EqualTo(long.MinValue));
				Assert.That(JsonNumber.Create(long.MaxValue) - JsonNumber.Create(0), IsJson.EqualTo(9223372036854775807));
				Assert.That(JsonNumber.Create(long.MaxValue) - JsonNumber.Create(1), IsJson.EqualTo(9223372036854775806));
				Assert.That(JsonNumber.Create(long.MaxValue) - JsonNumber.Create(long.MaxValue), IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(ulong.MaxValue) - JsonNumber.Create(0), IsJson.EqualTo(ulong.MaxValue));
				Assert.That(JsonNumber.Create(ulong.MaxValue) - JsonNumber.Create(1), IsJson.EqualTo(ulong.MaxValue - 1));
				Assert.That(JsonNumber.Create(ulong.MaxValue) - JsonNumber.Create(ulong.MaxValue), IsJson.EqualTo(0));
				Assert.That(JsonNumber.Create(ulong.MaxValue) - JsonNumber.Create(ulong.MaxValue - 1), IsJson.EqualTo(1));
				Assert.That(JsonNumber.Create(ulong.MaxValue - 1) - JsonNumber.Create(ulong.MaxValue), IsJson.EqualTo(-1));
				Assert.That(JsonNumber.Zero - JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.One - JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.Create(2) - JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN - JsonNumber.Zero, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN - JsonNumber.One, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN - JsonNumber.Create(2), IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN - JsonNumber.NaN, IsJson.EqualTo(double.NaN));
			}
		}

		[Test]
		public void Test_JsonNumber_INumber_Multiplications()
		{
			// Validate the INumber<T> arithmetic for multiplication

			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonNumber.Zero * JsonNumber.Zero, Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.Zero * JsonNumber.One, Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.One * JsonNumber.Zero, Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.One * JsonNumber.One, Is.EqualTo(JsonNumber.One));

				Assert.That(JsonNumber.Create(123) * JsonNumber.Create(456), Is.EqualTo(JsonNumber.Create(56088)));
				Assert.That(JsonNumber.Create(456) * JsonNumber.Create(123), Is.EqualTo(JsonNumber.Create(56088)));
				Assert.That(JsonNumber.One * JsonNumber.Create(long.MaxValue), Is.EqualTo(JsonNumber.Create(long.MaxValue)));
				Assert.That(JsonNumber.Create(2) * JsonNumber.Create(long.MaxValue), Is.EqualTo(JsonNumber.Create(2UL * long.MaxValue)));

				Assert.That(JsonNumber.Zero * JsonNumber.PI, Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.One * JsonNumber.PI, Is.EqualTo(JsonNumber.PI));
				Assert.That(JsonNumber.Create(2) * JsonNumber.PI, Is.EqualTo(JsonNumber.Tau));
				Assert.That(JsonNumber.PI * JsonNumber.Zero, Is.EqualTo(JsonNumber.Zero));
				Assert.That(JsonNumber.PI * JsonNumber.One, Is.EqualTo(JsonNumber.PI));
				Assert.That(JsonNumber.PI * JsonNumber.Create(2), Is.EqualTo(JsonNumber.Tau));

				Assert.That(JsonNumber.DecimalZero * JsonNumber.PI, Is.EqualTo(0.0));
				Assert.That(JsonNumber.DecimalOne * JsonNumber.PI, Is.EqualTo(JsonNumber.PI));
				Assert.That(JsonNumber.Create(2.0) * JsonNumber.PI, Is.EqualTo(JsonNumber.Tau));
				Assert.That(JsonNumber.PI * JsonNumber.DecimalZero, Is.EqualTo(0.0));
				Assert.That(JsonNumber.PI * JsonNumber.DecimalOne, Is.EqualTo(JsonNumber.PI));
				Assert.That(JsonNumber.PI * JsonNumber.Create(2.0), Is.EqualTo(JsonNumber.Tau));
				Assert.That(JsonNumber.PI * JsonNumber.PI, Is.EqualTo(JsonNumber.Create(Math.PI * Math.PI)));

				Assert.That(JsonNumber.Zero * JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.One * JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.Create(2) * JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.Zero, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.One, Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.Create(2), Is.EqualTo(JsonNumber.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.NaN, Is.EqualTo(JsonNumber.NaN));
			}

			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonNumber.Zero * JsonNumber.Zero, IsJson.EqualTo(0));
				Assert.That(JsonNumber.Zero * JsonNumber.One, IsJson.EqualTo(0));
				Assert.That(JsonNumber.One * JsonNumber.Zero, IsJson.EqualTo(0));
				Assert.That(JsonNumber.One * JsonNumber.One, IsJson.EqualTo(1));

				Assert.That(JsonNumber.Create(123) * JsonNumber.Create(456), IsJson.EqualTo(56088));
				Assert.That(JsonNumber.Create(456) * JsonNumber.Create(123), IsJson.EqualTo(56088));
				Assert.That(JsonNumber.One * JsonNumber.Create(long.MaxValue), IsJson.EqualTo(long.MaxValue));
				Assert.That(JsonNumber.Create(2) * JsonNumber.Create(long.MaxValue), IsJson.EqualTo(2UL * long.MaxValue));

				Assert.That(JsonNumber.Zero * JsonNumber.PI, IsJson.EqualTo(0.0));
				Assert.That(JsonNumber.One * JsonNumber.PI, IsJson.EqualTo(Math.PI));
				Assert.That(JsonNumber.Create(2) * JsonNumber.PI, IsJson.EqualTo(2.0 * Math.PI));
				Assert.That(JsonNumber.PI * JsonNumber.Zero, IsJson.EqualTo(0.0));
				Assert.That(JsonNumber.PI * JsonNumber.One, IsJson.EqualTo(Math.PI));
				Assert.That(JsonNumber.PI * JsonNumber.Create(2), IsJson.EqualTo(Math.PI * 2.0));

				Assert.That(JsonNumber.DecimalZero * JsonNumber.PI, IsJson.EqualTo(0.0));
				Assert.That(JsonNumber.DecimalOne * JsonNumber.PI, IsJson.EqualTo(Math.PI));
				Assert.That(JsonNumber.Create(2.0) * JsonNumber.PI, IsJson.EqualTo(2.0 * Math.PI));
				Assert.That(JsonNumber.PI * JsonNumber.DecimalZero, IsJson.EqualTo(0.0));
				Assert.That(JsonNumber.PI * JsonNumber.DecimalOne, IsJson.EqualTo(Math.PI));
				Assert.That(JsonNumber.PI * JsonNumber.Create(2.0), IsJson.EqualTo(Math.PI * 2.0));
				Assert.That(JsonNumber.PI * JsonNumber.PI, IsJson.EqualTo(Math.PI * Math.PI));

				Assert.That(JsonNumber.Zero * JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.One * JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.Create(2) * JsonNumber.NaN, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.Zero, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.One, IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.Create(2), IsJson.EqualTo(double.NaN));
				Assert.That(JsonNumber.NaN * JsonNumber.NaN, IsJson.EqualTo(double.NaN));
			}
			
		}

#if NET8_0_OR_GREATER

		[Test]
		public void Test_JsonValue_INumber_Addition()
		{
			static TNumber AddNumbers<TNumber>(TNumber a, TNumber b) where TNumber : INumberBase<TNumber> => a + b;

			static JsonValue Add(JsonValue a, JsonValue b) => AddNumbers(a, b);

			using (Assert.EnterMultipleScope())
			{
				Assert.That(Add(123, 456), IsJson.EqualTo(579));
				Assert.That(Add(-123, 456), IsJson.EqualTo(333));
				Assert.That(Add(-123, -456), IsJson.EqualTo(-579));
				Assert.That(Add(123, -456), IsJson.EqualTo(-333));

				Assert.That(Add(1.23d, 4.56d), IsJson.EqualTo(5.79d));
				Assert.That(Add(1.23f, 4.56f), IsJson.EqualTo(5.79f));
				Assert.That(Add(Math.PI, -Math.PI), IsJson.EqualTo(0));

				Assert.That(Add(int.MaxValue, int.MaxValue), IsJson.EqualTo(2L * int.MaxValue));
				Assert.That(Add(int.MinValue, int.MinValue), IsJson.EqualTo(2L * int.MinValue));
			}

		}

		[Test]
		public void Test_JsonNumber_Can_By_Used_With_Generic_Arithmetic()
		{
			JsonNumber a = JsonNumber.One;
			JsonNumber b = JsonNumber.PI;
			GenericINumber(a, b);
		}

		[Test]
		public void Test_JsonValue_Can_By_Used_With_Generic_Arithmetic()
		{
			JsonValue a = JsonNumber.One;
			JsonValue b = JsonNumber.PI;
			GenericINumber(a, b);
		}

		private static void GenericINumber<T>(T x, T y) where T : INumberBase<T>
		{
			_ = x + T.Zero;
			_ = x + y;
			_ = x - y;
			_ = x * T.One;
			_ = x * y;
			_ = x / y;
			_ = x++;
			_ = ++x;
			_ = y--;
			_ = --y;
		}

		[Test]
		public void Test_JsonValue_IComparisonOperators()
		{

			static bool Equal<T>(T x, T y) where T : IComparisonOperators<T, T, bool> => x == y;

			static bool NotEqual<T>(T x, T y) where T : IComparisonOperators<T, T, bool> => x != y;

			static bool GreaterThan<T>(T x, T y) where T : IComparisonOperators<T, T, bool> => x > y;

			static bool GreaterOrEqual<T>(T x, T y) where T : IComparisonOperators<T, T, bool> => x >= y;

			static bool LessThan<T>(T x, T y) where T: IComparisonOperators<T, T, bool> => x < y;

			static bool LessOrEqual<T>(T x, T y) where T : IComparisonOperators<T, T, bool> => x <= y;

			// use random numbers, so that we don't end up just testing reference equality between cached small numbers
			int[] numbers = [NextInt32(), NextInt32(), NextInt32()];
			Assume.That(numbers, Is.Unique);
			Array.Sort(numbers);

			JsonValue x0 = JsonNumber.Return(numbers[0]);
			JsonValue x1 = JsonNumber.Return(numbers[1]);
			JsonValue x2 = JsonNumber.Return(numbers[2]);

			using (Assert.EnterMultipleScope())
			{
				Assert.That(Equal(x0, x0), Is.True);
				Assert.That(Equal(x0, x1), Is.False);
				Assert.That(Equal(x0, x2), Is.False);

				Assert.That(NotEqual(x0, x0), Is.False);
				Assert.That(NotEqual(x0, x1), Is.True);
				Assert.That(NotEqual(x0, x2), Is.True);

				Assert.That(LessThan(x0, x0), Is.False);
				Assert.That(LessThan(x0, x1), Is.True);
				Assert.That(LessThan(x0, x2), Is.True);

 				Assert.That(LessOrEqual(x0, x0), Is.True);
				Assert.That(LessOrEqual(x0, x1), Is.True);
				Assert.That(LessOrEqual(x0, x2), Is.True);

				Assert.That(GreaterThan(x0, x0), Is.False);
				Assert.That(GreaterThan(x0, x1), Is.False);
				Assert.That(GreaterThan(x0, x2), Is.False);

				Assert.That(GreaterOrEqual(x0, x0), Is.True);
				Assert.That(GreaterOrEqual(x0, x1), Is.False);
				Assert.That(GreaterOrEqual(x0, x2), Is.False);
			}
		}

#endif

	}

}
