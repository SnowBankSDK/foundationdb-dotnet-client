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
	using System.Runtime.Serialization;
	using SnowBank.Data;
	using SnowBank.Data.Xml;

	/// <summary>Names that differ only by characters that a C# identifier cannot have, in the general format</summary>
	public sealed class XmlSimilarNames
	{
		[XmlProperty("a-b")]
		public string? Dash { get; set; }

		[XmlProperty("a.b")]
		public string? Dot { get; set; }

		[XmlProperty("a_b")]
		public string? Underscore { get; set; }

		[XmlProperty("aéb")]
		public string? Accent { get; set; }
	}

	/// <summary>The same names in the DataContract format</summary>
	[DataContract(Namespace = "")]
	public sealed class XmlSimilarContractNames
	{
		[DataMember(Name = "a-b", Order = 1)]
		public string? Dash { get; set; }

		[DataMember(Name = "a.b", Order = 2)]
		public string? Dot { get; set; }

		[DataMember(Name = "a_b", Order = 3)]
		public string? Underscore { get; set; }

		[DataMember(Name = "aéb", Order = 4)]
		public string? Accent { get; set; }
	}

	/// <summary>Type that can have a subclass, and declares none</summary>
	[DataContract(Namespace = "")]
	public class XmlOpenType
	{
		[DataMember]
		public string? Name { get; set; }
	}

	[DataContract(Namespace = "")]
	public sealed class XmlUnknownSubclass : XmlOpenType
	{
		[DataMember]
		public string? Extra { get; set; }
	}

	/// <summary>Member that can contain a value of any type</summary>
	[DataContract(Namespace = "")]
	public sealed class XmlAnyValue
	{
		[DataMember]
		public object? Value { get; set; }
	}

	/// <summary>Dictionary in each format that supports keys with special characters</summary>
	public sealed class XmlSpecialKeys
	{
		[XmlProperty(DictionaryFormat = CrystalXmlDictionaryFormat.KeyValueElements)]
		public Dictionary<string, string>? Elements { get; set; }

		[XmlProperty(DictionaryFormat = CrystalXmlDictionaryFormat.KeyAttribute)]
		public Dictionary<string, string>? KeyAttributes { get; set; }

		[XmlProperty(DictionaryFormat = CrystalXmlDictionaryFormat.KeyValueAttributes)]
		public Dictionary<string, string>? Attributes { get; set; }
	}

	[CrystalConverter]
	[CrystalXmlOutput]
	[CrystalSerializable(typeof(XmlSpecialKeys))]
	[CrystalSerializable(typeof(XmlSimilarNames))]
	[CrystalSerializable(typeof(XmlOpenType))]
	public static partial class XmlShapeGeneralSerializers;

	[CrystalConverter]
	[CrystalXmlOutput(CrystalXmlSerializerDefaults.DataContractCompat)]
	[CrystalSerializable(typeof(XmlSimilarContractNames))]
	[CrystalSerializable(typeof(XmlAnyValue))]
	[CrystalSerializable(typeof(XmlOpenType))]
	public static partial class XmlShapeCompatSerializers;

	/// <summary>Shapes that need a specific case in the generated XML writers of both formats</summary>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-XML")]
	public sealed class GeneratedXmlShapeFacts : SimpleTest
	{

		[Test]
		public void Test_Names_That_Map_To_The_Same_Identifier_Are_Distinct_In_The_Output()
		{
			const string CONTENT = "<a-b>1</a-b><a.b>2</a.b><a_b>3</a_b><aéb>4</aéb>";

			var general = XmlShapeGeneralSerializers.XmlSimilarNames.ToXmlText(new XmlSimilarNames() { Dash = "1", Dot = "2", Underscore = "3", Accent = "4" });
			Log(general);
			Assert.That(general, Does.Contain(CONTENT));

			var compat = XmlShapeCompatSerializers.XmlSimilarContractNames.ToXmlText(new XmlSimilarContractNames() { Dash = "1", Dot = "2", Underscore = "3", Accent = "4" });
			Log(compat);
			Assert.That(compat, Does.Contain(CONTENT));
		}

		[Test]
		public void Test_Values_In_An_Object_Member_Are_Escaped()
		{
			object[] values = [ "a<b&c", new Uri("http://localhost/?a=1&b=2"), 'x', 123, true, 1.5, new byte[] { 1, 2, 3 }, Array.Empty<byte>(), Guid.Empty ];
			using (Assert.EnterMultipleScope())
			{
				foreach (var value in values)
				{
					var instance = new XmlAnyValue() { Value = value };
					using var stream = new System.IO.MemoryStream();
					new DataContractSerializer(typeof(XmlAnyValue)).WriteObject(stream, instance);
					var expected = System.Xml.Linq.XElement.Parse(System.Text.Encoding.UTF8.GetString(stream.ToArray()));

					var xml = XmlShapeCompatSerializers.XmlAnyValue.ToXmlText(instance);
					Log($"{value.GetType().Name}: {xml}");
					var actual = System.Xml.Linq.XDocument.Parse(xml).Root!;
					Assert.That(actual.Value, Is.EqualTo(expected.Value), $"{value.GetType().Name}");
					Assert.That(actual.Name, Is.EqualTo(expected.Name));
				}
			}
		}

		[Test]
		public void Test_Keys_And_Values_Of_A_Dictionary_Are_Escaped()
		{
			const string KEY = "k<1>&\"2\"";
			const string VALUE = "v<3>&\"4\"";
			var xml = XmlShapeGeneralSerializers.XmlSpecialKeys.ToXmlText(new XmlSpecialKeys() { Elements = new() { [KEY] = VALUE }, KeyAttributes = new() { [KEY] = VALUE }, Attributes = new() { [KEY] = VALUE } });
			Log(xml);

			var root = System.Xml.Linq.XDocument.Parse(xml).Root!;
			using (Assert.EnterMultipleScope())
			{
				foreach (var name in new[] { "Elements", "KeyAttributes", "Attributes" })
				{
					var member = root.Element(name)!;
					var texts = member.Descendants().SelectMany(static e => e.Attributes().Select(static a => a.Value).Concat(e.Nodes().OfType<System.Xml.Linq.XText>().Select(static t => t.Value)));
					Assert.That(texts, Is.EquivalentTo([ KEY, VALUE ]), name);
				}
			}
		}

		[Test]
		public void Test_An_Instance_Of_An_Unknown_Subclass_Throws()
		{
			// the members of the subclass are not known, and an output without them would be incomplete
			var value = new XmlUnknownSubclass() { Name = "foo", Extra = "bar" };
			using (Assert.EnterMultipleScope())
			{
				Assert.That(() => XmlShapeGeneralSerializers.XmlOpenType.ToXmlText(value), Throws.InstanceOf<CrystalXmlUnknownTypeException>());
				Assert.That(() => XmlShapeCompatSerializers.XmlOpenType.ToXmlText(value), Throws.InstanceOf<CrystalXmlUnknownTypeException>());
				Assert.That(XmlShapeGeneralSerializers.XmlOpenType.ToXmlText(new XmlOpenType() { Name = "foo" }), Does.Contain("<Name>foo</Name>"));
				Assert.That(XmlShapeCompatSerializers.XmlOpenType.ToXmlText(new XmlOpenType() { Name = "foo" }), Does.Contain("<Name>foo</Name>"));
			}
		}

	}

}
