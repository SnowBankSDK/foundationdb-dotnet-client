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

namespace SnowBank.Data.Json
{
	using System.Collections;
	using System.Collections.Immutable;
	using System.ComponentModel;
	using System.Numerics;
	using SnowBank.Data.Tuples;
	using SnowBank.Runtime;

	/// <summary>Facts about a case of a union that are not visible on its <see cref="Type"/></summary>
	[Flags]
	[EditorBrowsable(EditorBrowsableState.Never)]
	public enum JsonUnionCaseFlags
	{
		/// <summary>The type of the case gives the kind of JSON value</summary>
		None = 0,

		/// <summary>The type has its own read method or converter, so its document can be any kind of JSON value</summary>
		ReadsItself = 1 << 0,

		/// <summary>The type is a dictionary, which is written as a JSON object</summary>
		Dictionary = 1 << 1,
	}

	/// <summary>Case of a union, used by <see cref="JsonUnionCaseSelector"/></summary>
	/// <remarks>This type is called by generated code, and is not intended to be used directly.</remarks>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public readonly struct JsonUnionCase
	{

		/// <summary>Describes a case of a union</summary>
		/// <param name="type">Type of the case</param>
		/// <param name="flags">Facts that are not visible on the type</param>
		/// <param name="definition">Returns the definition of the type, for a class or an interface that can have a type discriminator</param>
		public JsonUnionCase(Type type, JsonUnionCaseFlags flags = JsonUnionCaseFlags.None, Func<CrystalJsonTypeDefinition?>? definition = null)
		{
			Contract.NotNull(type);

			this.Type = type;
			this.Flags = flags;
			this.Definition = definition;
		}

		/// <summary>Type of the case</summary>
		public Type Type { get; }

		/// <summary>Facts that are not visible on the type</summary>
		public JsonUnionCaseFlags Flags { get; }

		/// <summary>Returns the definition of the type</summary>
		public Func<CrystalJsonTypeDefinition?>? Definition { get; }

	}

	/// <summary>Selects the case of a union that matches a JSON value</summary>
	/// <remarks>
	/// <para>The document of a union is the value of the active case, without an envelope. The discriminator of a JSON object selects the case first, then the kind of JSON value (string, number, boolean, object, array).</para>
	/// <para>An exception is thrown when several cases match, or none: the value is never dropped.</para>
	/// <para>This type is called by the runtime serializer and by generated code, and is not intended to be used directly.</para>
	/// </remarks>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public sealed class JsonUnionCaseSelector
	{

		[Flags]
		private enum Kinds
		{
			None = 0,
			String = 1 << 0,
			Number = 1 << 1,
			Boolean = 1 << 2,
			Object = 1 << 3,
			Array = 1 << 4,
			Any = String | Number | Boolean | Object | Array,
		}

		/// <summary>Creates the selector of a union</summary>
		/// <param name="unionType">Type of the union</param>
		/// <param name="cases">Cases of the union</param>
		public JsonUnionCaseSelector(Type unionType, params JsonUnionCase[] cases)
		{
			Contract.NotNull(unionType);
			Contract.NotNull(cases);

			this.UnionType = unionType;
			this.Cases = cases;
			this.CaseKinds = Array.ConvertAll(cases, static (c) => GetKinds(c.Type, c.Flags));
		}

		private Type UnionType { get; }

		private JsonUnionCase[] Cases { get; }

		/// <summary>Kinds of JSON value that can hold each case</summary>
		private Kinds[] CaseKinds { get; }

		/// <summary>Returns the index of the case that matches a JSON value</summary>
		/// <param name="value">Document of the union</param>
		/// <returns>Index of the case, or <c>-1</c> if the document is null or missing (the union is empty)</returns>
		/// <exception cref="JsonBindingException">If no case matches, or if several cases match.</exception>
		[Pure]
		public int Select(JsonValue? value)
		{
			if (value.IsNullOrMissing()) return -1;

			if (value is JsonObject obj && TrySelectByDiscriminator(obj, out int index))
			{
				return index;
			}

			var kind = value.Type switch
			{
				JsonType.String or JsonType.DateTime => Kinds.String,
				JsonType.Number => Kinds.Number,
				JsonType.Boolean => Kinds.Boolean,
				JsonType.Object => Kinds.Object,
				JsonType.Array => Kinds.Array,
				_ => Kinds.None,
			};

			index = -1;
			var kinds = this.CaseKinds;
			for (int i = 0; i < kinds.Length; i++)
			{
				if ((kinds[i] & kind) == 0) continue;
				if (index >= 0) throw FailAmbiguous(value, kind);
				index = i;
			}
			if (index < 0 && kind == Kinds.Array)
			{ // some services write binary data as an array of numbers
				index = Array.FindIndex(this.Cases, static (c) => c.Type == typeof(byte[]));
			}
			return index >= 0 ? index : throw FailNoCase(value, kind);
		}

		private bool TrySelectByDiscriminator(JsonObject obj, out int index)
		{
			index = -1;
			Type? selected = null;
			for (int i = 0; i < this.Cases.Length; i++)
			{
				var type = GetTypeFromDiscriminator(this.Cases[i], obj);
				if (type is null) continue;

				if (selected is null)
				{
					index = i;
					selected = type;
				}
				else if (selected != type)
				{ // two cases use the same discriminator for different types
					throw FailAmbiguous(obj, Kinds.Object);
				}
				else if (this.Cases[i].Type == type)
				{ // ex: in (Animal, Dog), both cases can hold a Dog
					index = i;
				}
			}
			return index >= 0;
		}

		/// <summary>Returns the type that the discriminator of the document selects when a case is the declared type, or <see langword="null"/></summary>
		private static Type? GetTypeFromDiscriminator(in JsonUnionCase candidate, JsonObject obj)
		{
			var definition = candidate.Definition?.Invoke();
			if (definition?.TypeDiscriminatorProperty is not { } property) return null;

			var discriminator = obj[property.Value];
			if (discriminator is not (JsonString or JsonNumber)) return null;

			if (definition.DerivedTypeMap is not null && definition.DerivedTypeMap.TryGetValue(discriminator, out var derived) && candidate.Type.IsAssignableFrom(derived))
			{
				return derived;
			}
			return definition.TypeDiscriminatorValue is { } value && JsonValueComparer.Default.Equals(value, discriminator) ? candidate.Type : null;
		}

		/// <summary>Returns the kinds of JSON value that CrystalJson or System.Text.Json can write for a type</summary>
		private static Kinds GetKinds(Type type, JsonUnionCaseFlags flags)
		{
			type = Nullable.GetUnderlyingType(type) ?? type;

			if (type == typeof(string)) return Kinds.String;
			if (type == typeof(bool)) return Kinds.Boolean;
			if (type == typeof(char)) return Kinds.String;
			if (type.IsPrimitive) return Kinds.Number;

			if (typeof(JsonValue).IsAssignableFrom(type))
			{
				return type == typeof(JsonObject) ? Kinds.Object
					: type == typeof(JsonArray) ? Kinds.Array
					: type == typeof(JsonString) || type == typeof(JsonDateTime) ? Kinds.String
					: type == typeof(JsonNumber) ? Kinds.Number
					: type == typeof(JsonBoolean) ? Kinds.Boolean
					: Kinds.Any;
			}
			if (type == typeof(object)) return Kinds.Any;

			if ((flags & JsonUnionCaseFlags.ReadsItself) != 0) return Kinds.Any;
			if (type.IsEnum) return Kinds.String | Kinds.Number; // the settings select the name or the number

			if (NumberTypes.Contains(type)) return Kinds.Number;
			if (StringTypes.Contains(type)) return Kinds.String;
			if (type == typeof(TimeSpan) || type == typeof(TimeOnly) || type == typeof(NodaTime.Duration)) return Kinds.Number | Kinds.String; // number of seconds, or text
			if (typeof(NodaTime.DateTimeZone).IsAssignableFrom(type)
			 || typeof(System.Net.IPAddress).IsAssignableFrom(type)
			 || typeof(Type).IsAssignableFrom(type)
			 || typeof(System.Xml.XmlNode).IsAssignableFrom(type))
			{
				return Kinds.String;
			}

			if ((flags & JsonUnionCaseFlags.Dictionary) != 0 || typeof(IDictionary).IsAssignableFrom(type)) return Kinds.Object;

			if (type.IsValueType && IsTuple(type)) return Kinds.Array;
			if (typeof(IVarTuple).IsAssignableFrom(type)) return Kinds.Array;
			if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)) return Kinds.Array | Kinds.Object;

			if (typeof(IEnumerable).IsAssignableFrom(type))
			{ // an interface can hold a byte[], which is written as Base64
				return type.IsInterface && type.IsAssignableFrom(typeof(byte[])) ? Kinds.Array | Kinds.String : Kinds.Array;
			}

			return Kinds.Object;
		}

		private static bool IsTuple(Type type)
#if NETSTANDARD2_0
			=> RuntimeITuple.IsTuple(type); // the interface is not visible at compile time
#else
			=> typeof(System.Runtime.CompilerServices.ITuple).IsAssignableFrom(type);
#endif

		/// <summary>Types written as a JSON number, that are not primitive types</summary>
		private static readonly HashSet<Type> NumberTypes =
		[
			typeof(decimal), typeof(BigInteger), typeof(Uuid48),
#if NET5_0_OR_GREATER
			typeof(Half),
#endif
#if NET8_0_OR_GREATER
			typeof(Int128), typeof(UInt128),
#endif
		];

		/// <summary>Types written as a JSON string, that would pass for an object or an array</summary>
		private static readonly HashSet<Type> StringTypes =
		[
			typeof(Guid), typeof(Uuid128), typeof(Uuid96), typeof(Uuid80), typeof(Uuid64), typeof(VersionStamp),
			typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly),
			typeof(NodaTime.Instant), typeof(NodaTime.LocalDate), typeof(NodaTime.LocalTime), typeof(NodaTime.LocalDateTime),
			typeof(NodaTime.ZonedDateTime), typeof(NodaTime.OffsetDateTime), typeof(NodaTime.Offset),
			typeof(Uri), typeof(Version), typeof(System.Text.StringBuilder), typeof(System.Drawing.Color),
			typeof(byte[]), typeof(Slice), typeof(ArraySegment<byte>), typeof(ImmutableArray<byte>),
		];

		private string GetCaseNames(Kinds kind)
			=> string.Join(", ", this.Cases.Where((_, i) => (this.CaseKinds[i] & kind) != 0).Select(static c => $"'{c.Type.GetFriendlyName()}'"));

		private JsonBindingException FailAmbiguous(JsonValue value, Kinds kind)
			=> new($"Cannot select a case of union '{this.UnionType.GetFriendlyName()}' because a JSON {value.Type} matches several of them: {GetCaseNames(kind)}."
				+ (kind == Kinds.Object ? " Add a distinct [JsonDerivedType(typeof(T), \"...\")] attribute to each of these classes, so that the document has a type discriminator (\"$type\")." : ""), value);

		private JsonBindingException FailNoCase(JsonValue value, Kinds kind)
			=> new($"Cannot bind a JSON {value.Type} to union '{this.UnionType.GetFriendlyName()}' because it matches none of its cases: {GetCaseNames(Kinds.Any)}.", value);

	}

}
