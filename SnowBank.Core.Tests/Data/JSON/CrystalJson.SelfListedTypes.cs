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

	/// <summary>Type that lists itself without a discriminator value</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfPlain))]
	[STJ.JsonDerivedType(typeof(SelfFancy), "fancy")]
	public class SelfPlain
	{
		public string? Name { get; set; }
	}

	public sealed class SelfFancy : SelfPlain;

	/// <summary>Type that does not list itself</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfPresent), "present")]
	public class SelfAbsent
	{
		public string? Name { get; set; }
	}

	public sealed class SelfPresent : SelfAbsent;

	/// <summary>Type whose derived type also lists itself and another type, without <c>[JsonPolymorphic]</c></summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfCrow), "bird:crow")]
	public class SelfBird
	{
		public int Age { get; set; }
	}

	[STJ.JsonDerivedType(typeof(SelfCrow), "crow")]
	[STJ.JsonDerivedType(typeof(SelfRaven), "raven")]
	public class SelfCrow : SelfBird;

	public sealed class SelfRaven : SelfCrow;

	/// <summary>Type with another property name than its derived type, which has its own list without <c>[JsonPolymorphic]</c></summary>
	[STJ.JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
	[STJ.JsonDerivedType(typeof(SelfTop), "top")]
	[STJ.JsonDerivedType(typeof(SelfMid), "mid")]
	[STJ.JsonDerivedType(typeof(SelfLeaf), "leaf")]
	public class SelfTop
	{
		public int T { get; set; }
	}

	[STJ.JsonDerivedType(typeof(SelfMid), "m2")]
	[STJ.JsonDerivedType(typeof(SelfLeaf), "l2")]
	public class SelfMid : SelfTop
	{
		public int M { get; set; }
	}

	public sealed class SelfLeaf : SelfMid;

	/// <summary>Types with one list per level, and no <c>[JsonPolymorphic]</c></summary>
	[STJ.JsonDerivedType(typeof(SelfPlainMid), "mid")]
	public class SelfPlainTop
	{
		public int A { get; set; }
	}

	[STJ.JsonDerivedType(typeof(SelfPlainMid), "m2")]
	[STJ.JsonDerivedType(typeof(SelfPlainLeaf), "l2")]
	public class SelfPlainMid : SelfPlainTop;

	public sealed class SelfPlainLeaf : SelfPlainMid;

	/// <summary>Type that has the same discriminator as its derived type, and that is the first of the list</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfFirst), "s")]
	[STJ.JsonDerivedType(typeof(SelfFirstChild), "s")]
	public class SelfFirst;

	public sealed class SelfFirstChild : SelfFirst;

	/// <summary>Type that has the same discriminator as its derived type, and that is the last of the list</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfLastChild), "s")]
	[STJ.JsonDerivedType(typeof(SelfLast), "s")]
	public class SelfLast;

	public sealed class SelfLastChild : SelfLast;

	public sealed class SelfDogHolder
	{
		public SelfDog? Dog { get; set; }
	}

	/// <summary>Type that lists its derived types, without <c>[JsonPolymorphic]</c></summary>
	[STJ.JsonDerivedType(typeof(ListedDog), "dog")]
	[STJ.JsonDerivedType(typeof(ListedPuppy), "puppy")]
	public class ListedAnimal
	{
		public string? Name { get; set; }
	}

	public class ListedDog : ListedAnimal
	{
		public int BarkLevel { get; set; }
	}

	public sealed class ListedPuppy : ListedDog
	{
		public int Weeks { get; set; }
	}

	/// <summary>Derived type that is missing from the list</summary>
	public sealed class ListedBird : ListedAnimal
	{
		public int Wings { get; set; }
	}

	[STJ.JsonDerivedType(typeof(ListedCircle), 1)]
	public abstract class ListedShape
	{
		public string? Name { get; set; }
	}

	public sealed class ListedCircle : ListedShape
	{
		public int Radius { get; set; }
	}

	[STJ.JsonDerivedType(typeof(ListedUser), "user")]
	public interface IListedOwner
	{
		string? Name { get; }
	}

	public sealed class ListedUser : IListedOwner
	{
		public string? Name { get; set; }
	}

	/// <summary>Types with one list per level, where the first list has all the derived types</summary>
	[STJ.JsonDerivedType(typeof(ListedMid), "mid")]
	[STJ.JsonDerivedType(typeof(ListedLeaf), "leaf")]
	public class ListedTop
	{
		public int A { get; set; }
	}

	[STJ.JsonDerivedType(typeof(ListedLeaf), "leaf")]
	public class ListedMid : ListedTop;

	public sealed class ListedLeaf : ListedMid;

	/// <summary>Type that lists its derived type, and that is created with the parameters of its constructor</summary>
	[STJ.JsonDerivedType(typeof(ListedNote), "note")]
	public record ListedMessage(string Text);

	public sealed record ListedNote(string Text, string Author) : ListedMessage(Text);

	/// <summary>Type that is listed by its base class and by its interfaces, with other values</summary>
	[STJ.JsonDerivedType(typeof(PathDog), "dog-base")]
	public class PathAnimal
	{
		public string? Name { get; set; }
	}

	[STJ.JsonDerivedType(typeof(PathDog), "dog-pet")]
	[STJ.JsonDerivedType(typeof(PathToy), "toy-pet")]
	public interface IPathPet
	{
		string? Name { get; }
	}

	[STJ.JsonDerivedType(typeof(PathToy), "toy-item")]
	public interface IPathItem
	{
		string? Name { get; }
	}

	public sealed class PathDog : PathAnimal, IPathPet
	{
		public int BarkLevel { get; set; }
	}

	public sealed class PathToy : IPathPet, IPathItem
	{
		public string? Name { get; set; }

		public int Price { get; set; }
	}

	/// <summary>The type at the top does not list the type at the bottom</summary>
	[STJ.JsonDerivedType(typeof(PathMid), "mid")]
	public class PathTop
	{
		public int Top { get; set; }
	}

	[STJ.JsonDerivedType(typeof(PathLow), "low")]
	public class PathMid : PathTop;

	public sealed class PathLow : PathMid
	{
		public int Low { get; set; }
	}

	/// <summary>Two levels list the same type, which also lists itself</summary>
	[STJ.JsonDerivedType(typeof(TwiceMid), "mid")]
	[STJ.JsonDerivedType(typeof(TwiceLeaf), "leaf-top")]
	public class TwiceTop
	{
		public int Top { get; set; }
	}

	[STJ.JsonDerivedType(typeof(TwiceLeaf), "leaf-mid")]
	public class TwiceMid : TwiceTop;

	[STJ.JsonDerivedType(typeof(TwiceLeaf), "leaf-own")]
	public sealed class TwiceLeaf : TwiceMid
	{
		public int Leaf { get; set; }
	}

	/// <summary>The type in the middle is missing from the list, and is the declared type</summary>
	[STJ.JsonDerivedType(typeof(SkipLeaf), "leaf")]
	public class SkipTop
	{
		public int Top { get; set; }
	}

	public class SkipMid : SkipTop;

	public sealed class SkipLeaf : SkipMid
	{
		public int Leaf { get; set; }
	}

	/// <summary>Type that reads its own documents, and selects the derived type</summary>
	[STJ.JsonDerivedType(typeof(HookDog), "dog")]
#pragma warning disable CJSON0025 // the type only customizes the read
	public class HookAnimal : IJsonDeserializable<HookAnimal>
#pragma warning restore CJSON0025
	{
		public string? Name { get; set; }

		public string? Via { get; set; }

		public static HookAnimal JsonDeserialize(JsonValue value, ICrystalJsonTypeResolver? resolver = null)
		{
			var animal = value["$type"].ToStringOrDefault() == "dog" ? new HookDog { BarkLevel = value.Get<int>("BarkLevel", 0) } : new HookAnimal();
			animal.Name = value.Get<string?>("Name", null);
			animal.Via = "hook";
			return animal;
		}
	}

	public sealed class HookDog : HookAnimal
	{
		public int BarkLevel { get; set; }
	}

	public sealed class ListedHolder
	{
		public ListedAnimal? One { get; set; }

		public List<ListedAnimal>? Many { get; set; }

		public Dictionary<string, ListedAnimal>? ByName { get; set; }

		public List<List<ListedAnimal>>? Nested { get; set; }

		public ListedShape? Shape { get; set; }

		public IListedOwner? Owner { get; set; }
	}

#if NET11_0_OR_GREATER

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfCircleCase), "circle")]
	public record SelfCircleCase(int Radius);

	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfSquareCase), "square")]
	public record SelfSquareCase(int Side);

	/// <summary>Union whose cases list themselves</summary>
	public union SelfUnion(SelfCircleCase, SelfSquareCase);

	public sealed record SelfUnionHolder(SelfUnion One, List<SelfUnion> Many);

#endif

	/// <summary>Type that lists itself twice</summary>
	[STJ.JsonPolymorphic]
	[STJ.JsonDerivedType(typeof(SelfTwice), "a")]
	[STJ.JsonDerivedType(typeof(SelfTwice), 1)]
	public class SelfTwice;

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
	[CrystalSerializable(typeof(SelfPlain))]
	[CrystalSerializable(typeof(SelfAbsent))]
	[CrystalSerializable(typeof(SelfBird))]
	[CrystalSerializable(typeof(SelfTop))]
	[CrystalSerializable(typeof(SelfPlainTop))]
	[CrystalSerializable(typeof(SelfFirst))]
	[CrystalSerializable(typeof(SelfLast))]
	[CrystalSerializable(typeof(SelfTwice))]
	[CrystalSerializable(typeof(ListedHolder))]
	[CrystalSerializable(typeof(ListedTop))]
	[CrystalSerializable(typeof(ListedMessage))]
	[CrystalSerializable(typeof(PathAnimal))]
	[CrystalSerializable(typeof(IPathItem))]
	[CrystalSerializable(typeof(IPathPet))]
	[CrystalSerializable(typeof(PathTop))]
	[CrystalSerializable(typeof(TwiceMid))]
	[CrystalSerializable(typeof(TwiceTop))]
	[CrystalSerializable(typeof(SkipTop))]
	[CrystalSerializable(typeof(SkipMid))]
	[CrystalSerializable(typeof(HookAnimal))]
	[CrystalSerializable(typeof(SelfDogHolder))]
#if NET11_0_OR_GREATER
	[CrystalSerializable(typeof(SelfUnion))]
	[CrystalSerializable(typeof(SelfUnionHolder))]
#endif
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

		/// <summary>Checks that both serializers write the same document as System.Text.Json</summary>
		private static void VerifySameAsSystemTextJson<T>(T value, IJsonConverter<T> converter, string expected)
			where T : notnull
		{
			var options = new System.Text.Json.JsonSerializerOptions { DefaultIgnoreCondition = STJ.JsonIgnoreCondition.WhenWritingNull };
			var reference = System.Text.Json.JsonSerializer.Serialize<T>(value, options);
			Assert.That(JsonValue.Parse(reference), IsJson.EqualTo(JsonValue.Parse(expected)), $"System.Text.Json: {typeof(T).Name} <- {value.GetType().Name}");
			VerifyWrite(value, converter, reference);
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
		public void Test_A_Type_That_Lists_Itself_Is_Written_With_Its_Discriminator()
		{
			using (Assert.EnterMultipleScope())
			{
				VerifySameAsSystemTextJson(new SelfAnimal { Name = "Rex" }, SelfListedConverters.SelfAnimal.Default, """{ "$type": "animal", "Name": "Rex" }""");
				VerifySameAsSystemTextJson<SelfAnimal>(new SelfDog { Name = "Rex", BarkLevel = 7 }, SelfListedConverters.SelfAnimal.Default, """{ "$type": "dog", "Name": "Rex", "BarkLevel": 7 }""");
				VerifySameAsSystemTextJson(new SelfAnimal { Name = "Rex", Friend = new() { Name = "Max" } }, SelfListedConverters.SelfAnimal.Default, """{ "$type": "animal", "Name": "Rex", "Friend": { "$type": "animal", "Name": "Max" } }""");
				VerifySameAsSystemTextJson(new SelfShape { Name = "Foo" }, SelfListedConverters.SelfShape.Default, """{ "kind": 1, "Name": "Foo" }""");
				VerifySameAsSystemTextJson<SelfShape>(new SelfCircle { Name = "Foo", Radius = 3 }, SelfListedConverters.SelfShape.Default, """{ "kind": 2, "Name": "Foo", "Radius": 3 }""");
				VerifySameAsSystemTextJson(new SelfOnly { Name = "Foo" }, SelfListedConverters.SelfOnly.Default, """{ "$type": "only", "Name": "Foo" }""");
				VerifySameAsSystemTextJson(new SelfMessage("Foo"), SelfListedConverters.SelfMessage.Default, """{ "$type": "message", "Text": "Foo" }""");

				// the entry has no discriminator value
				VerifySameAsSystemTextJson(new SelfPlain { Name = "Foo" }, SelfListedConverters.SelfPlain.Default, """{ "Name": "Foo" }""");
				VerifySameAsSystemTextJson<SelfPlain>(new SelfFancy { Name = "Foo" }, SelfListedConverters.SelfPlain.Default, """{ "$type": "fancy", "Name": "Foo" }""");

				// the type does not list itself
				VerifySameAsSystemTextJson(new SelfAbsent { Name = "Foo" }, SelfListedConverters.SelfAbsent.Default, """{ "Name": "Foo" }""");
				VerifySameAsSystemTextJson<SelfAbsent>(new SelfPresent { Name = "Foo" }, SelfListedConverters.SelfAbsent.Default, """{ "$type": "present", "Name": "Foo" }""");

				// the list also applies without [JsonPolymorphic]
				VerifySameAsSystemTextJson(new SelfAlone { Name = "Foo" }, SelfListedConverters.SelfAlone.Default, """{ "$type": "alone", "Name": "Foo" }""");
			}
		}

		[Test]
		public void Test_A_Type_That_Lists_Itself_Is_Written_In_Every_Position()
		{
			SelfAnimal rex = new() { Name = "Rex" };
			SelfDog max = new() { Name = "Max", BarkLevel = 7 };
			var holder = new SelfAnimalHolder { One = rex, Many = [ rex, max ], ByName = new() { ["a"] = rex, ["b"] = max }, Nested = [ [ rex ], [ ], [ max ] ] };

			const string REX = """{ "$type": "animal", "Name": "Rex" }""";
			const string MAX = """{ "$type": "dog", "Name": "Max", "BarkLevel": 7 }""";
			VerifySameAsSystemTextJson(holder, SelfListedConverters.SelfAnimalHolder.Default, $$"""{ "One": {{REX}}, "Many": [ {{REX}}, {{MAX}} ], "ByName": { "a": {{REX}}, "b": {{MAX}} }, "Nested": [ [ {{REX}} ], [ ], [ {{MAX}} ] ] }""");
		}

#if NET11_0_OR_GREATER

		[Test]
		public void Test_The_Cases_Of_A_Union_Can_List_Themselves()
		{
			using (Assert.EnterMultipleScope())
			{
				const string CIRCLE = """{ "$type": "circle", "Radius": 1 }""";
				const string SQUARE = """{ "$type": "square", "Side": 2 }""";
				SelfUnion circle = new SelfCircleCase(1);
				SelfUnion square = new SelfSquareCase(2);
				VerifySameAsSystemTextJson(circle, SelfListedConverters.SelfUnion.Default, CIRCLE);
				VerifySameAsSystemTextJson(square, SelfListedConverters.SelfUnion.Default, SQUARE);
				VerifySameAsSystemTextJson(new SelfUnionHolder(circle, [ circle, square ]), SelfListedConverters.SelfUnionHolder.Default, $$"""{ "One": {{CIRCLE}}, "Many": [ {{CIRCLE}}, {{SQUARE}} ] }""");
			}
		}

#endif

		[Test]
		public void Test_A_Type_Can_Have_The_Discriminator_Of_Its_Derived_Type()
		{
			// the discriminator selects the derived type on read, so it is not written for the base type
			using (Assert.EnterMultipleScope())
			{
				const string JSON = """{ "$type": "s" }""";

				VerifyWrite(new SelfFirst(), SelfListedConverters.SelfFirst.Default, "{ }");
				VerifyWrite<SelfFirst>(new SelfFirstChild(), SelfListedConverters.SelfFirst.Default, JSON);
				VerifyRead(SelfListedConverters.SelfFirst.Default, JSON, """SelfFirstChild { "$type": "s" }""");
				VerifyRead(SelfListedConverters.SelfFirstChild.Default, JSON, """SelfFirstChild { "$type": "s" }""");

				VerifyWrite(new SelfLast(), SelfListedConverters.SelfLast.Default, "{ }");
				VerifyWrite<SelfLast>(new SelfLastChild(), SelfListedConverters.SelfLast.Default, JSON);
				VerifyRead(SelfListedConverters.SelfLastChild.Default, JSON, """SelfLastChild { "$type": "s" }""");

				// the runtime serializer reads the last type of the list, and generated code reads the derived type
				Assert.That(CrystalJson.Deserialize<SelfLast>(JSON), Is.TypeOf<SelfLast>());
				Assert.That(SelfListedConverters.SelfLast.Deserialize(JSON), Is.TypeOf<SelfLastChild>());
			}
		}

		[Test]
		public void Test_A_Type_That_Lists_Itself_Is_Read_Back_In_Compat_Mode()
		{
			using (Assert.EnterMultipleScope())
			{
				var settings = CrystalJsonSettings.DataContractCompat;
				var rex = new SelfAnimal { Name = "Rex" };
				foreach (var json in new[]
				{
					CrystalJson.Serialize(rex, settings),
					CrystalJson.Serialize(rex, SelfListedConverters.SelfAnimal.Default, settings),
					JsonValue.FromValue(rex, settings).ToJsonText(settings),
					SelfListedConverters.SelfAnimal.Default.Pack(rex, settings).ToJsonText(settings),
				})
				{
					Assert.That(JsonValue.Parse(json), IsJson.EqualTo(JsonValue.Parse("""{ "$type": "animal", "Name": "Rex", "Friend": null }""")));
					Assert.That(CrystalJson.Deserialize<SelfAnimal>(json, settings), Is.TypeOf<SelfAnimal>().With.Property("Name").EqualTo("Rex"), json);
					Assert.That(CrystalJson.Deserialize<SelfAnimal>(json, SelfListedConverters.SelfAnimal.Default, settings), Is.TypeOf<SelfAnimal>().With.Property("Name").EqualTo("Rex"), json);
				}
			}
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
				VerifyRead(SelfListedConverters.SelfAnimal.Default, json, """SelfAnimal { "$type": "animal", "Name": "Rex" }""");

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
					VerifyRead(SelfListedConverters.SelfOnly.Default, json, """SelfOnly { "$type": "only", "Name": "Foo" }""");
					VerifyRead(SelfListedConverters.SelfAlone.Default, json, """SelfAlone { "$type": "alone", "Name": "Foo" }""");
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
					VerifyRead(SelfListedConverters.SelfShape.Default, $$"""{ "kind": {{kind}}, "Name": "Foo" }""", """SelfShape { "kind": 1, "Name": "Foo" }""");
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
				// the derived type has its own list
				VerifySameAsSystemTextJson<SelfVehicle>(new SelfCar { NumWheels = 4, NumDoors = 5 }, SelfListedConverters.SelfVehicle.Default, """{ "$type": "car", "NumWheels": 4, "NumDoors": 5 }""");
				VerifySameAsSystemTextJson(new SelfCar { NumWheels = 4, NumDoors = 5 }, SelfListedConverters.SelfCar.Default, """{ "$type": "car", "NumWheels": 4, "NumDoors": 5 }""");
				VerifyWrite<SelfVehicle>(new SelfTaxi { NumWheels = 4, NumDoors = 5 }, SelfListedConverters.SelfVehicle.Default, """{ "$type": "taxi", "NumWheels": 4, "NumDoors": 5 }""");
				VerifyRead(SelfListedConverters.SelfVehicle.Default, """{ "$type": "vehicle" }""", """SelfVehicle { "$type": "vehicle", "NumWheels": 0 }""");
				VerifyRead(SelfListedConverters.SelfVehicle.Default, """{ "$type": "car" }""", """SelfCar { "$type": "car", "NumDoors": 0, "NumWheels": 0 }""");
				foreach (var json in new[] { "{ }", """{ "$type": "car" }""", """{ "$type": "vehicle" }""", """{ "$type": "nope" }""" })
				{
					VerifyRead(SelfListedConverters.SelfCar.Default, json, """SelfCar { "$type": "car", "NumDoors": 0, "NumWheels": 0 }""");
				}

				// the derived type only lists itself, without [JsonPolymorphic]: the list of its base type applies
				VerifyWrite<SelfAnimal>(new SelfHound { Name = "Foo", Speed = 1 }, SelfListedConverters.SelfAnimal.Default, """{ "$type": "hound", "Name": "Foo", "Speed": 1 }""");
				VerifyWrite(new SelfHound { Name = "Foo", Speed = 1 }, SelfListedConverters.SelfHound.Default, """{ "$type": "hound", "Name": "Foo", "Speed": 1 }""");
				VerifyRead(SelfListedConverters.SelfAnimal.Default, """{ "$type": "hound" }""", """SelfHound { "$type": "hound", "Speed": 0 }""");
				VerifyRead(SelfListedConverters.SelfHound.Default, """{ "$type": "hound" }""", """SelfHound { "$type": "hound", "Speed": 0 }""");

				// same rule for a derived type that also lists another type
				const string CROW = """{ "$type": "bird:crow", "Age": 3 }""";
				VerifyWrite<SelfBird>(new SelfCrow { Age = 3 }, SelfListedConverters.SelfBird.Default, CROW);
				VerifyWrite(new SelfCrow { Age = 3 }, SelfListedConverters.SelfCrow.Default, CROW);
				VerifyRead(SelfListedConverters.SelfBird.Default, CROW, $"SelfCrow {CROW}");
				VerifyRead(SelfListedConverters.SelfCrow.Default, CROW, $"SelfCrow {CROW}");

				// the property name also comes from the list of the base type
				const string MID = """{ "kind": "mid", "T": 1, "M": 2 }""";
				VerifySameAsSystemTextJson<SelfTop>(new SelfMid { T = 1, M = 2 }, SelfListedConverters.SelfTop.Default, MID);
				VerifyWrite(new SelfMid { T = 1, M = 2 }, SelfListedConverters.SelfMid.Default, MID);
				Assert.That(CrystalJson.Deserialize<SelfTop>(MID), Is.TypeOf<SelfMid>().With.Property("T").EqualTo(1).And.Property("M").EqualTo(2));
				Assert.That(SelfListedConverters.SelfTop.Deserialize(MID), Is.TypeOf<SelfMid>().With.Property("T").EqualTo(1).And.Property("M").EqualTo(2));

				// same rule without [JsonPolymorphic] on the base type
				VerifySameAsSystemTextJson<SelfPlainTop>(new SelfPlainMid { A = 1 }, SelfListedConverters.SelfPlainTop.Default, """{ "$type": "mid", "A": 1 }""");
				VerifyWrite(new SelfPlainMid { A = 1 }, SelfListedConverters.SelfPlainMid.Default, """{ "$type": "mid", "A": 1 }""");
			}
		}

		[TestCase("")]
		[TestCase("\"$type\": null, ")]
		[TestCase("\"$type\": \"nope\", ")]
		[TestCase("\"$type\": \"animal\", ")]
		[TestCase("\"$type\": \"hound\", ")]
		[TestCase("\"$type\": \"dog\", ")]
		public void Test_A_Derived_Type_Is_Read_When_It_Is_The_Declared_Type(string discriminator)
		{
			// the discriminator of the document cannot select a base type or a sibling type
			var json = $$"""{ {{discriminator}}"BarkLevel": 3 }""";
			using (Assert.EnterMultipleScope())
			{
				Assert.That(System.Text.Json.JsonSerializer.Deserialize<SelfDog>(json)!.BarkLevel, Is.EqualTo(3));
				VerifyRead(SelfListedConverters.SelfDog.Default, json, """SelfDog { "$type": "dog", "BarkLevel": 3 }""");
				VerifyRead(SelfListedConverters.SelfDogHolder.Default, $$"""{ "Dog": {{json}} }""", """SelfDogHolder { "Dog": { "$type": "dog", "BarkLevel": 3 } }""");
				VerifyRead(SelfListedConverters.ListedDog.Default, json, """ListedDog { "$type": "dog", "BarkLevel": 3 }""");
			}
		}

		[Test]
		public void Test_A_List_Of_Derived_Types_Applies_Without_JsonPolymorphic()
		{
			using (Assert.EnterMultipleScope())
			{
				var rex = new ListedDog { Name = "Rex", BarkLevel = 7 };
				var max = new ListedPuppy { Name = "Max", BarkLevel = 1, Weeks = 9 };
				var foo = new ListedAnimal { Name = "Foo" };
				const string REX = """{ "$type": "dog", "Name": "Rex", "BarkLevel": 7 }""";
				const string MAX = """{ "$type": "puppy", "Name": "Max", "BarkLevel": 1, "Weeks": 9 }""";
				const string FOO = """{ "Name": "Foo" }""";
				VerifySameAsSystemTextJson<ListedAnimal>(rex, SelfListedConverters.ListedAnimal.Default, REX);
				VerifySameAsSystemTextJson<ListedAnimal>(max, SelfListedConverters.ListedAnimal.Default, MAX);
				VerifySameAsSystemTextJson(foo, SelfListedConverters.ListedAnimal.Default, FOO);
				VerifySameAsSystemTextJson<ListedShape>(new ListedCircle { Name = "Foo", Radius = 3 }, SelfListedConverters.ListedShape.Default, """{ "$type": 1, "Name": "Foo", "Radius": 3 }""");
				VerifySameAsSystemTextJson<IListedOwner>(new ListedUser { Name = "Foo" }, SelfListedConverters.IListedOwner.Default, """{ "$type": "user", "Name": "Foo" }""");

				// a derived type can also be the declared type
				VerifyWrite(rex, SelfListedConverters.ListedDog.Default, REX);
				VerifyWrite<ListedDog>(max, SelfListedConverters.ListedDog.Default, MAX);

				var holder = new ListedHolder { One = rex, Many = [ foo, rex, max ], ByName = new() { ["a"] = max }, Nested = [ [ rex ] ], Shape = new ListedCircle { Radius = 3 }, Owner = new ListedUser { Name = "Foo" } };
				VerifySameAsSystemTextJson(holder, SelfListedConverters.ListedHolder.Default, $$"""{ "One": {{REX}}, "Many": [ {{FOO}}, {{REX}}, {{MAX}} ], "ByName": { "a": {{MAX}} }, "Nested": [ [ {{REX}} ] ], "Shape": { "$type": 1, "Radius": 3 }, "Owner": { "$type": "user", "Name": "Foo" } }""");
			}
		}

		[Test]
		public void Test_A_List_Of_Derived_Types_Is_Read_Without_JsonPolymorphic()
		{
			using (Assert.EnterMultipleScope())
			{
				const string REX = """{ "$type": "dog", "BarkLevel": 7, "Name": "Rex" }""";
				const string MAX = """{ "$type": "puppy", "Weeks": 9, "BarkLevel": 1, "Name": "Max" }""";
				VerifyRead(SelfListedConverters.ListedAnimal.Default, REX, $"ListedDog {REX}");
				VerifyRead(SelfListedConverters.ListedAnimal.Default, MAX, $"ListedPuppy {MAX}");
				VerifyRead(SelfListedConverters.ListedDog.Default, REX, $"ListedDog {REX}");
				VerifyRead(SelfListedConverters.ListedDog.Default, MAX, $"ListedPuppy {MAX}");
				VerifyRead(SelfListedConverters.ListedPuppy.Default, MAX, $"ListedPuppy {MAX}");

				// documents that were written before the list was applied
				VerifyRead(SelfListedConverters.ListedAnimal.Default, """{ "Name": "Rex", "BarkLevel": 7 }""", """ListedAnimal { "Name": "Rex" }""");
				VerifyRead(SelfListedConverters.ListedAnimal.Default, """{ "$type": "nope", "Name": "Rex" }""", """ListedAnimal { "Name": "Rex" }""");
				VerifyRead(SelfListedConverters.ListedDog.Default, """{ "Name": "Rex", "BarkLevel": 7 }""", $"ListedDog {REX}");

				VerifyRead(SelfListedConverters.ListedShape.Default, """{ "$type": 1, "Radius": 3 }""", """ListedCircle { "$type": 1, "Radius": 3 }""");
				VerifyRead(SelfListedConverters.IListedOwner.Default, """{ "$type": "user", "Name": "Foo" }""", """ListedUser { "$type": "user", "Name": "Foo" }""");
				foreach (var discriminator in new[] { "", "\"$type\": \"nope\", " })
				{
					VerifyRead(SelfListedConverters.ListedShape.Default, $$"""{ {{discriminator}}"Name": "Foo" }""", "throws JsonBindingException");
					VerifyRead(SelfListedConverters.IListedOwner.Default, $$"""{ {{discriminator}}"Name": "Foo" }""", "throws JsonBindingException");
				}

				const string HOLDER = """{ "One": { "$type": "dog" }, "Many": [ { }, { "$type": "puppy" } ], "ByName": { "a": { "$type": "dog" } }, "Nested": [ [ { "$type": "dog" } ] ], "Shape": { "$type": 1 }, "Owner": { "$type": "user" } }""";
				foreach (var holder in new[] { CrystalJson.Deserialize<ListedHolder>(HOLDER), SelfListedConverters.ListedHolder.Deserialize(HOLDER), SelfListedConverters.ListedHolder.Unpack(JsonValue.Parse(HOLDER)) })
				{
					Assert.That(holder.One, Is.TypeOf<ListedDog>());
					Assert.That(holder.Many![0], Is.TypeOf<ListedAnimal>());
					Assert.That(holder.Many![1], Is.TypeOf<ListedPuppy>());
					Assert.That(holder.ByName!["a"], Is.TypeOf<ListedDog>());
					Assert.That(holder.Nested![0][0], Is.TypeOf<ListedDog>());
					Assert.That(holder.Shape, Is.TypeOf<ListedCircle>());
					Assert.That(holder.Owner, Is.TypeOf<ListedUser>());
				}
			}
		}

		[Test]
		public void Test_Each_Level_Can_Have_Its_List_Without_JsonPolymorphic()
		{
			using (Assert.EnterMultipleScope())
			{
				const string MID = """{ "$type": "mid", "A": 1 }""";
				const string LEAF = """{ "$type": "leaf", "A": 1 }""";
				VerifySameAsSystemTextJson<ListedTop>(new ListedMid { A = 1 }, SelfListedConverters.ListedTop.Default, MID);
				VerifySameAsSystemTextJson<ListedTop>(new ListedLeaf { A = 1 }, SelfListedConverters.ListedTop.Default, LEAF);
				VerifySameAsSystemTextJson<ListedMid>(new ListedLeaf { A = 1 }, SelfListedConverters.ListedMid.Default, LEAF);
				VerifyWrite(new ListedMid { A = 1 }, SelfListedConverters.ListedMid.Default, MID);
				VerifyRead(SelfListedConverters.ListedTop.Default, MID, $"ListedMid {MID}");
				VerifyRead(SelfListedConverters.ListedTop.Default, LEAF, $"ListedLeaf {LEAF}");
				VerifyRead(SelfListedConverters.ListedMid.Default, MID, $"ListedMid {MID}");
				VerifyRead(SelfListedConverters.ListedMid.Default, LEAF, $"ListedLeaf {LEAF}");

				// the last level is only in the list of the second one
				const string LAST = """{ "$type": "l2", "A": 1 }""";
				VerifySameAsSystemTextJson<SelfPlainMid>(new SelfPlainLeaf { A = 1 }, SelfListedConverters.SelfPlainMid.Default, LAST);
				VerifyRead(SelfListedConverters.SelfPlainMid.Default, LAST, $"SelfPlainLeaf {LAST}");
				VerifyRead(SelfListedConverters.SelfPlainMid.Default, """{ "$type": "m2", "A": 1 }""", """SelfPlainMid { "$type": "mid", "A": 1 }""");
			}
		}

		[Test]
		public void Test_A_Type_That_Is_Listed_By_Several_Types_Is_Read_From_Each_Of_Them()
		{
			using (Assert.EnterMultipleScope())
			{
				// the base class comes first, then the interfaces in alphabetical order
				const string DOG = """{ "$type": "dog-base", "BarkLevel": 3, "Name": "Rex" }""";
				var dog = new PathDog { Name = "Rex", BarkLevel = 3 };
				VerifyWrite<PathAnimal>(dog, SelfListedConverters.PathAnimal.Default, DOG);
				VerifyWrite<IPathPet>(dog, SelfListedConverters.IPathPet.Default, DOG);

				const string TOY = """{ "$type": "toy-item", "Name": "Ball", "Price": 7 }""";
				var toy = new PathToy { Name = "Ball", Price = 7 };
				VerifyWrite<IPathPet>(toy, SelfListedConverters.IPathPet.Default, TOY);
				VerifyWrite<IPathItem>(toy, SelfListedConverters.IPathItem.Default, TOY);

				// each declared type reads its own discriminators, and the one that is written
				VerifyRead(SelfListedConverters.PathAnimal.Default, DOG, "PathDog " + DOG);
				VerifyRead(SelfListedConverters.IPathPet.Default, DOG, "PathDog " + DOG);
				VerifyRead(SelfListedConverters.IPathPet.Default, DOG.Replace("dog-base", "dog-pet"), "PathDog " + DOG);
				VerifyRead(SelfListedConverters.IPathItem.Default, TOY, "PathToy " + TOY);
				VerifyRead(SelfListedConverters.IPathPet.Default, TOY, "PathToy " + TOY);
				VerifyRead(SelfListedConverters.IPathPet.Default, TOY.Replace("toy-item", "toy-pet"), "PathToy " + TOY);
			}
		}

		[Test]
		public void Test_The_Highest_Base_Class_That_Lists_A_Type_Gives_Its_Discriminator()
		{
			const string LEAF = """{ "$type": "leaf-top", "Leaf": 1, "Top": 2 }""";
			var leaf = new TwiceLeaf { Leaf = 1, Top = 2 };
			using (Assert.EnterMultipleScope())
			{
				VerifyWrite<TwiceTop>(leaf, SelfListedConverters.TwiceTop.Default, LEAF);
				VerifyWrite<TwiceMid>(leaf, SelfListedConverters.TwiceMid.Default, LEAF);
				VerifyWrite(leaf, SelfListedConverters.TwiceLeaf.Default, LEAF);
				foreach (var value in new[] { "leaf-top", "leaf-mid", "leaf-own" })
				{
					VerifyRead(SelfListedConverters.TwiceTop.Default, LEAF.Replace("leaf-top", value), "TwiceLeaf " + LEAF);
					VerifyRead(SelfListedConverters.TwiceMid.Default, LEAF.Replace("leaf-top", value), "TwiceLeaf " + LEAF);
					VerifyRead(SelfListedConverters.TwiceLeaf.Default, LEAF.Replace("leaf-top", value), "TwiceLeaf " + LEAF);
				}
			}
		}

		[Test]
		public void Test_A_Derived_Type_Is_Read_When_The_Declared_Type_Does_Not_List_It()
		{
			using (Assert.EnterMultipleScope())
			{
				const string LOW = """{ "$type": "low", "Low": 1, "Top": 2 }""";
				VerifyWrite<PathTop>(new PathLow { Low = 1, Top = 2 }, SelfListedConverters.PathTop.Default, LOW);
				VerifyRead(SelfListedConverters.PathTop.Default, LOW, "PathLow " + LOW);
				VerifyRead(SelfListedConverters.PathMid.Default, LOW, "PathLow " + LOW);

				const string LEAF = """{ "$type": "leaf", "Leaf": 1, "Top": 2 }""";
				VerifyWrite<SkipMid>(new SkipLeaf { Leaf = 1, Top = 2 }, SelfListedConverters.SkipMid.Default, LEAF);
				VerifyRead(SelfListedConverters.SkipTop.Default, LEAF, "SkipLeaf " + LEAF);
				VerifyRead(SelfListedConverters.SkipMid.Default, LEAF, "SkipLeaf " + LEAF);
			}
		}

		[Test]
		public void Test_A_Type_That_Reads_Its_Own_Documents_Selects_The_Derived_Type()
		{
			using (Assert.EnterMultipleScope())
			{
				foreach (var json in new[] { """{ "$type": "dog", "Name": "Rex", "BarkLevel": 3 }""", """{ "Name": "Rex" }""" })
				{
					bool isDog = json.Contains("dog");
					foreach (var animal in new[] { CrystalJson.Deserialize<HookAnimal>(json), SelfListedConverters.HookAnimal.Default.Unpack(JsonValue.Parse(json), null), CrystalJson.Deserialize<HookAnimal>(json, null, SelfListedConverters.GetResolver()) })
					{
						Assert.That(animal.GetType(), Is.EqualTo(isDog ? typeof(HookDog) : typeof(HookAnimal)), json);
						Assert.That(animal.Name, Is.EqualTo("Rex"));
						Assert.That(animal.Via, Is.EqualTo("hook"));
						if (animal is HookDog dog) Assert.That(dog.BarkLevel, Is.EqualTo(3));
					}
				}
			}
		}

		[Test]
		public void Test_The_Definitions_Of_Listed_Types_Are_The_Same_In_Both_Serializers()
		{
			var resolver = SelfListedConverters.GetResolver();
			using (Assert.EnterMultipleScope())
			{
				foreach (var type in new[] { typeof(SelfAnimal), typeof(SelfDog), typeof(SelfAlone), typeof(SelfPlainTop), typeof(SelfPlainMid), typeof(SelfPlainLeaf), typeof(ListedAnimal), typeof(ListedDog), typeof(ListedPuppy), typeof(ListedShape), typeof(ListedCircle), typeof(IListedOwner), typeof(ListedUser), typeof(ListedTop), typeof(ListedMid), typeof(ListedLeaf), typeof(ListedMessage), typeof(ListedNote), typeof(PathAnimal), typeof(PathDog), typeof(PathToy), typeof(IPathPet), typeof(IPathItem), typeof(PathTop), typeof(PathMid), typeof(PathLow), typeof(TwiceTop), typeof(TwiceMid), typeof(TwiceLeaf), typeof(SkipTop), typeof(SkipMid), typeof(SkipLeaf), typeof(HookAnimal), typeof(ListedHolder) })
				{
					Assert.That(resolver.TryResolveTypeDefinition(type, out var generated), Is.True, type.Name);
					Assert.That(CrystalJson.DefaultResolver.TryResolveTypeDefinition(type, out var reflected), Is.True, type.Name);
					Assert.That(generated!.TypeDiscriminatorProperty?.Value, Is.EqualTo(reflected!.TypeDiscriminatorProperty?.Value), type.Name);
					Assert.That(generated.TypeDiscriminatorValue, Is.EqualTo(reflected.TypeDiscriminatorValue), type.Name);
					Assert.That(DescribeMap(generated), Is.EqualTo(DescribeMap(reflected)), type.Name);
				}
			}

			static string DescribeMap(CrystalJsonTypeDefinition definition)
				=> definition.DerivedTypeMap is null ? "none" : string.Join(", ", definition.DerivedTypeMap.Select(static kv => $"{kv.Key}:{kv.Value.Name}").OrderBy(static x => x, StringComparer.Ordinal));
		}

		[Test]
		public void Test_A_Derived_Type_That_Is_Missing_From_The_List_Is_Written_Without_A_Discriminator()
		{
			// System.Text.Json throws, and generated code has no converter for this type
			var bird = new ListedBird { Name = "Foo", Wings = 2 };
			var expected = JsonValue.Parse("""{ "Name": "Foo", "Wings": 2 }""");
			using (Assert.EnterMultipleScope())
			{
				Assert.That(JsonValue.Parse(CrystalJson.Serialize<ListedAnimal>(bird)), IsJson.EqualTo(expected));
				Assert.That(JsonValue.FromValue<ListedAnimal>(bird), IsJson.EqualTo(expected));
				Assert.That(JsonValue.FromValue(bird), IsJson.EqualTo(expected));
				Assert.That(CrystalJson.Deserialize<ListedBird>("""{ "$type": "dog", "Wings": 2 }""").Wings, Is.EqualTo(2));
				Assert.That(CrystalJson.Deserialize<ListedAnimal>("""{ "Name": "Foo", "Wings": 2 }"""), Is.TypeOf<ListedAnimal>());
			}
		}

		[Test]
		public void Test_A_Type_Without_A_Default_Constructor_Can_List_Itself()
		{
			using (Assert.EnterMultipleScope())
			{
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "$type": "message", "Text": "Foo" }""", """SelfMessage { "$type": "message", "Text": "Foo" }""");
				Assert.That(CrystalJson.Deserialize<SelfMessage>(CrystalJson.Serialize(new SelfMessage("Foo"))), Is.EqualTo(new SelfMessage("Foo")));
				Assert.That(SelfListedConverters.SelfMessage.Deserialize(SelfListedConverters.SelfMessage.ToJsonText(new SelfMessage("Foo"))), Is.EqualTo(new SelfMessage("Foo")));
				Assert.That(SelfListedConverters.SelfMessage.Unpack(SelfListedConverters.SelfMessage.Pack(new SelfMessage("Foo"))), Is.EqualTo(new SelfMessage("Foo")));
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "$type": "note", "Text": "Foo", "Author": "Bar" }""", """SelfNote { "$type": "note", "Author": "Bar", "Text": "Foo" }""");
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "Text": "Foo" }""", """SelfMessage { "$type": "message", "Text": "Foo" }""");
				VerifyRead(SelfListedConverters.SelfMessage.Default, """{ "$type": "nope", "Text": "Foo" }""", """SelfMessage { "$type": "message", "Text": "Foo" }""");

				// same rules without [JsonPolymorphic]
				VerifySameAsSystemTextJson(new ListedMessage("Foo"), SelfListedConverters.ListedMessage.Default, """{ "Text": "Foo" }""");
				VerifySameAsSystemTextJson<ListedMessage>(new ListedNote("Foo", "Bar"), SelfListedConverters.ListedMessage.Default, """{ "$type": "note", "Author": "Bar", "Text": "Foo" }""");
				VerifyRead(SelfListedConverters.ListedMessage.Default, """{ "Text": "Foo" }""", """ListedMessage { "Text": "Foo" }""");
				VerifyRead(SelfListedConverters.ListedMessage.Default, """{ "$type": "nope", "Text": "Foo" }""", """ListedMessage { "Text": "Foo" }""");
				VerifyRead(SelfListedConverters.ListedMessage.Default, """{ "$type": "note", "Text": "Foo", "Author": "Bar" }""", """ListedNote { "$type": "note", "Author": "Bar", "Text": "Foo" }""");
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

				VerifyWrite(new SelfTwice(), SelfListedConverters.SelfTwice.Default, """{ "$type": "a" }""");
				foreach (var json in new[] { """{ "$type": "a" }""", """{ "$type": 1 }""", "{ }" })
				{
					VerifyRead(SelfListedConverters.SelfTwice.Default, json, """SelfTwice { "$type": "a" }""");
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
				foreach (var value in new[] { new MutualBase(), new MutualDerived() })
				{
					Assert.That(CrystalJson.Serialize<MutualBase>(value, CrystalJsonSettings.JsonCompact), Is.EqualTo("{}"));
					Assert.That(JsonValue.FromValue<MutualBase>(value), IsJson.EqualTo(JsonObject.ReadOnly.Empty));
				}
			}
		}

	}

}
