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

namespace SnowBank.Data.Json
{

	/// <summary>Attribute that controls how a field or property is serialized into JSON</summary>
	[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
	[PublicAPI]
	public sealed class JsonPropertyAttribute : Attribute
	{

		/// <summary>Configure how this field or property is serialized into JSON</summary>
		public JsonPropertyAttribute()
		{ }

		/// <summary>Configure how this field or property is serialized into JSON</summary>
		public JsonPropertyAttribute(string propertyName)
		{
			this.PropertyName = propertyName;
		}

		/// <summary>Name of the property</summary>
		/// <remarks>If not specified, will use the exact name of the field or property</remarks>
		public string? PropertyName { get; set; }

		/// <summary>Default value for this property</summary>
		/// <remarks>
		/// <para>If not specified, will use the default value for the member type (null, false, 0, ...)</para>
		/// <para>A missing field and an explicit <c>null</c> are both read as this value, for nullable and non-nullable types.</para>
		/// <para>A <c>null</c> in a member of a nullable type is omitted with the default settings, like in any other member. It reads back as this value.</para>
		/// <para>The value is converted once to the type of the member, in the same way as the equivalent JSON value: a string for an enum, a date or a <see cref="Guid"/>, a number of seconds for a <see cref="TimeSpan"/>, an array for a collection. Each object gets its own copy of a collection. A value that cannot be converted is reported when the type is first used, or by the source generator (<c>CJSON0032</c>).</para>
		/// <para>A number or a character is converted into another type of number like a C# cast: <c>2.7</c> is 2 in an <see cref="int"/>, with a warning of the source generator (<c>CJSON0033</c>). A type with a conversion operator for the value also uses it: <c>"abc"</c> for a type with an implicit conversion from <see cref="string"/>.</para>
		/// </remarks>
		public object? DefaultValue { get; set; }

		/// <summary>Defines if this field should be always serialized as strings (true), as integers (false), or according to the runtime json settings (null)</summary>
		public JsonEnumFormat EnumFormat { get; set; }

		/// <summary>Defines if this numeric field is serialized as a number (the default) or as a string literal</summary>
		/// <remarks>Reading always accepts both forms, whatever this setting says. The string form protects 64-bit values from the precision loss of JavaScript consumers.</remarks>
		public JsonNumberFormat NumberFormat { get; set; }

	}

	/// <summary>Specifies how enums are serialized into JSON</summary>
	public enum JsonEnumFormat
	{

		/// <summary>Inherits the settings from the parent context</summary>
		Inherits = 0,

		/// <summary>Serialize enums as numbers</summary>
		Number,

		/// <summary>Serialize enums as string literals</summary>
		String
	}

	/// <summary>Specifies how numeric members are serialized into JSON</summary>
	public enum JsonNumberFormat
	{

		/// <summary>Inherits the settings from the parent context</summary>
		Inherits = 0,

		/// <summary>Serialize numbers as numbers (the default)</summary>
		Number,

		/// <summary>Serialize numbers as string literals</summary>
		String
	}

}
