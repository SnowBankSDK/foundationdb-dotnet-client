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
	using SnowBank.Data;
	using STJ = System.Text.Json.Serialization;

	#region Types...

	/// <summary>Type that lists itself with its derived types</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfAnimal), "animal")]
	[STJ.JsonDerivedType(typeof(SelfDog), "dog")]
	[STJ.JsonDerivedType(typeof(SelfHound), "hound")]
	public class SelfAnimal
	{
		public string? Name { get; set; }

		public SelfAnimal? Friend { get; set; }
	}

	public class SelfDog : SelfAnimal
	{
		public int BarkLevel { get; set; }
	}

	/// <summary>Derived type that also lists itself, without <c>[JsonPolymorphic]</c></summary>
	[STJ.JsonDerivedType(typeof(SelfHound), "hound")]
	public class SelfHound : SelfAnimal
	{
		public int Speed { get; set; }
	}

	/// <summary>Type that lists itself with an integer discriminator</summary>
	[STJ.JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
	[STJ.JsonDerivedType(typeof(SelfShape), 1)]
	[STJ.JsonDerivedType(typeof(SelfCircle), 2)]
	public class SelfShape
	{
		public string? Name { get; set; }
	}

	public sealed class SelfCircle : SelfShape
	{
		public int Radius { get; set; }
	}

	/// <summary>Type that only lists itself</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfOnly), "only")]
	public class SelfOnly
	{
		public string? Name { get; set; }
	}

	/// <summary>Type that only lists itself, without <c>[JsonPolymorphic]</c></summary>
	[STJ.JsonDerivedType(typeof(SelfAlone), "alone")]
	public class SelfAlone
	{
		public string? Name { get; set; }
	}

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfItem), "item")]
	[STJ.JsonDerivedType(typeof(SelfFile), "file")]
	public abstract class SelfItem
	{
		public string? Name { get; set; }
	}

	public sealed class SelfFile : SelfItem;

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(ISelfOwner), "owner")]
	[STJ.JsonDerivedType(typeof(SelfUser), "user")]
	public interface ISelfOwner
	{
		string? Name { get; }
	}

	public sealed class SelfUser : ISelfOwner
	{
		public string? Name { get; set; }
	}

	/// <summary>Type whose derived type also lists itself with its own derived types</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfVehicle), "vehicle")]
	[STJ.JsonDerivedType(typeof(SelfCar), "car")]
	public class SelfVehicle
	{
		public int NumWheels { get; set; }
	}

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfCar), "car")]
	[STJ.JsonDerivedType(typeof(SelfTaxi), "taxi")]
	public class SelfCar : SelfVehicle
	{
		public int NumDoors { get; set; }
	}

	public sealed class SelfTaxi : SelfCar
	{
		public string? Company { get; set; }
	}

	/// <summary>Type that lists itself, and that is created with the parameters of its constructor</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfMessage), "message")]
	[STJ.JsonDerivedType(typeof(SelfNote), "note")]
	public record SelfMessage(string Text);

	public sealed record SelfNote(string Text, string Author) : SelfMessage(Text);

	public sealed class SelfAnimalHolder
	{
		public SelfAnimal? One { get; set; }

		public List<SelfAnimal>? Many { get; set; }

		public Dictionary<string, SelfAnimal>? ByName { get; set; }

		public List<List<SelfAnimal>>? Nested { get; set; }
	}

	/// <summary>Type that lists the same derived type twice</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(TwiceDerived), "one")]
	[STJ.JsonDerivedType(typeof(TwiceDerived), "two")]
	[STJ.JsonDerivedType(typeof(TwiceDerived), 3)]
	public class TwiceBase;

	public sealed class TwiceDerived : TwiceBase;

	/// <summary>Two types that list each other with the same discriminator</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(MutualDerived), "same")]
	public class MutualBase;

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(MutualBase), "same")]
	public class MutualDerived : MutualBase;

	#endregion

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(SelfAnimalHolder))]
	[CrystalSerializable(typeof(SelfShape))]
	[CrystalSerializable(typeof(SelfOnly))]
	[CrystalSerializable(typeof(SelfAlone))]
	[CrystalSerializable(typeof(SelfItem))]
	[CrystalSerializable(typeof(ISelfOwner))]
	[CrystalSerializable(typeof(SelfVehicle))]
	[CrystalSerializable(typeof(SelfMessage))]
	public static partial class SelfListedConverters { }

	/// <summary>Types that list themselves in their own <c>[JsonDerivedType]</c> attributes</summary>
	/// <remarks>An endless recursion ends the process, and the results of all the other tests are lost. The tests of this fixture run first in a child process.</remarks>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	public class CrystalJsonSelfListedTypeFacts : SimpleTest
	{

		private const string ChildVariable = "SNOWBANK_TEST_SELF_LISTED_CHILD";

		/// <summary>Runs the tests of this fixture in a child process, and fails if this process does not survive</summary>
		[OneTimeSetUp]
		public static void Run_Tests_In_A_Child_Process()
		{
			if (Environment.GetEnvironmentVariable(ChildVariable) is not null) return;

			var assembly = typeof(CrystalJsonSelfListedTypeFacts).Assembly.Location;
			var filter = $"--filter FullyQualifiedName~{nameof(CrystalJsonSelfListedTypeFacts)}";
#if NETFRAMEWORK
			var info = new ProcessStartInfo(assembly, filter);
#else
			var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", $"\"{assembly}\" {filter}");
#endif
			info.UseShellExecute = false;
			info.CreateNoWindow = true;
			info.RedirectStandardOutput = true;
			info.RedirectStandardError = true;
			info.EnvironmentVariables[ChildVariable] = "1";

			using var process = Process.Start(info)!;
			var output = process.StandardOutput.ReadToEndAsync();
			var error = process.StandardError.ReadToEndAsync();
			if (!process.WaitForExit(120_000))
			{
				process.Kill();
				Assert.Fail("The tests of this fixture did not complete in a child process after 2 minutes.");
			}

			// 0: all the tests passed, 2: some tests failed, and will also fail in this process with their own message
			if (process.ExitCode is not (0 or 2))
			{
				static string Head(string text) => text.Length > 4_000 ? text.Substring(0, 4_000) : text;
				Assert.Fail($"The child process that runs the tests of this fixture ended with exit code {process.ExitCode}. A stack overflow is the most likely reason.\n{Head(error.Result)}\n{Head(output.Result)}");
			}
		}

		/// <summary>Describes the result of a call: the runtime type and the content of the value, or the type of the exception</summary>
		private static string Describe<T>(Func<T?> call)
		{
			try
			{
				var value = call();
				return value is null ? "null" : $"{value.GetType().Name} {CrystalJson.Serialize<object>(value)}";
			}
			catch (Exception e)
			{
				return $"throws {e.GetType().Name}";
			}
		}

		/// <summary>Checks that both serializers write the same document, as text and as a <see cref="JsonValue"/></summary>
		private static void VerifyWrite<T>(T value, IJsonConverter<T> converter, string expected)
			where T : notnull
		{
			var document = JsonValue.Parse(expected);
			var label = $"{typeof(T).Name} <- {value.GetType().Name}";
			Assert.That(JsonValue.Parse(CrystalJson.Serialize<T>(value)), IsJson.EqualTo(document), $"runtime, text: {label}");
			Assert.That(JsonValue.FromValue<T>(value), IsJson.EqualTo(document), $"runtime, DOM: {label}");
			Assert.That(JsonValue.Parse(CrystalJson.Serialize<T>(value, converter)), IsJson.EqualTo(document), $"generated, text: {label}");
			Assert.That(converter.Pack(value, null, null), IsJson.EqualTo(document), $"generated, DOM: {label}");
			Assert.That(JsonValue.Parse(CrystalJson.Serialize<T>(value, null, SelfListedConverters.GetResolver())), IsJson.EqualTo(document), $"generated, resolver: {label}");
		}

		/// <summary>Checks that both serializers read the same value</summary>
		private static void VerifyRead<T>(IJsonConverter<T> converter, string json, string expected)
			where T : notnull
		{
			var label = $"{typeof(T).Name} {json}";
			Assert.That(Describe(() => CrystalJson.Deserialize<T>(json)), Is.EqualTo(expected), $"runtime, text: {label}");
			Assert.That(Describe(() => JsonValue.Parse(json).Required<T>()), Is.EqualTo(expected), $"runtime, DOM: {label}");
			Assert.That(Describe(() => CrystalJson.Deserialize<T>(json, converter)), Is.EqualTo(expected), $"generated, text: {label}");
			Assert.That(Describe(() => converter.Unpack(JsonValue.Parse(json), null)), Is.EqualTo(expected), $"generated, DOM: {label}");
			Assert.That(Describe(() => CrystalJson.Deserialize<T>(json, null, SelfListedConverters.GetResolver())), Is.EqualTo(expected), $"generated, resolver: {label}");
		}

		[Test]
		public void Test_A_Type_That_Lists_Itself_Is_Written_Without_Discriminator()
		{
			using (Assert.EnterMultipleScope())
			{
				VerifyWrite(new SelfAnimal { Name = "Rex" }, SelfListedConverters.SelfAnimal.Default, """{ "Name": "Rex" }""");
				VerifyWrite<SelfAnimal>(new SelfDog { Name = "Rex", BarkLevel = 7 }, SelfListedConverters.SelfAnimal.Default, """{ "$type": "dog", "Name": "Rex", "BarkLevel": 7 }""");
				VerifyWrite(new SelfAnimal { Name = "Rex", Friend = new() { Name = "Max" } }, SelfListedConverters.SelfAnimal.Default, """{ "Name": "Rex", "Friend": { "Name": "Max" } }""");
				VerifyWrite(new SelfShape { Name = "Foo" }, SelfListedConverters.SelfShape.Default, """{ "Name": "Foo" }""");
				VerifyWrite(new SelfOnly { Name = "Foo" }, SelfListedConverters.SelfOnly.Default, """{ "Name": "Foo" }""");
				VerifyWrite(new SelfAlone { Name = "Foo" }, SelfListedConverters.SelfAlone.Default, """{ "Name": "Foo" }""");
				VerifyWrite(new SelfMessage("Foo"), SelfListedConverters.SelfMessage.Default, """{ "Text": "Foo" }""");
			}
		}

		[Test]
		public void Test_A_Type_That_Lists_Itself_Is_Written_In_Every_Position()
		{
			SelfAnimal rex = new() { Name = "Rex" };
			SelfDog max = new() { Name = "Max", BarkLevel = 7 };
			var holder = new SelfAnimalHolder { One = rex, Many = [ rex, max ], ByName = new() { ["a"] = rex, ["b"] = max }, Nested = [ [ rex ], [ ], [ max ] ] };

			const string REX = """{ "Name": "Rex" }""";
			const string MAX = """{ "$type": "dog", "Name": "Max", "BarkLevel": 7 }""";
			VerifyWrite(holder, SelfListedConverters.SelfAnimalHolder.Default, $$"""{ "One": {{REX}}, "Many": [ {{REX}}, {{MAX}} ], "ByName": { "a": {{REX}}, "b": {{MAX}} }, "Nested": [ [ {{REX}} ], [ ], [ {{MAX}} ] ] }""");
		}

		[TestCase("")]
		[TestCase("\"$type\": null, ")]
		[TestCase("\"$type\": \"nope\", ")]
		[TestCase("\"$type\": \"animal\", ")]
		public void Test_A_Type_That_Lists_Itself_Is_Read(string discriminator)
		{
			var json = $$"""{ {{discriminator}}"Name": "Rex" }""";
			using (Assert.EnterMultipleScope())
			{
				VerifyRead(SelfListedConverters.SelfAnimal.Default, json, """SelfAnimal { "Name": "Rex" }""");

				var document = $$"""{ "One": {{json}}, "Many": [ {{json}}, { "$type": "dog" } ], "ByName": { "a": {{json}} }, "Nested": [ [ {{json}} ] ] }""";
				foreach (var holder in new[] { CrystalJson.Deserialize<SelfAnimalHolder>(document), SelfListedConverters.SelfAnimalHolder.Deserialize(document), SelfListedConverters.SelfAnimalHolder.Unpack(JsonValue.Parse(document)) })
				{
					foreach (var animal in new[] { holder.One, holder.Many![0], holder.ByName!["a"], holder.Nested![0][0] })
					{
						Assert.That(animal, Is.TypeOf<SelfAnimal>().With.Property("Name").EqualTo("Rex"));
					}
					Assert.That(holder.Many![1], Is.TypeOf<SelfDog>());
				}
			}
		}

		[Test]
		public void Test_A_Type_That_Only_Lists_Itself_Is_Read()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var discriminator in new[] { "", "\"$type\": \"nope\", ", "\"$type\": \"only\", ", "\"$type\": \"alone\", " })
				{
					var json = $$"""{ {{discriminator}}"Name": "Foo" }""";
					VerifyRead(SelfListedConverters.SelfOnly.Default, json, """SelfOnly { "Name": "Foo" }""");
					VerifyRead(SelfListedConverters.SelfAlone.Default, json, """SelfAlone { "Name": "Foo" }""");
				}
			}
		}

		[Test]
		public void Test_A_Type_Can_List_Itself_With_An_Integer()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var kind in new[] { "1", "\"1\"", "1.0", "null", "4", "\"nope\"" })
				{
					VerifyRead(SelfListedConverters.SelfShape.Default, $$"""{ "kind": {{kind}}, "Name": "Foo" }""", """SelfShape { "Name": "Foo" }""");
				}
				foreach (var kind in new[] { "2", "\"2\"" })
				{
					VerifyRead(SelfListedConverters.SelfShape.Default, $$"""{ "kind": {{kind}} }""", """SelfCircle { "kind": 2, "Radius": 0 }""");
				}
			}
		}

		[Test]
		public void Test_An_Abstract_Type_That_Lists_Itself_Is_Not_Read()
		{
			using (Assert.EnterMultipleScope())
			{
				VerifyWrite<SelfItem>(new SelfFile { Name = "Foo" }, SelfListedConverters.SelfItem.Default, """{ "$type": "file", "Name": "Foo" }""");
				VerifyWrite<ISelfOwner>(new SelfUser { Name = "Foo" }, SelfListedConverters.ISelfOwner.Default, """{ "$type": "user", "Name": "Foo" }""");
				VerifyRead(SelfListedConverters.SelfItem.Default, """{ "$type": "file", "Name": "Foo" }""", """SelfFile { "$type": "file", "Name": "Foo" }""");
				VerifyRead(SelfListedConverters.ISelfOwner.Default, """{ "$type": "user", "Name": "Foo" }""", """SelfUser { "$type": "user", "Name": "Foo" }""");
				foreach (var discriminator in new[] { "", "\"$type\": \"nope\", ", "\"$type\": \"item\", ", "\"$type\": \"owner\", " })
				{
					var json = $$"""{ {{discriminator}}"Name": "Foo" }""";
					VerifyRead(SelfListedConverters.SelfItem.Default, json, "throws JsonBindingException");
					VerifyRead(SelfListedConverters.ISelfOwner.Default, json, "throws JsonBindingException");
				}

				// both serializers name the discriminator in the message
				const string ITEM = """{ "$type": "item" }""";
				Assert.That(() => CrystalJson.Deserialize<SelfItem>(ITEM), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("discriminator 'item'"));
				Assert.That(() => SelfListedConverters.SelfItem.Deserialize(ITEM), Throws.InstanceOf<JsonBindingException>().With.Message.Contains("discriminator 'item'"));
			}
		}

		[Test]
		public void Test_A_Derived_Type_Can_List_Itself()
		{
			using (Assert.EnterMultipleScope())
			{
				// the derived type has its own list: its documents have no discriminator
				VerifyWrite<SelfVehicle>(new SelfCar { NumWheels = 4, NumDoors = 5 }, SelfListedConverters.SelfVehicle.Default, """{ "NumWheels": 4, "NumDoors": 5 }""");
				VerifyWrite(new SelfCar { NumWheels = 4, NumDoors = 5 }, SelfListedConverters.SelfCar.Default, """{ "NumWheels": 4, "NumDoors": 5 }""");
				VerifyWrite<SelfVehicle>(new SelfTaxi { NumWheels = 4, NumDoors = 5 }, SelfListedConverters.SelfVehicle.Default, """{ "$type": "taxi", "NumWheels": 4, "NumDoors": 5 }""");
				VerifyRead(SelfListedConverters.SelfVehicle.Default, """{ "$type": "vehicle" }""", """SelfVehicle { "NumWheels": 0 }""");
				VerifyRead(SelfListedConverters.SelfVehicle.Default, """{ "$type": "car" }""", """SelfCar { "NumDoors": 0, "NumWheels": 0 }""");
				foreach (var json in new[] { "{ }", """{ "$type": "car" }""", """{ "$type": "vehicle" }""", """{ "$type": "nope" }""" })
				{
					VerifyRead(SelfListedConverters.SelfCar.Default, json, """SelfCar { "NumDoors": 0, "NumWheels": 0 }""");
				}

				// the derived type only lists itself, without [JsonPolymorphic]: the list of its base type applies
				VerifyWrite<SelfAnimal>(new SelfHound { Name = "Foo", Speed = 1 }, SelfListedConverters.SelfAnimal.Default, """{ "$type": "hound", "Name": "Foo", "Speed": 1 }""");
				VerifyWrite(new SelfHound { Name = "Foo", Speed = 1 }, SelfListedConverters.SelfHound.Default, """{ "$type": "hound", "Name": "Foo", "Speed": 1 }""");
				VerifyRead(SelfListedConverters.SelfAnimal.Default, """{ "$type": "hound" }""", """SelfHound { "$type": "hound", "Speed": 0 }""");
				VerifyRead(SelfListedConverters.SelfHound.Default, """{ "$type": "hound" }""", """SelfHound { "$type": "hound", "Speed": 0 }""");
			}
		}

		[Test]
		public void Test_A_Type_Without_A_Default_Constructor_Can_List_Itself()
		{
			using (Assert.EnterMultipleScope())
			{
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "$type": "message", "Text": "Foo" }""", """SelfMessage { "Text": "Foo" }""");
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "$type": "note", "Text": "Foo", "Author": "Bar" }""", """SelfNote { "$type": "note", "Author": "Bar", "Text": "Foo" }""");
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "Text": "Foo" }""", "throws JsonBindingException");
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "$type": "nope", "Text": "Foo" }""", "throws JsonBindingException");
			}
		}

		[Test]
		public void Test_A_Type_Can_Be_Listed_Twice()
		{
			// the first discriminator is the one that is written
			using (Assert.EnterMultipleScope())
			{
				foreach (var discriminator in new[] { "\"one\"", "\"two\"", "3", "\"3\"" })
				{
					var json = $$"""{ "$type": {{discriminator}} }""";
					Assert.That(Describe(() => CrystalJson.Deserialize<TwiceBase>(json)), Is.EqualTo("""TwiceDerived { "$type": "one" }"""), json);
					Assert.That(Describe(() => CrystalJson.Deserialize<TwiceDerived>(json)), Is.EqualTo("""TwiceDerived { "$type": "one" }"""), json);
				}
			}
		}

		[Test]
		public void Test_Two_Types_Can_List_Each_Other()
		{
			using (Assert.EnterMultipleScope())
			{
				const string JSON = """{ "$type": "same" }""";
				Assert.That(CrystalJson.Deserialize<MutualBase>(JSON), Is.TypeOf<MutualDerived>());
				Assert.That(CrystalJson.Deserialize<MutualDerived>(JSON), Is.TypeOf<MutualDerived>());
				Assert.That(CrystalJson.Deserialize<MutualBase>("{ }"), Is.TypeOf<MutualBase>());
			}
		}

	}

}
