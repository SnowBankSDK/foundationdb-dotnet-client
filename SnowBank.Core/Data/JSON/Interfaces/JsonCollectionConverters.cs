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
	using System.ComponentModel;
	using System.Collections.Immutable;
	using System.Runtime.InteropServices;
	using SnowBank.Runtime;
	using SnowBank.Runtime.Converters;

	/// <summary>Composes the converter of a type into converters for the collections of that type</summary>
	/// <remarks>
	/// <para>The source generator emits calls to these methods for the members that hold a nested collection of a generated type, such as <c>Dictionary&lt;string, List&lt;Book&gt;&gt;</c>. Every item is written and read by the converter of the item type, so the naming policy of its container applies at any depth.</para>
	/// <para>A null or missing collection reads as <see langword="null"/>, and so does a null item.</para>
	/// </remarks>
	/// <example><code>
	/// // Dictionary&lt;string, List&lt;Book&gt;&gt;
	/// var converter = JsonCollectionConverters.Dictionary&lt;string, List&lt;Book&gt;&gt;(JsonCollectionConverters.List(AcmeSerializers.Book.Default));
	/// </code></example>
	[PublicAPI]
	[EditorBrowsable(EditorBrowsableState.Advanced)]
	public static class JsonCollectionConverters
	{

		/// <summary>Returns a converter for the nullable form of a value type</summary>
		/// <param name="converter">Converter for the value type</param>
		[Pure]
		public static IJsonConverter<T?> Nullable<T>(IJsonConverter<T> converter)
			where T : struct
		{
			Contract.NotNull(converter);
			return new NullableConverter<T>(converter);
		}

		/// <summary>Returns a converter for an array</summary>
		/// <param name="items">Converter for the items of the array</param>
		[Pure]
		public static IJsonConverter<T[]> Array<T>(IJsonConverter<T> items)
		{
			Contract.NotNull(items);
			return new SequenceConverter<T[], T>(items, static (deserializer, array, resolver) => deserializer.UnpackArray(array, resolver));
		}

		/// <summary>Returns a converter for an <see cref="System.ArraySegment{T}"/></summary>
		/// <typeparam name="T">Type of the items</typeparam>
		/// <param name="items">Converter for the items</param>
		[Pure]
		public static IJsonConverter<ArraySegment<T>> ArraySegment<T>(IJsonConverter<T> items)
		{
			Contract.NotNull(items);
			return new ArraySegmentConverter<T>(items);
		}

		/// <summary>Returns a converter for an <see cref="System.Collections.Immutable.ImmutableArray{T}"/></summary>
		/// <param name="items">Converter for the items of the array</param>
		[Pure]
		public static IJsonConverter<ImmutableArray<T>> ImmutableArray<T>(IJsonConverter<T> items)
		{
			Contract.NotNull(items);
			return new ImmutableArrayConverter<T>(items);
		}

		/// <summary>Returns a converter for a <see cref="List{T}"/></summary>
		/// <param name="items">Converter for the items of the list</param>
		[Pure]
		public static IJsonConverter<List<T>> List<T>(IJsonConverter<T> items)
		{
			Contract.NotNull(items);
			return new SequenceConverter<List<T>, T>(items, static (deserializer, array, resolver) => deserializer.UnpackList(array, resolver));
		}

		/// <summary>Returns a converter for a collection that is created empty, and then filled with <see cref="ICollection{T}.Add"/></summary>
		/// <param name="items">Converter for the items of the collection</param>
		[Pure]
		public static IJsonConverter<TCollection> Collection<TCollection, T>(IJsonConverter<T> items)
			where TCollection : class, ICollection<T>, new()
		{
			Contract.NotNull(items);
			return new SequenceConverter<TCollection, T>(items, static (deserializer, array, resolver) => deserializer.UnpackCollection<TCollection, T>(array, resolver));
		}

		/// <summary>Returns a converter for any other sequence: an interface, or a type that is created from its items</summary>
		/// <param name="items">Converter for the items of the sequence</param>
		/// <param name="factory">Creates the sequence from its items, in the order of the JSON array. The array is a new instance that the sequence can wrap.</param>
		[Pure]
		public static IJsonConverter<TCollection> Sequence<TCollection, T>(IJsonConverter<T> items, Func<T[], TCollection> factory)
			where TCollection : class, IEnumerable<T>
		{
			Contract.NotNull(items);
			Contract.NotNull(factory);
			return new SequenceConverter<TCollection, T>(items, (deserializer, array, resolver) => factory(deserializer.UnpackArray(array, resolver)));
		}

		/// <summary>Returns a converter for a <see cref="System.Collections.Generic.Dictionary{TKey,TValue}"/></summary>
		/// <param name="values">Converter for the values of the dictionary</param>
		[Pure]
		public static IJsonConverter<Dictionary<TKey, TValue>> Dictionary<TKey, TValue>(IJsonConverter<TValue> values)
			where TKey : notnull
		{
			Contract.NotNull(values);
			return new DictionaryConverter<Dictionary<TKey, TValue>, TKey, TValue>(values, static (entries) => entries);
		}

		/// <summary>Returns a converter for a dictionary that is created empty, and then filled with <see cref="IDictionary{TKey,TValue}.Add(TKey,TValue)"/></summary>
		/// <param name="values">Converter for the values of the dictionary</param>
		[Pure]
		public static IJsonConverter<TDictionary> Dictionary<TDictionary, TKey, TValue>(IJsonConverter<TValue> values)
			where TDictionary : class, IDictionary<TKey, TValue>, new()
			where TKey : notnull
		{
			Contract.NotNull(values);
			return new DictionaryConverter<TDictionary, TKey, TValue>(values, static (entries) =>
			{
				var res = new TDictionary();
				foreach (var kv in entries)
				{
					res.Add(kv.Key, kv.Value);
				}
				return res;
			});
		}

		/// <summary>Returns a converter for any other dictionary: an interface, or a type that is created from its entries</summary>
		/// <param name="values">Converter for the values of the dictionary</param>
		/// <param name="factory">Creates the dictionary from its entries. The argument is a new instance that the dictionary can wrap.</param>
		[Pure]
		public static IJsonConverter<TDictionary> Dictionary<TDictionary, TKey, TValue>(IJsonConverter<TValue> values, Func<Dictionary<TKey, TValue>, TDictionary> factory)
			where TDictionary : class, IEnumerable<KeyValuePair<TKey, TValue>>
			where TKey : notnull
		{
			Contract.NotNull(values);
			Contract.NotNull(factory);
			return new DictionaryConverter<TDictionary, TKey, TValue>(values, factory);
		}

		/// <summary>Members of <see cref="IJsonConverter{T}"/> that are the same for every composed converter</summary>
		private abstract class ComposedConverter<T> : IJsonConverter<T>
		{

			/// <inheritdoc />
			public Type GetTargetType() => typeof(T);

			/// <inheritdoc />
			public CrystalJsonTypeDefinition? GetDefinition() => null; // a collection has no members to describe

			/// <inheritdoc />
			public bool TryMapMemberToPropertyName(string memberName, [MaybeNullWhen(false)] out string propertyName)
			{
				propertyName = null;
				return false;
			}

			/// <inheritdoc />
			public bool TryMapPropertyToMemberName(string propertyName, [MaybeNullWhen(false)] out string memberName)
			{
				memberName = null;
				return false;
			}

			/// <inheritdoc />
			object? IJsonConverter.BindJsonValue(JsonValue value, ICrystalJsonTypeResolver? resolver) => Unpack(value, resolver);

			/// <inheritdoc />
			void IJsonConverter.Serialize(object? value, Type declaringType, Type? runtimeType, CrystalJsonWriter writer) => Serialize(writer, (T?) value);

			/// <inheritdoc />
			public abstract void Serialize(CrystalJsonWriter writer, T? instance);

			/// <inheritdoc />
			public abstract JsonValue Pack(ref CrystalJsonPackContext context, T instance);

			/// <inheritdoc />
			public abstract T Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver);

		}

		private sealed class NullableConverter<T> : ComposedConverter<T?>
			where T : struct
		{

			public NullableConverter(IJsonConverter<T> inner)
			{
				this.Inner = inner;
			}

			private IJsonConverter<T> Inner { get; }

			/// <inheritdoc />
			public override void Serialize(CrystalJsonWriter writer, T? instance)
			{
				if (instance is null)
				{
					writer.WriteNull();
				}
				else
				{
					this.Inner.Serialize(writer, instance.Value);
				}
			}

			/// <inheritdoc />
			public override JsonValue Pack(ref CrystalJsonPackContext context, T? instance) => instance is null ? JsonNull.Null : this.Inner.Pack(ref context, instance.Value);

			/// <inheritdoc />
			public override T? Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => value is null or JsonNull ? null : this.Inner.Unpack(value, resolver);

		}

		/// <summary>Reads and writes an <see cref="System.Collections.Immutable.ImmutableArray{T}"/>, whose default value is written as an empty array</summary>
		private sealed class ImmutableArrayConverter<T> : ComposedConverter<ImmutableArray<T>>
		{

			public ImmutableArrayConverter(IJsonConverter<T> items)
			{
				this.Items = items;
			}

			private IJsonConverter<T> Items { get; }

			/// <inheritdoc />
			public override void Serialize(CrystalJsonWriter writer, ImmutableArray<T> instance) => writer.VisitArray(ImmutableCollectionsMarshal.AsArray(instance) ?? [ ], this.Items);

			/// <inheritdoc />
			public override JsonValue Pack(ref CrystalJsonPackContext context, ImmutableArray<T> instance) => this.Items.PackArray(ref context, ImmutableCollectionsMarshal.AsArray(instance) ?? [ ])!;

			/// <inheritdoc />
			public override ImmutableArray<T> Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => value switch
			{
				null or JsonNull => default,
				JsonArray array => this.Items.UnpackImmutableArray(array, resolver),
				_ => throw CrystalJson.Errors.Parsing_CannotCastToJsonArray(value)
			};

		}

		/// <summary>Writes a collection as an object with its private fields</summary>
		private static void WriteFields<T>(CrystalJsonWriter writer, CrystalJsonDataContract.FieldForm form, T[]? items, IJsonConverter<T> converter)
		{
			var state = CrystalJsonDataContract.BeginFields(writer, form);
			writer.VisitArray(items, converter);
			CrystalJsonDataContract.EndFields(writer, form, items?.Length ?? 0, state);
		}

		/// <summary>Reads and writes an <see cref="System.ArraySegment{T}"/>, whose default value is written as <c>null</c></summary>
		private sealed class ArraySegmentConverter<T> : ComposedConverter<ArraySegment<T>>
		{

			public ArraySegmentConverter(IJsonConverter<T> items)
			{
				this.Items = items;
			}

			private IJsonConverter<T> Items { get; }

			private static T[]? GetItems(ArraySegment<T> instance) => instance.Array is null ? null : instance.AsSpan().ToArray();

			/// <inheritdoc />
			public override void Serialize(CrystalJsonWriter writer, ArraySegment<T> instance)
			{
				if (writer.Settings.DataContractValues)
				{
					WriteFields(writer, CrystalJsonDataContract.FieldForm.Segment, GetItems(instance), this.Items);
				}
				else
				{
					writer.VisitArray(GetItems(instance), this.Items);
				}
			}

			/// <inheritdoc />
			public override JsonValue Pack(ref CrystalJsonPackContext context, ArraySegment<T> instance)
			{
				var items = (JsonValue?) this.Items.PackArray(ref context, GetItems(instance)) ?? JsonNull.Null;
				return context.Settings is { DataContractValues: true } ? CrystalJsonDataContract.PackFields(typeof(ArraySegment<T>), items, context.Settings) : items;
			}

			/// <inheritdoc />
			public override ArraySegment<T> Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => value switch
			{
				null or JsonNull => default,
				JsonArray array => new ArraySegment<T>(this.Items.UnpackArray(array, resolver: resolver)!),
				JsonObject obj when CrystalJsonDataContract.ReadFields(CrystalJsonDataContract.FieldForm.Segment, obj) is { } items => Unpack(items, resolver),
				_ => throw CrystalJson.Errors.Parsing_CannotCastToJsonArray(value)
			};

		}

		private sealed class SequenceConverter<TCollection, T> : ComposedConverter<TCollection>
			where TCollection : class, IEnumerable<T>
		{

			public SequenceConverter(IJsonConverter<T> items, Func<IJsonDeserializer<T>, JsonArray, ICrystalJsonTypeResolver?, TCollection> reader)
			{
				this.Items = items;
				this.Reader = reader;
			}

			private IJsonConverter<T> Items { get; }

			private Func<IJsonDeserializer<T>, JsonArray, ICrystalJsonTypeResolver?, TCollection> Reader { get; }

			/// <summary>Private fields that hold the items, in the documents of <c>DataContractJsonSerializer</c></summary>
			private static readonly CrystalJsonDataContract.FieldForm Form = CrystalJsonDataContract.GetFieldForm(typeof(TCollection));

			/// <inheritdoc />
			public override void Serialize(CrystalJsonWriter writer, TCollection? instance)
			{
				if (instance is not null && Form != CrystalJsonDataContract.FieldForm.None && writer.Settings.DataContractValues)
				{
					WriteFields(writer, Form, CrystalJsonDataContract.GetFieldItems<T>(Form, instance), this.Items);
				}
				else
				{
					writer.VisitArray(instance, this.Items);
				}
			}

			/// <inheritdoc />
			public override JsonValue Pack(ref CrystalJsonPackContext context, TCollection instance)
			{
				if (this.Items.PackEnumerable(ref context, instance) is not { } items) return JsonNull.Null;
				return context.Settings is { DataContractValues: true } ? CrystalJsonDataContract.PackFields(typeof(TCollection), items, context.Settings) : items;
			}

			/// <inheritdoc />
			public override TCollection Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver) => value switch
			{
				null or JsonNull => null!,
				JsonArray array => this.Reader(this.Items, array, resolver),
				JsonObject obj when CrystalJsonDataContract.ReadFields(Form, obj) is JsonArray array => this.Reader(this.Items, array, resolver),
				_ => throw CrystalJson.Errors.Parsing_CannotCastToJsonArray(value)
			};

		}

		private sealed class DictionaryConverter<TDictionary, TKey, TValue> : ComposedConverter<TDictionary>
			where TDictionary : class, IEnumerable<KeyValuePair<TKey, TValue>>
			where TKey : notnull
		{

			public DictionaryConverter(IJsonConverter<TValue> values, Func<Dictionary<TKey, TValue>, TDictionary> factory)
			{
				this.Values = values;
				this.Factory = factory;
			}

			private IJsonConverter<TValue> Values { get; }

			private Func<Dictionary<TKey, TValue>, TDictionary> Factory { get; }

			/// <inheritdoc />
			public override void Serialize(CrystalJsonWriter writer, TDictionary? instance) => writer.VisitDictionary<TKey, TValue>(instance, this.Values);

			/// <inheritdoc />
			public override JsonValue Pack(ref CrystalJsonPackContext context, TDictionary instance)
			{
				if (instance is null)
				{
					return JsonNull.Null;
				}

				_ = instance.TryGetNonEnumeratedCount(out var count);
				var result = new Dictionary<string, JsonValue>(count, context.Settings.GetKeyComparer());
				foreach (var kv in instance)
				{
					result[TypeHelper.ConvertKeyToString(kv.Key)!] = kv.Value is not null ? this.Values.Pack(ref context, kv.Value) : JsonNull.Null;
				}

				return new JsonObject(result, context.Settings.IsReadOnly());
			}

			/// <inheritdoc />
			public override TDictionary Unpack(JsonValue value, ICrystalJsonTypeResolver? resolver)
			{
				switch (value)
				{
					case null or JsonNull:
					{
						return null!;
					}
					case JsonObject obj:
					{
						var entries = new Dictionary<TKey, TValue>(obj.Count);
						foreach (var kv in obj)
						{
							entries.Add(CrystalJsonTypeResolver.ParseDictionaryKey<TKey>(kv.Key, resolver), this.Values.UnpackItem(kv.Value, resolver));
						}
						return this.Factory(entries);
					}
					case JsonArray pairs:
					{ // the legacy [ { "Key": ..., "Value": ... }, ... ] shape
						return this.Factory(JsonSerializerExtensions.FillFromLegacyPairs(new Dictionary<TKey, TValue>(pairs.Count), this.Values, pairs, (key) => (TKey) CrystalJsonTypeResolver.BindDictionaryKey(key, typeof(TKey), resolver), resolver));
					}
					default:
					{
						throw CrystalJson.Errors.Parsing_CannotCastToJsonObject(value);
					}
				}
			}

		}

	}

}
