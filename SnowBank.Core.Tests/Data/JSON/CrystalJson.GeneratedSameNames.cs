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

namespace SnowBank.Data.Json.Tests.SameNameA
{
	public sealed record Part
	{
		public int Size { get; init; }
	}
}

namespace SnowBank.Data.Json.Tests.SameNameB
{
	public sealed record Part
	{
		public string? Label { get; init; }
	}
}

namespace SnowBank.Data.Json.Tests
{

	public sealed record GenSameNameRoot
	{
		public SameNameA.Part? First { get; init; }

		public SameNameB.Part? Second { get; init; }
	}

	[CrystalJsonConverter]
	[CrystalSerializable(typeof(SameNameA.Part))]
	[CrystalSerializable(typeof(SameNameB.Part))]
	[CrystalSerializable(typeof(GenSameNameRoot))]
	public static partial class GenSameNameConverters { }

	/// <summary>Two registered types with the same name in two namespaces each have a generated converter</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	[SetInvariantCulture]
	public sealed class CrystalJsonGeneratedSameNameFacts : SimpleTest
	{

		[Test]
		public void Test_Each_Type_Is_Written_And_Read_By_Its_Own_Converter()
		{
			var root = new GenSameNameRoot { First = new() { Size = 7 }, Second = new() { Label = "seven" } };

			var json = GenSameNameConverters.GenSameNameRoot.ToJsonText(root, CrystalJsonSettings.JsonCompact);
			Log(json);
			Assert.That(json, Is.EqualTo("""{"First":{"Size":7},"Second":{"Label":"seven"}}"""));

			var decoded = GenSameNameConverters.GenSameNameRoot.Unpack(JsonValue.Parse(json));
			Assert.That(decoded, Is.EqualTo(root));

			Assert.That(GenSameNameConverters.Part.ToJsonText(root.First, CrystalJsonSettings.JsonCompact), Is.EqualTo("""{"Size":7}"""));
			Assert.That(GenSameNameConverters.SnowBank_Data_Json_Tests_SameNameB_Part.ToJsonText(root.Second, CrystalJsonSettings.JsonCompact), Is.EqualTo("""{"Label":"seven"}"""));
		}

	}

}
