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

// ReSharper disable UnusedParameter.Local
#pragma warning disable IDE0060
#pragma warning disable IL2067 // Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The parameter of method does not have matching annotations.
#pragma warning disable IL2072 // Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The return value of the source method does not have matching annotations.
#pragma warning disable IL3050 // Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.

namespace SnowBank.Data.Json
{
	using System.Collections;
	using System.Collections.Concurrent;
	using System.Collections.Immutable;
	using System.Globalization;
	using System.Linq.Expressions;
	using System.Reflection;
	using System.Runtime.InteropServices;
#if NETSTANDARD2_0
	using CollectionsMarshal = SnowBank.Compat.CollectionsMarshalCompat; // shim: CollectionsMarshal does not exist on netstandard2.0
#endif
	using System.Xml;
	using SnowBank.Data.Tuples;
	using SnowBank.Collections.Caching;
	using SnowBank.Runtime;

	/// <summary>Internal helper to convert values into JSON strings</summary>
	[PublicAPI]
	[DebuggerNonUserCode]
	public static class CrystalJsonVisitor
	{

		public static class CustomVisitor<T>
		{
			/// <summary>Get or create a dedicated serializer for type <typeparamref name="T"/></summary>
			public static CrystalJsonTypeVisitor? Handler
			{
				get => s_typeVisitorCache[typeof(T)];
				set
				{
					if (value != null)
					{
						s_typeVisitorCache.SetItem(typeof(T), value);
					}
					else
					{
						s_typeVisitorCache.Remove(typeof(T));
					}
				}
			}
		}

		#region Type Writers ...

		private static readonly QuasiImmutableCache<Type, CrystalJsonTypeVisitor> s_typeVisitorCache = new(TypeEqualityComparer.Default);

		/// <summary>Return a visitor that is able to serialize instances of the specified type</summary>
		/// <param name="type">Type as declared in the parent (compile time) or actual instance type (at runtime)</param>
		/// <param name="atRuntime"><see langword="false"/> when performing the initial mapping (compile time), <see langword="true"/> when calling at runtime with the actual instance type</param>
		public static CrystalJsonTypeVisitor GetVisitorForType(Type type, bool atRuntime = false)
		{
			if (!CrystalJson.IsReflectionSupported) throw new JsonReflectionDisabledException(type);

			bool cacheable = !atRuntime || type.IsConcrete();

			if (cacheable)
			{ // we can cache the visitor for this type
			  //TODO: handle a different cache between atRuntime == true/false ?
			  //note: currently, the only ones that call with atRuntime==true are VisitObjectAtRuntime and VisitInterfaceAtRuntime
				return s_typeVisitorCache.GetOrAdd(type, CreateVisitorForType, atRuntime);
			}

			// Cannot be cached, will be created everytime... :/
			return CreateVisitorForType(type, true);
		}

		/// <summary>Create a new visitor for the specified type</summary>
		/// <param name="type">Type as declared in the parent (compile time) or actual instance type (at runtime)</param>
		/// <param name="atRuntime"><see langword="false"/> when performing the initial mapping (compile time), <see langword="true"/> when calling at runtime with the actual instance type</param>
		/// <returns>Delegate that can convert instances of this type into JSON</returns>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor CreateVisitorForType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods | DynamicallyAccessedMemberTypes.Interfaces)] Type type, bool atRuntime)
		{
			//	Type		Primitive	ValueType	Class	Enum	Interface
			// string		   _           _          X       _
			// int32, bool     X           X          _       _
			// decimal         _           X          _       _
			// enums           _           X          _       X
			// DateTime        _           X          _       _
			// TimeSpan        _           X          _       _
			// structs         _           X          _       _
			// classes         _           _          X       _
			// T[]             _           _          X       _		IEnumerable<T>
			// Dictionary<K,V> _           _          X       _		ICollection<KeyValuePair<K,V>>
			// dynamic         _           _          X       _		IDictionary<string, object>
			// interface	   _           _          ?       _

			if (typeof(string) == type)
			{
				return VisitStringInternal;
			}

			if (type.IsPrimitive)
			{ // Only for base types of the CLR (bool, int, double, char, ...)
				return CreateVisitorForPrimitiveType(type);
			}

			var nullableType = Nullable.GetUnderlyingType(type);
			if (nullableType != null)
			{ // This is a Nullable<T> types, we will use a dedicated wrapper
				return CreateVisitorForNullableType(type, nullableType);
			}

			if (typeof(object) == type || type.IsAbstract)
			{
				// If a class/struct declares a member with type "object" or an interface, we will need to perform a lookup AT RUNTIME with the actuel instance type !
				// ie: the first visitor will call value.GetType() everytime, and will have to look up the specialized visitor that will be used for this specific instance
				if (atRuntime)
				{ // type == typeof(object), this is an empty singleton object
					return static (_, _, _, writer) => { writer.WriteEmptyObject(); };
				}

				return VisitObjectAtRuntime;
			}

			// a [JsonConverter(typeof(...))] declared on the type itself wins over duck-typed methods and interfaces (same precedence as STJ)
			var visitor = CrystalJsonTypeResolver.TryGetAttributeConverterVisitor(type);
			if (visitor != null)
			{
				return visitor;
			}

			// a .NET 11 union serializes its active case value untagged; the [Union] attribute wins over duck-typing, same as STJ
			if (CrystalJsonTypeResolver.IsUnionType(type))
			{
				return CreateVisitorForUnionType(type);
			}

			// If the type has a static "JsonSerialize(...)", we defer to it (aka "duck typing")
			visitor = TryGetSerializeMethodVisitor(type);
			if (visitor != null)
			{
				return visitor;
			}

			// If the type implements IJsonSerializable, we defer to it
			if (type.IsAssignableTo<IJsonSerializable>())
			{
				return VisitJsonSerializable;
			}

			// If the type has a static "JsonPack(...)", we can also use it (though it is less performant because it will first create a JsonValue that then will be serialized)
			visitor = TryGetBindableMethodVisitor(type);
			if (visitor != null)
			{
				return visitor;
			}

			// If the type implements IJsonPackable, we can also use it (though it is less performant because it will first create a JsonValue that then will be serialized)
			if (type.IsAssignableTo<IJsonPackable>())
			{
				return VisitJsonPackable;
			}

			if (type.IsValueType)
			{ // Structs, DateTime, Enums, decimal, ...
				return CreateVisitorForValueType(type);
			}

			// Reference Types (string, classes, ...)

			if (type.IsAssignableTo<System.Xml.XmlNode>())
			{ // XML node
				return static (v, _, _, writer) => writer.WriteValue(((System.Xml.XmlNode?) v)?.OuterXml);
			}

			if (type.IsAssignableTo<System.Collections.IEnumerable>())
			{ // non-generic collection
				return CreateVisitorForEnumerableType(type);
			}

			if (type.IsInterface)
			{ // for interfaces, we need to perform a lookup at runtime for each instance
				if (atRuntime)
				{ //BUGBUG: this should not be possible for concrete instances!
					return static (_, _, _, writer) => writer.WriteEmptyObject();
				}

				return VisitInterfaceAtRuntime;
			}

			#region Common Class Types...

			if (typeof(System.Text.StringBuilder) == type)
			{
				return static (v, _, _, writer) => writer.WriteValue(v as System.Text.StringBuilder);
			}

			if (typeof(System.Net.IPAddress).IsAssignableFrom(type)) // IPAddress.Loopback is an instance of a derived class
			{
				return static (v, _, _, writer) => writer.WriteValue(v as System.Net.IPAddress);
			}

			if (typeof(System.Version) == type)
			{
				return static (v, _, _, writer) => writer.WriteValue(v as System.Version);
			}

			if (typeof(System.Uri) == type)
			{
				return static (v, _, _, writer) => writer.WriteValue(v as System.Uri);
			}

			// There are multiple derived types for DateTimeZone, we have to call IsAssignableFrom(...) instead of comparing the type
			if (typeof(NodaTime.DateTimeZone).IsAssignableFrom(type))
			{
				return static (v, _, _, writer) => writer.WriteValue(v as NodaTime.DateTimeZone);
			}

			if (typeof(Type).IsAssignableFrom(type))
			{
				return static (v, _, _, writer) => writer.WriteValue(((JsonString) JsonString.Return((Type) v!)).Value);
			}

			if (typeof(Task).IsAssignableFrom(type))
			{ // we don't allow serializing Task and Task<T>
				return CreateVisitorForTaskLikeType(type);
			}

			if (CrystalJsonDataContract.IsTupleClass(type))
			{
				return static (v, dt, rt, writer) =>
				{
					if (v is not null && writer.Settings.DataContractValues)
					{ // '{ "m_Item1": .., "m_Item2": .. }'
						CrystalJsonDataContract.WriteTuple(writer, v);
					}
					else
					{ // '{ "Item1": .., "Item2": .. }'
						VisitCustomClassOrStruct(v, dt, rt, writer);
					}
				};
			}

			#endregion

			// class ?
			return VisitCustomClassOrStruct;
		}

		private static void VisitStringInternal(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			writer.WriteValue(value as string);
		}

		/// <summary>Create a visitor for a .NET 11 union type, writing the active case value untagged.</summary>
		/// <remarks>A union stores its active case in the public <c>object? Value</c> property (the IUnion contract, present
		/// on every union). This reads that value and serializes it by its runtime type, with no envelope and no <c>$type</c>,
		/// matching System.Text.Json. Reading <c>Value</c> by reflection avoids a compile-time reference to <c>IUnion</c>, so
		/// the same code runs on every target framework, including the ones where the union marker is polyfilled.</remarks>
		[RequiresUnreferencedCode("This uses reflection over the union's case types; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor CreateVisitorForUnionType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type)
		{
			var valueProperty = type.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
			if (valueProperty is null || !valueProperty.CanRead)
			{
				throw new InvalidOperationException($"Type '{type.Name}' is marked as a union but does not expose a readable public 'Value' property.");
			}

			return (value, _, _, writer) =>
			{
				if (value is null)
				{
					writer.WriteNull(); // "null"
					return;
				}

				var active = valueProperty.GetValue(value);
				VisitObjectAtRuntime(active, typeof(object), null, writer);
			};
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor? TryGetSerializeMethodVisitor([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type)
		{
			//Duck Typing: we recognize the following patterns
			// - static JsonSerialize(T, CrystalJsonWriter) => JsonValue (or derived type)
			// - instance.JsonSerialize(CrystalJsonWriter) => JsonValue (or derived type)

			// First look for a static method
			var staticMethod = type.GetMethod("JsonSerialize", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy);
			if (staticMethod != null)
			{ // create a writer that will call Type.JsonSerialize(instance, ...)
				return CreateVisitorForStaticSerializableMethod(type, staticMethod);
			}

			// Then look for an instance method
			var instanceMethod = type.GetMethod("JsonSerialize", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy);
			if (instanceMethod != null)
			{ // create a writer that will call instance.JsonSerialize(...)
				return CreateVisitorForInstanceSerializableMethod(type, instanceMethod);
			}

			return null;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor? TryGetBindableMethodVisitor([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type type)
		{
			//Duck Typing: we recognize the following patterns
			// - static JsonPack(T instance, ...) => JsonValue (ou derived type)
			// - instance.JsonPack(...) => JsonValue (ou derived type)

			// First look for a static method
			var staticMethod = type.GetMethod("JsonPack", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy);
			if (staticMethod != null)
			{ // create a writer that will call Type.JsonPack(instance, ...)
				return CreateVisitorForStaticBindableMethod(type, staticMethod);
			}
			// Then look for an instance method
			var instanceMethod = type.GetMethod("JsonPack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy);
			if (instanceMethod != null)
			{ // create a writer that will call instance.JsonPack(...)
				return CreateVisitorForInstanceBindableMethod(type, instanceMethod);
			}

			return null;
		}

		/// <summary>Create a visitor for a BCL primitive type (int, bool, char, ...)</summary>
		/// <param name="type">Primitive type (Int32, Boolean, Single, ...)</param>
		/// <returns>Delegate that can serialize values of this type into JSON</returns>
		private static CrystalJsonTypeVisitor CreateVisitorForPrimitiveType(Type type)
		{
			if (typeof (bool) == type)
			{ // Boolean
				return (v, _, _, writer) => writer.WriteValue((bool) v!);
			}
			if (typeof(byte) == type)
			{ // UInt8
				return (v, _, _, writer) => writer.WriteValue((int) (byte) v!);
			}
			if (typeof(sbyte) == type)
			{ // Int8
				return (v, _, _, writer) => writer.WriteValue((sbyte) v!);
			}
			if (typeof (short) == type)
			{ // Int16
				return (v, _, _, writer) => writer.WriteValue((short) v!);
			}
			if (typeof (ushort) == type)
			{ // UInt16
				return (v, _, _, writer) => writer.WriteValue((uint) (ushort) v!);
			}
			if (typeof (int) == type)
			{ // Int32
				return (v, _, _, writer) => writer.WriteValue((int) v!);
			}
			if (typeof (uint) == type)
			{ // Int32
				return (v, _, _, writer) => writer.WriteValue((uint) v!);
			}
			if (typeof (long) == type)
			{ // Int64
				return (v, _, _, writer) => writer.WriteValue((long) v!);
			}
			if (typeof (ulong) == type)
			{ // Int64
				return (v, _, _, writer) => writer.WriteValue((ulong) v!);
			}
			if (typeof (float) == type)
			{ // Single
				return (v, _, _, writer) => writer.WriteValue((float) v!);
			}
			if (typeof (double) == type)
			{ // Double
				return (v, _, _, writer) => writer.WriteValue((double) v!);
			}
			if (typeof (char) == type)
			{ // char
				return (v, _, _, writer) => writer.WriteValue((char) v!);
			}

			if (type.IsAssignableTo<IConvertible>())
			{ // the type can convert itself into a string
				return (v, _, _, writer) => writer.WriteRaw(((IConvertible) v!).ToString(CultureInfo.InvariantCulture));
			}

			// fallback for less common types that don't have a dedicated writer
			return (v, _, _, writer) => writer.WriteRaw(v!.ToString()!);
		}

		/// <summary>Create a visitor for <c>Nullable&lt;T&gt;</c> (int?, bool?, TimeSpan?, Enum?, ...)</summary>
		/// <returns>Delegate that can serialize values of this type into JSON</returns>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor CreateVisitorForNullableType(Type type, Type? realType)
		{
			realType ??= Nullable.GetUnderlyingType(type) ?? throw new InvalidOperationException("Could not get underlying type for " + type.GetFriendlyName());
			var visitor = GetVisitorForType(realType, atRuntime: false);
			if (visitor == null) throw CrystalJson.Errors.Serialization_DoesNotKnowHowToSerializeNullableType(type);

			return (v, _, r, writer) =>
			{
				if (v == null)
					writer.WriteNull(); // "null"
				else
					visitor(v, realType, r, writer);
			};
		}

		/// <summary>Create a visitor for <c>KeyValuePair&lt;TKey, TValue&gt;</c></summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeVisitor CreateVisitorForKeyValuePairType(Type type)
		{
			var args = type.GetGenericArguments();
			if (args.Length != 2) throw new InvalidOperationException("Type must be a KeyValuePair<K,V>");

			// depending on the type of the key, we have specialized implementation that are more optimized
			MethodInfo method;
			if (args[0] == typeof(string))
			{
				if (args[1] == typeof(string))
				{ // string keys and values
					method = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitStringKeyStringValuePair), BindingFlags.Static | BindingFlags.NonPublic)!;
					if (method == null) throw new InvalidOperationException("Missing method CrystalJsonVisitor.VisitStringKeyStringValuePair()");
				}
				else
				{ // optimized implementation for KV<string, T>
					var gen = typeof (CrystalJsonVisitor).GetMethod(nameof(VisitStringKeyValuePair), BindingFlags.Static | BindingFlags.NonPublic);
					if (gen== null) throw new InvalidOperationException("Missing method CrystalJsonVisitor.VisitStringKeyValuePair<V>()");
					method  = gen.MakeGenericMethod(args[1]);
				}
			}
			else if (args[0] == typeof(int))
			{ // optimized implementation for KV<int, T>
				var gen = typeof (CrystalJsonVisitor).GetMethod(nameof(VisitInt32KeyValuePair), BindingFlags.Static | BindingFlags.NonPublic);
				if (gen== null) throw new InvalidOperationException("Missing method CrystalJsonVisitor.VisitInt32KeyValuePair<K,V>()");
				method  = gen.MakeGenericMethod(args[1]);
			}
			else
			{ // generic implementation for KV<TK, TV>
				var gen = typeof (CrystalJsonVisitor).GetMethod(nameof(VisitKeyValuePair), BindingFlags.Static | BindingFlags.NonPublic);
				if (gen== null) throw new InvalidOperationException("Missing method CrystalJsonVisitor.VisitKeyValuePair<K,V>()");
				method  = gen.MakeGenericMethod(args);
			}
			return (CrystalJsonTypeVisitor) method.CreateDelegate(typeof (CrystalJsonTypeVisitor));
		}

		[UsedImplicitly]
		private static void VisitInt32KeyValuePair<TValue>(object? value, Type _, Type? __, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var kvp = (KeyValuePair<int, TValue>) value;
			if (writer.Settings.DataContractValues)
			{ // '{ "key": KEY, "value": VALUE }'
				CrystalJsonDataContract.WriteKeyValuePair(writer, kvp.Key, kvp.Value);
				return;
			}

			// '[ KEY, VALUE ]'
			writer.WriteInlinePair<TValue>(kvp.Key, kvp.Value);
		}

		[UsedImplicitly]
		private static void VisitStringKeyStringValuePair(object? value, Type _, Type? __, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var kvp = (KeyValuePair<string, string>) value;
			if (writer.Settings.DataContractValues)
			{ // '{ "key": KEY, "value": VALUE }'
				CrystalJsonDataContract.WriteKeyValuePair(writer, kvp.Key, kvp.Value);
				return;
			}

			// '[ KEY, VALUE ]'
			writer.WriteInlinePair(kvp.Key, kvp.Value);
		}

		[UsedImplicitly]
		private static void VisitStringKeyValuePair<TValue>(object? value, Type _, Type? __, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var kvp = (KeyValuePair<string, TValue>) value;
			if (writer.Settings.DataContractValues)
			{ // '{ "key": KEY, "value": VALUE }'
				CrystalJsonDataContract.WriteKeyValuePair(writer, kvp.Key, kvp.Value);
				return;
			}

			// '[ KEY, VALUE ]'
			writer.WriteInlinePair<TValue>(kvp.Key, kvp.Value);
		}

		[UsedImplicitly]
		private static void VisitKeyValuePair<TKey, TValue>(object? value, Type _, Type? __, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var kvp = (KeyValuePair<TKey, TValue>) value;
			if (writer.Settings.DataContractValues)
			{ // '{ "key": KEY, "value": VALUE }'
				CrystalJsonDataContract.WriteKeyValuePair(writer, kvp.Key, kvp.Value);
				return;
			}

			// '[ KEY, VALUE ]'
			var state = writer.BeginArray();
			{
				writer.WriteHeadSeparator();
				VisitValue<TKey>(kvp.Key, writer);
				writer.WriteTailSeparator();
				VisitValue<TValue>(kvp.Value, writer);
			}
			writer.EndArray(state);
		}

		private static readonly JsonEncodedPropertyName s_pairKeyName = new("Key");

		private static readonly JsonEncodedPropertyName s_pairValueName = new("Value");

		/// <summary>Returns the text form of a key that is written as <c>null</c> when it is a value</summary>
		/// <returns>Text of the key if it is an empty identifier, such as <see cref="Guid.Empty"/>. Otherwise, <see langword="null"/>.</returns>
		private static string? GetEmptyKeyLiteral<TKey>(TKey key) => key switch
		{
			Guid x => x == Guid.Empty ? x.ToString() : null,
			Uuid128 x => x == Uuid128.Empty ? x.ToString() : null,
			Uuid96 x => x == Uuid96.Empty ? x.ToString() : null,
			Uuid80 x => x == Uuid80.Empty ? x.ToString() : null,
			Uuid64 x => x == Uuid64.Empty ? x.ToString() : null,
			_ => null
		};

		/// <summary>Visit a typed dictionary using the legacy DataContractJsonSerializer output shape: <c>[ { "Key": ..., "Value": ... }, ... ]</c></summary>
		/// <remarks>Used when <see cref="CrystalJsonSettings.DictionariesAsPairArrays"/> is set (interop with clients that cannot read a JSON object map)</remarks>
		private static void VisitDictionaryAsPairs<TKey, TValue>(IEnumerable<KeyValuePair<TKey, TValue>> items, CrystalJsonWriter writer)
		{
			var state = writer.BeginArray();
			bool first = true;
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kvp in items)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				if (first) { writer.WriteHeadSeparator(); first = false; } else { writer.WriteTailSeparator(); }
				var obj = writer.BeginObject();
				writer.WriteName(s_pairKeyName);
				if (GetEmptyKeyLiteral(kvp.Key) is { } literal) writer.WriteValue(literal); else VisitValue<TKey>(kvp.Key, writer);
				writer.WriteName(s_pairValueName);
				VisitValue<TValue>(kvp.Value, writer);
				writer.EndObject(obj);

				--n;
			}
			writer.EndArray(state);
		}

		/// <summary>Visit a non-generic dictionary using the legacy DataContractJsonSerializer output shape: <c>[ { "Key": ..., "Value": ... }, ... ]</c></summary>
		/// <remarks>Used when <see cref="CrystalJsonSettings.DictionariesAsPairArrays"/> is set (interop with clients that cannot read a JSON object map)</remarks>
		private static void VisitDictionaryAsPairs(IDictionary dictionary, Type keyType, Type valueType, CrystalJsonWriter writer)
		{
			var state = writer.BeginArray();
			bool first = true;
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (DictionaryEntry entry in dictionary)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				if (first) { writer.WriteHeadSeparator(); first = false; } else { writer.WriteTailSeparator(); }
				var obj = writer.BeginObject();
				writer.WriteName(s_pairKeyName);
				if (GetEmptyKeyLiteral(entry.Key) is { } literal) writer.WriteValue(literal); else VisitValue(entry.Key, keyType, writer);
				writer.WriteName(s_pairValueName);
				VisitValue(entry.Value, valueType, writer);
				writer.EndObject(obj);

				--n;
			}
			writer.EndArray(state);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeVisitor CreateVisitorForImmutableArrayType(Type type)
		{
			var args = type.GetGenericArguments();
			if (args.Length != 1) throw new InvalidOperationException("Type must be an ImmutableArray<T>");

			if (args[0] == typeof(byte))
			{ // byte => Base64
				return (v, _, _, w) => w.WriteBuffer(((ImmutableArray<byte>) v!).AsSpan());
			}
			else
			{ // T => array
				var method = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitImmutableArray), BindingFlags.Static | BindingFlags.NonPublic);
				if (method == null) throw new InvalidOperationException("Missing method CrystalJsonVisitor.VisitImmutableArray<T>()");

				// create the concrete version of this method, and convert it into a delegate
				var gen = method.MakeGenericMethod(args);
				return (CrystalJsonTypeVisitor) gen.CreateDelegate(typeof(CrystalJsonTypeVisitor));
			}
		}

		[UsedImplicitly]
		private static void VisitImmutableArray<T>(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer)
		{
			var array = (value != null ? (ImmutableArray<T>) value : default).AsSpan();
			if (array.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			// '[ KEY, VALUE ]'
			var state = writer.BeginArray();
			{
				for (int i = 0; i < array.Length; i++)
				{
					writer.WriteFieldSeparator();
					VisitValue<T>(array[i], writer);
				}
			}
			writer.EndArray(state);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeVisitor CreateVisitorForArraySegmentType(Type type)
		{
			var args = type.GetGenericArguments();
			if (args.Length != 1) throw new InvalidOperationException("Type must be an ArraySegment<T>");

			if (args[0] == typeof(byte))
			{ // byte => Base64
				return (v, dt, rt, w) =>
				{
					if (w.Settings.DataContractValues)
					{ // '{ "_array": [ .. ], "_count": .., "_offset": .. }'
						VisitArraySegment<byte>(v, dt, rt, w);
					}
					else
					{
						w.WriteBuffer(((ArraySegment<byte>) v!).AsSlice());
					}
				};
			}
			else
			{ // T => array
				var method = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitArraySegment), BindingFlags.Static | BindingFlags.NonPublic);
				if (method == null) throw new InvalidOperationException("Missing method CrystalJsonVisitor.VisitArraySegment<T>()");

				// create the concrete version of this method, and convert it into a delegate
				var gen = method.MakeGenericMethod(args);
				return (CrystalJsonTypeVisitor) gen.CreateDelegate(typeof(CrystalJsonTypeVisitor));
			}
		}

		/// <summary>Writes a collection as an object with its private fields</summary>
		internal static void WriteFields<T>(CrystalJsonWriter writer, CrystalJsonDataContract.FieldForm form, IEnumerable<T> value)
		{
			var items = CrystalJsonDataContract.GetFieldItems<T>(form, value);
			var state = CrystalJsonDataContract.BeginFields(writer, form);
			if (items is byte[] bytes)
			{
				CrystalJsonDataContract.WriteBytes(writer, bytes);
			}
			else
			{
				writer.WriteArray<T>(items);
			}
			CrystalJsonDataContract.EndFields(writer, form, items?.Length ?? 0, state);
		}

		[UsedImplicitly]
		private static void VisitArraySegment<T>(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer)
		{
			var array = value != null ? (ArraySegment<T>) value : default;
			if (writer.Settings.DataContractValues)
			{ // '{ "_array": [ .. ], "_count": .., "_offset": .. }'
				WriteFields(writer, CrystalJsonDataContract.FieldForm.Segment, array);
				return;
			}

			if (array.Count == 0)
			{
				if (array.Array == null)
				{
					writer.WriteNull();
				}
				else
				{
					writer.WriteEmptyArray();
				}
				return;
			}

			// '[ KEY, VALUE ]'
			var state = writer.BeginArray();
			{
				for (int i = 0; i < array.Count; i++)
				{
					writer.WriteFieldSeparator();
					VisitValue<T>(array.Array![array.Offset + i], writer);
				}
			}
			writer.EndArray(state);
		}

		/// <summary>Create a visitor for common value types (Datetime, TimeSpan, Guid, struct, enum, ...)</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor CreateVisitorForValueType(Type type)
		{
			if (type == typeof (DateTime))
			{ // DateTime
				return static (v, _, _, writer) => writer.WriteValue((DateTime) v!);
			}

			if (type == typeof (TimeSpan))
			{ // TimeSpan
				return static (v, _, _, writer) => writer.WriteValue((TimeSpan) v!);
			}

			if (type == typeof(System.Numerics.Complex))
			{
				return static (v, dt, rt, writer) =>
				{
					if (writer.Settings.DataContractValues)
					{ // '{ "m_imaginary": .., "m_real": .. }'
						CrystalJsonDataContract.PackComplex((System.Numerics.Complex) v!).JsonSerialize(writer);
					}
					else
					{ // '{ "Real": .., "Imaginary": .., .. }'
						VisitCustomClassOrStruct(v, dt, rt, writer);
					}
				};
			}

			if (type == typeof(System.Numerics.BigInteger))
			{ // integer of any size
				return static (v, _, _, writer) => (writer.Settings.DataContractValues ? CrystalJsonDataContract.PackBigInteger((System.Numerics.BigInteger) v!) : JsonNumber.FromBigInteger((System.Numerics.BigInteger) v!)).JsonSerialize(writer);
			}

			if (type == typeof (Guid))
			{ // Guid
				return static (v, _, _, writer) => writer.WriteValue((Guid) v!);
			}

			if (type == typeof (DateTimeOffset))
			{ // DateTime
				return static (v, _, _, writer) => writer.WriteValue((DateTimeOffset) v!);
			}

			if (type == typeof (decimal))
			{ // decimal
				return static (v, _, _, writer) => writer.WriteValue((decimal) v!);
			}

#if NET5_0_OR_GREATER
			// System.Half does not exist on netstandard2.0
			if (type == typeof(Half))
			{ // 16-bit floating point
				return static (v, _, _, writer) => writer.WriteValue((Half) v!);
			}
#endif

#if NET8_0_OR_GREATER
			if (type == typeof(Int128))
			{ // 128-bit signed integer
				return static (v, _, _, writer) => writer.WriteValue((Int128) v!);
			}

			if (type == typeof(UInt128))
			{ // 128-bit unsigned integer
				return static (v, _, _, writer) => writer.WriteValue((UInt128) v!);
			}
#endif

			if (type == typeof(Uuid48))
			{ // 48-bit UUID, written as an integer
				return static (v, _, _, writer) => writer.WriteValue(((Uuid48) v!).ToUInt64());
			}

			if (type == typeof(Uuid128))
			{ // 128-bit UUID
				return static (v, _, _, writer) => writer.WriteValue((Uuid128) v!);
			}

			if (type == typeof(Uuid96))
			{ // 96-bit UUID
				return static (v, _, _, writer) => writer.WriteValue((Uuid96) v!);
			}

			if (type == typeof(Uuid80))
			{ // 80-bit UUID
				return static (v, _, _, writer) => writer.WriteValue((Uuid80) v!);
			}

			if (type == typeof(Uuid64))
			{ // 64-bit UUID
				return static (v, _, _, writer) => writer.WriteValue((Uuid64) v!);
			}

			if (type == typeof (DateOnly))
			{ // DateOnly
				return static (v, _, _, writer) => writer.WriteValue((DateOnly) v!);
			}

			if (type == typeof (TimeOnly))
			{ // TimeOnly
				return static (v, _, _, writer) => writer.WriteValue((TimeOnly) v!);
			}

			if (type.IsAssignableTo<IVarTuple>())
			{ // Variable-Length Tuple (struct)
				return CreateVisitorForSTupleType(type);
			}

#if !NETSTANDARD2_0
			// System.Runtime.CompilerServices.ITuple is not visible to netstandard2.0
			if (type.IsAssignableTo<ITuple>())
			{ // ValueTuple, Tuple, ...
				return CreateVisitorForITupleType(type);
			}
#else
			// ITuple is not visible to the netstandard2.0 compiler, but the runtime usually carries it: probe dynamically
			if (RuntimeITuple.IsTuple(type))
			{ // ValueTuple, Tuple, ...
				return CreateVisitorForITupleType(type);
			}
#endif

			if (type.IsEnum)
			{ // Enum
				return static (v, _, _, writer) => writer.WriteEnum((Enum) v!);
			}

			if (type == typeof(ValueTask))
			{
				return CreateVisitorForTaskLikeType(type);
			}

			if (type.IsGenericType)
			{
				if (type.IsGenericInstanceOf(typeof (KeyValuePair<,>)))
				{
					return CreateVisitorForKeyValuePairType(type);
				}
				if (type.IsGenericInstanceOf(typeof(ArraySegment<>)))
				{
					return CreateVisitorForArraySegmentType(type);
				}
				if (type.IsGenericInstanceOf(typeof(ValueTask<>)))
				{
					return CreateVisitorForTaskLikeType(type);
				}
				if (type.IsGenericInstanceOf(typeof(ImmutableArray<>)))
				{
					return CreateVisitorForImmutableArrayType(type);
				}
			}

			if (type == typeof(Slice))
			{
				return static (v, _, _, writer) => writer.WriteBuffer((Slice) v!);
			}

			if (type == typeof (System.Drawing.Color))
			{ // Color => we will output the "Name" property of the color
#if NET5_0_OR_GREATER
				return static (v, _, _, writer) => writer.WriteValue(System.Drawing.ColorTranslator.ToHtml((System.Drawing.Color) v!));
#else
				// ColorTranslator is not available on netstandard2.0: emulate ToHtml (named color => name, otherwise #RRGGBB)
				return static (v, _, _, writer) =>
				{
					var color = (System.Drawing.Color) v!;
					writer.WriteValue(color.IsEmpty ? "" : color.IsNamedColor ? color.Name : string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B));
				};
#endif
			}

			#region NodaTime...

			if (type == typeof (NodaTime.Instant))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.Instant) v!);
			}
			if (type == typeof (NodaTime.Duration))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.Duration) v!);
			}
			if (type == typeof (NodaTime.LocalDateTime))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.LocalDateTime) v!);
			}
			if (type == typeof (NodaTime.ZonedDateTime))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.ZonedDateTime) v!);
			}
			if (type == typeof (NodaTime.Offset))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.Offset) v!);
			}
			if (type == typeof (NodaTime.OffsetDateTime))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.OffsetDateTime) v!);
			}
			if (type == typeof (NodaTime.LocalDate))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.LocalDate) v!);
			}
			if (type == typeof (NodaTime.LocalTime))
			{
				return static (v, _, _, writer) => writer.WriteValue((NodaTime.LocalTime) v!);
			}

			#endregion

			// struct ?
			return VisitCustomClassOrStruct;
		}

		private static CrystalJsonTypeVisitor CreateVisitorForTaskLikeType(Type type)
		{
			return (_, dt, rt, _) => throw JsonSerializationException.CannotPackTaskLikeType(rt ?? type);
		}

		/// <summary>Create a visitor for enumerable types (arrays, lists, dictionaries, sets, ...)</summary>
		/// <param name="type">Type that implements IEnumerable</param>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor CreateVisitorForEnumerableType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type)
		{
			var form = CrystalJsonDataContract.GetFieldForm(type);
			if (form == CrystalJsonDataContract.FieldForm.None) return CreateVisitorForItems(type);

			var itemsVisitor = CreateVisitorForItems(type);
			return (v, dt, rt, writer) =>
			{
				if (v is not null && writer.Settings.DataContractValues && !dt.IsInterface)
				{ // '{ "_array": [ .. ], "_size": .. }'
					var items = CrystalJsonDataContract.GetFieldItems(form, (ICollection) v);
					var state = CrystalJsonDataContract.BeginFields(writer, form);
					VisitValue(items, items.GetType(), writer);
					CrystalJsonDataContract.EndFields(writer, form, items.Length, state);
				}
				else
				{ // '[ .. ]'
					itemsVisitor(v, dt, rt, writer);
				}
			};
		}

		/// <summary>Create a visitor that writes the items of a collection as an array, or the entries of a dictionary</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeVisitor CreateVisitorForItems([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type)
		{
			if (type.IsAssignableTo<System.Collections.Specialized.NameObjectCollectionBase>())
			{ // NameValueCollection and friends enumerate their KEYS only: serializing through IEnumerable would silently drop every value
				return (_, _, rt, _) => throw new JsonSerializationException($"Cannot serialize name/value collection of type '{(rt ?? type).GetFriendlyName()}': enumerating it drops the values, convert it to a Dictionary<string, string[]> first.");
			}

			if (type.IsAssignableTo<ICollection<KeyValuePair<string, string?>>>())
			{ // Key/Value store
				return (v, _, _, writer) => VisitStringDictionary(v as ICollection<KeyValuePair<string, string?>>, writer);
			}

			if (type.IsAssignableTo<ICollection<KeyValuePair<string, object?>>>())
			{ // Key/Value store / ExpandoObject
				return (v, _, _, writer) => VisitGenericObjectDictionary(v as ICollection<KeyValuePair<string, object?>>, writer);
			}

			if (type.IsAssignableTo<IVarTuple>())
			{ // Tuple (non struct)
				return CreateVisitorForSTupleType(type);
			}

			if (type.IsAssignableTo<IDictionary>())
			{ // Key/Value store

				if (type.IsGenericType)
				{ // Generic dictionary, we can optimize Dictionary<string, T> with a specialized visitor
					// the type arguments of a derived class can be in a different order
					var args = (type.FindGenericType(typeof(IDictionary<,>)) ?? type).GetGenericArguments();
					if (args.Length == 2)
					{  // Dictionary<string, T>
						var arg0 = args[0];
						var arg1 = args[1];
						if (arg0 == typeof(string))
						{
							return arg1 == typeof(string) ? CreateIDictionaryVisitor_StringKeyAndValue() : CreateIDictionaryVisitor_StringKey(arg1);
						}
						if (arg0 == typeof(int))
						{
							return arg1 == typeof(string) ? CreateIDictionaryVisitor_Int32Key_StringValue() : CreateIDictionaryVisitor_Int32Key(arg1);
						}
						return CreateIDictionaryVisitor(arg0, arg1);
					}
				}
				return CreateIDictionaryVisitor(typeof(object), typeof(object));
			}

			if (GetDictionaryEntriesReader(type) is { } entriesReader)
			{ // a dictionary that only implements the generic interfaces
				return (v, _, _, writer) => VisitDictionaryEntries(v, entriesReader, writer);
			}

			if (type == typeof(byte[]))
			{ // Array of bytes
				return CreateByteBufferVisitor();
			}

			if (type.IsArray)
			{ // generic array: T[]

				if (type.GetArrayRank() != 1)
				{ // multi-dimensional arrays (T[,]) have no JSON representation (same rule as System.Text.Json); jagged arrays (T[][]) are fine
					return (_, _, rt, _) => throw new JsonSerializationException($"Cannot serialize multi-dimensional array of type '{(rt ?? type).GetFriendlyName()}': arrays with more than one dimension have no JSON representation, convert to a jagged array (T[][]) instead.");
				}

				if (type == typeof(string[]))
				{
					return VisitStringArrayInternal;
				}
				if (type == typeof(int[]))
				{
					return VisitInt32ArrayInternal;
				}

				var elemType = type.GetElementType() ?? throw new InvalidOperationException("Failed to get array element type for " + type.Name);
				return CompileGenericVisitorMethod(nameof(VisitArrayInternal), nameof(VisitArray), elemType);
			}

			if (type.IsGenericInstanceOf(typeof(List<>), out var listType))
			{
				if (listType == typeof(List<string>))
				{
					return VisitStringListInternal;
				}
				if (listType == typeof(List<int>))
				{
					return VisitInt32ListInternal;
				}

				// note: read the element type from the closed List<> base: 'type' itself may be a non-generic user subclass (ex: ProductList : List<Product>)
				var elemType = listType.GetGenericArguments()[0];
				return CompileGenericVisitorMethod(nameof(VisitListInternal), nameof(VisitList), elemType);
			}

			if (type.IsAssignableTo<IEnumerable<string>>())
			{ // Sequence of strings
				return (v, _, _, writer) => VisitEnumerableOfString((IEnumerable<string>?) v, writer);
			}

			// is it a generic IEnumerable<T> ?
			if (type.IsGenericType)
			{ // We have a specialized visitor for simple collections with a single generic type argument
				var args = type.GetGenericArguments();
				if (args.Length == 1)
				{
					return CreateIEnumerableVisitor(args[0]);
				}
			}

			// Is it a type that implements IEnumerable<T> as part of its interfaces ?
			var interfaces = type.GetInterfaces();
			if (interfaces.Length > 0)
			{
				// the type may implement multiple interfaces, look for one that is IEnumerable<T
				foreach (var candidate in interfaces)
				{
					if (candidate.IsGenericInstanceOf(typeof(IEnumerable<>)))
					{
						var args = candidate.GetGenericArguments();
						if (args.Length == 1)
						{
							return CreateIEnumerableVisitor(args[0]);
						}
					}
				}
			}

			// non generic collection
			return CreateIEnumerableVisitor(typeof(object));
		}

		private static CrystalJsonTypeVisitor CreateIEnumerableVisitor(Type itemType)
		{
			return (v, _, _, writer) => VisitEnumerable(v as IEnumerable, itemType, writer);
		}

		private static CrystalJsonTypeVisitor CreateIDictionaryVisitor(Type keyType, Type valueType)
		{
			return (v, _, _, writer) => VisitDictionary((IDictionary?) v, keyType, valueType, writer);
		}

		private static CrystalJsonTypeVisitor CreateIDictionaryVisitor_StringKeyAndValue()
		{
			return (v, _, _, writer) => VisitDictionary_StringKeyAndValue((IDictionary<string, string?>?) v , writer);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor CreateIDictionaryVisitor_StringKey(Type valueType)
		{
			var visitor = GetVisitorForType(valueType, atRuntime: false);
			return (v, _, _, writer) => VisitDictionary_StringKey(v as IDictionary, valueType, visitor, writer);
		}
		
		private static CrystalJsonTypeVisitor CreateIDictionaryVisitor_Int32Key_StringValue()
		{
			return (v, _, _, writer) => VisitDictionary_Int32Key_StringValue((IDictionary<int, string?>?) v, writer);
		}
		
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeVisitor CreateIDictionaryVisitor_Int32Key(Type valueType)
		{
			var visitor = GetVisitorForType(valueType, atRuntime: false);
			return (v, _, _, writer) => VisitDictionary_Int32Key(v as IDictionary, valueType, visitor, writer);
		}
		
		private static CrystalJsonTypeVisitor CreateByteBufferVisitor()
		{
			return (v, _, _, writer) => writer.WriteBuffer(v as byte[]);
		}

		/// <summary>Create a visitor for a type that follows the JsonSerializable static pattern</summary>
		private static CrystalJsonTypeVisitor CreateVisitorForStaticSerializableMethod(Type type, MethodInfo method)
		{
			Contract.Debug.Requires(type != null && method != null);
			var parameters = method.GetParameters();
			// We accept:
			// - void TValue.JsonSerialize(TValue value, CrystalJsonWriter writer)
			if (parameters.Length != 2) throw CrystalJson.Errors.Serialization_StaticJsonSerializeMethodInvalidSignature(type, method);
			var prmType = parameters[0].ParameterType;
			if (!type.IsAssignableFrom(prmType)) throw CrystalJson.Errors.Serialization_StaticJsonSerializeMethodInvalidFirstParam(type, method, prmType);
			if (parameters[1].ParameterType != typeof(CrystalJsonWriter)) throw CrystalJson.Errors.Serialization_StaticJsonSerializeMethodInvalidSecondParam(type, method, prmType);

			var prmValue = Expression.Parameter(typeof(object), "v");
			var prmDeclaringType = Expression.Parameter(typeof(Type), "dt");
			var prmRuntimeType = Expression.Parameter(typeof(Type), "rt");
			var prmWriter = Expression.Parameter(typeof(CrystalJsonWriter), "w");
			var castedValue = prmValue.CastFromObject(prmType);
			var body = Expression.Call(method, castedValue, prmWriter);
			return Expression.Lambda<CrystalJsonTypeVisitor>(body, true, prmValue, prmDeclaringType, prmRuntimeType, prmWriter).Compile();
		}

		/// <summary>Create a visitor for a type that follows the JsonSerializable instance pattern</summary>
		private static CrystalJsonTypeVisitor CreateVisitorForInstanceSerializableMethod(Type type, MethodInfo method)
		{
#if DEBUG_JSON_CONVERTER
			Debug.WriteLine("CrystalJsonConverter.CreateConverterForStaticSerializable(" + type + ", " + method + ")");
#endif
			var parameters = method.GetParameters();
			// we accept:
			// - (TValue value).JsonSerialize(CrystalJsonWriter writer)
			if (parameters.Length != 1 || parameters[0].ParameterType != typeof (CrystalJsonWriter)) throw new InvalidOperationException($"Instance serialization method must take a single parameter of type '{nameof(CrystalJsonWriter)}'."); //TODO

			var prmValue = Expression.Parameter(typeof(object), "value");
			var prmDeclaringType = Expression.Parameter(typeof(Type), "declaringType");
			var prmRuntimeType = Expression.Parameter(typeof(Type), "runtimeType");
			var prmWriter = Expression.Parameter(typeof(CrystalJsonWriter), "writer");
			var castedValue = prmValue.CastFromObject(type);
			Expression body = Expression.Call(castedValue, method, prmWriter);

			if (!type.IsValueType)
			{ // a null instance is written as "null"
				body = Expression.IfThenElse(
					Expression.ReferenceEqual(prmValue, Expression.Constant(null)),
					Expression.Call(prmWriter, typeof(CrystalJsonWriter).GetMethod(nameof(CrystalJsonWriter.WriteNull), Type.EmptyTypes)!),
					body
				);
			}
			return Expression.Lambda<CrystalJsonTypeVisitor>(body, [ prmValue, prmDeclaringType, prmRuntimeType, prmWriter ]).Compile();
		}


		/// <summary>Create a visitor for a types that follows the JsonPack static pattern</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeVisitor CreateVisitorForStaticBindableMethod(Type type, MethodInfo method)
		{
			Contract.Debug.Requires(type != null && method != null);
			var parameters = method.GetParameters();
			// we accept:
			// - TValue.JsonPack(TValue value, CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver)
			if (parameters.Length != 3) throw CrystalJson.Errors.Serialization_StaticJsonSerializeMethodInvalidSignature(type, method);
			var prmType = parameters[0].ParameterType;
			if (!type.IsAssignableFrom(prmType)) throw CrystalJson.Errors.Serialization_StaticJsonSerializeMethodInvalidFirstParam(type, method, prmType);
			if (parameters[1].ParameterType != typeof(CrystalJsonSettings)) throw CrystalJson.Errors.Serialization_StaticJsonSerializeMethodInvalidSecondParam(type, method, prmType);

			var prmWriter = Expression.Parameter(typeof(CrystalJsonWriter), "w");
			var prmValue = Expression.Parameter(typeof(object), "v");
			var prmDeclaringType = Expression.Parameter(typeof(Type), "dt"); //NOT USED?
			var prmRuntimeType = Expression.Parameter(typeof(Type), "rt"); //NOT USED?
			var varSettings = Expression.Property(prmWriter, nameof(CrystalJsonWriter.Settings));
			var varResolver = Expression.Property(prmWriter, nameof(CrystalJsonWriter.Resolver));
			var castedValue = prmValue.CastFromObject(prmType);
			// body = (Type).JsonPack(instance, settings, resolver)
			var body = Expression.Call(method, castedValue, varSettings, varResolver);

			// body = (Type).JsonPack(instance, settings, resolver).JsonSerialize(writer)
			body = Expression.Call(body, nameof(JsonValue.JsonSerialize), null, prmWriter);

			var lambda = Expression.Lambda<CrystalJsonTypeVisitor>(body, true, [ prmValue, prmDeclaringType, prmRuntimeType, prmWriter ]);
			return lambda.Compile();
		}

		/// <summary>Create a visitor for a types that follows the JsonPack instance pattern</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeVisitor CreateVisitorForInstanceBindableMethod(Type type, MethodInfo method)
		{
#if DEBUG_JSON_CONVERTER

			Debug.WriteLine("CrystalJsonConverter.CreateVisitorForInstanceBindableMethod(" + type + ", " + method + ")");
#endif
			Contract.Debug.Requires(type != null && method != null && !method.IsStatic);

			var parameters = method.GetParameters();
			// we accept: (TValue value).JsonPack(CrystalJsonSettings settings, ICrystalJsonTypeResolver resolver)
			if (parameters.Length != 2) throw CrystalJson.Errors.Serialization_InstanceJsonPackMethodInvalidSignature(type, method);
			if (parameters[0].ParameterType != typeof(CrystalJsonSettings)) throw new InvalidOperationException($"First parameter must be a {nameof(CrystalJsonSettings)}"); //TODO
			if (parameters[1].ParameterType != typeof(ICrystalJsonTypeResolver)) throw new InvalidOperationException($"Second parameter must be a {nameof(ICrystalJsonTypeResolver)}"); //TODO

			var prmWriter = Expression.Parameter(typeof(CrystalJsonWriter), "writer");
			var prmValue = Expression.Parameter(typeof(object), "value");
			var prmDeclaringType = Expression.Parameter(typeof(Type), "declaringType"); //NOT USED?
			var prmRuntimeType = Expression.Parameter(typeof(Type), "runtimeType"); //NOT USED?
			var varSettings = Expression.Property(prmWriter, nameof(CrystalJsonWriter.Settings));
			var varResolver = Expression.Property(prmWriter, nameof(CrystalJsonWriter.Resolver));

			var castedValue = prmValue.CastFromObject(type);
			// body = (instance)?.JsonPack(settings, resolver) ?? JsonNull.Null
			Expression body = Expression.Call(castedValue, method, varSettings, varResolver);

			// body = ((instance)?.JsonPack(settings, resolver) ?? JsonNull.Null).JsonSerialize(writer)

			body = Expression.Condition(
				Expression.Equal(prmValue, Expression.Default(type)),
				Expression.Constant(JsonNull.Missing, typeof(JsonValue)),
				body
			);

			body = Expression.Call(body, nameof(JsonValue.JsonSerialize), null, prmWriter);

			var lambda = Expression.Lambda<CrystalJsonTypeVisitor>(body, [ prmValue, prmDeclaringType, prmRuntimeType, prmWriter ]);
			return lambda.Compile();
		}

		#endregion

		#region Custom Serializers...

		/// <summary>Visit a generic value</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static void VisitValue<T>(T? value, CrystalJsonWriter writer)
		{
			#region <JIT_HACK>
#if !DEBUG
			if (!writer.Settings.IsCanonicalOutput)
			{
				if (default(T) is not null)
				{
					if (typeof(T) == typeof(bool)) { writer.WriteValue((bool) (object) value!); return; }
					if (typeof(T) == typeof(char)) { writer.WriteValue((char) (object) value!); return; }
					if (typeof(T) == typeof(int)) { writer.WriteValue((int) (object) value!); return; }
					if (typeof(T) == typeof(long)) { writer.WriteValue((long) (object) value!); return; }
					if (typeof(T) == typeof(uint)) { writer.WriteValue((uint) (object) value!); return; }
					if (typeof(T) == typeof(ulong)) { writer.WriteValue((ulong) (object) value!); return; }
					if (typeof(T) == typeof(double)) { writer.WriteValue((double) (object) value!); return; }
					if (typeof(T) == typeof(float)) { writer.WriteValue((float) (object) value!); return; }
					if (typeof(T) == typeof(Guid)) { writer.WriteValue((Guid) (object) value!); return; }
					if (typeof(T) == typeof(Uuid128)) { writer.WriteValue((Uuid128) (object) value!); return; }
					if (typeof(T) == typeof(Uuid96)) { writer.WriteValue((Uuid96) (object) value!); return; }
					if (typeof(T) == typeof(Uuid80)) { writer.WriteValue((Uuid80) (object) value!); return; }
					if (typeof(T) == typeof(Uuid64)) { writer.WriteValue((Uuid64) (object) value!); return; }
					if (typeof(T) == typeof(TimeSpan)) { writer.WriteValue((TimeSpan) (object) value!); return; }
					if (typeof(T) == typeof(DateTime)) { writer.WriteValue((DateTime) (object) value!); return; }
					if (typeof(T) == typeof(DateTimeOffset)) { writer.WriteValue((DateTimeOffset) (object) value!); return; }
					if (typeof(T) == typeof(DateOnly)) { writer.WriteValue((DateOnly) (object) value!); return; }
					if (typeof(T) == typeof(TimeOnly)) { writer.WriteValue((TimeOnly) (object) value!); return; }
					if (typeof(T) == typeof(NodaTime.Duration)) { writer.WriteValue((NodaTime.Duration) (object) value!); return; }
					if (typeof(T) == typeof(NodaTime.Instant)) { writer.WriteValue((NodaTime.Instant) (object) value!); return; }
#if NET5_0_OR_GREATER
					if (typeof(T) == typeof(Half)) { writer.WriteValue((Half) (object) value!); return; }
#endif
#if NET8_0_OR_GREATER
					if (typeof(T) == typeof(Int128)) { writer.WriteValue((Int128) (object) value!); return; }
					if (typeof(T) == typeof(UInt128)) { writer.WriteValue((UInt128) (object) value!); return; }
#endif
				}
				else
				{
					if (typeof(T) == typeof(bool?)) { writer.WriteValue((bool?) (object?) value); return; }
					if (typeof(T) == typeof(char?)) { writer.WriteValue((char?) (object?) value); return; }
					if (typeof(T) == typeof(int?)) { writer.WriteValue((int?) (object?) value); return; }
					if (typeof(T) == typeof(long?)) { writer.WriteValue((long?) (object?) value); return; }
					if (typeof(T) == typeof(uint?)) { writer.WriteValue((uint?) (object?) value); return; }
					if (typeof(T) == typeof(ulong?)) { writer.WriteValue((ulong?) (object?) value); return; }
					if (typeof(T) == typeof(double?)) { writer.WriteValue((double?) (object?) value); return; }
					if (typeof(T) == typeof(float?)) { writer.WriteValue((float?) (object?) value); return; }
					if (typeof(T) == typeof(Guid?)) { writer.WriteValue((Guid?) (object?) value); return; }
					if (typeof(T) == typeof(Uuid128?)) { writer.WriteValue((Uuid128?) (object?) value); return; }
					if (typeof(T) == typeof(Uuid96?)) { writer.WriteValue((Uuid96?) (object?) value); return; }
					if (typeof(T) == typeof(Uuid80?)) { writer.WriteValue((Uuid80?) (object?) value); return; }
					if (typeof(T) == typeof(Uuid64?)) { writer.WriteValue((Uuid64?) (object?) value); return; }
					if (typeof(T) == typeof(TimeSpan?)) { writer.WriteValue((TimeSpan?) (object?) value); return; }
					if (typeof(T) == typeof(DateTime?)) { writer.WriteValue((DateTime?) (object?) value); return; }
					if (typeof(T) == typeof(DateTimeOffset?)) { writer.WriteValue((DateTimeOffset?) (object?) value); return; }
					if (typeof(T) == typeof(DateOnly?)) { writer.WriteValue((DateOnly?) (object?) value); return; }
					if (typeof(T) == typeof(TimeOnly?)) { writer.WriteValue((TimeOnly?) (object?) value); return; }
					if (typeof(T) == typeof(NodaTime.Duration?)) { writer.WriteValue((NodaTime.Duration?) (object?) value); return; }
					if (typeof(T) == typeof(NodaTime.Instant?)) { writer.WriteValue((NodaTime.Instant?) (object?) value); return; }
#if NET5_0_OR_GREATER
					if (typeof(T) == typeof(Half?)) { writer.WriteValue((Half?) (object?) value); return; }
#endif
#if NET8_0_OR_GREATER
					if (typeof(T) == typeof(Int128?)) { writer.WriteValue((Int128?) (object?) value!); return; }
					if (typeof(T) == typeof(UInt128?)) { writer.WriteValue((UInt128?) (object?) value!); return; }
#endif
				}
			} // !IsCanonicalOutput

#endif
			#endregion </JIT_HACK>

			if (value == null)
			{ // "null"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.IsCanonicalOutput && value is not JsonValue)
			{ // canonical output is produced from the DOM: pack first, then write (sorted members, normalized numbers)
				JsonValue.FromValue<T>(value, writer.Settings, writer.Resolver).JsonSerialize(writer);
				return;
			}

			if (value is string s)
			{
				writer.WriteValue(s);
				return;
			}

			if (value is JsonValue j)
			{
				j.JsonSerialize(writer);
				return;
			}

			Type type = value.GetType();
			if (writer.Resolver.TryGetConverterFor<T>(out var converter))
			{
				converter.Serialize(writer, value);
				return;
			}

			var visitor = GetVisitorForType(type);
			if (visitor == null) throw CrystalJson.Errors.Serialization_DoesNotKnowHowToSerializeType(type);
			visitor(value, typeof(T), type, writer);
		}

		/// <summary>Visits a value whose type derives from its declared type, like a member or an item with this declared type</summary>
		internal static void VisitDerivedValue(object value, Type declaredType, CrystalJsonWriter writer)
		{
			var type = value.GetType();
			if (writer.Settings.IsCanonicalOutput || (writer.Resolver.TryGetConverterFor(type, out var converter) && converter is not IRuntimeJsonConverter))
			{
				VisitValue(value, declaredType, writer);
				return;
			}

			if (!CrystalJson.IsReflectionSupported) throw new JsonReflectionDisabledException(type);

			// the declared type selects the visitor, and the runtime type selects the members
			var visitor = GetVisitorForType(declaredType) ?? throw CrystalJson.Errors.Serialization_DoesNotKnowHowToSerializeType(declaredType);
			visitor(value, declaredType, type, writer);
		}

		/// <summary>Visit a boxed value (Primitive, ValueType, Class, Struct, ...)</summary>
		/// <param name="value">Value that needs to be serialized (could be of any type)</param>
		/// <param name="declaredType">Type of this value as declared in the containing type, or null if unknown or top-level</param>
		/// <param name="writer">Serialization context</param>
		public static void VisitValue(object? value, Type declaredType, CrystalJsonWriter writer)
		{
			if (value == null)
			{ // "null"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.IsCanonicalOutput && value is not JsonValue)
			{ // canonical output is produced from the DOM: pack first, then write (sorted members, normalized numbers)
				JsonValue.FromValue(value, declaredType, writer.Settings, writer.Resolver).JsonSerialize(writer);
				return;
			}

			if (value is string s)
			{
				writer.WriteValue(s);
				return;
			}

			if (value is JsonValue j)
			{
				j.JsonSerialize(writer);
				return;
			}

			Type type = value.GetType();
			if (writer.Resolver.TryGetConverterFor(type, out var converter))
			{
				converter.Serialize(value, declaredType, null, writer);
				return;
			}

			var visitor = GetVisitorForType(type);
			if (visitor == null) throw CrystalJson.Errors.Serialization_DoesNotKnowHowToSerializeType(type);
			visitor(value, declaredType, type, writer);
		}

		#region Arrays, Lists, Sequences, ...

		private static void VisitStringArrayInternal(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var array = (string[])value;
			if (array.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();

			// first item
			writer.WriteHeadSeparator();
			writer.WriteValue(array[0]);
			// rest of the array
			for (int i = 1; i < array.Length; i++)
			{
				if ((i & 0x3F) == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				writer.WriteValue(array[i]);
			}

			writer.EndArray(state);
		}

		private static void VisitStringListInternal(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var list = (List<string>) value;
			var items = CollectionsMarshal.AsSpan(list);

			if (items.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();

			// first item
			writer.WriteHeadSeparator();
			writer.WriteValue(items[0]);
			// rest of the list
			for (int i = 1; i < items.Length; i++)
			{
				if ((i & 0x3F) == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				writer.WriteValue(items[i]);
			}

			writer.EndArray(state);
		}

		private static void VisitInt32ArrayInternal(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var array = (int[]) value;
			if (array.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();

			// first item
			writer.WriteHeadSeparator();
			writer.WriteValue(array[0]);
			// rest of the array
			for (int i = 1; i < array.Length; i++)
			{
				if ((i & 0x3F) == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				writer.WriteValue(array[i]);
			}

			writer.EndArray(state);
		}

		private static void VisitInt32ListInternal(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var list = (List<int>) value;
			var items = CollectionsMarshal.AsSpan(list);

			if (items.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();

			// first item
			writer.WriteHeadSeparator();
			writer.WriteValue(items[0]);
			// rest of the list
			for (int i = 1; i < items.Length; i++)
			{
				if ((i & 0x3F) == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				writer.WriteValue(items[i]);
			}

			writer.EndArray(state);
		}

		/// <summary>Visit a collection of strings</summary>
		public static void VisitEnumerableOfString(IEnumerable<string>? enumerable, CrystalJsonWriter writer)
		{
			if (enumerable == null)
			{
				writer.WriteNull();
				return;
			}

			writer.MarkVisited(enumerable);

			// the values are already strings
			using (var it = enumerable.GetEnumerator())
			{
				int n = 10;
				if (it.MoveNext())
				{
					var state = writer.BeginArray();
					writer.WriteHeadSeparator();
					writer.WriteValue(it.Current);

					while (it.MoveNext())
					{
						if (n == 0) { writer.MaybeFlush(); n = 10; }

						writer.WriteFieldSeparator();
						writer.WriteValue(it.Current);

						--n;
					}

					writer.EndArray(state);
				}
				else
				{
					writer.WriteEmptyArray();
				}
			}

			writer.Leave(enumerable);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeVisitor CompileGenericVisitorMethod(string methodName, string visitorName, Type type)
		{
			// (v, t, r, w) => method(v, t, r, w)

			var method = typeof(CrystalJsonVisitor).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
			Contract.Debug.Assert(method != null);
			method = method.MakeGenericMethod(type);

#if NET5_0_OR_GREATER
			return method.CreateDelegate<CrystalJsonTypeVisitor>();
#else
			// the generic CreateDelegate<T>() is not available on netstandard2.0
			return (CrystalJsonTypeVisitor) method.CreateDelegate(typeof(CrystalJsonTypeVisitor));
#endif
		}

		/// <summary>Tells if an item of type <typeparamref name="T"/> is written as a single value, with no collection or object inside</summary>
		/// <remarks>A collection of such items needs no protection against a cycle or a deep graph.</remarks>
		private static class LeafItem<T>
		{
			public static readonly bool Value = typeof(T).IsPrimitive || typeof(T).IsEnum || typeof(T) == typeof(string) || typeof(T) == typeof(decimal) || typeof(T) == typeof(Guid) || typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTimeOffset) || typeof(T) == typeof(TimeSpan);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static void VisitArrayInternal<T>(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var array = (T[]) value;

			if (array.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var elemType = typeof(T);
			var visitor = GetVisitorForType(elemType, atRuntime: false);

			// an item that is not a leaf can hold this collection again, or a deeper one
			bool tracked = !LeafItem<T>.Value;
			if (tracked) writer.MarkVisited(array);

			var state = writer.BeginArray();

			// head
			writer.WriteHeadSeparator();
			visitor(array[0], elemType, null, writer);

			// tail
			for (int i = 1; i < array.Length; i++)
			{
				if (i % 10 == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				visitor(array[i], elemType, null, writer);
			}

			writer.EndArray(state);
			if (tracked) writer.Leave(array);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static void VisitListInternal<T>(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var list = (List<T>) value;
			var items = CollectionsMarshal.AsSpan(list);

			if (items.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var elemType = typeof(T);
			var visitor = GetVisitorForType(elemType, atRuntime: false);

			// an item that is not a leaf can hold this collection again, or a deeper one
			bool tracked = !LeafItem<T>.Value;
			if (tracked) writer.MarkVisited(list);

			var state = writer.BeginArray();

			// head
			writer.WriteHeadSeparator();
			visitor(items[0], elemType, null, writer);

			// tail
			for (int i = 1; i < items.Length; i++)
			{
				if (i % 10 == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				visitor(items[i], elemType, null, writer);
			}

			writer.EndArray(state);
			if (tracked) writer.Leave(list);
		}

		/// <summary>Visit an array of generic values</summary>
		public static void VisitSpan<T>(ReadOnlySpan<T?> items, CrystalJsonWriter writer)
		{
			if (items.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			// a span has no instance to track: only the depth is counted
			bool tracked = !LeafItem<T>.Value;
			if (tracked) writer.EnterDepth(typeof(T[]));

			var state = writer.BeginArray();

			// head
			writer.WriteHeadSeparator();
			VisitValue<T>(items[0], writer);

			// tail
			for (int i = 1; i < items.Length; i++)
			{
				if (i % 10 == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				VisitValue<T>(items[i], writer);
			}

			writer.EndArray(state);
			if (tracked) writer.LeaveDepth();
		}

		/// <summary>Visit an array of generic values</summary>
		public static void VisitArray<T>(T[]? array, CrystalJsonWriter writer)
		{
			if (array == null)
			{
				writer.WriteNull();
				return;
			}

			if (array.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			// an item that is not a leaf can hold this collection again, or a deeper one
			bool tracked = !LeafItem<T>.Value;
			if (tracked) writer.MarkVisited(array);

			var state = writer.BeginArray();

			// head
			writer.WriteHeadSeparator();
			VisitValue<T>(array[0], writer);

			// tail
			for (int i = 1; i < array.Length; i++)
			{
				if (i % 10 == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				VisitValue<T>(array[i], writer);
			}

			writer.EndArray(state);
			if (tracked) writer.Leave(array);
		}

		/// <summary>Visit an array of generic values</summary>
		public static void VisitList<T>(List<T>? list, CrystalJsonWriter writer)
		{
			if (list == null)
			{
				writer.WriteNull();
				return;
			}

			var items = CollectionsMarshal.AsSpan(list);

			if (items.Length == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			// an item that is not a leaf can hold this collection again, or a deeper one
			bool tracked = !LeafItem<T>.Value;
			if (tracked) writer.MarkVisited(list);

			var state = writer.BeginArray();

			// head
			writer.WriteHeadSeparator();
			VisitValue<T>(items[0], writer);

			// tail
			for (int i = 1; i < items.Length; i++)
			{
				if (i % 10 == 0) writer.MaybeFlush();

				writer.WriteTailSeparator();
				VisitValue<T>(items[i], writer);
			}

			writer.EndArray(state);
			if (tracked) writer.Leave(list);
		}

		public static void VisitEnumerable(IEnumerable? enumerable, Type elementType, CrystalJsonWriter writer)
		{
			if (enumerable == null)
			{
				writer.WriteNull();
				return;
			}

			writer.MarkVisited(enumerable);

			// we must convert each item into strings...
			var it = enumerable.GetEnumerator();

			try
			{
				int n = 0;
				if (it.MoveNext())
				{
					var state = writer.BeginArray();
					// head
					writer.WriteHeadSeparator();
					VisitValue(it.Current, elementType, writer);
					// tail
					while (it.MoveNext())
					{
						if (n == 10)
						{
							writer.MaybeFlush();
							n = 0;
						}

						writer.WriteTailSeparator();
						VisitValue(it.Current, elementType, writer);

						++n;
					}
					writer.EndArray(state);
				}
				else
				{
					writer.WriteEmptyArray();
				}
			}
			finally
			{
				(it as IDisposable)?.Dispose();
			}

			writer.Leave(enumerable);
		}

		#endregion

		#region Dictionaries...

		private const int DICTIONARY_AUTO_FLUSH_INTERVAL = 10;

		/// <summary>Visit a <c>Dictionary&lt;string, string&gt;</c></summary>
		public static void VisitStringDictionary(ICollection<KeyValuePair<string, string?>>? items, CrystalJsonWriter writer)
		{
			if (items == null)
			{ // "null" or "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(items);
				VisitDictionaryAsPairs(items, writer);
				writer.Leave(items);
				return;
			}

			if (items.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(items);
			var state = writer.BeginObject();

			if (items is Dictionary<string, string?> dict)
			{
				WriteItemsFast(writer, dict);
			}
			else
			{
				WriteItemsSlow(writer, items);
			}

			writer.EndObject(state); // "}"
			writer.Leave(items);
		}

		/// <summary>Visit a <c>Dictionary&lt;string, object&gt;</c></summary>
		public static void VisitGenericDictionary<TValue>(ICollection<KeyValuePair<string, TValue>>? items, CrystalJsonWriter writer)
		{
			if (items == null)
			{ // "null" or "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(items);
				VisitDictionaryAsPairs(items, writer);
				writer.Leave(items);
				return;
			}

			if (items.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(items);
			var state = writer.BeginObject();

			switch (items)
			{
				case Dictionary<string, string?> dict:
				{
					WriteItemsFast(writer, dict);
					break;
				}
				case Dictionary<string, TValue> dict:
				{
					WriteItemsFast(writer, dict);
					break;
				}
				case ICollection<KeyValuePair<string, string?>> dict:
				{
					WriteItemsSlow(writer, dict);
					break;
				}
				default:
				{
					WriteItemsSlow(writer, items);
					break;
				}
			}

			writer.EndObject(state); // "}"
			writer.Leave(items);
		}

		private static void WriteItemsFast(CrystalJsonWriter writer, Dictionary<string, string?> items)
		{
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kvp in items)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				writer.WriteUnsafeName(kvp.Key);
				writer.WriteValue(kvp.Value);

				--n;
			}
		}

		private static void WriteItemsSlow(CrystalJsonWriter writer, ICollection<KeyValuePair<string, string?>> items)
		{
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kvp in items)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				writer.WriteUnsafeName(kvp.Key);
				writer.WriteValue(kvp.Value);

				--n;
			}
		}

		private static void WriteItemsFast<TValue>(CrystalJsonWriter writer, Dictionary<string, TValue> items)
		{
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kvp in items)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				writer.WriteUnsafeName(kvp.Key);
				VisitValue<TValue>(kvp.Value, writer);

				--n;
			}
		}

		private static void WriteItemsSlow<TValue>(CrystalJsonWriter writer, ICollection<KeyValuePair<string, TValue>> items)
		{
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kvp in items)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				writer.WriteUnsafeName(kvp.Key);
				VisitValue<TValue>(kvp.Value, writer);

				--n;
			}
		}

		/// <summary>Visit a collection of <c>KeyValuePair&lt;string, object&gt;</c></summary>
		public static void VisitGenericObjectDictionary(ICollection<KeyValuePair<string, object?>>? items, CrystalJsonWriter writer)
		{
			if (items == null)
			{ // "null" or "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(items);
				VisitDictionaryAsPairs(items, writer);
				writer.Leave(items);
				return;
			}

			if (items.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(items);
			var state = writer.BeginObject();

			if (items is Dictionary<string, object?> dict)
			{
				WriteItemsFast(writer, dict);
			}
			else
			{
				WriteItemsSlow(writer, items);
			}

			writer.EndObject(state); // "}"
			writer.Leave(items);
		}

		private static void WriteItemsFast(CrystalJsonWriter writer, Dictionary<string, object?> items)
		{
			var objType = typeof(object);
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kvp in items)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}
				writer.WriteUnsafeName(kvp.Key);
				VisitValue(kvp.Value, objType, writer);

				--n;
			}
		}

		private static void WriteItemsSlow(CrystalJsonWriter writer, ICollection<KeyValuePair<string, object?>> items)
		{
			var objType = typeof(object);
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kvp in items)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}
				writer.WriteUnsafeName(kvp.Key);
				VisitValue(kvp.Value, objType, writer);

				--n;
			}
		}

		/// <summary>Reads the entries of a dictionary that does not implement <see cref="IDictionary"/></summary>
		internal sealed record DictionaryEntriesReader(Type KeyType, Type ValueType, Func<object, IEnumerable<DictionaryEntry>> GetEntries);

		private static ConcurrentDictionary<Type, DictionaryEntriesReader?> DictionaryEntriesReaders { get; } = new();

		/// <summary>Returns the reader for a type that implements <see cref="IDictionary{TKey,TValue}"/> or <see cref="IReadOnlyDictionary{TKey,TValue}"/>, but not <see cref="IDictionary"/>; otherwise, <see langword="null"/></summary>
		/// <remarks>Such a type enumerates like a sequence of pairs, but its JSON form is an object.</remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		internal static DictionaryEntriesReader? GetDictionaryEntriesReader(Type type)
		{
			return DictionaryEntriesReaders.GetOrAdd(type, static (type) =>
			{
				if (type.IsAssignableTo<IDictionary>()) return null;

				var genType = type.FindGenericType(typeof(IDictionary<,>)) ?? type.FindGenericType(typeof(IReadOnlyDictionary<,>));
				if (genType is null) return null;

				var args = genType.GetGenericArguments();
				var method = typeof(CrystalJsonVisitor).GetMethod(nameof(EnumerateDictionaryEntries), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(args);
				return new(args[0], args[1], (Func<object, IEnumerable<DictionaryEntry>>) method.CreateDelegate(typeof(Func<object, IEnumerable<DictionaryEntry>>)));
			});
		}

		private static IEnumerable<DictionaryEntry> EnumerateDictionaryEntries<TKey, TValue>(object dictionary) where TKey : notnull
		{
			foreach (var entry in (IEnumerable<KeyValuePair<TKey, TValue>>) dictionary)
			{
				yield return new(entry.Key, entry.Value);
			}
		}

		/// <summary>Visit a dictionary that only implements the generic interfaces</summary>
		private static void VisitDictionaryEntries(object? dictionary, DictionaryEntriesReader reader, CrystalJsonWriter writer)
		{
			if (dictionary == null)
			{
				writer.WriteNull(); // "null"
				return;
			}

			writer.MarkVisited(dictionary);

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				var array = writer.BeginArray();
				bool first = true;
				foreach (var entry in reader.GetEntries(dictionary))
				{
					if (first) { writer.WriteHeadSeparator(); first = false; } else { writer.WriteTailSeparator(); }
					var obj = writer.BeginObject();
					writer.WriteName(s_pairKeyName);
					VisitValue(entry.Key, reader.KeyType, writer);
					writer.WriteName(s_pairValueName);
					VisitValue(entry.Value, reader.ValueType, writer);
					writer.EndObject(obj);
				}
				writer.EndArray(array);
			}
			else
			{
				var state = writer.BeginObject();
				int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				foreach (var entry in reader.GetEntries(dictionary))
				{
					if (n == 0)
					{
						writer.MaybeFlush();
						n = DICTIONARY_AUTO_FLUSH_INTERVAL;
					}
					writer.WriteUnsafeName(TypeHelper.ConvertKeyToString(entry.Key)!);
					VisitValue(entry.Value, reader.ValueType, writer);
					--n;
				}
				writer.EndObject(state); // "}"
			}

			writer.Leave(dictionary);
		}

		/// <summary>Visit a non-generic <c>IDictionary</c></summary>
		public static void VisitDictionary(IDictionary? dictionary, Type keyType, Type valueType, CrystalJsonWriter writer)
		{
			if (dictionary == null)
			{ // "null" ou "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(dictionary);
				VisitDictionaryAsPairs(dictionary, keyType, valueType, writer);
				writer.Leave(dictionary);
				return;
			}

			if (dictionary.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(dictionary);
			var state = writer.BeginObject();

			bool keyIsString = keyType == typeof(string);
			bool valueIsString = valueType == typeof(string);

			// we will need to convert key and/or values :(
			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (DictionaryEntry entry in dictionary)
			{
				var name = keyIsString ? (entry.Key as string) : TypeHelper.ConvertKeyToString(entry.Key);
				if (name == null) continue; // not supported!

				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				// key
				writer.WriteUnsafeName(name);
				// value
				if (valueIsString)
				{
					writer.WriteValue(entry.Value as string);
				}
				else
				{
					VisitValue(entry.Value, valueType, writer);
				}

				--n;
			}

			// done!
			writer.EndObject(state); // "}"
			writer.Leave(dictionary);
		}

		/// <summary>Visit a non-generic <c>IDictionary</c> with keys known to be strings</summary>
		public static void VisitDictionary_StringKey(IDictionary? dictionary, Type valueType, CrystalJsonTypeVisitor visitor, CrystalJsonWriter writer)
		{
			if (dictionary == null)
			{ // "null" or "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(dictionary);
				VisitDictionaryAsPairs(dictionary, typeof(string), valueType, writer);
				writer.Leave(dictionary);
				return;
			}

			if (dictionary.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(dictionary);
			var state = writer.BeginObject();

			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (DictionaryEntry entry in dictionary)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				// key
				writer.WriteUnsafeName((string) entry.Key);
				// value
				visitor(entry.Value, valueType, entry.Value?.GetType() ?? valueType, writer);

				--n;
			}

			writer.EndObject(state); // "}"
			writer.Leave(dictionary);
		}

		/// <summary>Visit a <c>Dictionary&lt;string, string&gt;</c></summary>
		public static void VisitDictionary_StringKeyAndValue(IDictionary<string, string?>? dictionary, CrystalJsonWriter writer)
		{
			if (dictionary == null)
			{ // "null" or "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(dictionary);
				VisitDictionaryAsPairs(dictionary, writer);
				writer.Leave(dictionary);
				return;
			}

			if (dictionary.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(dictionary);
			var state = writer.BeginObject();

			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var kv in dictionary)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				// key
				writer.WriteUnsafeName(kv.Key);
				// value
				writer.WriteValue(kv.Value);

				--n;
			}

			writer.EndObject(state); // "}"
			writer.Leave(dictionary);
		}

		/// <summary>Visit a <c>Dictionary&lt;int, T&gt;</c></summary>
		public static void VisitDictionary_Int32Key(IDictionary? dictionary, Type valueType, CrystalJsonTypeVisitor visitor, CrystalJsonWriter writer)
		{
			if (dictionary == null)
			{ // "null" or "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(dictionary);
				VisitDictionaryAsPairs(dictionary, typeof(int), valueType, writer);
				writer.Leave(dictionary);
				return;
			}

			if (dictionary.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(dictionary);
			var state = writer.BeginObject();

			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (DictionaryEntry entry in dictionary)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				// key
				writer.WriteName((int) entry.Key);
				// value
				visitor(entry.Value, valueType, entry.Value?.GetType() ?? valueType, writer);

				--n;
			}

			writer.EndObject(state); // "}"
			writer.Leave(dictionary);
		}

		/// <summary>Visit a <c>Dictionary&lt;int, string&gt;</c></summary>
		public static void VisitDictionary_Int32Key_StringValue(IDictionary<int, string?>? dictionary, CrystalJsonWriter writer)
		{
			if (dictionary == null)
			{ // "null" or "{}"
				writer.WriteNull(); // "null"
				return;
			}

			if (writer.Settings.DictionariesAsPairArrays)
			{ // the legacy DCJS output shape was requested
				writer.MarkVisited(dictionary);
				VisitDictionaryAsPairs(dictionary, writer);
				writer.Leave(dictionary);
				return;
			}

			if (dictionary.Count == 0)
			{ // empty => "{}"
				writer.WriteEmptyObject(); // "{}"
				return;
			}

			writer.MarkVisited(dictionary);
			var state = writer.BeginObject();

			int n = DICTIONARY_AUTO_FLUSH_INTERVAL;
			foreach (var entry in dictionary)
			{
				if (n == 0)
				{
					writer.MaybeFlush();
					n = DICTIONARY_AUTO_FLUSH_INTERVAL;
				}

				// key
				writer.WriteName(entry.Key);
				// value
				writer.WriteValue(entry.Value);

				--n;
			}

			writer.EndObject(state); // "}"
			writer.Leave(dictionary);
		}

		#endregion

		#region VarTuples...

		[Pure]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		public static CrystalJsonTypeVisitor CreateVisitorForSTupleType(Type type)
		{
			Contract.Debug.Requires(type != null && typeof(IVarTuple).IsAssignableFrom(type));

			// for STuple<...> we have a more specialized version
			if (type.IsValueType && type.IsGenericType && type.Name.StartsWith(nameof(STuple) + "`", StringComparison.Ordinal))
			{
				var args = type.GetGenericArguments();
				if (args.Length <= 7)
				{
					// lookup the corresponding VisitSTuple#N# method
					var m = args.Length switch
					{
						1 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple1))!,
						2 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple2))!,
						3 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple3))!,
						4 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple4))!,
						5 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple5))!,
						6 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple6))!,
						7 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple7))!,
						8 => typeof(CrystalJsonVisitor).GetMethod(nameof(VisitSTuple8))!,
						_ => throw new InvalidOperationException()
					};
					Contract.Debug.Assert(m != null, "Missing method to serialize generic tuple");
					// convert to a delegate
					return (CrystalJsonTypeVisitor) m.MakeGenericMethod(args).CreateDelegate(typeof(CrystalJsonTypeVisitor));
				}
			}

			if (type == typeof(STuple))
			{ // the empty tuple is serialized as an empty array
				return (_, _, _, writer) => writer.WriteEmptyArray();
			}
			
			// if not, use a slower version that will inspect each item, one by one
			return VisitSTupleGeneric;
		}

		/// <summary>Visit a boxed tuple</summary>
		public static void VisitSTupleGeneric(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var tuple = (IVarTuple) value;
			int n = tuple.Count;
			if (n == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();
			// Head
			writer.WriteHeadSeparator();
			VisitValue(tuple[0], writer);
			// Tail
			for (int i = 1; i < n; i++)
			{
				if (i % 10 == 0) { writer.MaybeFlush(); }
				
				writer.WriteFieldSeparator();
				VisitValue(tuple[i], writer);
			}
			writer.EndArray(state);
		}

		/// <summary>Visit a tuple of length 1</summary>
		public static void VisitSTuple1<T1>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1>) tuple;
			var state = writer.BeginInlineArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.EndInlineArray(state);
		}

		/// <summary>Visit a tuple of length 2</summary>
		public static void VisitSTuple2<T1, T2>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1, T2>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.EndArray(state);
		}

		/// <summary>Visit a tuple of length 3</summary>
		public static void VisitSTuple3<T1, T2, T3>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1, T2, T3>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.EndArray(state);
		}

		/// <summary>Visit a tuple of length 4</summary>
		public static void VisitSTuple4<T1, T2, T3, T4>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1, T2, T3, T4>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.EndArray(state);
		}

		/// <summary>Visit a tuple of length 5</summary>
		public static void VisitSTuple5<T1, T2, T3, T4, T5>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1, T2, T3, T4, T5>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.EndArray(state);
		}

		/// <summary>Visit a tuple of length 6</summary>
		public static void VisitSTuple6<T1, T2, T3, T4, T5, T6>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1, T2, T3, T4, T5, T6>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item6);
			writer.EndArray(state);
		}

		/// <summary>Visit a tuple of length 7</summary>
		public static void VisitSTuple7<T1, T2, T3, T4, T5, T6, T7>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1, T2, T3, T4, T5, T6, T7>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item6);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item7);
			writer.EndArray(state);
		}

		/// <summary>Visit a tuple of length 8</summary>
		public static void VisitSTuple8<T1, T2, T3, T4, T5, T6, T7, T8>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }

			var t = (STuple<T1, T2, T3, T4, T5, T6, T7, T8>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item6);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item7);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item8);
			writer.EndArray(state);
		}

		#endregion

		#region ValueTuples...

#if !NETSTANDARD2_0
		// System.Runtime.CompilerServices.ITuple is not visible to netstandard2.0
		[Pure]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		public static CrystalJsonTypeVisitor CreateVisitorForITupleType(Type type)
		{
			Contract.Debug.Requires(type != null);
			Contract.Debug.Requires(typeof(System.Runtime.CompilerServices.ITuple).IsAssignableFrom(type));

			// for ValueTuple<...> we have a specialized version that is faster
			if (type.IsValueType && type.IsGenericType && type.Name.StartsWith(nameof(ValueTuple) + "`", StringComparison.Ordinal))
			{
				var args = type.GetGenericArguments();
				if (args.Length <= 8)
				{
					// lookup the corresponding VisitValueTuple#N# method
					MethodInfo m;
					switch (args.Length)
					{
						case 1: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple1))!; break;
						case 2: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple2))!; break;
						case 3: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple3))!; break;
						case 4: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple4))!; break;
						case 5: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple5))!; break;
						case 6: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple6))!; break;
						case 7: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple7))!; break;
						case 8: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple8))!; break;
						default: throw new InvalidOperationException();
					}
					Contract.Debug.Assert(m != null, "Missing method to serialize generic tuple");
					// convert into a delegate
					return (CrystalJsonTypeVisitor) m.MakeGenericMethod(args).CreateDelegate(typeof(CrystalJsonTypeVisitor));
				}
			}
			// otherwise, use a slow version that will inspect each item, one by one
			return VisitITupleGeneric;
		}

		public static void VisitITupleGeneric(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			var tuple = (System.Runtime.CompilerServices.ITuple) value;
			int n = tuple.Length;
			if (n == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();
			// Head
			writer.WriteHeadSeparator();
			VisitValue(tuple[0], writer);
			// Tail
			for (int i = 1; i < n; i++)
			{
				writer.WriteFieldSeparator();
				VisitValue(tuple[i], writer);
			}
			writer.EndArray(state);
		}
#else
		[Pure]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		public static CrystalJsonTypeVisitor CreateVisitorForITupleType(Type type)
		{
			Contract.Debug.Requires(type != null);
			Contract.Debug.Requires(RuntimeITuple.IsTuple(type));

			// for ValueTuple<...> we have a specialized version that is faster
			if (type.IsValueType && type.IsGenericType && type.Name.StartsWith(nameof(ValueTuple) + "`", StringComparison.Ordinal))
			{
				var args = type.GetGenericArguments();
				if (args.Length <= 8)
				{
					// lookup the corresponding VisitValueTuple#N# method
					MethodInfo m;
					switch (args.Length)
					{
						case 1: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple1))!; break;
						case 2: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple2))!; break;
						case 3: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple3))!; break;
						case 4: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple4))!; break;
						case 5: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple5))!; break;
						case 6: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple6))!; break;
						case 7: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple7))!; break;
						case 8: m = typeof(CrystalJsonVisitor).GetMethod(nameof(VisitValueTuple8))!; break;
						default: throw new InvalidOperationException();
					}
					Contract.Debug.Assert(m != null, "Missing method to serialize generic tuple");
					// convert into a delegate
					return (CrystalJsonTypeVisitor) m.MakeGenericMethod(args).CreateDelegate(typeof(CrystalJsonTypeVisitor));
				}
			}
			// otherwise, use a slow version that inspects each item through reflection
			return VisitITupleGeneric;
		}

		public static void VisitITupleGeneric(object? value, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull();
				return;
			}

			// item access goes through reflection (see RuntimeITuple)
			int n = RuntimeITuple.GetLength(value);
			if (n == 0)
			{
				writer.WriteEmptyArray();
				return;
			}

			var state = writer.BeginArray();
			// Head
			writer.WriteHeadSeparator();
			VisitValue(RuntimeITuple.GetItem(value, 0), writer);
			// Tail
			for (int i = 1; i < n; i++)
			{
				writer.WriteFieldSeparator();
				VisitValue(RuntimeITuple.GetItem(value, i), writer);
			}
			writer.EndArray(state);
		}
#endif

		/// <summary>Visit a boxed ValueTuple of length 1</summary>
		public static void VisitValueTuple1<T1>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1>) tuple;
			var state = writer.BeginInlineArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.EndInlineArray(state);
		}

		/// <summary>Visit a boxed ValueTuple of length 2</summary>
		public static void VisitValueTuple2<T1, T2>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1, T2>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.EndArray(state);
		}

		/// <summary>Visit a boxed ValueTuple of length 3</summary>
		public static void VisitValueTuple3<T1, T2, T3>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1, T2, T3>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.EndArray(state);
		}

		/// <summary>Visit a boxed ValueTuple of length 4</summary>
		public static void VisitValueTuple4<T1, T2, T3, T4>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1, T2, T3, T4>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.EndArray(state);
		}

		/// <summary>Visit a boxed ValueTuple of length 5</summary>
		public static void VisitValueTuple5<T1, T2, T3, T4, T5>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1, T2, T3, T4, T5>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.EndArray(state);
		}

		/// <summary>Visit a boxed ValueTuple of length 6</summary>
		public static void VisitValueTuple6<T1, T2, T3, T4, T5, T6>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1, T2, T3, T4, T5, T6>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item6);
			writer.EndArray(state);
		}

		/// <summary>Visit a boxed ValueTuple of length 7</summary>
		public static void VisitValueTuple7<T1, T2, T3, T4, T5, T6, T7>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1, T2, T3, T4, T5, T6, T7>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item6);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item7);
			writer.EndArray(state);
		}

		/// <summary>Visit a boxed ValueTuple of length 7</summary>
		public static void VisitValueTuple8<T1, T2, T3, T4, T5, T6, T7, T8>(object? tuple, Type declaredType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (tuple == null) { writer.WriteNull(); return; }
			var t = (ValueTuple<T1, T2, T3, T4, T5, T6, T7, ValueTuple<T8>>) tuple;
			var state = writer.BeginArray();
			writer.WriteHeadSeparator();
			writer.VisitValue(t.Item1);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item2);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item3);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item4);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item5);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item6);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item7);
			writer.WriteTailSeparator();
			writer.VisitValue(t.Item8);
			writer.EndArray(state);
		}

		#endregion

		/// <summary>Visit a type that implements <see cref="IJsonSerializable"/></summary>
		public static void VisitJsonSerializable(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
				writer.WriteNull(); // "null"
			else
				((IJsonSerializable)value).JsonSerialize(writer);
		}

		/// <summary>Visit a type that implements <see cref="IJsonPackable"/></summary>
		public static void VisitJsonPackable(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
				writer.WriteNull(); // "null"
			else
			{
				var json = ((IJsonPackable) value).JsonPack(writer.Settings, writer.Resolver);
				json.JsonSerialize(writer);
			}
		}

		/// <summary>Visit a custom reference or value type</summary>
		public static void VisitCustomClassOrStruct(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer)
		{
			if (value == null)
			{
				writer.WriteNull(); // "null"
				return;
			}

			writer.MarkVisited(value);
			var state = writer.BeginObject();

			// what type is it?
			runtimeType ??= value.GetType();
			if (!CrystalJsonTypeResolver.Combine(writer.Resolver).TryResolveTypeDefinition(runtimeType, out var typeDef))
			{ // uhoh, this should not happen!
				throw CrystalJson.Errors.Serialization_CouldNotResolveTypeDefinition(runtimeType);
			}

			typeDef.OnSerializing?.Invoke(value);

			// process the members (properties and fields)
			bool discardDefaults = writer.DiscardDefaults;
			bool discardNulls = writer.DiscardNulls;
			bool camelCasedMembers = writer.Settings.UseCamelCasingForMembers && !typeDef.IsSourceGenerated;

			if (!writer.DiscardClass)
			{
				// we may output a "$type" property if the type is a derived type that belongs in a "polymorphic chain", in order to be able to deserialize it back to that specific type
				if (typeDef.TypeDiscriminatorProperty != null && typeDef.TypeDiscriminatorValue != null)
				{
					writer.WriteField(typeDef.TypeDiscriminatorProperty, typeDef.TypeDiscriminatorValue);
				}
			}

			foreach (var member in typeDef.Members)
			{
				var child = member.Getter(value);
				if ((member.Flags & (CrystalJsonMemberFlags.AlwaysEmit | CrystalJsonMemberFlags.OmitNullValues | CrystalJsonMemberFlags.OmitDefaultValues)) != 0)
				{ // a per-member [JsonIgnore(Condition = ...)] overrides the settings-level discards
					if ((member.Flags & CrystalJsonMemberFlags.OmitDefaultValues) != 0)
					{
						if (child == null || member.IsDefaultValue(child)) continue;
					}
					else if ((member.Flags & CrystalJsonMemberFlags.OmitNullValues) != 0)
					{
						if (child == null) continue;
					}
					// AlwaysEmit: never skipped
				}
				else if (discardDefaults)
				{ // ignore 0, false, DateTime.MinValue, ...
					if (member.IsOmittedAsDefault(child)) continue;
				}
				else if (discardNulls)
				{ // ignore null (classes, Nullable<T>, ...)
					if (child == null) continue;
				}

				writer.WriteFieldSeparator();
				writer.WritePropertyName(camelCasedMembers ? member.CamelCasedName : member.EncodedName);
				if (child is not null && member.GetZeroLiteral(child) is { } zero)
				{ // a null would read back as the default value of the member
					writer.WriteValue(zero);
				}
				else if (member.Attributes != null)
				{
					var tmp = writer.PushAttributes(member.Attributes);
					if (member.Attributes.NumberFormat != JsonNumberFormat.String || child == null || !writer.TryWriteNumberAsString(child))
					{ // [JsonProperty(NumberFormat = String)] forces the string form for a numeric member; anything else takes the normal visitor
						member.Visitor(child, member.Type, null, writer);
					}
					writer.PopAttributes(tmp);
				}
				else
				{
					member.Visitor(child, member.Type, null, writer);
				}
			}

			typeDef.OnSerialized?.Invoke(value);

			writer.EndObject(state); // "}"
			writer.Leave(value);
		}

		/// <summary>Helper called at runtime to visit a member declared as <see cref="System.Object"/> in the parent type.</summary>
		/// <param name="value">Instance to visit</param>
		/// <param name="declaringType">Type as declared in the parent object, must be 'object'</param>
		/// <param name="runtimeType">Actual type, found at runtime</param>
		/// <param name="writer">Serialization context</param>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static void VisitObjectAtRuntime(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer)
		{
			// If we end up here, this is a member is declared as "object" in the containing struct or class, ie: (declaringType == typeof(object)
			// We have to inspect the actual type of the instance at runtime:
			// - if value.GetType() is also 'object', it is an empty object (singleton? lock?) that will be serialized as "{ }".
			// - otherwise, we pass through to the writer that correspond to the runtime type of this instance.

			if (value == null)
			{
				writer.WriteNull(); // "null"
				return;
			}

			runtimeType ??= value.GetType();
			if (runtimeType == typeof(object))
			{ // this is an empty object
				writer.WriteEmptyObject();
				return;
			}

			// find the visitor for this type
			var visitor = GetVisitorForType(runtimeType, atRuntime: true); // atRuntime = true, to prevent an infinite loop (if false, would return a callback that would call the same method again!)
			if (visitor == null) throw CrystalJson.Errors.Serialization_DoesNotKnowHowToSerializeType(runtimeType);

			// pass-through
			visitor(value, declaringType, runtimeType, writer);
		}

		/// <summary>Helper called at runtime to visit a member declared as an interface in the parent type.</summary>
		/// <param name="value">Instance to visit</param>
		/// <param name="declaringType">Type as declared in the parent object, must be an interface.</param>
		/// <param name="runtimeType">Actual type, found at runtime</param>
		/// <param name="writer">Serialization context</param>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static void VisitInterfaceAtRuntime(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer)
		{
			// if we end up here, the member is declared as an interface, and we need to look up its actual runtime type, to select the correct writer.
			if (value == null)
			{
				writer.WriteNull(); // "null"
				return;
			}

			runtimeType ??= value.GetType();
			if (runtimeType == typeof(object))
			{ //BUGBUG: should not be possible, because top level type 'object' does not implement any interface?
				writer.WriteEmptyObject();
				return;
			}

			// Find the visitor for this type
			// note: atRuntime = true, to prevent infinite loops (if false, it will return a callback that re-invokes the same method !)
			var visitor = GetVisitorForType(runtimeType, atRuntime: true);
			if (visitor == null) throw CrystalJson.Errors.Serialization_DoesNotKnowHowToSerializeType(runtimeType);

			// Pass through
			visitor(value, declaringType, runtimeType, writer);
		}

		/// <summary>Visit an <see cref="System.Xml.XmlNode"/></summary>
		public static void VisitXmlNode(XmlNode? node, CrystalJsonWriter writer)
		{
			if (node == null)
			{
				writer.WriteNull(); // "null"
			}

			var converted = ConvertXmlNodeToJson(node);
			if (converted.IsNull)
			{
				writer.WriteNull(); // "null"
			}
			else
			{
				converted.JsonSerialize(writer);
			}
		}

		public static void ConvertDictionaryToJson(JsonObject root, IEnumerable<KeyValuePair<string, string>> wmlDictionary, char separator = '.')
		{
			foreach (var kvp in wmlDictionary)
			{
				string path = kvp.Key;
				int k = path.LastIndexOf(separator);
				if (k >= 0)
				{// remove the key from the xpath, if it contains a separator
					var key = path.AsMemory(k + 1);
					var parentPath = path.AsMemory(0, k);
					root.GetOrCreateObject(parentPath).Set(key, kvp.Value);
				}
				else
				{
					root.Set(kvp.Key, kvp.Value);
				}
			}
		}

		/// <summary>Convert an <see cref="System.Xml.XmlNode"/> into a JSON object or value</summary>
		/// <param name="node">XML node to convert</param>
		/// <param name="flatten">If <see langword="false"/>, all XML attributes will be prefixed by '<c>@</c>'. If <see langword="true"/>, they will be mixed with the children of this node and could create conflicts</param>
		/// <remarks>Child with the same name will be merged into an array.</remarks>
		/// <example><code>ConvertXmlNodeToJson(&lt;foo id="123">&lt;bar>hello&lt;/bar>&lt;baz>world&lt;/baz>&lt;/foo>) => { "foo": { "@id": "123", "bar": "hello", "baz": "world" } }</code></example>
		[Pure]
		public static JsonValue ConvertXmlNodeToJson(XmlNode? node, bool flatten = false)
		{
			if (node == null) return JsonNull.Null;

			switch (node.NodeType)
			{
				case XmlNodeType.Element:
				{
					var elem = (XmlElement)node;

					var obj = new JsonObject();
					if (elem.HasAttributes)
					{
						foreach (XmlAttribute attr in elem.Attributes)
						{
							obj[flatten ? attr.Name : ("@" + attr.Name)] = attr.Value;
						}
					}
					if (elem.HasChildNodes)
					{
						XmlNodeList children = elem.ChildNodes;
						if (children.Count == 1)
						{
							var first = children[0]!;
							if (first.NodeType == XmlNodeType.Text || first.NodeType == XmlNodeType.CDATA)
							{
								return first.Value;
							}
						}

						foreach (XmlNode child in children)
						{
							var converted = ConvertXmlNodeToJson(child, flatten);
							if (JsonNull.Missing.Equals(converted))
							{ // by default, ignore "missing" nulls (but keep explicit nulls)
								continue;
							}

							string name = child.Name;

							// If there is already a child with the same name, it will become an array
							if (obj.TryGetValue(name, out var previous))
							{
								if (previous is JsonArray prevArray)
								{
									prevArray.Add(converted);
								}
								else
								{
									var arr = JsonArray.Create(previous, converted);
									obj[name] = arr;
								}
							}
							else
							{
								obj.Add(name, converted);
							}
						}
					}
					return obj;
				}
				case XmlNodeType.Text:
				case XmlNodeType.Attribute:
				case XmlNodeType.CDATA:
				{
					return node.Value;
				}
				default:
				{
					return JsonNull.Missing;
				}
			}
		}

		[Pure]
		public static JsonValue ConvertTupleToJson(IVarTuple? tuple)
		{
			if (tuple == null) return JsonNull.Null;
			int n = tuple.Count;
			if (n == 0) return JsonArray.Create(); //BUGBUG: TODO: readonly?
			var arr = new JsonArray(n);
			for (int i = 0; i < n; i++)
			{
				arr.Add(JsonValue.FromValue(tuple[i]));
			}
			return arr;
		}

#if !NETSTANDARD2_0
		// System.Runtime.CompilerServices.ITuple is not visible to netstandard2.0
		[Pure]
		public static JsonValue ConvertTupleToJson(System.Runtime.CompilerServices.ITuple? tuple)
		{
			if (tuple == null) return JsonNull.Null;
			int n = tuple.Length;
			if (n == 0) return JsonArray.Create(); //BUGBUG: TODO: readonly?
			var arr = new JsonArray(n);
			for (int i = 0; i < n; i++)
			{
				arr.Add(JsonValue.FromValue(tuple[i]));
			}
			return arr;
		}
#else
		/// <summary>Converts a boxed <c>ITuple</c> into the equivalent JSON Array (item access via reflection, see <see cref="RuntimeITuple"/>)</summary>
		[Pure]
		internal static JsonValue ConvertBoxedTupleToJson(object? tuple)
		{
			if (tuple == null) return JsonNull.Null;
			int n = RuntimeITuple.GetLength(tuple);
			if (n == 0) return JsonArray.Create(); //BUGBUG: TODO: readonly?
			var arr = new JsonArray(n);
			for (int i = 0; i < n; i++)
			{
				arr.Add(JsonValue.FromValue(RuntimeITuple.GetItem(tuple, i)));
			}
			return arr;
		}
#endif

		#endregion

	}

}
