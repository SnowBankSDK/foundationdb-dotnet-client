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
	using System.Runtime.Serialization;
	using SnowBank.Runtime;

	/// <summary>Members that are absent from a document are read as their default, and a member is only omitted when it reads back as the value that was omitted</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	[SetInvariantCulture]
	public sealed class CrystalJsonDefaultValueFacts : SimpleTest
	{

		public enum DefaultShade
		{
			Red,
			Green,
			[EnumMember(Value = "dark-blue")]
			Blue,
		}

		/// <summary>Members whose declared default does not have the type of the member</summary>
		private sealed record ConvertedDefaults
		{
			public int A { get; set; }

			[JsonProperty("g", DefaultValue = "11111111-2222-3333-4444-555555555555")]
			public Guid Uid { get; set; }

			[JsonProperty(DefaultValue = "11111111-2222-3333-4444-555555555555")]
			public Guid? MaybeUid { get; set; }

			[JsonProperty(DefaultValue = "Green")]
			public DefaultShade Shade { get; set; }

			[JsonProperty(DefaultValue = "dark-blue")]
			public DefaultShade? Token { get; set; }

			[JsonProperty(DefaultValue = "2024-01-02")]
			public DateTime Date { get; set; }

			[JsonProperty(DefaultValue = "2024-01-02T03:04:05Z")]
			public DateTimeOffset Instant { get; set; }

			[JsonProperty(DefaultValue = 3)]
			public TimeSpan Delay { get; set; }

			[JsonProperty(DefaultValue = "00:01:30")]
			public TimeSpan? Timeout { get; set; }

			[JsonProperty(DefaultValue = "12.50")]
			public decimal Price { get; set; }

			[JsonProperty(DefaultValue = "http://example.com/")]
			public Uri? Link { get; set; }

			[JsonProperty(DefaultValue = DefaultShade.Green)]
			public int Number { get; set; }

			[JsonProperty(DefaultValue = "7")]
			public int Field;
		}

		private sealed record ConvertedParameters(int A, [property: JsonProperty(DefaultValue = "Green")] DefaultShade Shade, [property: JsonProperty(DefaultValue = 3)] TimeSpan? Delay = null);

		[Test]
		public void Test_A_Declared_Default_Is_Converted_Into_The_Type_Of_The_Member()
		{
			var expected = new ConvertedDefaults()
			{
				A = 1,
				Uid = Guid.Parse("11111111-2222-3333-4444-555555555555"),
				MaybeUid = Guid.Parse("11111111-2222-3333-4444-555555555555"),
				Shade = DefaultShade.Green,
				Token = DefaultShade.Blue,
				Date = new(2024, 1, 2),
				Instant = new(2024, 1, 2, 3, 4, 5, TimeSpan.Zero),
				Delay = TimeSpan.FromSeconds(3),
				Timeout = TimeSpan.FromSeconds(90),
				Price = 12.50m,
				Link = new("http://example.com/"),
				Number = 1,
				Field = 7,
			};
			using (Assert.EnterMultipleScope())
			{
				Assert.That(CrystalJson.Deserialize<ConvertedDefaults>("{\"A\":1}"), Is.EqualTo(expected));
				Assert.That(CrystalJson.Serialize(expected, CrystalJsonSettings.JsonCompact.WithoutDefaultValues()), Is.EqualTo("{\"A\":1}"));
				Assert.That(CrystalJson.Deserialize<ConvertedParameters>("{\"A\":1}"), Is.EqualTo(new ConvertedParameters(1, DefaultShade.Green, TimeSpan.FromSeconds(3))));

				var zeros = new ConvertedDefaults();
				// the members that are written as null
				var readBack = new ConvertedDefaults() { MaybeUid = expected.MaybeUid, Token = expected.Token, Timeout = expected.Timeout, Link = expected.Link };
				foreach (var settings in (CrystalJsonSettings[]) [ CrystalJsonSettings.Json, CrystalJsonSettings.Json.WithoutDefaultValues() ])
				{
					Assert.That(CrystalJson.Deserialize<ConvertedDefaults>(CrystalJson.Serialize(zeros, settings)), Is.EqualTo(readBack));
					Assert.That(JsonValue.FromValue(zeros, settings).Required<ConvertedDefaults>(), Is.EqualTo(readBack));
				}
			}
		}

		private readonly record struct Money(int Cents)
		{
			public static explicit operator Money(int value) => new(value);
		}

		private sealed record UserId
		{
			public string? Value { get; init; }

			public static implicit operator UserId(string value) => new() { Value = value };
		}

		private sealed record CastDefaults
		{
			[JsonProperty(DefaultValue = 5)] public Money Money { get; set; }
			[JsonProperty(DefaultValue = (short) 5)] public Money? MaybeMoney { get; set; }
			[JsonProperty(DefaultValue = "abc")] public UserId? User { get; set; }
			[JsonProperty(DefaultValue = 'c')] public int Letter { get; set; }
			[JsonProperty(DefaultValue = 'a')] public DayOfWeek LetterDay { get; set; }
			[JsonProperty(DefaultValue = 1.5)] public DayOfWeek Day { get; set; }
			[JsonProperty(DefaultValue = 2.7)] public int? Positive { get; set; }
			[JsonProperty(DefaultValue = -2.7f)] public long Negative { get; set; }
		}

		[Test]
		public void Test_A_Declared_Default_Is_Converted_With_A_Cast()
		{
			Assert.That(CrystalJson.Deserialize<CastDefaults>("{}"), Is.EqualTo(new CastDefaults()
			{
				Money = new(5), MaybeMoney = new(5), User = "abc", Letter = 99, LetterDay = (DayOfWeek) 97, Day = DayOfWeek.Monday, Positive = 2, Negative = -2,
			}));
		}

		private sealed record InvalidDefault<T>
		{
			public int A { get; set; }

			[JsonProperty(DefaultValue = "nope")]
			public T? Broken { get; set; }
		}

		private sealed record InvalidNumberDefault<T>
		{
			public int A { get; set; }

			[JsonProperty(DefaultValue = 3000000000.5)]
			public T? Broken { get; set; }
		}

		private sealed class InvalidNestedDefault
		{
			public int A { get; set; }

			[JsonProperty(DefaultValue = "nope")]
			public InvalidNestedDefault? Broken { get; set; }
		}

		private sealed class InvalidArrayDefault<T>
		{
			public int A { get; set; }

			[JsonProperty(DefaultValue = new[] { 1, 3000000000.5 })]
			public T? Broken { get; set; }
		}

		private sealed class InvalidNullItemDefault<T>
		{
			public int A { get; set; }

			[JsonProperty(DefaultValue = new object?[] { 1, null })]
			public T? Broken { get; set; }
		}

		[Test]
		public void Test_A_Declared_Default_That_Cannot_Be_Converted_Is_Reported()
		{
			using (Assert.EnterMultipleScope())
			{
				Verify<InvalidDefault<Guid>>("nope");
				Verify<InvalidDefault<DefaultShade>>("nope");
				Verify<InvalidDefault<DateTime?>>("nope");
				Verify<InvalidDefault<int>>("nope");
				Verify<InvalidDefault<int[]>>("nope");
				Verify<InvalidDefault<Dictionary<string, int>>>("nope");
				Verify<InvalidNumberDefault<int>>("3000000000.5");
				Verify<InvalidNumberDefault<byte>>("3000000000.5");
				Verify<InvalidNumberDefault<DefaultShade>>("3000000000.5");
				Verify<InvalidNumberDefault<int[]>>("3000000000.5");
				Verify<InvalidNestedDefault>("nope");
				Verify<InvalidArrayDefault<int[]>>("3000000000.5");
				Verify<InvalidArrayDefault<List<int>>>("3000000000.5");
				Verify<InvalidNullItemDefault<int[]>>("null");
			}

			// control: a number that has the same value in the type of the member
			Assert.That(CrystalJson.Deserialize<InvalidNumberDefault<decimal>>("{\"A\":1}").Broken, Is.EqualTo(3000000000.5m));

			static void Verify<T>(string value) where T : notnull
			{
				Assert.That(() => CrystalJson.Deserialize<T>("{\"A\":1}"), Throws.Exception.With.Message.Contains("Broken").And.Message.Contains(value), typeof(T).GetFriendlyName());
			}
		}

		private sealed class CollectionDefaults
		{
			public int A { get; set; }

			[JsonProperty(DefaultValue = new[] { 1, 2 })]
			public int[] Numbers { get; set; } = [ ];

			[JsonProperty(DefaultValue = new[] { 1, 2 })]
			public long[]? Longs { get; set; }

			[JsonProperty(DefaultValue = new[] { "a", "b" })]
			public List<string>? Names { get; set; }

			[JsonProperty(DefaultValue = new[] { "Green" })]
			public HashSet<DefaultShade>? Shades { get; set; }

			[JsonProperty(DefaultValue = "AQID")]
			public byte[]? Bytes { get; set; }

			[JsonProperty(DefaultValue = new[] { 1, 2 })]
			public object? Any { get; set; }
		}

		private sealed class CollectionParameters(int a, int[] numbers)
		{
			public int A { get; } = a;

			[JsonProperty(DefaultValue = new[] { 1, 2 })]
			public int[] Numbers { get; } = numbers;
		}

		[Test]
		public void Test_Each_Object_Has_Its_Own_Copy_Of_A_Declared_Collection()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var json in (string[]) [ "{\"A\":1}", "{\"A\":1,\"Numbers\":null}" ])
				{
					var first = CrystalJson.Deserialize<CollectionDefaults>(json);
					var second = CrystalJson.Deserialize<CollectionDefaults>(json);
					foreach (var value in (CollectionDefaults[]) [ first, second ])
					{ // the changes made to the first object do not apply to the second
						Assert.That(value.Numbers, Is.EqualTo(new[] { 1, 2 }));
						Assert.That(value.Longs, Is.EqualTo(new[] { 1L, 2L }));
						Assert.That(value.Names, Is.EqualTo(new[] { "a", "b" }));
						Assert.That(value.Shades, Is.EqualTo(new[] { DefaultShade.Green }));
						Assert.That(value.Bytes, Is.EqualTo(new byte[] { 1, 2, 3 }));
						Assert.That(value.Any, Is.EqualTo(new[] { 1, 2 }));
						value.Numbers[0] = 9;
						value.Longs![0] = 9;
						value.Names!.Add("c");
						value.Shades!.Clear();
						value.Bytes![0] = 9;
						((int[]) value.Any!)[0] = 9;
					}

					var parameter = CrystalJson.Deserialize<CollectionParameters>(json);
					Assert.That(parameter.Numbers, Is.EqualTo(new[] { 1, 2 }));
					parameter.Numbers[0] = 9;
					Assert.That(CrystalJson.Deserialize<CollectionParameters>(json).Numbers, Is.EqualTo(new[] { 1, 2 }));
				}

				var defaults = CrystalJson.Deserialize<CollectionDefaults>("{\"A\":1}");
				var copy = CrystalJson.Deserialize<CollectionDefaults>(CrystalJson.Serialize(defaults, CrystalJsonSettings.Json.WithoutDefaultValues()));
				Assert.That(copy.Numbers, Is.EqualTo(new[] { 1, 2 }));
				Assert.That(copy.Names, Is.EqualTo(new[] { "a", "b" }));
			}
		}

		private sealed record RequiredDefaults
		{
			public required int Count { get; init; }
			public required bool Active { get; init; }
			public required DateTime Date { get; init; }
			public required DefaultShade Shade { get; init; }
			public required int? Maybe { get; init; }
			[JsonProperty(DefaultValue = 7)]
			public required int Level { get; init; }
			public int Other { get; init; }
		}

		[DataContract]
		private sealed record RequiredPresenceDefaults
		{
			[DataMember(IsRequired = true)]
			public int Count { get; set; }

			[DataMember]
			public int Other { get; set; }
		}

		private sealed record Toy(string Name, int Size = 3, DefaultShade Shade = DefaultShade.Green, DefaultShade? Token = DefaultShade.Green, string? Note = "none", int? Maybe = 5, Guid Uid = default, decimal Price = 1.5m);

		[Test]
		public void Test_A_Value_Is_Only_Omitted_If_It_Is_Read_Back()
		{
			var hide = CrystalJsonSettings.JsonCompact.WithoutDefaultValues();
			using (Assert.EnterMultipleScope())
			{
				var required = new RequiredDefaults() { Count = 0, Active = false, Date = default, Shade = DefaultShade.Red, Maybe = null, Level = 7 };
				Assert.That(CrystalJson.Serialize(required, hide), Is.EqualTo("""{"Count":0,"Active":false,"Date":"","Shade":"Red","Level":7}"""));
				VerifyReadsBack(required);
				VerifyReadsBack(new RequiredPresenceDefaults());

				Assert.That(CrystalJson.Serialize(new Toy("a"), hide), Is.EqualTo("""{"Name":"a"}"""));
				Assert.That(CrystalJson.Serialize(new Toy("a", 0), hide), Is.EqualTo("""{"Name":"a","Size":0}"""));
				VerifyReadsBack(new Toy("a"));
				VerifyReadsBack(new Toy("a", 0));
				VerifyReadsBack(new Toy("a", 1, DefaultShade.Red, DefaultShade.Red, "", 0, Guid.NewGuid(), 0));
				VerifyReadsBack(new Toy("a", 1, DefaultShade.Red, null, null, null, Guid.Empty, 1.5m), new Toy("a", 1, DefaultShade.Red));
			}

			static void VerifyReadsBack<T>(T value, T? readBack = null) where T : class
			{
				foreach (var settings in (CrystalJsonSettings[]) [ CrystalJsonSettings.JsonCompact, CrystalJsonSettings.JsonCompact.WithoutDefaultValues(), CrystalJsonSettings.JsonCompact.WithNullMembers() ])
				{
					var json = CrystalJson.Serialize(value, settings);
					Assert.That(() => CrystalJson.Deserialize<T>(json), Is.EqualTo(readBack ?? value), json);
					Assert.That(JsonValue.FromValue(value, settings).ToJsonText(CrystalJsonSettings.JsonCompact), Is.EqualTo(json));
				}
			}
		}

		private sealed record NullDeclared
		{
			[JsonProperty(DefaultValue = 30)] public int Number { get; set; } = 1;
			[JsonProperty(DefaultValue = 30)] public int? MaybeNumber { get; set; } = 1;
			[JsonProperty(DefaultValue = "abc")] public string? Text { get; set; } = "x";
			[JsonProperty(DefaultValue = "Green")] public DefaultShade? Shade { get; set; }
			[JsonProperty(DefaultValue = "2024-01-02")] public DateTime Date { get; set; }
			public int Initialized { get; set; } = 30;
			public int? MaybeInitialized { get; set; } = 30;
			public int Plain { get; set; }
			public string? PlainText { get; set; }
			public Guid Uid { get; set; }
			public JsonValue? Json { get; set; }
			public JsonObject? JsonObject { get; set; }
		}

		private sealed record NullParameters(int Number = 30, int? MaybeNumber = 30, string? Text = "abc", DefaultShade Shade = DefaultShade.Green, DefaultShade? MaybeShade = DefaultShade.Green, int Plain = 0, string? PlainText = null, [property: JsonProperty(DefaultValue = 7)] int? Declared = 3);

		private sealed record NullRequiredNullable
		{
			public required int? Number { get; init; }
			public required string? Text { get; init; }
			[JsonProperty(DefaultValue = 30)] public required int? Declared { get; init; }
		}

		private sealed record NullRequired
		{
			public required int Number { get; init; }
			public required string Text { get; init; }
			[JsonProperty(DefaultValue = 30)] public required int Declared { get; init; }
		}

		[Test]
		public void Test_Missing_And_Null_Have_The_Same_Value()
		{
			using (Assert.EnterMultipleScope())
			{
				Verify(new NullDeclared() { Number = 30, MaybeNumber = 30, Text = "abc", Shade = DefaultShade.Green, Date = new(2024, 1, 2) });
				Verify(new NullParameters(Declared: 7));
				Verify(new NullRequiredNullable() { Number = null, Text = null, Declared = 30 });

				foreach (var json in (string[]) [ """{ "Text": "a", "Declared": 1 }""", """{ "Number": 1, "Declared": 1 }""", """{ "Number": 1, "Text": "a" }""" ])
				{
					var missing = JsonObject.Parse(json);
					var name = typeof(NullRequired).GetProperties().Single(p => !missing.ContainsKey(p.Name)).Name;
					var nulls = missing.Copy();
					nulls[name] = JsonNull.Null;
					foreach (var document in (JsonObject[]) [ missing, nulls ])
					{
						Assert.That(() => CrystalJson.Deserialize<NullRequired>(document.ToJsonText()), Throws.InstanceOf<JsonBindingException>().With.Message.Contains(name), document.ToJsonText());
						Assert.That(() => document.Required<NullRequired>(), Throws.InstanceOf<JsonBindingException>().With.Message.Contains(name), document.ToJsonText());
					}
				}
			}

			static void Verify<T>(T expected) where T : notnull
			{
				var nulls = JsonObject.Create(typeof(T).GetProperties().Select(static p => new KeyValuePair<string, JsonValue>(p.Name, JsonNull.Null)));
				foreach (var document in (JsonObject[]) [ new JsonObject(), nulls ])
				{
					Assert.That(CrystalJson.Deserialize<T>(document.ToJsonText()), Is.EqualTo(expected), document.ToJsonText());
					Assert.That(document.Required<T>(), Is.EqualTo(expected), document.ToJsonText());
				}
			}
		}

		[Test]
		public void Test_A_Null_Is_Omitted_And_Reads_Back_As_The_Default()
		{
			using (Assert.EnterMultipleScope())
			{
				Verify(new NullParameters(1, null, null, DefaultShade.Red, null, 1, null, null), """{"Number":1,"Shade":"Red","Plain":1}""", """{"Number":1,"MaybeNumber":null,"Text":null,"Shade":"Red","MaybeShade":null,"Plain":1,"PlainText":null,"Declared":null}""", new NullParameters(1, Shade: DefaultShade.Red, Plain: 1, Declared: 7));
				Verify(new NullRequiredNullable() { Number = null, Text = null, Declared = null }, "{}", """{"Number":null,"Text":null,"Declared":null}""", new NullRequiredNullable() { Number = null, Text = null, Declared = 30 });

				// a JSON value that is null
				Assert.That(CrystalJson.Serialize(new NullDeclared(), CrystalJsonSettings.JsonCompact.WithNullMembers()), Does.EndWith("""
					"Json":null,"JsonObject":null}
					"""));
			}

			static void Verify<T>(T value, string expected, string expectedWithNulls, T readBack) where T : notnull
			{
				var nulls = CrystalJsonSettings.JsonCompact.WithNullMembers();
				foreach (var (settings, output) in ((CrystalJsonSettings, string)[]) [ (CrystalJsonSettings.JsonCompact, expected), (CrystalJsonSettings.JsonCompact.WithoutDefaultValues(), expected), (nulls, expectedWithNulls) ])
				{
					Assert.That(CrystalJson.Serialize(value, settings), Is.EqualTo(output), $"text, {settings}");
					Assert.That(JsonValue.FromValue(value, settings).ToJsonText(nulls), Is.EqualTo(output), $"DOM, {settings}");
					Assert.That(CrystalJson.Deserialize<T>(output), Is.EqualTo(readBack), output);
				}
			}
		}

	}

}
