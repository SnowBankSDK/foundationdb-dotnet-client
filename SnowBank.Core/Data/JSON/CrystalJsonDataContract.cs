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
	using System.Collections.ObjectModel;
	using System.Numerics;
	using SnowBank.Runtime;
	using SnowBank.Runtime.Converters;

	/// <summary>Reads and writes the values that <c>DataContractJsonSerializer</c> writes in a form of its own</summary>
	/// <remarks>The write methods are used when <see cref="CrystalJsonSettings.DataContractValues"/> is set. The read methods are always used.</remarks>
	internal static class CrystalJsonDataContract
	{

		private static readonly JsonEncodedPropertyName s_dateTimeName = new("DateTime");
		private static readonly JsonEncodedPropertyName s_offsetMinutesName = new("OffsetMinutes");
		private static readonly JsonEncodedPropertyName s_keyName = new("key");
		private static readonly JsonEncodedPropertyName s_valueName = new("value");

		/// <summary>Collections that <c>DataContractJsonSerializer</c> writes as an object with their private fields, and not as an array</summary>
		public enum FieldForm
		{
			/// <summary>The type is not one of these collections</summary>
			None,
			/// <summary><see cref="ReadOnlyCollection{T}"/>: <c>{ "list": [ .. ] }</c></summary>
			List,
			/// <summary><see cref="ArraySegment{T}"/>: <c>{ "_array": [ .. ], "_count": 3, "_offset": 0 }</c></summary>
			Segment,
			/// <summary><see cref="Queue{T}"/>: <c>{ "_array": [ .. ], "_head": 0, "_size": 3, "_tail": 0, "_version": 0 }</c></summary>
			Queue,
			/// <summary><see cref="System.Collections.Queue"/>: same as <see cref="Queue"/>, with <c>"_growFactor": 200</c></summary>
			ObjectQueue,
			/// <summary><see cref="Stack{T}"/> and <see cref="System.Collections.Stack"/>: <c>{ "_array": [ .. ], "_size": 3, "_version": 0 }</c>, where the last item is the top of the stack</summary>
			Stack,
		}

		/// <summary>Returns the fields that <c>DataContractJsonSerializer</c> writes for a collection</summary>
		public static FieldForm GetFieldForm(Type type)
		{
			if (type == typeof(Queue)) return FieldForm.ObjectQueue;
			if (type == typeof(Stack)) return FieldForm.Stack;
			if (!type.IsGenericType) return FieldForm.None;

			var definition = type.GetGenericTypeDefinition();
			if (definition == typeof(ReadOnlyCollection<>)) return FieldForm.List;
			if (definition == typeof(ArraySegment<>)) return FieldForm.Segment;
			if (definition == typeof(Queue<>)) return FieldForm.Queue;
			if (definition == typeof(Stack<>)) return FieldForm.Stack;
			return FieldForm.None;
		}

		/// <summary>Maximum number of items of a <see cref="Tuple"/> without a nested tuple</summary>
		private const int MaxTupleItems = 7;

		/// <summary>Tests if a type is a <see cref="Tuple"/> with 1 to 7 items</summary>
		public static bool IsTupleClass(Type type)
			=> type.IsClass && type.IsGenericType && type.Namespace == "System" && type.Name.StartsWith("Tuple`", StringComparison.Ordinal) && type.GetGenericArguments().Length <= MaxTupleItems;

		/// <summary>Tests if a type has a binder of its own, but is written with its public members by default</summary>
		public static bool IsWrittenFromMembers(Type type) => type == typeof(Complex) || IsTupleClass(type);

		#region Writing...

		/// <summary>Writes the bytes as an array of numbers: <c>[ 1, 2, 3 ]</c></summary>
		public static void WriteBytes(CrystalJsonWriter writer, byte[] value)
		{
			if (value.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();
			foreach (var b in value)
			{
				writer.WriteFieldSeparator();
				writer.WriteValue((int) b);
			}
			writer.EndArray(state);
		}

		/// <summary>Writes a date with its offset as an object: <c>{ "DateTime": "\/Date(..)\/", "OffsetMinutes": 120 }</c></summary>
		public static void WriteDateTimeOffset(CrystalJsonWriter writer, DateTimeOffset value)
		{
			var state = writer.BeginObject();
			writer.WriteName(s_dateTimeName);
			writer.WriteValue(value.UtcDateTime);
			writer.WriteName(s_offsetMinutesName);
			writer.WriteValue((int) value.Offset.TotalMinutes);
			writer.EndObject(state);
		}

		/// <summary>Writes a pair as an object: <c>{ "key": .., "value": .. }</c></summary>
		public static void WriteKeyValuePair<TKey, TValue>(CrystalJsonWriter writer, TKey key, TValue value)
		{
			var state = writer.BeginObject();
			writer.WriteName(s_keyName);
			CrystalJsonVisitor.VisitValue<TKey>(key, writer);
			writer.WriteName(s_valueName);
			CrystalJsonVisitor.VisitValue<TValue>(value, writer);
			writer.EndObject(state);
		}

		/// <summary>Writes a version as an object: <c>{ "_Build": 3, "_Major": 1, "_Minor": 2, "_Revision": -1 }</c></summary>
		public static void WriteVersion(CrystalJsonWriter writer, Version value) => PackVersion(value).JsonSerialize(writer);

		/// <summary>Copies the items of a collection, in the order of its private fields</summary>
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		public static Array GetFieldItems(FieldForm form, ICollection value)
		{
			var type = value.GetType();
			var items = Array.CreateInstance(type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object), value.Count);
			value.CopyTo(items, 0);
			if (form == FieldForm.Stack) Array.Reverse(items);
			return items;
		}

		/// <summary>Copies the items of a collection, in the order of its private fields</summary>
		/// <returns>Array of the items, or <see langword="null"/> for an <see cref="ArraySegment{T}"/> without an array</returns>
		public static T[]? GetFieldItems<T>(FieldForm form, IEnumerable<T> value)
		{
			if (value is ArraySegment<T> segment) return segment.Array is null ? null : segment.AsSpan().ToArray();
			var items = value.ToArray();
			if (form == FieldForm.Stack) Array.Reverse(items);
			return items;
		}

		/// <summary>Starts the object with the private fields of a collection. The caller then writes the array of the items.</summary>
		/// <returns>State to pass to <see cref="EndFields"/></returns>
		public static CrystalJsonWriter.State BeginFields(CrystalJsonWriter writer, FieldForm form)
		{
			var state = writer.BeginObject();
			writer.WriteName(form == FieldForm.List ? "list" : "_array");
			return state;
		}

		/// <summary>Writes the other private fields of a collection, and ends its object</summary>
		public static void EndFields(CrystalJsonWriter writer, FieldForm form, int count, CrystalJsonWriter.State state)
		{
			foreach (var (name, value) in GetOtherFields(form, count))
			{
				writer.WriteName(name);
				writer.WriteValue(value);
			}
			writer.EndObject(state);
		}

		/// <summary>Returns the private fields of a collection whose array has no free space, except the array itself</summary>
		private static (string Name, int Value)[] GetOtherFields(FieldForm form, int count) => form switch
		{
			FieldForm.Segment => [ ("_count", count), ("_offset", 0) ],
			FieldForm.Queue => [ ("_head", 0), ("_size", count), ("_tail", 0), ("_version", 0) ],
			FieldForm.ObjectQueue => [ ("_growFactor", 200), ("_head", 0), ("_size", count), ("_tail", 0), ("_version", 0) ],
			FieldForm.Stack => [ ("_size", count), ("_version", 0) ],
			_ => [ ],
		};

		/// <summary>Writes a <see cref="Tuple"/> as an object: <c>{ "m_Item1": .., "m_Item2": .. }</c></summary>
		public static void WriteTuple(CrystalJsonWriter writer, object value)
		{
			var args = value.GetType().GetGenericArguments();
			var state = writer.BeginObject();
			for (int i = 0; i < args.Length; i++)
			{
				writer.WriteName("m_Item" + StringConverters.ToString(i + 1));
				CrystalJsonVisitor.VisitValue(GetTupleItem(value, i), args[i], writer);
			}
			writer.EndObject(state);
		}

		/// <summary>Returns an item of a <see cref="Tuple"/></summary>
		private static object? GetTupleItem(object value, int index)
#if !NETSTANDARD2_0
			=> ((System.Runtime.CompilerServices.ITuple) value)[index];
#else
			=> RuntimeITuple.GetItem(value, index); // ITuple is not visible to netstandard2.0
#endif

		#endregion

		#region Packing...

		/// <summary>Converts the bytes into an array of numbers: <c>[ 1, 2, 3 ]</c></summary>
		public static JsonArray PackBytes(byte[] value)
		{
			var array = new JsonArray(value.Length);
			foreach (var b in value)
			{
				array.Add(JsonNumber.Return(b));
			}
			return array;
		}

		/// <summary>Converts a pair into an object: <c>{ "key": .., "value": .. }</c></summary>
		public static JsonObject PackKeyValuePair(JsonValue key, JsonValue value)
			=> new(2, StringComparer.Ordinal) { ["key"] = key, ["value"] = value };

		/// <summary>Converts a version into an object: <c>{ "_Build": 3, "_Major": 1, "_Minor": 2, "_Revision": -1 }</c></summary>
		public static JsonObject PackVersion(Version value)
			=> new(4, StringComparer.Ordinal) { ["_Build"] = value.Build, ["_Major"] = value.Major, ["_Minor"] = value.Minor, ["_Revision"] = value.Revision };

		/// <summary>Converts a <see cref="Tuple"/> into an object: <c>{ "m_Item1": .., "m_Item2": .. }</c></summary>
		public static JsonObject PackTuple(CrystalJsonDomWriter writer, ref CrystalJsonDomWriter.VisitingContext context, object value)
		{
			var args = value.GetType().GetGenericArguments();
			var obj = new JsonObject(args.Length, StringComparer.Ordinal);
			for (int i = 0; i < args.Length; i++)
			{
				obj["m_Item" + StringConverters.ToString(i + 1)] = writer.ParseObjectInternal(ref context, GetTupleItem(value, i), args[i], null);
			}
			return obj;
		}

		/// <summary>Converts a collection into the object that holds its private fields</summary>
		/// <param name="form">Fields of the collection</param>
		/// <param name="items">Array with the items in the order of enumeration, or <c>null</c> for an <see cref="ArraySegment{T}"/> without an array</param>
		public static JsonObject PackFields(FieldForm form, JsonValue items)
		{
			int count = (items as JsonArray)?.Count ?? 0;
			if (form == FieldForm.Stack && items is JsonArray array) items = Reverse(array);

			var obj = new JsonObject(6, StringComparer.Ordinal) { [form == FieldForm.List ? "list" : "_array"] = items };
			foreach (var (name, value) in GetOtherFields(form, count))
			{
				obj[name] = value;
			}
			return obj;
		}

		/// <summary>Converts a collection into the object that holds its private fields, or returns the array for the other types</summary>
		public static JsonValue PackFields(Type type, JsonValue items, CrystalJsonSettings? settings)
		{
			var form = GetFieldForm(type);
			if (form == FieldForm.None) return items;

			var obj = PackFields(form, items);
			return settings.IsReadOnly() ? obj.Freeze() : obj;
		}

		/// <summary>Converts a complex number into an object: <c>{ "m_imaginary": 2, "m_real": 1 }</c></summary>
		public static JsonObject PackComplex(Complex value)
			=> new(2, StringComparer.Ordinal) { ["m_imaginary"] = value.Imaginary, ["m_real"] = value.Real };

		/// <summary>Converts an integer into an object: <c>{ "_bits": null, "_sign": 123 }</c></summary>
		/// <remarks>A value that does not fit in <c>_sign</c> has its absolute value in <c>_bits</c>, as 32-bit words with the lowest first.</remarks>
		/// <exception cref="JsonSerializationException">If the integer has more than 10,000 digits</exception>
		public static JsonObject PackBigInteger(BigInteger value)
		{
			VerifyBigIntegerSize(value);

			JsonValue bits = JsonNull.Null;
			int sign;
			if (value > int.MinValue && value <= int.MaxValue)
			{
				sign = (int) value;
			}
			else
			{
				sign = value.Sign;
				var words = new JsonArray();
				for (var rest = BigInteger.Abs(value); !rest.IsZero; rest >>= 32)
				{
					words.Add(JsonNumber.Return((uint) (rest & uint.MaxValue)));
				}
				bits = words;
			}
			return new(2, StringComparer.Ordinal) { ["_bits"] = bits, ["_sign"] = sign };
		}

		#endregion

		#region Reading...

		/// <summary>Returns the binder of a type that <c>DataContractJsonSerializer</c> writes as an object with its private fields</summary>
		/// <returns>Binder that reads the value from this object, or <see langword="null"/> for the other types</returns>
		/// <remarks>The members of these types are read-only, and cannot be assigned one by one.</remarks>
		public static CrystalJsonTypeBinder? GetObjectBinder(Type type)
		{
			if (type == typeof(Version)) return CreateObjectBinder(static (obj, _, _) => ReadVersion(obj));
			if (type == typeof(BigInteger)) return CreateObjectBinder(static (obj, _, _) => ReadBigInteger(obj));
			if (type == typeof(Complex)) return CreateObjectBinder(static (obj, _, _) => ReadComplex(obj));
			if (IsTupleClass(type)) return CreateObjectBinder(static (obj, t, resolver) => ReadTupleItems(obj, t)?.Bind(t, resolver));

			var form = GetFieldForm(type);
			return form == FieldForm.None ? null : CreateObjectBinder((obj, t, resolver) => ReadFields(form, obj)?.Bind(t, resolver));
		}

		private static CrystalJsonTypeBinder CreateObjectBinder(Func<JsonObject, Type, ICrystalJsonTypeResolver, object?> reader) => (value, type, resolver) => value switch
		{
			null or JsonNull => null,
			JsonObject obj => reader(obj, type, resolver) ?? throw JsonBindingException.CannotBindJsonObjectToThisType(obj, type),
			_ => throw JsonBindingException.CannotBindJsonValueToThisType(value, type),
		};

		/// <summary>Reads the items of a collection from the object that holds its private fields</summary>
		/// <returns>Items in the order of enumeration, <see cref="JsonNull.Null"/> for an <see cref="ArraySegment{T}"/> without an array, or <see langword="null"/> if the object has other fields</returns>
		/// <remarks>An object without any field is an empty collection.</remarks>
		public static JsonValue? ReadFields(FieldForm form, JsonObject value) => value.Count == 0 && form != FieldForm.None ? JsonArray.ReadOnly.Empty : form switch
		{
			FieldForm.List => value["list"] as JsonArray,
			FieldForm.Segment => value.TryGetValue("_array", out var array) && array is JsonNull && value["_count"] is JsonNumber count && count.ToInt32() == 0 ? JsonNull.Null : ReadItems(value, value["_offset"], value["_count"]),
			FieldForm.Queue or FieldForm.ObjectQueue => ReadItems(value, value["_head"], value["_size"]),
			FieldForm.Stack => ReadItems(value, JsonNumber.Zero, value["_size"]) is { } items ? Reverse(items) : null,
			_ => null,
		};

		private static JsonArray Reverse(JsonArray items)
		{
			var result = new JsonArray(items.Count);
			for (int i = items.Count - 1; i >= 0; i--)
			{
				result.Add(items[i]);
			}
			return result;
		}

		/// <summary>Reads a range of the <c>_array</c> field, which continues at the start of the array after its end</summary>
		/// <returns>Items of the range, or <see langword="null"/> if the fields are missing or not valid</returns>
		private static JsonArray? ReadItems(JsonObject value, JsonValue start, JsonValue size)
		{
			if (value["_array"] is not JsonArray array || start is not JsonNumber || size is not JsonNumber) return null;

			int offset = start.ToInt32();
			int count = size.ToInt32();
			if (offset < 0 || offset > array.Count || count < 0 || count > array.Count) return null;

			var items = new JsonArray(count);
			for (int i = 0; i < count; i++)
			{
				items.Add(array[(offset + i) % array.Count]);
			}
			return items;
		}

		/// <summary>Reads a complex number from an object: <c>{ "m_imaginary": 2, "m_real": 1 }</c> or <c>{ "Real": 1, "Imaginary": 2, .. }</c></summary>
		private static object? ReadComplex(JsonObject value)
			=> value.TryGetValue("m_real", out var real) && value.TryGetValue("m_imaginary", out var imaginary)
			|| value.TryGetValue("Real", out real) && value.TryGetValue("Imaginary", out imaginary)
				? new Complex(real.ToDouble(), imaginary.ToDouble())
				: null;

		/// <summary>Maximum number of digits of a <see cref="BigInteger"/>, without its sign</summary>
		/// <remarks>The time to parse or to format an integer grows faster than its length, and the text can come from an untrusted source.</remarks>
		private const int MaxBigIntegerDigits = 10_000;

		/// <summary>Smallest positive integer that has too many digits</summary>
		private static readonly BigInteger BigIntegerLimit = BigInteger.Pow(10, MaxBigIntegerDigits);

		/// <summary>Throws if an integer is too large to be read back</summary>
		/// <exception cref="JsonSerializationException">If the integer has more than 10,000 digits</exception>
		public static void VerifyBigIntegerSize(BigInteger value)
		{
			if (BigInteger.Abs(value) >= BigIntegerLimit) throw new JsonSerializationException($"Cannot write an integer of more than {MaxBigIntegerDigits} digits, since it could not be read back.");
		}

		/// <summary>Maximum number of 32-bit words of a <see cref="BigInteger"/> that is read from an object</summary>
		/// <remarks>Same magnitude as <see cref="MaxBigIntegerDigits"/> digits.</remarks>
		private const int MaxBigIntegerWords = 1_039;

		/// <summary>Reads an integer from its text</summary>
		/// <exception cref="JsonBindingException">If the integer has more than 10,000 digits</exception>
		public static BigInteger ParseBigInteger(JsonString value)
		{
			var text = value.Value;
			int digits = text.Length != 0 && text[0] is ('-' or '+') ? text.Length - 1 : text.Length;
			if (digits > MaxBigIntegerDigits) throw new JsonBindingException($"Cannot read an integer of {digits} digits: the maximum is {MaxBigIntegerDigits}.", value);
			return text.Length == 0 ? default : BigInteger.Parse(text, System.Globalization.NumberStyles.Integer, System.Globalization.NumberFormatInfo.InvariantInfo);
		}

		/// <summary>Reads an integer from an object: <c>{ "_bits": null, "_sign": 123 }</c></summary>
		/// <exception cref="JsonBindingException">If the integer has more than 1,039 words</exception>
		private static object? ReadBigInteger(JsonObject value)
		{
			if (!value.TryGetValue("_sign", out var signValue)) return null;

			int sign = signValue.ToInt32();
			if (value["_bits"] is not JsonArray words) return new BigInteger(sign);

			if (words.Count > MaxBigIntegerWords) throw new JsonBindingException($"Cannot read an integer of {words.Count} words: the maximum is {MaxBigIntegerWords}.", value);

			var bytes = new byte[(words.Count * 4) + 1]; // little-endian, and the last byte stays at 0 for a positive value
			for (int i = 0; i < words.Count; i++)
			{
				System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i].ToUInt32());
			}
			var result = new BigInteger(bytes);
			return sign < 0 ? -result : result;
		}

		/// <summary>Reads a version from an object: <c>{ "_Build": 3, "_Major": 1, "_Minor": 2, "_Revision": -1 }</c></summary>
		private static object? ReadVersion(JsonObject value)
		{
			if (!value.TryGetValue("_Major", out var major) || !value.TryGetValue("_Minor", out var minor)) return null;

			int build = value["_Build"].ToInt32(-1);
			int revision = value["_Revision"].ToInt32(-1);
			return build < 0 ? new Version(major.ToInt32(), minor.ToInt32())
				: revision < 0 ? new Version(major.ToInt32(), minor.ToInt32(), build)
				: new Version(major.ToInt32(), minor.ToInt32(), build, revision);
		}

		/// <summary>Reads the items of a <see cref="Tuple"/> from an object: <c>{ "m_Item1": .., "m_Item2": .. }</c> or <c>{ "Item1": .., "Item2": .. }</c></summary>
		/// <returns>The items of the tuple, or <see langword="null"/> if the object has another form</returns>
		private static JsonArray? ReadTupleItems(JsonObject value, Type type)
		{
			int count = type.GetGenericArguments().Length;
			// the object is empty when all the items are null
			var prefix = HasItem(value, "m_Item", count) ? "m_Item" : value.Count == 0 || HasItem(value, "Item", count) ? "Item" : null;
			if (prefix is null) return null;

			var items = new JsonArray(count);
			for (int i = 0; i < count; i++)
			{
				items.Add(value[prefix + StringConverters.ToString(i + 1)]);
			}
			return items;

			// an item is not in the document when its value is null
			static bool HasItem(JsonObject value, string prefix, int count)
			{
				for (int i = 0; i < count; i++)
				{
					if (value.ContainsKey(prefix + StringConverters.ToString(i + 1))) return true;
				}
				return false;
			}
		}

		#endregion

	}

}
