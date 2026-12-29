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
	using System.Collections.Immutable;
	using System.Collections;
	using System.Linq.Expressions;
	using System.Reflection;
	using SnowBank.Collections.Caching;
	using SnowBank.Data.Tuples;
	using System.Diagnostics.CodeAnalysis;
	using SnowBank.Runtime;

	public sealed class CrystalJsonDomWriter
	{
		//SAME AS FROM JSONWRITER
		private readonly CrystalJsonSettings m_settings;
		private readonly ICrystalJsonTypeResolver m_resolver;

		//REVIEW: => convert these to bit flags?
		private readonly bool m_readOnly;
		private readonly bool m_discardDefaults;
		private readonly bool m_discardNulls;
		private readonly bool m_discardClass;
		private readonly bool m_markVisited;
		private readonly bool m_camelCase;
		private readonly bool m_enumAsString; //REVIEW: implement!
		private readonly bool m_enumCamelCased; //REVIEW: implement!
		//END
		private readonly IEqualityComparer<string> m_keyComparer;

		internal struct VisitingContext
		{
			public int ObjectGraphDepth;
			public object[]? VisitedObjectsBuffer;
			public int VisitedObjectsCursor;

			public bool Enter(object value)
			{
				var buf = this.VisitedObjectsBuffer;
				int pos = this.VisitedObjectsCursor;
				if (pos >= MaximumObjectGraphDepth) return false;

				// check object is not already contained
				if (pos != 0)
				{
					foreach(var obj in buf.AsSpan(0, pos))
					{
						if (ReferenceEquals(obj, value)) return false;
					}
				}

				// resize if needed
				if ((buf?.Length ?? 0) <= pos)
				{
					Array.Resize(ref buf, Math.Max(pos * 2, 4));
					this.VisitedObjectsBuffer = buf;
				}

				buf![pos] = value;
				this.VisitedObjectsCursor = pos + 1;
				return true;
			}

			public bool Leave(object value)
			{
				int pos = this.VisitedObjectsCursor - 1;
				var buf = this.VisitedObjectsBuffer;
				if (pos < 0) throw new InvalidOperationException("Visited object stack is empty!");

				// check last item matches the expected value
				if (!ReferenceEquals(buf![pos], value)) return false;

				buf[pos] = null!;
				this.VisitedObjectsCursor = pos;
				return true;
			}

		}

		#region Constructors...

		public CrystalJsonDomWriter()
			: this(null, null)
		{ }

		public CrystalJsonDomWriter(CrystalJsonSettings? settings, ICrystalJsonTypeResolver? resolver)
		{
			m_settings = settings ?? CrystalJsonSettings.Json;
			m_resolver = resolver ?? CrystalJson.DefaultResolver;

			m_readOnly = m_settings.ReadOnly;
			m_discardDefaults = m_settings.HideDefaultValues;
			m_discardNulls = m_discardDefaults || !m_settings.ShowNullMembers;
			m_discardClass = m_settings.HideClassId;
			m_camelCase = m_settings.UseCamelCasingForNames;
			m_enumAsString = m_settings.EnumsAsString;
			m_enumCamelCased = m_settings.UseCamelCasingForEnums;
			m_markVisited = !m_settings.DoNotTrackVisitedObjects;

			m_keyComparer = m_settings.IgnoreCaseForNames ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
		}

		/// <summary>JSON DOM writer, with default settings</summary>
		public static readonly CrystalJsonDomWriter Default = new(CrystalJsonSettings.Json, CrystalJson.DefaultResolver);

		/// <summary>JSON DOM writer, with default settings, that produces read-only values</summary>
		public static readonly CrystalJsonDomWriter DefaultReadOnly = new(CrystalJsonSettings.JsonReadOnly, CrystalJson.DefaultResolver);

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static CrystalJsonDomWriter Create(CrystalJsonSettings? settings, ICrystalJsonTypeResolver? resolver)
		{
			return AreDefaultSettings(settings, resolver) ? Default : new CrystalJsonDomWriter(settings, resolver);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static CrystalJsonDomWriter CreateReadOnly(CrystalJsonSettings? settings, ICrystalJsonTypeResolver? resolver)
		{
			return AreDefaultSettings(settings, resolver) ? DefaultReadOnly : new CrystalJsonDomWriter(settings?.AsReadOnly() ?? CrystalJsonSettings.JsonReadOnly, resolver);
		}

		public static bool AreDefaultSettings(CrystalJsonSettings? settings, ICrystalJsonTypeResolver? resolver)
		{
			// Not if there is a custom resolver...
			if (resolver != null && resolver != CrystalJson.DefaultResolver) return false;

			// The layout options (compact, indented, ...) have no impact in DOM mode!
			return (settings?.Flags ?? 0 & ~CrystalJsonSettings.OptionFlags.Layout_Mask) == 0;
		}

		#endregion

		#region Public Properties...

		public CrystalJsonSettings Settings => m_settings;

		public ICrystalJsonTypeResolver Resolver => m_resolver;

		#endregion

		#region Public Methods...

		public JsonValue ParseObject<T>(T value)
		{
			return ParseObject(value, typeof(T));
		}

		/// <summary>Converts an CLR instance into the corresponding <see cref="JsonValue"/></summary>
		/// <param name="value">Instance to convert (primitive, value type or reference type) </param>
		/// <param name="declaredType">Type of the instance, as declared in its parent (ex: Property/Field in a parent class, record or struct. Element type in a collection or array, ...). It can be different from <paramref name="runtimeType"/> (interface, abstract class  ...). If unknown, use <c>typeof(object)</c>, or specify the same value as <paramref name="runtimeType"/> if the value could not be of any other type.</param>
		/// <param name="runtimeType">If specified, the actual runtime type of the instance. If <c>null</c>, <see cref="object.GetType"/> will be called on <paramref name="value"/>.</param>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public JsonValue ParseObject(object? value, Type declaredType, Type? runtimeType = null)
		{
			var context = default(VisitingContext);
			return ParseObjectInternal(ref context, value, declaredType, runtimeType);
		}

		internal JsonValue ParseObjectInternal(ref VisitingContext context, object? value, Type declaredType, Type? runtimeType)
		{
			Contract.Debug.Requires(declaredType != null);

			if (value == null)
			{
				return JsonNull.Null;
			}

			if (value is string s)
			{
				return JsonString.Return(s);
			}

			// already a JSON DOM element ?
			JsonValue? result;
			if ((result = value as JsonValue) != null)
			{
				return result;
			}

			runtimeType ??= value.GetType();

			// a .NET 11 union packs its active case value untagged (no envelope, no "$type"), matching System.Text.Json
			if (CrystalJson.IsReflectionSupported && runtimeType.IsValueType && CrystalJsonTypeResolver.IsUnionType(runtimeType))
			{
				if (CrystalJsonTypeResolver.GetAttributeConverter(runtimeType) is { } unionConverter)
				{
					return unionConverter.PackBoxed(value, m_settings, m_resolver);
				}

				if (TryPackUnion(ref context, value, runtimeType, out result))
				{
					return result;
				}
			}

			if (runtimeType.IsPrimitive)
			{ // int, bool, char, float, ...
				if (TryConvertPrimitiveObject(value, runtimeType, out result))
				{
					return result;
				}
			}
			else if (runtimeType.IsValueType)
			{ // struct, datetime, guids, ...
				if (CrystalJson.IsReflectionSupported && TryConvertValueTypeObject(ref context, value, runtimeType, out result))
				{
					return result;
				}
			}
			else if (runtimeType.IsArray)
			{ // T[]
				if (runtimeType.GetArrayRank() != 1)
				{ // multi-dimensional arrays (T[,]) have no JSON representation (same rule as System.Text.Json): reject
				  // instead of silently flattening the shape; jagged arrays (T[][]) are fine
					throw new JsonSerializationException($"Cannot serialize multi-dimensional array of type '{runtimeType.GetFriendlyName()}': arrays with more than one dimension have no JSON representation, convert to a jagged array (T[][]) instead.");
				}
				if (value is byte[] bytes && runtimeType == typeof(byte[]))
				{ // Base64 text, or an array of numbers when DataContractValues is set, same as in the text writer
					return m_settings.DataContractValues ? Complete(CrystalJsonDataContract.PackBytes(bytes)) : JsonString.Return(bytes);
				}
				if (CrystalJson.IsReflectionSupported && TryConvertListObject(ref context, (IList) value, runtimeType, out result))
				{
					return result;
				}
			}

			// a converter declared on the type itself wins over its interfaces and over the collection formats, same as in the text writer
			if (CrystalJson.IsReflectionSupported && !runtimeType.IsArray && CrystalJsonTypeResolver.GetAttributeConverter(runtimeType) is { } typeConverter)
			{
				return typeConverter.PackBoxed(value, m_settings, m_resolver);
			}

			if (value is IJsonPackable packable)
			{ // the object knows how to do it by itself...
				return packable.JsonPack(m_settings, m_resolver);
			}

			if (value is IDictionary<string, object?> dict)
			{ // matches Dictionary<string, object> as well as ExpandoObject
				if (CrystalJson.IsReflectionSupported && TryConvertDictionaryObject(ref context, dict, runtimeType, out result))
				{
					return result;
				}
			}

			if (m_settings.DataContractValues && !declaredType.IsInterface && value is IEnumerable collection && CrystalJsonDataContract.GetFieldForm(runtimeType) is not CrystalJsonDataContract.FieldForm.None and var form)
			{ // '{ "_array": [ .. ], "_size": .. }'
				if (CrystalJson.IsReflectionSupported && TryConvertEnumerableObject(ref context, collection, runtimeType, out result))
				{
					return Complete(CrystalJsonDataContract.PackFields(form, result));
				}
			}

			if (value is System.Collections.Specialized.NameObjectCollectionBase)
			{ // NameValueCollection and friends enumerate their KEYS only: converting through IEnumerable would silently drop every value
				throw new JsonSerializationException($"Cannot serialize name/value collection of type '{runtimeType.GetFriendlyName()}': enumerating it drops the values, convert it to a Dictionary<string, string[]> first.");
			}

			if (value is IEnumerable enmr)
			{
				if (value is IDictionary idict)
				{ // => { K: V }
					if (CrystalJson.IsReflectionSupported && TryConvertDictionaryObject(ref context, idict, runtimeType, out result))
					{
						return result;
					}
				}

				if (CrystalJson.IsReflectionSupported && CrystalJsonVisitor.GetDictionaryEntriesReader(runtimeType) is { } entriesReader)
				{ // => { K: V }, for a type that only implements the generic interfaces
					return ConvertDictionaryEntries(ref context, value, entriesReader);
				}

				if (value is IList ilist)
				{ // => [ x, y, ... ]
					if (CrystalJson.IsReflectionSupported && TryConvertListObject(ref context, ilist, runtimeType, out result))
					{
						return result;
					}
				}

				if (value is IVarTuple tuple)
				{
					return PackTupleItems(ref context, tuple, tuple.Count, static (t, i) => ((IVarTuple) t)[i]);
				}

				if (CrystalJson.IsReflectionSupported && TryConvertEnumerableObject(ref context, enmr, runtimeType, out result))
				{ // => [ x, y, ...]
					return result;
				}
			}

			if (runtimeType.IsClass)
			{
				switch (value)
				{
					case System.Text.StringBuilder sb:
					{
						return JsonString.Return(sb);
					}
					case System.Net.IPAddress ip:
					{
						return JsonString.Return(ip);
					}
					case DBNull:
					{
						return JsonNull.Null;
					}
					case NodaTime.DateTimeZone dtz:
					{
						return JsonString.Return(dtz);
					}
					case System.Version v:
					{
						return m_settings.DataContractValues ? Complete(CrystalJsonDataContract.PackVersion(v)) : JsonString.Return(v);
					}
					case System.Uri uri:
					{
						return JsonString.Return(uri);
					}
					case System.Type tp:
					{
						return JsonString.Return(tp);
					}
					case Task:
					{
						throw JsonSerializationException.CannotPackTaskLikeType(runtimeType);
					}
				}
			}
			else
			{
#if !NETSTANDARD2_0
				// System.Runtime.CompilerServices.ITuple is not visible to netstandard2.0
				if (value is System.Runtime.CompilerServices.ITuple tuple)
				{
					return PackTupleItems(ref context, tuple, tuple.Length, static (t, i) => ((System.Runtime.CompilerServices.ITuple) t)[i]);
				}
#else
				// ITuple is not visible to the netstandard2.0 compiler, but the runtime usually carries it: probe dynamically
				if (RuntimeITuple.IsInstance(value))
				{
					return PackTupleItems(ref context, value, RuntimeITuple.GetLength(value), RuntimeITuple.GetItem);
				}
#endif
				//TODO: detect ValueTask and ValueTask<T> ?
			}


			if (CrystalJson.IsReflectionSupported && CrystalJsonTypeResolver.Combine(m_resolver).TryPackCustomType(in context, value, runtimeType, m_settings, out result))
			{ // the custom resolver has a converter for this type
				return result;
			}

			if (m_settings.DataContractValues && CrystalJsonDataContract.IsTupleClass(runtimeType))
			{ // '{ "m_Item1": .., "m_Item2": .. }'
				return Complete(CrystalJsonDataContract.PackTuple(this, ref context, value));
			}

			if (CrystalJson.IsReflectionSupported && TryConvertFromTypeDefinition(ref context, value, declaredType, runtimeType, out result))
			{
				return result;
			}

#if DEPRECATED
			if (TryPackViaDuckTyping(value, declaredType, runtimeType, out result))
			{
				return result;
			}
#endif

#if DEBUG
			// if you end up here, it means that the type dos not implement IJsonPackable
			if (System.Diagnostics.Debugger.IsAttached) System.Diagnostics.Debugger.Break();
#endif

			throw CrystalJson.Errors.Serialization_DoesNotKnowHowToSerializeType(runtimeType ?? declaredType);
		}

		#endregion

		#region DOM Helpers...

		/// <summary>Marks a new array or object as read-only, if this is the mode of this writer</summary>
		private JsonValue Complete(JsonValue value) => m_readOnly ? value.Freeze() : value;

		/// <summary>Converts the items of a tuple into an array, with the settings of this writer</summary>
		private JsonValue PackTupleItems(ref VisitingContext context, object tuple, int count, Func<object, int, object?> getItem)
		{
			var array = BeginArray(count);
			for (int i = 0; i < count; i++)
			{
				array.Add(ParseObjectInternal(ref context, getItem(tuple, i), typeof(object), null));
			}
			return Complete(array);
		}

		public JsonObject BeginObject(int capacity = 0)
		{
			return new JsonObject(capacity, m_keyComparer);
		}

		public JsonArray BeginArray(int capacity = 0)
		{
			return new JsonArray(capacity);
		}

		#endregion

		#region Type Visitors...

		[ContractAnnotation("=>true,result:notnull; =>false,result:null")]
		internal bool TryConvertPrimitiveObject(object value, Type type, [MaybeNullWhen(false)] out JsonValue result)
		{
			Contract.Debug.Requires(value != null && type != null);

			// Cannot be an Enum because we checked for primitive types only
			switch (Type.GetTypeCode(type))
			{
				case TypeCode.Boolean:
				{
					result = (bool) value ? JsonBoolean.True : JsonBoolean.False;
					return true;
				}
				case TypeCode.Char:
				{
					result = JsonString.Create((char) value);
					return true;
				}
				case TypeCode.SByte:
				{
					result = JsonNumber.Create((sbyte) value);
					return true;
				}
				case TypeCode.Byte:
				{
					result = JsonNumber.Create((byte) value);
					return true;
				}
				case TypeCode.Int16:
				{
					result = JsonNumber.Create((short) value);
					return true;
				}
				case TypeCode.UInt16:
				{
					result = JsonNumber.Create((ushort) value);
					return true;
				}
				case TypeCode.Int32:
				{
					result = JsonNumber.Create((int) value);
					return true;
				}
				case TypeCode.UInt32:
				{
					result = JsonNumber.Create((uint) value);
					return true;
				}
				case TypeCode.Int64:
				{
					result = JsonNumber.Create((long) value);
					return true;
				}
				case TypeCode.UInt64:
				{
					result = JsonNumber.Create((ulong) value);
					return true;
				}
				case TypeCode.Single:
				{
					result = JsonNumber.Create((float) value);
					return true;
				}
				case TypeCode.Double:
				{
					result = JsonNumber.Create((double) value);
					return true;
				}
				case TypeCode.Object:
				{
					// Unless mistaken, only IntPtr/UIntPtr types are both Primitive and TypeCode.Object
					if (typeof(IntPtr) == type)
					{
						result = JsonNumber.Create(((IntPtr) value).ToInt64());
						return true;
					}
					if (typeof(UIntPtr) == type)
					{
						result = JsonNumber.Create(((UIntPtr) value).ToUInt64());
						return true;
					}
					break;
				}
				// note: Decimal is *not* Primitive!
			}
			result = null!;
			return false;
		}

		[ContractAnnotation("=>true,result:notnull; =>false,result:null")]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		internal bool TryConvertValueTypeObject(ref VisitingContext context, object value, Type type, [MaybeNullWhen(false)] out JsonValue result)
		{
			Contract.Debug.Requires(value != null && type != null);

			if (typeof(DateTime) == type)
			{
				result = JsonDateTime.Return((DateTime)value);
				return true;
			}
			if (typeof(DateTimeOffset) == type)
			{
				result = m_settings.DataContractValues ? new JsonDateTime((DateTimeOffset) value) : JsonDateTime.Return((DateTimeOffset) value); // the shared MinValue and MaxValue have no offset
				return true;
			}
			if (typeof(TimeSpan) == type)
			{ // same rule as the text writer: a number of seconds by default, an ISO 8601 duration string when Iso8601Durations is set
				result = m_settings.Iso8601Durations
					? JsonString.Return(System.Xml.XmlConvert.ToString((TimeSpan) value))
					: JsonNumber.Return(((TimeSpan)value).TotalSeconds);
				return true;
			}
			if (typeof(Guid) == type)
			{
				result = m_settings.DataContractValues ? JsonString.Return(((Guid) value).ToString()) : JsonString.Return((Guid) value);
				return true;
			}
			if (typeof(System.Numerics.Complex) == type && m_settings.DataContractValues)
			{
				result = Complete(CrystalJsonDataContract.PackComplex((System.Numerics.Complex) value));
				return true;
			}
			if (typeof(System.Numerics.BigInteger) == type)
			{
				result = m_settings.DataContractValues ? Complete(CrystalJsonDataContract.PackBigInteger((System.Numerics.BigInteger) value)) : JsonNumber.FromBigInteger((System.Numerics.BigInteger) value);
				return true;
			}
			if (typeof(Decimal) == type)
			{
				result = JsonNumber.Return((decimal) value);
				return true;
			}
#if NET5_0_OR_GREATER
			// System.Half does not exist on netstandard2.0
			if (typeof(Half) == type)
			{
				result = JsonNumber.Return((Half) value);
				return true;
			}
#endif
#if NET8_0_OR_GREATER
			if (typeof(Int128) == type)
			{
				result = JsonNumber.Return((Int128) value);
				return true;
			}
			if (typeof(UInt128) == type)
			{
				result = JsonNumber.Return((UInt128) value);
				return true;
			}
#endif
			if (typeof(Uuid48) == type)
			{
				result = JsonNumber.Return((Uuid48) value);
				return true;
			}
			if (typeof(Uuid128) == type)
			{
				result = JsonString.Return((Uuid128) value);
				return true;
			}
			if (typeof(Uuid64) == type)
			{
				result = JsonString.Return((Uuid64) value);
				return true;
			}
			if (typeof(Uuid96) == type)
			{
				result = JsonString.Return((Uuid96) value);
				return true;
			}
			if (typeof(Uuid80) == type)
			{
				result = JsonString.Return((Uuid80) value);
				return true;
			}
			if (typeof(DateOnly) == type)
			{
				result = JsonDateTime.Return((DateOnly) value);
				return true;
			}
			if (typeof(TimeOnly) == type)
			{
				result = JsonNumber.Return((TimeOnly) value);
				return true;
			}

			if (type.IsEnum && CrystalJsonTypeResolver.GetAttributeConverter(type) is { } enumConverter)
			{ // a converter declared on the enum decides the format, same as in the text writer
				result = enumConverter.PackBoxed(value, m_settings, m_resolver);
				return true;
			}

			if (type.IsEnum)
			{ // same rules as the text writer: numbers by default, strings (with tokens, flags composition and optional camelCasing) when EnumsAsString is set
				result = m_enumAsString
					? CrystalJsonEnumCache.GetLiteral(type, (Enum) value, m_enumCamelCased)
					: CrystalJsonEnumCache.GetNumber(type, (Enum) value);
				return true;
			}

			#region NodaTime types...

			if (typeof(NodaTime.Instant) == type)
			{
				result = JsonString.Return((NodaTime.Instant)value);
				return true;
			}
			if (typeof(NodaTime.Duration) == type)
			{
				result = JsonNumber.Return((NodaTime.Duration)value);
				return true;
			}
			if (typeof(NodaTime.LocalDateTime) == type)
			{
				result = JsonString.Return((NodaTime.LocalDateTime)value);
				return true;
			}
			if (typeof(NodaTime.ZonedDateTime) == type)
			{
				result = JsonString.Return((NodaTime.ZonedDateTime)value);
				return true;
			}
			if (typeof(NodaTime.OffsetDateTime) == type)
			{
				result = JsonString.Return((NodaTime.OffsetDateTime)value);
				return true;
			}
			if (typeof(NodaTime.Offset) == type)
			{
				result = JsonString.Return((NodaTime.Offset)value);
				return true;
			}
			if (typeof(NodaTime.LocalDate) == type)
			{
				result = JsonString.Return((NodaTime.LocalDate)value);
				return true;
			}
			if (typeof(NodaTime.LocalTime) == type)
			{
				result = JsonString.Return((NodaTime.LocalTime)value);
				return true;
			}
			//note: DateTimeZone is a class!

			#endregion

			// Nullable<T>
			var nullableType = Nullable.GetUnderlyingType(type);
			if (nullableType != null)
			{
				if (nullableType.IsPrimitive)
				{
					return TryConvertPrimitiveObject(value, nullableType, out result);
				}
				// T can only be a Value Type
				// => recursive call, but safe since T cannot be Nullable<...> again (Nullable<Nullable<T>> is not allowed, at least for now!)
				return TryConvertValueTypeObject(ref context, value, nullableType, out result);
			}

			if (type == typeof(KeyValuePair<string, string>) && !m_settings.DataContractValues)
			{
				result = Complete(VisitKeyValuePair((KeyValuePair<string, string>) value));
				return true;
			}
			if (type == typeof(KeyValuePair<long, long>) && !m_settings.DataContractValues)
			{
				result = Complete(VisitKeyValuePair((KeyValuePair<long, long>) value));
				return true;
			}
			if (type.Name == "KeyValuePair`2")
			{
				result = Complete(VisitKeyValuePair(ref context, value, type));
				return true;
			}

			if (typeof(Slice) == type)
			{
				result = JsonString.Return((Slice) value);
				return true;
			}
			if (typeof(ImmutableArray<byte>) == type)
			{ // Base64 text, same as in the text writer
				result = JsonString.Return(((ImmutableArray<byte>) value).AsSpan());
				return true;
			}
			if (typeof(ArraySegment<byte>) == type && !m_settings.DataContractValues)
			{
				result = JsonString.Return((ArraySegment<byte>)value);
				return true;
			}
			//TODO: Memory<T>/ReadOnlyMemory<T>?

#if DISABLED // too slow!
			if (type.IsGenericInstanceOf(typeof(KeyValuePair<,>)))
			{ // KeyValuePair<K, V> => [ K, V ]
				var genTypes = type.GetGenericArguments();
				var method = typeof(CrystalJsonDomWriter).GetMethod("VisitKeyValuePair", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
				method = method.MakeGenericMethod(genTypes[0], genTypes[1]);
				result = (JsonValue) method.Invoke(null, new object[] { value });
				return result != null;
			}
#endif

			// custom structs will be handled via reflection at runtime
			result = null!;
			return false;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		internal JsonValue VisitKeyValuePair(ref VisitingContext context, object value, Type type)
		{
			return s_cachedKeyValuePairVisitors.GetOrAdd(type, CompileKeyValuePairVisitor)(this, ref context, value);
		}

		private delegate JsonValue KeyValuePairVisitor(CrystalJsonDomWriter writer, ref VisitingContext context, object value);

		private static readonly QuasiImmutableCache<Type, KeyValuePairVisitor> s_cachedKeyValuePairVisitors = new(TypeEqualityComparer.Default);

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static KeyValuePairVisitor CompileKeyValuePairVisitor(Type kvType)
		{
			// (writer, ref context, obj) =>  VisitKeyValuePair<TKey, TValue>(writer, (KeyValuePair<TKey, TValue) obj)

			var prmWriter = Expression.Parameter(typeof(CrystalJsonDomWriter), "writer");
			var prmContext = Expression.Parameter(typeof(VisitingContext).MakeByRefType(), "context");
			var prmObj = Expression.Parameter(typeof(object), "obj");
#pragma warning disable IL3050 // Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.
			var m = typeof(CrystalJsonDomWriter).GetMethod(nameof(VisitKeyValuePairGeneric), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(kvType.GetGenericArguments());
#pragma warning restore IL3050 // Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.
			var body = Expression.Call(m, prmWriter, prmContext, Expression.Convert(prmObj, kvType));

			return Expression.Lambda<KeyValuePairVisitor>(body, true, [ prmWriter, prmContext, prmObj ]).Compile();
		}

		private static JsonValue VisitKeyValuePairGeneric<TKey, TValue>(CrystalJsonDomWriter writer, ref VisitingContext context, KeyValuePair<TKey, TValue> value)
		{
			if (writer.Settings.DataContractValues)
			{ // '{ "key": KEY, "value": VALUE }'
				return CrystalJsonDataContract.PackKeyValuePair(
					JsonValue.FromValue<TKey>(writer, ref context, value.Key),
					JsonValue.FromValue<TValue>(writer, ref context, value.Value)
				);
			}

			return new JsonArray([
				JsonValue.FromValue<TKey>(value.Key), //REVIEW: we assume the key as a "simple" type (string, int, ...)
				JsonValue.FromValue<TValue>(writer, ref context, value.Value)
			], 2, readOnly: false);
		}

		private static JsonValue VisitKeyValuePair(KeyValuePair<string, string> kv)
		{
			return new JsonArray([
				JsonString.Return(kv.Key),
				JsonString.Return(kv.Value)
			], 2, readOnly: false);
		}

		private static JsonValue VisitKeyValuePair(KeyValuePair<long, long> kv)
		{
			return new JsonArray([
				JsonNumber.Return(kv.Key),
				JsonNumber.Return(kv.Value)
			], 2, readOnly: false);
		}

		[ContractAnnotation("=>true,result:notnull; =>false,result:null")]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		internal bool TryConvertDictionaryObject(ref VisitingContext context, IDictionary<string, object?> value, Type type, out JsonValue result)
		{
			Contract.Debug.Requires(value != null && type != null);

			if (value.Count == 0)
			{
				result = m_readOnly ? JsonObject.ReadOnly.Empty : new JsonObject();
				return true;
			}

			MarkVisited(ref context, value, type);
			var obj = BeginObject(value.Count);
			foreach (var kvp in value)
			{
				JsonValue val;
				if (kvp.Value == null)
				{
					val = JsonNull.Null;
				}
				else
				{
					//TODO: test discard defaults !
					val = ParseObjectInternal(ref context, kvp.Value, typeof(object), null);
				}

				obj.Add(
					FormatName(kvp.Key),
					val
				);
			}
			Leave(ref context, value);

			if (m_readOnly)
			{
				obj.Freeze();
			}

			result = obj;
			return true;
		}

		[ContractAnnotation("=>true,result:notnull; =>false,result:null")]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		internal bool TryConvertDictionaryObject(ref VisitingContext context, IDictionary value, Type type, out JsonValue result)
		{
			Contract.Debug.Requires(value != null && type != null);

			if (value.Count == 0)
			{
				result = m_readOnly ? JsonObject.ReadOnly.Empty : new JsonObject();
				return true;
			}

			bool stringKeys;
			Type elementType;

			var genType = type.FindGenericType(typeof(IDictionary<,>));
			if (genType != null)
			{
				var argTypes = genType.GetGenericArguments();
				stringKeys = argTypes[0] == typeof(string);
				elementType = argTypes[1];
			}
			else
			{ // we don't know the type of the keys and values
				stringKeys = false;
				elementType = typeof(object);
			}

			MarkVisited(ref context, value, type);
			var obj = BeginObject(value.Count);
			foreach (DictionaryEntry kvp in value)
			{
				JsonValue val;
				if (kvp.Value == null)
				{
					val = JsonNull.Null;
				}
				else
				{
					//TODO: test discard defaults !
					val = ParseObjectInternal(ref context, kvp.Value, elementType, null);
				}

				obj.Add(
					FormatName(stringKeys ? (string)kvp.Key : TypeHelper.ConvertKeyToString(kvp.Key)),
					val
				);
			}
			Leave(ref context, value);

			if (m_readOnly)
			{
				obj.Freeze();
			}

			result = obj;
			return true;
		}

		/// <summary>Converts a dictionary that only implements the generic interfaces</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private JsonObject ConvertDictionaryEntries(ref VisitingContext context, object value, CrystalJsonVisitor.DictionaryEntriesReader reader)
		{
			MarkVisited(ref context, value);
			var obj = BeginObject();
			foreach (var entry in reader.GetEntries(value))
			{
				obj.Add(
					FormatName(TypeHelper.ConvertKeyToString(entry.Key)),
					entry.Value is null ? JsonNull.Null : ParseObjectInternal(ref context, entry.Value, reader.ValueType, null)
				);
			}
			Leave(ref context, value);

			if (m_readOnly)
			{
				obj.Freeze();
			}
			return obj;
		}

		[ContractAnnotation("=>true,result:notnull; =>false,result:null")]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		internal bool TryConvertListObject(ref VisitingContext context, IList values, Type listType, out JsonValue result)
		{
			Contract.Debug.Requires(values != null && listType != null);

			Type elemType = typeof(object);
#pragma warning disable IL2067 // Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The parameter of method does not have matching annotations.
			var genType = listType.FindGenericType(typeof(IList<>));
#pragma warning restore IL2067 // Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The parameter of method does not have matching annotations.
			if (genType != null)
			{
				elemType = genType.GetGenericArguments()[0];
			}

			// the 'Count' of the default value of ImmutableArray<T> throws
			bool isDefaultArray = listType.IsValueType && listType.IsSameGenericType(typeof(ImmutableArray<>)) && values.Equals(Activator.CreateInstance(listType));
			if (isDefaultArray || values.Count == 0)
			{
				result = m_readOnly ? JsonArray.ReadOnly.Empty : new JsonArray();
				return true;
			}

			MarkVisited(ref context, values);
			var array = BeginArray(values.Count);
			foreach (var item in values)
			{
				array.Add(item != null ? ParseObjectInternal(ref context, item, elemType, null) : JsonNull.Null);
			}
			Leave(ref context, values);
			if (m_readOnly)
			{
				array.Freeze();
			}
			result = array;
			return true;
		}

		[ContractAnnotation("=>true,result:notnull; =>false,result:null")]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		internal bool TryConvertEnumerableObject(ref VisitingContext context, IEnumerable values, Type sequenceType, out JsonValue result)
		{
			Contract.Debug.Requires(values != null && sequenceType != null);

			if (sequenceType.IsGenericInstanceOf(typeof(ArraySegment<>)) && values.Equals(Activator.CreateInstance(sequenceType)))
			{ // the default value has no array, and cannot be enumerated
				result = JsonNull.Null;
				return true;
			}

			// try to pre-allocate the array if we know the number of elements in advance
			int? l = values is ICollection coll ? coll.Count : null;
			if (l == 0)
			{ // this is empty!
				result = m_readOnly ? JsonArray.ReadOnly.Empty : new JsonArray();
				return true;
			}

			MarkVisited(ref context, values);

			var array = BeginArray(l ?? 0);


			foreach (var item in values)
			{
				array.Add(item != null ? ParseObjectInternal(ref context, item, typeof(object), null) : JsonNull.Null);
			}

			Leave(ref context, values);

			if (m_readOnly)
			{
				array.Freeze();
			}

			result = array;
			return true;
		}

		/// <summary>Packs the active case of a union, without an envelope</summary>
		[RequiresUnreferencedCode("This uses reflection over the union type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private bool TryPackUnion(ref VisitingContext context, object value, Type unionType, [MaybeNullWhen(false)] out JsonValue result)
		{
			var valueProperty = unionType.GetProperty("Value");
			if (valueProperty is null || !valueProperty.CanRead)
			{
				result = null;
				return false;
			}

			var active = valueProperty.GetValue(value);
			result = active is null ? JsonNull.Null : ParseObjectInternal(ref context, active, typeof(object), null);
			return true;
		}

		[ContractAnnotation("=>true,result:notnull; =>false,result:null")]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		internal bool TryConvertFromTypeDefinition(ref VisitingContext context, object? value, Type declaredType, Type? runtimeType, [MaybeNullWhen(false)] out JsonValue result)
		{
			Contract.Debug.Requires(value != null && declaredType != null && runtimeType != null);

			if (!CrystalJsonTypeResolver.Combine(m_resolver).TryResolveTypeDefinition(runtimeType, out var typeDef))
			{
				result = null!;
				return false;
			}

			if (typeDef.CustomConverter != null)
			{ // a [JsonConverter(typeof(...))] on the type takes over the DOM route as well
				result = typeDef.CustomConverter.PackBoxed(value, m_settings, m_resolver);
				return true;
			}

			if (typeDef.CustomBinder != null && !typeDef.IsAnonymousType && !CrystalJsonDataContract.IsWrittenFromMembers(runtimeType))
			{
				if (!runtimeType.IsValueType && CrystalJsonTypeResolver.IsUnionType(runtimeType))
				{ // a union can also be a class
					return TryPackUnion(ref context, value, runtimeType, out result);
				}
				result = null!;
				return false;
			}

			typeDef.OnSerializing?.Invoke(value);

			MarkVisited(ref context, value, runtimeType);
			var obj = BeginObject(typeDef.Members.Length);
			bool camelCasedMembers = m_settings.UseCamelCasingForMembers && !typeDef.IsSourceGenerated;

			//COPY/PASTA (should be very similar to CrystalJsonVisitor.VisitCustomClassOrStruct)
			if (!m_discardClass)
			{
				// we may need to add a "$type" property if the type is a derived type that belongs in a "polymorphic chain", in order to be able to deserialize it back to that specific type
				if (typeDef.TypeDiscriminatorProperty != null && typeDef.TypeDiscriminatorValue != null)
				{ // add the "$type" property
					obj[typeDef.TypeDiscriminatorProperty.Value] = typeDef.TypeDiscriminatorValue;
				}
			}
			//END

			foreach (var member in typeDef.Members)
			{
				var v = member.Getter(value);
				if ((member.Flags & (CrystalJsonMemberFlags.AlwaysEmit | CrystalJsonMemberFlags.OmitNullValues | CrystalJsonMemberFlags.OmitDefaultValues)) != 0)
				{ // a per-member [JsonIgnore(Condition = ...)] overrides the settings-level discards
					if ((member.Flags & CrystalJsonMemberFlags.OmitDefaultValues) != 0)
					{
						if (v == null || member.IsDefaultValue(v)) continue;
					}
					else if ((member.Flags & CrystalJsonMemberFlags.OmitNullValues) != 0)
					{
						if (v == null) continue;
					}
					// AlwaysEmit: never skipped, including an explicit null
					obj[FormatMemberName(member, camelCasedMembers)] = v == null ? JsonNull.Null : PackMemberValue(ref context, member, v);
				}
				else if (m_discardDefaults)
				{ // omit 0, false, null, or the declared default of the member
					if (member.IsOmittedAsDefault(v)) continue;
					obj[FormatMemberName(member, camelCasedMembers)] = PackMemberValue(ref context, member, v!);
				}
				else if (v == null)
				{
					if (!m_discardNulls)
					{
						obj[FormatMemberName(member, camelCasedMembers)] = JsonNull.Null;
					}
				}
				else
				{
					obj[FormatMemberName(member, camelCasedMembers)] = PackMemberValue(ref context, member, v);
				}
			}
			Leave(ref context, value);

			typeDef.OnSerialized?.Invoke(value);

			if (m_readOnly)
			{ //PERF: find a more efficient way?
				obj.Freeze();
			}

			result = obj;
			return true;
		}

		/// <summary>Converts a member's (non-null) value, applying the per-member overrides that the generic conversion cannot see (custom converter, forced enum format)</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private JsonValue PackMemberValue(ref VisitingContext context, CrystalJsonMemberDefinition member, object value)
		{
			if (member.CustomConverter != null)
			{ // a [JsonConverter]/[JsonConvertWith]/[JsonBooleanLiterals] on the member takes over
				return member.CustomConverter.PackBoxed(value, m_settings, m_resolver);
			}

			if (member.GetZeroLiteral(value) is { } zero)
			{ // a null would read back as the default value of the member
				return JsonString.Return(zero);
			}

			if (member.Attributes?.EnumFormat is JsonEnumFormat.String or JsonEnumFormat.Number && value is Enum enumValue)
			{ // [JsonProperty(EnumFormat = ...)] forces the output form for this member, same as on the text route
				return member.Attributes.EnumFormat == JsonEnumFormat.String
					? CrystalJsonEnumCache.GetLiteral(enumValue.GetType(), enumValue, m_enumCamelCased)
					: CrystalJsonEnumCache.GetNumber(enumValue.GetType(), enumValue);
			}

			if (member.Attributes?.NumberFormat == JsonNumberFormat.String && JsonNumber.TryGetLiteral(value) is string numberLiteral)
			{ // [JsonProperty(NumberFormat = String)] forces the string form for this numeric member, same as on the text route
				return JsonString.Return(numberLiteral);
			}

			return ParseObjectInternal(ref context, value, member.Type, null);
		}

		#endregion

		#region Copy/Pasta from CrystalJsonWriter

		/// <summary>Maximum nesting depth this writer will descend into before rejecting to go deeper</summary>
		/// <remarks>Shared with every other serialization output (see <see cref="CrystalJsonWriter.MaxDepth"/>). This is the
		/// shallowest of the recursions that cap protects (three frames per level), so it is the one whose stack margin the
		/// shared value is chosen against.</remarks>
		private const int MaximumObjectGraphDepth = CrystalJsonWriter.MaxDepth;

		/// <summary>Test if an instance as already been visited before, to protect against cycles in the object graph</summary>
		/// <exception cref="JsonSerializationException">If this instance has already been visited before, or if the object graph is too deep</exception>
		/// <remarks>If the same instance is visited against before <see cref="Leave"/> is called, then an exception will be thrown.</remarks>
		internal void MarkVisited(ref VisitingContext context, object? value, Type? type = null)
		{
			if (context.ObjectGraphDepth >= MaximumObjectGraphDepth)
			{ // protect against object graphs that are too deep
				throw CrystalJson.Errors.Serialization_FailTooDeep(context.ObjectGraphDepth, value);
			}
			if (m_markVisited && value != null)
			{ // protect against cycles that would lead to a stack overflow
				if (!context.Enter(value))
				{
					if (!CrystalJsonWriter.TypeSafeForRecursion(type ?? value.GetType()))
					{
						throw CrystalJson.Errors.Serialization_ObjectRecursionIsNotAllowed(context.VisitedObjectsBuffer.AsSpan(0, context.VisitedObjectsCursor).ToArray(), value, context.ObjectGraphDepth);
					}
				}
			}
			++context.ObjectGraphDepth;
		}

		/// <summary>Mark this instance as visited.</summary>
		/// <remarks>The call must match a previous call to <see cref="MarkVisited"/></remarks>
		/// <exception cref="JsonSerializationException">If this instance is not on the stack, which would indicate a mismatch between <see cref="MarkVisited"/> and <see cref="Leave"/> calls</exception>
		internal void Leave(ref VisitingContext context, object? value)
		{
			if (context.ObjectGraphDepth == 0) throw CrystalJson.Errors.Serialization_InternalDepthInconsistent();
			if (m_markVisited && value != null && !context.Leave(value))
			{
				throw CrystalJson.Errors.Serialization_LeaveNotSameThanMark(context.ObjectGraphDepth, value);
			}
			--context.ObjectGraphDepth;
		}

		/// <summary>Format the name of a field, according to the current settings (camelCase, ...)</summary>
		/// <param name="name">Name of the field (ex: <c>"FooBar"</c>)</param>
		/// <returns>Formatted name (ex: <c>"fooBar"</c> if Camel Casing is enabled)</returns>
		internal string FormatName(string name)
		{
			return m_camelCase ? CrystalJsonWriter.CamelCase(name) : name;
		}

		private string FormatMemberName(CrystalJsonMemberDefinition member, bool camelCasedMembers)
			=> FormatName(camelCasedMembers ? member.CamelCasedName.Value : member.Name);

		#endregion

	}

}
