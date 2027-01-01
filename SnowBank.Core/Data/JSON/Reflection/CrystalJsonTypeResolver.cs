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

//#define DEBUG_JSON_RESOLVER
//#define DEBUG_JSON_BINDER

#pragma warning disable IL2026 // Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code
#pragma warning disable IL2060 // Call to 'System.Reflection.MethodInfo.MakeGenericMethod' can not be statically analyzed. It's not possible to guarantee the availability of requirements of the generic method.
#pragma warning disable IL2062 // The parameter of method has a DynamicallyAccessedMembersAttribute, but the value passed to it can not be statically analyzed.
#pragma warning disable IL2067 // Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The parameter of method does not have matching annotations.
#pragma warning disable IL2070
#pragma warning disable IL2072 // Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The return value of the source method does not have matching annotations.
#pragma warning disable IL2112 // 'DynamicallyAccessedMembersAttribute' on a type or one of its base types references a member which requires unreferenced code.
#pragma warning disable IL3050 // Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.

namespace SnowBank.Data.Json
{
	using System.Collections;
	using System.Collections.Concurrent;
	using System.Collections.Frozen;
	using System.Collections.Immutable;
	using System.Collections.ObjectModel;
	using System.Globalization;
	using System.Linq.Expressions;
	using System.Reflection;
	using System.Runtime.ExceptionServices;
	using System.Runtime.Serialization;
	using SnowBank.Data.Tuples;
	using SnowBank.Collections.Caching;
	using SnowBank.Runtime;
	using SnowBank.Runtime.Converters;

	/// <summary>Default JSON resolver that uses reflection to serialize and deserialize managed types</summary>
	[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
	public sealed class CrystalJsonTypeResolver : ICrystalJsonTypeResolver
	{

		#region Private Members...

		private readonly QuasiImmutableCache<Type, CrystalJsonTypeDefinition?> TypeDefinitionCache = new (TypeEqualityComparer.Default);

		/// <summary>Resolver whose converters are used first, or <see langword="null"/> for the default resolver</summary>
		private ICrystalJsonTypeResolver? Custom { get; }

		/// <summary>Resolvers that were combined with the default resolver</summary>
		private static ConditionalWeakTable<ICrystalJsonTypeResolver, CrystalJsonTypeResolver> Combined { get; } = new();

		#endregion

		/// <summary>Creates a resolver that uses reflection for all types</summary>
		public CrystalJsonTypeResolver() { }

		private CrystalJsonTypeResolver(ICrystalJsonTypeResolver custom)
		{
			this.Custom = custom;
		}

		/// <summary>Returns a resolver that uses the converters of <paramref name="resolver"/> for the types it knows, and reflection for all other types</summary>
		/// <remarks>A source-generated resolver only knows the types of its container. It has no converter for a collection of these types, or for <see cref="int"/>.</remarks>
		internal static CrystalJsonTypeResolver Combine(ICrystalJsonTypeResolver? resolver) => resolver switch
		{
			null => CrystalJson.DefaultResolver,
			CrystalJsonTypeResolver self => self,
			_ => Combined.GetValue(resolver, static (r) => new(r))
		};

		/// <summary>Finds the converter that the custom resolver has for a type</summary>
		/// <remarks>The runtime converters are skipped, because they call back into this instance.</remarks>
		private bool TryGetCustomConverter(Type? type, [MaybeNullWhen(false)] out IJsonConverter converter)
		{
			if (this.Custom is not null && type is not null)
			{
				if (this.Custom.TryGetConverterFor(type, out converter) && converter is not IRuntimeJsonConverter)
				{
					return true;
				}
				if (Nullable.GetUnderlyingType(type) is { } underlyingType && this.Custom.TryGetConverterFor(underlyingType, out converter) && converter is not IRuntimeJsonConverter)
				{
					return true;
				}
			}
			converter = null;
			return false;
		}

		/// <summary>Binds a JSON value that is neither an object nor an array, with the converter or the custom binder of the type</summary>
		internal static bool TryBindCustomType(JsonValue value, Type type, ICrystalJsonTypeResolver? resolver, out object? result)
		{
			var combined = Combine(resolver);
			if (combined.TryGetCustomConverter(type, out var converter))
			{
				result = converter.BindJsonValue(value, combined.Custom);
				return true;
			}
			if (combined.TryResolveTypeDefinition(type, out var def) && def.CustomBinder is not null)
			{
				result = def.CustomBinder(value, type, combined);
				return true;
			}
			result = null;
			return false;
		}

		/// <summary>Packs a boxed value with a converter whose type is only known at runtime</summary>
		private abstract class BoxedPacker
		{

			private static ConcurrentDictionary<Type, BoxedPacker> Cache { get; } = new();

			[RequiresUnreferencedCode(AotMessages.TypeMightBeRemoved)]
			[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
			public static BoxedPacker For(Type type) => Cache.GetOrAdd(type, static (t) => (BoxedPacker) Activator.CreateInstance(typeof(BoxedPacker<>).MakeGenericType(t))!);

			public abstract bool TryPack(IJsonConverter converter, ref CrystalJsonPackContext context, object value, [MaybeNullWhen(false)] out JsonValue result);

		}

		private sealed class BoxedPacker<T> : BoxedPacker
		{

			public override bool TryPack(IJsonConverter converter, ref CrystalJsonPackContext context, object value, [MaybeNullWhen(false)] out JsonValue result)
			{
				if (converter is IJsonPacker<T> packer)
				{
					result = packer.Pack(ref context, (T) value);
					return true;
				}
				result = null;
				return false;
			}

		}

		/// <summary>Packs a value with the converter that the custom resolver has for its type</summary>
		/// <remarks>The depth and the open values of the writer are passed to the converter, which detects the cycles that go through both.</remarks>
		[RequiresUnreferencedCode(AotMessages.TypeMightBeRemoved)]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		internal bool TryPackCustomType(in CrystalJsonDomWriter.VisitingContext visited, object value, Type type, CrystalJsonSettings settings, [MaybeNullWhen(false)] out JsonValue result)
		{
			if (TryGetCustomConverter(type, out var converter))
			{
				var context = CrystalJsonPackContext.Create(settings, this.Custom, in visited);
				return BoxedPacker.For(type).TryPack(converter, ref context, value, out result);
			}
			result = null;
			return false;
		}

		/// <inheritdoc />
		public bool TryGetConverterFor<T>(out IJsonConverter<T> converter)
		{
			if (this.Custom is not null && this.Custom.TryGetConverterFor<T>(out var custom) && custom is not IRuntimeJsonConverter)
			{
				converter = custom;
				return true;
			}
			converter = RuntimeJsonConverter<T>.Default;
			return true;
		}

		private static Dictionary<Type, IJsonConverter> ConverterCache { get; } = new();

		/// <inheritdoc />
		public bool TryGetConverterFor(Type type, out IJsonConverter converter)
		{
			if (this.Custom is not null && this.Custom.TryGetConverterFor(type, out var custom) && custom is not IRuntimeJsonConverter)
			{
				converter = custom;
				return true;
			}
			converter = GetConverterFor(type);
			return true;
		}

		/// <inheritdoc />
		public bool TryResolveTypeDefinition<T>([MaybeNullWhen(false)] out CrystalJsonTypeDefinition definition)
		{
			definition = ResolveJsonType(typeof(T));
			return definition != null;
		}

		/// <inheritdoc />
		public bool TryResolveTypeDefinition(Type type, [MaybeNullWhen(false)] out CrystalJsonTypeDefinition definition)
		{
			definition = ResolveJsonType(type);
			return definition != null;
		}

		/// <summary>Returns the definition for the specified member of a type</summary>
		public bool TryResolveMember(Type type, string memberName, [MaybeNullWhen(false)] out CrystalJsonMemberDefinition definition)
		{
			definition = ResolveMemberOfType(type, memberName);
			return definition != null;
		}

		/// <summary>Returns the definition for the specified member of a type</summary>
		public bool TryResolveMember<T>(string memberName, [MaybeNullWhen(false)] out CrystalJsonMemberDefinition definition)
		{
			definition = ResolveMemberOfType(typeof(T), memberName);
			return definition != null;
		}

		[Pure, MethodImpl]
		public static IJsonConverter<T> GetConverterFor<T>() => RuntimeJsonConverter<T>.Default;

		public static IJsonConverter<T> GetConverterFor<T>(ICrystalJsonTypeResolver? resolver)
		{
			return (resolver is null || ReferenceEquals(resolver, CrystalJson.DefaultResolver)) ? RuntimeJsonConverter<T>.Default
				: Combine(resolver).TryGetConverterFor<T>(out var converter) ? converter
				: throw new InvalidOperationException($"Does not know how to handle type {typeof(T).GetFriendlyName()}");
		}

		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		public static IJsonConverter GetConverterFor(Type type)
		{
			lock (ConverterCache)
			{
				if (!ConverterCache.TryGetValue(type, out var converter))
				{
					converter = GetGenericConverter(type);
					ConverterCache[type] = converter;
				}
				return converter;
			}

			[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
			static IJsonConverter GetGenericConverter(Type type)
			{
				var m = typeof(RuntimeJsonConverter<>).MakeGenericType(type).GetMethod(nameof(RuntimeJsonConverter<>.GetInstance), BindingFlags.Static | BindingFlags.Public);
				Contract.Debug.Assert(m != null);
				return (IJsonConverter) m!.Invoke(null, null)!;
			}
		}

		public static IJsonConverter GetConverterFor(Type type, ICrystalJsonTypeResolver? resolver)
		{
			if (!Combine(resolver).TryGetConverterFor(type, out var converter))
			{
				throw new InvalidOperationException($"Does not know how to handle type {type.GetFriendlyName()}");
			}
			return converter;
		}

		/// <summary>Inspects a type to retrieve the definitions of its members</summary>
		/// <param name="type">Type to inspect</param>
		/// <returns>List of compiled member definitions, or <see langword="null"/> if the type is not compatible</returns>
		/// <remarks>The list is cached for later calls</remarks>
		public CrystalJsonTypeDefinition? ResolveJsonType(Type type)
		{
#if DEBUG_JSON_RESOLVER
			Debug.WriteLine(this.GetType().Name + ".ResolveType(" + type + ")");
#endif
			Contract.NotNull(type);

			if (this.Custom is not null)
			{ // the definitions made by reflection are the same for all resolvers
				return this.Custom.TryResolveTypeDefinition(type, out var definition) ? definition : CrystalJson.DefaultResolver.ResolveJsonType(type);
			}

			// ReSharper disable once ConvertClosureToMethodGroup
			return this.TypeDefinitionCache.GetOrAdd(type, ResolveNewTypeHandler, this);
		}

		public CrystalJsonMemberDefinition? ResolveMemberOfType(Type type, string memberName)
		{
			var typeDef = ResolveJsonType(type);
			if (typeDef != null)
			{
				//HACKHACK: PERF: OPTIMIZE: use a dictionary?
				foreach (var def in typeDef.Members)
				{
					if (def.OriginalName == memberName || def.Name == memberName)
					{
						return def;
					}
				}
			}

			return null;
		}

		private static readonly Func<Type, CrystalJsonTypeResolver, CrystalJsonTypeDefinition?> ResolveNewTypeHandler =
			static (t, self) => CrystalJson.IsReflectionSupported ? self.ResolveJsonTypeNoCache(t) : throw new JsonReflectionDisabledException(t);

		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		[RequiresUnreferencedCode(AotMessages.TypeMightBeRemoved)]
		private CrystalJsonTypeDefinition? ResolveJsonTypeNoCache(Type type)
		{
			Contract.Debug.Requires(type != null);
			return GetTypeDefinition(type);
		}

		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		[RequiresUnreferencedCode(AotMessages.TypeMightBeRemoved)]
		private CrystalJsonTypeDefinition? GetTypeDefinition(Type type)
		{
#if DEBUG_JSON_RESOLVER
			Debug.WriteLine(this.GetType().Name + ".ResolveNewTypeWriter(" + type + ") => from reflection");
#endif

			if (type.IsPrimitive)
			{ // int, long, bool, ...
				return null;
			}
			if (typeof(Delegate).IsAssignableFrom(type))
			{ // delegate, Func<..>, Action<..>, WaitCallback, ...
				return null;
			}

			// Special case for Nullable<T> types
			var nullable = Nullable.GetUnderlyingType(type);
			if (nullable != null)
			{
				var def = ResolveJsonType(nullable);
				if (def == null) return null; // we don't know how to handle this type!
				return CreateNullableTypeWrapper(type, def);
			}

			// quick test for KeyValuePair<TKey, TValue>
			if (type.Name == "KeyValuePair`2")
			{
				return CreateFromKeyValuePair(type);
			}

			return CreateFromReflection(type);
		}

		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		[RequiresUnreferencedCode(AotMessages.TypeMightBeRemoved)]
		private CrystalJsonTypeDefinition CreateFromKeyValuePair(Type type)
		{
			// We have an input that looks like "{ Key: ..., Value: ... }", and we want to convert it into the corresponding KeyValuePair<TKey, TValue>

			var args = type.GetGenericArguments();
			var keyType = args[0];
			var valueType = args[1];

			var prmKey = Expression.Parameter(typeof(object), "key");
			var prmValue = Expression.Parameter(typeof(object), "value");

			// (object key, object value) => (object) new KeyValuePair<TKey, TValue>((TKey) key, (TValue) value)
			var construct = Expression.Lambda<Func<object?, object?, object>>(
				Expression
					.New(type.GetConstructors().Single(), prmKey.CastFromObject(keyType), prmValue.CastFromObject(valueType))
					.BoxToObject(),
				$"<>_KV_{keyType.Name}_{valueType.Name}_Unpack",
				true,
				[ prmKey, prmValue ]
			).Compile();

			var keyConverter = GetConverterFor(keyType);
			var valueConverter = GetConverterFor(valueType);
			var empty = type.GetDefaultValue();

			CrystalJsonTypeBinder binder = (v, t, r) =>
			{
				var obj = v.AsObjectOrDefault();
				if (obj is null || obj.Count == 0) return empty; // an empty object is the empty pair, as an empty array is on the other shape

				// a standalone pair is spelled "key"/"value" by the legacy DataContractJsonSerializer, and "Key"/"Value" by our own writer (and by the pair-array shape of a dictionary): accept both
				bool hasKey = obj.TryGetValue("Key", out var key) || obj.TryGetValue("key", out key);
				bool hasValue = obj.TryGetValue("Value", out var value) || obj.TryGetValue("value", out value);
				if (!hasKey && !hasValue)
				{ // neither spelling is present: reject instead of silently returning a default-filled pair
					throw new JsonBindingException($"Cannot bind a JSON Object to {t.GetFriendlyName()}: expected an object carrying 'Key'/'Value' or 'key'/'value' members.", null, obj, t);
				}

				return construct(
					keyConverter.BindJsonValue(key ?? JsonNull.Missing, r),
					valueConverter.BindJsonValue(value ?? JsonNull.Missing, r)
				);
			};

			var keyProperty = type.GetProperty("Key")!;
			var valueProperty = type.GetProperty("Value")!;

			//REVIEW: not sure if this is necessary, since we already have a custom binder?
			var members = new[]
			{
				new CrystalJsonMemberDefinition()
				{
					Type = keyType,
					Name = "Key",
					OriginalName = "Key",
					EncodedName = new("Key"),
					Flags = CrystalJsonMemberFlags.ReadOnly | CrystalJsonMemberFlags.Key,
					NullableOfType = GetNullableType(keyType),
					DefaultValue = keyType.GetDefaultValue(),
					Getter = keyProperty.CompileGetter(),
					Setter = null, //TODO: private setter?
					//TODO: visitor? binder?
					Visitor = (_, _, _, _) => throw new NotImplementedException(),
					Binder = (_, _, _) => throw new NotImplementedException(),
				},
				new CrystalJsonMemberDefinition()
				{
					Type = valueType,
					Name = "Value",
					OriginalName = "Value",
					EncodedName = new("Value"),
					NullableOfType = GetNullableType(valueType),
					DefaultValue = valueType.GetDefaultValue(),
					Flags = CrystalJsonMemberFlags.ReadOnly,
					Getter = valueProperty.CompileGetter(),
					Setter = null, //TODO: private setter?
					//TODO: visitor? binder?
					Visitor = (_, _, _, _) => throw new NotImplementedException(),
					Binder = (_, _, _) => throw new NotImplementedException(),
				}
			};

			return new(type, CrystalJsonTypeFlags.None, binder, null, members, null, null, null, null, null);
		}

		public object? BindJsonValue(Type? type, JsonValue? value)
		{
#if DEBUG_JSON_BINDER
			Debug.WriteLine(this.GetType().Name + ".BindValue(" + type + ", " + value + ")");
#endif

			if (value == null) return null;

			if (value.Type != JsonType.Null && TryGetCustomConverter(type, out var converter))
			{
				return converter.BindJsonValue(value, this.Custom);
			}

			switch (value.Type)
			{
				case JsonType.Null:
				{
					return null;
				}
				case JsonType.Object:
				{
					return BindJsonObject(type, value as JsonObject);
				}
				case JsonType.Array:
				{
					return BindJsonArray(type, value as JsonArray);
				}
				default:
				{
					return value.Bind(type, this);
				}
			}
		}

		public object? BindJsonObject(Type? type, JsonObject? value)
		{
#if DEBUG_JSON_BINDER
			Debug.WriteLine(this.GetType().Name + ".BindObject(" + type + ", " + value + ")");
#endif
			if (value == null) return null;
			type ??= typeof(object);

			if (TryGetCustomConverter(type, out var converter))
			{
				return converter.BindJsonValue(value, this.Custom);
			}

			if (type.IsAssignableTo(typeof(JsonValue)))
			{
				if (typeof(JsonObject) == type || typeof(JsonValue) == type)
				{ // This is already an Object!
					return value;
				}
				throw JsonBindingException.CannotBindJsonObjectToThisType(value, type);
			}

			// some types are not object
			if (type.IsPrimitive || typeof(string) == type || typeof(DateTime) == type || typeof(decimal) == type)
			{
				throw JsonBindingException.CannotBindJsonObjectToThisType(value, type);
			}

			// DataContractJsonSerializer writes a DateTimeOffset as an object, so convert it here. This is the one sanctioned
			// exception to the rule that a JSON object is not a valid representation of an opaque value type: the shape is
			// observed in the field. Running before the member binder also keeps the type out of that rejection.
			if (typeof(DateTimeOffset) == type || typeof(DateTimeOffset?) == type)
			{
				return value.ToDateTimeOffset();
			}

			if (!CrystalJson.IsReflectionSupported) throw new JsonReflectionDisabledException(type);
			return CrystalJsonParser.DeserializeCustomClassOrStruct(value, type, this);
		}

		private static readonly QuasiImmutableCache<Type, Func<CrystalJsonTypeResolver, JsonArray?, object?>> DefaultArrayBinders = new(TypeEqualityComparer.Default);

		public object? BindJsonArray(Type? type, JsonArray? array)
		{
			if (array != null && TryGetCustomConverter(type, out var converter))
			{
				return converter.BindJsonValue(array, this.Custom);
			}
			if (!CrystalJson.IsReflectionSupported) throw new JsonReflectionDisabledException(type ?? typeof(object));
			return DefaultArrayBinders.GetOrAdd(type ?? typeof(object), CreateDefaultJsonArrayBinder)(this, array);
		}

		[RequiresUnreferencedCode("JSON array binding uses reflection over the collection and element types; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder(Type? type)
		{
#if DEBUG_JSON_BINDER
			Debug.WriteLine(this.GetType().Name + ".BindArray(" + type + ", " + array + ")");
#endif

			if (type == null || typeof(object) == type)
			{ // Auto-detect?
				return (_, array) => array?.ToObject();
			}

			if (type.IsAssignableTo(typeof(JsonValue)))
			{
				if (typeof(JsonArray) == type || typeof(JsonValue) == type)
				{ // This is already an Array!
					return (_, array) => array;
				}
				return CreateDefaultJsonArrayBinder_Invalid(type);
			}

			if (Nullable.GetUnderlyingType(type) is { } underlyingType)
			{ // ex: ImmutableArray<T>?
				var binder = CreateDefaultJsonArrayBinder(underlyingType);
				return (resolver, array) => array is null ? null : binder(resolver, array);
			}

			if (typeof(string) == type)
			{ // We cannot convert an array into a string
				return CreateDefaultJsonArrayBinder_Invalid(type); //note: prevents from falling through to the IEnumerable check below
			}

			if (IsUnionType(type))
			{ // one of the cases can be a collection
				return CreateDefaultJsonArrayBinder_Union(type);
			}

			if (type.IsArray)
			{ // return type is an array (T[])

				if (type.GetArrayRank() != 1)
				{ // multi-dimensional arrays (T[,]) have no JSON representation (same rule as System.Text.Json); jagged arrays (T[][]) are fine
					return CreateDefaultJsonArrayBinder_Invalid(type);
				}

				// ex:
				// if we are called with type == typeof(int), we must output an int[]
				// if we are called with type == typeof(int[]), we must output a 2-dimensional array of type 'int[][]'

				Type elementType = type.GetElementType()!;
				if (elementType == typeof(bool)) return static (_, array) => array?.ToBoolArray();
				if (elementType == typeof(string)) return static (_, array) => array?.ToStringArray();
				if (elementType == typeof(int)) return static (_, array) => array?.ToInt32Array();
				if (elementType == typeof(long)) return static (_, array) => array?.ToInt64Array();
				if (elementType == typeof(double)) return static (_, array) => array?.ToDoubleArray();
				if (elementType == typeof(float)) return static (_, array) => array?.ToSingleArray();
				if (elementType == typeof(Guid)) return static (_, array) => array?.ToGuidArray();
				if (elementType == typeof(Uuid128)) return static (_, array) => array?.ToUuid128Array();
				if (elementType == typeof(DateTime)) return static (_, array) => array?.ToDateTimeArray();
				if (elementType == typeof(DateTimeOffset)) return static (_, array) => array?.ToDateTimeOffsetArray();
				if (elementType == typeof(NodaTime.Instant)) return static (_, array) => array?.ToInstantArray();
				if (elementType == typeof(decimal)) return static (_, array) => array?.ToDecimalArray();
#if NET5_0_OR_GREATER
				// System.Half does not exist on netstandard2.0
				if (elementType == typeof(Half)) return static (_, array) => array?.ToHalfArray();
#endif
				return CreateDefaultJsonArrayBinder_Filler(nameof(FillArray), elementType);
			}

			if (type.IsGenericInstanceOf(typeof(IDictionary<,>)) || (type.IsInterface && type.IsGenericInstanceOf(typeof(IReadOnlyDictionary<,>))))
			{
				if (type.IsInterface || type.IsAssignableTo<IDictionary>() || type.GetConstructor(Type.EmptyTypes) != null)
				{ // dictionaries normally bind from a JSON object, but the dictionary binder also reads the
				  // legacy DCJS output shape [ { "Key": ..., "Value": ... }, ... ]: defer to it when it exists
					return CreateDefaultJsonArrayBinder_LegacyPairs(type);
				}
			}

			// is this a List<T> or other generic collection type?
			if (type.IsGenericType)
			{
				// If the type derives from ICollection<> or IList<>, we will create a mutable List<T>
				// If the type only implements IEnumerable<>, we will create a ReadOnlyCollection<T>

				// If the caller requests an interface, we will choose the most appropriate type
				// If the caller specifies a concrete type:
				// - If this is a known type (List<T>, ReadOnlyCollection<T>, ImmutableList<T>), we can use the dedicated filler method
				// - If not, we have to construct the type manually, and call Add() or AddRange() (like the compiler does with collection initializers)
				string? filler = null;

				if (type.IsGenericInstanceOf(typeof(IEnumerable<>)))
				{
					if (type.IsInterface)
					{ // find the best fallback implementation for this interface

						if (type.IsGenericInstanceOf(typeof(IReadOnlyCollection<>)))
						{ // IReadOnlyCollection<T>, IImmutableXYZ<T>, ...
							if (type.IsGenericInstanceOf(typeof(IImmutableList<>)))
							{ // => ImmutableList<T>
								filler = nameof(FillImmutableList);
							}
							else if (type.IsGenericInstanceOf(typeof(IImmutableSet<>)))
							{ // => ImmutableHashSet<T>
								filler = nameof(FillImmutableHashSet);
							}
#if NET5_0_OR_GREATER
							// IReadOnlySet<T> does not exist on netstandard2.0/net472
							else if (type.IsGenericInstanceOf(typeof(IReadOnlySet<>)))
							{ // => HashSet<T> (a ReadOnlyCollection<T> would not implement the interface)
								filler = nameof(FillHashSet);
							}
#endif
							else
							{ // => ReadOnlyCollection<T>
								filler = nameof(FillReadOnlyCollection);
							}
						}
						else if (type.IsGenericInstanceOf(typeof(ICollection<>)))
						{  // List<T>, HashSet<T>, ...
							if (type.IsGenericInstanceOf(typeof(IList<>)))
							{ // => List<T>
								filler = nameof(FillList);
							}
							else if (type.IsGenericInstanceOf(typeof(ISet<>)))
							{ // => HashSet<T>
								filler = nameof(FillHashSet);
							}
							else
							{ // => List<T> also ?
								filler = nameof(FillList);
							}
						}
						else if (type.IsSameGenericType(typeof(IImmutableQueue<>)))
						{ // => ImmutableQueue<T>
							filler = nameof(FillImmutableQueue);
						}
						else if (type.IsSameGenericType(typeof(IImmutableStack<>)))
						{ // => ImmutableStack<T>
							filler = nameof(FillImmutableStack);
						}
						else if (type.IsSameGenericType(typeof(IProducerConsumerCollection<>)))
						{ // => ConcurrentQueue<T>
							filler = nameof(FillConcurrentQueue);
						}
						else
						{ // => caller does not care
							filler = nameof(FillEnumerable);
						}
					}
					else
					{ // is this something we know about ?

						// note: exact matches only! a user subclass (ex: ProductList : List<Product>) must NOT receive a plain
						// List<Product>, which would not be assignable to the declared member; it falls through to the
						// "construct and Add()" case below, which instantiates the actual declared type.

						if (type.IsSameGenericType(typeof(List<>)))
						{
							filler = nameof(FillList);
						}
						else if (type.IsSameGenericType(typeof(HashSet<>)))
						{
							filler = nameof(FillHashSet);
						}
						else if (type.IsSameGenericType(typeof(ReadOnlyCollection<>)))
						{
							filler = nameof(FillReadOnlyCollection);
						}
						else if (type.IsSameGenericType(typeof(ImmutableList<>)))
						{
							filler = nameof(FillImmutableList);
						}
						else if (type.IsSameGenericType(typeof(ImmutableArray<>)))
						{
							filler = nameof(FillImmutableArray);
						}
						else if (type.IsSameGenericType(typeof(ImmutableHashSet<>)))
						{
							filler = nameof(FillImmutableHashSet);
						}
						else if (type.IsSameGenericType(typeof(ImmutableSortedSet<>)))
						{ // note: must NOT receive an ImmutableHashSet<T>, which would not be assignable
							filler = nameof(FillImmutableSortedSet);
						}
						else if (type.IsSameGenericType(typeof(Queue<>)))
						{
							filler = nameof(FillQueue);
						}
						else if (type.IsSameGenericType(typeof(Stack<>)))
						{
							filler = nameof(FillStack);
						}
						else if (type.IsSameGenericType(typeof(ConcurrentQueue<>)))
						{
							filler = nameof(FillConcurrentQueue);
						}
						else if (type.IsSameGenericType(typeof(ConcurrentStack<>)))
						{
							filler = nameof(FillConcurrentStack);
						}
						else if (type.IsSameGenericType(typeof(ConcurrentBag<>)))
						{
							filler = nameof(FillConcurrentBag);
						}
						else if (type.IsSameGenericType(typeof(ImmutableQueue<>)))
						{
							filler = nameof(FillImmutableQueue);
						}
						else if (type.IsSameGenericType(typeof(ImmutableStack<>)))
						{
							filler = nameof(FillImmutableStack);
						}
						else if (type.IsSameGenericType(typeof(FrozenSet<>)))
						{
							filler = nameof(FillFrozenSet);
						}
#if NET9_0_OR_GREATER
						else if (type.IsSameGenericType(typeof(ReadOnlySet<>)))
						{
							filler = nameof(FillReadOnlySet);
						}
#endif
						else if (type.IsSameGenericType(typeof(ArraySegment<>)))
						{
							filler = nameof(FillArraySegment);
						}
					}
				}

				if (filler != null)
				{
#if FULL_DEBUG
					System.Diagnostics.Debug.WriteLine("JsonArray: Using filler '" + filler + "' for type " + type.GetFriendlyName());
#endif
					var elementType = type.GetGenericArguments()[0];
					if (filler == nameof(FillList))
					{ // special cases!
						if (elementType == typeof(bool)) return static (_, array) => array?.ToBoolList();
						if (elementType == typeof(string)) return static (_, array) => array?.ToStringList();
						if (elementType == typeof(int)) return static (_, array) => array?.ToInt32List();
						if (elementType == typeof(long)) return static (_, array) => array?.ToInt64List();
						if (elementType == typeof(double)) return static (_, array) => array?.ToDoubleList();
						if (elementType == typeof(float)) return static (_, array) => array?.ToSingleList();
						if (elementType == typeof(Guid)) return static (_, array) => array?.ToGuidList();
						if (elementType == typeof(Uuid128)) return static (_, array) => array?.ToUuid128List();
						if (elementType == typeof(DateTime)) return static (_, array) => array?.ToDateTimeList();
						if (elementType == typeof(DateTimeOffset)) return static (_, array) => array?.ToDateTimeOffsetList();
						if (elementType == typeof(NodaTime.Instant)) return static (_, array) => array?.ToInstantList();
						if (elementType == typeof(decimal)) return static (_, array) => array?.ToDecimalList();
#if NET5_0_OR_GREATER
						// System.Half does not exist on netstandard2.0
						if (elementType == typeof(Half)) return static (_, array) => array?.ToHalfList();
#endif
					}
					return CreateDefaultJsonArrayBinder_Filler(filler, elementType);
				}

				if (type.IsGenericInstanceOf(typeof(KeyValuePair<,>)))
				{
					var binder = CreateBinderForKeyValuePair(type);
					if (binder != null) return CreateDefaultJsonArrayBinder_Binder(type, binder);
				}
			}

			if (type == typeof(IVarTuple))
			{
				return CreateDefaultJsonArrayBinder_STuple(type);
			}

#if !NETSTANDARD2_0
			// System.Runtime.CompilerServices.ITuple is not visible to netstandard2.0
			if (typeof(System.Runtime.CompilerServices.ITuple).IsAssignableFrom(type))
			{
				return CreateDefaultJsonArrayBinder_ITuple(type);
			}
#else
			// ITuple is not visible to the netstandard2.0 compiler, but the runtime usually carries it: probe dynamically
			if (RuntimeITuple.IsTuple(type))
			{
				return CreateDefaultJsonArrayBinder_ITuple(type);
			}
#endif

			var staticMethod = type.GetMethod("JsonUnpack", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (staticMethod != null)
			{
				var binder = CreateBinderStaticJsonBindable(type, staticMethod);
				Contract.Debug.Assert(binder != null);
				return CreateDefaultJsonArrayBinder_Binder(type, binder);
			}

			// look for a method with a same name (before the introduction of static methods in interfaces)
			if (type.IsGenericInstanceOf(typeof(IJsonDeserializable<>)))
			{ // use the method defined in the interface
				var binder = CreateStaticJsonDeserializerBinder(type);
				return CreateDefaultJsonArrayBinder_Binder(type, binder);
			}

			staticMethod = type.GetMethod("JsonDeserialize", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (staticMethod != null)
			{
				var binder = CreateBinderStaticJsonSerializable(type, staticMethod);
				Contract.Debug.Assert(binder != null);
				return CreateDefaultJsonArrayBinder_Binder(type, binder);
			}

			if (type == typeof(IDictionary))
			{ // non-generic dictionary, from an array of { "Key": .., "Value": .. }
				return CreateDefaultJsonArrayBinder_LegacyPairs(type);
			}

			if (type == typeof(ArrayList))
			{ // legacy untyped list: elements are bound as CLR objects
				return static (resolver, array) => array is null ? null : FillArrayList(resolver, array);
			}

			if (type == typeof(Queue))
			{
				return static (resolver, array) => array is null ? null : new Queue(FillArrayList(resolver, array));
			}

			if (type == typeof(Stack))
			{ // the output holds the top of the stack first
				return static (resolver, array) =>
				{
					if (array is null) return null;
					var items = FillArrayList(resolver, array);
					items.Reverse();
					return new Stack(items);
				};
			}

			if (type.IsConcrete() && type.GetConstructor(Type.EmptyTypes) != null)
			{
				if (type.IsAssignableTo<IDictionary>())
				{ // non-generic dictionary (Hashtable, ...) read from the legacy DCJS output shape [ { "Key": .., "Value": .. } ]:
				  // defer to the object-route binder, which tolerates that output
					return CreateDefaultJsonArrayBinder_LegacyPairs(type);
				}

				var collectionType = type.FindGenericType(typeof(ICollection<>));
				if (collectionType != null)
				{ // Collection<T>, ObservableCollection<T>, user subclasses of Collection<T>/List<T>, ... : construct an
				  // instance of the declared type and call Add() for each element, like a collection initializer would
					return CreateDefaultJsonArrayBinder_AddableCollection(type, collectionType.GetGenericArguments()[0]);
				}

				var enumerableType = type.FindGenericType(typeof(IEnumerable<>));
				if (enumerableType != null)
				{ // duck-typed collection: IEnumerable<T> plus a public Add(T) method without ICollection<T>, the same
				  // pattern the C# compiler accepts for collection initializers (and that DataContractSerializer supports)
					var elementType = enumerableType.GetGenericArguments()[0];
					if (type.GetMethod("Add", BindingFlags.Instance | BindingFlags.Public, null, [ elementType ], null) != null)
					{
						return CreateDefaultJsonArrayBinder_DuckAddCollection(type, elementType);
					}
				}
				else if (type.IsAssignableTo<IEnumerable>())
				{ // pre-generics duck-typed collection (StringCollection, CollectionBase subclasses, ...): a public Add
				  // method with a single parameter defines the element type
					var adder = FindSingleParameterAddMethod(type);
					if (adder != null)
					{
						return CreateDefaultJsonArrayBinder_DuckAddCollection(type, adder.GetParameters()[0].ParameterType);
					}
				}
			}

			if (type.IsAssignableTo<IEnumerable>())
			{
				// the boxed fallback produces a List<object?> (or ReadOnlyCollection<object?>): if the declared type
				// cannot accept that instance, fail now with a binding error instead of handing back a value that a
				// lenient setter downstream would silently degrade to null
				var boxedType = type.IsAssignableTo<ICollection>() ? typeof(List<object?>) : typeof(ReadOnlyCollection<object?>);
				if (!type.IsAssignableFrom(boxedType))
				{
					return CreateDefaultJsonArrayBinder_Invalid(type);
				}
				return CreateDefaultJsonArrayBinder_Boxed(type);
			}

			// we don't know how to bind this type of collection
			return CreateDefaultJsonArrayBinder_Invalid(type);
		}

		/// <summary>Binds an array of legacy key/value pairs with the custom binder of a dictionary type</summary>
		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_LegacyPairs(Type type)
		{
			return (resolver, array) =>
			{
				if (array is null) return null;
				if (resolver.TryResolveTypeDefinition(type, out var typeDef) && typeDef.CustomBinder is not null)
				{
					return typeDef.CustomBinder(array, type, resolver);
				}
				throw JsonBindingException.CannotBindJsonArrayToThisType(array, type);
			};
		}

		/// <summary>Binds an array with the custom binder of a union</summary>
		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_Union(Type type)
		{
			return (resolver, array) => array is null ? null
				: resolver.TryResolveTypeDefinition(type, out var typeDef) && typeDef.CustomBinder is not null ? typeDef.CustomBinder(array, type, resolver)
				: throw JsonBindingException.CannotBindJsonArrayToThisType(array, type);
		}

		private static CrystalJsonTypeBinder CreateStaticJsonDeserializerBinder(Type type)
		{
			var m = typeof(CrystalJsonTypeResolver)
				.GetMethod(nameof(BindJsonDeserializer), BindingFlags.Static | BindingFlags.NonPublic)!
				.MakeGenericMethod(type);

#if NET5_0_OR_GREATER
			return m.CreateDelegate<CrystalJsonTypeBinder>();
#else
			return (CrystalJsonTypeBinder) m.CreateDelegate(typeof(CrystalJsonTypeBinder)); // the generic CreateDelegate<T>() overload is .NET 5+
#endif
		}

		private static object? BindJsonDeserializer<TValue>(JsonValue? value, Type type, ICrystalJsonTypeResolver resolver) where TValue : IJsonDeserializable<TValue>
		{
			if (value is null or JsonNull) return null;
#if NET7_0_OR_GREATER
			return TValue.JsonDeserialize(value, resolver);
#else
			// static interface dispatch needs runtime support this target lacks: go through the reflection-based dispatcher
			return JsonDeserializableDispatcher<TValue>.Invoke(value, resolver);
#endif
		}

		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_Boxed(Type type)
		{
			return (resolver, array) => ConvertToBoxedEnumerable(type, array, resolver.BindJsonValue);
		}

		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_STuple(Type type)
		{
			return (resolver, array) => ConvertToSTuple(type, array, resolver.BindJsonValue);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_ITuple(Type type)
		{
			var filler = CreateBinderForValueTuple(type);
			return (resolver, array) => filler(array, type, resolver);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_Filler(string filler, Type elementType)
		{
			return (resolver, array) => resolver.InvokeFiller(filler, elementType, array);
		}

		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_Binder(Type type, CrystalJsonTypeBinder binder)
		{
			return (resolver, array) => binder(array, type, resolver);
		}

		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_Invalid(Type type)
		{
			return (_, array) => throw JsonBindingException.CannotBindJsonArrayToThisType(array, type);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_AddableCollection(Type type, Type elementType)
		{
			var m = typeof(CrystalJsonTypeResolver)
				.GetMethod(nameof(FillAddableCollection), BindingFlags.Static | BindingFlags.NonPublic)!
				.MakeGenericMethod(type, elementType);
#if NET5_0_OR_GREATER
			return m.CreateDelegate<Func<CrystalJsonTypeResolver, JsonArray?, object?>>();
#else
			return (Func<CrystalJsonTypeResolver, JsonArray?, object?>) m.CreateDelegate(typeof(Func<CrystalJsonTypeResolver, JsonArray?, object?>)); // the generic CreateDelegate<T>() overload is .NET 5+
#endif
		}

		[UsedImplicitly]
		private static object? FillAddableCollection<TCollection, TElement>(CrystalJsonTypeResolver resolver, JsonArray? array)
			where TCollection : ICollection<TElement>, new()
		{
			if (array == null) return null;

			var elementType = typeof(TElement);
			var collection = new TCollection();
			foreach (var item in array)
			{
				try
				{
					collection.Add(resolver.BindJsonValue(elementType, item) is { } value ? (TElement) value : default!);
				}
				catch (Exception ex)
				{
					if (TryMapException(ex, collection.Count, elementType, item, out var mapped))
					{
						throw mapped;
					}
					throw;
				}
			}
			return collection;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static MethodInfo? FindSingleParameterAddMethod(Type type)
		{
			// prefer a typed overload (Add(string), Add(Foo)) over the untyped Add(object)
			MethodInfo? fallback = null;
			foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Public))
			{
				if (m.Name != "Add") continue;
				var prms = m.GetParameters();
				if (prms.Length != 1) continue;
				if (prms[0].ParameterType != typeof(object)) return m;
				fallback = m;
			}
			return fallback;
		}

		private static ArrayList FillArrayList(CrystalJsonTypeResolver resolver, JsonArray array)
		{
			var res = new ArrayList(array.Count);
			foreach (var item in array)
			{
				res.Add(resolver.BindJsonValue(typeof(object), item));
			}
			return res;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static Func<CrystalJsonTypeResolver, JsonArray?, object?> CreateDefaultJsonArrayBinder_DuckAddCollection(Type type, Type elementType)
		{
			// compile: (collection, item) => ((TCollection) collection).Add((TElement) item)
			var method = type.GetMethod("Add", BindingFlags.Instance | BindingFlags.Public, null, [ elementType ], null)!;
			var prmCollection = Expression.Parameter(typeof(object), "collection");
			var prmItem = Expression.Parameter(typeof(object), "item");
			var call = (Expression) Expression.Call(prmCollection.CastFromObject(type), method, prmItem.CastFromObject(elementType));
			if (call.Type != typeof(void))
			{ // some Add methods return a value (ex: the ArrayList style "public int Add(..)"), which an Action<> body cannot carry
				call = Expression.Block(typeof(void), call);
			}
			var defaultItem = elementType.GetDefaultValue(); // a null item cannot be cast to a value type
			var adder = Expression.Lambda<Action<object, object?>>(call, "<>_" + type.GetFriendlyName() + "_Add", true, [ prmCollection, prmItem ]).Compile();

			return (resolver, array) =>
			{
				if (array == null) return null;
				var instance = Activator.CreateInstance(type)!;
				int index = 0;
				foreach (var item in array)
				{
					try
					{
						adder(instance, resolver.BindJsonValue(elementType, item) ?? defaultItem);
					}
					catch (Exception ex)
					{
						if (TryMapException(ex, index, elementType, item, out var mapped))
						{
							throw mapped;
						}
						throw;
					}
					++index;
				}
				return instance;
			};
		}

		private static object? ConvertToBoxedEnumerable(Type type, JsonArray? array, Func<Type, JsonValue?, object?> convert)
		{
			if (array == null) return null;

			var res = new List<object?>(array.Count);
			foreach (var item in array)
			{
				res.Add(convert(typeof(object), item));
			}

			if (type.IsAssignableTo<ICollection>())
			{ // Modifiable ?
				return res;
			}
			else
			{ // Non modifiable
				return new ReadOnlyCollection<object?>(res);
			}
		}

		private static object? ConvertToSTuple(Type _, JsonArray? array, Func<Type, JsonValue?, object?> convert)
		{
			if (array == null) return null;
			var res = array.Count != 0 ? new object?[array.Count] : [ ];
			int p = 0;
			foreach (var item in array)
			{
				res[p++] = convert(typeof(object), item);
			}
			return new ListTuple<object?>(res, 0, res.Length);
		}

		private Func<Type, JsonValue?, object?>? m_cachedValueBinder;

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private object? InvokeFiller(
			string name,
			Type type,
			JsonArray? array
		)
		{
			try
			{
				return GetFillerMethod(this.GetType(), name, type).Invoke(this, [ array, m_cachedValueBinder ??= this.BindJsonValue ]);
			}
			catch (TargetInvocationException e) when (e.InnerException != null)
			{ // an item failed to bind: report its own exception, not the reflection wrapper
				ExceptionDispatchInfo.Capture(e.InnerException).Throw();
				throw;
			}
		}

		#region Filler Methods...

		/// <summary>Filler methods, by type of resolver, name, and type of item</summary>
		/// <remarks>The key has the type of the item, because two types from different assemblies can have the same full name.</remarks>
		private static readonly QuasiImmutableCache<(Type ResolverType, string Name, Type ResultType), MethodInfo> s_fillers = new();

		[Pure]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static MethodInfo GetFillerMethod(
			Type resolverType,
			string name,
			Type resultType
		)
		{
			return s_fillers.TryGetValue((resolverType, name, resultType), out MethodInfo? mi) ? mi : MakeFillerMethod(resolverType, name, resultType);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static MethodInfo MakeFillerMethod(
			Type resolverType,
			string name,
			Type resultType
		)
		{
			var mi = resolverType.MakeGenericMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy, [ typeof(JsonValue), resultType ]);
			if (mi == null) throw new ArgumentException($"No matching filler method {name} found on {resolverType.GetFriendlyName()}", nameof(name));

			s_fillers.SetItem((resolverType, name, resultType), mi);
			return mi;
		}

		internal static bool TryMapException(Exception ex, int index, Type elementType, JsonValue? child, [MaybeNullWhen(false)] out JsonBindingException mapped)
		{
			if (ex is TargetInvocationException tiEx)
			{
				ex = tiEx.InnerException ?? ex;
			}
			if (ex is JsonBindingException jbEx)
			{
				mapped = Wrap(jbEx, index, elementType, child);
				return true;
			}

			mapped = null;
			return false;

			static JsonBindingException Wrap(JsonBindingException jbEx, int index, Type elementType, JsonValue? child)
			{
				var path = JsonPath.Create(index);
				var reason = jbEx.Reason ?? jbEx.Message;
				if (jbEx.Path != null)
				{
					path = JsonPath.Combine(path, jbEx.Path.Value);
				}
				var targetType = jbEx.TargetType ?? elementType;
				var jsonValue = jbEx.Value ?? child;
				return new($"Cannot bind{(jsonValue != null ? $" JSON {jsonValue.Type} to":"")} field '({elementType.GetFriendlyName()}[]){path}' of type '{targetType.GetFriendlyName()}': {reason}", reason, path, jbEx.Value, targetType, jbEx.InnerException);
			}
		}

		/// <summary>Converts one item of an array into an item of the resulting collection</summary>
		/// <remarks>A null item reads as the default value of its type. An item that cannot be converted fails the whole collection.</remarks>
		private static TOutput ConvertItem<TInput, TOutput>(IList<TInput> array, int index, [InstantHandle] Func<Type, TInput, object?> convert)
		{
			var item = array[index];
			try
			{
				return convert(typeof(TOutput), item) is { } value ? (TOutput) value : default!;
			}
			catch (Exception ex)
			{
				if (TryMapException(ex, index, typeof(TOutput), item as JsonValue, out var mapped))
				{
					throw mapped;
				}
				throw;
			}
		}

		[UsedImplicitly]
		public static TOutput[] FillArray<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var list = new TOutput[array.Count];
			for (int i = 0; i < array.Count; i++)
			{
				list[i] = ConvertItem<TInput, TOutput>(array, i, convert);
			}
			return list;
		}

		[UsedImplicitly]
		public static List<TOutput> FillList<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var list = new List<TOutput>(array.Count);
			for (int i = 0; i < array.Count; i++)
			{
				list.Add(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return list;
		}

		[UsedImplicitly]
		public static HashSet<TOutput> FillHashSet<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var set = new HashSet<TOutput>();
			for (int i = 0; i < array.Count; i++)
			{
				set.Add(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return set;
		}

		[UsedImplicitly]
		public static ImmutableList<TOutput> FillImmutableList<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var list = ImmutableList.CreateBuilder<TOutput>();
			for (int i = 0; i < array.Count; i++)
			{
				list.Add(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return list.ToImmutable();
		}

		[UsedImplicitly]
		public static ImmutableArray<TOutput> FillImmutableArray<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var list = ImmutableArray.CreateBuilder<TOutput>(array.Count);
			for (int i = 0; i < array.Count; i++)
			{
				list.Add(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return list.MoveToImmutable();
		}

		[UsedImplicitly]
		public static ImmutableHashSet<TOutput> FillImmutableHashSet<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var set = ImmutableHashSet.CreateBuilder<TOutput>();
			for (int i = 0; i < array.Count; i++)
			{
				set.Add(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return set.ToImmutable();
		}

		[UsedImplicitly]
		public static ReadOnlyCollection<TOutput> FillReadOnlyCollection<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			return new ReadOnlyCollection<TOutput>(FillList<TInput, TOutput>(array, convert));
		}

		[UsedImplicitly]
		public static ImmutableSortedSet<TOutput> FillImmutableSortedSet<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var set = ImmutableSortedSet.CreateBuilder<TOutput>();
			for (int i = 0; i < array.Count; i++)
			{
				set.Add(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return set.ToImmutable();
		}

		[UsedImplicitly]
		public static Queue<TOutput> FillQueue<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var queue = new Queue<TOutput>(array.Count);
			for (int i = 0; i < array.Count; i++)
			{
				queue.Enqueue(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return queue;
		}

		[UsedImplicitly]
		public static Stack<TOutput> FillStack<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			// the output holds the enumeration order (top of the stack first): push in reverse so that
			// serializing the result again produces the same output (round-trip preserves the order)
			var stack = new Stack<TOutput>(array.Count);
			for (int i = array.Count - 1; i >= 0; i--)
			{
				stack.Push(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return stack;
		}

		[UsedImplicitly]
		public static ConcurrentQueue<TOutput> FillConcurrentQueue<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			var queue = new ConcurrentQueue<TOutput>();
			for (int i = 0; i < array.Count; i++)
			{
				queue.Enqueue(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return queue;
		}

		[UsedImplicitly]
		public static ConcurrentStack<TOutput> FillConcurrentStack<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			// same round-trip-preserving rule as FillStack: the output holds the top of the stack first
			var stack = new ConcurrentStack<TOutput>();
			for (int i = array.Count - 1; i >= 0; i--)
			{
				stack.Push(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return stack;
		}

		[UsedImplicitly]
		public static ConcurrentBag<TOutput> FillConcurrentBag<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			// note: a bag is unordered by contract, so round-trip preserves the CONTENT, not the order
			var bag = new ConcurrentBag<TOutput>();
			for (int i = 0; i < array.Count; i++)
			{
				bag.Add(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return bag;
		}

		[UsedImplicitly]
		public static ImmutableQueue<TOutput> FillImmutableQueue<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			return ImmutableQueue.Create(FillArray<TInput, TOutput>(array, convert));
		}

		[UsedImplicitly]
		public static ImmutableStack<TOutput> FillImmutableStack<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			// same rule as FillStack: the output holds the top of the stack first
			var stack = ImmutableStack<TOutput>.Empty;
			for (int i = array.Count - 1; i >= 0; i--)
			{
				stack = stack.Push(ConvertItem<TInput, TOutput>(array, i, convert));
			}
			return stack;
		}

		[UsedImplicitly]
		public static FrozenSet<TOutput> FillFrozenSet<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			return FillArray<TInput, TOutput>(array, convert).ToFrozenSet();
		}

#if NET9_0_OR_GREATER
		// ReadOnlySet<T> does not exist before .NET 9
		[UsedImplicitly]
		public static ReadOnlySet<TOutput> FillReadOnlySet<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			return new ReadOnlySet<TOutput>(FillHashSet<TInput, TOutput>(array, convert));
		}
#endif

		[UsedImplicitly]
		public static ArraySegment<TOutput> FillArraySegment<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			return new ArraySegment<TOutput>(FillArray<TInput, TOutput>(array, convert));
		}

		[UsedImplicitly]
		public static IEnumerable<TOutput> FillEnumerable<TInput, TOutput>(IList<TInput> array, [InstantHandle] Func<Type, TInput, object> convert)
		{
			// if the caller wants an IEnumerable<T>, we assume the intended purpose is LINQ/foreach, and does not require .Count or being able to change the collection
			// => List<T> is the simplest, but can be modified (Add, Remove)
			// => T[] is more efficient in memory, is also modifiable (arr[2] = xxx)
			// => ImmutableList<T> is overkill
			// => ReadOnlyCollection<T>(...) may be the best compromise ?
			//REVIEW: do we really care about returning a read-only instance?

			return new ReadOnlyCollection<TOutput>(FillArray<TInput, TOutput>(array, convert));
		}

		#endregion

		/// <summary>Types with a declared default value that the current thread is converting</summary>
		[ThreadStatic]
		private static HashSet<Type>? TypesWithPendingDefaultValue;

		/// <summary>Returns the default value of a member: the one declared by <see cref="JsonPropertyAttribute.DefaultValue"/>, or the default of the type</summary>
		/// <returns>The value, and the function that creates a new instance for each object if the value can be modified</returns>
		/// <exception cref="JsonSerializationException">If the declared value cannot be converted into the type of the member</exception>
		private static (object? Value, Func<object?>? Factory) GetMemberDefaultValue(Type declaringType, MemberInfo member, Type memberType, object? declared, IJsonMemberConverterBridge? converter)
		{
			if (declared is null)
			{
				try
				{
					return (memberType.GetDefaultValue(), null);
				}
				catch (Exception e)
				{
					throw CrystalJson.Errors.Serialization_CouldNotGetDefaultValueForMember(declaringType, member, e);
				}
			}

			// the conversion can need the definition of the declaring type, which is the one under construction
			var pending = TypesWithPendingDefaultValue ??= [ ];
			if (!pending.Add(declaringType))
			{
				throw CrystalJson.Errors.Serialization_CouldNotConvertDefaultValueForMember(declaringType, member, CrystalJson.Serialize(declared), null);
			}
			try
			{
				var value = ConvertDefaultValue(declared, memberType, converter);
				return (value, IsSharedDefaultValue(value) ? null : () => ConvertDefaultValue(declared, memberType, converter));
			}
			catch (Exception e) when (!e.IsFatalError())
			{
				throw CrystalJson.Errors.Serialization_CouldNotConvertDefaultValueForMember(declaringType, member, CrystalJson.Serialize(declared), e);
			}
			finally
			{
				pending.Remove(declaringType);
			}
		}

		/// <summary>Tests if all the objects can have the same instance of a default value</summary>
		private static bool IsSharedDefaultValue(object value)
			=> value is string or Uri or Version or Type or JsonString or JsonNumber or JsonBoolean or JsonDateTime
			|| (value.GetType() is { IsValueType: true, IsGenericType: false });

		/// <summary>Returns the type of the items of a collection, or <see langword="null"/> if this is not a collection</summary>
		[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The interfaces of a collection that is the type of a member are preserved")]
		private static Type? GetDefaultItemType(Type type)
		{
			if (type.IsArray) return type.GetElementType();
			if (type == typeof(string) || typeof(JsonValue).IsAssignableFrom(type)) return null;
			if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)) return type.GetGenericArguments()[0];
			foreach (var candidate in type.GetInterfaces())
			{
				if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>)) return candidate.GetGenericArguments()[0];
			}
			return null;
		}

		/// <summary>Converts the declared default value of a member into the type of the member</summary>
		/// <remarks>
		/// <para><c>DefaultValue = 7</c> is an <see cref="int"/>, whatever the type of the member.</para>
		/// <para>A number or a character is converted into another type of number like a C# cast, and so is any value if the type of the member has a conversion operator for it.</para>
		/// <para>Any other value is converted as if it was read from a document: <c>"2024-01-02"</c> for a <see cref="DateTime"/>, or <c>3</c> (seconds) for a <see cref="TimeSpan"/>.</para>
		/// </remarks>
		private static object ConvertDefaultValue(object declared, Type type, IJsonMemberConverterBridge? converter)
		{
			var target = Nullable.GetUnderlyingType(type) ?? type;

			if (declared.GetType() == target || target == typeof(object) || (declared is not Array && target.IsInstanceOfType(declared)))
			{
				return declared is Array array ? array.Clone() : declared;
			}

			bool isNumber = Type.GetTypeCode(target) is >= TypeCode.SByte and <= TypeCode.Decimal; // this is also true for an enum
			if (isNumber && declared is Enum)
			{
				declared = Convert.ChangeType(declared, Enum.GetUnderlyingType(declared.GetType()), CultureInfo.InvariantCulture);
			}
			if (isNumber && declared is char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double)
			{
				var number = ConvertDefaultNumber(declared, target.IsEnum ? Enum.GetUnderlyingType(target) : target);
				return target.IsEnum ? Enum.ToObject(target, number) : number;
			}

			if (!isNumber && GetConversionOperator(declared, target) is { } conversion)
			{
				var operandType = conversion.GetParameters()[0].ParameterType;
				return conversion.Invoke(null, [ operandType.IsInstanceOfType(declared) ? declared : ConvertDefaultNumber(declared, operandType) ])
					?? throw new InvalidCastException($"The conversion operator of type {target.GetFriendlyName()} returned null.");
			}

			if (declared is Array items && converter is null && GetDefaultItemType(target) is { } itemType)
			{ // the items follow the same rules
				foreach (var item in items)
				{
					if (item is null ? itemType.IsValueType && Nullable.GetUnderlyingType(itemType) is null : ConvertDefaultValue(item, itemType, null) is null)
					{
						throw new InvalidCastException($"The items cannot be null in type {target.GetFriendlyName()}.");
					}
				}
			}

			var json = JsonValue.FromValue(declared);
			var value = converter is not null ? converter.UnpackBoxed(json, CrystalJson.DefaultResolver) : json.Bind(type, CrystalJson.DefaultResolver);
			return target.IsInstanceOfType(value) ? value! : throw new InvalidCastException($"The value cannot be read as type {target.GetFriendlyName()}.");
		}

		/// <summary>Converts a number or a character into another type of number, like a C# cast</summary>
		/// <exception cref="InvalidCastException">If a real number is not in the range of a smaller type of real number</exception>
		/// <exception cref="OverflowException">If the value is not in the range of the type</exception>
		private static object ConvertDefaultNumber(object value, Type type)
		{
			if (value is char c)
			{ // ChangeType(..) does not convert a character into a real number
				value = (int) c;
			}
			if (value is not (float or double))
			{
				return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
			}

			double real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
			if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
			{ // ChangeType(..) returns infinity for a number that is too large
				var number = Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
				return !double.IsInfinity(Convert.ToDouble(number, CultureInfo.InvariantCulture)) || double.IsInfinity(real) ? number : throw new InvalidCastException($"The value is not in the range of type {type.GetFriendlyName()}.");
			}

			// ChangeType(..) rounds to the nearest integer, and a cast removes the fraction
			double whole = Math.Truncate(real);
			return Convert.ChangeType(whole < 0 ? Convert.ToInt64(whole) : (object) Convert.ToUInt64(whole), type, CultureInfo.InvariantCulture);
		}

		/// <summary>Returns the conversion operator that a C# cast would use to convert a constant into this type</summary>
		/// <returns><see langword="null"/> if the type does not have a conversion operator for this value</returns>
		[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The declared default values are only read when the serialization by reflection is enabled")]
		private static MethodInfo? GetConversionOperator(object value, Type target)
		{
			var source = value.GetType();
			if (target.IsPrimitive || target.IsArray || target.IsInterface || target == typeof(string) || source.IsArray || typeof(JsonValue).IsAssignableFrom(target)) return null;

			var candidates = new List<(MethodInfo Method, Type Type)>();
			foreach (var method in target.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
			{
				if (method.Name is not ("op_Implicit" or "op_Explicit") || method.ReturnType != target) continue;
				var type = method.GetParameters()[0].ParameterType;
				if (type == source) return method;
				candidates.Add((method, type));
			}

			// same rules as a C# cast: the smallest type that has all the values of the source, or else the largest type
			var larger = candidates.FindAll(x => IsImplicitNumericConversion(source, x.Type) || IsImplicitConstantConversion(value, x.Type));
			foreach (var x in larger)
			{
				if (larger.TrueForAll(y => y.Type == x.Type || IsImplicitNumericConversion(x.Type, y.Type))) return x.Method;
			}
			var smaller = candidates.FindAll(x => IsImplicitNumericConversion(x.Type, source));
			foreach (var x in smaller)
			{
				if (smaller.TrueForAll(y => y.Type == x.Type || IsImplicitNumericConversion(y.Type, x.Type))) return x.Method;
			}
			return null;
		}

		/// <summary>Tests if C# converts a constant into a smaller type of integer without a cast</summary>
		private static bool IsImplicitConstantConversion(object value, Type to)
		{
			if (to.IsEnum) return false;
			var target = Type.GetTypeCode(to);
			return value switch
			{
				int n => target switch
				{
					TypeCode.SByte => n is >= sbyte.MinValue and <= sbyte.MaxValue,
					TypeCode.Byte => n is >= byte.MinValue and <= byte.MaxValue,
					TypeCode.Int16 => n is >= short.MinValue and <= short.MaxValue,
					TypeCode.UInt16 => n is >= ushort.MinValue and <= ushort.MaxValue,
					TypeCode.UInt32 or TypeCode.UInt64 => n >= 0,
					_ => false,
				},
				long n => target is TypeCode.UInt64 && n >= 0,
				_ => false,
			};
		}

		/// <summary>Tests if C# converts a type of number, or a character, into another type of number without a cast</summary>
		private static bool IsImplicitNumericConversion(Type from, Type to)
		{
			if (from.IsEnum || to.IsEnum) return false;
			var target = Type.GetTypeCode(to);
			return Type.GetTypeCode(from) switch
			{
				TypeCode.SByte => target is TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
				TypeCode.Byte => target is >= TypeCode.Int16 and <= TypeCode.Decimal,
				TypeCode.Int16 => target is TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
				TypeCode.Char => target is >= TypeCode.UInt16 and <= TypeCode.Decimal,
				TypeCode.UInt16 => target is >= TypeCode.Int32 and <= TypeCode.Decimal,
				TypeCode.Int32 => target is TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
				TypeCode.UInt32 => target is >= TypeCode.Int64 and <= TypeCode.Decimal,
				TypeCode.Int64 or TypeCode.UInt64 => target is TypeCode.Single or TypeCode.Double or TypeCode.Decimal,
				TypeCode.Single => target is TypeCode.Double,
				_ => false,
			};
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static bool FilterMemberByAttributes(MemberInfo member, bool hasDataContract, ref string? explicitName, ref CrystalJsonMemberFlags flags)
		{
			// [JsonBooleanLiterals(null, ...)] means "do not emit for false", which is the SAME rule as
			// [JsonIgnore(Condition = WhenWritingDefault)] on a bool. Resolving it into the flag here, once at
			// contract build, is what keeps omission a writer-level decision and leaves the converter to answer
			// only "what does true look like".
			if (member.GetCustomAttribute<JsonBooleanLiteralsAttribute>(inherit: true) is { FalseLiteral: null })
			{
				flags |= CrystalJsonMemberFlags.OmitDefaultValues;
			}

			// note: [JsonIgnore] is checked BEFORE the [DataMember] opt-in: an "ignore this member" signal always wins over
			// an "include this member" signal ([DataMember], [JsonProperty], [JsonInclude]), because mixing the two on one
			// member is an application bug, and both serialization paths must resolve it the same way

			{ // "[JsonIgnore]" (System.Text.Json, JSON.NET, or any attribute with that name)
				// we cannot "say the name" of these attributes without referencing their packages,
				// so we have to search using the name. This could break when using code trimming!
				if (member.TryGetCustomAttribute("JsonIgnoreAttribute", true, out var attr) && attr != null)
				{
					// the System.Text.Json attribute has a Condition property that turns the exclusion into a
					// per-member serialization rule; read it by name so any TFM (and any lookalike attribute
					// without the property, like the JSON.NET one) is handled the same way
					switch (attr.GetType().GetProperty("Condition")?.GetValue(attr)?.ToString())
					{
						case "Never":
						{ // always serialized, even when the settings discard nulls or defaults
							flags |= CrystalJsonMemberFlags.AlwaysEmit;
							break;
						}
						case "WhenWritingNull":
						{ // omitted when null, regardless of the settings
							flags |= CrystalJsonMemberFlags.OmitNullValues;
							break;
						}
						case "WhenWritingDefault":
						{ // omitted when equal to the member's default, regardless of the settings
							flags |= CrystalJsonMemberFlags.OmitDefaultValues;
							break;
						}
						default:
						{ // "Always", or an attribute without a Condition: this is the exclusion form, and next to an
							// include signal it is two output contracts on one member: throw (the dual-output
							// DTO is not supported; same family as the conflicting-output-names guard)
							ThrowIfIgnoreConflictsWithIncludeSignal(member);
							return false;
						}
					}
				}
			}

			if (hasDataContract)
			{ // must have an attribute "[DataMember]" to be eligible
				var attr = member.GetCustomAttribute<System.Runtime.Serialization.DataMemberAttribute>(inherit: true);
				if (attr == null)
				{ // skip!
					return false;
				}
				if (attr.IsRequired)
				{ // DCJS semantics on read: the member must be PRESENT in the document (an explicit null satisfies)
					flags |= CrystalJsonMemberFlags.RequiredPresence;
				}
				// one member giving different output names to different serializers is two contracts on one type
				// (ex: [DataMember(Name="code")] for the legacy DCJS output plus a Newtonsoft [JsonProperty("ACTIF")]
				// for another consumer): throw instead of silently picking one of the two. A bare [DataMember]
				// names the member after itself, and that implied name counts the same way.
				ThrowIfConflictingOutputName(member, attr.Name ?? member.Name, attr.Name is not null);
				// check if a custom name is specified
				explicitName = attr.Name ?? explicitName;
				return true;
			}

			{ // [IgnoreDataMember]: the DataContract opt-out for types WITHOUT [DataContract]
				// (on a [DataContract] type the [DataMember] opt-in governs and DCJS itself ignores this attribute,
				// which is why this check sits after the opt-in gate above)
				if (member.GetCustomAttribute<System.Runtime.Serialization.IgnoreDataMemberAttribute>(inherit: true) != null)
				{ // skip!
					return false;
				}
			}

			{ // must not have an attribute called "Ignore" in its name
				// we cannot "say the name" of this attribute without a ref to the Json.NET package,
				// so we have to search using the name. This could break when using code trimming!
				if (member.TryGetCustomAttribute("IgnoreAttribute", true, out var attr) && attr != null)
				{ // skip!
					return false;
				}
			}

			// look for other legacy serialization attributes
			// REVIEW: these are old attributes used during the era of SOAP and XML serialization, maybe we could drop support for them?
				
			{ // must not have "[XmlIgnore]"
				var attr = member.GetCustomAttribute<System.Xml.Serialization.XmlIgnoreAttribute>(inherit: true);
				if (attr != null)
				{ // skip!
					return false;
				}
			}

			{ // [XmlElement]
				var attr = member.GetCustomAttribute<System.Xml.Serialization.XmlElementAttribute>(inherit: true);
				if (attr != null)
				{ // [XmlElement(ElementName="xxx")]
					explicitName = attr.ElementName;
					return true;
				}
			}

			{ // [XmlAttribute]
				var attr = member.GetCustomAttribute<System.Xml.Serialization.XmlAttributeAttribute>(inherit: true);
				if (attr != null)
				{ // [XmlAttribute(AttributeName="xxx")]
					explicitName = attr.AttributeName;
					return true;
				}
			}

			return true;
		}

		/// <summary>Tests if a member carries the System.Text.Json <c>[JsonInclude]</c> attribute (matched by name, so no TFM needs a package reference)</summary>
		private static bool HasJsonIncludeAttribute(MemberInfo member)
			=> member.TryGetCustomAttribute("JsonIncludeAttribute", true, out var attr) && attr != null;

		/// <summary>Tests if a member carries <c>[DataMember]</c> (the DataContract opt-in, which is accessibility-blind by definition)</summary>
		private static bool HasDataMemberAttribute(MemberInfo member)
			=> member.GetCustomAttribute<System.Runtime.Serialization.DataMemberAttribute>(inherit: true) != null;

		/// <summary>Throws when a member excluded by an unconditional <c>[JsonIgnore]</c> also carries an include signal (<c>[DataMember]</c>, <c>[JsonInclude]</c>, or a <c>[JsonProperty]</c>-style naming attribute)</summary>
		/// <remarks>
		/// <para>The population that writes both attributes is the dual-output DTO (one output carried the member, the other did not), and a dual-output DTO is not supported: the remedy is the split, one DTO per serializer.</para>
		/// <para>The message must never suggest adding a <c>Condition</c>: a Condition turns the member into an INCLUDED member with a write rule, so it would resolve the error while shipping the member onto the second output for the first time. The source generator reports the same conflict as error <c>CJSON0008</c>.</para>
		/// </remarks>
		private static void ThrowIfIgnoreConflictsWithIncludeSignal(MemberInfo member)
		{
			string? includeSignal =
				HasDataMemberAttribute(member) ? "DataMember"
				: HasJsonIncludeAttribute(member) ? "JsonInclude"
				: member.TryGetCustomAttribute("JsonPropertyAttribute", true, out var jp) && jp != null ? "JsonProperty"
				: null;
			if (includeSignal != null)
			{
				// compat-surface wording: a DCJS veteran must recognize the two-serializer setup this pattern
				// comes from, instead of concluding the library is broken; a modern developer just follows the fix
				throw new JsonSerializationException($"Member '{member.DeclaringType?.GetFriendlyName()}.{member.Name}' carries an unconditional [JsonIgnore] next to [{includeSignal}]. In a DCJS-era two-serializer setup this pair put the member on one output and kept it off the other; that dual-output pattern is not supported here, because one type cannot serve two output contracts at once: split it into one DTO per serializer, each with a single coherent set of attributes. If one of the two attributes is simply a mistake, remove it.");
			}
		}

		/// <summary>Returns a visitor that routes through a <c>[JsonConverter(typeof(...))]</c> attribute declared on the type itself, if any</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		internal static CrystalJsonTypeVisitor? TryGetAttributeConverterVisitor(Type type)
		{
			var converter = GetAttributeConverter(type);
			if (converter == null) return null;
			return (v, _, _, writer) => converter.PackBoxed(v, writer.Settings, writer.Resolver).JsonSerialize(writer);
		}

		private static readonly QuasiImmutableCache<Type, IJsonMemberConverterBridge?> s_attributeConverters = new(TypeEqualityComparer.Default);

		/// <summary>Returns the converter named by an attribute declared on the type itself, or <see langword="null"/> if there is none</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		internal static IJsonMemberConverterBridge? GetAttributeConverter(Type type)
			=> s_attributeConverters.TryGetValue(type, out var converter) ? converter : s_attributeConverters.GetOrAdd(type, FindCustomJsonConverter(type, type));

		/// <summary>Looks for a <c>[JsonConverter(typeof(...))]</c> attribute (System.Text.Json or Newtonsoft spelling, matched by name+namespace) naming a converter that CrystalJson can execute</summary>
		/// <param name="target">Member or type the attribute decorates</param>
		/// <param name="targetType">Type of the converted values (the member's type, or the decorated type itself)</param>
		/// <returns>A bridge over the converter instance, or <c>null</c> if there is no such attribute, or if it names a type we cannot run (e.g. a real STJ or Newtonsoft converter), which keeps the pre-existing behavior for those sites</returns>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static IJsonMemberConverterBridge? FindCustomJsonConverter(MemberInfo target, Type targetType)
		{
			// the native [JsonConvertWith(typeof(...))] wins over every other converter signal, and throws when
			// the named type lacks the Pack/Unpack pair: it is our own attribute, there is no legacy meaning to preserve
			if (target.GetCustomAttribute<JsonConvertWithAttribute>(inherit: true) is { } native)
			{
				return TryCreateConverterBridge(native.ConverterType, targetType)
					?? throw new InvalidOperationException(BuildConvertWithMismatchMessage(target, native.ConverterType, targetType));
			}

			// [JsonBooleanLiterals(...)] installs a built-in converter, feeding the same per-member slot as [JsonConverter(typeof(...))]
			if (target.GetCustomAttribute<JsonBooleanLiteralsAttribute>(inherit: true) is { } boolLiterals)
			{
				if (targetType != typeof(bool) && Nullable.GetUnderlyingType(targetType) != typeof(bool))
				{
					throw new InvalidOperationException($"[JsonBooleanLiterals] can only be applied to bool or bool? members, but '{target.Name}' is of type {targetType.GetFriendlyName()}.");
				}
				var converter = new JsonBooleanLiteralsConverter(boolLiterals);
				return new JsonMemberConverterBridge<bool>(typeof(JsonBooleanLiteralsConverter), converter, converter);
			}

			foreach (var attr in target.GetCustomAttributes(inherit: true))
			{
				var attrType = attr.GetType();
				if (attrType.Name != "JsonConverterAttribute") continue;
				if (attrType.Namespace is not ("System.Text.Json.Serialization" or "Newtonsoft.Json")) continue;

				if (attrType.GetProperty("ConverterType")?.GetValue(attr) is not Type converterType) continue;

				var bridge = TryCreateConverterBridge(converterType, targetType);
				if (bridge != null)
				{
					return bridge;
				}
				// a converter type we cannot execute (a real STJ/Newtonsoft converter): ignore the attribute,
				// which is exactly what happened before member converters existed (the site keeps its default format)
			}
			return null;
		}

		/// <summary>Instantiates a converter type and wraps it in the non-generic bridge, if it implements <see cref="IJsonPacker{T}"/> and/or <see cref="IJsonDeserializer{T}"/> for the target type</summary>
		/// <remarks>
		/// <para>Recognition is per facet: a converter for a type that is only ever written (or only ever read) may implement a single facet;
		/// the bridge throws on any attempt to use the missing direction.</para>
		/// <para>Accepts a dedicated <see cref="IJsonMemberConverter{T}"/> implementation and a source-generated <see cref="IJsonConverter{T}"/> alike.</para>
		/// </remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static IJsonMemberConverterBridge? TryCreateConverterBridge(Type converterType, Type targetType)
		{
			// the EXACT form wins: a converter declared for T? takes responsibility for the nullable case itself
			// (a PRESENT but unreadable value may map to "no value"), with precedence over the lift; a converter
			// written for T still serves a T? member (the bridge lifts it), which keeps every existing converter
			// working unchanged
			var valueType = targetType;
			bool isPacker = typeof(IJsonPacker<>).MakeGenericType(valueType).IsAssignableFrom(converterType);
			bool isDeserializer = typeof(IJsonDeserializer<>).MakeGenericType(valueType).IsAssignableFrom(converterType);
			if (!isPacker && !isDeserializer && Nullable.GetUnderlyingType(targetType) is { } underlying)
			{
				valueType = underlying;
				isPacker = typeof(IJsonPacker<>).MakeGenericType(valueType).IsAssignableFrom(converterType);
				isDeserializer = typeof(IJsonDeserializer<>).MakeGenericType(valueType).IsAssignableFrom(converterType);
			}
			if (!isPacker && !isDeserializer)
			{
				return null;
			}

			object instance;
			try
			{
				instance = Activator.CreateInstance(converterType) ?? throw new InvalidOperationException("Activator returned null");
			}
			catch (Exception e)
			{
				throw new InvalidOperationException($"Cannot instantiate custom JSON converter '{converterType.GetFriendlyName()}' for type '{targetType.GetFriendlyName()}': it must expose a parameterless constructor.", e);
			}

			return (IJsonMemberConverterBridge) Activator.CreateInstance(
				typeof(JsonMemberConverterBridge<>).MakeGenericType(valueType),
				converterType,
				isPacker ? instance : null,
				isDeserializer ? instance : null)!;
		}

		/// <summary>Builds the rejection message for a <c>[JsonConvertWith]</c> naming a type with no usable facet, with a tailored clause for the T?-converter-on-a-non-nullable-member arity mismatch</summary>
		private static string BuildConvertWithMismatchMessage(MemberInfo target, Type converterType, Type targetType)
		{
			if (targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null)
			{
				var nullableForm = typeof(Nullable<>).MakeGenericType(targetType);
				if (typeof(IJsonPacker<>).MakeGenericType(nullableForm).IsAssignableFrom(converterType) || typeof(IJsonDeserializer<>).MakeGenericType(nullableForm).IsAssignableFrom(converterType))
				{
					return $"[JsonConvertWith] on '{target.DeclaringType?.GetFriendlyName()}.{target.Name}' names '{converterType.GetFriendlyName()}', which implements the converter facets for '{nullableForm.GetFriendlyName()}' while the member is of the non-nullable type '{targetType.GetFriendlyName()}': a converter declared for the nullable form only serves nullable members (it may answer \"no value\", which a non-nullable member cannot hold).";
				}
			}
			return $"[JsonConvertWith] on '{target.Name}' names '{converterType.GetFriendlyName()}', which implements neither IJsonPacker<T> nor IJsonDeserializer<T> for type '{targetType.GetFriendlyName()}'.";
		}

		private static bool FilterMemberByType(MemberInfo _, Type type)
		{
			if (typeof(Delegate).IsAssignableFrom(type))
			{
				// Delegate cannot be serialized, but are frequently found when dumping objects from unit tests (that include hooks or callbacks)
				return false;
			}

			return true;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static JsonPropertyAttribute? FindPropertyAttribute(MemberInfo member)
		{
#if !NETSTANDARD2_0
			System.Text.Json.Serialization.JsonPropertyNameAttribute? fallbackSystemTextJson = null;
#else
			// the netstandard2.0 build does not reference System.Text.Json: recognize its attribute by name+namespace and read
			// its Name via reflection, the same way the Newtonsoft attribute is handled below (so [JsonPropertyName]
			// on consumer DTOs keeps working, just slower)
			Attribute? fallbackSystemTextJson = null;
#endif
			Attribute? fallbackNewtonsoftJson = null;
			JsonPropertyAttribute? nativeJsonProperty = null;
			foreach (var attr in member.GetCustomAttributes(true))
			{
				// look for our own attribute, that has priority (kept, not returned early, so a conflicting foreign name is still seen)
				if (attr is JsonPropertyAttribute jp)
				{
					nativeJsonProperty ??= jp;
					continue;
				}

				// recognize [JsonPropertyName(...)] from System.Text.Json, if present
#if !NETSTANDARD2_0
				if (attr is System.Text.Json.Serialization.JsonPropertyNameAttribute jpn)
				{
					fallbackSystemTextJson = jpn;
				}
#else
				if (attr.GetType().Name == "JsonPropertyNameAttribute" && attr.GetType().Namespace == "System.Text.Json.Serialization")
				{
					fallbackSystemTextJson = (Attribute) attr;
				}
#endif

				// likewise, recognize the attribute from JSON.Net
				//note: since we don't reference the package, we have to test the name+namespace !
				if (attr.GetType().Name == "JsonPropertyAttribute" && attr.GetType().Namespace == "Newtonsoft.Json")
				{
					fallbackNewtonsoftJson = (Attribute) attr;
				}
			}

#if !NETSTANDARD2_0
			string? stjName = fallbackSystemTextJson?.Name;
#else
			string? stjName = fallbackSystemTextJson is null ? null : (string?) fallbackSystemTextJson.GetType().GetProperty("Name")?.GetValue(fallbackSystemTextJson);
#endif
			string? newtonsoftName = fallbackNewtonsoftJson is null ? null : (string?) fallbackNewtonsoftJson.GetType().GetProperty("PropertyName")?.GetValue(fallbackNewtonsoftJson);

			// several JSON naming attributes on one member with DIFFERENT names is a dual-output DTO: reject it, as the
			// generated converter does at build time. Precedence when they AGREE is CrystalJson [JsonProperty] > STJ
			// [JsonPropertyName] > Newtonsoft [JsonProperty]; a disagreement is the defect, and the fix is to split it.
			ThrowIfConflictingJsonOutputNames(member, nativeJsonProperty?.PropertyName, stjName, newtonsoftName);

			// return by priority, faking a [JsonProperty("...")] over the foreign name when there is no native one
			if (nativeJsonProperty is not null) return nativeJsonProperty;
			if (stjName != null) return new JsonPropertyAttribute(stjName);
			if (newtonsoftName != null) return new JsonPropertyAttribute(newtonsoftName);

			// no valid candidate found
			return null;
		}

		/// <summary>Throws if a member carries several JSON naming attributes with different output names (a dual-output DTO)</summary>
		/// <remarks>Precedence when they agree is CrystalJson <c>[JsonProperty]</c> then System.Text.Json <c>[JsonPropertyName]</c> then Newtonsoft <c>[JsonProperty]</c>. A disagreement is the defect, and the generated converter rejects the same shape at build time (<c>CJSON0011</c>).</remarks>
		private static void ThrowIfConflictingJsonOutputNames(MemberInfo member, string? nativeName, string? stjName, string? newtonsoftName)
		{
			string? reference = null;
			string? referenceFamily = null;
			foreach (var (outputName, family) in new[] { (nativeName, "JsonProperty"), (stjName, "JsonPropertyName"), (newtonsoftName, "Newtonsoft.Json.JsonProperty") })
			{
				if (string.IsNullOrEmpty(outputName)) continue;
				if (reference is null)
				{
					reference = outputName;
					referenceFamily = family;
				}
				else if (!string.Equals(outputName, reference, StringComparison.Ordinal))
				{
					throw new JsonSerializationException($"Member '{member.DeclaringType?.GetFriendlyName()}.{member.Name}' declares two different output names: [{referenceFamily}(\"{reference}\")] and [{family}(\"{outputName}\")]. One type cannot serve two output contracts at once: split it into one DTO per serializer, each carrying a single naming attribute.");
				}
			}
		}

		/// <summary>Throws if the member also carries a naming attribute whose output name differs from the one its data contract gives it</summary>
		/// <remarks>Such a member is one type trying to serve two different output contracts at once. Whichever name a serializer
		/// silently picks, one of the two consumers gets the wrong document; the only correct fix is to split the type into one
		/// DTO per contract. The contract name is <c>[DataMember(Name = ...)]</c> when it is spelled and the member's own name
		/// when it is not, because a bare <c>[DataMember]</c> is still a naming decision. (Foreign attributes are matched by
		/// name+namespace, without referencing their packages; same caveat about code trimming as the recognition in
		/// <see cref="FindPropertyAttribute"/>.)</remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static void ThrowIfConflictingOutputName(MemberInfo member, string contractName, bool contractNameIsSpelled)
		{
			foreach (var attr in member.GetCustomAttributes(true))
			{
				var attrType = attr.GetType();
				string? otherName;
				string family;
				if (attr is JsonPropertyAttribute native)
				{
					otherName = native.PropertyName;
					family = "JsonProperty";
				}
				else if (attrType.Name == "JsonPropertyNameAttribute" && attrType.Namespace == "System.Text.Json.Serialization")
				{
					otherName = (string?) attrType.GetProperty("Name")?.GetValue(attr);
					family = "JsonPropertyName";
				}
				else if (attrType.Name == "JsonPropertyAttribute" && attrType.Namespace == "Newtonsoft.Json")
				{
					otherName = (string?) attrType.GetProperty("PropertyName")?.GetValue(attr);
					family = "JsonProperty";
				}
				else
				{
					continue;
				}

				if (!string.IsNullOrEmpty(otherName) && !string.Equals(otherName, contractName, StringComparison.Ordinal))
				{
					string spelling = contractNameIsSpelled ? $"[DataMember(Name=\"{contractName}\")]" : "[DataMember], which names it after the member";
					throw new JsonSerializationException($"Member '{member.DeclaringType?.GetFriendlyName()}.{member.Name}' declares two different output names: the data contract names it '{contractName}' ({spelling}), and [{family}(\"{otherName}\")] names it '{otherName}'. One type cannot serve two output contracts at once: split it into one DTO per serializer, each carrying a single naming attribute.");
				}
			}
		}

		/// <summary>Builds the four <c>[OnSerializing]</c> / <c>[OnSerialized]</c> / <c>[OnDeserializing]</c> / <c>[OnDeserialized]</c> callbacks declared by a type</summary>
		/// <remarks>
		/// <para>Supported signatures: <c>void M()</c> on all four, and <c>void M(JsonValue|JsonObject|JsonArray)</c> on the deserialize pair, which receives the document being bound.</para>
		/// <para>The legacy <c>void M(StreamingContext)</c> shape is REJECTED here, at contract-build time, so the check is paid once per type and never per invocation. Generated converters reject the same shape at compile time, with the same message.</para>
		/// </remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static (Action<object>? OnSerializing, Action<object>? OnSerialized, Action<object, JsonValue?>? OnDeserializing, Action<object, JsonValue?>? OnDeserialized) GetSerializationCallbacks(Type type)
		{
			Action<object>? onSerializing = null, onSerialized = null;
			Action<object, JsonValue?>? onDeserializing = null, onDeserialized = null;

			// Framework types carry these attributes themselves, with the legacy signature: on .NET Framework
			// Dictionary<K,V> and friends declare [OnSerializing] void M(StreamingContext) for the runtime's own
			// serialization stack. Those callbacks are not ours to run, and rejecting them would make a BCL
			// collection unserializable on that TFM, so system types are skipped entirely rather than inspected.
			if (IsSystemAssembly(type.Assembly))
			{
				return (null, null, null, null);
			}

			for (var current = type; current != null && current != typeof(object) && !IsSystemAssembly(current.Assembly); current = current.BaseType)
			{
				foreach (var method in current.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				{
					foreach (var attr in method.GetCustomAttributes(inherit: false))
					{
						// matched by name so this assembly does not have to reference the attribute's own
						switch (attr.GetType().Name)
						{
							case "OnSerializingAttribute": onSerializing ??= BuildVoidCallback(method); break;
							case "OnSerializedAttribute": onSerialized ??= BuildVoidCallback(method); break;
							case "OnDeserializingAttribute": onDeserializing ??= BuildDocumentCallback(method); break;
							case "OnDeserializedAttribute": onDeserialized ??= BuildDocumentCallback(method); break;
						}
					}
				}
			}

			return (onSerializing, onSerialized, onDeserializing, onDeserialized);
		}

		/// <summary>Tests if a type comes from the runtime rather than from application code</summary>
		private static bool IsSystemAssembly(Assembly assembly)
		{
			var name = assembly.GetName().Name;
			return name is "mscorlib" or "System" or "System.Private.CoreLib" or "netstandard"
			    || (name != null && name.StartsWith("System.", StringComparison.Ordinal));
		}

		private static JsonBindingException FailCallbackSignature(MethodInfo method)
			=> new(string.Format(System.Globalization.CultureInfo.InvariantCulture, CrystalJson.Errors.CallbackSignatureNotSupported, method.Name));

		private static JsonBindingException FailCallbackTakesStreamingContext(MethodInfo method)
			=> new(string.Format(System.Globalization.CultureInfo.InvariantCulture, CrystalJson.Errors.CallbackStreamingContextNotSupported, $"{method.DeclaringType?.FullName}.{method.Name}"));

		private static bool TakesStreamingContext(ParameterInfo[] prms)
			=> prms.Length == 1 && prms[0].ParameterType.Name == "StreamingContext";

		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static Action<object> BuildVoidCallback(MethodInfo method)
		{
			var prms = method.GetParameters();
			if (TakesStreamingContext(prms)) throw FailCallbackTakesStreamingContext(method);
			if (prms.Length != 0)
			{
				throw FailCallbackSignature(method);
			}

			var prmInstance = Expression.Parameter(typeof(object), "instance");
			var body = Expression.Call(Expression.Convert(prmInstance, method.DeclaringType!), method);
			return Expression.Lambda<Action<object>>(body, true, [ prmInstance ]).Compile();
		}

		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static Action<object, JsonValue?> BuildDocumentCallback(MethodInfo method)
		{
			var prms = method.GetParameters();
			if (TakesStreamingContext(prms)) throw FailCallbackTakesStreamingContext(method);

			var prmInstance = Expression.Parameter(typeof(object), "instance");
			var prmDocument = Expression.Parameter(typeof(JsonValue), "document");
			var target = Expression.Convert(prmInstance, method.DeclaringType!);

			Expression body;
			if (prms.Length == 0)
			{
				body = Expression.Call(target, method);
			}
			else if (prms.Length == 1 && typeof(JsonValue).IsAssignableFrom(prms[0].ParameterType))
			{ // JsonValue takes the document as-is; JsonObject/JsonArray narrow it (a mismatched document throws, as everywhere else)
				var argType = prms[0].ParameterType;
				Expression arg = argType == typeof(JsonValue)
					? prmDocument
					: Expression.Convert(
						Expression.Call(typeof(JsonValueExtensions), argType == typeof(JsonObject) ? nameof(JsonValueExtensions.AsObject) : nameof(JsonValueExtensions.AsArray), null, prmDocument),
						argType);
				body = Expression.Call(target, method, arg);
			}
			else
			{
				throw FailCallbackSignature(method);
			}

			return Expression.Lambda<Action<object, JsonValue?>>(body, true, [ prmInstance, prmDocument ]).Compile();
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonMemberDefinition[] GetMembersFromReflection(Type type)
		{
			Contract.NotNull(type);

			// test if there are attributes that could impact the serialization
			// note: we do not reference the types explicitly in the code, so that we don't have to reference their assemblies
			bool hasDataContract = type.GetCustomAttribute<DataContractAttribute>(inherit: true) != null;

			var members = new List<CrystalJsonMemberDefinition>();

			// non-public members are invisible by default; two explicit signals opt them in:
			// - [JsonInclude] (System.Text.Json), on any type (a superset of STJ, whose reflection serializer rejects non-public members)
			// - [DataMember] on a [DataContract] type: the DataContract model is accessibility-blind by definition,
			//   and the attribute pair is already the explicit declaration of intent (DCJS fidelity)
			var fields = new List<FieldInfo>(type.GetFields(BindingFlags.Instance | BindingFlags.Public));
			foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
			{
				if (HasJsonIncludeAttribute(field) || (hasDataContract && HasDataMemberAttribute(field)))
				{
					fields.Add(field);
				}
			}

			foreach (var field in fields)
			{
				Contract.Debug.Assert(field != null);

				var fieldType = field.FieldType;
				
				if (!FilterMemberByType(field, fieldType))
				{
					continue;
				}

				var jp = FindPropertyAttribute(field);

				string? explicitName = jp?.PropertyName;
				var flags = CrystalJsonMemberFlags.None;
				if (!FilterMemberByAttributes(field, hasDataContract, ref explicitName, ref flags))
				{
					continue; // skip
				}
				string name = explicitName ?? field.Name;

				CrystalJsonTypeVisitor? visitor;
				CrystalJsonTypeBinder binder;
				var customConverter = FindCustomJsonConverter(field, fieldType);
				if (customConverter != null)
				{ // a [JsonConverter(typeof(...))] on the member takes over both directions
					visitor = (v, _, _, writer) => customConverter.PackBoxed(v, writer.Settings, writer.Resolver).JsonSerialize(writer);
					binder = (v, _, r) => v == null ? null : customConverter.UnpackBoxed(v, r);
				}
				else
				{
					visitor = CrystalJsonVisitor.GetVisitorForType(fieldType, atRuntime: false);
					if (visitor == null) throw new ArgumentException($"Doesn't know how to serialize field {field.Name} of type {fieldType.GetFriendlyName()}", nameof(type));
					binder = GenericJsonValueBinder;
				}

				var (defaultValue, defaultValueFactory) = GetMemberDefaultValue(type, field, fieldType, jp?.DefaultValue, customConverter);

				if (IsInitOnlyMember(field)) flags |= CrystalJsonMemberFlags.InitOnly;
				if (IsRequiredMember(field)) flags |= CrystalJsonMemberFlags.Required;
				if (IsKeyMember(field)) flags |= CrystalJsonMemberFlags.Key;
				if (IsNotNullMemberType(field, fieldType)) flags |= CrystalJsonMemberFlags.NotNull;
				if (defaultValue is not null && !defaultValue.Equals(fieldType.GetDefaultValue())) flags |= CrystalJsonMemberFlags.NonZeroDefault;

				var definition = new CrystalJsonMemberDefinition()
				{
					Type = fieldType,
					Flags = flags,
					Name = name,
					OriginalName = field.Name,
					EncodedName = new(name),
					HasExplicitName = explicitName is not null,
					NullableOfType = GetNullableType(fieldType),
					Attributes = jp,
					DefaultValue = defaultValue,
					DefaultValueFactory = defaultValueFactory,
					Getter = field.CompileGetter(),
					Setter = field.CompileSetter(),
					CustomConverter = customConverter,
					Visitor = visitor,
					Binder = binder,
				};

				members.Add(definition);
			}

			var properties = new List<PropertyInfo>(type.GetProperties(BindingFlags.GetProperty | BindingFlags.Instance | BindingFlags.Public));
			foreach (var property in type.GetProperties(BindingFlags.GetProperty | BindingFlags.Instance | BindingFlags.NonPublic))
			{
				if (HasJsonIncludeAttribute(property) || (hasDataContract && HasDataMemberAttribute(property)))
				{
					properties.Add(property);
				}
			}

			foreach (var property in properties)
			{
				Type propertyType = property.PropertyType;

				if (!FilterMemberByType(property, propertyType))
				{ // skip it!
					continue;
				}

				var jp = FindPropertyAttribute(property);

				string? explicitName = jp?.PropertyName;
				var flags = CrystalJsonMemberFlags.None;
				if (!FilterMemberByAttributes(property, hasDataContract, ref explicitName, ref flags))
				{ // skip it !
					continue; // skip
				}
				string name = explicitName ?? property.Name;

				// [JsonInclude] unlocks the non-public accessors of the property; so does [DataMember] on a
				// [DataContract] type (a public property with a private setter must bind, as it did under DCJS)
				bool includeNonPublic = HasJsonIncludeAttribute(property) || (hasDataContract && HasDataMemberAttribute(property));

				// skip properties that take parameters (possible in VB.NET)
				var method = property.GetGetMethod(includeNonPublic);
				if (method == null || method.GetParameters().Length > 0) continue;

				CrystalJsonTypeVisitor visitor;
				CrystalJsonTypeBinder binder;
				var customConverter = FindCustomJsonConverter(property, propertyType);
				if (customConverter != null)
				{ // a [JsonConverter(typeof(...))] on the member takes over both directions
					visitor = (v, _, _, writer) => customConverter.PackBoxed(v, writer.Settings, writer.Resolver).JsonSerialize(writer);
					binder = (v, _, r) => v == null ? null : customConverter.UnpackBoxed(v, r);
				}
				else
				{
					visitor = CrystalJsonVisitor.GetVisitorForType(propertyType);
					Contract.Debug.Assert(visitor != null);
					binder = GenericJsonValueBinder;
				}

				var getter = property.CompileGetter(includeNonPublic);

				Action<object, object?>? setter;
				method = property.GetSetMethod(includeNonPublic);
				if (method != null && method.GetParameters().Length == 1)
				{ // we have a direct setter
					setter = property.CompileSetter(includeNonPublic);
				}
				else
				{ // attempts to generate a custom setter if there isn't one
					setter = TryCompileAdderForReadOnlyCollection(property);
				}

				if (setter == null) flags |= CrystalJsonMemberFlags.ReadOnly;
				var (defaultValue, defaultValueFactory) = GetMemberDefaultValue(type, property, propertyType, jp?.DefaultValue, customConverter);

				if (IsInitOnlyMember(property)) flags |= CrystalJsonMemberFlags.InitOnly;
				if (IsRequiredMember(property)) flags |= CrystalJsonMemberFlags.Required;
				if (IsKeyMember(property)) flags |= CrystalJsonMemberFlags.Key;
				if (IsNotNullMemberType(property, propertyType)) flags |= CrystalJsonMemberFlags.NotNull;
				if (defaultValue is not null && !defaultValue.Equals(propertyType.GetDefaultValue())) flags |= CrystalJsonMemberFlags.NonZeroDefault;

				var definition = new CrystalJsonMemberDefinition()
				{
					Type = propertyType,
					Flags = flags,
					Name = name,
					OriginalName = property.Name,
					EncodedName = new(name),
					HasExplicitName = explicitName is not null,
					NullableOfType = GetNullableType(propertyType),
					Attributes = jp,
					DefaultValue = defaultValue,
					DefaultValueFactory = defaultValueFactory,
					Getter = getter,
					Setter = setter,
					CustomConverter = customConverter,
					Visitor = visitor,
					Binder = binder,
				};
				members.Add(definition);
			}

			return members.ToArray();
		}

		/// <summary>Tests if a member of a type is decorated with <see cref="System.ComponentModel.DataAnnotations.KeyAttribute"/></summary>
		public static bool IsKeyMember(MemberInfo member)
		{
			return member.GetCustomAttribute<System.ComponentModel.DataAnnotations.KeyAttribute>() != null;
		}

		/// <summary>Tests if a member is a readonly field, or an init-only property</summary>
		public static bool IsInitOnlyMember(MemberInfo member)
		{
			switch (member)
			{
				case FieldInfo field:
				{
					return field.IsInitOnly;
				}
				case PropertyInfo property:
				{
					var setter = property.GetSetMethod();
					if (setter != null)
					{
						foreach (var mod in setter.ReturnParameter.GetRequiredCustomModifiers())
						{
							if (mod == typeof(IsExternalInit)) return true;
						}
					}
					return false;
				}
				default:
				{
					return false;
				}
			}
		}

		/// <summary>Tests if a member of a type is decorated with the <see langword="required"/> keyword</summary>
		public static bool IsRequiredMember(MemberInfo member)
		{
			// NOT the typed GetCustomAttribute<RequiredMemberAttribute>(): on netfx the BCL has no such type, so the
			// compiler embeds an internal copy into EVERY assembly that uses the keyword - the instance on the member
			// has the declaring assembly's type identity, never the one this assembly references. Match by name.
			foreach (var attribute in member.GetCustomAttributes(inherit: false))
			{
				if (attribute.GetType() is { Name: "RequiredMemberAttribute", Namespace: "System.Runtime.CompilerServices" })
				{
					return true;
				}
			}
			return false;
		}

#if NET5_0_OR_GREATER
		private static readonly NullabilityInfoContext s_nullabilityContext = new();
#endif

		/// <summary>Tests if a member of a type is decorated with the <see langword="required"/> keyword</summary>
		public static bool IsNotNullMemberType(MemberInfo member, Type memberType)
		{
			// value types, except Nullable<T>, cannot be null
			if (IsNullableType(memberType)) return false;
			if (memberType.IsValueType) return true;

#if NET5_0_OR_GREATER
			switch (member)
			{
				case PropertyInfo property:
				{
					lock (s_nullabilityContext)
					{
						return s_nullabilityContext.Create(property).ReadState != NullabilityState.Nullable;
					}
				}
				case FieldInfo field:
				{
					lock (s_nullabilityContext)
					{
						return s_nullabilityContext.Create(field).ReadState != NullabilityState.Nullable;
					}
				}
				default:
				{
					return false;
				}
			}
#else
			// NullabilityInfoContext (.NET 6+) is not available: read the metadata the compiler emits for nullable
			// reference types directly. Only an annotated member (string?) is nullable: a member without that metadata
			// (oblivious code) counts as non-null, as NullabilityState.Unknown does on the modern targets above.
			return ReadNullableFlag(member) != 2;
#endif
		}

#if !NET5_0_OR_GREATER

		/// <summary>Reads the top-level nullable-reference-type flag of a field or property: 0 = oblivious, 1 = not null, 2 = nullable</summary>
		/// <remarks>The compiler embeds its own copy of <c>NullableAttribute</c> and <c>NullableContextAttribute</c> into each
		/// assembly that needs them, so both are matched by name and read through <see cref="CustomAttributeData"/>. A flag on
		/// the member wins; otherwise the context of the closest declaring type applies.</remarks>
		private static byte ReadNullableFlag(MemberInfo member)
		{
			if (TryReadNullableAttribute(member.GetCustomAttributesData(), "System.Runtime.CompilerServices.NullableAttribute", out var flag))
			{
				return flag;
			}
			for (var type = member.DeclaringType; type != null; type = type.DeclaringType)
			{
				if (TryReadNullableAttribute(type.GetCustomAttributesData(), "System.Runtime.CompilerServices.NullableContextAttribute", out flag))
				{
					return flag;
				}
			}
			return 0;
		}

		private static bool TryReadNullableAttribute(IList<CustomAttributeData> attributes, string fullName, out byte flag)
		{
			foreach (var attribute in attributes)
			{
				if (attribute.AttributeType.FullName != fullName || attribute.ConstructorArguments.Count != 1)
				{
					continue;
				}
				switch (attribute.ConstructorArguments[0].Value)
				{
					case byte single:
					{ // NullableAttribute(byte) or NullableContextAttribute(byte)
						flag = single;
						return true;
					}
					case IList<CustomAttributeTypedArgument> { Count: > 0 } flags when flags[0].Value is byte first:
					{ // NullableAttribute(byte[]): the first entry is the flag of the member type itself
						flag = first;
						return true;
					}
				}
			}
			flag = 0;
			return false;
		}

#endif

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static Action<object, object?>? TryCompileAdderForReadOnlyCollection(
			PropertyInfo? property
		)
		{
			Contract.Debug.Requires(property?.DeclaringType != null);

			// We have an object with a "get-only" collection that is initialized by the ctor:
			// ex: public List<Foo> Foos { get; } = new List<Foo>();
			// => we can still deserialize the collection by calling obj.Foos.Add(..) instead of obj.Foos = [ ... ]

			if (property.PropertyType.IsValueType)
			{ // the getter returns a copy of the collection (ex: ImmutableArray<T>)
				return null;
			}

			var collectionType = property.PropertyType.FindGenericType(typeof(ICollection<>));
			if (collectionType == null)
			{
				return null;
			}

			// we want to compile:
			//	AddRangeTo<TItem>((IEnumerable<TItem>) value, (PROPERTY_TYPE) instance.PROPERTY);

			var prmInstance = Expression.Parameter(typeof(object), "instance");
			var prmValue = Expression.Parameter(typeof(object), "value");

			var src = prmValue.CastFromObject(collectionType);
			var dst = Expression.Property(prmInstance.CastFromObject(property.DeclaringType), property);

			var m = typeof(CrystalJsonTypeResolver)
				.GetMethod(nameof(AddRangeTo), BindingFlags.NonPublic | BindingFlags.Static)!
				.MakeGenericMethod(collectionType.GetGenericArguments()[0]);

			var body = Expression.Call(m, src, dst);

			var lambda = Expression.Lambda<Action<object, object?>>(
				body,
				"<>_Append_" + property.DeclaringType.GetFriendlyName() + "_" + property.Name,
				tailCall: true,
				[ prmInstance, prmValue ]
			);
			return lambda.Compile();

		}

		private static void AddRangeTo<T>(IEnumerable<T>? source, ICollection<T>? destination)
		{
			if (source != null && destination != null)
			{
				foreach (var item in source)
				{
					destination.Add(item);
				}
			}
		}

		private static readonly CrystalJsonTypeBinder GenericJsonValueBinder = (v, t, r) => (v ?? JsonNull.Missing).Bind(t, r);

		/// <summary>Full name of the C# 15 union marker attribute, matched by name so no reference to the type is needed.</summary>
		internal const string UnionAttributeFullName = "System.Runtime.CompilerServices.UnionAttribute";

		/// <summary>Tests whether a type is a .NET 11 (C# 15) union.</summary>
		/// <remarks>A type is a union when it carries <c>[System.Runtime.CompilerServices.UnionAttribute]</c>. The
		/// attribute is matched by full name, the same way System.Text.Json does it, so the check works whether the
		/// marker is present in the runtime (net11.0 and later) or polyfilled on an older target framework, and needs
		/// no compile-time reference to the marker type.</remarks>
		internal static bool IsUnionType(Type type)
		{
			foreach (var attr in type.GetCustomAttributesData())
			{
				if (attr.AttributeType.FullName == UnionAttributeFullName)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Tests if a type has a method that reads its own document</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static bool HasOwnReadMethod(Type type)
			=> type.GetMethod("JsonUnpack", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) != null
			|| type.GetMethod("JsonDeserialize", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) != null
			|| type.IsGenericInstanceOf(typeof(IJsonDeserializable<>));

		/// <summary>Creates the binder of a union, which reads the case that matches the document</summary>
		/// <remarks>The cases are the types of the parameter of the public constructors with a single parameter.</remarks>
		[RequiresUnreferencedCode("This uses reflection over the union's case types; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeBinder CreateBinderForUnion(Type type)
		{
			var constructors = new List<ConstructorInfo>();
			var types = new List<Type>();
			foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
			{
				var parameters = constructor.GetParameters();
				if (parameters.Length != 1) continue;

				var caseType = parameters[0].ParameterType;
				if (caseType.IsByRef) caseType = caseType.GetElementType()!; // "in" parameter
				if (caseType == type || types.Contains(caseType)) continue;

				constructors.Add(constructor);
				types.Add(caseType);
			}

			// created on the first read: the type of a case can have a member of the type of the union
			var selector = new Lazy<JsonUnionCaseSelector>(() => new(type, types.Select(CreateUnionCase).ToArray()));

			return (value, _, resolver) =>
			{
				int index = selector.Value.Select(value);
				if (index < 0) return type.IsValueType ? Activator.CreateInstance(type) : null;

				var item = value!.Bind(types[index], resolver);
				try
				{
					return constructors[index].Invoke([ item ]);
				}
				catch (TargetInvocationException e) when (e.InnerException != null)
				{ // the constructor itself threw: report its own exception, not the reflection wrapper
					throw JsonBindingException.FailedToConstructTypeInstanceErrorOccurred(value, type, e.InnerException);
				}
			};
		}

		[RequiresUnreferencedCode("This uses reflection over the union's case types; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static JsonUnionCase CreateUnionCase(Type type)
		{
			var concrete = Nullable.GetUnderlyingType(type) ?? type;

			var flags = JsonUnionCaseFlags.None;
			if (IsUnionType(concrete) || GetAttributeConverter(concrete) != null || HasOwnReadMethod(concrete) || (!concrete.IsAssignableTo(typeof(JsonValue)) && FindJsonConstructor(concrete) != null))
			{
				flags |= JsonUnionCaseFlags.ReadsItself;
			}
			if (concrete.IsGenericInstanceOf(typeof(IDictionary<,>)) || concrete.IsGenericInstanceOf(typeof(IReadOnlyDictionary<,>)))
			{
				flags |= JsonUnionCaseFlags.Dictionary;
			}

			// only a class or an interface can have [JsonDerivedType]
			bool hasDefinition = !concrete.IsValueType && !IsFrameworkType(concrete) && !concrete.IsArray && !concrete.IsAssignableTo(typeof(JsonValue));
			return new JsonUnionCase(type, flags, hasDefinition ? () => CrystalJson.DefaultResolver.ResolveJsonType(concrete) : null);
		}

		/// <summary>Full name of the C# 15 closed class marker attribute, matched by name so no reference to the type is needed.</summary>
		internal const string IsClosedTypeAttributeFullName = "System.Runtime.CompilerServices.IsClosedTypeAttribute";

		/// <summary>Returns the direct derived types of a C# 15 <c>closed</c> class.</summary>
		/// <returns>The types listed by <c>[IsClosedTypeAttribute(DerivedTypes = ...)]</c>, or <see langword="null"/> when <paramref name="type"/> does not carry the attribute.</returns>
		/// <remarks>
		/// <para>The attribute is matched by full name, the same way System.Text.Json does it. The check works with the net11.0 runtime type, and with a copy declared by an assembly that targets an older framework.</para>
		/// <para>On a constructed generic type, the list holds the derived types as declared: a generic definition such as <c>Derived&lt;&gt;</c>, or a type that closes the type arguments of the base.</para>
		/// </remarks>
		internal static Type[]? GetClosedTypeDerivedTypes(Type type)
		{
			foreach (var attr in type.GetCustomAttributesData())
			{
				if (attr.AttributeType.FullName != IsClosedTypeAttributeFullName) continue;

				foreach (var arg in attr.NamedArguments)
				{
					if (arg.MemberName == "DerivedTypes" && arg.TypedValue.Value is IReadOnlyCollection<CustomAttributeTypedArgument> items)
					{
						var res = new Type[items.Count];
						int i = 0;
						foreach (var item in items)
						{
							res[i++] = (Type) item.Value!;
						}
						return res;
					}
				}
				return [ ];
			}
			return null;
		}

		/// <summary>Lists the derived types of a <c>closed</c> class, with their type discriminators, for <c>[JsonPolymorphic(InferClosedTypePolymorphism = true)]</c></summary>
		/// <param name="root">The closed class that carries the attribute</param>
		/// <param name="intermediates">Receives the nested closed classes that were replaced by their own derived types, or <see langword="null"/> if there are none</param>
		/// <remarks>
		/// <para>The rules are the ones of System.Text.Json:</para>
		/// <list type="bullet">
		/// <item>The discriminator of a derived type is its simple name, without the generic arity suffix: <c>CartCreated</c>, or <c>Derived</c> for <c>Derived&lt;T&gt;</c>.</item>
		/// <item>A derived type that is itself <c>closed</c> is replaced by its own derived types, recursively.</item>
		/// <item>A generic definition is closed over the type arguments of the base type.</item>
		/// </list>
		/// <para>One rule differs: a derived type that cannot be an instance of the constructed root is skipped. For <c>ClosedResult&lt;string&gt;</c>, <c>sealed class IntFailure : ClosedResult&lt;int&gt;</c> is skipped, and so is a generic derived type whose base or constraints do not match the type arguments. System.Text.Json 11 throws on these.</para>
		/// </remarks>
		/// <exception cref="InvalidOperationException">If <paramref name="root"/> is not closed, if no derived type applies to its type arguments, or if two derived types have the same simple name.</exception>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		internal static List<KeyValuePair<Type, object?>> InferClosedTypeDerivedTypes(Type root, out HashSet<Type>? intermediates)
		{
			var direct = GetClosedTypeDerivedTypes(root);
			if (direct is null)
			{
				throw new InvalidOperationException($"The type '{root.GetFriendlyName()}' enables JsonPolymorphicAttribute.InferClosedTypePolymorphism but is not a closed type, so no derived types can be inferred. Declare the type 'closed' or register its derived types using JsonDerivedTypeAttribute.");
			}

			var res = new List<KeyValuePair<Type, object?>>();
			var names = new HashSet<string>(StringComparer.Ordinal);
			HashSet<Type>? nestedClosedTypes = null;
			Walk(root, direct);

			if (res.Count == 0)
			{
				throw new InvalidOperationException(root.IsConstructedGenericType
					? $"Polymorphic configuration for type '{root.GetFriendlyName()}' should specify at least one derived type: no derived type of the closed type applies to its type arguments."
					: $"Polymorphic configuration for type '{root.GetFriendlyName()}' should specify at least one derived type.");
			}

			intermediates = nestedClosedTypes;
			return res;

			void Walk(Type closedType, Type[] derivedTypes)
			{
				foreach (var declared in derivedTypes)
				{
					// NOTE: a derived type that does not apply to the type arguments of the root is skipped, by design. System.Text.Json 11 throws InvalidOperationException for the whole root instead.
					if (BindClosedTypeDerivedType(declared, closedType) is not { } derived)
					{
						continue;
					}

					if (GetClosedTypeDerivedTypes(derived) is { } nested)
					{ // a nested closed hierarchy contributes its own derived types, but not itself
						(nestedClosedTypes ??= [ ]).Add(derived);
						Walk(derived, nested);
						continue;
					}

					var name = derived.Name;
					int p = name.IndexOf('`');
					if (p >= 0) name = name.Substring(0, p);

					if (!names.Add(name))
					{
						throw new InvalidOperationException($"The polymorphic type '{root.GetFriendlyName()}' has already specified a type discriminator '{name}'. Two derived types of a closed hierarchy have the same simple name: register the derived types with explicit discriminators using JsonDerivedTypeAttribute.");
					}
					res.Add(new(derived, name));
				}
			}
		}

		/// <summary>Returns the runtime type of a derived type listed by <c>[IsClosedTypeAttribute]</c>, for a given constructed base type</summary>
		/// <param name="declared">The derived type, as listed by the attribute (a generic definition is possible)</param>
		/// <param name="baseType">The closed base type, with its actual type arguments</param>
		/// <returns>The derived type, constructed over the type arguments of <paramref name="baseType"/>, or <see langword="null"/> if no construction of <paramref name="declared"/> derives from <paramref name="baseType"/>.</returns>
		/// <remarks>Examples for a <paramref name="baseType"/> of <c>Result&lt;string&gt;</c>: <c>Success&lt;T&gt; : Result&lt;T&gt;</c> gives <c>Success&lt;string&gt;</c>, while <c>IntFailure : Result&lt;int&gt;</c>, <c>Wrapped&lt;U&gt; : Result&lt;List&lt;U&gt;&gt;</c> and <c>Boxed&lt;T&gt; : Result&lt;T&gt; where T : struct</c> give <see langword="null"/>.</remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static Type? BindClosedTypeDerivedType(Type declared, Type baseType)
		{
			if (declared.IsGenericTypeDefinition)
			{
				// the derived type derives directly from the closed type: unify its base specification with the actual base type
				var spec = declared.BaseType;
				var bindings = new Type?[declared.GetGenericArguments().Length];
				if (spec is null || !baseType.IsConstructedGenericType || !spec.IsGenericType || spec.GetGenericTypeDefinition() != baseType.GetGenericTypeDefinition() || !TryUnify(spec, baseType, bindings) || Array.IndexOf(bindings, null) >= 0)
				{
					return null;
				}

				var definition = declared;
				try
				{
					declared = declared.MakeGenericType(bindings!);
				}
				catch (ArgumentException)
				{ // a generic constraint of the derived type is not satisfied
					return null;
				}

#if NET
				// an 'unmanaged' constraint reaches the CLR as a 'struct' constraint plus an attribute, and C# also requires a type without references
				var parameters = definition.GetGenericArguments();
				for (int i = 0; i < parameters.Length; i++)
				{
					if (IsUnmanagedConstraint(parameters[i]) && IsReferenceOrContainsReferences(bindings[i]!))
					{
						return null;
					}
				}
#endif
			}

			// ex: 'sealed class G2 : G<int>' is listed by 'closed class G<T>', but is not a derived type of G<string>
			return baseType.IsAssignableFrom(declared) ? declared : null;

#if NET
			static bool IsUnmanagedConstraint(Type parameter)
			{
				foreach (var attribute in parameter.CustomAttributes)
				{
					if (attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsUnmanagedAttribute") return true;
				}
				return false;
			}

			static bool IsReferenceOrContainsReferences(Type type)
				=> (bool) typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences))!.MakeGenericMethod(type).Invoke(null, null)!;
#endif

			static bool TryUnify(Type pattern, Type actual, Type?[] bindings)
			{
				if (pattern.IsGenericParameter)
				{
					ref var slot = ref bindings[pattern.GenericParameterPosition];
					if (slot is null)
					{
						slot = actual;
						return true;
					}
					return slot == actual;
				}

				if (pattern.IsArray)
				{
					return actual.IsArray
						&& pattern.GetArrayRank() == actual.GetArrayRank()
						&& TryUnify(pattern.GetElementType()!, actual.GetElementType()!, bindings);
				}

				if (pattern.IsGenericType && pattern.ContainsGenericParameters)
				{
					if (!actual.IsGenericType || pattern.GetGenericTypeDefinition() != actual.GetGenericTypeDefinition())
					{
						return false;
					}
					var patternArgs = pattern.GetGenericArguments();
					var actualArgs = actual.GetGenericArguments();
					for (int i = 0; i < patternArgs.Length; i++)
					{
						if (!TryUnify(patternArgs[i], actualArgs[i], bindings)) return false;
					}
					return true;
				}

				return pattern == actual;
			}
		}

		/// <summary>Lists the derived types of the root of a polymorphic hierarchy, with their type discriminators</summary>
		/// <param name="parent">The type that carries <c>[JsonPolymorphic]</c></param>
		/// <param name="explicitTypes">The derived types registered with <c>[JsonDerivedType]</c> on <paramref name="parent"/></param>
		/// <param name="inferClosedTypes">The value of <c>JsonPolymorphicAttribute.InferClosedTypePolymorphism</c> on <paramref name="parent"/>, or <see langword="null"/> if the attribute does not set it</param>
		/// <param name="intermediates">Receives the nested closed classes of an inferred hierarchy, or <see langword="null"/></param>
		/// <returns>The derived types with their discriminators, or <see langword="null"/> if the hierarchy is not polymorphic.</returns>
		/// <remarks>
		/// <para>The rules are the ones of System.Text.Json:</para>
		/// <list type="bullet">
		/// <item>Explicit registrations replace the inferred list.</item>
		/// <item>The opt-in on a type that is not closed throws, even when explicit registrations exist.</item>
		/// <item><c>InferClosedTypePolymorphism = false</c> with no explicit registration turns polymorphism off for the hierarchy.</item>
		/// </list>
		/// </remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static List<KeyValuePair<Type, object?>>? GetPolymorphicDerivedTypes(Type parent, List<KeyValuePair<Type, object?>> explicitTypes, bool? inferClosedTypes, out HashSet<Type>? intermediates)
		{
			intermediates = null;
			if (inferClosedTypes != true)
			{
				return inferClosedTypes == false && explicitTypes.Count == 0 ? null : explicitTypes;
			}

			if (explicitTypes.Count > 0)
			{
				if (GetClosedTypeDerivedTypes(parent) is null)
				{
					throw new InvalidOperationException($"The type '{parent.GetFriendlyName()}' enables JsonPolymorphicAttribute.InferClosedTypePolymorphism but is not a closed type, so no derived types can be inferred. Declare the type 'closed' or register its derived types using JsonDerivedTypeAttribute.");
				}
				return explicitTypes;
			}

			return InferClosedTypeDerivedTypes(parent, out intermediates);
		}

		/// <summary>Reads <c>JsonPolymorphicAttribute.InferClosedTypePolymorphism</c> by name</summary>
		/// <param name="parent">The type that carries <c>[JsonPolymorphic]</c></param>
		/// <returns>The value set on the attribute, or <see langword="null"/> if the attribute does not set it.</returns>
		/// <remarks>The property exists in System.Text.Json 11 and later. An application that targets net8.0, net10.0 or .NET Framework can still reference that version of the package, so the property is read from the attribute data instead of being bound at compile time.</remarks>
		private static bool? GetInferClosedTypePolymorphism(Type parent)
		{
			foreach (var attr in parent.GetCustomAttributesData())
			{
				if (attr.AttributeType.FullName != "System.Text.Json.Serialization.JsonPolymorphicAttribute") continue;

				foreach (var arg in attr.NamedArguments)
				{
					if (arg.MemberName == "InferClosedTypePolymorphism" && arg.TypedValue.Value is bool value)
					{
						return value;
					}
				}
			}
			return null;
		}

#if !NETSTANDARD2_0
		// System.Text.Json interop is disabled on the netstandard2.0 build: [JsonPolymorphic]/[JsonDerivedType] on consumer DTOs are not recognized there
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static bool TryFindJsonPolymorphicAttribute(Type type, [MaybeNullWhen(false)] out System.Text.Json.Serialization.JsonPolymorphicAttribute attr, [MaybeNullWhen(false)] out Type parent)
		{
			attr = type.GetCustomAttribute<System.Text.Json.Serialization.JsonPolymorphicAttribute>(inherit: false);
			if (attr != null)
			{ // we are the "top"
				parent = type;
				return true;
			}

			// is it on our base type?
			if (type.BaseType is not null && type.BaseType != typeof(object))
			{
				if (TryFindJsonPolymorphicAttribute(type.BaseType, out attr, out parent))
				{ // we found it
					return true;
				}
			}

			// is it on one of our interfaces?
			foreach(var iface in type.GetInterfaces())
			{
				// there is zero chances that it is under the System namespace
				if (IsSystemNamespace(iface)) continue;

				if (TryFindJsonPolymorphicAttribute(iface, out attr, out parent))
				{
					return true;
				}
			}

			parent = null;
			return false;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static List<KeyValuePair<Type, object?>> GetJsonDerivedTypes(Type parent)
		{
			var res = new List<KeyValuePair<Type, object?>>();
			foreach (var attr in parent.GetCustomAttributes<System.Text.Json.Serialization.JsonDerivedTypeAttribute>(inherit: false))
			{
				res.Add(new(attr.DerivedType, attr.TypeDiscriminator));
			}
			return res;
		}
#else
		// the netstandard2.0 build does not reference System.Text.Json: recognize [JsonPolymorphic]/[JsonDerivedType]
		// by their full name and read their properties via reflection, the same way [JsonPropertyName] is handled by
		// FindPropertyAttribute (slower, but polymorphic consumer DTOs keep working)
		private static bool TryFindJsonPolymorphicAttributeByName(Type type, out string? discriminatorPropertyName, [MaybeNullWhen(false)] out Type parent)
		{
			foreach (var attr in type.GetCustomAttributes(inherit: false))
			{
				var at = attr.GetType();
				if (at.FullName == "System.Text.Json.Serialization.JsonPolymorphicAttribute")
				{
					discriminatorPropertyName = (string?) at.GetProperty("TypeDiscriminatorPropertyName")?.GetValue(attr);
					parent = type;
					return true;
				}
			}

			// is it on our base type?
			if (type.BaseType is not null && type.BaseType != typeof(object))
			{
				if (TryFindJsonPolymorphicAttributeByName(type.BaseType, out discriminatorPropertyName, out parent))
				{
					return true;
				}
			}

			// is it on one of our interfaces?
			foreach (var iface in type.GetInterfaces())
			{
				if (IsSystemNamespace(iface)) continue;
				if (TryFindJsonPolymorphicAttributeByName(iface, out discriminatorPropertyName, out parent))
				{
					return true;
				}
			}

			discriminatorPropertyName = null;
			parent = null;
			return false;
		}

		private static List<KeyValuePair<Type, object?>> GetJsonDerivedTypes(Type parent)
		{
			var res = new List<KeyValuePair<Type, object?>>();
			foreach (var attr in parent.GetCustomAttributes(inherit: false))
			{
				var at = attr.GetType();
				if (at.FullName == "System.Text.Json.Serialization.JsonDerivedTypeAttribute")
				{
					if (at.GetProperty("DerivedType")?.GetValue(attr) is Type derived)
					{
						res.Add(new(derived, at.GetProperty("TypeDiscriminator")?.GetValue(attr)));
					}
				}
			}
			return res;
		}
#endif

		/// <summary>Tests if a type is under the <c>System</c> namespace</summary>
		private static bool IsSystemNamespace(Type type) => type.Namespace is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal));

		/// <summary>Returns the types whose <c>[JsonDerivedType]</c> list can have a type: its base classes (the highest first), its interfaces (sorted by name), then the type itself</summary>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static List<Type> GetListingTypes(Type type)
		{
			var res = new List<Type>();
			for (var current = type.BaseType; current is not null && current != typeof(object); current = current.BaseType)
			{
				res.Insert(0, current);
			}
			// note: the order of GetInterfaces() is not specified, and the generated code must select the same interface
			res.AddRange(type.GetInterfaces().Where(static t => !IsSystemNamespace(t)).OrderBy(static t => GetSortName(t), StringComparer.Ordinal));
			res.Add(type);
			return res;

			static string GetSortName(Type t) => t.DeclaringType is { } parent ? $"{GetSortName(parent)}+{t.Name}" : $"{t.Namespace}.{t.Name}";
		}

		/// <summary>Returns the discriminator to write for a type, when no type of the hierarchy has <c>[JsonPolymorphic]</c></summary>
		/// <param name="type">Type to write</param>
		/// <param name="parent">Receives the base type or interface that lists <paramref name="type"/>, or <see langword="null"/></param>
		/// <returns>Discriminator from the first list that has the type, or <see langword="null"/> if the type is abstract or missing from all the lists</returns>
		/// <remarks>System.Text.Json uses the list of the declared type, which is not known here.</remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static JsonValue? GetListedDiscriminator(Type type, out Type? parent)
		{
			parent = null;
			if (type.IsAbstract) return null;

			foreach (var candidate in GetListingTypes(type))
			{
				var list = GetJsonDerivedTypes(candidate);
				foreach (var (derived, value) in list)
				{
					if (derived != type || value is null) continue;

					var literal = JsonValue.FromValue(value);
					if (candidate != type)
					{
						parent = candidate;
						return literal;
					}
					// a type can list itself, unless this discriminator selects another type on read
					return list.Any(t => t.Key != type && t.Value is not null && JsonValueComparer.Default.Equals(JsonValue.FromValue(t.Value), literal)) ? null : literal;
				}
			}
			return null;
		}

		/// <summary>Returns the discriminators that select a type, or a type that derives from it, when no type of the hierarchy has <c>[JsonPolymorphic]</c></summary>
		/// <returns>Map of the discriminators, or <see langword="null"/> if no list applies.</returns>
		/// <remarks>
		/// <para>The list of the type itself comes first, then the lists of its interfaces and base classes.</para>
		/// <para>A derived type can be written with the discriminator from another list than the one of the declared type, so this discriminator selects it too.</para>
		/// </remarks>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static Dictionary<JsonValue, Type>? GetListedDerivedTypes(Type type)
		{
			Dictionary<JsonValue, Type>? map = null;
			var pending = new Queue<Type>();

			var candidates = GetListingTypes(type);
			for (int i = candidates.Count - 1; i >= 0; i--)
			{
				AddList(candidates[i]);
			}

			var visited = new HashSet<Type> { type };
			while (pending.Count > 0)
			{
				var derived = pending.Dequeue();
				if (!visited.Add(derived)) continue;
#if !NETSTANDARD2_0
				if (TryFindJsonPolymorphicAttribute(derived, out _, out _)) continue;
#else
				if (TryFindJsonPolymorphicAttributeByName(derived, out _, out _)) continue;
#endif
				if (GetListedDiscriminator(derived, out _) is { } discriminator) Add(discriminator, derived);
				AddList(derived);
			}
			return map;

			void AddList(Type candidate)
			{
				foreach (var (derived, value) in GetJsonDerivedTypes(candidate))
				{
					if (value is null || !type.IsAssignableFrom(derived)) continue;
					Add(JsonValue.FromValue(value), derived);
					pending.Enqueue(derived);
				}
			}

			void Add(JsonValue discriminator, Type derived)
			{
				map ??= new(JsonValueComparer.Default);
				if (!map.ContainsKey(discriminator)) map[discriminator] = derived;
			}
		}

		/// <summary>Extracts the type definition via reflection, and generate a list of compiled binders</summary>
		/// <param name="type">Class, struct, interface. Primitive type are not supported</param>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private CrystalJsonTypeDefinition CreateFromReflection(Type type)
		{
			Contract.Debug.Requires(type != null && !type.IsPrimitive);

			if (CrystalJson.DisableReflection)
			{ // diagnostic: throw instead of silently reflecting a type that has no source-generated converter
				throw new JsonReflectionDisabledException(type);
			}

			JsonEncodedPropertyName? typeDiscriminatorProperty = null;
			JsonValue? typeDiscriminatorValue = null;
			Dictionary<JsonValue, Type>? derivedTypeMap = null;
			Type? baseType = null; // if we are not a "leaf"

			// look for polymorphic types (either on the type itself or one of its parent)
#if !NETSTANDARD2_0
			bool isPolymorphic = TryFindJsonPolymorphicAttribute(type, out var polymorphic, out var parent);
			string? discriminatorName = polymorphic?.TypeDiscriminatorPropertyName;
#else
			// same logic, but reading the System.Text.Json attributes by name via reflection
			bool isPolymorphic = TryFindJsonPolymorphicAttributeByName(type, out var discriminatorName, out var parent);
#endif
			// explicit [JsonDerivedType] registrations, or the derived types of a closed class for [JsonPolymorphic(InferClosedTypePolymorphism = true)]
			HashSet<Type>? intermediates = null;
			var derivedTypes = !isPolymorphic ? null : GetPolymorphicDerivedTypes(
				parent!,
				GetJsonDerivedTypes(parent!),
				GetInferClosedTypePolymorphism(parent!),
				out intermediates
			);

			if (derivedTypes is not null)
			{
				Contract.Debug.Assert(parent != null);
				typeDiscriminatorProperty = new(discriminatorName ?? "$type");

				if (type == parent)
				{ // we are the top

					// generate the type map
					derivedTypeMap = new(derivedTypes.Count, JsonValueComparer.Default);
					foreach (var t in derivedTypes)
					{
						if (t.Value == null) continue;
						var value = JsonValue.FromValue(t.Value);
						derivedTypeMap[value] = t.Key;
						if (t.Key == type && !type.IsAbstract) typeDiscriminatorValue ??= value; // a type can list itself
					}

					// the discriminator of another type of the list selects that type on read, so it is not written for this one
					if (typeDiscriminatorValue is not null && derivedTypes.Any(t => t.Key != type && t.Value is not null && JsonValueComparer.Default.Equals(JsonValue.FromValue(t.Value), typeDiscriminatorValue)))
					{
						typeDiscriminatorValue = null;
					}
				}
				else
				{ // we are a derived type

					// find our entry to extract the discriminator value
					bool found = false;
					foreach (var t in derivedTypes)
					{
						if (t.Key == type)
						{
							if (t.Value is not null)
							{
								Contract.Debug.Assert(t.Value is string or int);
								typeDiscriminatorValue = JsonValue.FromValue(t.Value);
							}
							found = true;
							break;
						}
					}

					if (!found)
					{
						if (intermediates?.Contains(type) != true)
						{
							throw new InvalidOperationException($"Cannot resolve intermediate type '{type.GetFriendlyName()}' in the polymorphic chain under '{parent.GetFriendlyName()}' because there is no JsonDerivedType attribute for this specific type.");
						}

						// a nested closed class of an inferred hierarchy has no discriminator of its own, because it is abstract.
					}

					// the discriminator of a derived type selects it when this type is the declared type, and the one of a sibling type is ignored
					derivedTypeMap = new(JsonValueComparer.Default);
					foreach (var t in derivedTypes)
					{
						if (t.Value != null && type.IsAssignableFrom(t.Key))
						{
							derivedTypeMap[JsonValue.FromValue(t.Value)] = t.Key;
						}
					}
					baseType = parent;
				}
			}
			else if (!isPolymorphic)
			{ // [JsonDerivedType] also applies without [JsonPolymorphic]
				derivedTypeMap = GetListedDerivedTypes(type);
				if (derivedTypeMap is not null)
				{
					typeDiscriminatorProperty = new("$type");
					typeDiscriminatorValue = GetListedDiscriminator(type, out baseType);
				}
			}

			// enumerate the members
			var members = GetMembersFromReflection(type);

			// a [JsonConverter(typeof(...))] on the type itself takes over both directions for every occurrence of the type
			var customConverter = FindCustomJsonConverter(type, type);
			if (customConverter != null)
			{
				return new CrystalJsonTypeDefinition(type, CrystalJsonTypeFlags.None, TypeConverterBinder, null, members, null, baseType, typeDiscriminatorProperty, typeDiscriminatorValue, isPolymorphic ? derivedTypeMap : null)
				{
					CustomConverter = customConverter,
				};

				object? TypeConverterBinder(JsonValue? value, Type bindingType, ICrystalJsonTypeResolver resolver)
					=> value == null ? null : customConverter.UnpackBoxed(value, resolver);
			}

			if (IsUnionType(type) && !HasOwnReadMethod(type))
			{ // the document is the value of the active case, without an envelope
				return new CrystalJsonTypeDefinition(type, CrystalJsonTypeFlags.None, CreateBinderForUnion(type), null, members, null, null, null, null, null);
			}

			// look for any custom binders
			var binder = FindCustomBinder(type, out var generator, members);
			if (binder != null && !isPolymorphic) derivedTypeMap = null; // without [JsonPolymorphic], the method that reads the type also selects the derived type
			Func<JsonObject, ICrystalJsonTypeResolver, object>? constructorBinder = null;

			// classified once, here, so that the binder pays a single flag test per value instead of this scan
			var typeFlags = binder != null ? CrystalJsonTypeFlags.None
				: IsOpaqueValueType(type, members) ? CrystalJsonTypeFlags.OpaqueValueType
				: IsFrameworkSequence(type) ? CrystalJsonTypeFlags.Sequence
				: CrystalJsonTypeFlags.None;

			if (binder == null)
			{ // we need to generate one ourselves for this type

#if NET5_0_OR_GREATER
				if (polymorphic != null && type.IsInterface || type.IsAbstract)
#else
				if (type.IsAbstract) // no polymorphic support on this target: only the abstract case remains
#endif
				{ // we are part of a polymorphic chain but cannot be constructed
					//generator = null;
				}
				else if (generator == null && type.IsClass && type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null) == null)
				{ // no parameterless constructor: a positional record, or a class whose constructors all take parameters
					constructorBinder = CreateConstructorBinder(type, ref members, out var reason);
					if (constructorBinder == null)
					{ // the failure surfaces at bind time, wrapped in the "failed to construct" error, so that a type that is only ever serialized still resolves
						generator = () => throw new InvalidOperationException($"Cannot deserialize '{type.GetFriendlyName()}': it has no parameterless constructor, and {reason}. Deserialization binds each constructor parameter to the serialized member of the same name (case-insensitive) and type; mark the constructor to use with [JsonConstructor].");
					}
				}
				else
				{
					generator ??= RequireGeneratorForType(type);
				}
			}

			var callbacks = GetSerializationCallbacks(type);

			return new CrystalJsonTypeDefinition(type, typeFlags, binder, generator, members, null, baseType, typeDiscriminatorProperty, typeDiscriminatorValue, derivedTypeMap)
			{
				ConstructorBinder = constructorBinder,
				OnSerializing = callbacks.OnSerializing,
				OnSerialized = callbacks.OnSerialized,
				OnDeserializing = callbacks.OnDeserializing,
				OnDeserialized = callbacks.OnDeserialized,
			};
		}

		/// <summary>Selects the constructor that deserializes a type with no parameterless one, and builds the delegate that calls it from a document</summary>
		/// <remarks>
		/// <para>The rule is the one System.Text.Json applies, and the one the source generator applies: the constructor marked <c>[JsonConstructor]</c> (matched by name, whatever its namespace), else the single public constructor whose every parameter matches a serialized member by name (case-insensitive) and type.</para>
		/// <para>The members the constructor covers are flagged <see cref="CrystalJsonMemberFlags.ConstructorBound"/> in <paramref name="members"/>, so that the member loop leaves them alone; a get-only member is bound this way even though it has no setter.</para>
		/// </remarks>
		/// <returns>The binder, or <see langword="null"/> with <paramref name="reason"/> stating why no constructor can be called</returns>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static Func<JsonObject, ICrystalJsonTypeResolver, object>? CreateConstructorBinder(Type type, ref CrystalJsonMemberDefinition[] members, out string? reason)
		{
			var candidates = new List<ConstructorInfo>();
			var marked = new List<ConstructorInfo>();
			foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
			{
				// matched by name, without referencing System.Text.Json: a consumer's own attribute of that name works the same
				bool isMarked = false;
				foreach (var attribute in constructor.GetCustomAttributes(inherit: false))
				{
					if (attribute.GetType().Name == "JsonConstructorAttribute") { isMarked = true; break; }
				}
				if (isMarked) marked.Add(constructor);
				else if (constructor.IsPublic) candidates.Add(constructor);
			}

			if (marked.Count > 1)
			{
				reason = $"[JsonConstructor] is on {marked.Count} constructors";
				return null;
			}

			var membersByName = new Dictionary<string, CrystalJsonMemberDefinition>(StringComparer.OrdinalIgnoreCase);
			foreach (var member in members)
			{
				membersByName[member.OriginalName] = member;
			}

			ConstructorInfo? selected = null;
			(CrystalJsonMemberDefinition Member, ParameterInfo Parameter)[]? bound = null;
			if (marked.Count == 1)
			{
				if (!TryBindConstructor(marked[0], membersByName, out bound, out var unmatched))
				{
					reason = $"the constructor marked [JsonConstructor] has a parameter '{unmatched}' that matches no serialized member by name and type";
					return null;
				}
				selected = marked[0];
			}
			else
			{
				int matches = 0;
				string? firstUnmatched = null;
				foreach (var constructor in candidates)
				{
					if (TryBindConstructor(constructor, membersByName, out var parameters, out var unmatched))
					{
						selected = constructor;
						bound = parameters;
						matches++;
					}
					else
					{
						firstUnmatched ??= unmatched;
					}
				}
				if (matches == 0)
				{
					reason = candidates.Count == 0
						? "no public constructor is available"
						: $"no constructor has parameters that all match a serialized member by name and type (the parameter '{firstUnmatched}' matches none)";
					return null;
				}
				if (matches > 1)
				{
					reason = $"{matches} constructors have parameters that all match a serialized member, so none can be picked";
					return null;
				}
			}
			Contract.Debug.Assert(selected != null && bound != null);

			// the covered members leave the member loop
			var updated = new CrystalJsonMemberDefinition[members.Length];
			for (int i = 0; i < members.Length; i++)
			{
				var member = members[i];
				updated[i] = member;
				for (int j = 0; j < bound.Length; j++)
				{
					if (!ReferenceEquals(bound[j].Member, member)) continue;
					var parameter = bound[j].Parameter;
					updated[i] = member with
					{
						Flags = member.Flags | CrystalJsonMemberFlags.ConstructorBound,
						HasParameterDefault = parameter.HasDefaultValue,
						ParameterDefaultValue = parameter.HasDefaultValue ? GetParameterDefaultValue(parameter) : null,
					};
					bound[j] = (updated[i], parameter);
					break;
				}
			}
			members = updated;

			reason = null;
			var selectedConstructor = selected;
			var fields = Array.ConvertAll(bound, static (entry) => entry.Member);
			return (obj, resolver) =>
			{
				var arguments = new object?[fields.Length];
				for (int i = 0; i < fields.Length; i++)
				{
					var member = fields[i];
					bool exists = obj.TryGetValue(member.Name, out var child);
					if (!exists || child!.IsNull)
					{ // an absent member and an explicit null have the same value; only an absent member is an error for [DataMember(IsRequired=true)] (DCJS semantics)
						if ((member.IsRequired && member.IsNotNull) || (member.IsRequiredPresence && !exists))
						{
							throw CrystalJson.Errors.Parsing_FieldIsNullOrMissing(obj, member.Name, null);
						}
						arguments[i] = member.GetMissingValue();
						continue;
					}
					// a binding failure surfaces as the member binder's own JsonBindingException, which names the member
					arguments[i] = member.Binder(child, member.Type, resolver);
				}
				try
				{
					return selectedConstructor.Invoke(arguments);
				}
				catch (TargetInvocationException e) when (e.InnerException != null)
				{ // the constructor itself threw: report its own exception, not the reflection wrapper
					throw JsonBindingException.FailedToConstructTypeInstanceErrorOccurred(obj, type, e.InnerException);
				}
			};
		}

		/// <summary>Returns the default value of a constructor parameter, in a form that can be passed to the constructor</summary>
		/// <remarks>Reflection returns the default value of a nullable enum as its underlying integer, which cannot be converted back when the constructor is invoked.</remarks>
		private static object? GetParameterDefaultValue(ParameterInfo parameter)
		{
			var value = parameter.DefaultValue ?? parameter.ParameterType.GetDefaultValue(); // the default of a struct is null
			return value is not null && Nullable.GetUnderlyingType(parameter.ParameterType) is { IsEnum: true } enumType ? Enum.ToObject(enumType, value) : value;
		}

		/// <summary>Binds each parameter of <paramref name="constructor"/> to the serialized member of the same name (case-insensitive) and type</summary>
		/// <returns><see langword="false"/> when a parameter matches no member, with that parameter's name in <paramref name="unmatched"/></returns>
		private static bool TryBindConstructor(ConstructorInfo constructor, Dictionary<string, CrystalJsonMemberDefinition> membersByName, out (CrystalJsonMemberDefinition Member, ParameterInfo Parameter)[]? bound, out string? unmatched)
		{
			var parameters = constructor.GetParameters();
			var result = new (CrystalJsonMemberDefinition, ParameterInfo)[parameters.Length];
			for (int i = 0; i < parameters.Length; i++)
			{
				var parameter = parameters[i];
				if (parameter.ParameterType.IsByRef
					|| parameter.Name == null
					|| !membersByName.TryGetValue(parameter.Name, out var member)
					|| member.Type != parameter.ParameterType)
				{
					bound = null;
					unmatched = parameter.Name ?? $"#{i}";
					return false;
				}
				result[i] = (member, parameter);
			}
			bound = result;
			unmatched = null;
			return true;
		}

		/// <summary>Tests if a JSON object is an invalid representation of <paramref name="type"/>, because no member can carry its state</summary>
		/// <remarks>
		/// <para>The test covers value types under the <c>System</c> namespace that have no writable member, such as <see cref="TimeSpan"/>.
		/// A JSON object was never a valid representation of one: the member binder assigns nothing and returns <c>default</c>, so the value
		/// is lost with no error. Rejecting the object corrects that defect; it is the general rule, not a tolerance for one writer.</para>
		/// <para><see cref="DateTimeOffset"/> is the single exception, because <c>DataContractJsonSerializer</c> documents in the field do
		/// spell it as an object. Its dedicated conversion in <see cref="BindJsonObject"/> runs before the member binder is ever reached.</para>
		/// <para>Application value types stay out of the test. A user struct with only read-only members is a valid shape, and its current
		/// behavior does not change.</para>
		/// </remarks>
		private static bool IsOpaqueValueType(Type type, CrystalJsonMemberDefinition[] members)
		{
			if (!type.IsValueType || !IsFrameworkType(type)) return false;

			foreach (var member in members)
			{
				if (!member.IsReadOnly) return false;
			}
			return true;
		}

		/// <summary>Tests if a type is in the <c>System</c> namespace, or in one of its child namespaces</summary>
		private static bool IsFrameworkType(Type type)
			=> type.Namespace is { } ns && (string.Equals(ns, "System", StringComparison.Ordinal) || ns.StartsWith("System.", StringComparison.Ordinal));

		/// <summary>Tests if a type is a framework collection whose items are only in a JSON array, such as <see cref="Queue{T}"/> or <see cref="ImmutableList{T}"/></summary>
		/// <remarks>
		/// <para>The member binder assigns none of the items, and the result is an empty collection with no error.</para>
		/// <para>Dictionaries have a custom binder, and are not tested here. Application types are excluded, because they can have members of their own.</para>
		/// </remarks>
		private static bool IsFrameworkSequence(Type type) => type.IsAssignableTo<IEnumerable>() && IsFrameworkType(type);

		/// <summary>Extracts the type definition for the Nullable&lt;T&gt; version of a struct</summary>
		/// <param name="nullableType">Nullable type (ex: Nullable&lt;AcmeStruct&gt;)</param>
		/// <param name="definition">Definition of the underlying type (AcmeStruct)</param>
		/// <returns>Definition that uses the underlying definition to bind a Nullable version of this type</returns>
		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private CrystalJsonTypeDefinition CreateNullableTypeWrapper(Type nullableType, CrystalJsonTypeDefinition definition)
		{
			Contract.NotNull(nullableType);
			Contract.NotNull(definition);

			_ = TryGetConverterFor(definition.Type, out var converter); // may be null, will throw in the generated binder!
			return new(definition.Type, definition.Flags, NullableBinder, null, definition.Members, definition.Visitor, definition.BaseType, definition.TypeDiscriminatorProperty, definition.TypeDiscriminatorValue, definition.DerivedTypeMap);

			object? NullableBinder(JsonValue? value, Type bindingType, ICrystalJsonTypeResolver resolver)
			{
				// it can be either null, or an instance of T
				if (value.IsNullOrMissing()) return null;
				return converter != null
					? converter.BindJsonValue(value, resolver)
					: throw new NotSupportedException($"Does not know how to unpack type {bindingType.GetFriendlyName()}");
			}
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static Func<object> RequireGeneratorForType(Type type)
		{
			return type.CompileGenerator() ?? throw new InvalidOperationException($"Could not find any parameterless constructor required to deserialize instances of type '{type.GetFriendlyName()}'");
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeBinder? FindCustomBinder(
			Type type,
			out Func<object>? generator,
			CrystalJsonMemberDefinition[] members
		)
		{
			generator = null;
			CrystalJsonTypeBinder? binder;

			// Static Bindable
			var staticMethod = type.GetMethod("JsonUnpack", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (staticMethod != null)
			{
				binder = CreateBinderStaticJsonBindable(type, staticMethod);
				Contract.Debug.Assert(binder != null);
				return binder;
			}

			// ctor that takes a JsonValue as the first parameter
			var ctor = FindJsonConstructor(type);
			if (ctor != null)
			{
				binder = CreateBinderJsonConstructor(type, ctor);
				return binder;
			}

			// Static Serializable

			if (type.IsGenericInstanceOf(typeof(IJsonDeserializable<>)))
			{ // use the method defined in the interface
				return CreateStaticJsonDeserializerBinder(type);
			}

			// look for a method with a same name (before the introduction of static methods in interfaces)
			staticMethod = type.GetMethod("JsonDeserialize", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (staticMethod != null)
			{
				binder = CreateBinderStaticJsonSerializable(type, staticMethod);
				Contract.Debug.Assert(binder != null);
				return binder;
			}

			// Dictionary?
			if (type.IsSameGenericType(typeof(ReadOnlyDictionary<,>)))
			{ // no parameterless ctor: bind a Dictionary<K,V> first, then wrap it in the read-only facade
				return CreateBinderForReadOnlyDictionary(type);
			}
			if (type.IsGenericInstanceOf(typeof(IDictionary<,>), out var dictionaryType))
			{
				if (type.IsSameGenericType(typeof(ImmutableDictionary<,>)))
				{
					return CreateBinderForImmutableDictionary(nameof(BindImmutableDictionary), type);
				}
				if (type.IsSameGenericType(typeof(ImmutableSortedDictionary<,>)))
				{
					return CreateBinderForImmutableDictionary(nameof(BindImmutableSortedDictionary), type);
				}
				if (type.IsSameGenericType(typeof(FrozenDictionary<,>)))
				{
					return CreateBinderForImmutableDictionary(nameof(BindFrozenDictionary), type);
				}

				if (type.IsInterface)
				{ // IDictionary<K,V> and derived interfaces: use Dictionary<K,V> as the implementation
					var implType = typeof(Dictionary<,>).MakeGenericType(dictionaryType.GetGenericArguments());
					return CreateBinderForDictionary(implType, () => Activator.CreateInstance(implType)!)!;
				}

				generator = RequireGeneratorForType(type);
				binder = CreateBinderForDictionary(type, generator);
				if (binder != null) return binder;
			}
			if (type.IsSameGenericType(typeof(IImmutableDictionary<,>)))
			{
				return CreateBinderForImmutableDictionary(nameof(BindImmutableDictionary), type);
			}
			if (type.IsInterface && type.IsGenericInstanceOf(typeof(IReadOnlyDictionary<,>), out var roDictionaryType))
			{ // IReadOnlyDictionary<K,V>: Dictionary<K,V> implements it
				var implType = typeof(Dictionary<,>).MakeGenericType(roDictionaryType.GetGenericArguments());
				return CreateBinderForDictionary(implType, () => Activator.CreateInstance(implType)!)!;
			}
			if (!type.IsAssignableTo<IDictionary>() && type.IsGenericInstanceOf(typeof(IReadOnlyDictionary<,>)) && !type.IsGenericInstanceOf(typeof(IDictionary<,>)))
			{ // the entries cannot be added after the creation of the instance
				return static (v, t, _) => v.IsNullOrMissing() ? null : throw new JsonBindingException($"Cannot bind a JSON value to type '{t.GetFriendlyName()}': it only implements IReadOnlyDictionary<,>, which has no method to add the entries. Declare the member as IReadOnlyDictionary<,>, or give the type a custom converter.", v);
			}
			if (type == typeof(IDictionary))
			{ // non-generic dictionary: use Hashtable as the implementation
				return CreateBinderForDictionary_StringKey(static () => new Hashtable(), typeof(object));
			}
			if (type.IsAssignableTo<IDictionary>() && type.GetConstructor(Type.EmptyTypes) != null)
			{ // non-generic dictionary (Hashtable, HybridDictionary, ListDictionary, ...):
			  // keys are the JSON member names, values bind as CLR objects
				generator = RequireGeneratorForType(type);
				return CreateBinderForDictionary_StringKey(generator, typeof(object));
			}

			if (type.IsAnonymousType())
			{ // anonymous types have a private ctor that takes all the members (in order)...
				binder = CreateBinderForAnonymousType(type, members);
				if (binder != null) return binder;
			}

			return CrystalJsonDataContract.GetObjectBinder(type);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static ConstructorInfo? FindJsonConstructor(Type type)
		{
			foreach (var ctor in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
			{
				if (IsJsonConstructor(ctor))
				{
					return ctor;
				}
			}
			return null;
		}

		private static bool IsJsonConstructor(ConstructorInfo ctor)
		{
			// Recognize the following ctors as able to deserialize JSON
			// - ctor(JsonValue value)
			// - ctor(JsonValue value, ICrystalJsonTypeResolver resolver)

			var args = ctor.GetParameters();
			if (args.Length == 0) return false;
			var arg0Type = args[0].ParameterType;
			if (arg0Type != typeof (JsonValue) && arg0Type != typeof(JsonObject) && arg0Type != typeof(JsonArray)) return false;
			if (args.Length > 1)
			{
				if (!typeof (ICrystalJsonTypeResolver).IsAssignableFrom(args[1].ParameterType)) return false;
				if (args.Length > 2)
				{
					//TODO: handle optional params(resolver, ...)
					return false;
				}
			}
			return true;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeBinder? CreateBinderForAnonymousType(Type type, CrystalJsonMemberDefinition[] members)
		{
			// enumerate the properties
			var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(prop => prop.CanRead && !prop.CanWrite).ToArray();

			// enumerate the ctors
			var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
			if (ctors.Length != 1) return null; // either not an anonymous type, or the compiler behavior has changed??
			var ctor = ctors[0];

			var args = ctor.GetParameters();
			if (args.Length != props.Length) return null; // same thing, not anonymous or something changed

			var map = members.ToDictionary(m => m.Name, StringComparer.Ordinal);
			var fields = props.Select(p =>
			(
				Name: p.Name,
				Type: p.PropertyType,
				Binder: map[p.Name].Binder
			)).ToArray();

			return CreateBinderForAnonymousType_NoScope(ctor, fields);
		}

		private static CrystalJsonTypeBinder CreateBinderForAnonymousType_NoScope(ConstructorInfo ctor, (string Name, Type Type, CrystalJsonTypeBinder Binder)[] fields)
		{
			return (v, t, r) =>
			{
				if (v == null || v.IsNull) return null;
				if (v is not JsonObject obj) throw FailCannotDeserializeNotJsonObject(t);

				var items = new object?[fields.Length];
				for (int i = 0; i < fields.Length; i++)
				{
					var field = fields[i];
					var value = obj[field.Name];
					items[i] = field.Binder(value, field.Type, r);
				}
				//PERF: compile a lambda that invokes the ctor?
				return ctor.Invoke(items);
			};
		}

		/// <summary>Generates a binder that calls the static JsonSerialize method ("duck typing")</summary>
		private static CrystalJsonTypeBinder CreateBinderStaticJsonSerializable(Type type, MethodInfo staticMethod)
		{
			// The type must have a static "factory" that will deserialize instances of this type

			// We are called with this signature:      object binder(JsonValue value, Type bindingType, CrystalJsonTypeResolver resolver)
			// We call a method with this signature:   Type [Type].JsonDeserialize([JsonValue|JsonObject] value, CrystalJsonTypeResolver resolver)

			var prms = staticMethod.GetParameters();
			if (prms.Length != 2)
			{
				throw new InvalidOperationException($"Static serialization method '{type.GetFriendlyName()}.{staticMethod.Name}' method must take two parameters");
			}
			var prmJsonType = prms[0].ParameterType;
			if (prmJsonType != typeof(JsonValue) && prmJsonType != typeof(JsonObject) && prmJsonType != typeof(JsonArray))
			{
				throw new InvalidOperationException($"First parameter of static method '{type.GetFriendlyName()}.{staticMethod.Name}' must either be of type JsonValue, JsonObject or JsonArray (it was {prmJsonType.GetFriendlyName()})");
			}
			if (prms[1].ParameterType != typeof(ICrystalJsonTypeResolver))
			{
				throw new InvalidOperationException($"Second parameter of static method '{type.GetFriendlyName()}.{staticMethod.Name}' must be of type {nameof(ICrystalJsonTypeResolver)} (it was {prmJsonType.GetFriendlyName()})");
			}

			if (!type.IsAssignableFrom(staticMethod.ReturnType))
			{
				throw new InvalidOperationException($"Return type of static method '{type.GetFriendlyName()}.{staticMethod.Name}' must be assignable to type {type.GetFriendlyName()} (it was {prmJsonType.GetFriendlyName()})");
			}

			// we want to produce: (value, bindingType, resolver) => (object) [Type].JsonDeserialize((JsonObject)value, resolver);

			var prmValue = Expression.Parameter(typeof(JsonValue), "value");
			var prmBindingType = Expression.Parameter(typeof(Type), "bindingType");
			var prmResolver = Expression.Parameter(typeof(ICrystalJsonTypeResolver), "resolver");

			// We may need to cast from JsonValue to JsonObject or JsonArray
			var castedJsonObject =
				prmJsonType == typeof(JsonObject) ? prmValue.CastFromObject(typeof(JsonObject)) :
				prmJsonType == typeof(JsonArray) ? prmValue.CastFromObject(typeof(JsonArray)) :
				prmValue;

			// body == "(object) Type.JsonDeserialize((JsonObject) value, resolver)"
			var body = Expression.Call(staticMethod, castedJsonObject, prmResolver).BoxToObject();

			// If the instance is null, we return default(Type) automatically

			// "(value == null)"
			var isNull = Expression.Equal(prmValue, Expression.Constant(null, typeof(JsonValue)));

			// "(value == null) ? null : ( ... )"
			body = Expression.Condition(isNull, Expression.Constant(null), body, typeof(object));

			// body == "(value == null) ? null : (object) Type.JsonSerialize((JsonObject) value, resolver)"

			return Expression.Lambda<CrystalJsonTypeBinder>(body, "<>_" + type.Name + "_JsonDeserialize", true, [ prmValue, prmBindingType, prmResolver ]).Compile();
		}

		/// <summary>Generates a binder that invokes the static <c>JsonUnpack</c> method on a type</summary>
		private static CrystalJsonTypeBinder CreateBinderStaticJsonBindable(Type type, MethodInfo staticMethod)
		{
			// The type has a static "factory" that can pack instance of this type into JsonValue

			// we are called with this signature:         object binder(JsonValue value, Type bindingType, ICrystalJsonTypeResolver resolver)
			// we need to invoke a method with signature: [Type].JsonUnpack([TJsonValue] value, ICrystalJsonTypeResolver resolver)

			var prms = staticMethod.GetParameters();
			if (prms.Length != 2)
			{
				throw new InvalidOperationException($"Static deserialization method '{type.GetFriendlyName()}.{staticMethod.Name}' method must take two parameters");
			}
			Type prmJsonType = prms[0].ParameterType;
			if (prmJsonType != typeof(JsonValue) && !typeof(JsonValue).IsAssignableFrom(prmJsonType))
			{
				throw new InvalidOperationException($"First parameter of static method '{type.GetFriendlyName()}.{staticMethod.Name}' must be an JsonValue (it was {prmJsonType.GetFriendlyName()})");
			}
			if (prms[1].ParameterType != typeof(ICrystalJsonTypeResolver))
			{
				throw new InvalidOperationException($"Second parameter of static method '{type.GetFriendlyName()}.{staticMethod.Name}' must be a {nameof(ICrystalJsonTypeResolver)} (it was {prmJsonType.GetFriendlyName()})");
			}
			if (!type.IsAssignableFrom(staticMethod.ReturnType))
			{
				throw new InvalidOperationException($"Return type of static method '{type.GetFriendlyName()}.{staticMethod.Name}' must be assignable to type {type.GetFriendlyName()} (it was {prmJsonType.GetFriendlyName()})");
			}

			// we want to produce: (value, bindingType, resolver) => { return (object) [Type].JsonUnpack((JsonObject)value, resolver); }

			var prmValue = Expression.Parameter(typeof(JsonValue), "value");
			var prmBindingType = Expression.Parameter(typeof(Type), "bindingType");
			var prmResolver = Expression.Parameter(typeof(ICrystalJsonTypeResolver), "resolver");

			// The method may want a derived type of JsonValue
			var castedJsonObject = prmJsonType != typeof(JsonValue) ? prmValue.CastFromObject(prmJsonType) : prmValue;

			// body == "(object) Type.JsonUnpack((TJsonValue) value, resolver)"
			var body = Expression.Call(staticMethod, castedJsonObject, prmResolver).BoxToObject();

			// If the instance is null, we return default(Type)

			// "(value == null)"
			var isNull = Expression.Equal(prmValue, Expression.Constant(null, typeof(JsonValue)));

			// "(value == null) ? null : ( ... )"
			body = Expression.Condition(isNull, Expression.Constant(null), body, typeof(object));

			// body == "(value == null) ? null : (object) Type.JsonUnpack((TJsonValue) value, resolver)"

			return Expression.Lambda<CrystalJsonTypeBinder>(body, "<>_" + type.Name + "_JsonUnpack", true, [ prmValue, prmBindingType, prmResolver ]).Compile();
		}

		/// <summary>Generates a binder that invokes the ctor that accepts a JsonValue (or derived) as the first parameter</summary>
		private static CrystalJsonTypeBinder CreateBinderJsonConstructor(Type type, ConstructorInfo ctor)
		{
			// the class must have a ctor that takes a JsonValue, and optionally a type resolver

			// we are called with this signature:     object binder(JsonValue value, Type bindingType, CrystalJsonTypeResolver resolver)
			// we need to call a ctor with signature: new Type([JsonValue|JsonObject|JsonArray|....] value [, CrystalJsonTypeResolver resolver])

			var prms = ctor.GetParameters();

			if (prms.Length == 0 || prms.Length > 2) ThrowHelper.ThrowInvalidOperationException($"Private constructor for type {type.GetFriendlyName()} must take either one or two arguments");
			var prmJsonType = prms[0].ParameterType;
			if (prmJsonType != typeof(JsonValue) && prmJsonType != typeof(JsonObject) && prmJsonType != typeof(JsonArray))
			{
				ThrowHelper.ThrowInvalidOperationException($"First parameter of constructor '{type.GetFriendlyName()}' must either be of type {nameof(JsonValue)}, {nameof(JsonObject)} or {nameof(JsonArray)} (it was {prmJsonType.GetFriendlyName()})");
			}
			if (prms.Length > 1 && prms[1].ParameterType != typeof(ICrystalJsonTypeResolver))
			{
				ThrowHelper.ThrowInvalidOperationException($"Second parameter of constructor '{type.GetFriendlyName()}' must be of type {nameof(ICrystalJsonTypeResolver)} (it was {prms[1].ParameterType.GetFriendlyName()})");
			}

			// we want to produce: (value, bindingType, resolver) => (object) new [Type]((JsonObject)value, resolver);

			var prmValue = Expression.Parameter(typeof(JsonValue), "value");
			var prmBindingType = Expression.Parameter(typeof(Type), "bindingType");
			var prmResolver = Expression.Parameter(typeof(ICrystalJsonTypeResolver), "resolver");

			// We may need to cast the value to JsonObject or JsonArray
			var castedJsonObject =
				prmJsonType == typeof(JsonObject) ? prmValue.CastFromObject(typeof(JsonObject)) :
				prmJsonType == typeof(JsonArray) ? prmValue.CastFromObject(typeof(JsonArray)) :
				prmValue;

			// body == "(object) Type.JsonDeserialize((JsonObject) value, resolver)"
			Expression body = Expression.New(ctor, prms.Length == 1 ? [ castedJsonObject ] : [ castedJsonObject, prmResolver ]).BoxToObject();

			// "value.IsNullOrMissing()"
			var isNull = Expression.Call(typeof(JsonValueExtensions).GetMethod(nameof(JsonValueExtensions.IsNullOrMissing))!, prmValue);

			// "(value == null) ? null : ( ... )"
			body = Expression.Condition(isNull, Expression.Constant(null), body, typeof(object));

			// body == "(value == null) ? null : (object) Type.JsonSerialize((JsonObject) value, resolver)"
			return Expression.Lambda<CrystalJsonTypeBinder>(body, "<>_" + type.Name + "_JsonSerialize", true, [ prmValue, prmBindingType, prmResolver ]).Compile();
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeBinder CreateBinderForImmutableDictionary(string binder, Type type)
		{
			var m = typeof(CrystalJsonTypeResolver)
				.GetMethod(binder, BindingFlags.Static | BindingFlags.NonPublic)!
				.MakeGenericMethod(type.GetGenericArguments());

#if NET5_0_OR_GREATER
			return m.CreateDelegate<CrystalJsonTypeBinder>();
#else
			return (CrystalJsonTypeBinder) m.CreateDelegate(typeof(CrystalJsonTypeBinder)); // the generic CreateDelegate<T>() overload is .NET 5+
#endif
		}

		private static object? BindImmutableDictionary<TKey, TValue>(JsonValue? value, Type type, ICrystalJsonTypeResolver resolver)
			where TKey : notnull
		{
			if (value is JsonObject obj)
			{
				var items = ImmutableDictionary.CreateBuilder<TKey, TValue?>(GetKeyComparer<TKey>(obj));
				ReadEntries(obj, items, GetConverterFor<TValue>(resolver), resolver);
				return items.ToImmutable();
			}
			return ReadDictionary<TKey, TValue>(value, type, resolver) is { } pairs ? ImmutableDictionary.CreateRange(pairs.Comparer, pairs) : null;
		}

		private static object? BindImmutableSortedDictionary<TKey, TValue>(JsonValue? value, Type type, ICrystalJsonTypeResolver resolver)
			where TKey : notnull
			=> ReadDictionary<TKey, TValue>(value, type, resolver)?.ToImmutableSortedDictionary();

		private static object? BindFrozenDictionary<TKey, TValue>(JsonValue? value, Type type, ICrystalJsonTypeResolver resolver)
			where TKey : notnull
			=> ReadDictionary<TKey, TValue>(value, type, resolver) is { } items ? items.ToFrozenDictionary(items.Comparer) : null;

		/// <summary>Returns the comparer of a dictionary read from a JSON object, or <see langword="null"/> for the default comparer</summary>
		private static IEqualityComparer<TKey>? GetKeyComparer<TKey>(JsonObject obj)
			=> typeof(TKey) == typeof(string) ? (IEqualityComparer<TKey>) obj.Comparer : null;

		/// <summary>Reads the members of a JSON object into a dictionary</summary>
		private static void ReadEntries<TKey, TValue>(JsonObject obj, IDictionary<TKey, TValue?> items, IJsonDeserializer<TValue> converter, ICrystalJsonTypeResolver resolver)
			where TKey : notnull
		{
			foreach (var item in obj)
			{
				items.Add(ParseDictionaryKey<TKey>(item.Key, resolver), converter.UnpackItem(item.Value, resolver));
			}
		}

		/// <summary>Reads the entries of a dictionary that cannot be changed after its creation</summary>
		private static Dictionary<TKey, TValue?>? ReadDictionary<TKey, TValue>(JsonValue? value, Type type, ICrystalJsonTypeResolver resolver)
			where TKey : notnull
		{
			if (value.IsNullOrMissing()) return null;

			var converter = GetConverterFor<TValue>(resolver);
			switch (value)
			{
				case JsonObject obj:
				{
					var items = new Dictionary<TKey, TValue?>(obj.Count, GetKeyComparer<TKey>(obj));
					ReadEntries(obj, items, converter, resolver);
					return items;
				}
				case JsonArray pairs:
				{ // tolerate the legacy DCJS output shape
					return JsonSerializerExtensions.FillFromLegacyPairs(new Dictionary<TKey, TValue>(pairs.Count), converter, pairs, (key) => (TKey) BindDictionaryKey(key, typeof(TKey), resolver), resolver)!;
				}
				default:
				{
					throw FailCannotDeserializeNotJsonObject(type);
				}
			}
		}

		/// <summary>Converts the name of a member of a JSON object into a dictionary key</summary>
		/// <exception cref="JsonBindingException">If the name is not a valid key of this type</exception>
		internal static TKey ParseDictionaryKey<TKey>(string name, ICrystalJsonTypeResolver? resolver)
			where TKey : notnull
		{
			if (typeof(TKey) == typeof(string)) return (TKey) (object) name;

			// the JIT removes these tests, and the boxing of the key
			if (typeof(TKey) == typeof(int) && int.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var i32)) return (TKey) (object) i32;
			if (typeof(TKey) == typeof(long) && long.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var i64)) return (TKey) (object) i64;
			if (typeof(TKey) == typeof(Guid) && Guid.TryParse(name, out var guid)) return (TKey) (object) guid;

			return (TKey) ParseDictionaryKey(name, typeof(TKey), resolver);
		}

		/// <summary>Converts the name of a member of a JSON object into a dictionary key</summary>
		/// <remarks>This is the inverse of <see cref="TypeHelper.ConvertKeyToString"/>.</remarks>
		/// <exception cref="JsonBindingException">If the name is not a valid key of this type</exception>
		internal static object ParseDictionaryKey(string name, Type keyType, ICrystalJsonTypeResolver? resolver)
		{
			if (keyType == typeof(string) || keyType == typeof(object))
			{
				return name;
			}

			Exception? error = null;
			if (name.Length != 0)
			{
				try
				{
					var key = keyType.IsEnum
						? CrystalJsonEnumCache.ParseBoxed(keyType, name) // the key is the name of the value, even when the enum has its own converter
						: JsonString.Return(name).Bind(keyType, resolver);
					if (key is not null && keyType.IsInstanceOfType(key))
					{
						return key;
					}
				}
				catch (Exception e) when (!e.IsFatalError())
				{
					error = e;
				}
			}
			throw new JsonBindingException($"Cannot convert the name of a member into a dictionary key of type {keyType.GetFriendlyName()}.", JsonPath.Create(name), JsonString.Return(name), keyType, error);
		}

		/// <summary>Returns a parser for the most frequent types of keys, which does not allocate a <see cref="JsonString"/></summary>
		/// <returns>Function that returns <see langword="null"/> for a name that is not a valid key, or <see langword="null"/> for the other types of keys</returns>
		private static Func<string, object?>? GetFastKeyParser(Type keyType)
		{
			if (keyType == typeof(int)) return static name => int.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var key) ? key : null;
			if (keyType == typeof(uint)) return static name => uint.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var key) ? key : null;
			if (keyType == typeof(long)) return static name => long.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var key) ? key : null;
			if (keyType == typeof(ulong)) return static name => ulong.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var key) ? key : null;
			if (keyType == typeof(short)) return static name => short.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var key) ? key : null;
			if (keyType == typeof(ushort)) return static name => ushort.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var key) ? key : null;
			if (keyType == typeof(byte)) return static name => byte.TryParse(name, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out var key) ? key : null;
			if (keyType == typeof(Guid)) return static name => Guid.TryParse(name, out var key) ? key : null;
			return null;
		}

		/// <summary>Converts the key of a legacy key/value pair into a dictionary key</summary>
		/// <exception cref="JsonBindingException">If the value is not a valid key of this type</exception>
		internal static object BindDictionaryKey(JsonValue key, Type keyType, ICrystalJsonTypeResolver? resolver)
		{
			if (key.IsNullOrMissing()) throw new JsonBindingException("A legacy key/value pair has a null key.", key);

			Exception? error = null;
			try
			{
				if (key.Bind(keyType, resolver) is { } result) return result;
			}
			catch (Exception e) when (!e.IsFatalError())
			{
				error = e;
			}
			throw new JsonBindingException($"Cannot convert the key of a legacy key/value pair into a dictionary key of type {keyType.GetFriendlyName()}.", JsonPath.Create("Key"), key, keyType, error);
		}

		/// <summary>Binds the value of a dictionary entry</summary>
		private static object? BindDictionaryValue(IJsonConverter converter, Type valueType, JsonValue value, ICrystalJsonTypeResolver? resolver)
			=> value is JsonNull ? (valueType.IsAssignableTo(typeof(JsonValue)) ? converter.BindJsonValue(value, resolver) : valueType.GetDefaultValue()) : converter.BindJsonValue(value, resolver);

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		private static CrystalJsonTypeBinder? CreateBinderForDictionary(Type type, Func<object> generator)
		{
			// get the type of keys and values
			var dicType = type.FindGenericType(typeof(IDictionary<,>));
			if (dicType == null) return null; // we only support IDictionary<K, V>

			var typeArgs = dicType.GetGenericArguments();
			var keyType = typeArgs[0];
			var valueType = typeArgs[1];

			if (!type.IsAssignableTo<IDictionary>())
			{ // the type only implements the generic interface
				return CreateBinderForGenericDictionary(generator, keyType, valueType);
			}

			if (keyType == typeof(string))
			{ // fastest path when keys are strings
				return CreateBinderForDictionary_StringKey(generator, valueType);
			}
			return CreateBinderForDictionary_AnyKey(generator, keyType, valueType);
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeBinder CreateBinderForGenericDictionary(Func<object> generator, Type keyType, Type valueType)
		{
			var m = typeof(CrystalJsonTypeResolver)
				.GetMethod(nameof(FillGenericDictionary), BindingFlags.Static | BindingFlags.NonPublic)!
				.MakeGenericMethod(keyType, valueType);
			var fill = (Func<Func<object>, JsonValue?, Type, ICrystalJsonTypeResolver, object?>) m.CreateDelegate(typeof(Func<Func<object>, JsonValue?, Type, ICrystalJsonTypeResolver, object?>));
			return (v, t, r) => fill(generator, v, t, r);
		}

		private static object? FillGenericDictionary<TKey, TValue>(Func<object> generator, JsonValue? value, Type type, ICrystalJsonTypeResolver resolver)
			where TKey : notnull
		{
			var items = ReadDictionary<TKey, TValue>(value, type, resolver);
			if (items is null) return null;

			var instance = (IDictionary<TKey, TValue?>) generator();
			foreach (var item in items)
			{
				instance.Add(item.Key, item.Value);
			}
			return instance;
		}

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeBinder CreateBinderForReadOnlyDictionary(Type type)
		{
			var args = type.GetGenericArguments();
			var innerType = typeof(Dictionary<,>).MakeGenericType(args);
			var innerBinder = CreateBinderForDictionary(innerType, () => Activator.CreateInstance(innerType)!)!;
			Contract.Debug.Assert(innerBinder != null);
			var ctor = type.GetConstructor([ typeof(IDictionary<,>).MakeGenericType(args) ])!;
			Contract.Debug.Assert(ctor != null);
			return (v, _, r) =>
			{
				var inner = innerBinder(v, innerType, r);
				return inner == null ? null : ctor.Invoke([ inner ]);
			};
		}

		private static CrystalJsonTypeBinder CreateBinderForDictionary_StringKey(Func<object> generator, Type valueType)
		{
			return (v, t, r) =>
			{
				if (v == null || v.IsNull) return null;
				if (v is not JsonObject obj)
				{
					if (v is JsonArray arr)
					{ // tolerate the legacy DCJS output shape
						var items = (IDictionary) generator();
						FillDictionaryFromLegacyPairs(items, arr, typeof(string), valueType, GetConverterFor(valueType, r), r);
						return items;
					}
					throw FailCannotDeserializeNotJsonObject(t);
				}

				var converter = GetConverterFor(valueType, r);

				var instance = (IDictionary) generator();
				foreach (var item in obj)
				{
					instance.Add(item.Key, BindDictionaryValue(converter, valueType, item.Value, r));
				}

				return instance;
			};
		}

		private static CrystalJsonTypeBinder CreateBinderForDictionary_AnyKey(Func<object> generator, Type keyType, Type valueType)
		{
			var parser = GetFastKeyParser(keyType);

			return (v, t, r) =>
			{
				if (v == null || v.IsNull) return null;
				if (v is not JsonObject obj)
				{
					if (v is JsonArray arr)
					{ // tolerate the legacy DCJS output shape
						var items = (IDictionary) generator();
						FillDictionaryFromLegacyPairs(items, arr, keyType, valueType, GetConverterFor(valueType, r), r);
						return items;
					}
					throw FailCannotDeserializeNotJsonObject(t);
				}

				var converter = GetConverterFor(valueType, r);

				var instance = (IDictionary) generator();
				foreach (var item in obj)
				{
					// a name that is not valid goes through the general case, which throws
					var key = parser?.Invoke(item.Key) ?? ParseDictionaryKey(item.Key, keyType, r);
					instance.Add(key, BindDictionaryValue(converter, valueType, item.Value, r));
				}

				return instance;
			};
		}

		/// <summary>Fills a dictionary from the legacy DataContractJsonSerializer output shape (<c>[ { "Key": ..., "Value": ... }, ... ]</c>)</summary>
		/// <remarks>
		/// <para>Only reached when the input is a JSON array, which the object-map binder otherwise rejects, so the regular path pays no cost.</para>
		/// <para>Every element must be an object with a key member and a value member. Both spellings are accepted:
		/// <c>DataContractJsonSerializer</c> writes a dictionary entry as <c>Key</c>/<c>Value</c>, and a standalone
		/// <see cref="KeyValuePair{TKey,TValue}"/> as <c>key</c>/<c>value</c>. Any other member is ignored, as it is on any other object,
		/// because a legacy document can carry a <c>__type</c> member next to the pair. An element with neither spelling fails the whole
		/// bind; contributing a default-filled entry would hide the problem.</para>
		/// </remarks>
		private static void FillDictionaryFromLegacyPairs(IDictionary instance, JsonArray array, Type keyType, Type valueType, IJsonConverter valueConverter, ICrystalJsonTypeResolver resolver)
		{
			for (int i = 0; i < array.Count; i++)
			{
				if (array[i] is not JsonObject kv
				 || !(kv.TryGetValue("Key", out var key) || kv.TryGetValue("key", out key))
				 || !(kv.TryGetValue("Value", out var value) || kv.TryGetValue("value", out value)))
				{
					throw new JsonBindingException($"Cannot bind element #{i} of a legacy key/value-pair array to a dictionary entry: expected an object with a 'Key' and a 'Value' member (either casing).", JsonPath.Create(i), array[i], instance.GetType());
				}
				instance.Add(BindDictionaryKey(key, keyType, resolver), BindDictionaryValue(valueConverter, valueType, value, resolver));
			}
		}

		[Pure, MethodImpl(MethodImplOptions.NoInlining)]
		private static InvalidOperationException FailCannotDeserializeNotJsonObject(Type t) => new($"Cannot deserialize {t.GetFriendlyName()} type because input value is not a JsonObject");

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeBinder? CreateBinderForKeyValuePair(Type type)
		{
			var args = type.GetGenericArguments();
			if (args.Length != 2)
			{
				return null; // we only support KeyValuePair<K, V>
			}

			var keyType = args[0];
			var valueType = args[1];

			var prmKey = Expression.Parameter(typeof(object), "key");
			var prmValue = Expression.Parameter(typeof(object), "value");
			var empty = type.GetDefaultValue();

			var ctor = type.GetConstructor(args);
			Contract.Debug.Assert(ctor != null);

			// (object key, object value) => (object) new KeyValuePair<K, V>((K)key, (V)value)
			var expr = Expression
				.New(ctor, prmKey.CastFromObject(keyType), prmValue.CastFromObject(valueType))
				.BoxToObject();

			var lambda = Expression.Lambda<Func<object?, object?, object>>(expr, $"<>_KV_{keyType.Name}_{valueType.Name}_Unpack", true, [ prmKey, prmValue ]).Compile();
			return CreateBinderForKeyValuePair_NoScope(keyType, valueType, empty, lambda);
		}

		private static CrystalJsonTypeBinder CreateBinderForKeyValuePair_NoScope(
			Type keyType,
			Type valueType,
			object? empty,
			Func<object?, object?, object> converter
		)
		{
			var keyConverter = GetConverterFor(keyType);
			var valueConverter = GetConverterFor(valueType);

			return (v, t, r) =>
			{
				if (v is null or JsonNull) return empty;
				Contract.Debug.Assert(v is JsonArray);

				var arr = (JsonArray) v;
				if (arr.Count == 0) return empty;
				if (arr.Count != 2) throw FailCannotDeserializeNotJsonArrayPair(t);

				return converter(
					keyConverter.BindJsonValue(arr[0], r),
					valueConverter.BindJsonValue(arr[1], r)
				);
			};
		}

		[Pure, MethodImpl(MethodImplOptions.NoInlining)]
		private static InvalidOperationException FailCannotDeserializeNotJsonArrayPair(Type t) => new($"Cannot deserialize {t.GetFriendlyName()} type because input value is not a JsonArray with 2 elements");

		[RequiresUnreferencedCode("This uses reflection over the target type; use a [CrystalJsonConverter] source-generated converter for trimming or AoT.")]
		[RequiresDynamicCode(AotMessages.RequiresDynamicCode)]
		private static CrystalJsonTypeBinder CreateBinderForValueTuple(Type type)
		{
			// we want to generate: (value, ..., resolver) => (object) ValueTuple.Create(..., array[i].As<Ti>(resolver), ...)

			var prmValue = Expression.Parameter(typeof(JsonValue), "value");
			var prmType = Expression.Parameter(typeof(Type), "type");
			var prmResolver = Expression.Parameter(typeof(ICrystalJsonTypeResolver), "resolver");

			Expression expr;

			var args = type.GetGenericArguments();
			if (args.Length > 0)
			{
				// JsonValue JsonValue[int index]
				var arrayIndexer = typeof(JsonValue).GetProperty("Item", typeof(JsonValue), [ typeof(int) ]);

				// JsonValueExtensions.As<T>(JsonValue, TValue?, ICrystalJsonTypeResolver)
#if NET5_0_OR_GREATER
				var asMethod = typeof(JsonValueExtensions).GetMethod(
					nameof(JsonValueExtensions.As),
					BindingFlags.Static | BindingFlags.Public,
					null,
					[ typeof(JsonValue), Type.MakeGenericMethodParameter(0), typeof(ICrystalJsonTypeResolver) ],
					null);
#else
				// Type.MakeGenericMethodParameter is .NET 5+: scan the overloads manually (one-time cost, result is cached by the caller)
				MethodInfo? asMethod = null;
				foreach (var candidate in typeof(JsonValueExtensions).GetMethods(BindingFlags.Static | BindingFlags.Public))
				{
					if (candidate.Name != nameof(JsonValueExtensions.As) || !candidate.IsGenericMethodDefinition) continue;
					var prms = candidate.GetParameters();
					if (prms.Length == 3 && prms[0].ParameterType == typeof(JsonValue) && prms[1].ParameterType.IsGenericParameter && prms[2].ParameterType == typeof(ICrystalJsonTypeResolver))
					{
						asMethod = candidate;
						break;
					}
				}
#endif
				Contract.Debug.Assert(asMethod != null, $"Could not find the {nameof(JsonValueExtensions)}.{nameof(JsonValueExtensions.As)}As<...>(...) extension method!");

				var items = new Expression[args.Length];
				for (int i = 0; i < items.Length; i++)
				{
					// value[i].As<Ti>(resolver)
					items[i] = Expression.Call(
						asMethod.MakeGenericMethod(args[i]),
						Expression.MakeIndex(prmValue, arrayIndexer, [ Expression.Constant(i) ]),
						Expression.Default(args[i]), prmResolver
					);
				}

				if (CrystalJsonDataContract.IsTupleClass(type))
				{ // new Tuple<T...>(..., ..., ...)
					expr = Expression.New(type.GetConstructor(args)!, items).BoxToObject();
				}
				else
				{
					// ValueTuple<T...> ValueTuple.Create<T...>(..., ..., ...)
					var tupleMethod = typeof(ValueTuple)
						.GetMethods(BindingFlags.Static | BindingFlags.Public)
						.SingleOrDefault(m => m.Name == nameof(ValueTuple.Create) && m.GetGenericArguments().Length == args.Length);
					Contract.Debug.Assert(tupleMethod != null, "Could not find a compatible ValueTuple.Create(...) method for this type!");

					expr = Expression
						.Call(tupleMethod.MakeGenericMethod(args), items)
						.BoxToObject();
				}
			}
			else
			{
				expr = Expression.Constant(ValueTuple.Create()).BoxToObject();
			}

			return Expression.Lambda<CrystalJsonTypeBinder>(expr, "<>_VT_" + args.Length + "_" + type.Name + "_Unpack", true, new[] { prmValue, prmType, prmResolver }).Compile();
		}

		public static bool IsSealedType(Type type)
		{
			// We considered a type to be "sealed" if it is impossible for any instance assigned to a parameter of this type to be of a different type.

			// Types considered "sealed":
			// - primitive types:
			//   - int, bool, DateTime, ...
			// - structs:
			//   - public struct Foo { }
			//   - public record struct Foo { }
			// - sealed classes or records:
			//   - public sealed class Foo { }
			//   - public sealed record Foo { }

			// Types considered "not sealed":
			// - interfaces:
			//   - IEnumerable<string>, ...
			//   - public interface IFoo { }
			// - abstract classes or records:
			//   - public abstract class FooBase { }
			//   - public abstract record FooBase { }
			// - non-sealed clases or records:
			//   - public class Foo { }
			//   - public record Foo { }

			if (type.IsValueType)
			{
				return true;
			}

			if (type.IsInterface || type.IsAbstract)
			{
				return false;
			}

			return type.IsSealed;
		}

		public static bool IsNullableType(Type type)
		{
			if (!type.IsValueType || !type.IsNullableType())
			{
				return false;
			}
			return true;
		}

		public static Type? GetNullableType(Type type)
		{
			if (!type.IsValueType || !type.IsGenericType || !type.IsNullableType())
			{
				return null;
			}

			return type.GenericTypeArguments[0];
		}

	}

}
