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

//#define FULL_DEBUG

namespace SnowBank.Serialization.Json.CodeGen
{
	using System;
	using System.Collections.Generic;
	using System.Globalization;
	using System.Text;
	using Microsoft.CodeAnalysis;
	
	public partial class CrystalJsonSourceGenerator
	{

		[SuppressMessage("ReSharper", "InconsistentNaming")]
		internal sealed partial class Emitter
		{

			#region Attributes Names ...

			private const string DebuggerNonUserCodeAttributeFullName = "global::System.Diagnostics.DebuggerNonUserCodeAttribute";

			private const string DisallowNullAttributeFullName = "global::System.Diagnostics.CodeAnalysis.DisallowNullAttribute";

			private const string DoesNotReturnAttributeFullName = "global::System.Diagnostics.CodeAnalysis.DoesNotReturnAttribute";

			private const string DynamicallyAccessedMembersAttributeFullName = "global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembersAttribute";

			private const string DynamicallyAccessedMemberTypesFullName = "global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes";

			private const string GeneratedCodeAttributeFullName = "global::System.CodeDom.Compiler.GeneratedCodeAttribute";

			private const string ExcludeFromCodeCoverageAttributeFullName = "global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute";

			private const string MaybeNullWhenAttributeFullName = "global::System.Diagnostics.CodeAnalysis.MaybeNullWhenAttribute";

			private const string NotNullIfNotNullAttributeFullName = "global::System.Diagnostics.CodeAnalysis.NotNullIfNotNullAttribute";

			private const string DictionaryFullName = "global::System.Collections.Generic.Dictionary";

			private const string FrozenDictionaryFullName = "global::System.Collections.Frozen.FrozenDictionary";

			private const string EditorBrowsableAttributeFullName = "global::System.ComponentModel.EditorBrowsableAttribute";

			private const string EditorBrowsableStateFullName = "global::System.ComponentModel.EditorBrowsableState";

			// BCL type names referenced by emitted bodies: the generated files carry no `using` directive, so every
			// name outside the consumer's own namespace must be fully qualified or the code only compiles when the
			// project happens to supply matching global usings (e.g. ImplicitUsings)
			private const string SystemTypeFullName = "global::System.Type";

			private const string ActionFullName = "global::System.Action";

			private const string ReadOnlyMemoryOfCharFullName = "global::System.ReadOnlyMemory<char>";

			private const string IndexFullName = "global::System.Index";

			private const string NotSupportedExceptionFullName = "global::System.NotSupportedException";

			private const string ArgumentNullExceptionFullName = "global::System.ArgumentNullException";

			private const string UnsafeFullName = "global::System.Runtime.CompilerServices.Unsafe";

			#endregion

			private SourceProductionContext Context { get; }

			private CrystalJsonContainerMetadata Metadata { get; }

			private Dictionary<TypeRef, CrystalJsonTypeMetadata> TypeMap { get; }

			private Dictionary<TypeRef, (CrystalJsonTypeMetadata Parent, object? Discriminator)> PolymorphicMap { get; }

			/// <summary>Same as <see cref="PolymorphicMap"/>, for the XML output: when several types list the same type, the last one that is registered applies</summary>
			private Dictionary<TypeRef, (CrystalJsonTypeMetadata Parent, object? Discriminator)> XmlPolymorphicMap { get; }

			/// <summary>The container produces the JSON format</summary>
			/// <remarks>False for an XML-only container: the holders keep their <c>Default</c> singleton and the XML output built on it, and lose the JSON entry points, the <c>IJsonConverter</c> facet, the type definition, the property-name tables and the container's <c>TypeMapper</c>.</remarks>
			private bool WritesJson => this.Metadata.GeneratesJson;

			/// <summary>The container gets its <c>ReadOnly</c>/<c>Writable</c> proxy surface</summary>
			/// <remarks>False on the lite path (<c>netstandard2.0</c>/<c>net472</c>, where the proxy interfaces do not exist), below C# 11 (where the static abstract members they implement cannot be written), and in an XML-only container (the proxies wrap a <c>JsonValue</c>, which such a container never produces). Everything else the container emits is unaffected.</remarks>
			private bool WritesProxies => this.Metadata.SupportsJsonProxies && this.WritesJson;

			/// <summary>The container gets a proxy surface AND this type has a shape the generator can describe</summary>
			/// <remarks>Suppression is per type, not per container: a plain member-based type keeps its proxies next to a type that answers a facet itself. See <see cref="CrystalJsonTypeMetadata.SuppressesProxies"/>.</remarks>
			private bool WritesProxiesFor(CrystalJsonTypeMetadata typeDef) => this.WritesProxies && !typeDef.SuppressesProxies;

			/// <summary>Resolves a member's type to a locally generated type that still has a proxy to point at</summary>
			/// <remarks>The converter paths keep using <see cref="IsLocallyGeneratedType(TypeMetadata, out CrystalJsonTypeMetadata, out bool)"/>: a type whose format the generator does not control still has a local CONVERTER, and routing to it is the whole point. Only the proxy paths need this narrower question, so that nothing is left naming a proxy type that is no longer emitted.</remarks>
			private bool HasLocalProxy(TypeMetadata type, [MaybeNullWhen(false)] out CrystalJsonTypeMetadata metadata)
			{
				if (!IsLocallyGeneratedType(type, out metadata, out _) || metadata.SuppressesProxies)
				{
					metadata = null;
					return false;
				}
				return true;
			}

			/// <summary>Resolves the type of the items of a collection to a locally generated type whose proxy can stand for each item</summary>
			/// <remarks>The proxy of a value type cannot stand for its nullable form: those items are read through their converter.</remarks>
			private bool HasLocalItemProxy(TypeMetadata type, [MaybeNullWhen(false)] out CrystalJsonTypeMetadata metadata)
			{
				metadata = null;
				return type.NullableOfType is null && HasLocalProxy(type, out metadata);
			}

			/// <summary>Returns the expression that builds an empty instance of a collection type</summary>
			/// <remarks>
			/// <para>This is the language-version-neutral spelling of the <c>[ ]</c> collection expression (C# 12): the emitted code must also compile in a consumer sitting on the generator's language floor, and the result is the same empty instance in both spellings (an empty array target lowers to <c>Array.Empty&lt;T&gt;()</c>, a concrete collection target to its parameterless constructor).</para>
			/// <para>A concrete collection type with no parameterless constructor has no empty form here, exactly as it had none with a collection expression.</para>
			/// </remarks>
			private static string GetEmptyCollectionExpr(TypeMetadata type)
				=> type.IsArray(out var elementType) || type.IsEnumerableInterface(out elementType)
					? $"global::System.Array.Empty<{elementType.FullyQualifiedName}>()"
					: $"new {type.FullyQualifiedName}()";

			/// <summary>Numeric types that support the per-member <c>[JsonProperty(NumberFormat = String)]</c> form (the writer and pack helpers carry one overload per type)</summary>
			private static bool IsNumberFormatCapable(TypeMetadata type)
				=> type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_UInt32 or SpecialType.System_UInt64
					or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Byte or SpecialType.System_SByte
					or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal
				|| type.FullyQualifiedName == "global::System.Half";

			/// <summary>Emits the <c>[DynamicallyAccessedMembers(All)]</c> trimming annotation, when the consumer can see the attribute</summary>
			/// <remarks>The annotation only matters to a trimming/AOT publish, which the lite path (the only place where the attribute is out of reach) does not support anyway.</remarks>
			private void WriteTrimmingAnnotation(CSharpCodeBuilder sb)
			{
				if (!this.Metadata.SupportsDynamicallyAccessedMembers) return;
				sb.AppendLine($"[{DynamicallyAccessedMembersAttributeFullName}({DynamicallyAccessedMemberTypesFullName}.All)]");
			}

			public Emitter(SourceProductionContext ctx, CrystalJsonContainerMetadata metadata)
			{
				this.Context = ctx;
				this.Metadata = metadata;

				var map = new Dictionary<TypeRef, CrystalJsonTypeMetadata>();
				foreach (var type in metadata.IncludedTypes)
				{
					map[type.Type.Ref] = type;
				}
				this.TypeMap = map;

				// build the set of derived types to their "base" type
				var polymorphicMap = new Dictionary<TypeRef, (CrystalJsonTypeMetadata Parent, object? Discriminator)>();
				var xmlPolymorphicMap = new Dictionary<TypeRef, (CrystalJsonTypeMetadata Parent, object? Discriminator)>();
				foreach (var type in map.Values)
				{
					foreach (var (derived, derivedType, discriminator) in type.DerivedTypes)
					{
						// a type can list itself, but the type that it derives from comes first
						if (derivedType.Ref.Equals(type.Type.Ref) && polymorphicMap.ContainsKey(derivedType.Ref)) continue;
						xmlPolymorphicMap[derivedType.Ref] = (type, discriminator);

						// without [JsonPolymorphic], the first list that has the type applies, in the same order as the runtime serializer
						if (polymorphicMap.TryGetValue(derivedType.Ref, out var other) && !other.Parent.Type.Ref.Equals(derivedType.Ref)
						 && !other.Parent.HasPolymorphicAttribute && !type.HasPolymorphicAttribute)
						{
							var baseTypes = Parser.GetBaseTypes(derived);
							if (GetListRank(baseTypes, type) >= GetListRank(baseTypes, other.Parent)) continue;
						}
						polymorphicMap[derivedType.Ref] = (type, discriminator);
					}
				}

				this.PolymorphicMap = polymorphicMap;
				this.XmlPolymorphicMap = xmlPolymorphicMap;
			}

			/// <summary>Returns the rank of the list of a base type: the highest base class comes first, and the interfaces come last</summary>
			private static int GetListRank(ImmutableEquatableArray<TypeRef> baseTypes, CrystalJsonTypeMetadata parent)
			{
				int index = 0;
				foreach (var baseType in baseTypes)
				{
					if (baseType.Equals(parent.Type.Ref)) return parent.Type.TypeKind == TypeKind.Interface ? index : -1 - index;
					++index;
				}
				return int.MaxValue;
			}

			#region Sample member (documentation only)...

			// The "How to use" blocks of the generated proxy helpers quote one member of the type as an example. A type with
			// no serialized member at all is legal (an ISerializable wrapper on the DataContract XML format is exactly that),
			// and indexing the member list for those comments used to crash the whole emission for such a type. The three
			// helpers below answer with a placeholder instead: the sample is documentation, and documentation must never be
			// the thing that decides whether a type can be generated.

			/// <summary>Name of the member the generated documentation quotes as an example, or a placeholder when the type has none</summary>
			private static string GetSampleMemberName(CrystalJsonTypeMetadata typeDef) => typeDef.Members.Count > 0 ? typeDef.Members[0].MemberName : "SomeMember";

			/// <summary>Output name of that same example member</summary>
			private static string GetSampleMemberOutputName(CrystalJsonTypeMetadata typeDef) => typeDef.Members.Count > 0 ? typeDef.Members[0].Name : "someMember";

			/// <summary>Type of that same example member</summary>
			private static string GetSampleMemberType(CrystalJsonTypeMetadata typeDef) => typeDef.Members.Count > 0 ? typeDef.Members[0].Type.FullyQualifiedName : "global::System.Object";

			#endregion

			/// <summary>Returns the member as the generated readers see it</summary>
			/// <remarks>
			/// <para>`required` constrains the C# initializer, not the document: a missing field and an explicit null read the same for a member of a nullable type, without an error.</para>
			/// <para>The default value of the member is removed when the expression that reads the field could also return it for another value than <c>null</c>: <see cref="WithDefaultWhenNull"/> adds the test for a missing field or an explicit null.</para>
			/// </remarks>
			private static CrystalJsonMemberMetadata ForReading(CrystalJsonMemberMetadata member)
				=> member.IsNotNull
					? HasDefaultWhenNull(member) ? member with { DefaultLiteral = "default" } : member
					: member with { IsRequired = false, DefaultLiteral = HasDefaultWhenNull(member) ? "null" : member.DefaultLiteral };

			/// <summary>Tests if a missing field and an explicit null read as a default value that an empty string must not read as</summary>
			private static bool HasDefaultWhenNull(CrystalJsonMemberMetadata member)
				=> member.IsNotNull
					? member.HasNonZeroDefault && !member.IsRequired && IsDefaultWrittenAsEmpty(member.Type)
					: member.DefaultLiteral is not ("null" or "default");

			/// <summary>Tests if the default value of a type is written as an empty string</summary>
			private static bool IsDefaultWrittenAsEmpty(TypeMetadata type)
				=> (type.NameSpace, type.Name) is ("System", "DateTime" or "DateTimeOffset" or "DateOnly") or ("NodaTime", "Instant") or ("SnowBank.Data.Json", "JsonPath" or "JsonPathSegment");

			/// <summary>Tests if a member is written when it is equal to its default value, even if the settings omit the default values</summary>
			/// <remarks>
			/// <para>A document without a required member cannot be read.</para>
			/// <para>This does not apply to a <c>null</c>, which reads the same as a missing field.</para>
			/// </remarks>
			private static bool IsDefaultAlwaysWritten(CrystalJsonMemberMetadata member)
				=> member.IsRequiredPresence || (member.IsRequired && member.IsNotNull && (member.HasNonZeroDefault || member.Type.IsValueType()));

			/// <summary>Returns the expression that reads a member, with its default value when the field is missing or is an explicit null</summary>
			/// <param name="member">Member, before the call to <see cref="ForReading"/></param>
			/// <param name="getterExpr">Expression that reads the field</param>
			/// <param name="valueExpr">Expression that returns the JSON value of the field</param>
			private static string WithDefaultWhenNull(CrystalJsonMemberMetadata member, string getterExpr, string valueExpr)
				=> !HasDefaultWhenNull(member) ? getterExpr
				: $"({valueExpr} is not {KnownTypeSymbols.JsonNullFullName} ? {getterExpr} : {member.DefaultLiteral})!"; // the names of the types omit the annotations of their type arguments

			/// <summary>Returns the expression that reads a member that holds a JSON value</summary>
			/// <remarks>For an optional member, a missing field and an explicit null return the same value: <c>null</c>, or <c>JsonNull.Null</c> for a non-nullable <c>JsonValue</c>.</remarks>
			private static string GetJsonValueExpr(CrystalJsonMemberMetadata member, string valueExpr)
			{
				var type = member.Type.JsonType();
				if (member.IsRequired)
				{
					var required = $"{KnownTypeSymbols.JsonValueExtensionsFullName}.RequiredField({valueExpr}, {CSharpCodeBuilder.Constant(member.MemberName)})";
					return type is JsonPrimitiveType.Value ? required : $"(({member.Type.FullyQualifiedName}) {required})";
				}
				var variable = "v" + member.MemberName;
				return $"({valueExpr} is {{ IsNull: false }} {variable} ? {(type is JsonPrimitiveType.Value ? variable : $"({member.Type.FullyQualifiedName}) {variable}")} : {(type is JsonPrimitiveType.Value && !member.IsNullableRefType() ? KnownTypeSymbols.JsonNullFullName + ".Null" : "null!")})";
			}

			/// <summary>Returns the member's default-value literal, ready to embed in a value position of the generated code</summary>
			/// <remarks>The generated files force <c>#nullable enable</c> on themselves while the member's declared type may be non-nullable or oblivious, so a bare <c>null</c> default must be null-forgiving (<c>null!</c>): the <c>[NotNullIfNotNull]</c> contract on the <c>Get(name, defaultValue)</c> family then keeps the returned flow-state aligned with the declared member type.</remarks>
			private static string GetForgivingDefaultLiteral(CrystalJsonMemberMetadata member) => member.DefaultLiteral == "null" ? "null!" : member.DefaultLiteral;

			/// <summary>Returns the <c>T</c> to spell out as the type argument of the nullable-form unpack helpers, for a member whose converter is declared for the <c>T?</c> form itself</summary>
			/// <remarks>
			/// <para>The helpers take an <c>IJsonDeserializer&lt;T?&gt;</c> receiver, and inference from a converter CLASS to that interface fails outright when the class implements <c>IJsonDeserializer&lt;&gt;</c> more than once, whichever constructed forms they are (CS0411). One converter posed on both the <c>T</c> and the <c>T?</c> members of the same family is exactly that shape, and it is a legacy shape worth keeping compilable.</para>
			/// <para>The parser only flags <see cref="CrystalJsonMemberMetadata.CustomConverterIsNullableForm"/> after matching the member's own <c>Nullable&lt;T&gt;</c>, so the unwrap below always has an underlying type to return.</para>
			/// </remarks>
			private static string GetNullableFormValueType(CrystalJsonMemberMetadata member) => (member.Type.NullableOfType ?? member.Type).FullyQualifiedName;

			private static void AddFileHeaders(CSharpCodeBuilder sb)
			{
				sb.Comment("<auto-generated/>");
				sb.NewLine();
				sb.AppendLine("#nullable enable annotations");
				sb.AppendLine("#nullable enable warnings");
				sb.AppendLine("#pragma warning disable CS0612, CS0618");
				sb.AppendLine("#pragma warning disable CS8631"); // the type arguments are written without their nullable annotations
				sb.NewLine();
			}

			public void GenerateCode()
			{
				this.Context.CancellationToken.ThrowIfCancellationRequested();

				var symbol = this.Metadata.Type;
				var includedTypes = this.Metadata.IncludedTypes;
				
				Kenobi($"Generating container {symbol.Name} with {includedTypes.Count} included types");
				Kenobi($"Name: '{symbol.FullyQualifiedName}'");
				Kenobi($"Types: {includedTypes.Count}");

				// first we generated a "primary" file for the container, that will include any static methods (that are not specific to a type)

				var sb = new CSharpCodeBuilder();
				AddFileHeaders(sb);

				OpenNamespace(sb, symbol);

				if (!this.Metadata.IsSelfContained)
				{
					// note: in self mode, no XML doc or attribute is emitted on the entity's partial (they would apply
					// to the whole entity type, which is user code); they go on the nested Json scope instead
					sb.XmlComment($"<summary>Generated source code for {(this.WritesJson && this.WritesXml ? "JSON and XML" : this.WritesXml ? "XML" : "JSON")} operations on application types</summary>");
					WriteTrimmingAnnotation(sb);
					sb.AppendLine($"[{GeneratedCodeAttributeFullName}(\"{nameof(CrystalJsonSourceGenerator)}\", \"0.1\")]");
					sb.AppendLine($"[{DebuggerNonUserCodeAttributeFullName}]");
					sb.AppendLine($"[{ExcludeFromCodeCoverageAttributeFullName}]");
				}
				sb.AppendLine(GetContainerDeclaration());
				sb.EnterBlock("container");
				sb.NewLine();

				OpenSelfScope(sb, emitAttributes: true);

				// the resolver and its mapper are the JSON entry point of the container: an XML-only container has no
				// IJsonConverter to map, and the XML output resolves its nested types statically (through the holders)
				if (this.WritesJson)
				{
					WriteContainerResolver(sb, includedTypes);
				}
				else
				{
					sb.Comment("this container produces XML only: it has no JSON resolver, and every type below carries its XML output alone");
					sb.NewLine();
				}

				CloseSelfScope(sb);

				sb.LeaveBlock("container");
				sb.NewLine();

				CloseNamespace(sb, symbol);

				this.Context.AddSource($"{GetContainerHintName()}.g.cs", sb.ToString());
				GenerateTypeFiles(symbol, includedTypes);
			}

			/// <summary>Emits the container's JSON resolver: the <c>TypeMapper</c> that bundles every generated converter, and the accessor that exposes it</summary>
			private void WriteContainerResolver(CSharpCodeBuilder sb, ImmutableEquatableArray<CrystalJsonTypeMetadata> includedTypes)
			{
				sb.XmlComment($"<summary>Returns a <see cref=\"{KnownTypeSymbols.ICrystalJsonTypeResolverFullName}\">resolver</see> that exposes all the generated converters in this container</summary>");
				sb.AppendLine($"public static {KnownTypeSymbols.ICrystalJsonTypeResolverFullName} GetResolver() => TypeMapper.Default;");
				sb.NewLine();

				// TypeMapper
				sb.XmlComment("<summary>Mapper that bundles all the types that are managed by this custom serializer context</summary>");
				sb.AppendLine($"internal sealed class TypeMapper : {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}");
				sb.EnterBlock("TypeMapper");
				{
					sb.NewLine();

					sb.XmlComment("<summary>Default mapper for all types in this container</summary>");
					sb.AppendLine("public static readonly TypeMapper Default = new();");
					sb.NewLine();

					sb.AppendLine($"private {FrozenDictionaryFullName}<{SystemTypeFullName}, {KnownTypeSymbols.IJsonConverterInterfaceFullName}> ConvertersByType {{ get; }}");
					sb.NewLine();
					sb.AppendLine($"private {FrozenDictionaryFullName}<{SystemTypeFullName}, {KnownTypeSymbols.IJsonConverterInterfaceFullName}> ConvertersByTypeExtended {{ get; }}");
					sb.NewLine();

					// ctor()
					sb.InheritDoc();
					sb.AppendLine("private TypeMapper()");
					sb.EnterBlock("ctor");
					// map of all application types
					sb.AppendLine($"var map = new {DictionaryFullName}<{SystemTypeFullName}, {KnownTypeSymbols.IJsonConverterInterfaceFullName}>();");
					foreach (var type in includedTypes)
					{
						sb.AppendLine($"map[typeof({type.Type.FullyQualifiedName})] = {GetLocalSerializerRef(type)};");
					}
					sb.AppendLine($"this.ConvertersByType = {FrozenDictionaryFullName}.ToFrozenDictionary(map);");
					// extended maps that also includes the generated proxies
					// (when the container has no proxy surface, the extended map is simply the plain one: the resolver
					// contract is unchanged, there is just nothing extra to resolve)
					foreach (var type in includedTypes)
					{
						if (!this.WritesProxiesFor(type)) continue;
						sb.AppendLine($"map[typeof({GetReadOnlyProxyName(type.Type)})] = {GetLocalSerializerRef(type)};");
						sb.AppendLine($"map[typeof({GetWritableProxyName(type.Type)})] = {GetLocalSerializerRef(type)};");
					}
					sb.AppendLine($"this.ConvertersByTypeExtended = {FrozenDictionaryFullName}.ToFrozenDictionary(map);");
					sb.LeaveBlock("ctor");
					sb.NewLine();

					// TryGetConverterFor(Type)
					sb.InheritDoc();
					sb.AppendLine($"public bool TryGetConverterFor({SystemTypeFullName} type, [{MaybeNullWhenAttributeFullName}(false)] out {KnownTypeSymbols.IJsonConverterInterfaceFullName} converter)");
					sb.EnterBlock();
					{
						sb.AppendLine("return this.ConvertersByTypeExtended.TryGetValue(type, out converter);");
					}
					sb.LeaveBlock();
					sb.NewLine();

					// TryGetConverterFor<T>()
					sb.InheritDoc();
					sb.AppendLine($"public bool TryGetConverterFor<T>([{MaybeNullWhenAttributeFullName}(false)] out {KnownTypeSymbols.IJsonConverterInterfaceFullName}<T> converter)");
					sb.EnterBlock();
					{
						sb.AppendLine("if (!this.ConvertersByType.TryGetValue(typeof(T), out var instance))");
						sb.EnterBlock();
						sb.AppendLine("converter = null;");
						sb.AppendLine("return false;");
						sb.LeaveBlock();
						sb.AppendLine($"converter = {UnsafeFullName}.As<{KnownTypeSymbols.IJsonConverterInterfaceFullName}<T>>(instance);");
						sb.AppendLine("return true;");
					}
					sb.LeaveBlock();
					sb.NewLine();

					// GetConverterFor<T>
					sb.AppendLine($"public {KnownTypeSymbols.IJsonConverterInterfaceFullName}<T>? GetConverterFor<T>()");
					sb.EnterBlock();
					{
						sb.AppendLine("if (!this.ConvertersByType.TryGetValue(typeof(T), out var instance))");
						sb.EnterBlock();
						sb.AppendLine("return null;");
						sb.LeaveBlock();
						sb.AppendLine($"return {UnsafeFullName}.As<{KnownTypeSymbols.IJsonConverterInterfaceFullName}<T>>(instance);");
					}
					sb.LeaveBlock();
					sb.NewLine();

					// TryResolveTypeDefinition()
					sb.AppendLine($"public bool TryResolveTypeDefinition({SystemTypeFullName} type, [{MaybeNullWhenAttributeFullName}(false)] out {KnownTypeSymbols.CrystalJsonTypeDefinitionFullName} definition)");
					sb.EnterBlock();
					sb.AppendLine("if (!TryGetConverterFor(type, out var converter))");
					sb.EnterBlock();
					sb.AppendLine("definition = null;");
					sb.AppendLine("return false;");
					sb.LeaveBlock();
					sb.AppendLine("definition = converter.GetDefinition();");
					sb.AppendLine("return definition != null;");
					sb.LeaveBlock();
					sb.NewLine();

					// TryResolveTypeDefinition<T>()
					sb.AppendLine($"public bool TryResolveTypeDefinition<T>([{MaybeNullWhenAttributeFullName}(false)] out {KnownTypeSymbols.CrystalJsonTypeDefinitionFullName} definition)");
					sb.EnterBlock();
					sb.AppendLine("if (!TryGetConverterFor<T>(out var converter))");
					sb.EnterBlock();
					sb.AppendLine("definition = null;");
					sb.AppendLine("return false;");
					sb.LeaveBlock();
					sb.AppendLine("definition = converter.GetDefinition();");
					sb.AppendLine("return definition != null;");
					sb.LeaveBlock();
					sb.NewLine();
				}
				sb.LeaveBlock("TypeMapper");
				sb.NewLine();
			}

			/// <summary>Emits one source file per serialized type of the container</summary>
			private void GenerateTypeFiles(TypeMetadata symbol, ImmutableEquatableArray<CrystalJsonTypeMetadata> includedTypes)
			{
				foreach (var typeDef in includedTypes)
				{
					Kenobi($"Generating code for {typeDef.Type.FullyQualifiedName}");
					var sb = new CSharpCodeBuilder();
					AddFileHeaders(sb);
#if DEBUG
					{
						sb.BeginRegion("Type Definition (DEBUG)");
						sb.Comment(typeDef.Name + ":");
						var buf = new System.Text.StringBuilder();
						typeDef.Explain(buf, "- ");
						sb.Comment(buf.ToString());
						sb.EndRegion();
						sb.NewLine();
					}
#endif

					OpenNamespace(sb, symbol);

					// we don't want to have to specify the namespace everytime
					sb.AppendLine($"using {KnownTypeSymbols.CrystalJsonNamespace};");
					// we also use a lot of helper static methods from this type
					sb.NewLine();

					sb.AppendLine(GetContainerDeclaration());
					sb.EnterBlock("Container");

					OpenSelfScope(sb, emitAttributes: false);

					try
					{
						GenerateCodeForType(sb, typeDef);
					}
					catch (Exception ex)
					{
						Kenobi("CRASH: failed to generate " + typeDef.Name + ": " + ex.ToString());

						var generated = sb.ToString();
						// to help with diagnosing the crash, we will include the code generated so far inside #if ... #endif

						sb.Clear();
						sb.NewLine();
						sb.Comment("ERROR: generator failed!");
						sb.Comment(ex.ToString());
						sb.NewLine();
						sb.Comment("Code generated until the crash:");
						sb.AppendLine("#if false");
						sb.NewLine();
						sb.Output.Append(generated.Replace("#region", "_#region").Replace("#endregion", "_#endregion").Replace("#if", "_#if").Replace("#endif", "_#endif").Replace("#else", "_#else").Replace("#elif", "_#elif"));
						sb.Comment(ex.ToString());
						sb.NewLine();
						sb.AppendLine("#endif");
						sb.NewLine();

						this.Context.AddSource($"{GetContainerHintName()}.{typeDef.ScopeName ?? typeDef.Name}.g.cs", sb.ToString());

						this.Context.ReportDiagnostic(
							Diagnostic.Create(new(
								"CJSON0003",
								"Failed to emit JSON code",
								"Failed to generate the source code for type {0} in {1}: [{2}] {3}.",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Error,
								isEnabledByDefault: true
							), null, [ typeDef.Name, this.Metadata.Name, ex.GetType().Name, ex.Message ])
						);
					}

					CloseSelfScope(sb);

					sb.LeaveBlock("Container");
					sb.NewLine();

					CloseNamespace(sb, symbol);

					var hintName = typeDef.ScopeName ?? typeDef.Name;
					if (typeDef.ScopeName is null && typeDef.Type.IsGenericType())
					{
						hintName = $"{hintName}`{typeDef.Type.TypeArguments.Count}";
						foreach (var arg in typeDef.Type.TypeArguments)
						{
							hintName += "_" + arg.Name;
						}
					}

					this.Context.AddSource($"{GetContainerHintName()}.{hintName}.g.cs", sb.ToString());
				}
				Kenobi("Done!");
			}

			private string GetSerializerName(TypeMetadata type)
			{
				if (this.TypeMap.TryGetValue(type.Ref, out var typeDef) && typeDef.ScopeName is not null) return typeDef.ScopeName;
				if (!type.IsGenericType()) return type.Name;
				return DecorateGenericSerializerName(type);

				static string DecorateGenericSerializerName(TypeMetadata type)
				{
					var sb = new StringBuilder();
					sb.Append(type.Name);
					foreach (var t in type.TypeArguments)
					{
						sb.Append('_');
						sb.Append(t.Name);
					}
					return sb.ToString();
				}
			}

			/// <summary>Tests if this type is the self-serialized entity that acts as its own container</summary>
			private bool IsSelfType(TypeMetadata type) => this.Metadata.IsSelfContained && type.Ref.Equals(this.Metadata.Type.Ref);

			/// <summary>Returns the path of the generated members for this type, relative to the container</summary>
			/// <remarks>In self mode everything lives inside the entity's single reserved scope: <c>"Json."</c> for the entity itself, <c>"Json.TypeName."</c> for a referenced type (whose holder cannot shadow anything from inside the scope); in container mode, <c>"TypeName."</c> (the nested static holder class).</remarks>
			private string GetSerializerScope(TypeMetadata type)
				=> IsSelfType(type) ? (SelfScopeName + ".")
					: this.Metadata.IsSelfContained ? (SelfScopeName + "." + GetSerializerName(type) + ".")
					: (GetSerializerName(type) + ".");

			private string GetLocalSerializerRef(CrystalJsonTypeMetadata metadata) => GetLocalSerializerRef(metadata.Type);
			private string GetLocalSerializerRef(TypeMetadata metadata) => $"{this.Metadata.Type.Name}.{GetSerializerScope(metadata)}Default";

			private string GetConverterName(CrystalJsonTypeMetadata metadata) => GetSerializerScope(metadata.Type) + "JsonConverter";

			/// <summary>Returns the qualified name of an author-written hook, as called from inside the generated converter</summary>
			/// <remarks>The converter is nested in the hook's own scope and carries methods of the same names, so the call has to name the scope: an unqualified <c>Serialize(...)</c> would bind to the converter itself and recurse.</remarks>
			private string GetHookRef(CrystalJsonTypeMetadata metadata, string name) => $"{this.Metadata.Type.Name}.{GetSerializerScope(metadata.Type)}{name}";

			private string GetReadOnlyProxyName(TypeMetadata type) => GetSerializerScope(type) + "ReadOnly";
			private string GetLocalReadOnlyProxyRef(CrystalJsonTypeMetadata metadata) => $"{this.Metadata.Name}.{GetReadOnlyProxyName(metadata.Type)}";

			private string GetWritableProxyName(TypeMetadata type) => GetSerializerScope(type) + "Writable";
			private string GetLocalWritableProxyRef(CrystalJsonTypeMetadata metadata) => $"{this.Metadata.Name}.{GetWritableProxyName(metadata.Type)}";

			/// <summary>Returns the name of the generated const string with the serialized name of this member, from within the converter itself</summary>
			private string GetLocalPropertyNameRef(CrystalJsonMemberMetadata member) => "PropertyNames." + member.MemberName;

			/// <summary>Returns the name of the generated const string with the serialized name of this member, from another part of the generated code</summary>
			private string GetTargetPropertyNameRef(CrystalJsonTypeMetadata type, CrystalJsonMemberMetadata member) => $"{this.Metadata.Name}.{GetSerializerScope(type.Type)}PropertyNames.{member.MemberName}";

			/// <summary>Returns the declaration that (re)opens the container type in a generated file</summary>
			/// <remarks>The static container class in container mode; the entity's own partial in self mode (matching its kind, so the compiler can merge the parts).</remarks>
			private string GetContainerDeclaration()
			{
				var type = this.Metadata.Type;
				if (!this.Metadata.IsSelfContained)
				{
					return $"public static partial class {type.Name}";
				}
				var keyword = type.IsRecord
					? (type.IsValueType() ? "record struct" : "record")
					: (type.IsValueType() ? "struct" : "class");
				return $"{(type.IsReadOnly ? "readonly " : "")}partial {keyword} {type.Name}";
			}

			/// <summary>Returns the base name of the generated source files for this container</summary>
			/// <remarks>Self-serialized entities are namespace-qualified: unlike containers, distinct entities with the same name are common, and hint names must be unique.</remarks>
			private string GetContainerHintName() => this.Metadata.IsSelfContained && this.Metadata.Type.NameSpace.Length > 0 ? $"{this.Metadata.Type.NameSpace}.{this.Metadata.Type.Name}" : this.Metadata.Type.Name;

			/// <summary>Opens the namespace block of the container in a generated file</summary>
			/// <remarks>A container in the global namespace gets no block: <c>namespace</c> requires a name.</remarks>
			private static void OpenNamespace(CSharpCodeBuilder sb, TypeMetadata symbol)
			{
				if (symbol.NameSpace.Length == 0) return;
				sb.AppendLine($"namespace {symbol.NameSpace}");
				sb.EnterBlock("namespace");
			}

			/// <summary>Closes the block opened by <see cref="OpenNamespace"/></summary>
			private static void CloseNamespace(CSharpCodeBuilder sb, TypeMetadata symbol)
			{
				if (symbol.NameSpace.Length == 0) return;
				sb.LeaveBlock("namespace");
				sb.NewLine();
			}

			/// <summary>Opens the single reserved scope that hosts all the generated code in self mode (no-op in container mode)</summary>
			/// <remarks>The scope is entirely generated, so unlike the entity's partial (which is user code) it can carry the generated-code attributes.</remarks>
			private void OpenSelfScope(CSharpCodeBuilder sb, bool emitAttributes)
			{
				if (!this.Metadata.IsSelfContained) return;
				if (emitAttributes)
				{
					sb.XmlComment("<summary>Source-generated JSON converters and proxies for this type</summary>");
					WriteTrimmingAnnotation(sb);
					sb.AppendLine($"[{GeneratedCodeAttributeFullName}(\"{nameof(CrystalJsonSourceGenerator)}\", \"0.1\")]");
					sb.AppendLine($"[{DebuggerNonUserCodeAttributeFullName}]");
					sb.AppendLine($"[{ExcludeFromCodeCoverageAttributeFullName}]");
				}
				sb.AppendLine($"public static partial class {SelfScopeName}");
				sb.EnterBlock("self-scope");
				sb.NewLine();
			}

			/// <summary>Closes the scope opened by <see cref="OpenSelfScope"/> (no-op in container mode)</summary>
			private void CloseSelfScope(CSharpCodeBuilder sb)
			{
				if (!this.Metadata.IsSelfContained) return;
				sb.LeaveBlock("self-scope");
				sb.NewLine();
			}

			/// <summary>Returns the name of the generated static singleton with the definition of this member</summary>
			private string GetPropertyEncodedNameRef(CrystalJsonMemberMetadata member) => "PropertyEncodedNames." + member.MemberName;

			/// <summary>Generates all types required to serialize a specific type</summary>
			private void GenerateCodeForType(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				var typeName = typeDef.Type.Name;
				var typeFullName = typeDef.Type.FullyQualifiedName;
				var typeCref = CSharpCodeBuilder.EscapeCref(typeFullName);

				// we need to get back the type symbol from the compilation (which we do not store in the metadata, since it changes everytime)

				var serializerName = GetSerializerName(typeDef.Type);
				var serializerTypeName = GetConverterName(typeDef);

				var readOnlyProxyTypeName = GetReadOnlyProxyName(typeDef.Type);
				var writableProxyTypeName = GetWritableProxyName(typeDef.Type);

				bool hasPolymorphicDefinition = this.PolymorphicMap.TryGetValue(typeDef.Type.Ref, out var polymorphicMetadata);
				var discriminatorToWrite = GetWrittenDiscriminator(typeDef);
				bool hasSelectableTypes = HasSelectableTypes(typeDef);
#if FULL_DEBUG
				sb.Comment($"Generating for type {typeDef.Type.FullyQualifiedName}");
				foreach (var member in typeDef.Members)
				{
					sb.Comment($"- {member.Name}: {member.ToString()}");
				}
				sb.NewLine();
#endif

				bool selfType = IsSelfType(typeDef.Type);
				if (!selfType)
				{
					sb.XmlComment($"<summary>Set of JSON converters and other various helpers for type <see cref=\"{typeCref}\">{typeName}</see></summary>");
					// partial, so that the author can add their own part and hand-write a Serialize, Pack or Unpack method
					// that the generated converter calls instead of its own body
					sb.AppendLine("public static partial class " + serializerName);
					sb.EnterBlock();
				}
				// note: the self type has no holder class of its own: its members land directly in the enclosing Json scope
				sb.NewLine();

				sb.XmlComment($"<summary>{(this.WritesJson ? "JSON converter" : "XML serializer")} for type <see cref=\"{typeCref}\">{typeName}</see></summary>");
				sb.AppendLine($"public static {serializerTypeName} Default => m_cachedSerializer ??= new();");
				sb.NewLine();
				sb.AppendLine($"private static {serializerTypeName}? m_cachedSerializer;");
				sb.NewLine();

				if (this.WritesJson)
				{
					sb.BeginRegion("Proxy Helpers...");
					sb.NewLine();

					WriteProxyStaticHelpers(sb, typeDef, typeCref);

					sb.EndRegion();
					sb.NewLine();
				}

				if (this.WritesXml)
				{ // the eight XML outputs, symmetrical with the JSON ones (emission section: CrystalJsonGenerator.Emitter.Xml.cs)
					sb.BeginRegion("XML Output...");
					sb.NewLine();

					WriteXmlStaticHelpers(sb, typeDef, typeCref);

					sb.EndRegion();
					sb.NewLine();
				}

				#region Metadata...

				sb.BeginRegion("Metadata...");
				sb.NewLine();

				sb.XmlComment("<summary>Names of all serialized members for this type</summary>");
				sb.AppendLine("public static class PropertyNames");
				sb.EnterBlock("properties");
				sb.NewLine();
				if (typeDef.IsPolymorphicRoot)
				{
					sb.XmlComment($"<summary>Serialized name of the type discriminator property of types that derive from <see cref=\"{typeCref}\"/></summary>");
					sb.AppendLine($"[{EditorBrowsableAttributeFullName}({EditorBrowsableStateFullName}.Never)]");
					sb.AppendLine($"public const string _TypeDiscriminatorProperty_ = {CSharpCodeBuilder.Constant(typeDef.TypeDiscriminatorPropertyName ?? "$type")};");
					sb.NewLine();
				}
				else if (hasSelectableTypes)
				{
					sb.XmlComment($"<summary>Serialized name of the type discriminator property for type <see cref=\"{typeCref}\"/></summary>");
					sb.AppendLine($"[{EditorBrowsableAttributeFullName}({EditorBrowsableStateFullName}.Never)]");
					sb.AppendLine($"public const string _TypeDiscriminatorProperty_ = {CSharpCodeBuilder.Constant(polymorphicMetadata.Parent?.TypeDiscriminatorPropertyName ?? "$type")};");
					sb.NewLine();
				}
				if (discriminatorToWrite is { } discriminator)
				{
					sb.XmlComment($"<summary>Cached JSON literal of the type discriminator value for type <see cref=\"{typeCref}\"/></summary>");
					sb.AppendLine($"[{EditorBrowsableAttributeFullName}({EditorBrowsableStateFullName}.Never)]");
					switch (discriminator)
					{
						case string s: sb.AppendLine($"public const string _TypeDiscriminatorValue_ = {CSharpCodeBuilder.Constant(s)};"); break;
						case int n: sb.AppendLine($"public const int _TypeDiscriminatorValue_ = {CSharpCodeBuilder.Constant(n)};"); break;
						default: sb.AppendLine($"#error Invalid discriminator value type for derived type {typeDef.Name} of parent type {polymorphicMetadata.Parent!.Name}"); break;
					}
					sb.NewLine();
				}
				foreach (var member in typeDef.Members)
				{
					sb.XmlComment($"<summary>Serialized name of the <see cref=\"{typeCref}.{member.MemberName}\"/> {(member.IsField ? "field" : "property")} of the <see cref=\"{typeCref}\"/> {(member.Type.IsValueType() ? "struct" : member.Type.IsRecord ? "record" : "class")}</summary>");
					sb.AppendLine($"public const string {member.MemberName} = {CSharpCodeBuilder.Constant(member.Name)};");
					sb.NewLine();
				}

				// a type with no serialized member at all is legal (an ISerializable wrapper on the DataContract XML format is
				// exactly that), and `new [] { }` does not compile: the empty case needs the typed form
				sb.AppendLine(typeDef.Members.Count > 0
					? $"public static string[] GetAllNames() => new [] {{ {string.Join(", ", typeDef.Members.Select(this.GetLocalPropertyNameRef))} }};" //TODO: PERF!
					: "public static string[] GetAllNames() => global::System.Array.Empty<string>();");
				sb.NewLine();

				sb.LeaveBlock("properties");
				sb.NewLine();

				// the encoded names are the JSON writer's name cache: an XML-only container writes its own CrystalXmlName table instead
				if (this.WritesJson)
				{
					sb.XmlComment("<summary>Cached encoded names for all serialized members for this type</summary>");
					sb.AppendLine("public static class PropertyEncodedNames");
					sb.EnterBlock("properties");
					sb.NewLine();
					if (typeDef.IsPolymorphicRoot)
					{
						sb.XmlComment($"<summary>Encoded name of the type discriminator property of types that derive from <see cref=\"{typeCref}\"/></summary>");
						sb.AppendLine($"[{EditorBrowsableAttributeFullName}({EditorBrowsableStateFullName}.Never)]");
						sb.AppendLine($"public static readonly {KnownTypeSymbols.JsonEncodedPropertyNameFullName} _TypeDiscriminatorProperty_ = new(PropertyNames._TypeDiscriminatorProperty_);");
						sb.NewLine();
					}
					else if (hasSelectableTypes)
					{
						sb.XmlComment($"<summary>Encoded name of the type discriminator property for type <see cref=\"{typeCref}\"/></summary>");
						sb.AppendLine($"[{EditorBrowsableAttributeFullName}({EditorBrowsableStateFullName}.Never)]");
						sb.AppendLine($"public static readonly {KnownTypeSymbols.JsonEncodedPropertyNameFullName} _TypeDiscriminatorProperty_ = new(PropertyNames._TypeDiscriminatorProperty_);");
						sb.NewLine();
					}
					if (discriminatorToWrite is { } encodedDiscriminator)
					{
						sb.XmlComment($"<summary>Cached JSON literal of the type discriminator value for type <see cref=\"{typeCref}\"/></summary>");
						sb.AppendLine($"[{EditorBrowsableAttributeFullName}({EditorBrowsableStateFullName}.Never)]");
						sb.AppendLine($"public static readonly {KnownTypeSymbols.JsonValueFullName} _TypeDiscriminatorValue_ = {ConvertDiscriminatorValueToJsonLiteral(encodedDiscriminator)};");
						sb.NewLine();
					}
					foreach (var member in typeDef.Members)
					{
						sb.XmlComment($"<summary>Encoded name of the <see cref=\"{typeCref}.{member.MemberName}\"/> {(member.IsField ? "field" : "property")} of the <see cref=\"{typeCref}\"/> {(member.Type.IsValueType() ? "struct" : member.Type.IsRecord ? "record" : "class")}</summary>");
						sb.AppendLine($"public static readonly {KnownTypeSymbols.JsonEncodedPropertyNameFullName} {member.MemberName} = new({GetLocalPropertyNameRef(member)});");
						sb.NewLine();
					}
					sb.LeaveBlock("properties");
					sb.NewLine();
				}

				sb.EndRegion();
				sb.NewLine();

				#endregion

				#region JsonConverter class...

				// when the container also produces XML, the same instance carries the XML facet: passing Default to code that
				// wants an ICrystalXmlSerializer<T> resolves statically, with no second converter to keep in sync
				// without a proxy surface, the converter implements the plain IJsonConverter<T>: the three-argument form
				// names the proxy types, and does not exist on the lite path in the first place
				// an XML-only container implements the XML facet by itself: there is no JSON contract for it to answer
				var facets = new List<string>();
				if (this.WritesJson)
				{
					facets.Add(this.WritesProxiesFor(typeDef)
						? $"{KnownTypeSymbols.IJsonConverterInterfaceFullName}<{typeFullName}, {readOnlyProxyTypeName}, {writableProxyTypeName}>"
						: $"{KnownTypeSymbols.IJsonConverterInterfaceFullName}<{typeFullName}>");
				}
				if (this.WritesXml)
				{
					// the element facet, which extends ICrystalXmlSerializer<T> with the composition surface the
					// collection root entry points of CrystalXml build on
					facets.Add($"{ICrystalXmlElementSerializerFullName}<{typeFullName}>");
				}
				sb.AppendLine($"public sealed class JsonConverter : {string.Join(", ", facets)}"); //TODO: implements!
				sb.EnterBlock("JsonConverter");

				// custom converters attached to members ([JsonConverter(typeof(...))] or [JsonBooleanLiterals])
				// note: internal so that the sibling ReadOnly/Writable proxy records can route through them as well
				foreach (var member in typeDef.Members)
				{
					if (member.CustomConverterType != null)
					{
						sb.AppendLine($"internal static readonly {member.CustomConverterType} {GetMemberConverterRef(member)} = new {member.CustomConverterType}({member.CustomConverterArgs});");
						sb.NewLine();
					}
				}

				if (this.WritesJson)
				{
					foreach (var member in typeDef.Members)
					{
						EmitCollectionConverters(sb, typeDef, member);
					}
				}

				EmitNonPublicAccessorThunks(sb, typeDef);
				EmitCallbackThunks(sb, typeDef);

				// everything below, up to the XML facet, answers the JSON contract: the type definition the resolver hands
				// out, the member/property mapping the proxies read, and the three format methods
				if (this.WritesJson)
				{
					#region Type Definition...

					sb.BeginRegion("Conversion Helpers...");
					sb.NewLine();

					WriteTypeDefinitionHelpers(sb, typeDef);

					sb.EndRegion();
					sb.NewLine();

					#endregion

					#region Helpers...

					sb.BeginRegion("Conversion Helpers...");
					sb.NewLine();

					sb.InheritDoc();
					sb.AppendLine($"public {SystemTypeFullName} GetTargetType() => typeof({typeDef.Type.FullyQualifiedName});");
					sb.NewLine();

					WriteProxyInstanceHelpers(sb, typeDef, typeCref);

					sb.EndRegion();
					sb.NewLine();

					#endregion

					#region Serialize...

					sb.BeginRegion($"IJsonSerializer<{typeName}>...");
					sb.NewLine();

					WriteSerializeMethod(sb, typeDef);

					sb.EndRegion();
					sb.NewLine();

					#endregion

					#region Pack...

					sb.BeginRegion($"IJsonPacker<{typeName}>...");
					sb.NewLine();

					WritePackMethod(sb, typeDef);

					sb.EndRegion();
					sb.NewLine();

					#endregion

					#region UnPack...

					sb.BeginRegion($"IJsonDeserializer<{typeName}>...");
					sb.NewLine();

					WriteUnpackMethod(sb, typeDef, typeCref);

					sb.EndRegion();
					sb.NewLine();

					#endregion
				}

				#region WriteXml...

				if (this.WritesXml)
				{
					sb.BeginRegion($"ICrystalXmlSerializer<{typeName}>...");
					sb.NewLine();

					WriteXmlSerializer(sb, typeDef);

					sb.EndRegion();
					sb.NewLine();
				}

				#endregion

				sb.LeaveBlock("JsonConverter");
				sb.NewLine();

				#endregion

				// the proxy surface is optional: a consumer on the lite path (netstandard2.0/net472) has no proxy interfaces,
				// and one below C# 11 cannot implement their static abstract members. Everything above is emitted either way.
				if (this.WritesProxiesFor(typeDef))
				{
					GenerateProxiesForType(sb, typeDef);
				}

				if (!selfType)
				{
					sb.LeaveBlock();
				}
				sb.NewLine();

			}

			/// <summary>Generates the optional <c>ReadOnly</c>/<c>Writable</c> proxy surface of one type</summary>
			/// <remarks>Split out of <see cref="GenerateCodeForType"/> because it is conditional: see <see cref="WritesProxies"/>. The locals it needs are recomputed here rather than threaded through, so the two halves stay independent.</remarks>
			private void GenerateProxiesForType(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				var typeName = typeDef.Type.Name;
				var typeFullName = typeDef.Type.FullyQualifiedName;
				var typeCref = CSharpCodeBuilder.EscapeCref(typeFullName);

				var readOnlyProxyTypeName = GetReadOnlyProxyName(typeDef.Type);
				var writableProxyTypeName = GetWritableProxyName(typeDef.Type);

				var jsonConverterInterfaceName = $"{KnownTypeSymbols.IJsonConverterInterfaceFullName}<{typeFullName}>";
				var readOnlyProxyInterfaceName = $"{KnownTypeSymbols.IJsonReadOnlyProxyFullName}<{typeFullName}, {readOnlyProxyTypeName}, {writableProxyTypeName}>";
				var writableProxyInterfaceName = $"{KnownTypeSymbols.IJsonWritableProxyFullName}<{typeFullName}, {writableProxyTypeName}>";

				#region Read-Only Proxy...

				// IJsonReadOnlyProxy<T>
				sb.XmlComment($"<summary>Wraps a <see cref=\"{KnownTypeSymbols.JsonObjectFullName}\"/> into a read-only type-safe view that emulates the type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<seealso cref=\"{KnownTypeSymbols.IJsonReadOnlyProxyFullName}{{T}}\"/>");
				sb.Struct(
					"public readonly",
					"ReadOnly",
					[ readOnlyProxyInterfaceName ],
					[],
					() =>
					{
						// m_value
						sb.XmlComment("<summary>Observable JSON Value wrapped by this instance</summary>");
						sb.AppendLine($"private readonly {KnownTypeSymbols.ObservableJsonValueFullName} m_value;");
						sb.NewLine();

						// ctor()
						sb.AppendLine($"public ReadOnly({KnownTypeSymbols.ObservableJsonValueFullName} value)");
						sb.EnterBlock();
						sb.AppendLine("m_value = value;");
						sb.LeaveBlock();
						sb.NewLine();

						#region Methods...

						sb.BeginRegion("Public Helpers...");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {readOnlyProxyTypeName} Create({KnownTypeSymbols.ObservableJsonValueFullName} value, {jsonConverterInterfaceName}? converter = null)");
						sb.AppendLine("\t=> new(value);");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {readOnlyProxyTypeName} Create({KnownTypeSymbols.JsonValueFullName} value, {jsonConverterInterfaceName}? converter = null)");
						sb.AppendLine($"\t=> new({KnownTypeSymbols.ObservableJsonValueFullName}.Untracked(value));");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {readOnlyProxyTypeName} Create({KnownTypeSymbols.IObservableJsonContextFullName} ctx, {KnownTypeSymbols.JsonValueFullName} value, {jsonConverterInterfaceName}? converter = null)");
						sb.AppendLine($"\t=> new({KnownTypeSymbols.ObservableJsonValueFullName}.Tracked(ctx, value));");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {readOnlyProxyTypeName} Create({typeDef.Type.FullyQualifiedNameAnnotated} value, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = null, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = null)");
						sb.AppendLine($"\t=> new({KnownTypeSymbols.ObservableJsonValueFullName}.Untracked({GetLocalSerializerRef(typeDef)}.Pack(value, settings.AsReadOnly(), resolver)));");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {readOnlyProxyTypeName} Create({KnownTypeSymbols.IObservableJsonContextFullName} ctx, {typeDef.Type.FullyQualifiedNameAnnotated} value, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = null, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = null)");
						sb.AppendLine($"\t=> new({KnownTypeSymbols.ObservableJsonValueFullName}.Tracked(ctx, {GetLocalSerializerRef(typeDef)}.Pack(value, settings.AsReadOnly(), resolver)));");
						sb.NewLine();

						// static Converter
						sb.InheritDoc();
						sb.AppendLine($"public static {jsonConverterInterfaceName} Converter => {GetLocalSerializerRef(typeDef)};");
						sb.NewLine();

						// TValue ToValue()
						sb.InheritDoc();
						sb.AppendLine($"public {typeDef.Type.FullyQualifiedName} ToValue() => {GetLocalSerializerRef(typeDef)}.Unpack(m_value.ToJsonValue());"); //TODO: resolver?
						sb.NewLine();

						// GetContext()
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.IObservableJsonContextFullName}? GetContext() => m_value.GetContext();");
						sb.NewLine();

						// bool IsNullOrMissing()
						sb.XmlComment("<summary>Tests if this object is either null or missing</summary>");
						sb.XmlComment("<returns><c>true</c> if the wrapped JSON value is null or empty; otherwise, <c>false</c>.</returns>");
						sb.AppendLine("public bool IsNullOrMissing() => m_value.IsNullOrMissing();");
						sb.NewLine();

						// bool Exists()
						sb.XmlComment("<summary>Tests if this object is present</summary>");
						sb.XmlComment("<returns><c>false</c> if the wrapped JSON value is null or empty; otherwise, <c>true</c>.</returns>");
						sb.AppendLine("public bool Exists() => m_value.Exists();");
						sb.NewLine();

						// bool IsObject()
						sb.XmlComment("<summary>Tests if the wrapped value is a valid JSON Object.</summary>");
						sb.XmlComment("<returns><c>true</c> if the wrapped JSON value is a non-null Object; otherwise, <c>false</c></returns>");
						sb.AppendLine("public bool IsObject() => m_value.IsOfType(JsonType.Object);");
						sb.NewLine();

						// bool IsObjectOrMissing()
						sb.XmlComment("<summary>Tests if the wrapped value is a valid JSON Object.</summary>");
						sb.XmlComment("<returns><c>true</c> if the wrapped JSON value is a non-null Object; otherwise, <c>false</c></returns>");
						sb.AppendLine("public bool IsObjectOrMissing() => m_value.IsOfTypeOrNull(JsonType.Object);");
						sb.NewLine();

						// Get()
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} Get() => m_value;");
						sb.NewLine();

						// ToJsonValue()
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.JsonValueFullName} ToJsonValue() => m_value.ToJsonValue();");
						sb.NewLine();

						// ToMutable()
						sb.InheritDoc();
						sb.AppendLine($"public {writableProxyTypeName} ToMutable() => new({KnownTypeSymbols.MutableJsonValueFullName}.Untracked(m_value.GetJsonUnsafe().Copy()));");
						sb.NewLine();

						// this[string]
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} this[string name] => m_value.Get(name);");
						sb.NewLine();

						// Get(string)
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} Get(string name) => m_value.Get(name);");
						sb.NewLine();

						// Get<T>(string)
						sb.InheritDoc();
						sb.AppendLine("public T Get<T>(string name) where T : notnull => m_value.Get<T>(name);");
						sb.NewLine();

						// Get<T>(string, T)
						sb.InheritDoc();
						sb.AppendLine($"[return: {NotNullIfNotNullAttributeFullName}(nameof(defaultValue))]");
						sb.AppendLine("public T? Get<T>(string name, T defaultValue) => m_value.Get<T>(name, defaultValue);");
						sb.NewLine();

						// this[ReadOnlyMemory<char>]
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} this[{ReadOnlyMemoryOfCharFullName} name] => m_value.Get(name);");
						sb.NewLine();

						// Get(ReadOnlyMemory<char>)
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} Get({ReadOnlyMemoryOfCharFullName} name) => m_value.Get(name);");
						sb.NewLine();

						// Get<T>(ReadOnlyMemory<char>)
						sb.InheritDoc();
						sb.AppendLine($"public T Get<T>({ReadOnlyMemoryOfCharFullName} name) where T : notnull => m_value.Get<T>(name);");
						sb.NewLine();

						// Get<T>(ReadOnlyMemory<char>, T)
						sb.InheritDoc();
						sb.AppendLine($"[return: {NotNullIfNotNullAttributeFullName}(nameof(defaultValue))]");
						sb.AppendLine($"public T? Get<T>({ReadOnlyMemoryOfCharFullName} name, T defaultValue) => m_value.Get<T>(name, defaultValue);");
						sb.NewLine();

						// Get(JsonPath)
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} Get({KnownTypeSymbols.JsonPathFullName} path) => m_value.Get(path);");
						sb.NewLine();

						// Get<T>(JsonPath)
						sb.InheritDoc();
						sb.AppendLine($"public T Get<T>({KnownTypeSymbols.JsonPathFullName} path) where T : notnull => m_value.Get<T>(path);");
						sb.NewLine();

						// Get<T>(JsonPath, T)
						sb.InheritDoc();
						sb.AppendLine($"[return: {NotNullIfNotNullAttributeFullName}(nameof(defaultValue))]");
						sb.AppendLine($"public T? Get<T>({KnownTypeSymbols.JsonPathFullName} path, T defaultValue) => m_value.Get<T>(path, defaultValue);");
						sb.NewLine();

						// Get(int)
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} Get(int index) => m_value.Get(index);");
						sb.NewLine();

						// Get(Index)
						sb.InheritDoc();
						sb.AppendLine($"public {KnownTypeSymbols.ObservableJsonValueFullName} Get({IndexFullName} index) => m_value.Get(index);");
						sb.NewLine();

						// TReadOnly With(Action<TMutable>)
						sb.InheritDoc();
						sb.AppendLine($"public {readOnlyProxyTypeName} With({ActionFullName}<{writableProxyTypeName}> modifier)");
						sb.EnterBlock();
						sb.AppendLine("var copy = m_value.GetJsonUnsafe().Copy();");
						sb.AppendLine($"modifier(new({KnownTypeSymbols.MutableJsonValueFullName}.Untracked(copy)));");
						sb.AppendLine("return new(m_value.Visit(copy.Freeze()));");
						sb.LeaveBlock();
						sb.NewLine();

						sb.InheritDoc();
						sb.AppendLine("public override bool Equals(object? other) => other switch");
						sb.EnterBlock();
						sb.AppendLine($"{readOnlyProxyTypeName} value => m_value.Equals(value.m_value),");
						sb.AppendLine($"{KnownTypeSymbols.ObservableJsonValueFullName} value => m_value.Equals(value),");
						sb.AppendLine($"{KnownTypeSymbols.JsonValueFullName} value => m_value.Equals(value),");
						sb.AppendLine("null => m_value.IsNullOrMissing(),");
						sb.AppendLine("_ => false,");
						sb.LeaveBlock(suffix: ';');
						sb.NewLine();

						sb.InheritDoc();
						sb.AppendLine("public override int GetHashCode() => m_value.ToJsonValue().GetHashCode();");
						sb.NewLine();

						sb.InheritDoc();
						sb.AppendLine($"public bool Equals({readOnlyProxyTypeName} value) => m_value.Equals(value.m_value);");
						sb.NewLine();

						sb.InheritDoc();
						sb.AppendLine($"public bool Equals({KnownTypeSymbols.ObservableJsonValueFullName}? value) => m_value.Equals(value);");
						sb.NewLine();

						sb.InheritDoc();
						sb.AppendLine($"public bool Equals({KnownTypeSymbols.JsonValueFullName}? value) => m_value.Equals(value);");
						sb.NewLine();

						sb.InheritDoc();
						sb.AppendLine($"public override string ToString() => \"({typeName}) \" + m_value.ToString();");
						sb.NewLine();

						// IJsonSerializable
						sb.InheritDoc();
						sb.AppendLine($"void {KnownTypeSymbols.IJsonSerializableFullName}.JsonSerialize({KnownTypeSymbols.CrystalJsonWriterFullName} writer) => m_value.ToJsonValue().JsonSerialize(writer);");
						sb.NewLine();

						// IJsonPackable
						sb.InheritDoc();
						sb.AppendLine($"{KnownTypeSymbols.JsonValueFullName} {KnownTypeSymbols.IJsonPackableFullName}.JsonPack({KnownTypeSymbols.CrystalJsonSettingsFullName} settings, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName} resolver) => m_value.ToJsonValue();");
						sb.NewLine();

						sb.EndRegion();
						sb.NewLine();

						#endregion

						#region Members

						sb.BeginRegion("Type Safe Members...");
						sb.NewLine();

						foreach (var declared in typeDef.Members)
						{
							var member = ForReading(declared);
							string? getterExpr = null;
							string proxyType = member.Type.FullyQualifiedNameAnnotated;

							if (member.CustomConverterType != null)
							{ // a custom converter takes over the member's format form; the proxy must decode through it
								var converterRef = $"JsonConverter.{GetMemberConverterRef(member)}";
								if (!member.CustomConverterHasDeserializer)
								{ // asymmetric converter without the deserializing facet: an absent value binds to the default, anything else throws
									getterExpr = $"/* member-converter (missing deserializer facet) */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingDeserializerFacet<{member.Type.FullyQualifiedNameAnnotated}>(m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), typeof({member.CustomConverterType}), {GetForgivingDefaultLiteral(member)})!";
								}
								else if (member.CustomConverterIsNullableForm)
								{ // converter declared for the T? form itself: it owns every present value, the pipeline still owns null/missing
									var valueType = GetNullableFormValueType(member);
									getterExpr = $"/* member-converter-nullable-form */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullableForm<{valueType}>({converterRef}, m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), null)";
								}
								else if (member.IsRequired)
								{
									getterExpr = $"/* member-converter-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired({converterRef}, m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), null, null, {CSharpCodeBuilder.Constant(member.MemberName)})";
								}
								else if (member.Type.NullableOfType is not null)
								{
									getterExpr = $"/* member-converter-nullable */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullable({converterRef}, m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), null)";
								}
								else
								{
									getterExpr = $"/* member-converter */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack({converterRef}, m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), {GetForgivingDefaultLiteral(member)}, null)!";
								}
							}
							else if (HasLocalProxy(member.Type, out var target))
							{
								getterExpr = $"/* local-deserializer */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
								proxyType = GetLocalReadOnlyProxyRef(target);
							}
							else if (member.Type.IsStringLike() || member.Type.IsBooleanLike() || member.Type.IsNumberLike() || member.Type.IsDateLike())
							{
								//use default getter
								getterExpr = null;
							}
							else if (member.Type.JsonType() is not JsonPrimitiveType.None)
							{
								getterExpr = member.Type.JsonType() switch
								{
									JsonPrimitiveType.Object => $"/* direct-json-object */ m_value[{this.GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue().{(member.IsNullableRefType() ? "AsObjectOrDefault" : member.IsRequired ? "AsObject" : "AsObjectOrEmpty")}()",
									JsonPrimitiveType.Array => $"/* direct-json-array */ m_value[{this.GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue().{(member.IsNullableRefType() ? "AsArrayOrDefault" : member.IsRequired ? "AsArray" : "AsArrayOrEmpty")}()",
									//TODO: JsonString, JsonNumber, ... (are they really used?)
									_ => $"/* direct-json-value */ {GetJsonValueExpr(member, $"m_value[{this.GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue()")}"
								};
							}
							else if (member.Type.IsJsonDeserializable())
							{
								getterExpr = member.IsRequired
									? $"/* json-deserializable-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequiredJsonDeserializable<{member.Type.FullyQualifiedName}>(m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), null, null, {CSharpCodeBuilder.Constant(member.MemberName)})"
									: $"/* json-deserializable */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackJsonDeserializable<{member.Type.FullyQualifiedName}>(m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), {GetForgivingDefaultLiteral(member)}, null)"; //TODO: default value!
							}
							else if (member.Type.IsNullableOfT(out var underlyingType) && underlyingType.IsJsonDeserializable())
							{
								getterExpr = $"/* nullable-json-deserializable */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullableJsonDeserializable<{underlyingType.FullyQualifiedName}>(m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), {GetForgivingDefaultLiteral(member)}, null)"; //TODO: default value!
							}
							else if (member.Type.IsDictionary(out var keyType, out var valueType))
							{
								if (keyType.IsString())
								{
									if (HasLocalItemProxy(valueType, out target))
									{
										getterExpr = $"/* string-dict-local */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
										proxyType = $"{KnownTypeSymbols.JsonReadOnlyProxyDictionaryFullName}<{valueType.FullyQualifiedName}, {GetLocalReadOnlyProxyRef(target)}>";
									}
									else
									{
										getterExpr = $"/* string-dict-fallback */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}]{GetItemConverterArgument(member, valueType)})";
										proxyType = $"{KnownTypeSymbols.JsonReadOnlyProxyDictionaryFullName}<{valueType.FullyQualifiedName}>";
									}
								}
								else if (keyType.IsInt32())
								{
									if (HasLocalItemProxy(valueType, out target))
									{
										getterExpr = $"/* int-dict-local */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
										proxyType = $"{KnownTypeSymbols.JsonReadOnlyProxyInt32DictionaryFullName}<{valueType.FullyQualifiedName}, {GetLocalReadOnlyProxyRef(target)}>";
									}
									else if (valueType.IsArray(out var elemType) && HasLocalItemProxy(elemType, out target))
									{
										getterExpr = $"/* int-dict-local-array */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
										proxyType = $"{KnownTypeSymbols.JsonReadOnlyProxyInt32DictionaryOfArrayFullName}<{elemType.FullyQualifiedName}, {GetLocalReadOnlyProxyRef(target)}>";
									}
									else
									{
										getterExpr = $"/* int-dict-fallback */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}]{GetItemConverterArgument(member, valueType)})";
										proxyType = $"{KnownTypeSymbols.JsonReadOnlyProxyInt32DictionaryFullName}<{valueType.FullyQualifiedName}>";
									}
								}
							}
							else if (!IsReadOnlyDictionary(member.Type) && !IsNotWrittenAsArray(member.Type) && member.Type.IsEnumerable(out var elemType))
							{
								if (HasLocalItemProxy(elemType, out target))
								{
									getterExpr = $"/* enumerable-local */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
									proxyType = $"{KnownTypeSymbols.JsonReadOnlyProxyArrayFullName}<{elemType.FullyQualifiedName}, {GetLocalReadOnlyProxyRef(target)}>";
								}
								else
								{
									getterExpr = $"/* enumerable-fallback */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}]{GetItemConverterArgument(member, elemType)})";
									proxyType = $"{KnownTypeSymbols.JsonReadOnlyProxyArrayFullName}<{elemType.FullyQualifiedName}>";
								}
							}

							if (getterExpr == null && TryGetCollectionConverterRef(member, out var collectionConverterRef, allShapes: true))
							{
								getterExpr = member.Type.NullableOfType is not null
									? $"/* collection-converter-nullable */ JsonConverter.{collectionConverterRef}.Unpack(m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), null)"
									: member.IsRequired
									? $"/* collection-converter-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired(JsonConverter.{collectionConverterRef}, m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), null, null, {CSharpCodeBuilder.Constant(member.MemberName)})!"
									: $"/* collection-converter */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack(JsonConverter.{collectionConverterRef}, m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue(), {GetForgivingDefaultLiteral(member)}, null)!";
							}

							if (getterExpr == null)
							{
								if (member.IsNullableRefType())
								{
									getterExpr = $"/* ref-nullable */ m_value.Get<{member.Type.FullyQualifiedNameAnnotated}>({GetTargetPropertyNameRef(typeDef, member)}, {GetForgivingDefaultLiteral(member)})";
								}
								else if (member.IsRequired)
								{
									getterExpr = $"/* required */ m_value.Get<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)})";
								}
								else if (member.Type.IsValueType() && !member.Type.IsNullableOfT())
								{ // TODO: BUGBUG: it is the same as the next statement?
									getterExpr = $"/* vt-not-null */ m_value.Get<{member.Type.FullyQualifiedNameAnnotated}>({GetTargetPropertyNameRef(typeDef, member)}, {GetForgivingDefaultLiteral(member)})";
								}
								else
								{
									getterExpr = $"/* else */ m_value.Get<{member.Type.FullyQualifiedNameAnnotated}>({GetTargetPropertyNameRef(typeDef, member)}, {GetForgivingDefaultLiteral(member)})";
								}
							}

							sb.InheritDoc(CSharpCodeBuilder.EscapeCref(typeFullName, member.MemberName));
							if (proxyType == member.Type.FullyQualifiedNameAnnotated) getterExpr = WithDefaultWhenNull(declared, getterExpr, $"m_value[{GetTargetPropertyNameRef(typeDef, member)}].ToJsonValue()");
							sb.AppendLine($"public {proxyType} {member.MemberName} => {getterExpr};");
							sb.NewLine();

							// for required member, we also generate a HasXYZ() method that will allow the caller to check if the field is valid (before calling the property that would throw if this is not the case)
							if (member.IsRequired)
							{
								sb.XmlComment($"<summary>Tests if the object has a valid value for the <see cref=\"{member.MemberName}\"/> property.</summary>");
								sb.AppendLine($"public bool Has{member.MemberName}() => m_value.ContainsKey({GetTargetPropertyNameRef(typeDef, member)});");
								sb.NewLine();
							}
						}

						sb.EndRegion();
						sb.NewLine();

						#endregion
					}
				);

				#endregion

				#region Writable Proxy...

				//note: we cannot generate a readonly struct, otherwise the following would not be allowed
				//  obj.Foo = 123; // this can work
				//	obj.Bar.Bar = 123; // this fails to compile because "obj.Bar" is not a valid 'this' for the Baz setter

				// IJsonWritableProxy<T>
				sb.XmlComment($"<summary>Wraps a <see cref=\"{KnownTypeSymbols.JsonObjectFullName}\"/> into a writable type-safe view that emulates the type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<seealso cref=\"{KnownTypeSymbols.IJsonWritableProxyFullName}{{T}}\"/>");
				sb.Record(
					"public sealed",
					"Writable",
					[
						KnownTypeSymbols.JsonWritableProxyObjectBaseFullName,
						writableProxyInterfaceName
					],
					[],
					() =>
					{
						// ctor()
						sb.AppendLine($"public Writable({KnownTypeSymbols.MutableJsonValueFullName} value) : base(value)");
						sb.EnterBlock();
						sb.LeaveBlock();
						sb.NewLine();

						#region Methods...

						sb.BeginRegion("Public Methods...");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {writableProxyTypeName} Create({KnownTypeSymbols.MutableJsonValueFullName} value, {jsonConverterInterfaceName}? converter = null) => new(value);");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {writableProxyTypeName} Create({KnownTypeSymbols.JsonValueFullName} value) => new({KnownTypeSymbols.MutableJsonValueFullName}.Untracked(value));");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {writableProxyTypeName} Create({KnownTypeSymbols.IMutableJsonContextFullName} ctx, {KnownTypeSymbols.JsonValueFullName} value) => new({KnownTypeSymbols.MutableJsonValueFullName}.Tracked(ctx, value));");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {writableProxyTypeName} Create({typeDef.Type.FullyQualifiedNameAnnotated} value, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = null, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = null) => new({KnownTypeSymbols.MutableJsonValueFullName}.Untracked({GetLocalSerializerRef(typeDef)}.Pack(value, settings.AsMutable(), resolver)));");
						sb.NewLine();

						// static Create()
						sb.InheritDoc();
						sb.AppendLine($"public static {writableProxyTypeName} Create({KnownTypeSymbols.IMutableJsonContextFullName} ctx, {typeDef.Type.FullyQualifiedNameAnnotated} value, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = null, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = null) => new({KnownTypeSymbols.MutableJsonValueFullName}.Tracked(ctx, {GetLocalSerializerRef(typeDef)}.Pack(value, settings.AsMutable(), resolver)));");
						sb.NewLine();

						// static Converter
						sb.InheritDoc();
						sb.AppendLine($"public static {jsonConverterInterfaceName} Converter => {GetLocalSerializerRef(typeDef)};");
						sb.NewLine();

						// TMutable FromValue(TValue)
						sb.XmlComment($"<summary>Pack an instance of <see cref=\"{typeCref}\"/> into a mutable JSON proxy</summary>");
						sb.AppendLine($"public static {writableProxyTypeName} FromValue({typeDef.Type.FullyQualifiedName} value)");
						sb.EnterBlock();
						if (!typeDef.Type.IsValueType())
						{
							sb.AppendLine($"{ArgumentNullExceptionFullName}.ThrowIfNull(value);");
						}
						sb.AppendLine($"return new({KnownTypeSymbols.MutableJsonValueFullName}.Untracked({GetLocalSerializerRef(typeDef)}.Pack(value, {KnownTypeSymbols.CrystalJsonSettingsFullName}.Json)));");
						sb.LeaveBlock();
						sb.NewLine();

						// TMutable FromValue(TValue)
						sb.XmlComment($"<summary>Pack an instance of <see cref=\"{typeCref}\"/> into a mutable JSON proxy</summary>");
						sb.AppendLine($"public static {writableProxyTypeName} FromValue({KnownTypeSymbols.IMutableJsonContextFullName} ctx, {typeDef.Type.FullyQualifiedName} value)");
						sb.EnterBlock();
						if (!typeDef.Type.IsValueType())
						{
							sb.AppendLine($"{ArgumentNullExceptionFullName}.ThrowIfNull(value);");
						}
						sb.AppendLine($"return new({KnownTypeSymbols.MutableJsonValueFullName}.Tracked(ctx, {GetLocalSerializerRef(typeDef)}.Pack(value, {KnownTypeSymbols.CrystalJsonSettingsFullName}.Json)));");
						sb.LeaveBlock();
						sb.NewLine();

						// ToValue()
						sb.InheritDoc();
						sb.AppendLine($"public {typeDef.Type.FullyQualifiedName} ToValue() => {GetLocalSerializerRef(typeDef)}.Unpack(m_value.ToJsonValue());"); //TODO: resolver?
						sb.NewLine();

						// TReadOnly ToReadOnly()
						sb.InheritDoc();
						sb.AppendLine($"public {readOnlyProxyTypeName} ToReadOnly() => new({KnownTypeSymbols.ObservableJsonValueFullName}.Untracked(m_value.ToJsonValue().ToReadOnly()));");
						sb.NewLine();

						// Set(TReadOnly)
						sb.XmlComment("<summary>Replaces the value of this instance</summary>");
						sb.AppendLine($"public void Set({readOnlyProxyTypeName} value) => m_value.Set(value.ToJsonValue());");
						sb.NewLine();

						// Set(TWritable)
						sb.XmlComment("<summary>Replaces the value of this instance</summary>");
						sb.AppendLine($"public void Set({writableProxyTypeName} value) => m_value.Set(value.ToJsonValue());");
						sb.NewLine();

						// Set(T)
						sb.XmlComment("<summary>Replaces the value of this instance</summary>");
						sb.AppendLine($"public void Set({typeDef.Type.FullyQualifiedName} instance) => m_value.Set({GetLocalSerializerRef(typeDef)}.Pack(instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}.Json));");
						sb.NewLine();

						// GetHashCode()
						sb.InheritDoc();
						sb.AppendLine($"[{DoesNotReturnAttributeFullName}]");
						sb.AppendLine($"public override int GetHashCode() => throw new {NotSupportedExceptionFullName}();");
						sb.NewLine();

						// Equals(TWritable)
						sb.InheritDoc();
						sb.AppendLine($"public bool Equals({writableProxyTypeName}? value) => m_value.Equals(value?.m_value);");
						sb.NewLine();

						// ToString()
						sb.InheritDoc();
						sb.AppendLine($"public override string ToString() => \"({typeName}) \" + m_value.ToString();");
						sb.NewLine();

						sb.EndRegion();
						sb.NewLine();

						#endregion

						#region Members

						sb.BeginRegion("Public Members...");
						sb.NewLine();
						foreach (var declared in typeDef.Members)
						{
							var member = ForReading(declared);
							var defaultValue = GetForgivingDefaultLiteral(member);

							string proxyType = member.Type.FullyQualifiedNameAnnotated;
							string? setterExpr = null;
							string? getterExpr = null;
							string? attributeExpr = null;

							if (member.CustomConverterType != null)
							{ // a custom converter takes over the member's format form; the proxy must encode and decode through it
								var converterRef = $"JsonConverter.{GetMemberConverterRef(member)}";
								if (!member.CustomConverterHasDeserializer)
								{ // asymmetric converter without the deserializing facet: an absent value binds to the default, anything else throws
									getterExpr = $"/* member-converter (missing deserializer facet) */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingDeserializerFacet<{member.Type.FullyQualifiedNameAnnotated}>(m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), typeof({member.CustomConverterType}), {defaultValue})!";
								}
								else if (member.CustomConverterIsNullableForm)
								{ // converter declared for the T? form itself: it owns every present value, the pipeline still owns null/missing
									var valueType = GetNullableFormValueType(member);
									getterExpr = $"/* member-converter-nullable-form */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullableForm<{valueType}>({converterRef}, m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), null)";
								}
								else if (member.IsRequired)
								{
									getterExpr = $"/* member-converter-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired({converterRef}, m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), null, null, {CSharpCodeBuilder.Constant(member.MemberName)})";
								}
								else if (member.Type.NullableOfType is not null)
								{
									getterExpr = $"/* member-converter-nullable */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullable({converterRef}, m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), null)";
								}
								else
								{
									getterExpr = $"/* member-converter */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack({converterRef}, m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), {defaultValue}, null)!";
								}
								if (!member.CustomConverterHasPacker)
								{ // asymmetric converter without the packing facet: any attempt to set the member throws
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, {KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingPackerFacet(typeof({member.CustomConverterType}), typeof({(member.Type.NullableOfType ?? member.Type).FullyQualifiedName})))";
								}
								else if (member.Type.IsValueType() && member.Type.NullableOfType is null)
								{
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, {converterRef}.Pack(value, null, null))";
								}
								else
								{
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value is {{ }} v{member.MemberName} ? {converterRef}.Pack(v{member.MemberName}, null, null) : {KnownTypeSymbols.JsonNullFullName}.Null)";
								}
							}
							else if (HasLocalProxy(member.Type, out var target))
							{
								proxyType = GetLocalWritableProxyRef(target);
								getterExpr = $"/* proxy */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
								setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value.ToJsonValue())";
							}
							else if (member.Type.IsStringLike() || member.Type.IsBooleanLike() || member.Type.IsNumberLike() || member.Type.IsDateLike())
							{
								if (member.Type.IsString())
								{
									if (member.IsRequired)
									{
										attributeExpr = $"[{DisallowNullAttributeFullName}]";
										if (!proxyType.EndsWith("?")) proxyType += "?";
									}
									// ToStringOrDefault has no [NotNullIfNotNull], so the flow-state must be forgiven to match the declared member type
									getterExpr ??= $"/* fast-string */ m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToStringOrDefault({defaultValue})!";
								}
								else if (member.IsNullableRefType())
								{
									getterExpr ??= $"/* fast-ref-nullable */ m_value.Get<{member.Type.FullyQualifiedName}?>({GetTargetPropertyNameRef(typeDef, member)}, {defaultValue})";
								}
								else if (member.IsRequired)
								{
									if (!member.IsNotNull)
									{
										attributeExpr = $"[{DisallowNullAttributeFullName}]";
										if (!proxyType.EndsWith("?")) proxyType += "?";
									}
									getterExpr ??= member.Type.SpecialType switch
									{
										SpecialType.System_Char => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToChar({defaultValue})",
										SpecialType.System_Boolean => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToBoolean({defaultValue})",
										SpecialType.System_Int32 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToInt32({defaultValue})",
										SpecialType.System_UInt32 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToUInt32({defaultValue})",
										SpecialType.System_Int64 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToInt64({defaultValue})",
										SpecialType.System_UInt64 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToUInt64({defaultValue})",
										SpecialType.System_Single => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToSingle({defaultValue})",
										SpecialType.System_Double => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDouble({defaultValue})",
										SpecialType.System_Decimal => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDecimal({defaultValue})",
										SpecialType.System_DateTime => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDateTime({defaultValue})",
										_ => $"m_value.Get<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)}, {defaultValue})"
									};
									getterExpr = "/* required */ " + getterExpr;
								}
								else if (member.Type.IsValueType() && !member.Type.IsNullableOfT())
								{
									getterExpr ??= member.Type.SpecialType switch
									{
										SpecialType.System_Boolean => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToBoolean({defaultValue})",
										SpecialType.System_Char => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToChar({defaultValue})",
										SpecialType.System_Int32 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToInt32({defaultValue})",
										SpecialType.System_UInt32 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToUInt32({defaultValue})",
										SpecialType.System_Int64 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToInt64({defaultValue})",
										SpecialType.System_UInt64 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToUInt64({defaultValue})",
										SpecialType.System_Single => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToSingle({defaultValue})",
										SpecialType.System_Double => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDouble({defaultValue})",
										SpecialType.System_Decimal => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDecimal({defaultValue})",
										SpecialType.System_DateTime => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDateTime({defaultValue})",
										_ => $"m_value.Get<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)}, {defaultValue})"
									};
									getterExpr = "/* value-type */ " + getterExpr;
								}
								else if (member.Type.IsNullableOfT())
								{
									getterExpr ??= member.Type.SpecialType switch
									{
										SpecialType.System_Boolean => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToBooleanOrDefault({defaultValue})",
										SpecialType.System_Char => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToCharOrDefault({defaultValue})",
										SpecialType.System_Int32 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToInt32OrDefault({defaultValue})",
										SpecialType.System_UInt32 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToUInt32OrDefault({defaultValue})",
										SpecialType.System_Int64 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToInt64OrDefault({defaultValue})",
										SpecialType.System_UInt64 => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToUInt64OrDefault({defaultValue})",
										SpecialType.System_Single => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToSingleOrDefault({defaultValue})",
										SpecialType.System_Double => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDoubleOrDefault({defaultValue})",
										SpecialType.System_Decimal => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDecimalOrDefault({defaultValue})",
										SpecialType.System_DateTime => $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}).ToDateTimeOrDefault({defaultValue})",
										_ => $"m_value.Get<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)}, {defaultValue})"
									};
									getterExpr = "/* vt-nullable */ " + getterExpr;
								}
								else
								{
									getterExpr ??= $"/* else */ m_value.Get<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)}, {defaultValue})";
								}

								if (member.Type.IsStringLike(allowNullables: true))
								{
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value)";
								}
								else if (member.Type.IsBooleanLike(allowNullables: true))
								{
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value)";
								}
								else if (member.Type.IsNumberLike(allowNullables: true))
								{
									if (member.NumberFormat is "String" && IsNumberFormatCapable(member.Type.NullableOfType ?? member.Type))
									{ // [JsonProperty(NumberFormat = String)] forces the string form written by the proxy setter as well
										var packHelper = $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackNumberString";
										setterExpr = member.Type.NullableOfType is null
											? $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, {packHelper}(value))"
											: $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value is {{ }} v{member.MemberName} ? {packHelper}(v{member.MemberName}) : {KnownTypeSymbols.JsonNullFullName}.Null)";
									}
									else
									{
										setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value)";
									}
								}
								else if (member.Type.IsDateLike(allowNullables: true))
								{
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value)";
								}
							}
							else if (member.Type.JsonType() is not JsonPrimitiveType.None)
							{
								setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value?.ToJsonValue() ?? JsonNull.Null)";
								proxyType = KnownTypeSymbols.MutableJsonValueFullName;
								getterExpr = $"/* json */ m_value[{GetTargetPropertyNameRef(typeDef, member)}]";
							}
							else if (member.Type.IsDictionary(out var keyType, out var valueType))
							{
								if (keyType.IsString())
								{
									if (HasLocalItemProxy(valueType, out target))
									{
										proxyType = $"{KnownTypeSymbols.JsonWritableProxyDictionaryFullName}<{valueType.FullyQualifiedName}, {this.GetLocalWritableProxyRef(target)}>";
										getterExpr = $"/* dict-proxy */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
										setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value.ToJsonValue())";
									}
									else if (valueType.IsStringLike() || valueType.IsBooleanLike() || valueType.IsNumberLike() || valueType.IsDateLike())
									{
										proxyType = $"{KnownTypeSymbols.JsonWritableProxyDictionaryFullName}<{valueType.FullyQualifiedNameAnnotated}>";
										getterExpr = $"/* dict */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
										setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value.ToJsonValue())";
									}
									//TODO: other types?
								}
							}
							else if (!IsNotWrittenAsArray(member.Type) && member.Type.IsEnumerable(out var elemType))
							{
								if (HasLocalItemProxy(elemType, out target))
								{
									proxyType = $"{KnownTypeSymbols.JsonWritableProxyArrayFullName}<{elemType.FullyQualifiedName}, {this.GetLocalWritableProxyRef(target)}>";
									getterExpr = $"/* array-proxy */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value.ToJsonValue())";
								}
								else if (elemType.IsStringLike() || elemType.IsBooleanLike() || elemType.IsNumberLike() || elemType.IsDateLike())
								{
									proxyType = $"{KnownTypeSymbols.JsonWritableProxyArrayFullName}<{elemType.FullyQualifiedName}>";
									getterExpr = $"/* array */ new(m_value[{GetTargetPropertyNameRef(typeDef, member)}])";
									setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value.ToJsonValue())";
								}
								//TODO: other types?
							}

							if (getterExpr == null && setterExpr == null && TryGetCollectionConverterRef(member, out var collectionConverterRef, allShapes: true))
							{
								getterExpr = member.Type.NullableOfType is not null
									? $"/* collection-converter-nullable */ JsonConverter.{collectionConverterRef}.Unpack(m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), null)"
									: member.IsRequired
									? $"/* collection-converter-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired(JsonConverter.{collectionConverterRef}, m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), null, null, {CSharpCodeBuilder.Constant(member.MemberName)})!"
									: $"/* collection-converter */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack(JsonConverter.{collectionConverterRef}, m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)}), {defaultValue}, null)!";
								setterExpr = $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, JsonConverter.{collectionConverterRef}.Pack(value!, null, null))";
							}

							if (getterExpr == null)
							{
								if (member.IsNullableRefType())
								{
									getterExpr = $"/* fallback-ref-nullable */ m_value.Get<{member.Type.FullyQualifiedName}?>({GetTargetPropertyNameRef(typeDef, member)}, {defaultValue})";
								}
								else if (member.IsRequired)
								{
									getterExpr = $"/* fallback-required */ m_value.Get<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)})";
								}
								else
								{
									getterExpr = $"/* fallback-else */ m_value.Get<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)}, {defaultValue})";
								}
							}

							if (setterExpr == null && member.EnumFormat is "String" or "Number" && (member.Type.NullableOfType ?? member.Type).IsEnum())
							{ // [JsonProperty(EnumFormat = ...)] forces the output form written by the proxy setter as well
								var packHelper = $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackEnum{member.EnumFormat}";
								setterExpr = member.Type.NullableOfType is null
									? $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, {packHelper}(value))"
									: $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value is {{ }} v{member.MemberName} ? {packHelper}(v{member.MemberName}) : {KnownTypeSymbols.JsonNullFullName}.Null)";
							}

							if (setterExpr == null && member.NumberFormat is "String" && IsNumberFormatCapable(member.Type.NullableOfType ?? member.Type))
							{ // [JsonProperty(NumberFormat = String)] forces the string form written by the proxy setter as well
								var packHelper = $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackNumberString";
								setterExpr = member.Type.NullableOfType is null
									? $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, {packHelper}(value))"
									: $"m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, value is {{ }} v{member.MemberName} ? {packHelper}(v{member.MemberName}) : {KnownTypeSymbols.JsonNullFullName}.Null)";
							}

							if (setterExpr == null)
							{
								if (member.IsNullableRefType())
								{
									setterExpr ??= $"m_value.Set<{member.Type.FullyQualifiedName}?>({GetTargetPropertyNameRef(typeDef, member)}, value)";
								}
								else
								{
									setterExpr ??= $"m_value.Set<{member.Type.FullyQualifiedName}>({GetTargetPropertyNameRef(typeDef, member)}, value)";
								}
							}

							sb.InheritDoc(CSharpCodeBuilder.EscapeCref(typeDef.Type.FullyQualifiedName, member.MemberName));
							if (attributeExpr != null) sb.AppendLine(attributeExpr);
							sb.AppendLine($"public {proxyType} {member.MemberName}");
							sb.EnterBlock();
							if (proxyType == member.Type.FullyQualifiedNameAnnotated) getterExpr = WithDefaultWhenNull(declared, getterExpr, $"m_value.GetValue({GetTargetPropertyNameRef(typeDef, member)})");
							sb.AppendLine($"get => {getterExpr};");
							sb.AppendLine(HasZeroWrittenAsText(member)
								? $"set {{ if ({KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackZeroValue(value) is {{ }} zero) m_value.Set({GetTargetPropertyNameRef(typeDef, member)}, zero); else {setterExpr}; }}"
								: $"set => {setterExpr};");
							sb.LeaveBlock();
							sb.NewLine();
						}

						sb.EndRegion();
						sb.NewLine();

						#endregion

					}
				);

				#endregion
			}

			private void WriteProxyStaticHelpers(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, string typeCref)
			{
				// Serialize(...)
				if (typeDef.Type.IsValueType())
				{
					sb.XmlComment($"<summary>Writes a JSON representation of a value of type <see cref=\"{typeCref}\" /> to the specified output</summary>");
					sb.AppendLine($"public static void Serialize({KnownTypeSymbols.CrystalJsonWriterFullName} writer, {typeDef.Type.FullyQualifiedName}? instance) => Default.Serialize(writer, instance);");
					sb.NewLine();
				}
				// a hook occupies the signature of the forwarder it replaces, so that one is the author's declaration and is not emitted
				if (!typeDef.HasSerializeHook)
				{
					sb.XmlComment($"<summary>Writes a JSON representation of a value of type <see cref=\"{typeCref}\" /> to the specified output</summary>");
					sb.AppendLine($"public static void Serialize({KnownTypeSymbols.CrystalJsonWriterFullName} writer, {typeDef.Type.FullyQualifiedName}{(typeDef.Type.IsValueType() ? "" : "?")} instance) => Default.Serialize(writer, instance);");
					sb.NewLine();
				}

				// ToJsonText(...)
				sb.XmlComment($"<summary>Serializes a value of type <see cref=\"{typeCref}\" /> into a string literal</summary>");
				sb.AppendLine($"public static string ToJsonText({typeDef.Type.FullyQualifiedNameAnnotated} instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => Default.ToJson(instance, {GetSettingsFallbackExpr("settings", compact: false)}, resolver);");
				sb.NewLine();

				// ToJsonBytes(...)
				sb.XmlComment($"<summary>Serializes a value of type <see cref=\"{typeCref}\" /> into a byte array</summary>");
				sb.AppendLine($"public static byte[] ToJsonBytes({typeDef.Type.FullyQualifiedNameAnnotated} instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => {KnownTypeSymbols.CrystalJsonFullName}.ToBytes(instance, Default, {GetSettingsFallbackExpr("settings", compact: true)}, resolver);");
				sb.NewLine();

				// ToJsonSlice(...)
				sb.XmlComment($"<summary>Serializes a value of type <see cref=\"{typeCref}\" /> into a <see cref=\"{KnownTypeSymbols.SliceFullName}\"/></summary>");
				sb.AppendLine($"public static {KnownTypeSymbols.SliceFullName} ToJsonSlice({typeDef.Type.FullyQualifiedNameAnnotated} instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => {KnownTypeSymbols.CrystalJsonFullName}.ToSlice(instance, Default, {GetSettingsFallbackExpr("settings", compact: true)}, resolver);");
				sb.NewLine();

				// ToJsonSlice(...)
				sb.XmlComment($"<summary>Serializes a value of type <see cref=\"{typeCref}\" /> into a <see cref=\"{KnownTypeSymbols.SliceFullName}\"/>, using the specified <see cref=\"{KnownTypeSymbols.ArrayPoolFullName}{{T}}\"/></summary>");
				sb.AppendLine($"public static {KnownTypeSymbols.SliceOwnerFullName} ToJsonSlice({typeDef.Type.FullyQualifiedNameAnnotated} instance, {KnownTypeSymbols.ArrayPoolFullName}<byte>? pool, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => {KnownTypeSymbols.CrystalJsonFullName}.ToSlice(instance, Default, pool, {GetSettingsFallbackExpr("settings", compact: true)}, resolver);");
				sb.NewLine();

				// Deserialize(...)
				sb.AppendLine($"public static {typeDef.Type.FullyQualifiedName} Deserialize(string jsonText, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => Default.Deserialize(jsonText, settings, resolver);");
				sb.NewLine();

				// Pack(...)
				if (typeDef.Type.IsValueType())
				{
					sb.XmlComment($"<summary>Converts an instance of this type into the equivalent <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/></summary>");
					sb.AppendLine($"public static {KnownTypeSymbols.JsonValueFullName} Pack({typeDef.Type.FullyQualifiedName}? instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => Default.Pack(instance, settings, resolver);");
					sb.NewLine();
				}

				if (!typeDef.HasPackHook)
				{
					sb.XmlComment($"<summary>Converts an instance of this type into the equivalent <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/></summary>");
					sb.AppendLine($"public static {KnownTypeSymbols.JsonValueFullName} Pack({typeDef.Type.FullyQualifiedName}{(typeDef.Type.IsValueType() ? "" : "?")} instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => Default.Pack(instance, settings, resolver);");
					sb.NewLine();
				}

				// Unpack(...)
				if (!typeDef.HasUnpackHook)
				{
					sb.XmlComment($"<summary>Deserializes a JSON value into an instance of type <see cref=\"{typeCref}\" /></summary>");
					sb.AppendLine($"public static {typeDef.Type.FullyQualifiedNameAnnotated} Unpack({KnownTypeSymbols.JsonValueFullName} value, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default) => Default.Unpack(value, resolver);");
					sb.NewLine();
				}

				// everything below wraps the ReadOnly/Writable proxies, which neither the container nor this type always has
				if (!this.WritesProxiesFor(typeDef)) return;

				// ToReadOnly(JsonValue)
				sb.XmlComment($"<summary>Returns a read-only JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>The read-only view cannot modify the original JSON value but, unless <paramref name=\"value\"/> is itself read-only, any changes to the original will be reflected in the view.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(value);");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToMutable({KnownTypeSymbols.JsonValueFullName})\">If you need a writable view</seealso>");
				sb.AppendLine($"public static {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({KnownTypeSymbols.JsonValueFullName} value) => {GetLocalReadOnlyProxyRef(typeDef)}.Create({KnownTypeSymbols.ObservableJsonValueFullName}.Untracked(value), Default);");
				sb.NewLine();

				// ToReadOnly(IObservableJsonContext, JsonValue)
				sb.XmlComment($"<summary>Returns a read-only JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>The read-only view cannot modify the original JSON value but, unless <paramref name=\"value\"/> is itself read-only, any changes to the original will be reflected in the view.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(value);");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToMutable({KnownTypeSymbols.JsonValueFullName})\">If you need a writable view</seealso>");
				sb.AppendLine($"public static {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({KnownTypeSymbols.IObservableJsonContextFullName} ctx, {KnownTypeSymbols.JsonValueFullName} value) => {GetLocalReadOnlyProxyRef(typeDef)}.Create({KnownTypeSymbols.ObservableJsonValueFullName}.Tracked(ctx, value), Default);");
				sb.NewLine();

				// ToReadOnly(TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
					sb.XmlComment("// ...");
					sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(instance);");
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = /* ... */; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public static {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalReadOnlyProxyRef(typeDef)}.Create(instance);");
				sb.NewLine();

				// ToReadOnly(IObservableJsonContext, TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
					sb.XmlComment("// ...");
					sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(instance);");
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = /* ... */; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public static {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({KnownTypeSymbols.IObservableJsonContextFullName} ctx, {typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalReadOnlyProxyRef(typeDef)}.Create(ctx, instance);");
				sb.NewLine();

				// ToMutable(MutableJsonValue)
				sb.XmlComment($"<summary>Returns a writable JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalWritableProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>If <paramref name=\"value\"/> is read-only, a mutable copy will be created and used instead.</para>");
				sb.XmlComment($"<para>If <paramref name=\"value\"/> is mutable, then it will be modified in-place. You can call <see cref=\"{KnownTypeSymbols.JsonValueFullName}.ToMutable\"/> if you need to make a copy in all cases.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(json);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // change the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToReadOnly({KnownTypeSymbols.JsonValueFullName})\">If you need a read-only view</seealso>");
				sb.AppendLine($"public static {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.MutableJsonValueFullName} value) => {GetLocalWritableProxyRef(typeDef)}.Create(value, converter: Default);");
				sb.NewLine();

				// ToMutable(JsonValue)
				sb.XmlComment($"<summary>Returns a writable JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalWritableProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>If <paramref name=\"value\"/> is read-only, a mutable copy will be created and used instead.</para>");
				sb.XmlComment($"<para>If <paramref name=\"value\"/> is mutable, then it will be modified in-place. You can call <see cref=\"{KnownTypeSymbols.JsonValueFullName}.ToMutable\"/> if you need to make a copy in all cases.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(json);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // change the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToReadOnly({KnownTypeSymbols.JsonValueFullName})\">If you need a read-only view</seealso>");
				sb.AppendLine($"public static {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.JsonValueFullName} value) => {GetLocalWritableProxyRef(typeDef)}.Create({KnownTypeSymbols.MutableJsonValueFullName}.Untracked(value), converter: Default);");
				sb.NewLine();

				// ToMutable(IMutableJsonContext, JsonValue)
				sb.XmlComment($"<summary>Returns a writable JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalWritableProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>If <paramref name=\"value\"/> is read-only, a mutable copy will be created and used instead.</para>");
				sb.XmlComment($"<para>If <paramref name=\"value\"/> is mutable, then it will be modified in-place. You can call <see cref=\"{KnownTypeSymbols.JsonValueFullName}.ToMutable\"/> if you need to make a copy in all cases.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(json);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // change the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToReadOnly({KnownTypeSymbols.JsonValueFullName})\">If you need a read-only view</seealso>");
				sb.AppendLine($"public static {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.IMutableJsonContextFullName} ctx, {KnownTypeSymbols.JsonValueFullName} value) => {GetLocalWritableProxyRef(typeDef)}.Create({KnownTypeSymbols.MutableJsonValueFullName}.Tracked(ctx, value), converter: Default);");
				sb.NewLine();

				// ToMutable(TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(instance);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue;");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public static {GetLocalWritableProxyRef(typeDef)} ToMutable({typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalWritableProxyRef(typeDef)}.Create(instance);");
				sb.NewLine();

				// ToMutable(IMutableJsonContext, TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(instance);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue;");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public static {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.IMutableJsonContextFullName} ctx, {typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalWritableProxyRef(typeDef)}.Create(ctx, instance);");
				sb.NewLine();

			}

			private void WriteProxyInstanceHelpers(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, string typeCref)
			{

				// TryMapMemberToPropertyName()
				sb.InheritDoc();
				sb.AppendLine($"public bool TryMapMemberToPropertyName(string memberName, [{MaybeNullWhenAttributeFullName}(false)] out string propertyName)");
				sb.EnterBlock();
				sb.AppendLine("propertyName = memberName switch");
				sb.EnterBlock();
				foreach (var member in typeDef.Members)
				{
					sb.AppendLine($"{GetMemberNameExpr(typeDef, member)} => {GetLocalPropertyNameRef(member)},");
				}

				sb.AppendLine("_ => null,");
				sb.LeaveBlock(suffix: ';');
				sb.AppendLine("return propertyName != null;");
				sb.LeaveBlock();
				sb.NewLine();

				// TryMapMemberToPropertyName()
				sb.InheritDoc();
				sb.AppendLine($"public bool TryMapPropertyToMemberName(string propertyName, [{MaybeNullWhenAttributeFullName}(false)] out string memberName)");
				sb.EnterBlock();
				sb.AppendLine("memberName = propertyName switch");
				sb.EnterBlock();
				foreach (var member in typeDef.Members)
				{
					sb.AppendLine($"{GetLocalPropertyNameRef(member)} => {GetMemberNameExpr(typeDef, member)},");
				}

				sb.AppendLine("_ => null,");
				sb.LeaveBlock(suffix: ';');
				sb.AppendLine("return memberName != null;");
				sb.LeaveBlock();
				sb.NewLine();

				// everything below wraps the ReadOnly/Writable proxies, which neither the container nor this type always has
				if (!this.WritesProxiesFor(typeDef)) return;

				// ToReadOnly(JsonValue)
				sb.XmlComment($"<summary>Returns a read-only JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>The read-only view cannot modify the original JSON value but, unless <paramref name=\"value\"/> is itself read-only, any changes to the original will be reflected in the view.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(json);");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToMutable({KnownTypeSymbols.JsonValueFullName})\">If you need a writable view</seealso>");
				sb.AppendLine($"public {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({KnownTypeSymbols.JsonValueFullName} value) => {GetLocalReadOnlyProxyRef(typeDef)}.Create({KnownTypeSymbols.ObservableJsonValueFullName}.Untracked(value), Default);");
				sb.NewLine();

				// ToReadOnly(IObservableJsonContext, JsonValue)
				sb.XmlComment($"<summary>Returns a read-only JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>The read-only view cannot modify the original JSON value but, unless <paramref name=\"value\"/> is itself read-only, any changes to the original will be reflected in the view.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(json);");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToMutable({KnownTypeSymbols.JsonValueFullName})\">If you need a writable view</seealso>");
				sb.AppendLine($"public {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({KnownTypeSymbols.IObservableJsonContextFullName} ctx, {KnownTypeSymbols.JsonValueFullName} value) => {GetLocalReadOnlyProxyRef(typeDef)}.Create({KnownTypeSymbols.ObservableJsonValueFullName}.Tracked(ctx, value), this);");
				sb.NewLine();

				// ToReadOnly(TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
					sb.XmlComment("// ...");
					sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(instance);");
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = /* ... */; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalReadOnlyProxyRef(typeDef)}.Create(instance);");
				sb.NewLine();

				// ToReadOnly(IObservableJsonContext, TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as getter-only properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				if (typeDef.Members.Count > 0)
				{ // the example names a real member, and a type can legitimately have none (every member excluded by its contract)
					sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
					sb.XmlComment("// ...");
					sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToReadOnly(instance);");
					sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
					sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = /* ... */; // ERROR: will not compile (there is no setter defined for this member)");
				}
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public {GetLocalReadOnlyProxyRef(typeDef)} ToReadOnly({KnownTypeSymbols.IObservableJsonContextFullName} ctx, {typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalReadOnlyProxyRef(typeDef)}.Create(ctx, instance);");
				sb.NewLine();

				// ToMutable(MutableJsonValue)
				sb.XmlComment($"<summary>Returns a writable JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalWritableProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>If <paramref name=\"value\"/> is read-only, a mutable copy will be created and used instead.</para>");
				sb.XmlComment($"<para>If <paramref name=\"value\"/> is mutable, then it will be modified in-place. You can call <see cref=\"{KnownTypeSymbols.JsonValueFullName}.ToMutable\"/> if you need to make a copy in all cases.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(json);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // changes the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToReadOnly({KnownTypeSymbols.JsonValueFullName})\">If you need a read-only view</seealso>");
				sb.AppendLine($"public {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.MutableJsonValueFullName} value) => {GetLocalWritableProxyRef(typeDef)}.Create(value, converter: this);");
				sb.NewLine();

				// ToMutable(JsonValue)
				sb.XmlComment($"<summary>Returns a writable JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalWritableProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>If <paramref name=\"value\"/> is read-only, a mutable copy will be created and used instead.</para>");
				sb.XmlComment($"<para>If <paramref name=\"value\"/> is mutable, then it will be modified in-place. You can call <see cref=\"{KnownTypeSymbols.JsonValueFullName}.ToMutable\"/> if you need to make a copy in all cases.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(json);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // changes the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToReadOnly({KnownTypeSymbols.JsonValueFullName})\">If you need a read-only view</seealso>");
				sb.AppendLine($"public {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.JsonValueFullName} value) => {GetLocalWritableProxyRef(typeDef)}.Create({KnownTypeSymbols.MutableJsonValueFullName}.Untracked(value), converter: this);");
				sb.NewLine();

				// ToMutable(IMutableJsonContext, JsonValue)
				sb.XmlComment($"<summary>Returns a writable JSON Proxy that wraps a <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/> into a type-safe emulation of type <see cref=\"{typeCref}\"/></summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalWritableProxyRef(typeDef)}\"/> that wraps <paramref name=\"value\"/> and exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>If <paramref name=\"value\"/> is read-only, a mutable copy will be created and used instead.</para>");
				sb.XmlComment($"<para>If <paramref name=\"value\"/> is mutable, then it will be modified in-place. You can call <see cref=\"{KnownTypeSymbols.JsonValueFullName}.ToMutable\"/> if you need to make a copy in all cases.</para>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var json = {KnownTypeSymbols.JsonValueFullName}.Parse(/* JSON text */);");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(json);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)}; // returns the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field exposed as <see cref=\"{GetSampleMemberType(typeDef)}\"/>");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue; // changes the value of the {CSharpCodeBuilder.Constant(GetSampleMemberOutputName(typeDef))} field");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.XmlComment($"<seealso cref=\"ToReadOnly({KnownTypeSymbols.JsonValueFullName})\">If you need a read-only view</seealso>");
				sb.AppendLine($"public {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.IMutableJsonContextFullName} ctx, {KnownTypeSymbols.JsonValueFullName} value) => {GetLocalWritableProxyRef(typeDef)}.Create({KnownTypeSymbols.MutableJsonValueFullName}.Tracked(ctx, value), converter: this);");
				sb.NewLine();

				// ToMutable(TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>\r\n");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(instance);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue;");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public {GetLocalWritableProxyRef(typeDef)} ToMutable({typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalWritableProxyRef(typeDef)}.Create(instance);");
				sb.NewLine();

				// ToMutable(IMutableJsonContext, TValue)
				sb.XmlComment($"<summary>Converts an instance of type <see cref=\"{typeCref}\"/> into a read-only type-safe JSON Proxy.</summary>");
				sb.XmlComment($"<returns>An instance of <see cref=\"{GetLocalReadOnlyProxyRef(typeDef)}\"/> that exposes all the original members of <see cref=\"{typeCref}\"/> as writable properties.</returns>\r\n");
				sb.XmlComment("<remarks>");
				sb.XmlComment("<para>How to use:<code>");
				sb.XmlComment($"var instance = new {typeDef.Name}() {{ {GetSampleMemberName(typeDef)} = ..., ... }};");
				sb.XmlComment("// ...");
				sb.XmlComment($"var proxy = {GetSerializerName(typeDef.Type)}.ToMutable(instance);");
				sb.XmlComment($"var value = proxy.{GetSampleMemberName(typeDef)};");
				sb.XmlComment($"proxy.{GetSampleMemberName(typeDef)} = newValue;");
				sb.XmlComment("</code></para>");
				sb.XmlComment("</remarks>");
				sb.AppendLine($"public {GetLocalWritableProxyRef(typeDef)} ToMutable({KnownTypeSymbols.IMutableJsonContextFullName} ctx, {typeDef.Type.FullyQualifiedNameAnnotated} instance) => {GetLocalWritableProxyRef(typeDef)}.Create(ctx, instance);");
				sb.NewLine();
			}

			private void WriteTypeDefinitionHelpers(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				// GetTypeDefinition()
				sb.XmlComment("<summary>Returns the definition for this type</summary>");
				sb.AppendLine($"public {KnownTypeSymbols.CrystalJsonTypeDefinitionFullName} GetDefinition() => m_typeDefinition ??= CreateDefinition();");
				sb.NewLine();
				sb.AppendLine($"private {KnownTypeSymbols.CrystalJsonTypeDefinitionFullName}? m_typeDefinition;");
				sb.NewLine();
				sb.XmlComment("<summary>Returns the definition for this type</summary>");
				sb.AppendLine($"private static {KnownTypeSymbols.CrystalJsonTypeDefinitionFullName} CreateDefinition()");
				sb.EnterBlock();

				sb.BeginRegion("Members...");
				// spelled as an explicit array creation rather than a collection expression: the emitted code must also
				// compile in a consumer sitting on the generator's language floor (C# 9), and both forms produce the same array
				sb.AppendLine($"{KnownTypeSymbols.CrystalJsonMemberDefinitionFullName}[] members = new {KnownTypeSymbols.CrystalJsonMemberDefinitionFullName}[]");
				sb.EnterBlock("members");
				List<string> flags = [ ];
				foreach (var member in typeDef.Members)
				{
					// construct the member's flags
					flags.Clear();
					flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".SourceGenerated");
					if (member.IsNotNull) flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".NotNull");
					if (member.HasNonZeroDefault) flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".NonZeroDefault");
					if (member.IsReadOnly) flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".ReadOnly");
					if (member.IsInitOnly) flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".InitOnly");
					if (member.IsRequired) flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".Required");
					if (member.IsKey) flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".Key");
					if (member.IsRequiredPresence) flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".RequiredPresence");
					switch (member.IgnoreCondition)
					{
						case "Never": flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".AlwaysEmit"); break;
						case "WhenWritingNull": flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".OmitNullValues"); break;
						case "WhenWritingDefault": flags.Add(KnownTypeSymbols.CrystalJsonMemberFlagsFullName + ".OmitDefaultValues"); break;
					}

					sb.AppendLine("new()");
					sb.EnterBlock(comment: member.MemberName);
					sb.AppendLine($"Type = typeof({member.Type.FullyQualifiedName}),");
					sb.AppendLine($"Flags = {string.Join(" | ", flags)},");
					sb.AppendLine($"Name = {GetLocalPropertyNameRef(member)},");
					sb.AppendLine($"OriginalName = {GetMemberNameExpr(typeDef, member)},");
					sb.AppendLine($"EncodedName = {GetPropertyEncodedNameRef(member)},");
					if (member.Type.NullableOfType != null) sb.AppendLine($"NullableOfType = typeof({member.Type.NullableOfType.FullyQualifiedName}),");
					if (member.DefaultLiteral is "default")
					{
						sb.AppendLine($"DefaultValue = default({member.Type.FullyQualifiedNameAnnotated}),");
					}
					else
					{
						sb.AppendLine($"DefaultValue = {GetForgivingDefaultLiteral(member)},");
					}
					if (member.EnumFormat is not null || member.NumberFormat is not null)
					{ // the runtime serializer reads the format of the member from the attribute
						var formats = new List<string>();
						if (member.EnumFormat is not null) formats.Add($"EnumFormat = global::SnowBank.Data.Json.JsonEnumFormat.{member.EnumFormat}");
						if (member.NumberFormat is not null) formats.Add($"NumberFormat = global::SnowBank.Data.Json.JsonNumberFormat.{member.NumberFormat}");
						sb.AppendLine($"Attributes = new global::{KnownTypeSymbols.JsonPropertyAttributeFullName}() {{ {string.Join(", ", formats)} }},");
					}
					string typedInstance = $"(({typeDef.Type.FullyQualifiedName}) instance)";
					// a cast copies a boxed struct, and the setter must change the instance itself
					string unboxedInstance = $"global::System.Runtime.CompilerServices.Unsafe.Unbox<{typeDef.Type.FullyQualifiedName}>(instance)";
					if (!member.NeedsGetterThunk)
					{
						sb.AppendLine($"Getter = (instance) => {typedInstance}.{member.MemberName},");
					}
					else if (!typeDef.Type.IsValueType())
					{
						sb.AppendLine($"Getter = (instance) => __get_{member.MemberName}({typedInstance}),");
					}
					else
					{ // the thunk takes the struct by ref
						sb.AppendLine($"Getter = (instance) => {{ var typed = ({typeDef.Type.FullyQualifiedName}) instance; return __get_{member.MemberName}(ref typed); }},");
					}
					if (!member.IsReadOnly && !member.IsInitOnly)
					{
						// the value expression per shape (shared by the direct assignment and the thunk call)
						string valueExpr;
						string tag;
						if (member.Type.IsValueType())
						{ // struct that _could_ be null
							valueExpr = $"(value is not null ? ({member.Type.FullyQualifiedName}) value : {GetForgivingDefaultLiteral(ForReading(member))})!"; // the name of the type omits the annotations of its type arguments
							tag = "value-type";
						}
						else if (member.HasNonZeroDefault)
						{ // a ref type _could_ be null, but the setter does not allow it...
							valueExpr = $"(value is not null ? ({member.Type.FullyQualifiedName}) value : {GetForgivingDefaultLiteral(ForReading(member))})!"; // the name of the type omits the annotations of its type arguments
							tag = "has-default-value";
						}
						else if (member.IsNotNull && member.Type.IsString())
						{ // use string.Empty
							valueExpr = $"value is not null ? ({member.Type.FullyQualifiedName}) value : \"\"";
							tag = "not-null-string";
						}
						else if (member.IsNotNull && member.Type.IsEnumerable(out _))
						{ // not-null collection type without a default value, we will inject a default empty collection
							valueExpr = $"(value is not null ? ({member.Type.FullyQualifiedName}) value : {GetEmptyCollectionExpr(member.Type)})!";
							tag = "not-null-collection";
						}
						else
						{
							valueExpr = $"(({member.Type.FullyQualifiedNameAnnotated}) value!)!"; // the name of the type omits the annotations of its type arguments
							tag = "fallback";
						}
						if (!member.NeedsSetterThunk)
						{
							sb.AppendLine($"Setter = (instance, value) => {(typeDef.Type.IsValueType() ? unboxedInstance : typedInstance)}.{member.MemberName} = {valueExpr} /* {tag} */,");
						}
						else if (!typeDef.Type.IsValueType())
						{
							sb.AppendLine($"Setter = (instance, value) => __set_{member.MemberName}({typedInstance}, {valueExpr}) /* {tag} */,");
						}
						else
						{
							sb.AppendLine($"Setter = (instance, value) => __set_{member.MemberName}(ref {unboxedInstance}, {valueExpr}) /* {tag} */,");
						}
					}

					// the Visitor receives the member value (not the declaring instance): the reflection member-walk calls
					// member.Visitor(member.Getter(value), member.Type, ...), so this must serialize the member value typed as
					// the member type, and honor any member-level converter, to stay byte-identical to the typed Serialize path.
					// the boxed "instance" is object? (and could be null even for a non-nullable value type), so the cast target is
					// always the Nullable/annotated-nullable form; the `is {}` then unwraps Nullable<T> to its underlying, exactly
					// like the typed path's `getterExpr is {} v`, so a converter for T lifts over a T? member the same way.
					string memberCast = member.Type.IsValueType()
						? (member.Type.NullableOfType is null ? member.Type.FullyQualifiedName + "?" : member.Type.FullyQualifiedNameAnnotated)
						: member.Type.FullyQualifiedName + "?";
					if (member.CustomConverterType != null && member.CustomConverterHasPacker)
					{ // a member converter shapes the output: pack the value through it (parity with WriteMemberSerializerCore)
						sb.AppendLine($"Visitor = (instance, declaredType, runtimeType, writer) => ((({memberCast}) instance) is {{ }} __v ? {GetMemberConverterRef(member)}.Pack(__v, writer.Settings, writer.Resolver) : {KnownTypeSymbols.JsonNullFullName}.Null).JsonSerialize(writer),");
					}
					else
					{ // serialize the member value as the member type (resolver-aware, so nested generated types route through the chain)
						sb.AppendLine($"Visitor = (instance, declaredType, runtimeType, writer) => {KnownTypeSymbols.CrystalJsonVisitorFullName}.VisitValue<{memberCast}>(({memberCast}) instance, writer),");
					}

					if (IsLocallyGeneratedType(member.Type, out var target, out _))
					{
						sb.AppendLine($"Binder = (instance, type, resolver) => instance is not null ? {GetLocalSerializerRef(target)}.Unpack(instance, resolver) : {KnownTypeSymbols.JsonNullFullName}.Null,");
					}
					else if (member.Type.SpecialType == SpecialType.System_String)
					{
						sb.AppendLine("Binder = (instance, type, resolver) => instance?.ToStringOrDefault(),");
					}
					else if (member.Type.SpecialType == SpecialType.System_Boolean)
					{
						sb.AppendLine("Binder = (instance, type, resolver) => instance?.ToBooleanOrDefault(),");
					}
					else if (member.Type.SpecialType == SpecialType.System_Int32)
					{
						sb.AppendLine("Binder = (instance, type, resolver) => instance?.ToInt32OrDefault(),");
					}
					else if (member.Type.SpecialType == SpecialType.System_Int64)
					{
						sb.AppendLine("Binder = (instance, type, resolver) => instance?.ToInt64OrDefault(),");
					}
					else if (member.Type.IsGuid())
					{
						sb.AppendLine("Binder = (instance, type, resolver) => instance?.ToGuidOrDefault(),");
					}
					else if (member.Type.IsDateTime())
					{
						sb.AppendLine("Binder = (instance, type, resolver) => instance?.ToDateTimeOrDefault(),");
					}
					else if (member.Type.IsDateTimeOffset())
					{
						sb.AppendLine("Binder = (instance, type, resolver) => instance?.ToDateTimeOffsetOrDefault(),");
					}
					else
					{
						sb.AppendLine($"Binder = (instance, type, resolver) => (instance ?? {KnownTypeSymbols.JsonNullFullName}.Missing).Bind(type, resolver),");
					}
					sb.LeaveBlock(suffix: ',');
				}
				sb.LeaveBlock("members", suffix: ';');
				sb.EndRegion();

				sb.AppendLine($"{KnownTypeSymbols.CrystalJsonTypeVisitorFullName} visitor = (({KnownTypeSymbols.IJsonConverterInterfaceFullName}) {GetLocalSerializerRef(typeDef)}).Serialize;");

				sb.AppendLine($"{KnownTypeSymbols.CrystalJsonTypeBinderFullName} binder = (instance, type, resolver) => instance is not null ? Default.Unpack(instance, resolver) : {KnownTypeSymbols.JsonNullFullName}.Null;");
				if (HasSelectableTypes(typeDef))
				{
					// without [JsonPolymorphic], the method that reads the type also selects the derived type
					bool hasMap = !(typeDef.HasUnpackHook || typeDef.DefersUnpack) || typeDef.HasPolymorphicAttribute || (this.PolymorphicMap.TryGetValue(typeDef.Type.Ref, out var listed) && listed.Parent.HasPolymorphicAttribute);
					if (hasMap) sb.AppendLine($"var map = new {DictionaryFullName}<{KnownTypeSymbols.JsonValueFullName}, {SystemTypeFullName}>({KnownTypeSymbols.JsonValueComparerFullName}.Default);");
					foreach (var (type, value) in GetSelectableTypes(typeDef))
					{
						if (hasMap && value is not null)
						{
							sb.AppendLine($"map[{ConvertDiscriminatorValueToJsonLiteral(value)}] = typeof({type.FullyQualifiedName});");
						}
					}
					bool hasValue = GetWrittenDiscriminator(typeDef) is not null;
					sb.AppendLine($"return new(typeof({typeDef.Type.FullyQualifiedName}), {KnownTypeSymbols.CrystalJsonTypeFlagsFullName}.SourceGenerated, binder, null, members, visitor, null, PropertyEncodedNames._TypeDiscriminatorProperty_, {(hasValue ? "PropertyEncodedNames._TypeDiscriminatorValue_" : "null")}, {(hasMap ? "map" : "null")});");
				}
				else
				{
					sb.AppendLine($"return new(typeof({typeDef.Type.FullyQualifiedName}), {KnownTypeSymbols.CrystalJsonTypeFlagsFullName}.SourceGenerated, binder, null, members, visitor, null, null, null, null);");
				}
				sb.LeaveBlock();
				sb.NewLine();

			}

			/// <summary>Writes the calls to the converters of the types that derive from a type, when the polymorphic parent of this type lists them</summary>
			private void WriteDerivedTypeDispatch(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, CrystalJsonTypeMetadata parent, Func<string, string> makeStatement)
			{
				var symbol = parent.DerivedTypes.FirstOrDefault(x => x.Type.Ref.Equals(typeDef.Type.Ref)).Symbol;
				if (symbol is null) return;

				var derivedTypes = new HashSet<TypeRef>();
				foreach (var (derivedSymbol, derivedType, _) in parent.DerivedTypes)
				{
					for (var baseType = derivedSymbol.BaseType; baseType is not null; baseType = baseType.BaseType)
					{
						if (SymbolEqualityComparer.Default.Equals(baseType, symbol)) derivedTypes.Add(derivedType.Ref);
					}
				}
				if (derivedTypes.Count == 0) return;

				sb.AppendLine("switch(instance)");
				sb.EnterBlock();
				foreach (var derivedType in GetPolymorphicDispatchOrder(parent))
				{
					if (derivedTypes.Contains(derivedType.Ref))
					{
						sb.AppendLine($"case {derivedType.FullyQualifiedName} x: {makeStatement(GetLocalSerializerRef(derivedType))}");
					}
				}
				sb.LeaveBlock();
				sb.NewLine();
			}

			/// <summary>Writes the calls to the converters of this container for the types that derive from a type, or that implement it</summary>
			/// <remarks>The other derived types are written by the runtime serializer, which is not available when reflection is disabled.</remarks>
			private void WriteRuntimeTypeDispatch(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, Func<string, string> makeStatement)
			{
				var derivedTypes = this.Metadata.IncludedTypes
					.Where(x => !x.Type.IsAbstract && x.BaseTypes.Contains(typeDef.Type.Ref))
					.OrderByDescending(static x => x.Type.InheritanceDepth)
					.ToList();
				if (derivedTypes.Count == 0) return;

				sb.AppendLine("switch(instance)");
				sb.EnterBlock();
				foreach (var derivedType in derivedTypes)
				{
					sb.AppendLine($"case {derivedType.Type.FullyQualifiedName} x: {makeStatement(GetLocalSerializerRef(derivedType.Type))}");
				}
				sb.LeaveBlock();
				sb.NewLine();
			}

			/// <summary>Last argument of the calls to the runtime serializer for a derived type, when this container has a naming policy</summary>
			private string DerivedValueNamingArgument => this.Metadata.PropertyNamingPolicy is null ? "" : ", camelCasedMembers: true";

			/// <summary>Returns the expression that tests if the <c>discriminator</c> of a document is the one of a derived type</summary>
			/// <remarks>
			/// <para>The runtime serializer compares the discriminators of a short list with <c>JsonValue.Equals</c>: the number <c>1</c> and the string <c>"1"</c> are equal.</para>
			/// <para>Without the same rule, a type that is readable without a discriminator would lose the members of the derived type.</para>
			/// </remarks>
			private static string GetDiscriminatorTest(CrystalJsonTypeMetadata declared, object discriminator)
			{
				bool isNumber = discriminator is not string text || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
				return !declared.Type.IsAbstract && isNumber
					? $"discriminator.Equals({ConvertDiscriminatorValueToJsonLiteral(discriminator)})"
					: $"discriminator.ValueEquals({(discriminator is string s ? CSharpCodeBuilder.Constant(s) : CSharpCodeBuilder.Constant((int) discriminator))})";
			}

			/// <summary>Returns the discriminator that is written for a concrete type that has its own list, or <see langword="null"/></summary>
			/// <remarks>Same rules as the runtime serializer.</remarks>
			private object? GetOwnDiscriminator(CrystalJsonTypeMetadata typeDef)
			{
				if (typeDef.Type.IsAbstract) return null;
				bool isListedByParent = IsListedByParent(typeDef, out var discriminator);
				if (!typeDef.IsPolymorphicRoot) return isListedByParent ? null : typeDef.SelfDiscriminator;

				// without [JsonPolymorphic], the list of the base type applies first
				if (!typeDef.HasPolymorphicAttribute && isListedByParent) return discriminator;

				var own = typeDef.DerivedTypes.FirstOrDefault(x => x.Type.Ref.Equals(typeDef.Type.Ref) && x.Discriminator is not null).Discriminator;
				if (own is null) return null;

				// the discriminator of another type of the list selects that type on read, so it is not written for this one
				string literal = Convert.ToString(own, CultureInfo.InvariantCulture)!;
				return typeDef.DerivedTypes.Any(x => !x.Type.Ref.Equals(typeDef.Type.Ref) && x.Discriminator is not null && Convert.ToString(x.Discriminator, CultureInfo.InvariantCulture) == literal) ? null : own;
			}

			/// <summary>Returns the discriminator of a type, from its own list or from the one of a base type, or <see langword="null"/></summary>
			private object? GetWrittenDiscriminator(CrystalJsonTypeMetadata typeDef)
				=> GetOwnDiscriminator(typeDef) ?? (!typeDef.IsPolymorphicRoot && IsListedByParent(typeDef, out var discriminator) ? discriminator : null);

			/// <summary>Tests if a base type or an interface lists a type</summary>
			private bool IsListedByParent(CrystalJsonTypeMetadata typeDef, out object? discriminator)
			{
				bool found = this.PolymorphicMap.TryGetValue(typeDef.Type.Ref, out var listed) && !listed.Parent.Type.Ref.Equals(typeDef.Type.Ref);
				discriminator = found ? listed.Discriminator : null;
				return found;
			}

			/// <summary>Returns the scope with the property name of the discriminator from <see cref="GetOwnDiscriminator"/>: the type itself, or the base type if its list applies</summary>
			private string GetOwnDiscriminatorScope(CrystalJsonTypeMetadata typeDef)
				=> typeDef.HasPolymorphicAttribute || !IsListedByParent(typeDef, out _) ? "" : $"{this.Metadata.Name}.{GetSerializerScope(this.PolymorphicMap[typeDef.Type.Ref].Parent.Type)}";

			/// <summary>Returns the type itself and the types that derive from it, with the discriminators that select them when it is the declared type</summary>
			/// <remarks>Same rules as the runtime serializer.</remarks>
			private List<(TypeMetadata Type, object? Discriminator)> GetSelectableTypes(CrystalJsonTypeMetadata typeDef)
			{
				var res = new List<(TypeMetadata Type, object? Discriminator)>();

				this.PolymorphicMap.TryGetValue(typeDef.Type.Ref, out var listed);
				if (typeDef.HasPolymorphicAttribute || listed.Parent is { HasPolymorphicAttribute: true })
				{
					var source = typeDef.IsPolymorphicRoot ? typeDef : listed.Parent;
					var symbol = source.DerivedTypes.FirstOrDefault(x => x.Type.Ref.Equals(typeDef.Type.Ref)).Symbol;
					foreach (var (derivedSymbol, derivedType, discriminator) in source.DerivedTypes)
					{
						if (typeDef.IsPolymorphicRoot || IsSameOrDerived(derivedSymbol, symbol)) res.Add((derivedType, discriminator));
					}
					return res;
				}

				// without [JsonPolymorphic], the list of the type comes first, then the lists of its base types
				var pending = new Queue<TypeRef>();
				AddList(typeDef);
				foreach (var parent in this.TypeMap.Values
					.Where(x => !x.HasPolymorphicAttribute && typeDef.BaseTypes.Contains(x.Type.Ref))
					.OrderByDescending(x => GetListRank(typeDef.BaseTypes, x)))
				{
					AddList(parent);
				}

				// a derived type can be written with the discriminator from another list, so this discriminator selects it too
				var visited = new HashSet<TypeRef> { typeDef.Type.Ref };
				while (pending.Count > 0)
				{
					var next = pending.Dequeue();
					if (!visited.Add(next) || !this.TypeMap.TryGetValue(next, out var derived)) continue;
					if (derived.HasPolymorphicAttribute || (this.PolymorphicMap.TryGetValue(next, out var other) && other.Parent.HasPolymorphicAttribute)) continue;
					if (GetWrittenDiscriminator(derived) is { } written) Add(derived.Type, written);
					AddList(derived);
				}
				return res;

				void AddList(CrystalJsonTypeMetadata source)
				{
					if (source.SelfDiscriminator is not null && (source == typeDef || source.BaseTypes.Contains(typeDef.Type.Ref))) Add(source.Type, source.SelfDiscriminator);
					foreach (var (_, derivedType, discriminator) in source.DerivedTypes)
					{
						if (source != typeDef && !derivedType.Ref.Equals(typeDef.Type.Ref) && !(this.TypeMap.TryGetValue(derivedType.Ref, out var derived) && derived.BaseTypes.Contains(typeDef.Type.Ref))) continue;
						Add(derivedType, discriminator);
						pending.Enqueue(derivedType.Ref);
					}
				}

				void Add(TypeMetadata type, object? discriminator)
				{
					string? literal = Convert.ToString(discriminator, CultureInfo.InvariantCulture);
					if (discriminator is null || !res.Any(x => x.Discriminator is not null && Convert.ToString(x.Discriminator, CultureInfo.InvariantCulture) == literal)) res.Add((type, discriminator));
				}

				static bool IsSameOrDerived(INamedTypeSymbol type, INamedTypeSymbol? symbol)
				{
					if (symbol is null) return false;
					for (var current = type; current is not null; current = current.BaseType)
					{
						if (SymbolEqualityComparer.Default.Equals(current, symbol)) return true;
					}
					return type.AllInterfaces.Contains(symbol, SymbolEqualityComparer.Default);
				}
			}

			/// <summary>Tests if the discriminator of a document can select a type, or a type that derives from it</summary>
			private bool HasSelectableTypes(CrystalJsonTypeMetadata typeDef)
				=> typeDef.IsPolymorphicRoot || this.PolymorphicMap.ContainsKey(typeDef.Type.Ref) || GetSelectableTypes(typeDef).Count > 0;

			/// <summary>Writes the statements that read the types that derive from the declared type, selected by the discriminator of the document</summary>
			/// <remarks>The statements that follow read the declared type itself: a missing or unknown discriminator does not select another type.</remarks>
			private void WriteDiscriminatorDispatch(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				var derivedTypes = GetSelectableTypes(typeDef);
				derivedTypes.RemoveAll(x => x.Type.Ref.Equals(typeDef.Type.Ref));

				if (derivedTypes.Count > 0 || typeDef.Type.IsAbstract)
				{
					sb.AppendLine("var discriminator = value[PropertyNames._TypeDiscriminatorProperty_];");
				}
				foreach (var (derivedType, discriminator) in derivedTypes)
				{
					if (derivedType.IsAbstract)
					{ // don't include intermediary abstract types, we will only process the concrete types (the ones that we can actually create a runtime)
						if (!typeDef.Type.IsAbstract && discriminator is string or int)
						{ // the document is not one of the base type
							sb.AppendLine($"if ({GetDiscriminatorTest(typeDef, discriminator)}) throw {KnownTypeSymbols.JsonBindingExceptionFullName}.CannotDeserializeCustomTypeNoBinderOrGenerator(value, typeof({derivedType.FullyQualifiedName}));");
						}
						continue;
					}
					switch (discriminator)
					{
						case null:
						{
							//REVIEW: how do we handle this case?
							break;
						}
						case string or int:
						{
							sb.AppendLine($"if ({GetDiscriminatorTest(typeDef, discriminator)}) return {GetLocalSerializerRef(derivedType)}.Unpack(value, resolver);");
							break;
						}
						default:
						{
							sb.AppendLine($"#error Invalid discriminator value type for derived type {derivedType.Name} of declared type {typeDef.Name}");
							break;
						}
					}
				}

				if (typeDef.Type.IsAbstract)
				{
					sb.AppendLine($"throw {KnownTypeSymbols.JsonBindingExceptionFullName}.CannotDeserializeCustomTypeWithUnknownTypeDiscriminator(value, typeof({typeDef.Type.FullyQualifiedName}), discriminator);");
				}
				else
				{
					sb.Comment("a document with a missing or unknown discriminator is read as the declared type");
					sb.NewLine();
				}
			}

			private void WriteUnpackMethod(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, string typeCref)
			{
				sb.InheritDoc();
				sb.AppendLine($"object? {KnownTypeSymbols.IJsonConverterInterfaceFullName}.BindJsonValue({KnownTypeSymbols.JsonValueFullName} value, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver) => Unpack(value, default);");
				sb.NewLine();

				sb.XmlComment($"<summary>Deserializes a JSON value into an instance of type <see cref=\"{typeCref}\" /></summary>");
				sb.AppendLine($"public {typeDef.Type.FullyQualifiedName} Unpack({KnownTypeSymbols.JsonValueFullName} value, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default)");
				sb.EnterBlock();

				if (typeDef.HasUnpackHook)
				{ // the author took control of this facet in the container's scope
					sb.AppendLine($"return {GetHookRef(typeDef, "Unpack")}(value, resolver);");
					sb.LeaveBlock();
					sb.NewLine();
					return;
				}

				if (typeDef.DefersUnpack)
				{ // the type reads its own format, which a member binding would not understand. The helper carries the static
					// abstract call on net7+, and the reflection-based dispatcher on the lite path where that dispatch does not exist
					sb.AppendLine($"return {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackJsonDeserializable<{typeDef.Type.FullyQualifiedName}>(value, resolver);");
					sb.LeaveBlock();
					sb.NewLine();
					return;
				}

				if (typeDef.IsUnion)
				{
					WriteUnionUnpack(sb, typeDef);
					sb.LeaveBlock();
					sb.NewLine();
					WriteUnionCaseSelector(sb, typeDef);
					return;
				}

				if (typeDef.IsPolymorphicRoot || (!typeDef.Type.IsSealed && HasSelectableTypes(typeDef)))
				{ // this is a polymorphic type, we have to dispatch to the corresponding derived type converter!
					WriteDiscriminatorDispatch(sb, typeDef);
					if (typeDef.Type.IsAbstract)
					{ // always one of the derived types
						sb.LeaveBlock();
						sb.NewLine();
						return;
					}
				}

				if (typeDef.Type.IsAbstract)
				{ // the document does not tell which derived type to create
					sb.AppendLine($"throw {KnownTypeSymbols.JsonBindingExceptionFullName}.CannotDeserializeCustomTypeNoBinderOrGenerator(value, typeof({typeDef.Type.FullyQualifiedName}));");
					sb.LeaveBlock();
					sb.NewLine();
					return;
				}

				sb.AppendLine("var obj = value.AsObject();");

				//BUGBUG: we need to check that, if there is a $type, it matches with the expected value ?

				if (typeDef.CannotConstruct)
				{ // the parser reported CJSON0027; this body keeps the generated code compiling so that the diagnostic is the only error the consumer sees
					sb.AppendLine($"throw new global::System.NotSupportedException({CSharpCodeBuilder.Constant($"Cannot deserialize '{typeDef.Type.Name}': it has no constructor the generated code can call (CJSON0027).")});");
					sb.LeaveBlock();
					sb.NewLine();
					return;
				}

				// the members a constructor parameter covers are bound as arguments, the others as initializer entries or statements
				var constructorBound = new Dictionary<string, CrystalJsonConstructorParameterMetadata>(StringComparer.Ordinal);
				foreach (var parameter in typeDef.ConstructorParameters)
				{
					constructorBound[parameter.MemberName] = parameter;
				}
				this.UnpackBindings.Clear();

				// [DataMember(IsRequired = true)]: presence is independent of how the value decodes, so it is one guard per
				// member emitted before the initializer, rather than a variant of every decoding shape below.
				// An explicit null falls through to the normal (optional) decode, which is the DCJS contract.
				foreach (var member in typeDef.Members)
				{
					if (member.IsRequiredPresence)
					{
						sb.AppendLine($"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.VerifyRequiredPresence(obj, {CSharpCodeBuilder.Constant(member.Name)});");
					}
				}

				var defaultsWhenNull = new Dictionary<string, CrystalJsonMemberMetadata>(StringComparer.Ordinal);
				foreach (var declared in typeDef.Members)
				{
					var member = declared;
					bool fillsCollection = false;
					if (member.IsReadOnly && !constructorBound.ContainsKey(member.MemberName))
					{
						if (member.FillCollectionType is null)
						{ // get-only property (or readonly field): serialization-only, matching DataContract POCO semantics.
						  // It cannot be assigned in an object initializer (CS0200/CS0191), and its value is recomputed by the type, so skip it on deserialization.
							continue;
						}
						// a get-only collection created by the constructor: the decoded items are added to it after the construction, as the runtime serializer does
						fillsCollection = true;
					}

					if (!fillsCollection && HasDefaultWhenNull(member)) defaultsWhenNull.Add(member.MemberName, member);
					member = ForReading(member);

					if (member.CustomConverterType != null)
					{ // a custom converter takes over the member's format form
						var converterRef = GetMemberConverterRef(member);
						if (!member.CustomConverterHasDeserializer)
						{ // asymmetric converter without the deserializing facet: an absent value binds to the default, anything else throws
							if (member.IsRequired)
							{
								EmitUnpackAssignment(sb, member, $"/* member-converter (missing deserializer facet) */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingDeserializerFacet<{member.Type.FullyQualifiedName}>(typeof({member.CustomConverterType}))");
							}
							else
							{
								EmitUnpackAssignment(sb, member, $"/* member-converter (missing deserializer facet) */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingDeserializerFacet<{member.Type.FullyQualifiedNameAnnotated}>(obj[{GetLocalPropertyNameRef(member)}], typeof({member.CustomConverterType}), {GetForgivingDefaultLiteral(member)})!");
							}
							continue;
						}
						if (member.CustomConverterIsNullableForm)
						{ // converter declared for the T? form itself: it owns every present value, the pipeline still owns null/missing
							var valueType = GetNullableFormValueType(member);
							EmitUnpackAssignment(sb, member, $"/* member-converter-nullable-form */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullableForm<{valueType}>({converterRef}, obj[{GetLocalPropertyNameRef(member)}], resolver)");
						}
						else if (member.IsRequired)
						{
							EmitUnpackAssignment(sb, member, $"/* member-converter-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired({converterRef}, obj[{GetLocalPropertyNameRef(member)}], resolver, obj, {CSharpCodeBuilder.Constant(member.MemberName)})");
						}
						else if (member.Type.NullableOfType is not null)
						{
							EmitUnpackAssignment(sb, member, $"/* member-converter-nullable */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullable({converterRef}, obj[{GetLocalPropertyNameRef(member)}], resolver)");
						}
						else
						{
							EmitUnpackAssignment(sb, member, $"/* member-converter-optional */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack({converterRef}, obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver)!");
						}
						continue;
					}

					if (IsLocallyGeneratedType(member.Type, out var target, out var isNullableOfT))
					{
						if (member.IsRequired)
						{
							// REVIEW: what if isNullableOfT is true ? this is a bit weird to have nullable value type that is also required??
							EmitUnpackAssignment(sb, member, $"/* local-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], resolver, obj, {CSharpCodeBuilder.Constant(member.MemberName)})");
						}
						else if (isNullableOfT)
						{
							EmitUnpackAssignment(sb, member, $"/* local-optional-nullable */ {GetLocalSerializerRef(target)}.UnpackNullable(obj[{GetLocalPropertyNameRef(member)}], resolver)");
						}
						else
						{
							EmitUnpackAssignment(sb, member, $"/* local-optional */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver)");
						}
						continue;
					}

					if (member.Type.IsJsonDeserializable())
					{
						if (member.IsRequired)
						{
							EmitUnpackAssignment(sb, member, $"/* deserializable-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequiredJsonDeserializable<{member.Type.FullyQualifiedName}>(obj[{GetLocalPropertyNameRef(member)}], resolver, obj, {CSharpCodeBuilder.Constant(member.MemberName)})");
						}
						else
						{
							EmitUnpackAssignment(sb, member, $"/* deserializable-optional */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackJsonDeserializable<{member.Type.FullyQualifiedNameAnnotated}>(obj[{GetLocalPropertyNameRef(member)}], resolver)");
						}
						continue;
					}

					if (member.Type.IsPrimitive)
					{
						if (member.IsRequired)
						{
							EmitUnpackAssignment(sb, member, $"/* fast-required */ obj.Get<{member.Type.FullyQualifiedName}>({GetLocalPropertyNameRef(member)})");
						}
						else
						{
							EmitUnpackAssignment(sb, member, $"/* fast-optional */ obj.Get<{member.Type.FullyQualifiedNameAnnotated}>({GetLocalPropertyNameRef(member)}, {GetForgivingDefaultLiteral(member)})");
						}
						continue;
					}

					if (TryGetCollectionConverterRef(member, out var collectionConverterRef))
					{ // a nested collection, or a type of collection without a dedicated helper
						if (member.Type.NullableOfType is not null)
						{
							EmitUnpackAssignment(sb, member, $"/* collection-converter-nullable */ {collectionConverterRef}.Unpack(obj[{GetLocalPropertyNameRef(member)}], resolver)");
						}
						else if (member.IsRequired)
						{
							EmitUnpackAssignment(sb, member, $"/* collection-converter-required */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired({collectionConverterRef}, obj[{GetLocalPropertyNameRef(member)}], resolver, obj, {CSharpCodeBuilder.Constant(member.MemberName)})!");
						}
						else
						{
							EmitUnpackAssignment(sb, member, $"/* collection-converter-optional */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack({collectionConverterRef}, obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver)!");
						}
						continue;
					}

					if (member.Type.IsDictionary(out var dictKeyType, out var dictValueType)
					 && member.Type is { NameSpace: "System.Collections.Generic" }
					 && ((dictKeyType.IsString() && member.Type.Name is "Dictionary" or "IDictionary") || (dictKeyType.IsInt32() && member.Type.Name is "Dictionary"))
					 && IsLocallyGeneratedType(dictValueType, out target, out isNullableOfT) && !isNullableOfT)
					{ // values written by the local serializer (see the pack side) are read back by it: through the runtime As<> fallback they
					  // are bound by reflection, without the container's naming policy
						string dictShape = dictKeyType.IsString() ? "Dictionary" : "DictionaryInt32";
						if (member.IsRequired)
						{
							EmitUnpackAssignment(sb, member, $"/* local-required-{dictShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack{dictShape}({GetLocalSerializerRef(target)}, obj.GetValue({GetLocalPropertyNameRef(member)}), resolver: resolver, fieldName: {CSharpCodeBuilder.Constant(member.MemberName)})!");
						}
						else
						{
							EmitUnpackAssignment(sb, member, $"/* local-optional-{dictShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack{dictShape}({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver: resolver, fieldName: {CSharpCodeBuilder.Constant(member.MemberName)})!");
						}
						continue;
					}

					if (!IsByteSequence(member.Type) && member.Type.IsEnumerable(out var elemType))
					{
						// note: we have to also know the target enumerable type: array? list? other?

						// note: a bare interface (IList<T>, ICollection<T>, IReadOnlyList<T>, IReadOnlyCollection<T>, ...) is
						// deliberately left "Unknown" here: there is no Unpack*Enumerable runtime helper for it (unlike the
						// empty-instance expression on the write side, GetEmptyCollectionExpr, which Array.Empty<T>() covers),
						// so it falls through to the generic deserialization fallback below instead of a fast path that does not exist
						string sequenceShape = member.Type.IsArray() ? "Array" : member.Type.IsList() ? "List" : "Unknown"; //TODO: support more ?
						if (sequenceShape != "Unknown")
						{
							if (IsLocallyGeneratedType(elemType, out target, out isNullableOfT))
							{
								if (member.IsRequired)
								{
									// REVIEW: what if isNullableOfT is true ? this is a bit weird to have nullable value type that is also required??
									EmitUnpackAssignment(sb, member, $"/* local-required-{sequenceShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired{sequenceShape}({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], resolver, obj, {CSharpCodeBuilder.Constant(member.MemberName)})!");
								}
								else if (isNullableOfT)
								{
									EmitUnpackAssignment(sb, member, $"/* local-optional-nullable-{sequenceShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackNullable{sequenceShape}({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver)!");
								}
								else
								{
									EmitUnpackAssignment(sb, member, $"/* local-optional-{sequenceShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack{sequenceShape}({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver)!");
								}
								continue;
							}

							string elemShape = elemType.SpecialType switch
							{
								SpecialType.System_String => "String",
								SpecialType.System_Int32 => "Int32",
								SpecialType.System_Int64 => "Int64",
								SpecialType.System_Double => "Double",
								_ => "Unknown"
							};
							if (elemShape != "Unknown")
							{
								if (member.IsRequired)
								{
									EmitUnpackAssignment(sb, member, $"/* string-required-{sequenceShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired{elemShape}{sequenceShape}(obj[{GetLocalPropertyNameRef(member)}], obj, {CSharpCodeBuilder.Constant(member.MemberName)})!");
								}
								else
								{
									EmitUnpackAssignment(sb, member, $"/* string-optional-{sequenceShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack{elemShape}{sequenceShape}(obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)})!");
								}
								continue;
							}

							//TODO: support for Int32, Int64, Guid, etc...? (including their nullable variants)

							if (member.IsRequired)
							{
								EmitUnpackAssignment(sb, member, $"/* fallback-required-{sequenceShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequired{sequenceShape}<{elemType.FullyQualifiedName}>(obj[{GetLocalPropertyNameRef(member)}], resolver, obj, {CSharpCodeBuilder.Constant(member.MemberName)})!");
							}
							else
							{
								EmitUnpackAssignment(sb, member, $"/* fallback-optional-{sequenceShape} */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.Unpack{sequenceShape}<{elemType.FullyQualifiedName}>(obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver)!");
							}
							continue;
						}

						if (member.Type is { TypeKind: TypeKind.Class, IsAbstract: false, HasDefaultConstructor: true, ImplementsGenericICollection: true }
						 && IsLocallyGeneratedType(elemType, out target, out _))
						{ // custom addable collection (Collection<T>, ObservableCollection<T>, a KeyedCollection<,> subclass, ...) of a generated
						  // type: construct the declared collection type and Add() each element decoded by the local element serializer, so that
						  // the container's naming policy applies to the elements (the runtime As<> fallback would not know it)
							if (member.IsRequired)
							{
								EmitUnpackAssignment(sb, member, $"/* local-required-Collection */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackRequiredCollection<{member.Type.FullyQualifiedName}, {elemType.FullyQualifiedName}>({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], resolver, obj, {CSharpCodeBuilder.Constant(member.MemberName)})!");
							}
							else
							{
								EmitUnpackAssignment(sb, member, $"/* local-optional-Collection */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.UnpackCollection<{member.Type.FullyQualifiedName}, {elemType.FullyQualifiedName}>({GetLocalSerializerRef(target)}, obj[{GetLocalPropertyNameRef(member)}], {GetForgivingDefaultLiteral(member)}, resolver)!");
							}
							continue;
						}
					}

					string jsonExpr;
					if (member.Type.JsonType() is JsonPrimitiveType.Object)
					{
						jsonExpr = $"/* json-object */ obj.{(member.IsRequired ? "GetObject" : "GetObjectOrDefault")}({GetLocalPropertyNameRef(member)})";
					}
					else if (member.Type.JsonType() is JsonPrimitiveType.Array)
					{
						jsonExpr = $"/* json-array */ obj.{(member.IsRequired ? "GetArray" : "GetArrayOrDefault")}({GetLocalPropertyNameRef(member)})";
					}
					else if (member.IsRequired)
					{
						jsonExpr = $"/* required */ obj.GetValue({GetLocalPropertyNameRef(member)})";
					}
					else
					{
						jsonExpr = member.Type.JsonType() is JsonPrimitiveType.None
							? $"/* ref-nullable */ obj.GetValueOrDefault({GetLocalPropertyNameRef(member)})"
							: $"/* json-optional */ {GetJsonValueExpr(member, $"obj[{GetLocalPropertyNameRef(member)}]")}";
					}

					string getterExpr;
					if (member.Type.JsonType() is not JsonPrimitiveType.None)
					{
						getterExpr = member.Type.JsonType() switch
						{
							JsonPrimitiveType.Value or JsonPrimitiveType.Object or JsonPrimitiveType.Array => jsonExpr,
							_ when !member.IsRequired => jsonExpr,
							_ => $"((Json{member.Type.JsonType()}) {jsonExpr})" //TODO: we don't have specialized "As" methods for them!
						};
					}
					else if (member.IsRequired)
					{
						getterExpr = $"{jsonExpr}.As<{member.Type.FullyQualifiedName}>({GetForgivingDefaultLiteral(member)})!";
					}
					else
					{
						getterExpr = $"{jsonExpr}.As<{member.Type.FullyQualifiedNameAnnotated}>({GetForgivingDefaultLiteral(member)})!";
					}

					EmitUnpackAssignment(sb, member, $"{getterExpr}");

				}

				for (int i = 0; i < this.UnpackBindings.Count; i++)
				{
					var (member, expr) = this.UnpackBindings[i];
					if (defaultsWhenNull.TryGetValue(member.MemberName, out var withDefault))
					{
						this.UnpackBindings[i] = (member, WithDefaultWhenNull(withDefault, expr, $"obj[{GetLocalPropertyNameRef(member)}]"));
					}
				}

				// construction: each constructor parameter takes the binding of the member it covers, in parameter order
				var arguments = new List<string>(typeDef.ConstructorParameters.Count);
				foreach (var parameter in typeDef.ConstructorParameters)
				{
					arguments.Add(this.UnpackBindings.First(b => b.Member.MemberName == parameter.MemberName).Expr);
				}
				string constructorArgs = string.Join(", ", arguments);
				var fills = this.UnpackBindings.Where(b => IsCollectionFill(b.Member, constructorBound)).ToList();
				var assignments = this.UnpackBindings.Where(b => !constructorBound.ContainsKey(b.Member.MemberName) && !IsCollectionFill(b.Member, constructorBound)).ToList();
				this.UnpackBindings.Clear();
				string instanceArg = typeDef.Type.IsValueType() ? "ref instance" : "instance";

				if (typeDef.OnDeserializing != null)
				{ // [OnDeserializing] must observe a constructed, unpopulated instance, which an object initializer cannot offer: the members are written as statements
					sb.AppendLine($"var instance = new {typeDef.Type.FullyQualifiedName}({constructorArgs});");
					EmitCallbackInvocation(sb, typeDef, typeDef.OnDeserializing, "instance", "obj");
					sb.NewLine();
					foreach (var (member, expr) in assignments)
					{
						sb.AppendLine(member.NeedsSetterThunk
							? $"__set_{member.MemberName}({instanceArg}, {expr});"
							: $"instance.{member.MemberName} = {expr};");
					}
					EmitCollectionFills(sb, typeDef, fills);
					sb.NewLine();
					EmitCallbackInvocation(sb, typeDef, typeDef.OnDeserialized, "instance", "obj");
					sb.AppendLine("return instance;");
				}
				else
				{ // members behind a setter thunk cannot appear in the object initializer: they are written after construction, which
				  // needs a local; a post-populate callback needs one too (the initializer is kept, so init-only and required members still bind)
					bool hasThunkedWrites = assignments.Any(static b => b.Member.NeedsSetterThunk);
					bool needsLocal = hasThunkedWrites || fills.Count > 0 || typeDef.OnDeserialized != null;
					sb.AppendLine(needsLocal ? $"{typeDef.Type.FullyQualifiedName} instance = new ({constructorArgs})" : $"return new ({constructorArgs})");
					sb.EnterBlock();
					foreach (var (member, expr) in assignments)
					{
						if (!member.NeedsSetterThunk) sb.AppendLine($"{member.MemberName} = {expr},");
					}
					sb.LeaveBlock(suffix: ';');
					if (needsLocal)
					{
						foreach (var (member, expr) in assignments)
						{
							if (member.NeedsSetterThunk) sb.AppendLine($"__set_{member.MemberName}({instanceArg}, {expr});");
						}
						EmitCollectionFills(sb, typeDef, fills);
						EmitCallbackInvocation(sb, typeDef, typeDef.OnDeserialized, "instance", "obj");
						sb.AppendLine("return instance;");
					}
				}
				sb.LeaveBlock();
				sb.NewLine();
			}

			/// <summary>Tells if the binding of a member adds items to the collection that the constructor created, in place of an assignment</summary>
			private static bool IsCollectionFill(CrystalJsonMemberMetadata member, Dictionary<string, CrystalJsonConstructorParameterMetadata> constructorBound)
				=> member.IsReadOnly && member.FillCollectionType is not null && !constructorBound.ContainsKey(member.MemberName);

			/// <summary>Writes the statements that add the decoded items to the get-only collections of the new instance</summary>
			/// <remarks>A missing or null value leaves the collection as the constructor made it. So does a null or read-only collection.</remarks>
			private void EmitCollectionFills(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, List<(CrystalJsonMemberMetadata Member, string Expr)> fills)
			{
				foreach (var (member, expr) in fills)
				{
					string nameRef = GetLocalPropertyNameRef(member);
					sb.AppendLine($"if (!obj[{nameRef}].IsNullOrMissing() && instance.{member.MemberName} is {member.FillCollectionType} {{ IsReadOnly: false }} __dst_{member.MemberName} && ({expr}) is {{ }} __src_{member.MemberName})");
					sb.EnterBlock();
					sb.AppendLine("try");
					sb.EnterBlock();
					// the decoded items can be declared nullable where the items of the collection are not: the collection receives them as they are, as with the runtime serializer
					sb.AppendLine("#pragma warning disable CS8604, CS8620");
					sb.AppendLine($"foreach (var __item in __src_{member.MemberName}) __dst_{member.MemberName}.Add(__item);");
					sb.AppendLine("#pragma warning restore CS8604, CS8620");
					sb.LeaveBlock();
					sb.AppendLine("catch (global::System.Exception __e)");
					sb.EnterBlock();
					// same exception as the runtime serializer, which fails when it assigns the member (ex: a key that the dictionary already holds)
					const string FRIENDLY = "global::SnowBank.Runtime.TypeHelper.GetFriendlyName";
					sb.AppendLine($"throw new {KnownTypeSymbols.JsonBindingExceptionFullName}(\"Cannot assign member '\" + {FRIENDLY}(typeof({typeDef.Type.FullyQualifiedName})) + \".\" + {nameRef} + \"' of type '\" + {FRIENDLY}(typeof({member.Type.FullyQualifiedName})) + \"' with value of type '\" + {FRIENDLY}(__src_{member.MemberName}.GetType()) + \"': [\" + {FRIENDLY}(__e.GetType()) + \"] \" + __e.Message, {KnownTypeSymbols.JsonPathFullName}.Create({nameRef}), obj[{nameRef}], typeof({member.Type.FullyQualifiedName}), __e);");
					sb.LeaveBlock();
					sb.LeaveBlock();
				}
			}

			/// <summary>Member bindings of the Unpack method being generated, in member order: the decode expression of each member, collected before the construction is written so that a constructor parameter can take the expression of the member it covers</summary>
			private List<(CrystalJsonMemberMetadata Member, string Expr)> UnpackBindings { get; } = [ ];

			/// <summary>Records one member binding of the Unpack method; the construction code written after the member loop decides whether it becomes a constructor argument, an object-initializer entry, or a statement</summary>
			private void EmitUnpackAssignment(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string expr)
			{
				this.UnpackBindings.Add((member, expr));
			}

			/// <summary>Returns the settings expression a generated entry point uses when the caller passed none: the container's baked format profile, or the standard defaults</summary>
			/// <remarks>Explicitly passed settings always replace the profile ENTIRELY (no merging): a merged format would be unauditable. Settings the baked names cannot honor are rejected by the guard in the Serialize method.</remarks>
			private string GetSettingsFallbackExpr(string settingsVar, bool compact)
			{
				if (this.Metadata.OutputProfile == "DataContractCompat")
				{
					var profile = $"{KnownTypeSymbols.CrystalJsonSettingsFullName}.DataContractCompat";
					return compact ? $"{settingsVar} ?? {profile}.Compacted()" : $"{settingsVar} ?? {profile}";
				}
				return compact ? $"{settingsVar} ?? {KnownTypeSymbols.CrystalJsonSettingsFullName}.JsonCompact" : settingsVar;
			}

			/// <summary>Returns the C# expression for the member's C# name: <c>nameof(...)</c> when the member is reachable, a plain string constant when it is not (<c>nameof</c> requires an accessible member)</summary>
			private static string GetMemberNameExpr(CrystalJsonTypeMetadata typeDef, CrystalJsonMemberMetadata member)
				=> member.IsNonPublic
					? CSharpCodeBuilder.Constant(member.MemberName)
					: $"nameof({typeDef.Type.FullyQualifiedName}.{member.MemberName})";

			/// <summary>Returns the C# expression that reads a member from the local <c>instance</c>: a direct access, or the accessor thunk for a member the generated code cannot reach</summary>
			private static string GetInstanceMemberReadExpr(CrystalJsonTypeMetadata typeDef, CrystalJsonMemberMetadata member)
				=> member.NeedsGetterThunk
					? $"__get_{member.MemberName}({(typeDef.Type.IsValueType() ? "ref " : "")}instance)"
					: $"instance.{member.MemberName}";

			/// <summary>Returns the CONCRETE registered subtypes of a polymorphic root, MOST DERIVED FIRST: the order a switch over runtime types has to case them in</summary>
			/// <remarks>
			/// <para>A <c>case</c> on a base type captures every subclass, so a concrete non-sealed intermediate registered before its
			/// own registered subclass would make that subclass's case unreachable - CS8120, which is a build FAILURE in the generated
			/// code, not a wrong format. Registration order cannot be trusted for this, and inheritance depth is the property that fixes it.</para>
			/// <para>Depth is the only key, and <c>OrderByDescending</c> is stable, so two unrelated subtypes keep their registration
			/// order and the emission stays deterministic. Abstract types are dropped: they have no instance to match.</para>
			/// <para>A type that lists itself is dropped as well: a call to its own converter would never end.</para>
			/// <para>Shared by all four formats (JSON <c>Pack</c> and <c>Serialize</c>, and the two XML profiles), which is the point:
			/// one ordering rule, spelled once. The same mechanism already orders the compat format's <c>anyType</c> switch.</para>
			/// </remarks>
			private static IEnumerable<TypeMetadata> GetPolymorphicDispatchOrder(CrystalJsonTypeMetadata typeDef)
			{
				foreach (var (_, derivedType, _) in typeDef.DerivedTypes.OrderByDescending(static x => x.Type.InheritanceDepth))
				{
					if (derivedType.IsAbstract || derivedType.Ref.Equals(typeDef.Type.Ref)) continue;
					yield return derivedType;
				}
			}

			/// <summary>Emits the call to one lifecycle callback, or nothing when the type does not declare it</summary>
			/// <param name="documentExpr">Expression yielding the document being bound, for the deserialize pair; <see langword="null"/> on the serialize side, which has no document</param>
			/// <remarks>The parameter shapes were validated at parse time (CJSON0015), so the emitted call needs no runtime test.</remarks>
			private static void EmitCallbackInvocation(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, CrystalJsonCallbackMetadata? callback, string instanceExpr, string? documentExpr)
			{
				if (callback is null) return;

				var arg = callback.Argument switch
				{
					CrystalJsonCallbackArgument.JsonValue => documentExpr,
					CrystalJsonCallbackArgument.JsonObject => $"{documentExpr}.AsObject()",
					CrystalJsonCallbackArgument.JsonArray => $"{documentExpr}.AsArray()",
					_ => null,
				};

				sb.AppendLine(callback.IsNonPublic
					? $"__cb_{callback.MethodName}({(typeDef.Type.IsValueType() ? "ref " : "")}{instanceExpr}{(arg != null ? ", " + arg : "")});"
					: $"{instanceExpr}.{callback.MethodName}({arg ?? ""});");
			}

			/// <summary>Emits accessor thunks for the non-public lifecycle callbacks, mirroring the non-public MEMBER thunks</summary>
			private void EmitCallbackThunks(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				var callbacks = new[] { typeDef.OnSerializing, typeDef.OnSerialized, typeDef.OnDeserializing, typeDef.OnDeserialized };

				bool any = false;
				foreach (var cb in callbacks)
				{
					if (cb is { IsNonPublic: true }) { any = true; break; }
				}
				if (!any) return;

				var typeFullName = typeDef.Type.FullyQualifiedName;
				bool isStruct = typeDef.Type.IsValueType();
				string instanceParam = isStruct ? $"ref {typeFullName} instance" : $"{typeFullName} instance";

				sb.BeginRegion("Non-public lifecycle callbacks...");
				sb.NewLine();
				foreach (var cb in callbacks)
				{
					if (cb is not { IsNonPublic: true }) continue;

					var argType = cb.Argument switch
					{
						CrystalJsonCallbackArgument.JsonValue => KnownTypeSymbols.JsonValueFullName,
						CrystalJsonCallbackArgument.JsonObject => KnownTypeSymbols.JsonObjectFullName,
						CrystalJsonCallbackArgument.JsonArray => KnownTypeSymbols.JsonArrayFullName,
						_ => null,
					};
					var argParam = argType != null ? $", {argType} document" : "";
					var argCall = argType != null ? ", document" : "";

					if (this.Metadata.SupportsUnsafeAccessors)
					{
						sb.AppendLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = {CSharpCodeBuilder.Constant(cb.MethodName)})]");
						sb.AppendLine($"private static extern void __cb_{cb.MethodName}({instanceParam}{argParam});");
					}
					else
					{ // no [UnsafeAccessor] on this target: reflection, same shape as the member accessors
						var types = argType != null ? $"[ typeof({argType}) ]" : "global::System.Type.EmptyTypes";
						sb.AppendLine($"private static readonly global::System.Reflection.MethodInfo __mi_{cb.MethodName} = typeof({typeFullName}).GetMethod({CSharpCodeBuilder.Constant(cb.MethodName)}, global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic, null, {types}, null)!;");
						var invokeArgs = argType != null ? "[ document ]" : "null";
						sb.AppendLine(isStruct
							? $"private static void __cb_{cb.MethodName}({instanceParam}{argParam}) {{ object boxed = instance; __mi_{cb.MethodName}.Invoke(boxed, {invokeArgs}); instance = ({typeFullName}) boxed; }}"
							: $"private static void __cb_{cb.MethodName}({instanceParam}{argParam}) => __mi_{cb.MethodName}.Invoke(instance, {invokeArgs});");
					}
					sb.NewLine();
				}
				sb.EndRegion();
				sb.NewLine();
			}

			private void EmitNonPublicAccessorThunks(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				bool any = false;
				foreach (var member in typeDef.Members)
				{
					if (member.NeedsGetterThunk || member.NeedsSetterThunk) { any = true; break; }
				}
				if (!any) return;

				var typeFullName = typeDef.Type.FullyQualifiedName;
				bool isStruct = typeDef.Type.IsValueType();
				string instanceParam = isStruct ? $"ref {typeFullName} instance" : $"{typeFullName} instance";
				string instanceArg = isStruct ? "ref instance" : "instance";

				sb.BeginRegion("Non-public member accessors...");
				sb.NewLine();
				foreach (var member in typeDef.Members)
				{
					if (!member.NeedsGetterThunk && !member.NeedsSetterThunk) continue;
					var valueType = member.Type.FullyQualifiedNameAnnotated;
					bool needsSetter = member.NeedsSetterThunk && !member.IsReadOnly;
					if (this.Metadata.SupportsUnsafeAccessors)
					{
						if (member.IsField)
						{
							sb.AppendLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = {CSharpCodeBuilder.Constant(member.MemberName)})]");
							sb.AppendLine($"private static extern ref {valueType} __ref_{member.MemberName}({instanceParam});");
							if (member.NeedsGetterThunk)
							{
								sb.AppendLine($"private static {valueType} __get_{member.MemberName}({instanceParam}) => __ref_{member.MemberName}({instanceArg});");
							}
							if (needsSetter)
							{
								sb.AppendLine($"private static void __set_{member.MemberName}({instanceParam}, {valueType} value) => __ref_{member.MemberName}({instanceArg}) = value;");
							}
						}
						else
						{
							if (member.NeedsGetterThunk)
							{
								sb.AppendLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = {CSharpCodeBuilder.Constant("get_" + member.MemberName)})]");
								sb.AppendLine($"private static extern {valueType} __get_{member.MemberName}({instanceParam});");
							}
							if (needsSetter)
							{
								sb.AppendLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = {CSharpCodeBuilder.Constant("set_" + member.MemberName)})]");
								sb.AppendLine($"private static extern void __set_{member.MemberName}({instanceParam}, {valueType} value);");
							}
						}
					}
					else
					{ // no [UnsafeAccessor] on this target: reflection-based accessors (correct format, slower)
						if (member.IsField)
						{
							sb.AppendLine($"private static readonly global::System.Reflection.FieldInfo __fi_{member.MemberName} = typeof({typeFullName}).GetField({CSharpCodeBuilder.Constant(member.MemberName)}, global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic)!;");
							if (member.NeedsGetterThunk)
							{
								sb.AppendLine($"private static {valueType} __get_{member.MemberName}({instanceParam}) => ({valueType}) __fi_{member.MemberName}.GetValue(instance)!;");
							}
							if (needsSetter)
							{
								EmitReflectionSetterThunk(sb, member, "__fi_" + member.MemberName, typeFullName, isStruct, instanceParam, valueType);
							}
						}
						else
						{
							sb.AppendLine($"private static readonly global::System.Reflection.PropertyInfo __pi_{member.MemberName} = typeof({typeFullName}).GetProperty({CSharpCodeBuilder.Constant(member.MemberName)}, global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic)!;");
							if (member.NeedsGetterThunk)
							{
								sb.AppendLine($"private static {valueType} __get_{member.MemberName}({instanceParam}) => ({valueType}) __pi_{member.MemberName}.GetValue(instance)!;");
							}
							if (needsSetter)
							{
								EmitReflectionSetterThunk(sb, member, "__pi_" + member.MemberName, typeFullName, isStruct, instanceParam, valueType);
							}
						}
					}
					sb.NewLine();
				}
				sb.EndRegion();
				sb.NewLine();
			}

			/// <summary>Emits the reflection-based setter thunk (with the box-mutate-unbox dance a struct needs)</summary>
			private static void EmitReflectionSetterThunk(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string infoRef, string typeFullName, bool isStruct, string instanceParam, string valueType)
			{
				sb.AppendLine($"private static void __set_{member.MemberName}({instanceParam}, {valueType} value)");
				sb.EnterBlock();
				if (isStruct)
				{
					sb.AppendLine("object boxed = instance;");
					sb.AppendLine($"{infoRef}.SetValue(boxed, value);");
					sb.AppendLine($"instance = ({typeFullName}) boxed;");
				}
				else
				{
					sb.AppendLine($"{infoRef}.SetValue(instance, value);");
				}
				sb.LeaveBlock();
			}

			private void WritePackMethod(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				// the "no settings" default is the container's baked format profile; it is baked into the context at the
				// root so that a nested converter from another container sees the concrete settings, not the null
				var defaultSettingsExpr = this.Metadata.OutputProfile == "DataContractCompat"
					? $"settings ?? {KnownTypeSymbols.CrystalJsonSettingsFullName}.DataContractCompat"
					: "settings";

				if (typeDef.Type.IsValueType())
				{
					sb.XmlComment($"<summary>Converts an instance of this type into the equivalent <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/></summary>");
					sb.AppendLine($"public {KnownTypeSymbols.JsonValueFullName} Pack({typeDef.Type.FullyQualifiedName}? instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default)");
					sb.EnterBlock();
					sb.AppendLine("if (instance is null)");
					sb.EnterBlock();
					sb.AppendLine($"return {KnownTypeSymbols.JsonNullFullName}.Null;");
					sb.LeaveBlock();
					sb.AppendLine($"var context = {CrystalJsonPackContextFullName}.Create({defaultSettingsExpr}, resolver);");
					sb.AppendLine($"return Pack(ref context, instance.Value);");
					sb.LeaveBlock();
					sb.NewLine();

					// ... and its context-threading twin, so a nullable member of this type stays inside the walk
					sb.XmlComment($"<summary>Converts an instance of this type into the equivalent <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/>, inside an already open packing walk</summary>");
					sb.AppendLine($"public {KnownTypeSymbols.JsonValueFullName} Pack(ref {CrystalJsonPackContextFullName} context, {typeDef.Type.FullyQualifiedName}? instance)");
					sb.EnterBlock();
					sb.AppendLine("if (instance is null)");
					sb.EnterBlock();
					sb.AppendLine($"return {KnownTypeSymbols.JsonNullFullName}.Null;");
					sb.LeaveBlock();
					sb.AppendLine($"return Pack(ref context, instance.Value);");
					sb.LeaveBlock();
					sb.NewLine();
				}

				// the root entry point: opens a fresh walk (depth zero, empty visited stack)
				sb.XmlComment($"<summary>Converts an instance of this type into the equivalent <see cref=\"{KnownTypeSymbols.JsonValueFullName}\"/></summary>");
				sb.AppendLine($"public {KnownTypeSymbols.JsonValueFullName} Pack({typeDef.Type.FullyQualifiedName}{(!typeDef.Type.IsValueType() ? "?" : "")} instance, {KnownTypeSymbols.CrystalJsonSettingsFullName}? settings = default, {KnownTypeSymbols.ICrystalJsonTypeResolverFullName}? resolver = default)");
				sb.EnterBlock();
				sb.AppendLine($"var context = {CrystalJsonPackContextFullName}.Create({defaultSettingsExpr}, resolver);");
				sb.AppendLine($"return Pack(ref context, instance);");
				sb.LeaveBlock();
				sb.NewLine();

				// the interface member: a nested caller threads its own walk through, so the depth and cycle guards survive every seam
				sb.InheritDoc();
				sb.AppendLine($"public {KnownTypeSymbols.JsonValueFullName} Pack(ref {CrystalJsonPackContextFullName} context, {typeDef.Type.FullyQualifiedName}{(!typeDef.Type.IsValueType() ? "?" : "")} instance)");
				sb.EnterBlock("Pack");

				sb.AppendLine($"var settings = context.Settings{(this.Metadata.OutputProfile == "DataContractCompat" ? $" ?? {KnownTypeSymbols.CrystalJsonSettingsFullName}.DataContractCompat" : "")};");
				sb.AppendLine("var resolver = context.Resolver;");

				if (!typeDef.Type.IsValueType())
				{ // ref types can be null, we will return JsonNull.Null in this case
					sb.AppendLine("if (instance is null)");
					sb.EnterBlock();
					sb.AppendLine($"return {KnownTypeSymbols.JsonNullFullName}.Null;");
					sb.LeaveBlock();
					sb.NewLine();
				}

				if (typeDef.HasPackHook || typeDef.DefersPack)
				{ // the value is built outside this method, either by the author's hook or by the type itself. The wrapper stays:
					// the cycle guard keeps a graph that runs back through this type failing with the typed error instead of a
					// stack overflow, and the read-only contract of the caller's settings is still honored here
					// note: this is the ONLY place either is wired, and the top-level Pack overload opens a context and calls
					// this one, so both entry points cannot diverge
					var buildExpr = typeDef.HasPackHook
						? $"{GetHookRef(typeDef, "Pack")}(instance, settings, resolver)"
						: $"(({KnownTypeSymbols.IJsonPackableFullName}) instance).JsonPack(settings ?? {KnownTypeSymbols.CrystalJsonSettingsFullName}.Json, resolver ?? {KnownTypeSymbols.CrystalJsonFullName}.DefaultResolver)";

					sb.AppendLine(typeDef.Type.IsValueType() ? "context.Enter();" : "context.Enter(instance);");
					sb.AppendLine($"var packed = {buildExpr};");
					sb.AppendLine(typeDef.Type.IsValueType() ? "context.Leave();" : "context.Leave(instance);");
					sb.AppendLine("return settings.IsReadOnly() ? packed.ToReadOnly() : packed;");
					sb.LeaveBlock("Pack");
					sb.NewLine();
					return;
				}

				// a .NET 11 union packs its active case value untagged (no envelope, no $type), matching System.Text.Json
				if (typeDef.IsUnion)
				{
					WriteUnionPack(sb, typeDef);
					sb.LeaveBlock("Pack");
					sb.NewLine();
					return;
				}

				// if the type is polymorphic, we have to dispatch to the corresponding serializer
				// (dispatch BEFORE Enter: the delegate packs THIS object, and its own Pack is what enters it)
				if (typeDef.IsPolymorphicRoot)
				{
					var derivedTypes = GetPolymorphicDispatchOrder(typeDef).ToList();
					if (derivedTypes.Count > 0 || typeDef.Type.IsAbstract)
					{ // an empty switch is a compiler warning
						sb.AppendLine("switch(instance)");
						sb.EnterBlock();
						foreach (var derivedType in derivedTypes)
						{
							sb.AppendLine($"case {derivedType.FullyQualifiedName} x: return {GetLocalSerializerRef(derivedType)}.Pack(ref context, x);");
						}
						if (typeDef.Type.IsAbstract) sb.AppendLine($"default: throw {KnownTypeSymbols.JsonSerializationExceptionFullName}.CannotPackDerivedTypeWithUnknownTypeDiscriminator(instance.GetType(), typeof({typeDef.Type.FullyQualifiedName}));");
						sb.LeaveBlock();
						sb.NewLine();
					}
					if (typeDef.Type.IsAbstract)
					{
						sb.LeaveBlock("Pack");
						sb.NewLine();
						return;
					}

					// an instance of the base type is packed below
					sb.AppendLine($"if (instance.GetType() != typeof({typeDef.Type.FullyQualifiedName})) throw {KnownTypeSymbols.JsonSerializationExceptionFullName}.CannotPackDerivedTypeWithUnknownTypeDiscriminator(instance.GetType(), typeof({typeDef.Type.FullyQualifiedName}));");
					sb.NewLine();
				}

				bool hasPolymorphicDefinition = this.PolymorphicMap.TryGetValue(typeDef.Type.Ref, out var polymorphicMetadata) & !typeDef.IsPolymorphicRoot;

				if (typeDef.Type.IsAbstract)
				{ // do we have a parent ?
					if (hasPolymorphicDefinition)
					{ // defer to the parent type which should have all the derived types under this one
						//PERF: we _could_ optimize by having a smaller switch with only de types under us?
						sb.AppendLine($"return {GetLocalSerializerRef(polymorphicMetadata.Parent)}.Pack(ref context, instance);");
					}
					else
					{
						WriteRuntimeTypeDispatch(sb, typeDef, static (converter) => $"return {converter}.Pack(ref context, x);");
						sb.AppendLine($"return context.PackDerivedValue(instance, typeof({typeDef.Type.FullyQualifiedName}), settings{this.DerivedValueNamingArgument});");
					}
					sb.LeaveBlock("Pack");
					sb.NewLine();
					return;
				}

				if (hasPolymorphicDefinition)
				{ // before Enter, since the converter of the derived type also enters this instance
					WriteDerivedTypeDispatch(sb, typeDef, polymorphicMetadata.Parent, static (converter) => $"return {converter}.Pack(ref context, x);");
				}
				else if (!typeDef.Type.IsSealed && !typeDef.IsPolymorphicRoot)
				{ // same as above: the instance is entered by the code that packs its runtime type
					sb.AppendLine($"if (instance.GetType() != typeof({typeDef.Type.FullyQualifiedName}))");
					sb.EnterBlock();
					WriteRuntimeTypeDispatch(sb, typeDef, static (converter) => $"return {converter}.Pack(ref context, x);");
					sb.AppendLine($"return context.PackDerivedValue(instance, typeof({typeDef.Type.FullyQualifiedName}), settings{this.DerivedValueNamingArgument});");
					sb.LeaveBlock();
					sb.NewLine();
				}

				// AFTER the null check, and not before: the arguments of AddMember are evaluated eagerly, so the deepest
				// object of a legal graph still calls this method once more for its own null member, one level past itself
				sb.Comment("a reference cycle has no JSON representation here, and an unguarded recursion would die on a StackOverflowException that no caller can catch: the context counts the levels and tracks the open ancestors");
				sb.AppendLine(typeDef.Type.IsValueType() ? "context.Enter();" : "context.Enter(instance);");
				sb.NewLine();

				// all the derived types that the polymorphic parent lists are already handled
				if (hasPolymorphicDefinition && !typeDef.Type.IsSealed)
				{
					sb.AppendLine($"if (instance.GetType() != typeof({typeDef.Type.FullyQualifiedName}))");
					sb.EnterBlock();
					sb.AppendLine($"throw {KnownTypeSymbols.JsonSerializationExceptionFullName}.CannotPackDerivedTypeWithUnknownTypeDiscriminator(instance.GetType(), typeof({typeDef.Type.FullyQualifiedName}));");
					sb.LeaveBlock("Pack");
					sb.NewLine();
				}

				sb.AppendLine($"var obj = new {KnownTypeSymbols.JsonObjectFullName}({typeDef.Members.Count});");
				sb.NewLine();

				if (hasPolymorphicDefinition)
				{
					sb.Comment("Add the discriminator property for this derived type");
					if (polymorphicMetadata.Discriminator is (string or int))
					{
						sb.AppendLine("obj[PropertyNames._TypeDiscriminatorProperty_] = PropertyEncodedNames._TypeDiscriminatorValue_;");
					}
					else if (polymorphicMetadata.Discriminator is null)
					{
						sb.AppendLine($"#error You must specify a valid type discriminator for derived type {typeDef.Name} of parent type {polymorphicMetadata.Parent.Name}");
					}
					else
					{
						sb.AppendLine($"#error Invalid discriminator value type for derived type {typeDef.Name} of parent type {polymorphicMetadata.Parent.Name}");
					}
					sb.NewLine();
				}
				else if (GetOwnDiscriminator(typeDef) is not null)
				{
					sb.Comment("Add the discriminator property for this type, which lists itself");
					sb.AppendLine($"obj[{GetOwnDiscriminatorScope(typeDef)}PropertyNames._TypeDiscriminatorProperty_] = PropertyEncodedNames._TypeDiscriminatorValue_;");
					sb.NewLine();
				}

				EmitCallbackInvocation(sb, typeDef, typeDef.OnSerializing, "instance", null);
				sb.NewLine();

				foreach (var member in typeDef.Members)
				{
					sb.Comment($"\"{member.Name}\" => {member.Type.FullName} {member.MemberName}{(member.IsKey ? ", KEY" : "")}{(member.IsField ? ", field" : ", prop")}{(member.IsRequired ? ", required" : "")}{(member.IsInitOnly ? ", initOnly" : member.IsReadOnly ? ", readOnly" : "")}{(member.IgnoreCondition != null ? $", [{member.IgnoreCondition}]" : "")}");

					var getterExpr = GetInstanceMemberReadExpr(typeDef, member);
					var packerExpr = GetMemberPackerExpression(member, getterExpr);
					if (HasZeroWrittenAsText(member)) packerExpr = $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackZeroValue({getterExpr}) ?? ({packerExpr})";

					if (member.IgnoreCondition == "Never")
					{ // always present, even as an explicit null
						sb.AppendLine($"obj.Add({GetLocalPropertyNameRef(member)}, {packerExpr});");
					}
					else if (member.IgnoreCondition == "WhenWritingNull")
					{ // omitted when null, regardless of the settings
						sb.AppendLine($"obj.AddIfNotNull({GetLocalPropertyNameRef(member)}, {packerExpr});");
					}
					else if (member.IgnoreCondition == "WhenWritingDefault")
					{ // omitted when equal to the member's default, regardless of the settings
						sb.AppendLine($"if ({GetIsNotDefaultExpr(member, getterExpr)})");
						sb.EnterBlock();
						sb.AppendLine($"obj.Add({GetLocalPropertyNameRef(member)}, {packerExpr});");
						sb.LeaveBlock();
					}
					else
					{
						bool isOmittedAsDefault = !IsDefaultAlwaysWritten(member) && (member.HasNonZeroDefault || !CanBeNull(member.Type));
						if (isOmittedAsDefault)
						{
							sb.AppendLine($"if (settings is not {{ HideDefaultValues: true }} || {GetIsNotDefaultExpr(member, getterExpr)})");
							sb.EnterBlock();
						}
						sb.AppendLine(CanBeNull(member.Type)
							? $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.AddMember(obj, {GetLocalPropertyNameRef(member)}, {packerExpr}, settings);"
							: $"obj.Add({GetLocalPropertyNameRef(member)}, {packerExpr});");
						if (isOmittedAsDefault) sb.LeaveBlock();
					}
					sb.NewLine();
				}
				EmitCallbackInvocation(sb, typeDef, typeDef.OnSerialized, "instance", null);

				sb.AppendLine(typeDef.Type.IsValueType() ? "context.Leave();" : "context.Leave(instance);");
				sb.AppendLine($"return settings.IsReadOnly() ? {KnownTypeSymbols.CrystalJsonMarshallFullName}.FreezeTopLevel(obj) : obj;");
				sb.LeaveBlock("Pack");
				sb.NewLine();
			}

			/// <summary>The packing walk's context type, threaded by ref through every generated <c>Pack</c> call</summary>
			private const string CrystalJsonPackContextFullName = "global::SnowBank.Data.Json.CrystalJsonPackContext";

			private void WriteSerializeMethod(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				sb.InheritDoc();
				sb.AppendLine($"void {KnownTypeSymbols.IJsonConverterInterfaceFullName}.Serialize(object? instance, {SystemTypeFullName} declaringType, {SystemTypeFullName}? runtimeType, {KnownTypeSymbols.CrystalJsonWriterFullName} writer)");
				sb.EnterBlock();
				if (typeDef.Type.IsValueType())
				{ // null cannot be cast into a value type, handle this specifically here
					sb.AppendLine("if (instance is null)");
					sb.EnterBlock();
					sb.AppendLine("writer.WriteNull();");
					sb.AppendLine("return;");
					sb.LeaveBlock();
				}
				// check that we have a compatible type
				sb.AppendLine($"if (instance is not {typeDef.Type.FullyQualifiedName} value)");
				sb.EnterBlock();
				sb.AppendLine($"throw {KnownTypeSymbols.CrystalJsonFullName}.Errors.Serialization_DoesNotKnowHowToSerializeType(runtimeType ?? declaringType);");
				sb.LeaveBlock();
				sb.AppendLine("Serialize(writer, value);");
				sb.LeaveBlock();
				sb.NewLine();

				if (typeDef.Type.IsValueType())
				{
					sb.XmlComment("/// <summary>Writes a JSON representation of a nullable value to the specified output</summary>");
					sb.AppendLine($"public void Serialize({KnownTypeSymbols.CrystalJsonWriterFullName} writer, {typeDef.Type.FullyQualifiedName}? instance)");
					sb.EnterBlock();
					sb.AppendLine("if (instance is null)");
					sb.EnterBlock();
					sb.AppendLine("writer.WriteNull();");
					sb.AppendLine("return;");
					sb.LeaveBlock();
					sb.AppendLine("Serialize(writer, instance.Value);");
					sb.LeaveBlock();
					sb.NewLine();
				}

				sb.InheritDoc();
				sb.AppendLine($"public void Serialize({KnownTypeSymbols.CrystalJsonWriterFullName} writer, {typeDef.Type.FullyQualifiedName}{(typeDef.Type.IsValueType() ? "" : "?")} instance)");
				sb.EnterBlock("Serialize()");

				// note: no incompatible-settings guard is needed here: the emitted names carry BOTH casings
				// (JsonEncodedPropertyName bakes the declared and camelCased literals, and the writer picks per
				// settings), so naming, like the value formats, is runtime-honorable - there is currently no
				// passed setting the generated code cannot honor. The no-silent-path-switch doctrine is enforced
				// where a real conflict exists: at generation time (CJSON0013, profile vs naming option).

				if (!typeDef.Type.IsValueType())
				{ // ref types can be null, we will write "null" in this case
					sb.AppendLine("if (instance is null)");
					sb.EnterBlock();
					sb.AppendLine("writer.WriteNull();");
					sb.AppendLine("return;");
					sb.LeaveBlock();
				}

				if (typeDef.HasSerializeHook)
				{ // the author took control of this facet in the container's scope; a hook takes precedence over the type's own method, which is
					// what lets a second container give a bespoke format to a type that already has one
					sb.AppendLine($"{GetHookRef(typeDef, "Serialize")}(writer, instance);");
					sb.LeaveBlock("Serialize()");
					sb.NewLine();
					return;
				}

				if (typeDef.DefersSerialize)
				{ // the type writes its own format: calling it is what keeps the container's bytes identical to the runtime path,
					// which defers to IJsonSerializable at the same point (before any polymorphic dispatch, so a derived instance
					// reaches its own override through the interface call)
					sb.AppendLine($"(({KnownTypeSymbols.IJsonSerializableFullName}) instance).JsonSerialize(writer);");
					sb.LeaveBlock("Serialize()");
					sb.NewLine();
					return;
				}

				// a .NET 11 union writes its active case value untagged (no envelope, no $type), matching System.Text.Json
				if (typeDef.IsUnion)
				{
					WriteUnionSerialize(sb, typeDef);
					sb.LeaveBlock("Serialize()");
					sb.NewLine();
					return;
				}

				// if the type is polymorphic, we have to dispatch to the corresponding serializer
				if (typeDef.IsPolymorphicRoot)
				{
					var derivedTypes = GetPolymorphicDispatchOrder(typeDef).ToList();
					if (derivedTypes.Count > 0 || typeDef.Type.IsAbstract)
					{ // an empty switch is a compiler warning
						sb.AppendLine("switch(instance)");
						sb.EnterBlock();
						foreach (var derivedType in derivedTypes)
						{
							sb.AppendLine($"case {derivedType.FullyQualifiedName} x: {GetLocalSerializerRef(derivedType)}.Serialize(writer, x); return;");
						}
						if (typeDef.Type.IsAbstract) sb.AppendLine($"default: throw {KnownTypeSymbols.JsonSerializationExceptionFullName}.CannotSerializeDerivedTypeWithoutTypeDiscriminator(instance.GetType(), typeof({typeDef.Type.FullyQualifiedName}));");
						sb.LeaveBlock();
						sb.NewLine();
					}
					if (typeDef.Type.IsAbstract)
					{
						sb.LeaveBlock("Serialize()");
						sb.NewLine();
						return;
					}

					// an instance of the base type is written below
					sb.AppendLine($"if (instance.GetType() != typeof({typeDef.Type.FullyQualifiedName})) throw {KnownTypeSymbols.JsonSerializationExceptionFullName}.CannotSerializeDerivedTypeWithoutTypeDiscriminator(instance.GetType(), typeof({typeDef.Type.FullyQualifiedName}));");
					sb.NewLine();
				}

				bool hasPolymorphicDefinition = this.PolymorphicMap.TryGetValue(typeDef.Type.Ref, out var polymorphicMetadata) & !typeDef.IsPolymorphicRoot;

				if (typeDef.Type.IsAbstract)
				{ // do we have a parent ?
					if (hasPolymorphicDefinition)
					{ // defer to the parent type which should have all the derived types under this one
						//REVIEW: TODO: we _could_ optimize by having a smaller switch with only de types under us?
						sb.AppendLine($"{GetLocalSerializerRef(polymorphicMetadata.Parent)}.Serialize(writer, instance);");
					}
					else
					{
						WriteRuntimeTypeDispatch(sb, typeDef, static (converter) => $"{converter}.Serialize(writer, x); return;");
						sb.AppendLine($"writer.VisitDerivedValue(instance, typeof({typeDef.Type.FullyQualifiedName}){this.DerivedValueNamingArgument});");
					}
					sb.LeaveBlock("Serialize()");
					sb.NewLine();
					return;
				}

				if (hasPolymorphicDefinition)
				{
					WriteDerivedTypeDispatch(sb, typeDef, polymorphicMetadata.Parent, static (converter) => $"{converter}.Serialize(writer, x); return;");
				}

				// if the type is not sealed, we may have a derived type, we must defer serialization to this type!
				if (!typeDef.Type.IsSealed && !typeDef.IsPolymorphicRoot)
				{
					sb.AppendLine($"if (instance.GetType() != typeof({typeDef.Type.FullyQualifiedName}))");
					sb.EnterBlock();
					if (hasPolymorphicDefinition)
					{ // all the derived types that the polymorphic parent lists are already handled
						sb.AppendLine($"throw new {NotSupportedExceptionFullName}(\"Cannot serialize a polymorphic type. You must add at least one [JsonDerivedType] to the base class or interface.\");");
					}
					else
					{
						WriteRuntimeTypeDispatch(sb, typeDef, static (converter) => $"{converter}.Serialize(writer, x); return;");
						sb.AppendLine($"writer.VisitDerivedValue(instance, typeof({typeDef.Type.FullyQualifiedName}){this.DerivedValueNamingArgument});");
						sb.AppendLine("return;");
					}
					sb.LeaveBlock();
				}

				sb.NewLine();
				sb.Comment("a reference cycle has no JSON representation here, and an unguarded recursion would die on a StackOverflowException that no caller can catch: the writer counts the levels and raises the same typed error the reflection path raises");
				if (typeDef.Type.IsValueType())
				{
					// passing typeof(T) instead of the instance avoids boxing the struct on the happy path just to name it in a
					// failure message that never differs from the static type anyway, since a struct cannot be further derived
					sb.AppendLine($"writer.EnterDepth(typeof({typeDef.Type.FullyQualifiedName}));");
				}
				else
				{
					// reference types are not boxed by the object-typed overload, and instance.GetType() can be more derived than
					// the static type here (a sealed/non-polymorphic reference type still reaches this body), so keep the instance
					// to preserve that fidelity in the failure message
					sb.AppendLine("writer.EnterDepth(instance);");
				}
				sb.AppendLine("var state = writer.BeginObject();");

				if (hasPolymorphicDefinition)
				{
					sb.Comment("Add the discriminator property for this derived type");
					if (polymorphicMetadata.Discriminator is (string or int))
					{
						sb.AppendLine("writer.WriteField(PropertyEncodedNames._TypeDiscriminatorProperty_, PropertyNames._TypeDiscriminatorValue_);");
					}
					else
					{
						sb.AppendLine("#error Invalid discriminator value type");
					}
				}
				else if (GetOwnDiscriminator(typeDef) is not null)
				{
					sb.Comment("Add the discriminator property for this type, which lists itself");
					sb.AppendLine($"writer.WriteField({GetOwnDiscriminatorScope(typeDef)}PropertyEncodedNames._TypeDiscriminatorProperty_, PropertyNames._TypeDiscriminatorValue_);");
				}

				EmitCallbackInvocation(sb, typeDef, typeDef.OnSerializing, "instance", null);

				foreach (var member in typeDef.Members)
				{
					this.WriteMemberSerializer(sb, typeDef, member);
				}
				sb.NewLine();

				EmitCallbackInvocation(sb, typeDef, typeDef.OnSerialized, "instance", null);

				sb.AppendLine("writer.EndObject(state);");
				sb.AppendLine("writer.LeaveDepth();");
				sb.LeaveBlock("Serialize()");
				sb.NewLine();
			}

			/// <summary>Emits the streaming Serialize body of a union: writes the active case value untagged.</summary>
			private void WriteUnionSerialize(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				// non-boxing when every case exposes a 'bool TryGetValue(out TCase)'; otherwise switch on the boxed Value
				bool nonBoxing = typeDef.UnionCases.Count > 0 && typeDef.UnionCases.All(static c => c.HasTryGetValue);
				int i = 0;
				if (nonBoxing)
				{
					foreach (var caseType in typeDef.UnionCases.Select(static c => c.Type))
					{
						sb.AppendLine($"if (instance.TryGetValue(out {caseType.FullyQualifiedName} v{i}))");
						sb.EnterBlock();
						WriteUnionCaseSerialize(sb, caseType, $"v{i}");
						sb.AppendLine("return;");
						sb.LeaveBlock();
						++i;
					}
					sb.AppendLine("writer.WriteNull();");
				}
				else
				{
					sb.AppendLine("switch (instance.Value)");
					sb.EnterBlock();
					foreach (var caseType in GetBoxedUnionCases(typeDef))
					{
						var (pattern, valueExpr) = GetUnionCasePattern(caseType, i);
						sb.AppendLine($"case {pattern}:");
						sb.EnterBlock();
						WriteUnionCaseSerialize(sb, caseType, valueExpr);
						sb.AppendLine("break;");
						sb.LeaveBlock();
						++i;
					}
					sb.AppendLine("case null: writer.WriteNull(); break;");
					sb.AppendLine($"default: throw {KnownTypeSymbols.CrystalJsonFullName}.Errors.Serialization_DoesNotKnowHowToSerializeType(instance.Value?.GetType() ?? typeof(object));");
					sb.LeaveBlock();
				}
			}

			/// <summary>Returns the types that the boxed value of a union can have, derived types before their base types.</summary>
			private List<TypeMetadata> GetBoxedUnionCases(CrystalJsonTypeMetadata typeDef)
				=> typeDef.UnionCases
					.OrderBy(static c => c.DerivedCaseCount)
					.Select(static c => c.Type.NullableOfType ?? c.Type) // a boxed int? is an int
					.GroupBy(static t => t.Ref)
					.Select(static g => g.First())
					.ToList();

			/// <summary>Returns the pattern that matches a boxed union case, and the expression of its value.</summary>
			private static (string Pattern, string Value) GetUnionCasePattern(TypeMetadata caseType, int index)
			{
				string type = caseType.FullyQualifiedName;
				return type.StartsWith("(", StringComparison.Ordinal)
					? ($"{{ }} v{index} when v{index}.GetType() == typeof({type})", $"(({type}) v{index})") // "(int, string) v" would be a positional pattern
					: ($"{type} v{index}", $"v{index}");
			}

			/// <summary>Emits a single union case value on the streaming writer, unnamed.</summary>
			private void WriteUnionCaseSerialize(CSharpCodeBuilder sb, TypeMetadata caseType, string valueExpr)
			{
				if (IsFastPathSerializable(caseType))
				{
					sb.AppendLine($"writer.WriteValue({valueExpr});");
				}
				else if (IsLocallyGeneratedType(caseType, out var target, out _))
				{
					sb.AppendLine($"{GetLocalSerializerRef(target)}.Serialize(writer, {valueExpr});");
				}
				else
				{
					sb.AppendLine($"{KnownTypeSymbols.CrystalJsonVisitorFullName}.VisitValue<{caseType.FullyQualifiedNameAnnotated}>({valueExpr}, writer);");
				}
			}

			/// <summary>Emits the Pack body of a union: returns the active case value as a JsonValue, untagged.</summary>
			private void WriteUnionPack(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				bool nonBoxing = typeDef.UnionCases.Count > 0 && typeDef.UnionCases.All(static c => c.HasTryGetValue);
				int i = 0;
				if (nonBoxing)
				{
					foreach (var caseType in typeDef.UnionCases.Select(static c => c.Type))
					{
						sb.AppendLine($"if (instance.TryGetValue(out {caseType.FullyQualifiedName} v{i}))");
						sb.EnterBlock();
						sb.AppendLine($"return {GetUnionCasePackExpression(caseType, $"v{i}")};");
						sb.LeaveBlock();
						++i;
					}
					sb.AppendLine($"return {KnownTypeSymbols.JsonNullFullName}.Null;");
				}
				else
				{
					sb.AppendLine("switch (instance.Value)");
					sb.EnterBlock();
					foreach (var caseType in GetBoxedUnionCases(typeDef))
					{
						var (pattern, valueExpr) = GetUnionCasePattern(caseType, i);
						sb.AppendLine($"case {pattern}: return {GetUnionCasePackExpression(caseType, valueExpr)};");
						++i;
					}
					sb.AppendLine($"case null: return {KnownTypeSymbols.JsonNullFullName}.Null;");
					sb.AppendLine($"default: throw {KnownTypeSymbols.CrystalJsonFullName}.Errors.Serialization_DoesNotKnowHowToSerializeType(instance.Value?.GetType() ?? typeof(object));");
					sb.LeaveBlock();
				}
			}

			/// <summary>Emits the Unpack body of a union: reads the case that matches the document.</summary>
			private void WriteUnionUnpack(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				string unionType = typeDef.Type.FullyQualifiedName;
				sb.AppendLine("switch (GetUnionCases().Select(value))");
				sb.EnterBlock();
				int i = 0;
				foreach (var caseType in typeDef.UnionCases.Select(static c => c.Type))
				{
					string expr = TryGetConverterExpr(caseType, out var converter)
						? $"{converter}.Unpack(value, resolver)"
						: $"value.Bind<{caseType.FullyQualifiedNameAnnotated}>(default, resolver)";
					sb.AppendLine($"case {i}: return new {unionType}({expr}!);");
					++i;
				}
				sb.AppendLine("default: return default!;"); // null or missing
				sb.LeaveBlock();
			}

			/// <summary>Emits the object that selects the case of a union. The rules are in the runtime library, and are the same for both serializers.</summary>
			private void WriteUnionCaseSelector(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef)
			{
				sb.AppendLine($"private static {KnownTypeSymbols.JsonUnionCaseSelectorFullName}? m_unionCases;");
				sb.NewLine();
				sb.AppendLine($"private static {KnownTypeSymbols.JsonUnionCaseSelectorFullName} GetUnionCases() => m_unionCases ??= new {KnownTypeSymbols.JsonUnionCaseSelectorFullName}(");
				sb.AppendLine($"	typeof({typeDef.Type.FullyQualifiedName}),");
				sb.AppendLine($"	new {KnownTypeSymbols.JsonUnionCaseFullName}[]");
				sb.EnterBlock();
				foreach (var unionCase in typeDef.UnionCases)
				{
					var caseType = unionCase.Type;
					var concrete = caseType.NullableOfType ?? caseType;
					bool isLocal = IsLocallyGeneratedType(caseType, out var target, out _);

					var flags = new List<string>();
					if (unionCase.ReadsItself || (isLocal && target!.HasUnpackHook)) flags.Add($"{KnownTypeSymbols.JsonUnionCaseFlagsFullName}.ReadsItself");
					if (concrete.KeyType is not null || concrete.ReadOnlyKeyType is not null) flags.Add($"{KnownTypeSymbols.JsonUnionCaseFlagsFullName}.Dictionary");
					if (flags.Count == 0) flags.Add($"{KnownTypeSymbols.JsonUnionCaseFlagsFullName}.None");

					string definition = !unionCase.CanHaveDiscriminator ? "null"
						: isLocal ? $"static () => {GetLocalSerializerRef(target!)}.GetDefinition()"
						: $"static () => {KnownTypeSymbols.CrystalJsonFullName}.IsReflectionSupported ? {KnownTypeSymbols.CrystalJsonFullName}.DefaultResolver.ResolveJsonType(typeof({caseType.FullyQualifiedName})) : null";
					sb.AppendLine($"new {KnownTypeSymbols.JsonUnionCaseFullName}(typeof({caseType.FullyQualifiedName}), {string.Join(" | ", flags)}, {definition}),");
				}
				sb.LeaveBlock();
				sb.AppendLine(");");
				sb.NewLine();
			}

			/// <summary>Returns the expression that packs a single union case value into a JsonValue.</summary>
			private string GetUnionCasePackExpression(TypeMetadata caseType, string valueExpr)
			{
				if (IsLocallyGeneratedType(caseType, out var target, out _))
				{
					return $"{GetLocalSerializerRef(target)}.Pack(ref context, {valueExpr})";
				}
				var concrete = caseType.NullableOfType ?? caseType;
				if (concrete.IsBooleanLike()) return $"{KnownTypeSymbols.JsonBooleanFullName}.Return({valueExpr})";
				if (IsPackedWithSettings(concrete)) return $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackValue({valueExpr}, settings)";
				if (concrete.IsStringLike()) return $"{KnownTypeSymbols.JsonStringFullName}.Return({valueExpr})";
				if (concrete.IsNumberLike()) return $"{KnownTypeSymbols.JsonNumberFullName}.Return({valueExpr})";
				if (concrete.IsDateLike()) return $"{KnownTypeSymbols.JsonDateTimeFullName}.Return({valueExpr})";
				return $"{KnownTypeSymbols.JsonValueFullName}.FromValue({valueExpr}, settings, resolver)";
			}

			/// <summary>Tests if the settings change the value that a scalar is packed into</summary>
			/// <remarks>The default form of these types cannot hold <c>Guid.Empty</c>, or the offset of <c>DateTimeOffset.MinValue</c>.</remarks>
			private static bool IsPackedWithSettings(TypeMetadata type) => type.IsGuid() || type.IsDateTimeOffset();

			private string GetMemberPackerExpression(CrystalJsonMemberMetadata member, string getterExpr)
			{
				if (member.CustomConverterType != null)
				{ // a custom converter takes over the member's format form
					if (!member.CustomConverterHasPacker)
					{ // asymmetric converter without the packing facet: any attempt to serialize throws
						return $"/* member-converter (missing packer facet) */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingPackerFacet(typeof({member.CustomConverterType}), typeof({(member.Type.NullableOfType ?? member.Type).FullyQualifiedName}))";
					}
					if (member.Type.IsValueType() && member.Type.NullableOfType is null)
					{
						return $"/* member-converter */ {GetMemberConverterRef(member)}.Pack(ref context, {getterExpr})";
					}
					return $"/* member-converter */ {getterExpr} is {{ }} v{member.MemberName} ? {GetMemberConverterRef(member)}.Pack(ref context, v{member.MemberName}) : {KnownTypeSymbols.JsonNullFullName}.Null";
				}

				if (member.EnumFormat is "String" or "Number" && (member.Type.NullableOfType ?? member.Type).IsEnum())
				{ // [JsonProperty(EnumFormat = ...)] forces the output form for this member, regardless of the settings
					var packHelper = $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackEnum{member.EnumFormat}";
					if (member.Type.NullableOfType is null)
					{
						return $"/* enum-format */ {packHelper}({getterExpr})";
					}
					return $"/* enum-format */ {getterExpr} is {{ }} v{member.MemberName} ? {packHelper}(v{member.MemberName}) : {KnownTypeSymbols.JsonNullFullName}.Null";
				}

				if (member.NumberFormat is "String" && IsNumberFormatCapable(member.Type.NullableOfType ?? member.Type))
				{ // [JsonProperty(NumberFormat = String)] forces the string form for this numeric member
					var packHelper = $"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackNumberString";
					if (member.Type.NullableOfType is null)
					{
						return $"/* number-format */ {packHelper}({getterExpr})";
					}
					return $"/* number-format */ {getterExpr} is {{ }} v{member.MemberName} ? {packHelper}(v{member.MemberName}) : {KnownTypeSymbols.JsonNullFullName}.Null";
				}

				if (IsLocallyGeneratedType(member.Type, out var target, out _))
				{ // one level deeper: this is a nested object, and the callee's own guard is what stops a cycle running through it
					return $"/* local-serializer */ {GetLocalSerializerRef(target)}.Pack(ref context, {getterExpr})";
				}

				if (TryGetCollectionConverterRef(member, out var collectionConverterRef))
				{ // a nested collection, or a type of collection without a dedicated helper
					return $"/* collection-converter */ {collectionConverterRef}.Pack(ref context, {getterExpr}!)";
				}

				// unwrap any Nullable<T> (most packing methods handle both!)
				var concreteType = member.Type.NullableOfType ?? member.Type;
				if (concreteType.IsBooleanLike())
				{
					return $"/* fast-boolean */ {KnownTypeSymbols.JsonBooleanFullName}.Return({getterExpr})";
				}
				if (IsPackedWithSettings(concreteType))
				{
					return $"/* packed-with-settings */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackValue({getterExpr}, settings)";
				}
				if (concreteType.IsStringLike())
				{
					return $"/* fast-string */ {KnownTypeSymbols.JsonStringFullName}.Return({getterExpr})";
				}
				if (concreteType.IsNumberLike())
				{
					return $"/* fast-number */ {KnownTypeSymbols.JsonNumberFullName}.Return({getterExpr})";
				}
				if (concreteType.IsDateLike())
				{
					return $"/* fast-date */ {KnownTypeSymbols.JsonDateTimeFullName}.Return({getterExpr})";
				}

				if (member.Type.JsonType() is not JsonPrimitiveType.None)
				{
					// it's already a JSON value, but we may need to convert it to readonly!
					return $"/* fast-json */ settings.IsReadOnly() ? ({getterExpr})?.ToReadOnly() : ({getterExpr})";
				}

				if (concreteType.JsonType() is not JsonPrimitiveType.None)
				{
					return $"/* direct-json-value */ {getterExpr}";
				}

				if (concreteType.IsJsonPackable())
				{
					return $"/* packable */ {KnownTypeSymbols.JsonValueFullName}.FromValue({getterExpr}, settings, resolver)";
				}

				if (concreteType.IsDictionary(out var keyType, out var valueType))
				{
					if (keyType.IsString())
					{
						if (IsLocallyGeneratedType(valueType, out target, out _))
						{
							return $"/* local-string-dict */ {GetLocalSerializerRef(target)}.PackObject(ref context, {getterExpr}!)";
						}
					}
					else if (keyType.IsInt32())
					{
						if (IsLocallyGeneratedType(valueType, out target, out _))
						{
							return $"/* local-int-dict */ {GetLocalSerializerRef(target)}.PackObject(ref context, {getterExpr}!)";
						}
					}
					// any other dictionary is packed as an object by the runtime, and not as a sequence of pairs
				}
				else if (!IsReadOnlyDictionary(concreteType) && !IsByteSequence(concreteType) && concreteType.IsEnumerable(out var elemType))
				{
					// if the elem type is a local type, we will use the generated serializer
					if (IsLocallyGeneratedType(elemType, out target, out _))
					{
						if (concreteType.IsArray())
						{
							return $"/* local-pack-array */ {GetLocalSerializerRef(target)}!.PackArray(ref context, {getterExpr}!)";
						}
						if (concreteType.IsList())
						{
							return $"/* local-pack-list */ {GetLocalSerializerRef(target)}.PackList(ref context, {getterExpr}!)";
						}
						if (!elemType.IsValueType())
						{
							return $"/* local-pack-enumerable */ {GetLocalSerializerRef(target)}!.PackEnumerable(ref context, {getterExpr}!)";
						}
					}
					else if (elemType.IsPrimitive)
					{ // for primitive types, we should have a fast direct implementation
						if (concreteType.IsArray())
						{
							return $"/* fast-pack-array */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackArray({getterExpr}!, settings, resolver)";
						}
						if (concreteType.IsList())
						{
							return $"/* fast-pack-list */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackList({getterExpr}!, settings, resolver)";
						}
						if (!concreteType.IsValueType())
						{
							return $"/* fast-pack-enumerable */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackEnumerable({getterExpr}!, settings, resolver)";
						}
					}
					else
					{ // otherwise, use runtime serialization
						if (concreteType.IsArray())
						{
							return $"/* fallback-pack-array */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackArray({getterExpr}!, settings, resolver)";
						}
						if (concreteType.IsList())
						{
							return $"/* fallback-pack-list */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackList({getterExpr}!, settings, resolver)";
						}
						if (!concreteType.IsValueType())
						{
							return $"/* fallback-pack-enumerable */ {KnownTypeSymbols.JsonSerializerExtensionsFullName}.PackEnumerable({getterExpr}!, settings, resolver)";
						}
					}
				}

				return $"/* fallback */ {KnownTypeSymbols.JsonValueFullName}.FromValue({getterExpr}, settings, resolver)";
			}

			private static string ConvertDiscriminatorValueToJsonLiteral(object? value) => value switch
			{
				string s => $"{KnownTypeSymbols.JsonStringFullName}.Return({CSharpCodeBuilder.Constant(s)})",
				int n => $"{KnownTypeSymbols.JsonNumberFullName}.Return({CSharpCodeBuilder.Constant(n)})",
				_ => "null"
			};

			private static bool IsFastPathSerializable(TypeMetadata type)
			{
				// Note: we assume we always have Nullable<T> variants helpers in the fast path!
				type = type.NullableOfType ?? type;

				switch (type.SpecialType)
				{
					case SpecialType.System_Boolean:
					case SpecialType.System_Char:
					case SpecialType.System_SByte:
					case SpecialType.System_Byte:
					case SpecialType.System_Int16:
					case SpecialType.System_UInt16:
					case SpecialType.System_Int32:
					case SpecialType.System_UInt32:
					case SpecialType.System_Int64:
					case SpecialType.System_UInt64:
					case SpecialType.System_Decimal:
					case SpecialType.System_Single:
					case SpecialType.System_Double:
					case SpecialType.System_String:
					case SpecialType.System_DateTime:
					{
						return true;
					}
				}

				if (type.NameSpace == "System")
				{
					switch (type.Name)
					{
						case nameof(DateTimeOffset):
						case nameof(Guid):
						case "DateOnly":
						case "TimeOnly":
						case "Int128":
						case "UInt128":
						case "Half":
						{
							return true;
						}
					}
				}

				if (type.NameSpace == "NodaTime")
				{
					switch (type.Name)
					{
						case "Instant":
						case "Duration":
						//TODO: add more!
						{
							return true;
						}
					}
				}

				return false;
			}

			/// <summary>Name of the static field holding the custom converter instance for a member</summary>
			private static string GetMemberConverterRef(CrystalJsonMemberMetadata member) => $"{member.MemberName}Converter";

			/// <summary>Test if a type has some locally generated serialization methods</summary>
			private bool IsLocallyGeneratedType(TypeRef type, [MaybeNullWhen(false)] out CrystalJsonTypeMetadata metadata)
			{
				return this.TypeMap.TryGetValue(type, out metadata);
			}

			/// <summary>Tests if a type is an <see cref="IReadOnlyDictionary{TKey,TValue}"/> that does not implement <see cref="IDictionary{TKey,TValue}"/>, and would pass for a sequence of pairs</summary>
			private static bool IsReadOnlyDictionary(TypeMetadata type) => type.KeyType is null && type.ReadOnlyKeyType is not null;

			/// <summary>Tests if a type holds binary data, which can be read from a Base64 string or from an array of numbers</summary>
			private static bool IsByteSequence(TypeMetadata type)
				=> type.ElementType is { SpecialType: SpecialType.System_Byte }
				&& (type.IsArray() || type is { NameSpace: "System.Collections.Immutable", Name: "ImmutableArray" });

			/// <summary>Tests if a sequence is not an array in the documents of this container, and cannot have an array proxy</summary>
			/// <remarks><c>DataContractJsonSerializer</c> writes a <c>byte[]</c> as an array of numbers, and some collections as an object with their private fields.</remarks>
			private bool IsNotWrittenAsArray(TypeMetadata type)
			{
				bool isLegacy = this.Metadata.OutputProfile == "DataContractCompat";
				// the settings and the type of the value select the form of a sequence of bytes, which can be a Base64 string
				if (!isLegacy && type is { NameSpace: "System.Collections.Generic", Name: "IEnumerable" or "ICollection" or "IList" or "IReadOnlyCollection" or "IReadOnlyList", ElementType.SpecialType: SpecialType.System_Byte }) return true;
				return IsByteSequence(type) ? !(isLegacy && type.IsArray()) : isLegacy && (type.NameSpace, type.Name) is
					("System", "ArraySegment")
					or ("System.Collections.Generic", "Queue" or "Stack")
					or ("System.Collections.ObjectModel", "ReadOnlyCollection");
			}

			/// <summary>Test if a type has some locally generated serialization methods</summary>
			private bool IsLocallyGeneratedType(TypeMetadata type, [MaybeNullWhen(false)] out CrystalJsonTypeMetadata metadata, out bool nullableOfT)
			{
				nullableOfT = type.IsNullableOfT(out var underlyingType);
				if ((underlyingType ?? type).UsesRuntimeSerializer)
				{
					metadata = null;
					return false;
				}

				return this.IsLocallyGeneratedType((underlyingType ?? type).Ref, out metadata);
			}

			#region Collection converters...

			/// <summary>Tests if the keys of a dictionary have the same text form when they are written and when they are read</summary>
			private static bool IsSupportedDictionaryKey(TypeMetadata type)
				=> type.NullableOfType is null && (IsFastPathSerializable(type) || type.IsEnum() || type.NameSpace switch
				{
					"System" => type.Name is "IntPtr" or "UIntPtr" or "TimeSpan" or "Uri" or "Version" or "Uuid48" or "Uuid64" or "Uuid80" or "Uuid96" or "Uuid128",
					"NodaTime" => type.Name is "LocalDate" or "LocalTime" or "LocalDateTime" or "ZonedDateTime" or "OffsetDateTime" or "Offset",
					_ => false
				});

			/// <summary>Tests if an array has a single dimension, with items of the given type</summary>
			private static bool IsVector(TypeMetadata arrayType, TypeMetadata elemType)
			{
				// the rank of an array is written before the ranks of its items: "T[,][]" is a two-dimensional array of "T[]"
				string name = arrayType.FullyQualifiedName;
				string elemName = elemType.FullyQualifiedName;
				int start = elemName.IndexOf('[');
				string root = start < 0 ? elemName : elemName.Substring(0, start);
				return name.StartsWith(root + "[]", StringComparison.Ordinal);
			}

			/// <summary>Returns the expression that creates a sequence from an array named <c>items</c>, for the types that are not filled with <c>Add</c></summary>
			private static string? GetSequenceFactoryExpr(TypeMetadata type, TypeMetadata elemType)
			{
				string item = elemType.FullyQualifiedName;
				switch (type.NameSpace)
				{
					case "System.Collections.Generic":
					{
						switch (type.Name)
						{
							case "IList" or "ICollection": return $"new global::System.Collections.Generic.List<{item}>(items)";
							case "IEnumerable" or "IReadOnlyCollection" or "IReadOnlyList": return $"new global::System.Collections.ObjectModel.ReadOnlyCollection<{item}>(items)";
							case "ISet" or "IReadOnlySet": return $"new global::System.Collections.Generic.HashSet<{item}>(items)";
							case "Queue": return $"new {type.FullyQualifiedName}(items)";
							case "Stack": return $"new {type.FullyQualifiedName}(global::System.Linq.Enumerable.Reverse<{item}>(items))"; // the first item of the document is the top of the stack
						}
						break;
					}
					case "System.Collections.ObjectModel":
					{
						if (type.Name is "ReadOnlyCollection") return $"new {type.FullyQualifiedName}(items)";
						if (type.Name is "ReadOnlySet") return $"new {type.FullyQualifiedName}(new global::System.Collections.Generic.HashSet<{item}>(items))";
						break;
					}
					case "System.Collections.Concurrent":
					{
						switch (type.Name)
						{
							case "IProducerConsumerCollection": return $"new global::System.Collections.Concurrent.ConcurrentQueue<{item}>(items)";
							case "ConcurrentQueue" or "ConcurrentBag": return $"new {type.FullyQualifiedName}(items)";
							case "ConcurrentStack": return $"new {type.FullyQualifiedName}(global::System.Linq.Enumerable.Reverse<{item}>(items))";
						}
						break;
					}
					case "System.Collections.Immutable":
					{
						switch (type.Name)
						{
							case "ImmutableList" or "IImmutableList": return $"global::System.Collections.Immutable.ImmutableList.Create<{item}>(items)";
							case "ImmutableHashSet" or "IImmutableSet": return $"global::System.Collections.Immutable.ImmutableHashSet.Create<{item}>(items)";
							case "ImmutableSortedSet": return $"global::System.Collections.Immutable.ImmutableSortedSet.Create<{item}>(items)";
							case "ImmutableQueue" or "IImmutableQueue": return $"global::System.Collections.Immutable.ImmutableQueue.Create<{item}>(items)";
							case "ImmutableStack" or "IImmutableStack": return $"global::System.Collections.Immutable.ImmutableStack.CreateRange<{item}>(global::System.Linq.Enumerable.Reverse<{item}>(items))"; // the first item of the document is the top of the stack
						}
						break;
					}
					case "System.Collections.Frozen":
					{
						if (type.Name is "FrozenSet") return $"global::System.Collections.Frozen.FrozenSet.ToFrozenSet<{item}>(items)";
						break;
					}
				}
				return null;
			}

			/// <summary>Returns the expression that creates a dictionary from a <c>Dictionary&lt;TKey, TValue&gt;</c> named <c>entries</c>, for the types that are not filled with <c>Add</c></summary>
			private static string? GetDictionaryFactoryExpr(TypeMetadata type) => (type.NameSpace, type.Name) switch
			{
				("System.Collections.Generic", "IDictionary" or "IReadOnlyDictionary") => "entries",
				("System.Collections.ObjectModel", "ReadOnlyDictionary") => $"new {type.FullyQualifiedName}(entries)",
				("System.Collections.Immutable", "ImmutableDictionary" or "IImmutableDictionary") => "global::System.Collections.Immutable.ImmutableDictionary.CreateRange(entries)",
				("System.Collections.Immutable", "ImmutableSortedDictionary") => "global::System.Collections.Immutable.ImmutableSortedDictionary.CreateRange(entries)",
				("System.Collections.Frozen", "FrozenDictionary") => "global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(entries)",
				_ => null
			};

			/// <summary>Returns the expression of a converter for a generated type, or for a collection of a generated type at any depth</summary>
			/// <returns><see langword="false"/> if the innermost type has no generated converter, or if the runtime handles the type of collection</returns>
			private bool TryGetConverterExpr(TypeMetadata type, [MaybeNullWhen(false)] out string expr)
			{
				if (IsLocallyGeneratedType(type, out var target, out var isNullableOfT))
				{
					expr = GetLocalSerializerRef(target);
					if (isNullableOfT) expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Nullable<{target.Type.FullyQualifiedName}>({expr})";
					return true;
				}

				if (type.NullableOfType is not null)
				{
					if (!TryGetConverterExpr(type.NullableOfType, out expr)) return false;
					expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Nullable<{type.NullableOfType.FullyQualifiedName}>({expr})";
					return true;
				}

				expr = null;
				if (type is { NameSpace: "System.Collections.Immutable", Name: "ImmutableArray", ElementType: not null } or { NameSpace: "System", Name: "ArraySegment", ElementType: not null })
				{
					if (!TryGetConverterExpr(type.ElementType, out var structItemExpr)) return false;
					expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.{type.Name}<{type.ElementType.FullyQualifiedName}>({structItemExpr})";
					return true;
				}

				if (type.IsPrimitive || type.IsValueType() || type.JsonType() is not JsonPrimitiveType.None || type.IsJsonSerializable() || type.IsJsonPackable() || type.IsJsonDeserializable() || type.HasJsonConverterAttribute)
				{ // the runtime calls the custom converter
					return false;
				}

				string typeName = type.FullyQualifiedName;
				bool isFillable = type is { TypeKind: TypeKind.Class, IsAbstract: false, HasDefaultConstructor: true };

				var keyType = type.KeyType ?? type.ReadOnlyKeyType;
				var valueType = type.ValueType ?? type.ReadOnlyValueType;
				if (keyType is not null && valueType is not null)
				{
					if (!IsSupportedDictionaryKey(keyType) || !TryGetConverterExpr(valueType, out var valueExpr))
					{
						return false;
					}
					string entry = $"{keyType.FullyQualifiedName}, {valueType.FullyQualifiedName}";
					if (type is { NameSpace: "System.Collections.Generic", Name: "Dictionary" })
					{
						expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Dictionary<{entry}>({valueExpr})";
					}
					else if (GetDictionaryFactoryExpr(type) is { } dictionaryFactory)
					{
						expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Dictionary<{typeName}, {entry}>({valueExpr}, static (entries) => {dictionaryFactory})";
					}
					else if (isFillable && type.KeyType is not null)
					{
						expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Dictionary<{typeName}, {entry}>({valueExpr})";
					}
					return expr is not null;
				}

				if (!type.IsEnumerable(out var elemType) || !TryGetConverterExpr(elemType, out var elemExpr))
				{
					return false;
				}

				string item = elemType.FullyQualifiedName;
				if (type.IsArray())
				{
					if (IsVector(type, elemType)) expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Array<{item}>({elemExpr})";
				}
				else if (type.IsList())
				{
					expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.List<{item}>({elemExpr})";
				}
				else if (GetSequenceFactoryExpr(type, elemType) is { } sequenceFactory)
				{
					expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Sequence<{typeName}, {item}>({elemExpr}, static (items) => {sequenceFactory})";
				}
				else if (isFillable && type.ImplementsGenericICollection)
				{
					expr = $"{KnownTypeSymbols.JsonCollectionConvertersFullName}.Collection<{typeName}, {item}>({elemExpr})";
				}
				return expr is not null;
			}

			/// <summary>Tests if the writer, the packer and the deserializer all have a dedicated method for this collection of a generated type</summary>
			private bool HasDedicatedCollectionMethods(TypeMetadata type)
			{
				if (type.IsDictionary(out var keyType, out var valueType))
				{
					return type.NameSpace is "System.Collections.Generic"
						&& ((keyType.IsString() && type.Name is "Dictionary" or "IDictionary") || (keyType.IsInt32() && type.Name is "Dictionary"))
						&& IsLocallyGeneratedType(valueType, out _, out var isNullableValue)
						&& !isNullableValue;
				}

				return type.IsEnumerable(out var elemType)
					&& IsLocallyGeneratedType(elemType, out _, out var isNullableItem)
					&& !isNullableItem
					&& (type.IsArray() || type.IsList() || (!elemType.IsValueType() && type is { TypeKind: TypeKind.Class, IsAbstract: false, HasDefaultConstructor: true, ImplementsGenericICollection: true }));
			}

			/// <summary>Returns the name of the generated property with the converter for the collection stored in a member</summary>
			/// <param name="member">Member of the type that is being generated</param>
			/// <param name="converterRef">Receives the name of the property, relative to the generated <c>JsonConverter</c></param>
			/// <param name="allShapes">If <see langword="false"/>, exclude the collections that have dedicated methods.</param>
			/// <returns><see langword="false"/> if the member does not hold a collection of a generated type</returns>
			private bool TryGetCollectionConverterRef(CrystalJsonMemberMetadata member, [MaybeNullWhen(false)] out string converterRef, bool allShapes = false)
			{
				if (member.CustomConverterType != null
				 || IsLocallyGeneratedType(member.Type, out _, out _)
				 || (!allShapes && HasDedicatedCollectionMethods(member.Type))
				 || !TryGetConverterExpr(member.Type, out _))
				{
					converterRef = null;
					return false;
				}
				converterRef = $"__conv_{member.MemberName}";
				return true;
			}

			/// <summary>Returns the extra argument that passes the converter of the items to the constructor of a read-only collection proxy</summary>
			private string GetItemConverterArgument(CrystalJsonMemberMetadata member, TypeMetadata itemType)
				=> !TryGetConverterExpr(itemType, out var expr) ? ""
					: IsLocallyGeneratedType(itemType, out _, out var isNullableOfT) && !isNullableOfT ? $", {expr}"
					: $", JsonConverter.__item_{member.MemberName}";

			/// <summary>Emits the converters used by a member that holds a collection of a generated type</summary>
			private void EmitCollectionConverters(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, CrystalJsonMemberMetadata member)
			{
				if (!TryGetCollectionConverterRef(member, out var converterRef, allShapes: true))
				{
					return;
				}

				bool hasDedicatedMethods = HasDedicatedCollectionMethods(member.Type);
				bool hasProxies = this.WritesProxiesFor(typeDef);
				var itemType = member.Type.ValueType ?? (IsReadOnlyDictionary(member.Type) ? null : member.Type.ElementType);
				bool itemsWithoutProxy = hasProxies && itemType is not null && !HasLocalItemProxy(itemType, out _);

				if (!hasDedicatedMethods || itemsWithoutProxy || member.IgnoreCondition == "Never" || (hasProxies && member.Type.IsDictionary(out var keyType, out _) && !keyType.IsString()))
				{ // the writable proxy has no dedicated type for the dictionaries without string keys, or for the items without a proxy
					EmitCachedConverter(converterRef, member.Type);
				}

				if (hasProxies && itemType is not null && (!IsLocallyGeneratedType(itemType, out _, out var isNullableOfT) || isNullableOfT))
				{ // the read-only proxies of collections read their items one by one
					EmitCachedConverter($"__item_{member.MemberName}", itemType);
				}

				void EmitCachedConverter(string name, TypeMetadata type)
				{
					if (!TryGetConverterExpr(type, out var expr)) return;
					// created on first use: two types that refer to each other cannot create their converters in their static constructors
					string typeName = $"{KnownTypeSymbols.IJsonConverterInterfaceFullName}<{type.FullyQualifiedName}>";
					sb.AppendLine($"internal static {typeName} {name} => {name}_cached ??= {expr};");
					sb.AppendLine($"private static {typeName}? {name}_cached;");
					sb.NewLine();
				}
			}

			#endregion

			/// <summary>Tests if a member of this type can be <c>null</c></summary>
			private static bool CanBeNull(TypeMetadata type) => !type.IsValueType() || type.IsNullableOfT();

			/// <summary>Returns the expression that tests if a member has another value than its default</summary>
			/// <remarks>This is <c>false</c> for a <c>null</c>, which reads as the default of the member.</remarks>
			private static string GetIsNotDefaultExpr(CrystalJsonMemberMetadata member, string getterExpr)
			{
				if (member.DefaultLiteral is "null") return $"{getterExpr} is not null";
				string notEqual = $"!global::System.Collections.Generic.EqualityComparer<{member.Type.FullyQualifiedNameAnnotated}>.Default.Equals({getterExpr}!, {GetForgivingDefaultLiteral(member)})";
				return CanBeNull(member.Type) ? $"({getterExpr} is not null && {notEqual})" : notEqual;
			}

			/// <summary>Tests if the output format of a member is declared on the member</summary>
			private static bool HasDeclaredFormat(CrystalJsonMemberMetadata member)
				=> member.EnumFormat is "String" or "Number" && (member.Type.NullableOfType ?? member.Type).IsEnum()
				|| member.NumberFormat is "String" && IsNumberFormatCapable(member.Type.NullableOfType ?? member.Type);

			/// <summary>Tests if the zero value of this member needs its text form: it is usually written as <c>null</c>, which reads back as the default value of the member</summary>
			private static bool HasZeroWrittenAsText(CrystalJsonMemberMetadata member)
			{
				if (!member.HasNonZeroDefault || member.IsDefaultZeroOfType || member.CustomConverterType is not null) return false;
				var type = member.Type.NullableOfType ?? member.Type;
				return type.SpecialType is SpecialType.System_Char || type is { NameSpace: "System", Name: "Guid" or "Uuid128" or "Uuid96" or "Uuid80" or "Uuid64" or "Slice" };
			}

			/// <summary>Tests if the writer method for this member omits a <c>null</c> or the default value of its type when the settings ask for it, and no other value</summary>
			private static bool IsDefaultOmittedByWriter(CrystalJsonMemberMetadata member)
				=> member.CustomConverterType is null
				&& member.Type.JsonType() is JsonPrimitiveType.None
				&& (CanBeNull(member.Type) || !HasDeclaredFormat(member) && (member.Type.IsGuid() || member.Type.SpecialType is (>= SpecialType.System_Boolean and <= SpecialType.System_Double) or SpecialType.System_DateTime));

			private void WriteMemberSerializer(CSharpCodeBuilder sb, CrystalJsonTypeMetadata typeDef, CrystalJsonMemberMetadata member)
			{
				sb.NewLine();
				sb.Comment($"{member.Type.Name} {member.MemberName} => \"{member.Name}\"{(member.IgnoreCondition != null ? $" [{member.IgnoreCondition}]" : "")}");

				var propertyName = GetPropertyEncodedNameRef(member);
				var getterExpr = GetInstanceMemberReadExpr(typeDef, member);

				switch (member.IgnoreCondition)
				{
					case "Never":
					{
						this.WriteMemberAlways(sb, member, propertyName, getterExpr);
						return;
					}
					case "WhenWritingNull":
					{ // omitted when null, regardless of the settings; a non-null value is always emitted
						sb.AppendLine($"if ({getterExpr} is not null)");
						sb.EnterBlock();
						this.WriteMemberWithAnyValue(sb, member, propertyName, getterExpr);
						sb.LeaveBlock();
						return;
					}
					case "WhenWritingDefault":
					{ // omitted when equal to the member's default, regardless of the settings
						sb.AppendLine($"if ({GetIsNotDefaultExpr(member, getterExpr)})");
						sb.EnterBlock();
						if (member.HasNonZeroDefault || !IsDefaultOmittedByWriter(member))
						{ // 0 or false are not the default of this member
							this.WriteMemberWithAnyValue(sb, member, propertyName, getterExpr);
						}
						else
						{
							this.WriteMemberSerializerCore(sb, member, propertyName, getterExpr);
						}
						sb.LeaveBlock();
						return;
					}
				}

				if (IsDefaultAlwaysWritten(member))
				{ // a document without this member cannot be read
					if (!CanBeNull(member.Type))
					{
						this.WriteMemberWithAnyValue(sb, member, propertyName, getterExpr);
					}
					else if (IsDefaultOmittedByWriter(member))
					{ // only a null is omitted
						this.WriteMemberSerializerCore(sb, member, propertyName, getterExpr);
					}
					else
					{
						this.WriteMemberUnlessDiscarded(sb, member, propertyName, getterExpr, $"{getterExpr} is not null");
					}
					return;
				}

				if (member.HasNonZeroDefault || !IsDefaultOmittedByWriter(member))
				{
					this.WriteMemberUnlessDiscarded(sb, member, propertyName, getterExpr, GetIsNotDefaultExpr(member, getterExpr));
					return;
				}

				this.WriteMemberSerializerCore(sb, member, propertyName, getterExpr);
			}

			/// <summary>Writes a member, and tests <paramref name="condition"/> only when the settings of the writer omit the default values</summary>
			private void WriteMemberUnlessDiscarded(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string propertyName, string getterExpr, string condition)
			{
				sb.AppendLine("if (!writer.DiscardDefaults)");
				sb.EnterBlock();
				this.WriteMemberSerializerCore(sb, member, propertyName, getterExpr);
				sb.LeaveBlock();
				sb.AppendLine($"else if ({condition})");
				sb.EnterBlock();
				this.WriteMemberAlways(sb, member, propertyName, getterExpr);
				sb.LeaveBlock();
			}

			/// <summary>Writes a member that is not <c>null</c>, also when its value is the default of its type and the settings of the writer omit the default values</summary>
			private void WriteMemberWithAnyValue(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string propertyName, string getterExpr)
			{
				if (CanBeNull(member.Type) && IsDefaultOmittedByWriter(member))
				{
					this.WriteMemberSerializerCore(sb, member, propertyName, getterExpr);
					return;
				}
				sb.AppendLine("if (!writer.DiscardDefaults)");
				sb.EnterBlock();
				this.WriteMemberSerializerCore(sb, member, propertyName, getterExpr);
				sb.LeaveBlock();
				sb.AppendLine("else");
				sb.EnterBlock();
				this.WriteMemberAlways(sb, member, propertyName, getterExpr);
				sb.LeaveBlock();
			}

			/// <summary>Writes a member with any value, also <c>null</c> or the default of its type, whatever the settings of the writer</summary>
			private void WriteMemberAlways(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string propertyName, string getterExpr)
			{
				if (HasZeroWrittenAsText(member))
				{
					sb.AppendLine($"if (!{KnownTypeSymbols.JsonSerializerExtensionsFullName}.TryWriteZeroField(writer, {propertyName}, {getterExpr}))");
					sb.EnterBlock();
					this.WriteMemberAlwaysCore(sb, member, propertyName, getterExpr);
					sb.LeaveBlock();
					return;
				}
				this.WriteMemberAlwaysCore(sb, member, propertyName, getterExpr);
			}

			private void WriteMemberAlwaysCore(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string propertyName, string getterExpr)
			{
				if (member.CustomConverterType != null)
				{ // pack through the converter, with an explicit null
					sb.AppendLine($"writer.WriteName({propertyName});");
					if (!member.CustomConverterHasPacker)
					{ // asymmetric converter without the packing facet: any attempt to serialize throws
						sb.AppendLine($"{KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingPackerFacet(typeof({member.CustomConverterType}), typeof({(member.Type.NullableOfType ?? member.Type).FullyQualifiedName})).JsonSerialize(writer); // member-converter (missing packer facet)");
					}
					else if (member.Type.IsValueType() && member.Type.NullableOfType is null)
					{
						sb.AppendLine($"{GetMemberConverterRef(member)}.Pack({getterExpr}, writer.Settings, writer.Resolver).JsonSerialize(writer); // member-converter");
					}
					else
					{
						sb.AppendLine($"({getterExpr} is {{ }} v{member.MemberName} ? {GetMemberConverterRef(member)}.Pack(v{member.MemberName}, writer.Settings, writer.Resolver) : {KnownTypeSymbols.JsonNullFullName}.Null).JsonSerialize(writer); // member-converter");
					}
					return;
				}

				if (HasDeclaredFormat(member))
				{
					if (member.Type.NullableOfType is null)
					{
						this.WriteMemberSerializerCore(sb, member, propertyName, getterExpr);
						return;
					}
					sb.AppendLine($"if ({getterExpr} is {{ }} v{member.MemberName})");
					sb.EnterBlock();
					this.WriteMemberSerializerCore(sb, member, propertyName, $"v{member.MemberName}");
					sb.LeaveBlock();
					sb.AppendLine($"else {{ writer.WriteName({propertyName}); writer.WriteNull(); }}");
					return;
				}

				sb.AppendLine($"writer.WriteName({propertyName});");
				if (IsLocallyGeneratedType(member.Type, out var target, out var isNullableOfT))
				{
					if (isNullableOfT)
					{ // the serializer is for T, and not for T?
						sb.AppendLine($"if ({getterExpr} is {{ }} v{member.MemberName}) {GetLocalSerializerRef(target)}.Serialize(writer, v{member.MemberName}); else writer.WriteNull(); // local-serializer-nullable");
						return;
					}
					sb.AppendLine($"{GetLocalSerializerRef(target)}.Serialize(writer, {getterExpr}); // local-serializer");
					return;
				}
				if (TryGetCollectionConverterRef(member, out var collectionConverterRef, allShapes: true))
				{
					sb.AppendLine($"{collectionConverterRef}.Serialize(writer, {getterExpr}!); // collection-converter");
					return;
				}
				// note: goes through the runtime visitor (correctness over speed: such a member is rare)
				sb.AppendLine($"{KnownTypeSymbols.CrystalJsonVisitorFullName}.VisitValue<{member.Type.FullyQualifiedNameAnnotated}>({getterExpr}!, writer);");
			}

			private void WriteMemberSerializerCore(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string propertyName, string getterExpr)
			{
				if (HasZeroWrittenAsText(member))
				{
					sb.AppendLine($"if (!{KnownTypeSymbols.JsonSerializerExtensionsFullName}.TryWriteZeroField(writer, {propertyName}, {getterExpr}))");
					sb.EnterBlock();
					this.WriteMemberFieldCore(sb, member, propertyName, getterExpr);
					sb.LeaveBlock();
					return;
				}
				this.WriteMemberFieldCore(sb, member, propertyName, getterExpr);
			}

			private void WriteMemberFieldCore(CSharpCodeBuilder sb, CrystalJsonMemberMetadata member, string propertyName, string getterExpr)
			{
				if (member.CustomConverterType != null)
				{ // a custom converter takes over the member's format form
					if (!member.CustomConverterHasPacker)
					{ // asymmetric converter without the packing facet: any attempt to serialize throws
						sb.AppendLine($"writer.WriteField({propertyName}, {KnownTypeSymbols.JsonSerializerExtensionsFullName}.FailConverterMissingPackerFacet(typeof({member.CustomConverterType}), typeof({(member.Type.NullableOfType ?? member.Type).FullyQualifiedName}))); // member-converter (missing packer facet)");
					}
					else if (member.Type.IsValueType() && member.Type.NullableOfType is null)
					{
						sb.AppendLine($"writer.WriteField({propertyName}, {GetMemberConverterRef(member)}.Pack({getterExpr}, writer.Settings, writer.Resolver)); // member-converter");
					}
					else
					{
						sb.AppendLine($"writer.WriteField({propertyName}, {getterExpr} is {{ }} v{member.MemberName} ? {GetMemberConverterRef(member)}.Pack(v{member.MemberName}, writer.Settings, writer.Resolver) : null); // member-converter");
					}
					return;
				}

				if (member.EnumFormat is "String" or "Number" && (member.Type.NullableOfType ?? member.Type).IsEnum())
				{ // [JsonProperty(EnumFormat = ...)] forces the output form for this member, regardless of the settings
					sb.AppendLine($"writer.WriteFieldEnum{member.EnumFormat}({propertyName}, {getterExpr}); // enum-format");
					return;
				}

				if (member.NumberFormat is "String" && IsNumberFormatCapable(member.Type.NullableOfType ?? member.Type))
				{ // [JsonProperty(NumberFormat = String)] forces the string form for this numeric member
					sb.AppendLine($"writer.WriteFieldNumberString({propertyName}, {getterExpr}); // number-format");
					return;
				}

				if (IsFastPathSerializable(member.Type))
				{
					// there is a dedicated method for this type
					sb.AppendLine($"writer.WriteField({propertyName}, {getterExpr}); // fast-path");
					return;
				}

				if (IsLocallyGeneratedType(member.Type, out var subDef, out var isNullableMember))
				{ // we have a local generated serializer for this!
					if (isNullableMember)
					{ // the serializer is for T, and not for T?
						sb.AppendLine($"if ({getterExpr} is {{ }} v{member.MemberName}) writer.WriteField({propertyName}, v{member.MemberName}, {this.GetLocalSerializerRef(subDef)}); else writer.WriteField({propertyName}, default({KnownTypeSymbols.JsonValueFullName})); // local-serializer-nullable");
						return;
					}
					sb.AppendLine($"writer.WriteField({propertyName}, {getterExpr}, {this.GetLocalSerializerRef(subDef)}); // local-serializer");
					return;
				}

				if (TryGetCollectionConverterRef(member, out var collectionConverterRef))
				{ // a nested collection, or a type of collection without a dedicated helper
					sb.AppendLine($"writer.WriteField({propertyName}, {getterExpr}!, {collectionConverterRef}!); // collection-converter");
					return;
				}

				if (member.Type.SpecialType == SpecialType.System_Nullable_T)
				{
					sb.AppendLine("// nullable!");
					//TODO?
				}

				//TODO: test if implements IJsonSerializable

				if (member.Type.JsonType() is not JsonPrimitiveType.None)
				{ // this is a JsonValue
					sb.AppendLine($"writer.WriteField({propertyName}, {getterExpr}); // fast-json");
					return;
				}

				if (member.Type.IsJsonSerializable())
				{ // the type has its own JsonSerialize method that we will call directly
					sb.AppendLine($"writer.WriteFieldJsonSerializable({propertyName}, {getterExpr}); // json-serializable");
					return;
				}

				if (member.Type.IsDictionary(out var keyType, out var valueType))
				{
					if (keyType.IsString())
					{
						if (IsLocallyGeneratedType(valueType, out subDef, out _))
						{
							sb.AppendLine($"writer.WriteFieldDictionary({propertyName}, {getterExpr}!, {GetLocalSerializerRef(subDef)}!); // dict-local-serializer");
						}
						else
						{
							sb.AppendLine($"writer.WriteFieldDictionary({propertyName}, {getterExpr}); // dict-fallback");
						}
						return;
					}
					if (keyType.IsInt32() && member.Type is { NameSpace: "System.Collections.Generic", Name: "Dictionary" } && IsLocallyGeneratedType(valueType, out subDef, out var isNullableValue) && !isNullableValue)
					{
						sb.AppendLine($"writer.WriteFieldDictionary({propertyName}, {getterExpr}!, {GetLocalSerializerRef(subDef)}!); // dict-int-local-serializer");
						return;
					}
				}
				else if (!IsReadOnlyDictionary(member.Type) && !IsByteSequence(member.Type) && member.Type.IsEnumerable(out var elemType))
				{ // the settings of the writer select the form of a sequence of bytes
					if (IsLocallyGeneratedType(elemType, out subDef, out _))
					{ // we have a local generated serializer for this!
						sb.AppendLine($"writer.WriteFieldArray({propertyName}, {getterExpr}!, {this.GetLocalSerializerRef(subDef)}!); // enumerable-local-serializer");
						return;
					}

					sb.AppendLine($"writer.WriteFieldArray({propertyName}, {getterExpr}!); // enumerable-fallback");
					return;
				}

				// fallback to invoking the generic WriteField<T>(...) method
				sb.AppendLine($"writer.WriteField({propertyName}, {getterExpr}); // fallback");
			}

		}

	}

}


