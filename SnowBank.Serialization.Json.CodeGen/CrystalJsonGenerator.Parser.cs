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
	using System.Collections.Immutable;
	using System.Text;
	using System.Threading;
	using Microsoft.CodeAnalysis;
	using Microsoft.CodeAnalysis.CSharp;
	using Microsoft.CodeAnalysis.CSharp.Syntax;
	
	public partial class CrystalJsonSourceGenerator
	{

		/// <summary>Parses the symbols from the compilation, in order to extract metadata for the serialization of application types</summary>
		internal sealed partial class Parser
		{

			/// <summary>Member names of the generated self-mode scope: a referenced type with one of these names would collide with the generated members inside the scope</summary>
			private static readonly HashSet<string> SelfScopeReservedNames = new(StringComparer.Ordinal)
			{
				SelfScopeName, "ReadOnly", "Writable", "JsonConverter", "PropertyNames", "PropertyEncodedNames", "TypeMapper",
				"Default", "GetResolver", "Serialize", "ToJsonText", "ToJsonBytes", "ToJsonSlice", "Deserialize", "Pack", "Unpack", "ToReadOnly", "ToMutable",
				"ToXmlText", "ToXmlBytes", "ToXmlSlice", "ToXDocument", "WriteXmlTo",
			};

			private const string RequiredMemberAttributeFullName = "System.Runtime.CompilerServices.RequiredMemberAttribute";

			private const string KeyAttributeFullName = "System.ComponentModel.DataAnnotations.KeyAttribute";

			public const string JsonPropertyNameAttributeFullName = "System.Text.Json.Serialization.JsonPropertyNameAttribute";

			public const string JsonIgnoreAttributeFullName = "System.Text.Json.Serialization.JsonIgnoreAttribute";

			public const string JsonIncludeAttributeFullName = "System.Text.Json.Serialization.JsonIncludeAttribute";

			public const string DataContractAttributeFullName = "System.Runtime.Serialization.DataContractAttribute";

			public const string DataMemberAttributeFullName = "System.Runtime.Serialization.DataMemberAttribute";

			public const string IgnoreDataMemberAttributeFullName = "System.Runtime.Serialization.IgnoreDataMemberAttribute";


			public const string JsonConverterAttributeFullName = "System.Text.Json.Serialization.JsonConverterAttribute";

			public const string NewtonsoftJsonConverterAttributeFullName = "Newtonsoft.Json.JsonConverterAttribute";

			public const string NewtonsoftJsonPropertyAttributeFullName = "Newtonsoft.Json.JsonPropertyAttribute";

			public const string JsonBooleanLiteralsAttributeFullName = "SnowBank.Data.Json.JsonBooleanLiteralsAttribute";

			public const string JsonConvertWithAttributeFullName = "SnowBank.Data.Json.JsonConvertWithAttribute";

			public const string JsonPolymorphicAttributeFullName = "System.Text.Json.Serialization.JsonPolymorphicAttribute";

			public const string JsonDerivedTypeAttributeFullName = "System.Text.Json.Serialization.JsonDerivedTypeAttribute";

			/// <summary>Name of the JSON format profile that serves the legacy DCJS format, and the only one the default XML profile derives the DataContract format from</summary>
			private const string OutputProfileDataContractCompat = "DataContractCompat";

			/// <summary>Members of the resolved XML format profile, as stored in the metadata (mirrors <c>CrystalXmlSerializerDefaults</c>, which lives in SnowBank.Core and an analyzer cannot reference)</summary>
			private const string XmlProfileGeneral = "General";

			/// <inheritdoc cref="XmlProfileGeneral"/>
			private const string XmlProfileDataContract = "DataContract";

			/// <summary>Member of <c>CrystalXmlDictionaryFormat</c> meaning "not overridden by this container"</summary>
			private const string XmlDictionaryFormatDefault = "Default";

			/// <summary>Members of <c>CrystalXmlDictionaryFormat</c> that carry the entry value as text (an attribute, or the entry's own text content)</summary>
			/// <remarks>Mirrors the emitter's own constants: a shape named here is one whose value position has no room for a nested element.</remarks>
			private const string XmlDictionaryFormatKeyAttribute = "KeyAttribute";

			/// <inheritdoc cref="XmlDictionaryFormatKeyAttribute"/>
			private const string XmlDictionaryFormatKeyValueAttributes = "KeyValueAttributes";

			/// <summary>The dictionary shape of the general profile when neither the member nor the container overrides it</summary>
			private const string XmlDictionaryFormatDirect = "Direct";

			/// <summary>Table of known symbols from this compilation</summary>
			private KnownTypeSymbols KnownSymbols { get; }

			public List<DiagnosticInfo> Diagnostics { get; } = [ ];

			private Location? ContextClassLocation { get; set; }

			/// <summary>The container's <c>[CrystalXmlOutput(DictionaryFormat = ...)]</c>, for the whole crawl of that container</summary>
			/// <remarks>Carried as parser state rather than threaded through every parse signature, exactly like <see cref="ContextClassLocation"/>: the member-level rules that need it (the attribute-shaped dictionary rejection) sit four calls below the container, and none of the intermediate steps has any business knowing about it.</remarks>
			private string? ContextXmlDictionaryFormat { get; set; }

			/// <summary>Types this container registered with <c>[CrystalSerializable(..., IgnoreCustomSerialization = true)]</c>, which keep a member-based converter even when they implement one of the JSON interfaces</summary>
			/// <remarks>Only root registrations can appear here: a transitively-discovered type carries no attribute of its own, which is one of the two documented limits of the option.</remarks>
			private HashSet<INamedTypeSymbol> ContextIgnoreCustomSerialization { get; } = new(SymbolEqualityComparer.Default);

			/// <summary>Scope names of the registered types whose simple name is already the scope of an earlier registration</summary>
			/// <example><c>Probe.A.Item</c> then <c>Probe.B.Item</c>: the second type is generated in the scope <c>Probe_B_Item</c></example>
			private Dictionary<INamedTypeSymbol, string> ContextQualifiedScopeNames { get; } = new(SymbolEqualityComparer.Default);

			/// <summary>The container would emit a <c>ReadOnly</c>/<c>Writable</c> proxy surface, so a type that loses it has something to be told about</summary>
			/// <remarks>Mirrors the emitter's own <c>WritesProxies</c>. It is false on the lite path and below C# 11, where the surface never existed, and a warning about suppressing something that was never going to be emitted is noise.</remarks>
			private bool ContextWritesProxies { get; set; }

			/// <summary>The container being parsed, for the whole crawl of that container, or <see langword="null"/> in self-serializable mode</summary>
			/// <remarks>The author-written converter hooks live in the container's nested per-type scopes, which is the one thing the per-type parse cannot reach from the serialized type alone. Self-serializable mode has no such scope to write in: the whole <c>Json</c> scope is generated.</remarks>
			private INamedTypeSymbol? ContextContainerSymbol { get; set; }

			public Parser(KnownTypeSymbols knownSymbols)
			{
				this.KnownSymbols = knownSymbols;
			}

			public void ReportDiagnostic(DiagnosticDescriptor descriptor, Location? location, params object?[]? messageArgs)
			{
				Debug.Assert(this.ContextClassLocation != null);

				if (location is null || !ContainsLocation(this.KnownSymbols.Compilation, location))
				{
					// If location is null or is a location outside the current compilation, fall back to the location of the context class.
					location = this.ContextClassLocation;
				}

				this.Diagnostics.Add(DiagnosticInfo.Create(descriptor, location, messageArgs));

				static bool ContainsLocation(Compilation compilation, Location location)
					=> location.SourceTree != null && compilation.ContainsSyntaxTree(location.SourceTree);

			}

			public CrystalJsonContainerMetadata? ParseContainerMetadata(ClassDeclarationSyntax contextClassDeclaration, SemanticModel semanticModel, string containerMarker, CancellationToken cancellationToken)
			{
				// we are inspecting the "container" type that will host all the generated serialization code
				// - the container should be a partial class
				// - it should have a container marker applied to it ([CrystalConverter], or one of the two mono-format aliases)
				// - it should name at least one output format, either through the alias it used, or with explicit [Crystal<Format>Output] attributes
				// - it should have one or more [CrystalSerializable(typeof(...))] attributes for each of the "root" application types to serialize

				var symbol = semanticModel.GetDeclaredSymbol(contextClassDeclaration, cancellationToken);
				if (symbol == null) return null;

				this.ContextClassLocation = contextClassDeclaration.GetLocation();
				this.ContextContainerSymbol = symbol;

				Kenobi($"ParseContainerMetadata({symbol.Name}, {containerMarker})");

				if (!EnsureSupportedLanguageVersion())
				{
					return null;
				}

				if (!ResolveOutputFormats(symbol, containerMarker, out var formats))
				{
					this.ContextClassLocation = null;
					return null;
				}

				bool caseInsensitiveNames = false;
				string? propertyNamingPolicy = null;
				string? outputProfile = null;
				AttributeData? xmlOutputAttribute = formats.XmlOutput;

				// key: fullyQualifiedName
				var includedTypes = new List<CrystalJsonTypeMetadata>();
				var mappedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

				// the application only needs to specify "root" types, and we will crawl any nested or referenced types,
				// in order to construct the full graph of custom serializers to generate

				Queue<INamedTypeSymbol> work = [];

				foreach (var typeAttribute in symbol.GetAttributes())
				{
					var ac = typeAttribute.AttributeClass;
					if (ac == null) continue;

					switch (ac.ToDisplayString())
					{
						case CrystalJsonSerializableAttributeFullName:
						case KnownTypeSymbols.CrystalSerializableAttributeFullName:
						{
							if (typeAttribute.ConstructorArguments.Length < 1)
							{
								continue;
							}

							if (typeAttribute.ConstructorArguments[0].Value is not INamedTypeSymbol type)
							{
								continue;
							}

							if (type.TypeKind == TypeKind.Error || type is IErrorTypeSymbol)
							{ // the compiler could not resolve the registered type (a compile error on the [CrystalSerializable] target):
								// report it cleanly on the attribute, instead of enqueuing an unresolved symbol the emitter cannot enumerate
								ReportUnresolvedRegisteredType(typeAttribute, symbol, type);
								continue;
							}

							if (type.IsStatic)
							{ // a static class has no instance to serialize, and generating for it produces a converter whose every
								// signature names a type C# rejects in that position, several steps away from the real cause
								ReportStaticClassRegistration(typeAttribute, symbol, type);
								continue;
							}

							if (!mappedTypes.Add(type))
							{
								//TODO: report a diagnostic about a duplicated type?
								continue;
							}

							if (IsNativelySerializedType(TypeMetadata.Create(type), out var nativeKind))
							{ // CrystalJson serializes collections, dictionaries and scalars natively, root included: there is nothing for a generated converter to add, and enumerating such a type as a POCO produces code that does not compile
								ReportNativelySerializedRegistration(typeAttribute, symbol, type, nativeKind);
								continue;
							}

							foreach (var arg in typeAttribute.NamedArguments)
							{
								if (arg.Key == "IgnoreCustomSerialization" && arg.Value.Value is true)
								{
									this.ContextIgnoreCustomSerialization.Add(type);
								}
							}

							work.Enqueue(type);
							break;
						}
					}
				}

				if (formats.JsonOutput is { } jsonOutputAttribute)
				{
					// we want to extract the generation defaults (like property naming policy, etc...)
					// => they can be specified by the CrystalJsonSerializerDefaults (General or Web), or by overriding specific named properties
					// the attribute is either the [CrystalJsonOutput] of a neutral container, or the [CrystalJsonConverter] alias, which carries the very same parameters

					if (jsonOutputAttribute.ConstructorArguments.Length > 0)
					{
						var defaults = (int) jsonOutputAttribute.ConstructorArguments[0].Value!;
						Kenobi($"Found defaults for container {symbol.Name}: {jsonOutputAttribute.ConstructorArguments[0].Value} => {defaults}");

						// 0 == General
						// 1 == Web
						// 2 == DataContractCompat
						switch (defaults)
						{
							case 1: // CrystalJsonSerializerDefaults.Web
							{
								caseInsensitiveNames = true;
								propertyNamingPolicy = "camel";
								break;
							}
							case 2: // CrystalJsonSerializerDefaults.DataContractCompat
							{ // the profile governs value formats only: the DCJS format uses the declared member names
								outputProfile = OutputProfileDataContractCompat;
								break;
							}
						}
					}

					foreach (var kv in jsonOutputAttribute.NamedArguments)
					{
						if (kv.Key == "PropertyNameCaseInsensitive")
						{
							caseInsensitiveNames = (bool) kv.Value.Value!;
						}
						else if (kv.Key == "PropertyNamingPolicy")
						{
							switch (kv.Value.Value)
							{
								case 0: // CrystalJsonKnownNamingPolicy.Unspecified
								{
									propertyNamingPolicy = null;
									break;
								}
								case 1: // CrystalJsonKnownNamingPolicy.CamelCase
								{
									propertyNamingPolicy = "camel";
									break;
								}
								// others?
							}
						}
					}

					Kenobi($"Using defaults for container {symbol.Name}: caseInsensitive={caseInsensitiveNames}; namingPolicy={propertyNamingPolicy}");
				}

				if (outputProfile != null && propertyNamingPolicy != null)
				{ // the DCJS format has no naming policy: a naming policy next to the profile changes the written
					// names, a genuine contradiction with a format that writes the declared names, rejected at build time
					//note: PropertyNameCaseInsensitive is deliberately not a trigger. It is a read-side tolerance -
					// it decides how an incoming member name is matched when reading JSON - and changes nothing about
					// what the profile writes, so there is no contradiction to reject. Strict on output, lenient on input.
					ReportDiagnostic(
						new(
							"CJSON0013",
							"A format profile cannot be combined with a naming policy",
							"The container '{0}' bakes the {1} profile, whose format uses the declared member names; combining it with a camelCase (or other) naming policy is rejected. Remove the naming policy, or serialize the modern format through a separate container (the dual-container pattern).",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						symbol.ToDisplayString(), outputProfile);
					return null;
				}

				var (xmlProfile, xmlDictionaryFormat, xmlOmitNamespaces) = ResolveXmlOutput(symbol, xmlOutputAttribute, outputProfile, propertyNamingPolicy);
				this.ContextXmlDictionaryFormat = xmlDictionaryFormat;
				this.ContextWritesProxies = formats.GeneratesJson && this.KnownSymbols.SupportsJsonProxies;

				Kenobi($"Found {work.Count} root types to include");

				CrawlIncludedTypes(work, mappedTypes, includedTypes, propertyNamingPolicy, xmlProfile);

				if (xmlProfile is not null)
				{ // a collision with the discriminator can only be seen once every type of the hierarchy has resolved its members
					ReportDiscriminatorXmlNameCollisions(includedTypes, mappedTypes, xmlProfile);
				}

				if (includedTypes.Count == 0)
				{
					ReportDiagnostic(
						new(
							"CJSON0002",
							"At least one type must be included",
							"The container type {0} must specify at least one type to include, using the [CrystalSerializable] attribute",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Warning,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						[ symbol.ToDisplayString() ]
					);
				}

				Kenobi($"Found {includedTypes.Count} total types to generate");

				var containerName = symbol.Name;

				if (formats.GeneratesJson)
				{ // an XML-only container never had a proxy surface to lose
					MaybeReportProxySurfaceNotGenerated(symbol);
				}

				this.ContextClassLocation = null;

				return new()
				{
					Name = containerName,
					Type = TypeMetadata.Create(symbol),
					IncludedTypes = includedTypes.ToImmutableEquatableArray(),
					PropertyNameCaseInsensitive = caseInsensitiveNames,
					PropertyNamingPolicy = propertyNamingPolicy,
					SupportsUnsafeAccessors = this.KnownSymbols.HasUnsafeAccessor,
					SupportsJsonProxies = this.KnownSymbols.SupportsJsonProxies,
					SupportsDynamicallyAccessedMembers = this.KnownSymbols.HasDynamicallyAccessedMembers,
					OutputProfile = outputProfile,
					GeneratesJson = formats.GeneratesJson,
					XmlProfile = xmlProfile,
					CrystalXmlDictionaryFormat = xmlDictionaryFormat,
					CrystalXmlOmitNamespaces = xmlOmitNamespaces,
				};
			}

			/// <summary>The output formats a container asks for, and the attribute that carries the parameters of each</summary>
			/// <remarks>An alias is its own parameter carrier: <c>[CrystalJsonConverter(Web)]</c> lands in <see cref="JsonOutput"/> exactly as <c>[CrystalJsonOutput(Web)]</c> would, since the two declare the same parameters.</remarks>
			private readonly struct OutputFormats
			{

				/// <summary>Whether the container produces the JSON format (entry points, proxies, and the <c>IJsonConverter</c> facet)</summary>
				public bool GeneratesJson { get; init; }

				/// <summary>The attribute carrying the JSON parameters, or <see langword="null"/> when the container produces no JSON</summary>
				public AttributeData? JsonOutput { get; init; }

				/// <summary>The attribute carrying the XML parameters, or <see langword="null"/> when the container produces no XML</summary>
				public AttributeData? XmlOutput { get; init; }

			}

			/// <summary>Resolves which output formats a container asks for, rejecting the combinations that have no meaning</summary>
			/// <param name="symbol">Container being parsed</param>
			/// <param name="containerMarker">Full name of the marker that owns this container (see <see cref="ContainerMarkerAttributeFullNames"/>)</param>
			/// <param name="formats">Receives the resolved formats when the method returns <see langword="true"/></param>
			/// <returns><see langword="false"/> when the container was rejected, and nothing at all should be generated for it</returns>
			/// <remarks>
			/// <para>Three rules, all of them about the container as a whole rather than about one format, which is why they carry neutral (<c>CRYS</c>) ids:</para>
			/// <para><c>CRYS0001</c>: a neutral marker naming no output format would generate nothing.</para>
			/// <para><c>CRYS0002</c>: a mono-format alias next to an output attribute. The alias is a format choice, so the pair is either redundant or contradictory, and the author is asking for something the alias cannot express.</para>
			/// <para><c>CRYS0003</c>: several container markers on one class, which is two answers to the "what does this container produce?" question.</para>
			/// </remarks>
			private bool ResolveOutputFormats(INamedTypeSymbol symbol, string containerMarker, out OutputFormats formats)
			{
				formats = default;

				AttributeData? neutralMarker = null;
				AttributeData? jsonAlias = null;
				AttributeData? xmlAlias = null;
				AttributeData? jsonOutput = null;
				AttributeData? xmlOutput = null;

				foreach (var attribute in symbol.GetAttributes())
				{
					switch (attribute.AttributeClass?.ToDisplayString())
					{
						case KnownTypeSymbols.CrystalConverterAttributeFullName: neutralMarker = attribute; break;
						case CrystalJsonConverterAttributeFullName: jsonAlias = attribute; break;
						case KnownTypeSymbols.CrystalXmlConverterAttributeFullName: xmlAlias = attribute; break;
						case KnownTypeSymbols.CrystalJsonOutputAttributeFullName: jsonOutput = attribute; break;
						case KnownTypeSymbols.CrystalXmlOutputAttributeFullName: xmlOutput = attribute; break;
					}
				}

				int markerCount = (neutralMarker is not null ? 1 : 0) + (jsonAlias is not null ? 1 : 0) + (xmlAlias is not null ? 1 : 0);
				if (markerCount > 1)
				{
					ReportDiagnostic(
						new(
							"CRYS0003",
							"A container declares several container markers",
							"The container '{0}' carries several container markers ([CrystalConverter], [CrystalJsonConverter], [CrystalXmlConverter]), which do not combine: each of them answers the same question on its own. Keep [CrystalConverter] with one [Crystal<Format>Output] attribute per output format, or exactly one of the mono-format aliases.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						symbol.ToDisplayString());
					return false;
				}

				if (containerMarker == CrystalJsonConverterAttributeFullName || containerMarker == KnownTypeSymbols.CrystalXmlConverterAttributeFullName)
				{
					bool isJsonAlias = containerMarker == CrystalJsonConverterAttributeFullName;

					if (jsonOutput is not null || xmlOutput is not null)
					{ // the alias already is the format choice: the pair cannot be honored without picking which of the two spellings wins
						ReportDiagnostic(
							new(
								"CRYS0002",
								"A mono-format container alias cannot be combined with an output format",
								"The container '{0}' combines the mono-format alias [{1}] with {2}, which the alias does not support: it produces {3} and nothing else. Use [CrystalConverter] with one explicit [Crystal<Format>Output] attribute per output format.",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Error,
								isEnabledByDefault: true
							),
							this.ContextClassLocation,
							symbol.ToDisplayString(),
							isJsonAlias ? "CrystalJsonConverter" : "CrystalXmlConverter",
							jsonOutput is not null && xmlOutput is not null ? "[CrystalJsonOutput] and [CrystalXmlOutput]" : jsonOutput is not null ? "[CrystalJsonOutput]" : "[CrystalXmlOutput]",
							isJsonAlias ? "JSON" : "XML");
						return false;
					}

					formats = new()
					{
						GeneratesJson = isJsonAlias,
						JsonOutput = isJsonAlias ? jsonAlias : null,
						XmlOutput = isJsonAlias ? null : xmlAlias,
					};
					return true;
				}

				if (jsonOutput is null && xmlOutput is null)
				{ // a container that produces nothing is never what the author meant
					ReportDiagnostic(
						new(
							"CRYS0001",
							"A container must declare at least one output format",
							"The container '{0}' is decorated with [CrystalConverter] but names no output format, and would generate nothing. Add [CrystalJsonOutput], [CrystalXmlOutput], or both; a container that only ever produces one format can use the [CrystalJsonConverter] / [CrystalXmlConverter] aliases instead.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						symbol.ToDisplayString());
					return false;
				}

				formats = new()
				{
					GeneratesJson = jsonOutput is not null,
					JsonOutput = jsonOutput,
					XmlOutput = xmlOutput,
				};
				return true;
			}

			/// <summary>Shapes that CrystalJson already serializes natively, and for which no converter is ever source-generated</summary>
			private enum NativeShape
			{
				/// <summary>A scalar or built-in type (<c>string</c>, <c>int</c>, <c>Guid</c>, <c>DateTime</c>, ...), or a <see cref="Nullable{T}"/> of one</summary>
				Scalar,

				/// <summary>A sequence (array, <c>List&lt;T&gt;</c>, <c>IEnumerable&lt;T&gt;</c>, ...)</summary>
				Collection,

				/// <summary>An associative container (<c>Dictionary&lt;TKey, TValue&gt;</c>, <c>IDictionary&lt;TKey, TValue&gt;</c>, ...)</summary>
				Dictionary,
			}

			/// <summary>Tests whether an registered type is one CrystalJson serializes natively, root included, and which therefore gets no generated converter</summary>
			/// <param name="metadata">Metadata of the type named by a <c>[CrystalSerializable]</c> attribute</param>
			/// <param name="shape">Receives the shape that made the type native, when the method returns <see langword="true"/></param>
			/// <remarks>
			/// <para>The generator emits converters for POCO types only. Enumerating a collection, a dictionary or a scalar as if it were a POCO walks its indexer as a member, and the emitted holder ends up declaring a nameless indexer that does not compile.</para>
			/// <para>This governs the registration decision only. Types reached transitively as members never take this route: <see cref="MaybeAddLinkedType"/> already descends through a collection or dictionary member to its element / key / value types and never enqueues the container type itself, so member paths are unaffected.</para>
			/// <para>Enums are deliberately not part of this set: they are user-declared types whose generated label tables are the reflection-free lookup the runtime path would otherwise pay for.</para>
			/// </remarks>
			private static bool IsNativelySerializedType(TypeMetadata metadata, out NativeShape shape)
			{
				// scalars first: 'string' is both a built-in and an IEnumerable<char>, and it is the former that names it best
				if (metadata.IsPrimitive || (metadata.NullableOfType is { IsPrimitive: true }))
				{
					shape = NativeShape.Scalar;
					return true;
				}

				if (metadata.ValueType is not null)
				{
					shape = NativeShape.Dictionary;
					return true;
				}

				if (metadata.ElementType is not null)
				{
					shape = NativeShape.Collection;
					return true;
				}

				shape = default;
				return false;
			}

			/// <summary>Reports <c>CJSON0021</c> on a <c>[CrystalSerializable]</c> attribute whose registered type the compiler could not resolve</summary>
			/// <remarks>An error, not a warning: an unresolved registered type has no members to enumerate, so there is nothing to generate for it, and letting it through crashes the emitter with an opaque internal exception (reported as <c>CJSON0003</c>) instead of naming the real problem. Surfacing it here points the author at the actual compile error on the target.</remarks>
			private void ReportUnresolvedRegisteredType(AttributeData attribute, INamedTypeSymbol container, INamedTypeSymbol type)
			{
				ReportDiagnostic(
					new(
						"CJSON0021",
						"Cannot resolve registered type",
						"Cannot resolve registered type '{0}' in container '{1}'; fix the compile error on the [CrystalSerializable] target.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? this.ContextClassLocation,
					[ type.ToDisplayString(), container.ToDisplayString() ]
				);
			}

			/// <summary>Reports <c>CJSON0026</c> on a <c>[CrystalSerializable]</c> attribute that registers a static class</summary>
			/// <remarks>
			/// <para>An error, not a warning: there is nothing to generate for a type that has no instances, and letting it through emits a converter whose parameters and return types all name a static class (CS0721 and CS0722, reported inside generated code, far from the one-word cause).</para>
			/// <para>The case that reaches this in practice is name shadowing. A per-type scope is named after the type it serves, so once an author declares their hook part of it, an unqualified <c>typeof(Cat)</c> written inside the container binds to that scope rather than to the serialized type. The remedy names it whenever the resolved type is nested in the container.</para>
			/// </remarks>
			private void ReportStaticClassRegistration(AttributeData attribute, INamedTypeSymbol container, INamedTypeSymbol type)
			{
				// a static class nested in the container is the container's own generated scope in all but name, so the
				// author almost certainly meant the type that scope serves
				bool shadowedByScope = false;
				for (var parent = type.ContainingType; parent is not null; parent = parent.ContainingType)
				{
					if (SymbolEqualityComparer.Default.Equals(parent, container))
					{
						shadowedByScope = true;
						break;
					}
				}

				var remedy = shadowedByScope
					? $"The generated code for each registered type lives in a nested scope named after that type, so this name binds to the scope instead of to the type it serves. Register it with a qualified name, for example typeof({type.ContainingNamespace.ToDisplayString()}.{type.Name})."
					: "Remove the registration.";

				ReportDiagnostic(
					new(
						"CJSON0026",
						"Cannot register a static class",
						"The type '{0}' registered in container '{1}' is a static class, which has no instances to serialize. {2}",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? this.ContextClassLocation,
					[ type.ToDisplayString(), container.ToDisplayString(), remedy ]
				);
			}

			/// <summary>Reports <c>CJSON0019</c> on a <c>[CrystalSerializable]</c> attribute that registers a natively serialized type</summary>
			/// <remarks>A warning rather than an error: the registration is harmless but inert, and the application still serializes the type correctly through the native path. Silence is the wrong answer though, since the author asked for a converter that is not there (the same reasoning that makes <c>CJSON0007</c> a warning).</remarks>
			private void ReportNativelySerializedRegistration(AttributeData attribute, INamedTypeSymbol container, INamedTypeSymbol type, NativeShape shape)
			{
				var (what, remedy) = shape switch
				{
					NativeShape.Dictionary => ("dictionaries", "Register the key and value types instead of the dictionary type."),
					NativeShape.Collection => ("collections", "Register the element type instead of the collection type."),
					_ => ("scalars", "Remove the registration."),
				};

				ReportDiagnostic(
					new(
						"CJSON0019",
						"Registered type is serialized natively",
						"The type '{0}' is registered in container '{1}', but it is not needed: CrystalJson serializes {2} natively, root included. No converter is source-generated for it. {3}",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Warning,
						isEnabledByDefault: true
					),
					attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? this.ContextClassLocation,
					[ type.ToDisplayString(), container.ToDisplayString(), what, remedy ]
				);
			}

			/// <summary>Resolves the XML format of a container from its <c>[CrystalXmlOutput]</c> attribute, reporting <c>CXML0001</c> when the resolved format cannot honor the container's naming policy</summary>
			/// <param name="symbol">Container being parsed (used to name it in the diagnostic)</param>
			/// <param name="xmlOutputAttribute">The container's <c>[CrystalXmlOutput]</c> attribute, or <see langword="null"/> when it has none (XML output is opt-in)</param>
			/// <param name="outputProfile">The container's resolved JSON format profile, which the default XML profile derives from</param>
			/// <param name="propertyNamingPolicy">The container's <c>PropertyNamingPolicy</c> option, or <see langword="null"/> for the declared names</param>
			/// <returns>The resolved profile name, dictionary format name and omit-namespaces flag, or all-null when the container produces no XML</returns>
			/// <remarks><c>PropertyNameCaseInsensitive</c> is deliberately not an input: it is a deserialization option, and this overlay never reads XML.</remarks>
			private (string? Profile, string? DictionaryFormat, bool OmitNamespaces) ResolveXmlOutput(INamedTypeSymbol symbol, AttributeData? xmlOutputAttribute, string? outputProfile, string? propertyNamingPolicy)
			{
				if (xmlOutputAttribute is null)
				{ // no opt-in: the container is JSON-only, and nothing else about it changes
					return (null, null, false);
				}

				// we want to extract the generation preset (CrystalXmlSerializerDefaults), or overrides through named properties
				// the attribute is either the [CrystalXmlOutput] of a neutral container, or the [CrystalXmlConverter] alias, which carries the very same parameters
				string? explicitProfile = null;
				if (xmlOutputAttribute.ConstructorArguments.Length > 0)
				{
					var ctorArg = xmlOutputAttribute.ConstructorArguments[0];
					string? memberName = GetEnumMemberName(ctorArg);
					Kenobi($"Found XML defaults for container {symbol.Name}: {ctorArg.Value} => {memberName ?? "?"}");

					// resolved by member name, like the named-argument path below: reordering the runtime enum cannot
					// silently change what a positional [CrystalXmlOutput(...)] argument resolves to. The ordinal switch
					// is only a fallback for a TypedConstant the name lookup could not match (leave explicitProfile null
					// for Inherit, so the derived profile below applies).
					explicitProfile = memberName switch
					{
						"General" => XmlProfileGeneral,
						"DataContractCompat" => XmlProfileDataContract,
						"Inherit" => null,
						null => (ctorArg.Value as int?) switch
						{
							1 => XmlProfileGeneral,
							2 => XmlProfileDataContract,
							_ => null, // CrystalXmlSerializerDefaults.Inherit, or out of range
						},
						_ => null, // an enum member this switch does not know: treat as Inherit rather than fail generation
					};
				}

				string? dictionaryFormat = null;
				bool omitNamespaces = false;
				foreach (var kv in xmlOutputAttribute.NamedArguments)
				{
					if (kv.Key == "DictionaryFormat")
					{
						dictionaryFormat = GetEnumMemberName(kv.Value);
					}
					else if (kv.Key == "OmitNamespaces")
					{ // a bool, so it is read straight off the constant instead of through GetEnumMemberName
						omitNamespaces = (bool) kv.Value.Value!;
					}
				}

				// an explicit profile wins; unspecified (Inherit) derives the XML format from the JSON one
				string profile =
					explicitProfile is null
						? (outputProfile == OutputProfileDataContractCompat ? XmlProfileDataContract : XmlProfileGeneral)
						: explicitProfile;

				if (profile == XmlProfileDataContract && propertyNamingPolicy != null)
				{ // the DataContract format names its elements after the data contract: a naming policy next to it cannot be honored, and honoring neither silently is worse
					//note: this is only reachable through an explicit profile: the derived one requires the DCJS JSON profile, which already rejects naming options (CJSON0013)
					//note: PropertyNameCaseInsensitive is deliberately not a trigger. It decides how an incoming name is matched
					// when reading JSON, and CrystalXml is write-only: it names nothing on this format, so there is no element name
					// for the data contract to disagree with. Rejecting it here only cost the author a container they could not write.
					ReportDiagnostic(
						new(
							"CXML0001",
							"The DataContract XML format cannot be combined with a naming policy",
							"The container '{0}' produces the DataContract XML format, whose element names come from the data contract; combining it with a camelCase (or other) naming policy is rejected. Remove the naming policy, use the General XML format (which follows the naming policy), or produce the DataContract format from a separate container (the dual-container pattern).",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						symbol.ToDisplayString());

					// the XML request is dropped, and the container keeps generating its JSON: one error to read, plus the
					// missing-member errors at whatever XML call sites the application already had (the degraded container
					// emits no XML member at all), which is still smaller than abandoning the container entirely
					return (null, null, false);
				}

				if (profile == XmlProfileDataContract && dictionaryFormat is not (null or XmlDictionaryFormatDefault))
				{ // an explicitly spelled 'Default' asks to inherit, which every profile honors: only a real choice is inert here
					ReportInertXmlSetting(
						this.ContextClassLocation,
						symbol.ToDisplayString(),
						"DictionaryFormat = " + dictionaryFormat,
						"the DataContract XML format has exactly one dictionary shape (the KeyValueOfKV entries the reference serializer writes), so there is nothing for this option to select between. Its member-level twin is rejected outright on this format (CXML0004)");
				}

				if (omitNamespaces && profile != XmlProfileDataContract)
				{ // the option strips namespaces, and the General format has none: the document is right, only the declaration is not
					ReportInertXmlSetting(
						this.ContextClassLocation,
						symbol.ToDisplayString(),
						"OmitNamespaces = true",
						"the General XML format writes no namespace and no prefix in the first place, so there is nothing for this option to strip. It belongs on the DataContract format, whose documents carry contract namespaces");
					omitNamespaces = false;
				}

				Kenobi($"Resolved XML output for container {symbol.Name}: profile={profile}; dictionaryFormat={dictionaryFormat ?? XmlDictionaryFormatDefault}; omitNamespaces={omitNamespaces}");

				return (profile, dictionaryFormat ?? XmlDictionaryFormatDefault, omitNamespaces);
			}

			/// <summary>Returns the name of the enum member an attribute argument was set to, or <see langword="null"/> when the argument is not a known enum member</summary>
			/// <remarks>Reads the name rather than the ordinal: the metadata layer stores these names verbatim, so reordering the runtime enum cannot silently change what the generator resolves.</remarks>
			private static string? GetEnumMemberName(TypedConstant value)
			{
				if (value.Value is null || value.Type is not INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
				{
					return null;
				}

				foreach (var member in enumType.GetMembers())
				{
					if (member is IFieldSymbol { HasConstantValue: true } field && Equals(field.ConstantValue, value.Value))
					{
						return field.Name;
					}
				}

				return null;
			}

			/// <summary>Returns the type's <c>[CrystalXmlOutput]</c> attribute, or <see langword="null"/> when it has none</summary>
			private static AttributeData? FindXmlOutputAttribute(INamedTypeSymbol symbol)
			{
				foreach (var attribute in symbol.GetAttributes())
				{
					if (attribute.AttributeClass?.ToDisplayString() == KnownTypeSymbols.CrystalXmlOutputAttributeFullName)
					{
						return attribute;
					}
				}
				return null;
			}

			/// <summary>Reports <c>CXML0002</c> on a type that asks for XML output but hosts no generated serializer</summary>
			/// <remarks>Neither generation pipeline ever reaches such a type, so without this diagnostic the attribute would be silently inert.</remarks>
			public void ReportOrphanXmlOutput(TypeDeclarationSyntax typeDeclaration, string displayName)
			{
				this.ContextClassLocation = typeDeclaration.GetLocation();

				ReportDiagnostic(
					new(
						"CXML0002",
						"XML output requires a serializer container",
						"The type '{0}' is decorated with [CrystalXmlOutput], but hosts no generated serializer: no XML output is produced for it. Add [CrystalConverter] (with one [CrystalSerializable] per type to serialize), use the [CrystalXmlConverter] alias, or decorate the type with a self-serializable attribute.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					this.ContextClassLocation,
					displayName);

				this.ContextClassLocation = null;
			}

			/// <summary>Parses a self-serializable type: a partial type decorated with an attribute that carries the <c>[CrystalJsonSelfSerializable]</c> meta-marker</summary>
			/// <remarks>The type acts as its own container: the generated code is nested under the entity itself (ex: <c>Widget.ReadOnly</c>).</remarks>
			public CrystalJsonContainerMetadata? ParseSelfSerializableMetadata(TypeDeclarationSyntax typeDeclaration, SemanticModel semanticModel, CancellationToken cancellationToken)
			{
				var symbol = semanticModel.GetDeclaredSymbol(typeDeclaration, cancellationToken);
				if (symbol == null) return null;

				this.ContextClassLocation = typeDeclaration.GetLocation();

				Kenobi($"ParseSelfSerializableMetadata({symbol.Name})");

				if (!EnsureSupportedLanguageVersion())
				{
					return null;
				}

				if (!typeDeclaration.Modifiers.Any(SyntaxKind.PartialKeyword))
				{
					ReportDiagnostic(
						new(
							"CJSON0004",
							"Self-serializable type must be partial",
							"The type {0} is marked for JSON self-serialization, and must be declared 'partial' so that the generated code can be added to it.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						[ symbol.ToDisplayString() ]
					);
					this.ContextClassLocation = null;
					return null;
				}

				if (symbol.IsGenericType || symbol.ContainingType is not null)
				{
					ReportDiagnostic(
						new(
							"CJSON0005",
							"Self-serializable type must be a non-generic top-level type",
							"The type {0} is marked for JSON self-serialization, but generic or nested types are not supported: no code will be generated for it.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Warning,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						[ symbol.ToDisplayString() ]
					);
					this.ContextClassLocation = null;
					return null;
				}

				if (symbol.GetMembers(SelfScopeName).Length > 0)
				{
					// the generated code would collide with the user's member, with errors pointing inside the generated file
					ReportDiagnostic(
						new(
							"CJSON0006",
							"Self-serializable type must not declare a member named '" + SelfScopeName + "'",
							"The type {0} is marked for JSON self-serialization, but already declares a member named '" + SelfScopeName + "', which is reserved for the generated container scope. Rename the member (a [JsonProperty] attribute can keep the serialized name), or use a [CrystalJsonConverter] container class instead.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						[ symbol.ToDisplayString() ]
					);
					this.ContextClassLocation = null;
					return null;
				}

				// a self-serializable type hosts its own generated code, so it can opt into XML output the same way a
				// container does; it declares no JSON format profile, so an unspecified profile derives the General format
				var (xmlProfile, xmlDictionaryFormat, xmlOmitNamespaces) = ResolveXmlOutput(symbol, FindXmlOutputAttribute(symbol), outputProfile: null, propertyNamingPolicy: null);
				this.ContextXmlDictionaryFormat = xmlDictionaryFormat;
				this.ContextWritesProxies = this.KnownSymbols.SupportsJsonProxies;

				var includedTypes = new List<CrystalJsonTypeMetadata>();
				var mappedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) { symbol };

				Queue<INamedTypeSymbol> work = [];
				work.Enqueue(symbol);

				CrawlIncludedTypes(work, mappedTypes, includedTypes, propertyNamingPolicy: null, xmlProfile);

				if (xmlProfile is not null)
				{ // a collision with the discriminator can only be seen once every type of the hierarchy has resolved its members
					ReportDiscriminatorXmlNameCollisions(includedTypes, mappedTypes, xmlProfile);
				}

				// a referenced type named like a member of the generated scope would collide inside it: exclude it
				// from generation (the emitted code falls back to runtime serialization for it) and warn
				for (int i = includedTypes.Count - 1; i >= 0; i--)
				{
					var includedType = includedTypes[i];
					// the self type itself never gets a holder (its members are the scope), so only referenced types can collide
					if (includedType.Name != symbol.Name && SelfScopeReservedNames.Contains(includedType.Name))
					{
						ReportDiagnostic(
							new(
								"CJSON0007",
								"Referenced type is named like a reserved member of the generated scope",
								"The type {0}, referenced by self-serializable type {1}, is named like a reserved member of the generated '" + SelfScopeName + "' scope: no converter is source-generated for it (runtime serialization is used instead).",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Warning,
								isEnabledByDefault: true
							),
							this.ContextClassLocation,
							[ includedType.Type.FullName.TrimEnd('?'), symbol.ToDisplayString() ]
						);
						includedTypes.RemoveAt(i);
					}
				}

				Kenobi($"Found {includedTypes.Count} total types to generate for self type {symbol.Name}");

				MaybeReportProxySurfaceNotGenerated(symbol);

				this.ContextClassLocation = null;

				return new()
				{
					Name = symbol.Name,
					Type = TypeMetadata.Create(symbol),
					IncludedTypes = includedTypes.ToImmutableEquatableArray(),
					PropertyNameCaseInsensitive = false,
					PropertyNamingPolicy = null,
					IsSelfContained = true,
					SupportsUnsafeAccessors = this.KnownSymbols.HasUnsafeAccessor,
					SupportsJsonProxies = this.KnownSymbols.SupportsJsonProxies,
					SupportsDynamicallyAccessedMembers = this.KnownSymbols.HasDynamicallyAccessedMembers,
					XmlProfile = xmlProfile,
					CrystalXmlDictionaryFormat = xmlDictionaryFormat,
					CrystalXmlOmitNamespaces = xmlOmitNamespaces,
				};
			}

			/// <summary>Ensures that the compilation's language version supports source generation, reporting a diagnostic if not</summary>
			private bool EnsureSupportedLanguageVersion()
			{
				var langVersion = (this.KnownSymbols.Compilation as CSharpCompilation)?.LanguageVersion;
				if (langVersion is null or < LanguageVersion.CSharp9)
				{
					// Unsupported lang version should be the first (and only) diagnostic emitted by the generator.
					ReportDiagnostic(
						new(
							"SYSLIB1221", //note: we use the same id as System.Text.Json, since this is the same error
							"C# language version not supported by the source generator.",
							"The JSON source generator is not available in C# {0}. Please use language version {1} or greater.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						langVersion?.ToDisplayString(), LanguageVersion.CSharp9.ToDisplayString());
					return false;
				}
				return true;
			}

			/// <summary>Drains the work queue, parsing each type and crawling any nested, derived or referenced type into the included list</summary>
			/// <param name="xmlProfile">The container's resolved XML format profile, or <see langword="null"/> when it produces no XML (which makes the whole member-level XML vocabulary inert, diagnostics included)</param>
			private void CrawlIncludedTypes(Queue<INamedTypeSymbol> work, HashSet<INamedTypeSymbol> mappedTypes, List<CrystalJsonTypeMetadata> includedTypes, string? propertyNamingPolicy, string? xmlProfile)
			{
				var excludedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
				var deferredTypes = new Queue<INamedTypeSymbol>();
				var optionalItems = new List<(INamedTypeSymbol Type, TypeMetadata Metadata)>();
				var typesByName = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);
				foreach (var type in mappedTypes)
				{
					string name = GetSerializerScopeName(type);
					if (!typesByName.ContainsKey(name)) typesByName.Add(name, type);
				}

				// two registered types can have the same simple name in two namespaces: the first one keeps the simple name, in registration order
				this.ContextQualifiedScopeNames.Clear();
				var scopeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (var type in work)
				{
					if (scopeNames.Add(GetSerializerScopeName(type))) continue;
					string uniqueName = GetQualifiedScopeName(type);
					while (typesByName.ContainsKey(uniqueName) || !scopeNames.Add(uniqueName)) uniqueName += "_";
					typesByName.Add(uniqueName, type);
					this.ContextQualifiedScopeNames.Add(type, uniqueName);
				}

				while (work.Count > 0 || deferredTypes.Count > 0)
				{
					if (work.Count == 0)
					{ // these types come last, so that they never take the name of another type
						Include(deferredTypes.Dequeue());
						continue;
					}

					var parsed = ParseType(work.Dequeue(), propertyNamingPolicy, xmlProfile);
					this.Diagnostics.AddRange(parsed.Diagnostics);
					if (parsed.Metadata is not null)
					{
						includedTypes.Add(this.ContextQualifiedScopeNames.TryGetValue(parsed.Type, out var qualifiedName) ? parsed.Metadata with { ScopeName = qualifiedName } : parsed.Metadata);
					}
					optionalItems.AddRange(parsed.References.OptionalItems);
					foreach (var (type, isDeferred) in parsed.References.Types)
					{
						if (isDeferred)
						{
							deferredTypes.Enqueue(type);
						}
						else
						{
							Include(type);
						}
					}
				}

				scopeNames.UnionWith(mappedTypes.Select(GetSerializerScopeName));

				// types that were already included below, with all the types that must be generated with them
				var visitedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

				// the list grows: the types that are included below also have items
				for (int i = 0; i < optionalItems.Count; i++)
				{
					var (type, metadata) = optionalItems[i];
					if (excludedTypes.Contains(type)) continue; // this was reported

					if (!CanGenerateWithReferences(type, propertyNamingPolicy, xmlProfile))
					{ // this type can still have a converter, if another member requires it
						Kenobi($"### Leave {type} to the runtime serializer");
						metadata.UsesRuntimeSerializer = true;
						continue;
					}

					if (visitedTypes.Add(type)) work.Enqueue(type);
					while (work.Count > 0)
					{
						var parsed = ParseType(work.Dequeue(), propertyNamingPolicy, xmlProfile);
						foreach (var reference in GetGeneratedReferences(parsed, propertyNamingPolicy, xmlProfile))
						{
							if (visitedTypes.Add(reference)) work.Enqueue(reference);
						}
						if (excludedTypes.Contains(parsed.Type) || !mappedTypes.Add(parsed.Type)) continue;

						string name = GetSerializerScopeName(parsed.Type);
						string? uniqueName = null;
						if (!scopeNames.Add(name))
						{ // the format of an item cannot depend on the names of the other types
							uniqueName = GetQualifiedScopeName(parsed.Type);
							while (!scopeNames.Add(uniqueName)) uniqueName += "_";
						}
						includedTypes.Add(uniqueName is null ? parsed.Metadata! : parsed.Metadata! with { ScopeName = uniqueName });
						optionalItems.AddRange(parsed.References.OptionalItems);
					}
				}

				void Include(INamedTypeSymbol type)
				{
					if (mappedTypes.Contains(type) || excludedTypes.Contains(type))
					{
						return;
					}

					string name = GetSerializerScopeName(type);
					if (typesByName.TryGetValue(name, out var other))
					{ // both types would be generated in the same scope
						excludedTypes.Add(type);
						ReportDuplicateTypeName(type, other);
						return;
					}

					Kenobi("### Include " + type);
					typesByName.Add(name, type);
					mappedTypes.Add(type);
					work.Enqueue(type);
				}
			}

			/// <summary>Types found while parsing the members of a type</summary>
			internal sealed class TypeReferences
			{

				/// <summary>Types that must be generated with the type, in order</summary>
				/// <remarks>The deferred types come after all the others, because the simple name of a nested or generic type is more likely to be the name of another type.</remarks>
				public List<(INamedTypeSymbol Type, bool IsDeferred)> Types { get; } = [ ];

				/// <summary>Types of items that the runtime serializer can also handle, with the metadata of the item in the type of the member</summary>
				/// <remarks>These are the types that are only found inside nested collections, read-only dictionaries, or under the name of a nested or generic type.</remarks>
				public List<(INamedTypeSymbol Type, TypeMetadata Metadata)> OptionalItems { get; } = [ ];

			}

			/// <summary>Result of parsing a type, which only depends on the type itself</summary>
			private sealed class ParsedType
			{

				public required INamedTypeSymbol Type { get; init; }

				/// <summary>Metadata of the type, or <see langword="null"/> if the parsing failed</summary>
				public required CrystalJsonTypeMetadata? Metadata { get; init; }

				public required TypeReferences References { get; init; }

				/// <summary>Problems found in the type, which are only reported if the type must be generated</summary>
				public required List<DiagnosticInfo> Diagnostics { get; init; }

				/// <summary>Result of <see cref="GetGeneratedReferences"/></summary>
				public List<INamedTypeSymbol>? GeneratedReferences { get; set; }

			}

			/// <summary>Types that were already parsed for this container</summary>
			private Dictionary<INamedTypeSymbol, ParsedType> ParsedTypes { get; } = new(SymbolEqualityComparer.Default);

			/// <summary>Results of <see cref="CanGenerateWithReferences"/></summary>
			private Dictionary<INamedTypeSymbol, bool> OptionalTypes { get; } = new(SymbolEqualityComparer.Default);

			/// <summary>Maximum depth of the type arguments of an item type</summary>
			/// <remarks>A generic type with a member that is a larger instance of itself (<c>class Foo&lt;T&gt; { Foo&lt;Foo&lt;T&gt;&gt;? Next; }</c>) has no end.</remarks>
			private const int MaxTypeArgumentDepth = 8;

			/// <summary>Tests if an item type can be generated, with all the types that must be generated with it</summary>
			/// <returns><see langword="false"/> if one of these types cannot be generated without a diagnostic: the runtime serializer handles the item</returns>
			/// <remarks>
			/// <para>The result only depends on the type: the format of an item must not change when an unrelated member is added to the container.</para>
			/// <para>Each type is visited once per container. The types that refer to each other form a group that has a single result, so the result of a type is only known at the end of its group (Tarjan's algorithm).</para>
			/// </remarks>
			private bool CanGenerateWithReferences(INamedTypeSymbol root, string? propertyNamingPolicy, string? xmlProfile)
			{
				if (this.OptionalTypes.TryGetValue(root, out bool known)) return known;

				// types without a result yet, with the lowest position in this list of a type that they lead to
				var pending = new List<(INamedTypeSymbol Type, int Lowest)>();
				var positions = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
				// types between the root and the current type, with the next reference to visit
				var path = new Stack<(int Position, List<INamedTypeSymbol> References, int Next)>();

				if (!Enter(root)) return Fail();
				while (path.Count > 0)
				{
					var (position, references, next) = path.Pop();
					if (next < references.Count)
					{
						path.Push((position, references, next + 1));
						var reference = references[next];
						if (this.OptionalTypes.TryGetValue(reference, out bool canGenerate))
						{
							if (!canGenerate) return Fail();
						}
						else if (positions.TryGetValue(reference, out int other))
						{
							SetLowest(position, other);
						}
						else if (!Enter(reference))
						{
							return Fail();
						}
						continue;
					}

					int lowest = pending[position].Lowest;
					if (lowest == position)
					{ // end of the group: every type that it leads to can be generated
						for (int i = position; i < pending.Count; i++)
						{
							this.OptionalTypes.Add(pending[i].Type, true);
							positions.Remove(pending[i].Type);
						}
						pending.RemoveRange(position, pending.Count - position);
					}
					else
					{ // the previous type of the path is in the same group
						SetLowest(path.Peek().Position, lowest);
					}
				}
				return true;

				bool Enter(INamedTypeSymbol type)
				{
					int position = pending.Count;
					positions.Add(type, position);
					pending.Add((type, position));
					if (GetTypeArgumentDepth(type) > MaxTypeArgumentDepth) return false;

					// the first reference can be nullable, and the code generated for the type must not depend on it
					var parsed = ParseType((INamedTypeSymbol) type.WithNullableAnnotation(NullableAnnotation.None), propertyNamingPolicy, xmlProfile);
					if (parsed.Diagnostics.Count > 0 || !CanGenerateType(parsed)) return false;

					path.Push((position, GetGeneratedReferences(parsed, propertyNamingPolicy, xmlProfile), 0));
					return true;
				}

				void SetLowest(int position, int lowest)
				{
					if (lowest < pending[position].Lowest) pending[position] = (pending[position].Type, lowest);
				}

				bool Fail()
				{ // every type without a result leads to a type of the path, and so to the type that cannot be generated
					foreach (var (type, _) in pending) this.OptionalTypes.Add(type, false);
					return false;
				}

				static int GetTypeArgumentDepth(ITypeSymbol type) => type switch
				{
					IArrayTypeSymbol array => GetTypeArgumentDepth(array.ElementType),
					INamedTypeSymbol { TypeArguments.Length: > 0 } named => 1 + named.TypeArguments.Max(GetTypeArgumentDepth),
					_ => 0
				};
			}

			/// <summary>Returns the types that must be generated with an item type, in order</summary>
			private List<INamedTypeSymbol> GetGeneratedReferences(ParsedType parsed, string? propertyNamingPolicy, string? xmlProfile)
			{
				if (parsed.GeneratedReferences is not { } references)
				{
					references = parsed.References.Types.ConvertAll(static x => x.Type);
					// the discriminator of a derived type is only written if its parent is generated
					references.AddRange(GetPolymorphicParents(parsed.Type, propertyNamingPolicy, xmlProfile));
					parsed.GeneratedReferences = references;
				}
				return references;
			}

			/// <summary>Returns the polymorphic base types and interfaces that list a type as one of their derived types</summary>
			private IEnumerable<INamedTypeSymbol> GetPolymorphicParents(INamedTypeSymbol type, string? propertyNamingPolicy, string? xmlProfile)
			{
				var candidates = new List<INamedTypeSymbol>(type.AllInterfaces);
				for (var parent = type.BaseType; parent is not null; parent = parent.BaseType) candidates.Add(parent);

				foreach (var candidate in candidates)
				{
					if (!candidate.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() is JsonDerivedTypeAttributeFullName or JsonPolymorphicAttributeFullName)) continue;
					if (ParseType(candidate, propertyNamingPolicy, xmlProfile).Metadata is { } metadata && metadata.DerivedTypes.Any(derived => SymbolEqualityComparer.Default.Equals(derived.Symbol, type)))
					{
						yield return candidate;
					}
				}
			}

			/// <summary>Parses a type, and collects the types it refers to</summary>
			private ParsedType ParseType(INamedTypeSymbol type, string? propertyNamingPolicy, string? xmlProfile)
			{
				if (this.ParsedTypes.TryGetValue(type, out var result)) return result;

				Kenobi($"Inspect type {type}");
				int diagnosticCount = this.Diagnostics.Count;
				var references = new TypeReferences();
				CrystalJsonTypeMetadata? typeDef = null;
				try
				{
					typeDef = ParseTypeMetadata(type, references, propertyNamingPolicy, xmlProfile);
					if (typeDef is not null)
					{
						foreach (var (derivedSymbol, _, _) in typeDef.DerivedTypes)
						{
							references.Types.Add((derivedSymbol, false));
						}
					}

					// are there any nested types?
					foreach (var memberType in type.GetTypeMembers())
					{
						Kenobi($"Inspected nested type {memberType}");
						if (memberType.DeclaredAccessibility is Accessibility.Public)
						{
							references.Types.Add((memberType, false));
						}
					}
				}
				catch (Exception ex)
				{
					Kenobi($"CRASH for {type}: {ex.ToString()}");
					ReportDiagnostic(
						new(
							"CJSON0001",
							"Failed to parse JSON metadata",
							"Failed to extract the JSON serialization metadata for type {0}: {1}",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						this.ContextClassLocation,
						[ type.ToDisplayString(), ex.ToString() ]
					);
				}

				var diagnostics = this.Diagnostics.GetRange(diagnosticCount, this.Diagnostics.Count - diagnosticCount);
				this.Diagnostics.RemoveRange(diagnosticCount, diagnostics.Count);

				result = new() { Type = type, Metadata = typeDef, References = references, Diagnostics = diagnostics };
				this.ParsedTypes.Add(type, result);
				return result;
			}

			/// <summary>Names that the generated proxies and property tables declare next to the members of the type</summary>
			private static readonly HashSet<string> GeneratedMemberNames = new(StringComparer.Ordinal)
			{
				"Clone", "Converter", "Create", "EqualityContract", "Equals", "Exists", "FromValue", "Get", "GetAllNames", "GetContext", "GetHashCode", "GetPath", "GetType", "IsNullOrEmpty", "IsNullOrMissing", "IsObject", "IsObjectOrMissing", "Item",
				"JsonPack", "JsonSerialize", "m_value", "MemberwiseClone", "PrintMembers", "PropertyEncodedNames", "PropertyNames", "ReadOnly", "Set", "ToJsonValue", "ToMutable", "ToReadOnly", "ToString", "ToValue", "With", "Writable",
			};

			/// <summary>Tests if the code generated for a type would compile</summary>
			private static bool CanGenerateType(ParsedType parsed)
			{
				if (parsed.Metadata is not { } typeDef || IsReservedName(typeDef.Name, SelfScopeReservedNames))
				{
					return false;
				}

				var memberNames = new HashSet<string>(typeDef.Members.Select(static m => m.MemberName), StringComparer.Ordinal);
				foreach (var member in typeDef.Members)
				{
					if (IsReservedName(member.MemberName, GeneratedMemberNames) || (member.IsRequired && memberNames.Contains("Has" + member.MemberName)))
					{
						return false;
					}
				}

				foreach (var current in GetTypeHierarchy(parsed.Type))
				{
					foreach (var member in current.GetMembers())
					{
						var memberType = (member as IPropertySymbol)?.Type ?? (member as IFieldSymbol)?.Type;
						if (memberType is not null && memberNames.Contains(member.Name) && (!CanNameType(memberType) || IsObsoleteError(member)))
						{
							return false;
						}
					}
				}
				return true;

				static bool IsReservedName(string name, HashSet<string> reserved) => reserved.Contains(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None;

				static bool IsObsoleteError(ISymbol symbol) => symbol.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute" && a.ConstructorArguments.Length > 1 && a.ConstructorArguments[1].Value is true);

				// types that are not valid type arguments, or that have no converter
				static bool CanNameType(ITypeSymbol type) => type switch
				{
					IArrayTypeSymbol array => array.Rank == 1 && CanNameType(array.ElementType),
					INamedTypeSymbol named => !named.IsRefLikeType && !IsObsoleteError(named) && named.TypeArguments.All(CanNameType),
					_ => type.TypeKind is not (TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer),
				};
			}

			/// <param name="references">Receives the types that the members refer to</param>
			/// <param name="xmlProfile"><inheritdoc cref="CrawlIncludedTypes" path="/param[@name='xmlProfile']"/></param>
			public CrystalJsonTypeMetadata? ParseTypeMetadata(INamedTypeSymbol type, TypeReferences references, string? namingPolicy, string? xmlProfile)
			{
				// we have to extract all the properties that will be required later during the code generation phase

				bool isPolymorphic = false;
				bool hasPolymorphicAttribute = false;
				bool inferClosedTypes = false;
				string? typeDiscriminatorPropertyName = null;
				List<(INamedTypeSymbol, TypeMetadata, object?)>? derivedTypes = null;

				var members = new List<CrystalJsonMemberMetadata>();
				// kept beside the metadata, which carries no symbol (it must stay equatable for the incremental pipeline): the
				// type-level XML rules below report on the member, and a diagnostic pointing at the container instead of at the
				// offending property is one the author has to go hunting for
				var memberSymbols = new Dictionary<string, ISymbol>(StringComparer.Ordinal);
				foreach (var attribute in type.GetAttributes())
				{
					var attributeType = attribute.AttributeClass;
					if (attributeType is null) continue;

					switch (attributeType.ToDisplayString())
					{
						case JsonDerivedTypeAttributeFullName:
						{
							if (attribute.ConstructorArguments.Length > 0)
							{
								// first is the derived type
								var derivedType = (INamedTypeSymbol) attribute.ConstructorArguments[0].Value!;

								object? typeDiscriminator = null;
								if (attribute.ConstructorArguments.Length > 1)
								{ // either a string or a number
									typeDiscriminator = attribute.ConstructorArguments[1].Value!;
								}

								var derivedTypeMetadata = TypeMetadata.Create(derivedType);

								(derivedTypes ??= [ ]).Add((derivedType, derivedTypeMetadata, typeDiscriminator));
								isPolymorphic = true;
							}
							break;
						}
						case JsonPolymorphicAttributeFullName:
						{
							hasPolymorphicAttribute = true;
							// it is either the first ctor arg, or a named argument
							foreach (var arg in attribute.NamedArguments)
							{
								if (arg.Key == "TypeDiscriminatorPropertyName" && arg.Value.Value is string s)
								{
									typeDiscriminatorPropertyName = s;
								}
								else if (arg.Key == "InferClosedTypePolymorphism" && arg.Value.Value is bool b)
								{
									inferClosedTypes = b;
								}
							}
							break;
						}
					}
				}

				object? selfDiscriminator = null;
				if (!hasPolymorphicAttribute && derivedTypes is not null && derivedTypes.All(x => SymbolEqualityComparer.Default.Equals(x.Item1, type)))
				{ // a type that only lists itself, without [JsonPolymorphic], has no derived type of its own: its base type can still list it
					selfDiscriminator = derivedTypes.Select(static x => x.Item3).FirstOrDefault(static x => x is not null);
					derivedTypes = null;
					isPolymorphic = false;
				}

				if (inferClosedTypes)
				{ // [JsonPolymorphic(InferClosedTypePolymorphism = true)]: the derived types of a closed class, unless [JsonDerivedType] lists them
					var inferred = InferClosedTypeDerivedTypes(type, hasExplicitDerivedTypes: derivedTypes is not null);
					if (inferred is not null)
					{
						derivedTypes = inferred;
						isPolymorphic = true;
					}
				}

				// [DataContract] switches membership from "every public member unless excluded" to "only what [DataMember] opts in",
				// and makes accessibility stop filtering. That is a type-level fact, so it has to reach the per-member step.
				var dataContract = GetDataContractInfo(type);
				bool hasDataContract = dataContract.Present;

				var callbacks = ParseSerializationCallbacks(type);

				// if this is a derived type, we need to enumerate the symbols starting from the top (interface or base class)
				// we also want to have "id" as the first member
				int indexOfId = -1;
				// the hierarchy comes back topmost-base first, so the index of the level is the inheritance depth the
				// DataContract format orders by (see CrystalJsonMemberMetadata.InheritanceLevel)
				int inheritanceLevel = -1;
				// position of each collected member in 'members', so that a member redeclared further down the hierarchy
				// replaces the one it redeclares instead of being appended next to it
				var memberIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
				foreach (var current in GetTypeHierarchy(type))
				{
					++inheritanceLevel;
					foreach (var member in current.GetMembers())
					{
						if (member.Kind is (SymbolKind.Property or SymbolKind.Field or SymbolKind.Method))
						{
							Kenobi($"Inspecting member {member.Name}...");
							var (memberDef, memberType) = ParseMemberMetadata(member, references, namingPolicy, hasDataContract, xmlProfile);
							if (memberDef is not null)
							{
								memberDef = memberDef with { InheritanceLevel = inheritanceLevel };
								Kenobi($"Inspected member {member.Name} with type {memberDef.Type.FullName}, N={memberDef.Type.NullableOfType?.FullName}, E={memberDef.Type.ElementType?.FullName}, K={memberDef.Type.KeyType?.FullName}, V={memberDef.Type.ValueType?.FullName}");
								if (memberIndexes.TryGetValue(memberDef.MemberName, out int redeclared))
								{
									// a member redeclared further down the hierarchy is one member: the generated code declares one
									// constant per member name (two would be CS0102), and the accessor reads the most derived declaration.
									// An 'override' keeps the level of the declaration it overrides, which is where the reference
									// serializer writes it; a 'new' member is a distinct contract member and takes its own level.
									members[redeclared] = member.IsOverride ? memberDef with { InheritanceLevel = members[redeclared].InheritanceLevel } : memberDef;
								}
								else
								{
									if (member.Name == "Id")
									{
										indexOfId = members.Count;
									}
									memberIndexes[memberDef.MemberName] = members.Count;
									members.Add(memberDef);
								}
								memberSymbols[memberDef.MemberName] = member;
							}
							else
							{
								Kenobi($"Skipped member {member.Name}");
							}
						}
					}
				}

				if (indexOfId > 0)
				{ // move "Id" to the first position
					var memberId = members[indexOfId];
					members.RemoveAt(indexOfId);
					members.Insert(0, memberId);
				}

				if (typeDiscriminatorPropertyName == null && isPolymorphic)
				{
					typeDiscriminatorPropertyName = "$type";
				}

				ReportPrePopulateCallbackConflicts(type, callbacks.OnDeserializing, members);

				if (xmlProfile is not null)
				{ // a name collision can only be seen once every member of the type has resolved its own XML name
					ReportDuplicateXmlNames(type, members, memberSymbols, xmlProfile);
					ReportInvalidRootXmlName(type, dataContract.Name, xmlProfile);
					// same reason it runs here: what makes a setting inert is the member's resolved projection, not the attribute as written
					ReportInertXmlMemberSettings(members, memberSymbols);
				}

				// a type that implements one of the JSON interfaces already answers that facet: the generated converter calls it
				// instead of walking the members, so that a container and the runtime path cannot produce two different formats
				var typeMetadata = TypeMetadata.Create(type);
				bool ignoreCustom = this.ContextIgnoreCustomSerialization.Contains(type);
				var hooks = ResolveConverterHooks(type);

				// .NET 11 union: recognized by the IUnion interface or the [Union] attribute, both matched by name so the
				// generator needs no reference to the marker types (which exist only on net11.0 and later, or as a polyfill).
				bool isUnion =
					type.AllInterfaces.Any(static i => i.ToDisplayString() == KnownTypeSymbols.IUnionInterfaceFullName)
					|| type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownTypeSymbols.UnionAttributeFullName);
				List<CrystalJsonUnionCaseMetadata>? unionCases = null;
				if (isUnion)
				{
					// the non-boxing access pattern: one 'bool TryGetValue(out TCase)' per case that a hand-written union may add
					var tryGetValueCases = new HashSet<string>(StringComparer.Ordinal);
					foreach (var method in type.GetMembers("TryGetValue").OfType<IMethodSymbol>())
					{
						if (method.DeclaredAccessibility == Accessibility.Public
							&& method.ReturnType.SpecialType == SpecialType.System_Boolean
							&& method.Parameters.Length == 1
							&& method.Parameters[0].RefKind == RefKind.Out)
						{
							tryGetValueCases.Add(method.Parameters[0].Type.ToDisplayString());
						}
					}

					// the case types are the public single-parameter constructors' parameter types
					unionCases = [ ];
					var caseSymbols = new List<ITypeSymbol>();
					var seenCases = new HashSet<string>(StringComparer.Ordinal);
					foreach (var ctor in type.InstanceConstructors)
					{
						if (ctor.DeclaredAccessibility != Accessibility.Public || ctor.Parameters.Length != 1) continue;
						var caseSymbol = ctor.Parameters[0].Type;
						if (SymbolEqualityComparer.Default.Equals(caseSymbol, type)) continue; // copy constructor
						var caseName = caseSymbol.ToDisplayString();
						if (!seenCases.Add(caseName)) continue;
						var caseMetadata = TypeMetadata.Create(caseSymbol);
						caseSymbols.Add(GetUnderlyingValueType(caseSymbol));
						unionCases.Add(new()
						{
							Type = caseMetadata,
							HasTryGetValue = tryGetValueCases.Contains(caseName),
							ReadsItself = ReadsItself(GetUnderlyingValueType(caseSymbol)),
							CanHaveDiscriminator = CanHaveDiscriminator(caseSymbol),
						});
						if (caseSymbol is INamedTypeSymbol namedCase)
						{ // enroll the case type so its converter is generated (MaybeAddLinkedType skips primitives and BCL types)
							MaybeAddLinkedType(caseMetadata, namedCase, references);
						}
					}

					// a type is always after the types that derive from it, because fewer cases can be converted to them
					for (int i = 0; i < unionCases.Count; i++)
					{
						unionCases[i] = unionCases[i] with { DerivedCaseCount = caseSymbols.Count(other => !SymbolEqualityComparer.Default.Equals(other, caseSymbols[i]) && IsInstanceOf(other, caseSymbols[i])) };
					}
				}

				bool defersUnpack = !ignoreCustom && typeMetadata.IsJsonDeserializable();
				var (constructorParameters, cannotConstruct) = ResolveBindingConstructor(type, members, memberSymbols, unpackIsDelegated: defersUnpack || hooks.Unpack || isUnion);
				foreach (var parameter in constructorParameters)
				{ // a missing field reads as the declared default of the member, then as the default value of the parameter
					if (parameter.DefaultLiteral is null or "default") continue;
					int index = members.FindIndex(m => m.MemberName == parameter.MemberName);
					if (!members[index].HasNonZeroDefault) members[index] = members[index] with { DefaultLiteral = parameter.DefaultLiteral, HasNonZeroDefault = true };
				}

				var metadata = new CrystalJsonTypeMetadata
				{
					Type = typeMetadata,
					Members = members.ToImmutableEquatableArray(),
					ConstructorParameters = constructorParameters,
					CannotConstruct = cannotConstruct,
					IsPolymorphicRoot = isPolymorphic,
					HasPolymorphicAttribute = hasPolymorphicAttribute,
					SelfDiscriminator = type.IsAbstract ? null : selfDiscriminator,
					BaseTypes = GetBaseTypes(type),
					DefersSerialize = !ignoreCustom && typeMetadata.IsJsonSerializable(),
					DefersPack = !ignoreCustom && typeMetadata.IsJsonPackable(),
					DefersUnpack = defersUnpack,
					HasSerializeHook = hooks.Serialize,
					HasPackHook = hooks.Pack,
					HasUnpackHook = hooks.Unpack,
					IsUnion = isUnion,
					UnionCases = unionCases is null ? ImmutableEquatableArray<CrystalJsonUnionCaseMetadata>.Empty : unionCases.ToImmutableEquatableArray(),
					HasDataContract = hasDataContract,
					DataContractName = dataContract.Name,
					DataContractNamespace = dataContract.Namespace,
					OnSerializing = callbacks.OnSerializing,
					OnSerialized = callbacks.OnSerialized,
					OnDeserializing = callbacks.OnDeserializing,
					OnDeserialized = callbacks.OnDeserialized,
					TypeDiscriminatorPropertyName = typeDiscriminatorPropertyName,
					DerivedTypes = derivedTypes.ToImmutableEquatableArray(),
				};

				// asked of the metadata rather than recomputed here, so the warning and the emitter can never disagree
				// about which types lost their proxies
				if (this.ContextWritesProxies && metadata.SuppressesProxies && !metadata.IsUnion)
				{
					ReportProxySurfaceSuppressed(type);
				}

				return metadata;
			}

			/// <summary>Returns the base classes of a type, and all the interfaces that it implements</summary>
			/// <remarks>The nearest base class comes first. The interfaces come last, sorted by name, because the runtime serializer must select the same interface.</remarks>
			internal static ImmutableEquatableArray<TypeRef> GetBaseTypes(INamedTypeSymbol type)
			{
				var baseTypes = new List<TypeRef>();
				for (var parent = type.BaseType; parent is not null; parent = parent.BaseType)
				{
					baseTypes.Add(TypeRef.Create(parent));
				}
				baseTypes.AddRange(type.AllInterfaces.OrderBy(static t => GetSortName(t), StringComparer.Ordinal).Select(TypeRef.Create));
				return baseTypes.ToImmutableEquatableArray();

				static string GetSortName(INamedTypeSymbol t)
					=> t.ContainingType is { } parent ? $"{GetSortName(parent)}+{t.MetadataName}"
					: $"{(t.ContainingNamespace.IsGlobalNamespace ? "" : t.ContainingNamespace.ToDisplayString())}.{t.MetadataName}";
			}

			/// <summary>Selects the constructor the generated <c>Unpack</c> calls, when the type has no parameterless constructor the generated code can reach</summary>
			/// <remarks>
			/// <para>The rule is the one System.Text.Json applies: the constructor marked <c>[JsonConstructor]</c> (matched by name, whatever its namespace), else the single reachable constructor whose every parameter matches a serialized member by name (case-insensitive) and type. A parameterless constructor keeps the object-initializer form, so a type that deserialized before this rule existed still does, the same way.</para>
			/// <para>Reports <c>CJSON0027</c> and returns <c>CannotConstruct</c> when no constructor can be called: several match, or a parameter names no member. The emitter then generates an <c>Unpack</c> that throws, so that the consumer sees one diagnostic and not a compiler error inside generated code.</para>
			/// </remarks>
			private (ImmutableEquatableArray<CrystalJsonConstructorParameterMetadata> Parameters, bool CannotConstruct) ResolveBindingConstructor(INamedTypeSymbol type, List<CrystalJsonMemberMetadata> members, Dictionary<string, ISymbol> memberSymbols, bool unpackIsDelegated)
			{
				var none = ImmutableEquatableArray<CrystalJsonConstructorParameterMetadata>.Empty;

				// a value type always has a parameterless constructor; an abstract type is never constructed; a type that reads
				// itself (IJsonDeserializable<T>, an Unpack hook, a union) never reaches the member binding at all
				if (unpackIsDelegated || type.IsValueType || type.IsAbstract || type.IsStatic || type.TypeKind != TypeKind.Class)
				{
					return (none, false);
				}

				// an internal constructor is reachable when the type is declared in the consuming compilation, since the generated code is emitted there
				bool inSource = type.Locations.Any(static l => l.IsInSource);
				var constructors = new List<IMethodSymbol>();
				foreach (var constructor in type.InstanceConstructors)
				{
					if (constructor.IsStatic) continue;
					bool reachable = constructor.DeclaredAccessibility == Accessibility.Public
						|| (inSource && constructor.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal);
					if (!reachable) continue;
					if (constructor.Parameters.IsEmpty)
					{ // the object-initializer form: the shape every generated converter used before constructor binding existed
						return (none, false);
					}
					constructors.Add(constructor);
				}

				if (constructors.Count == 0)
				{
					ReportUnconstructibleType(type, "no constructor is reachable from the generated code");
					return (none, true);
				}

				var membersByName = new Dictionary<string, CrystalJsonMemberMetadata>(StringComparer.OrdinalIgnoreCase);
				foreach (var member in members)
				{
					membersByName[member.MemberName] = member;
				}

				var marked = constructors.Where(static c => c.GetAttributes().Any(static a => a.AttributeClass?.Name == "JsonConstructorAttribute")).ToList();
				if (marked.Count > 1)
				{
					ReportUnconstructibleType(type, $"[JsonConstructor] is on {marked.Count} constructors");
					return (none, true);
				}
				if (marked.Count == 1)
				{
					if (TryBindConstructor(marked[0], membersByName, memberSymbols, out var parameters, out var unmatched))
					{
						return (parameters!.ToImmutableEquatableArray(), false);
					}
					ReportUnconstructibleType(type, $"the constructor marked [JsonConstructor] has a parameter '{unmatched}' that matches no serialized member by name and type");
					return (none, true);
				}

				List<CrystalJsonConstructorParameterMetadata>? match = null;
				int matches = 0;
				string? firstUnmatched = null;
				foreach (var constructor in constructors)
				{
					if (TryBindConstructor(constructor, membersByName, memberSymbols, out var parameters, out var unmatched))
					{
						match = parameters;
						matches++;
					}
					else
					{
						firstUnmatched ??= unmatched;
					}
				}
				switch (matches)
				{
					case 1:
					{
						return (match!.ToImmutableEquatableArray(), false);
					}
					case 0:
					{
						ReportUnconstructibleType(type, $"no constructor has parameters that all match a serialized member by name and type (the parameter '{firstUnmatched}' matches none)");
						return (none, true);
					}
					default:
					{
						ReportUnconstructibleType(type, $"{matches} constructors have parameters that all match a serialized member, so the generator cannot pick one");
						return (none, true);
					}
				}
			}

			/// <summary>Binds each parameter of <paramref name="constructor"/> to the serialized member of the same name and type</summary>
			/// <returns><see langword="false"/> when a parameter matches no member, with that parameter's name in <paramref name="unmatched"/></returns>
			private static bool TryBindConstructor(IMethodSymbol constructor, Dictionary<string, CrystalJsonMemberMetadata> membersByName, Dictionary<string, ISymbol> memberSymbols, out List<CrystalJsonConstructorParameterMetadata>? parameters, out string? unmatched)
			{
				var bound = new List<CrystalJsonConstructorParameterMetadata>(constructor.Parameters.Length);
				foreach (var parameter in constructor.Parameters)
				{
					ITypeSymbol? memberType = null;
					CrystalJsonMemberMetadata? member = null;
					if (parameter.RefKind == RefKind.None
						&& !parameter.IsParams
						&& membersByName.TryGetValue(parameter.Name, out member)
						&& memberSymbols.TryGetValue(member.MemberName, out var symbol))
					{
						memberType = symbol switch
						{
							IPropertySymbol property => property.Type,
							IFieldSymbol field => field.Type,
							_ => null,
						};
					}
					// nullability annotations are not part of the match: a 'string?' parameter receives a 'string' member and the other way around
					if (memberType is null || !SymbolEqualityComparer.Default.Equals(parameter.Type, memberType))
					{
						parameters = null;
						unmatched = parameter.Name;
						return false;
					}
					bound.Add(new()
					{
						ParameterName = parameter.Name,
						MemberName = member!.MemberName,
						DefaultLiteral = GetParameterDefaultLiteral(parameter),
					});
				}
				parameters = bound;
				unmatched = null;
				return true;
			}

			/// <summary>C# literal of a parameter's explicit default value, or <see langword="null"/> when it has none</summary>
			/// <remarks>An enum default is its underlying integer, cast to the enum.</remarks>
			private static string? GetParameterDefaultLiteral(IParameterSymbol parameter)
			{
				if (!parameter.HasExplicitDefaultValue) return null;
				var value = parameter.ExplicitDefaultValue;
				switch (value)
				{
					case null: return "default";
					case string s: return CSharpCodeBuilder.Constant(s);
					case bool b: return CSharpCodeBuilder.Constant(b);
					case char c: return CSharpCodeBuilder.Constant(c);
				}
				return GetNumberExpr(value, GetUnderlyingValueType(parameter.Type));
			}

			/// <summary>Reports <c>CJSON0027</c> on a type the generated <c>Unpack</c> cannot construct</summary>
			/// <remarks>An error: without it the consumer gets a compiler error inside generated source, pointing at a constructor call they never wrote.</remarks>
			private void ReportUnconstructibleType(INamedTypeSymbol type, string reason)
			{
				ReportDiagnostic(
					new(
						"CJSON0027",
						"No constructor to deserialize this type",
						"The type '{0}' has no parameterless constructor, and {1}. Deserialization binds each constructor parameter to the serialized member of the same name (case-insensitive) and type; mark the constructor to use with [JsonConstructor].",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					type.Locations.Length > 0 ? type.Locations[0] : this.ContextClassLocation,
					[ type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(), reason ]
				);
			}

			/// <summary>Reports <c>CJSON0025</c> on a type that gets no <c>ReadOnly</c>/<c>Writable</c> proxy, because the generator does not decide its format</summary>
			/// <remarks>A warning, not an error: the converter is complete and correct, and only the optional proxy surface is missing. Silence would be wrong though, since the author asked for a container that produces proxies and one of its types quietly has none.</remarks>
			private void ReportProxySurfaceSuppressed(INamedTypeSymbol type)
			{
				ReportDiagnostic(
					new(
						"CJSON0025",
						"No JSON proxy is generated for this type",
						"The type '{0}' decides its own JSON format, through the interfaces it implements or through a converter method written in its scope, so the generator does not know the shape it produces and cannot describe it: no ReadOnly or Writable proxy is generated for it. The converter itself is unaffected.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Warning,
						isEnabledByDefault: true
					),
					type.Locations.Length > 0 ? type.Locations[0] : this.ContextClassLocation,
					// a transitively-discovered type is reached through a member, and carries that member's nullable
					// annotation; the annotation belongs to the member, not to the type being named here
					[ type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() ]
				);
			}

			/// <summary>The three converter methods an author can write by hand in a container's per-type scope</summary>
			private readonly struct ConverterHooks
			{

				/// <summary>The scope declares <c>static void Serialize(CrystalJsonWriter, T)</c></summary>
				public bool Serialize { get; init; }

				/// <summary>The scope declares <c>static JsonValue Pack(T, CrystalJsonSettings?, ICrystalJsonTypeResolver?)</c></summary>
				public bool Pack { get; init; }

				/// <summary>The scope declares <c>static T Unpack(JsonValue, ICrystalJsonTypeResolver?)</c></summary>
				public bool Unpack { get; init; }

			}

			/// <summary>Name of the container's nested scope that hosts the generated code for one type, and where the author writes their hooks</summary>
			/// <remarks>Mirrors the emitter's own naming: a generic type decorates the scope name with its arguments, so two instantiations get two scopes.</remarks>
			private static string GetSerializerScopeName(INamedTypeSymbol type)
			{
				if (type.TypeArguments.Length == 0) return type.Name;

				var sb = new StringBuilder(type.Name);
				foreach (var arg in type.TypeArguments)
				{
					sb.Append('_').Append(arg.Name);
				}
				return sb.ToString();
			}

			/// <summary>Finds the author-written converter methods in this type's scope, reporting <c>CJSON0024</c> on any that the generated code cannot call</summary>
			/// <remarks>
			/// <para>Fail-closed: a method carrying one of the three reserved names is either usable or an error. There is no silent fallback to a generated body, because a hook left unused by a typo is exactly the failure this check exists to prevent.</para>
			/// <para>Roslyn does not put generated sources in the compilation a generator observes, so only the author's own declarations are ever seen here, and the generator cannot trip over its own forwarders.</para>
			/// </remarks>
			private ConverterHooks ResolveConverterHooks(INamedTypeSymbol type)
			{
				if (this.ContextContainerSymbol is not { } container) return default;

				// the JSON vocabulary the signatures are written in; without it nothing in this container compiles anyway
				var writerType = this.KnownSymbols.CrystalJsonWriter;
				var valueType = this.KnownSymbols.JsonValue;
				var settingsType = this.KnownSymbols.CrystalJsonSettings;
				var resolverType = this.KnownSymbols.ICrystalJsonTypeResolver;
				if (writerType is null || valueType is null || settingsType is null || resolverType is null) return default;

				INamedTypeSymbol? scope = null;
				foreach (var nested in container.GetTypeMembers(this.ContextQualifiedScopeNames.TryGetValue(type, out var qualifiedName) ? qualifiedName : GetSerializerScopeName(type)))
				{
					if (nested.Arity == 0)
					{
						scope = nested;
						break;
					}
				}
				if (scope is null) return default;

				bool serialize = false, pack = false, unpack = false;
				foreach (var member in scope.GetMembers())
				{
					if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary } method) continue;

					switch (method.Name)
					{
						case "Serialize":
						{
							if (MatchesHook(method, null, writerType, type)) serialize = true;
							else ReportIncompatibleConverterHook(method, container, $"static void Serialize({writerType.Name} writer, {type.Name} instance)");
							break;
						}
						case "Pack":
						{
							if (MatchesHook(method, valueType, type, settingsType, resolverType)) pack = true;
							else ReportIncompatibleConverterHook(method, container, $"static {valueType.Name} Pack({type.Name} instance, {settingsType.Name}? settings, {resolverType.Name}? resolver)");
							break;
						}
						case "Unpack":
						{
							if (MatchesHook(method, type, valueType, resolverType)) unpack = true;
							else ReportIncompatibleConverterHook(method, container, $"static {type.Name} Unpack({valueType.Name} value, {resolverType.Name}? resolver)");
							break;
						}
					}
				}

				return new() { Serialize = serialize, Pack = pack, Unpack = unpack };
			}

			/// <summary>Tests whether a method has the exact shape the generated converter calls</summary>
			/// <param name="method">Candidate found in the type's scope</param>
			/// <param name="returnType">Expected return type, or <see langword="null"/> for <see langword="void"/></param>
			/// <param name="parameterTypes">Expected parameter types, in order</param>
			/// <remarks>Nullable reference annotations do not take part: <see cref="SymbolEqualityComparer.Default"/> ignores them, so both <c>T</c> and <c>T?</c> are accepted for a reference type. A <c>Nullable&lt;T&gt;</c> is a different type and is rejected, which is right: the generated code calls the hook with the non-nullable value, its own null check having already returned. Default values are ignored too, since the generator passes every argument explicitly.</remarks>
			private static bool MatchesHook(IMethodSymbol method, ITypeSymbol? returnType, params ITypeSymbol[] parameterTypes)
			{
				if (!method.IsStatic || method.IsGenericMethod) return false;

				if (returnType is null)
				{
					if (!method.ReturnsVoid) return false;
				}
				else if (method.ReturnsVoid || method.RefKind != RefKind.None || !SymbolEqualityComparer.Default.Equals(method.ReturnType, returnType))
				{
					return false;
				}

				if (method.Parameters.Length != parameterTypes.Length) return false;
				for (int i = 0; i < parameterTypes.Length; i++)
				{
					var parameter = method.Parameters[i];
					if (parameter.RefKind != RefKind.None) return false;
					if (!SymbolEqualityComparer.Default.Equals(parameter.Type, parameterTypes[i])) return false;
				}

				return true;
			}

			/// <summary>Reports <c>CJSON0024</c> on a method that occupies a converter hook name without the shape the generated code calls</summary>
			private void ReportIncompatibleConverterHook(IMethodSymbol method, INamedTypeSymbol container, string expectedSignature)
			{
				ReportDiagnostic(
					new(
						"CJSON0024",
						"Converter hook has an incompatible signature",
						"The method '{0}' in container '{1}' cannot be called as a converter hook: expected '{2}'. Correct the signature, or rename the method: the names Serialize, Pack and Unpack are reserved inside a generated scope.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					method.Locations.Length > 0 ? method.Locations[0] : this.ContextClassLocation,
					[ method.ToDisplayString(), container.ToDisplayString(), expectedSignature ]
				);
			}

			private void MaybeAddLinkedType(TypeMetadata metadata, INamedTypeSymbol type, TypeReferences references)
			{
				if (metadata.IsPrimitive)
				{
					return;
				}

				Kenobi($"Should we include `{type}` ?");

				if (metadata.NullableOfType is not null)
				{ // unwrap nullables, we want to inspect the concrete type
					if (!metadata.NullableOfType.IsPrimitive)
					{
						Kenobi($"--> Nullable<{metadata.NullableOfType.FullName}>");
						MaybeAddLinkedType(metadata.NullableOfType, (INamedTypeSymbol) type.TypeArguments[0], references);
					}
					return;
				}

				if (MaybeAddItemTypes(metadata, type, references))
				{ // this is a collection, only the types of its items are of interest
					return;
				}

				if (!IsTypeOfInterest(metadata, type))
				{
					Kenobi("---> ignore " + type);
					return;
				}

				// add this type to the list!
				references.Types.Add((type, false));
			}

			/// <summary>Reports <c>CJSON0031</c> on a referenced type that has the same generated name as another type of the container</summary>
			private void ReportDuplicateTypeName(INamedTypeSymbol type, INamedTypeSymbol other)
			{
				ReportDiagnostic(
					new(
						"CJSON0031",
						"Two types have the same generated name",
						"The types {0} and {1} have the same generated name '{2}': no converter is source-generated for {0} (runtime serialization is used instead, without the naming policy of the container). Rename one of the types, or register {0} in another container.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Warning,
						isEnabledByDefault: true
					),
					this.ContextClassLocation,
					[ type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(), other.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(), GetSerializerScopeName(type) ]
				);
			}

			/// <summary>Returns the name of the generated scope of a type whose simple name is the one of another type</summary>
			private static string GetQualifiedScopeName(INamedTypeSymbol type)
			{
				string name = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted));
				var sb = new StringBuilder(name.Length);
				foreach (char c in name)
				{
					if (char.IsLetterOrDigit(c)) sb.Append(c);
					else if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
				}
				return sb.ToString().TrimEnd('_');
			}

			/// <summary>Tests if a type is neither generic nor nested, nor an array</summary>
			private static bool HasSimpleName(ITypeSymbol type) => type is INamedTypeSymbol { IsGenericType: false, ContainingType: null };

			/// <summary>Adds the types of the keys, values or items of a collection, at any depth</summary>
			/// <param name="optional">The collection is itself an item that the runtime serializer can handle</param>
			/// <returns><see langword="true"/> if the type is a collection; otherwise, <see langword="false"/></returns>
			private bool MaybeAddItemTypes(TypeMetadata metadata, ITypeSymbol type, TypeReferences references, bool optional = false)
			{
				if (metadata.IsRecursiveCollection)
				{ // the types of its items were already inspected
					return true;
				}

				var keyType = metadata.KeyType ?? metadata.ReadOnlyKeyType;
				if (keyType is not null)
				{
					var valueType = metadata.ValueType ?? metadata.ReadOnlyValueType;
					var pair = FindGenericInterface(type, metadata.KeyType is not null ? "IDictionary" : "IReadOnlyDictionary");
					if (pair is not null)
					{
						optional |= metadata.KeyType is null;
						MaybeAddItemType(keyType, pair.TypeArguments[0], references, optional || !HasSimpleName(pair.TypeArguments[0]));
						if (valueType is not null)
						{
							bool isSequence = valueType.ElementType is not null && valueType.KeyType is null && valueType.ReadOnlyKeyType is null;
							MaybeAddItemType(valueType, pair.TypeArguments[1], references, optional || (!isSequence && !HasSimpleName(pair.TypeArguments[1])));
						}
					}
					return true;
				}

				if (metadata.ElementType is not null)
				{
					var item = type is IArrayTypeSymbol array ? array.ElementType : FindGenericInterface(type, "IEnumerable")?.TypeArguments[0];
					if (item is not null)
					{
						MaybeAddItemType(metadata.ElementType, item, references, optional || !HasSimpleName(item));
					}
					return true;
				}

				return false;
			}

			/// <summary>Returns the instance of a generic collection interface that a type is, or implements</summary>
			/// <remarks>If a type implements the same interface several times, this returns the last one, which is the one that <see cref="TypeMetadata"/> describes.</remarks>
			private static INamedTypeSymbol? FindGenericInterface(ITypeSymbol type, string name)
			{
				if (type is INamedTypeSymbol named && Matches(named)) return named;

				INamedTypeSymbol? result = null;
				foreach (var iface in type.AllInterfaces)
				{
					if (Matches(iface)) result = iface;
				}
				return result;

				bool Matches(INamedTypeSymbol candidate) => candidate.Name == name && candidate.IsGenericType && candidate.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic";
			}

			private void MaybeAddItemType(TypeMetadata metadata, ITypeSymbol type, TypeReferences references, bool optional)
			{
				if (metadata.NullableOfType is not null)
				{
					metadata = metadata.NullableOfType;
					type = ((INamedTypeSymbol) type).TypeArguments[0];
				}

				if (metadata.IsPrimitive || MaybeAddItemTypes(metadata, type, references, optional))
				{
					return;
				}

				Kenobi($"--> Item<{metadata.FullName}>");
				if (type.WithNullableAnnotation(NullableAnnotation.None) is not INamedTypeSymbol target || !IsTypeOfInterest(metadata, target))
				{
					return;
				}

				if (!this.KnownSymbols.Compilation.IsSymbolAccessibleWithin(target, this.KnownSymbols.Compilation.Assembly))
				{ // the generated code cannot name this type
					return;
				}

				if (optional)
				{
					references.OptionalItems.Add((target, metadata));
				}
				else
				{
					references.Types.Add((target, !HasSimpleName(target)));
				}
			}

			public static bool IsTypeOfInterest(TypeMetadata metadata, INamedTypeSymbol type)
			{
				if (metadata.IsPrimitive) return false;
				if (metadata.IsEnum()) return false;
				if (metadata.JsonType() is not JsonPrimitiveType.None) return false;
				if (metadata.NameSpace == "System" || metadata.NameSpace.StartsWith("System.")) return false;
				if (metadata.NameSpace == "Microsoft" || metadata.NameSpace.StartsWith("Microsoft.")) return false;
				if (metadata.NameSpace == "NodaTime" || metadata.NameSpace.StartsWith("NodaTime.")) return false;
				if (metadata.NameSpace == KnownTypeSymbols.CrystalJsonNamespace) return false;
				return true;
			}

			internal static string FormatName(string name, string? policy)
			{
				switch (policy)
				{
					case null: return name;
					case "camel": return char.IsLower(name[0]) ? name : (char.ToLowerInvariant(name[0]) + name.Substring(1));
					default:
					{
						Kenobi("### Invalid JSON Naming Policy: " + policy);
						return name;
					}
				}
			}

			/// <summary>Tests whether generated code (living in the same assembly, outside the type) can access a member with this accessibility directly</summary>
			/// <remarks>Private, protected and private-protected members need an accessor thunk; internal and protected-internal members are reachable directly.</remarks>
			/// <summary>Display format of a type with its namespace and the nullable annotations of its type arguments</summary>
			private static readonly SymbolDisplayFormat AnnotatedFullyQualifiedFormat = SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

			/// <summary>Returns the <c>ICollection&lt;T&gt;</c> interface through which a reader adds items to the collection of a property without a setter</summary>
			/// <returns>Fully qualified name of the interface, or <c>null</c> when the type is not a collection that can receive items (a value type, an array)</returns>
			private static string? GetFillCollectionType(ITypeSymbol? type)
			{
				if (type is not INamedTypeSymbol { IsValueType: false } named)
				{ // the getter of a value type returns a copy, and an array has a fixed size
					return null;
				}
				if (named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_ICollection_T)
				{
					return named.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(AnnotatedFullyQualifiedFormat);
				}
				foreach (var candidate in named.AllInterfaces)
				{
					if (candidate.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_ICollection_T)
					{
						return candidate.ToDisplayString(AnnotatedFullyQualifiedFormat);
					}
				}
				return null;
			}

			private static bool IsReachableFromGeneratedCode(Accessibility accessibility)
				=> accessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

			private static bool HasJsonIncludeAttribute(ISymbol member)
			{
				foreach (var attribute in member.GetAttributes())
				{
					if (attribute.AttributeClass?.ToDisplayString() == JsonIncludeAttributeFullName)
					{
						return true;
					}
				}
				return false;
			}

			/// <summary>Collects the type's serialization lifecycle callbacks, reporting <c>CJSON0015</c> on any signature generated code cannot invoke</summary>
			/// <remarks>
			/// <para>Reported at the callsite, because that is where the fix is applied. The reflection path rejects the same shapes when it builds the type's contract, with the same message for the legacy one.</para>
			/// <para>Rejecting at compile time is what lets generated code invoke the callback directly, with no runtime signature test.</para>
			/// </remarks>
			private (CrystalJsonCallbackMetadata? OnSerializing, CrystalJsonCallbackMetadata? OnSerialized, CrystalJsonCallbackMetadata? OnDeserializing, CrystalJsonCallbackMetadata? OnDeserialized) ParseSerializationCallbacks(INamedTypeSymbol type)
			{
				CrystalJsonCallbackMetadata? onSerializing = null, onSerialized = null, onDeserializing = null, onDeserialized = null;

				for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
				{
					foreach (var member in current.GetMembers())
					{
						if (member is not IMethodSymbol method) continue;

						string? kind = null;
						foreach (var attribute in method.GetAttributes())
						{
							switch (attribute.AttributeClass?.Name)
							{
								case "OnSerializingAttribute": kind = "OnSerializing"; break;
								case "OnSerializedAttribute": kind = "OnSerialized"; break;
								case "OnDeserializingAttribute": kind = "OnDeserializing"; break;
								case "OnDeserializedAttribute": kind = "OnDeserialized"; break;
							}
							if (kind is not null) break;
						}
						if (kind is null) continue;

						bool isDeserialize = kind is "OnDeserializing" or "OnDeserialized";
						if (!TryClassifyCallbackArgument(method, isDeserialize, out var argument))
						{
							// the legacy shape keeps its own message: it is the migration recipe, and people grep for it
							bool isLegacyShape = method.Parameters.Length == 1 && method.Parameters[0].Type.Name == "StreamingContext";
							// the legacy-shape message names the declaring type as well: the reflection path rejects the
							// same callback at runtime with no source location to point at, so the type has to be in the text
							string callbackName = isLegacyShape
								? $"{method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted))}.{method.Name}"
								: method.Name;
							ReportDiagnostic(
								new(
									"CJSON0015",
									"A serialization callback has a signature this serializer cannot invoke",
									isLegacyShape ? CallbackStreamingContextNotSupportedMessage : CallbackSignatureNotSupportedMessage,
									"SnowBank.Serialization.Json.CodeGen",
									DiagnosticSeverity.Error,
									isEnabledByDefault: true
								),
								method.Locations.Length > 0 ? method.Locations[0] : null,
								callbackName);
							continue;
						}

						var entry = new CrystalJsonCallbackMetadata
						{
							MethodName = method.Name,
							IsNonPublic = !IsReachableFromGeneratedCode(method.DeclaredAccessibility),
							Argument = argument,
						};
						switch (kind)
						{
							case "OnSerializing": onSerializing ??= entry; break;
							case "OnSerialized": onSerialized ??= entry; break;
							case "OnDeserializing": onDeserializing ??= entry; break;
							case "OnDeserialized": onDeserialized ??= entry; break;
						}
					}
				}

				return (onSerializing, onSerialized, onDeserializing, onDeserialized);
			}

			/// <summary>Reports <c>CJSON0016</c> when a pre-populate callback cannot coexist with how a member must be assigned</summary>
			/// <remarks>
			/// <para><c>[OnDeserializing]</c> must observe a constructed but unpopulated instance, so generated code constructs first and assigns members as statements. An <c>init</c>-only or <c>required</c> member cannot be assigned that way, and without this diagnostic the consumer would get a compiler error inside generated source they never wrote.</para>
			/// <para>Fires only when both are genuinely present on the same type: neither construct is a problem on its own.</para>
			/// </remarks>
			private void ReportPrePopulateCallbackConflicts(INamedTypeSymbol type, CrystalJsonCallbackMetadata? onDeserializing, List<CrystalJsonMemberMetadata> members)
			{
				if (onDeserializing is null) return;

				foreach (var member in members)
				{
					// the two remedies differ, so the messages do
					string? message = member switch
					{
						{ IsRequired: true } => "Remove the 'required' modifier from member '{1}' of type '{0}', or remove [OnDeserializing] from that type. A pre-populate callback must observe an unpopulated instance, so members are assigned after construction, and a 'required' member can only be set in an object initializer.",
						{ IsInitOnly: true } => "Change the 'init' accessor of member '{1}' of type '{0}' to 'set', or remove [OnDeserializing] from that type. A pre-populate callback must observe an unpopulated instance, so members are assigned after construction, which an init-only member does not allow.",
						_ => null,
					};
					if (message is null) continue;

					ReportDiagnostic(
						new(
							"CJSON0016",
							"A pre-populate callback cannot coexist with a required or init-only member",
							message,
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						type.Locations.Length > 0 ? type.Locations[0] : null,
						type.ToDisplayString(), member.MemberName);
				}
			}

			/// <summary>Reports <c>CJSON0017</c> when a <c>[JsonBooleanLiterals]</c> argument has a type with no JSON format form</summary>
			/// <remarks>The attribute takes <c>object</c> parameters so that <see langword="null"/> can mean "do not emit", which moves type checking off the compiler. This restores it at compile time, with the same message the runtime guard throws.</remarks>
			private bool ValidateBooleanLiteral(ISymbol member, TypedConstant argument, string parameterName)
			{
				if (argument.IsNull) return true;

				switch (argument.Type?.SpecialType)
				{
					case SpecialType.System_String:
					case SpecialType.System_Boolean:
					case SpecialType.System_SByte:
					case SpecialType.System_Byte:
					case SpecialType.System_Int16:
					case SpecialType.System_UInt16:
					case SpecialType.System_Int32:
					case SpecialType.System_UInt32:
					case SpecialType.System_Int64:
					case SpecialType.System_UInt64:
					case SpecialType.System_Single:
					case SpecialType.System_Double:
					{
						return true;
					}
				}

				ReportDiagnostic(
					new(
						"CJSON0017",
						"A [JsonBooleanLiterals] argument has a type with no JSON format form",
						BooleanLiteralTypeNotSupportedMessage,
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					parameterName, argument.Type?.Name ?? "?");
				return false;
			}

			/// <summary>Classifies a callback's parameter list, rejecting anything the runtime path would also reject</summary>
			private static bool TryClassifyCallbackArgument(IMethodSymbol method, bool isDeserialize, out CrystalJsonCallbackArgument argument)
			{
				argument = CrystalJsonCallbackArgument.None;

				if (!method.ReturnsVoid || method.IsStatic || method.Parameters.Length > 1)
				{
					return false;
				}
				if (method.Parameters.Length == 0)
				{
					return true;
				}
				if (!isDeserialize)
				{ // the serialize pair has no document to hand over: parameterless only
					return false;
				}

				switch (method.Parameters[0].Type.ToDisplayString())
				{
					case KnownTypeSymbols.JsonValueFullName: argument = CrystalJsonCallbackArgument.JsonValue; return true;
					case KnownTypeSymbols.JsonObjectFullName: argument = CrystalJsonCallbackArgument.JsonObject; return true;
					case KnownTypeSymbols.JsonArrayFullName: argument = CrystalJsonCallbackArgument.JsonArray; return true;
					default: return false;
				}
			}

			private static bool HasDataMemberAttribute(ISymbol member)
			{
				foreach (var attribute in member.GetAttributes())
				{
					if (attribute.AttributeClass?.ToDisplayString() == DataMemberAttributeFullName)
					{
						return true;
					}
				}
				return false;
			}

			/// <summary>Reads the type's <c>[DataContract]</c> attribute: whether it is present (which switches membership to opt-in), and the contract's own <c>Name</c> / <c>Namespace</c> values (which name the type's element on the DataContract XML format)</summary>
			private static (bool Present, string? Name, string? Namespace) GetDataContractInfo(ISymbol type)
			{
				foreach (var attribute in type.GetAttributes())
				{
					if (attribute.AttributeClass?.ToDisplayString() != DataContractAttributeFullName) continue;

					string? name = null;
					string? ns = null;
					foreach (var kv in attribute.NamedArguments)
					{
						if (kv.Key == "Name" && kv.Value.Value is string dcName)
						{
							name = dcName;
						}
						else if (kv.Key == "Namespace" && kv.Value.Value is string dcNamespace)
						{
							ns = dcNamespace;
						}
					}
					return (true, name, ns);
				}
				return (false, null, null);
			}

			#region XML member vocabulary...

			/// <summary>Resolves the member-level XML settings of a <c>[XmlProperty]</c> attribute, reporting <c>CXML0003</c>, <c>CXML0004</c> and <c>CXML0007</c></summary>
			/// <param name="member">Member being parsed (named in every diagnostic, and where they are reported)</param>
			/// <param name="type">Type of the member, which decides whether it can be projected as an XML attribute</param>
			/// <param name="xmlProfile">The container's resolved XML format profile (never <see langword="null"/>: the caller only resolves when the container produces XML)</param>
			/// <param name="rawName">The attribute's <c>Name</c> as written, <c>'@'</c> prefix included</param>
			/// <param name="attributeSpelled"><see langword="true"/> when <c>Attribute =</c> was written at all (which is what makes an explicit <see langword="false"/> a contradiction rather than a default)</param>
			/// <param name="attributeValue">The value <c>Attribute =</c> was set to</param>
			/// <param name="itemName">The attribute's <c>ItemName</c> as written</param>
			/// <param name="dictionaryFormat">The attribute's <c>DictionaryFormat</c>, as its enum member name</param>
			/// <param name="rejected"><see langword="true"/> when the member's shape was rejected here, so that no further member-level diagnostic stacks on top of the one already reported</param>
			/// <returns>The normalized settings; every rejected shape returns them empty, so that one build error is not followed by a cascade of downstream ones</returns>
			private (string? Name, bool IsAttribute, string? ItemName, string? DictionaryFormat) ResolveXmlMember(ISymbol member, TypeMetadata type, string xmlProfile, string? rawName, bool attributeSpelled, bool attributeValue, string? itemName, string? dictionaryFormat, out bool rejected)
			{
				rejected = false;

				if (xmlProfile == XmlProfileDataContract)
				{
					// The compat format derives every name from the data contract, has no notion of a user-data XML
					// attribute, and has exactly one dictionary shape. So none of these settings can be honored, and
					// honoring none of them silently would be a config that changes nothing without saying so.
					// All the present ones are named in one diagnostic: an author who wrote two of them has to see both.
					var settings = new List<string>(4);
					if (rawName is not null) settings.Add("Name = \"" + rawName + "\"");
					if (attributeSpelled && attributeValue) settings.Add("Attribute = true");
					if (itemName is not null) settings.Add("ItemName = \"" + itemName + "\"");
					// an explicitly spelled 'Default' asks to inherit, which the compat format can honor: it is not a rejection
					if (dictionaryFormat is not (null or XmlDictionaryFormatDefault)) settings.Add("DictionaryFormat = " + dictionaryFormat);

					if (settings.Count > 0)
					{
						rejected = true;
						ReportDiagnostic(
							new(
								"CXML0004",
								"The member-level XML vocabulary cannot be combined with the DataContract XML format",
								"The member '{0}' carries [XmlProperty({1})], but its container produces the DataContract XML format, whose names all come from the data contract, which has no notion of a user-data XML attribute, and which has a single dictionary shape: the setting cannot be honored. Remove it (the contract already decides), or publish the General XML format, which does honor it, from a separate container (the dual-container pattern).",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Error,
								isEnabledByDefault: true
							),
							member.Locations.Length > 0 ? member.Locations[0] : null,
							member.ToDisplayString(), string.Join(", ", settings));
					}

					return (null, false, null, null);
				}

				bool isAttribute = attributeSpelled && attributeValue;
				string? name = rawName;

				if (name is not null && name.Length > 0 && name[0] == '@')
				{ // the sugar: "@id" means an XML attribute named "id", resolved here so nothing downstream ever sees a '@'
					if (name.Length == 1)
					{
						ReportDiagnostic(
							new(
								"CXML0007",
								"An XML name is not valid",
								"The member '{0}' declares [XmlProperty(\"@\")]: the leading '@' is the sugar that projects a member as an XML attribute, and it needs a name after it (ex: \"@id\"). Write the attribute name, or use [XmlProperty(Attribute = true)] to keep the member's own name.",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Error,
								isEnabledByDefault: true
							),
							member.Locations.Length > 0 ? member.Locations[0] : null,
							member.ToDisplayString());
						rejected = true;
						return default;
					}

					if (attributeSpelled && !attributeValue)
					{ // the two spellings genuinely disagree, and silently picking either gives a format the author did not ask for
						ReportDiagnostic(
							new(
								"CXML0007",
								"An XML name is not valid",
								"The member '{0}' declares [XmlProperty(\"{1}\", Attribute = false)]: the leading '@' asks for the member to be projected as an XML attribute, while Attribute = false rejects one. Keep only one of the two: drop the '@' to project a nested element, or drop Attribute = false.",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Error,
								isEnabledByDefault: true
							),
							member.Locations.Length > 0 ? member.Locations[0] : null,
							member.ToDisplayString(), rawName);
						rejected = true;
						return default;
					}

					isAttribute = true;
					name = name.Substring(1);
				}

				// both names land in the document verbatim, so both get the same validation
				if (name is not null && !ValidateXmlName(member, name, "element or attribute"))
				{
					rejected = true;
					return default;
				}
				if (itemName is not null && !ValidateXmlName(member, itemName, "item"))
				{
					rejected = true;
					return default;
				}

				if (isAttribute && !IsXmlScalar(type))
				{ // an attribute value is text: a type with no lexical form could only ever be mangled into one
					ReportDiagnostic(
						new(
							"CXML0003",
							"Only a scalar member can be projected as an XML attribute",
							"The member '{0}' asks to be projected as an XML attribute, but its type '{1}' has no lexical form: an XML attribute value is text, so only scalars (booleans, numbers, strings, enums, dates, durations, GUIDs, URIs, byte arrays) can become one. Drop the '@' prefix (or Attribute = true) to project the member as a nested element instead.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						member.Locations.Length > 0 ? member.Locations[0] : null,
						member.ToDisplayString(), type.FullName);
					rejected = true;
					return default;
				}

				return (name, isAttribute, itemName, dictionaryFormat);
			}

			/// <summary>Reports <c>CXML0007</c> when a name is not a legal XML NCName, and returns whether it is</summary>
			/// <remarks>Uses the same probe as <c>CrystalXmlName.Create</c>, so that a name accepted at compile time cannot be rejected at runtime: <c>XmlConvert.VerifyNCName</c> throws instead of returning, so it is caught and translated here (an exception escaping the parser would surface as the generic CJSON0001 crash instead of a message the author can act on).</remarks>
			private bool ValidateXmlName(ISymbol member, string name, string role)
			{
				if (IsValidXmlName(name, out var why)) return true;

				ReportDiagnostic(
					new(
						"CXML0007",
						"An XML name is not valid",
						"The member '{0}' declares the XML {1} name '{2}', which is not a legal XML name: {3}",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString(), role, name, why);
				return false;
			}

			/// <summary>Probes whether <paramref name="name"/> is a legal XML NCName, returning the reason it is not</summary>
			/// <remarks>The same probe <c>CrystalXmlName.Create</c> uses at run time, so a name accepted at compile time cannot be rejected later. <c>XmlConvert.VerifyNCName</c> throws instead of returning, so the exception is caught and translated here: one escaping the parser would surface as the generic CJSON0001 crash instead of a message the author can act on.</remarks>
			private static bool IsValidXmlName(string name, out string? why)
			{
				try
				{
					System.Xml.XmlConvert.VerifyNCName(name);
					why = null;
					return true;
				}
				catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentException)
				{
					// XmlException for a malformed name (space, leading digit, colon, ...); ArgumentException for an
					// empty one specifically. Either way, forward VerifyNCName's own message so the diagnostic says why.
					why = ex.Message;
					return false;
				}
			}

			/// <summary>Reports <c>CXML0007</c> when a member's XML name was derived from its JSON name and is not a legal XML NCName</summary>
			/// <remarks>Its own message, under the same id: the remedy differs from the declared-name case (which is "fix the name you wrote"), because here nothing was written for XML at all and the author has to be told that adding <c>[XmlProperty]</c> is what separates the two formats.</remarks>
			private void ValidateDerivedXmlName(ISymbol member, string name)
			{
				if (IsValidXmlName(name, out var why)) return;

				ReportDiagnostic(
					new(
						"CXML0007",
						"An XML name is not valid",
						"The member '{0}' has no XML name of its own, so it takes its JSON name '{1}', which is not a legal XML name: {2}. Give it one with [XmlProperty(\"...\")], which leaves the JSON name untouched.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString(), name, why);
			}

			/// <summary>Reports <c>CXML0007</c> when a type's <c>[DataContract(Name = ...)]</c> would name the root element with something no XML parser accepts</summary>
			/// <remarks>
			/// <para>General format only, and only for a contract name: the compat format runs every name through <c>XmlConvert.EncodeLocalName</c>, and a name derived from the C# type name is a legal NCName by construction.</para>
			/// <para>Decidable from the declaration alone, which is why it is a diagnostic and not the <c>#error</c> the emitter used to carry (the member-level equivalent has been CXML0007 all along, and the two shapes deserve the same treatment). The emitter keeps its <c>#error</c> as an unreachable backstop.</para>
			/// </remarks>
			private void ReportInvalidRootXmlName(INamedTypeSymbol type, string? dataContractName, string xmlProfile)
			{
				if (xmlProfile != XmlProfileGeneral || dataContractName is null) return;
				if (IsValidXmlName(dataContractName, out var why)) return;

				ReportDiagnostic(
					new(
						"CXML0007",
						"An XML name is not valid",
						"The type '{0}' declares [DataContract(Name = \"{1}\")], which names its XML root element and is not a legal XML name: {2}. Rename the contract, or drop the Name so the root takes the type name.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					type.Locations.Length > 0 ? type.Locations[0] : null,
					type.ToDisplayString(), dataContractName, why);
			}

			/// <summary>Reports <c>CXML0006</c> on a sequence whose items are themselves bare sequences, with no intermediate type to name the inner items</summary>
			/// <remarks>
			/// <para>General format only. The DataContract format derives a name for every level from the contract (an inner sequence of strings becomes <c>ArrayOfstring</c> holding <c>string</c> items), so the shape is decidable there and the compat emitter names it instead of rejecting it; rejecting it would block porting a legacy DTO that <c>DataContractSerializer</c> serializes today.</para>
			/// <para>A dictionary is not a bare sequence on either side of this test: its entries are named by the resolved dictionary format, so it always has names to give, which is exactly what a bare sequence lacks. Nor is a <c>byte[]</c> or a <c>string</c>, which are scalars on this format however enumerable C# considers them.</para>
			/// </remarks>
			private void ReportBareNestedCollection(ISymbol member, TypeMetadata type)
			{
				if (!IsBareXmlSequence(type, out var item)) return;
				if (!IsBareXmlSequence(item, out _)) return;

				ReportDiagnostic(
					new(
						"CXML0006",
						"A sequence of sequences has no name for its inner items",
						"The member '{0}' is a sequence of type '{1}' whose items are themselves sequences: the inner sequence has no element name to give its own items, so the shape has no XML projection. Introduce an intermediate type for the inner sequence (a small record holding one collection member), which gives the inner items a name.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString(), type.FullName);
			}

			/// <summary>Reports <c>CXML0011</c> on a dictionary member whose resolved shape carries the value as text, when the value type has no lexical form</summary>
			/// <remarks>
			/// <para>General format only: the compat format has exactly one dictionary shape (<c>KeyValueOfXY</c> with <c>Key</c>/<c>Value</c> child elements), which always has room for a nested value.</para>
			/// <para>Decidable from the declarations alone (the member's <c>DictionaryFormat</c>, else the container's, else the profile default), which is why it is a diagnostic and not the <c>#error</c> the emitter used to carry. The <c>#error</c> stays in the emitter as an unreachable backstop, so a future shape that forgets this check still cannot emit a mangled document.</para>
			/// <para>The key position is not checked here: a key's lexical form is fixed by the key type, and a key that has none is already rejected elsewhere; what varies per shape is only where the value lands.</para>
			/// </remarks>
			private void ReportUnprojectableDictionaryValue(ISymbol member, TypeMetadata type, string? memberDictionaryFormat)
			{
				var actual = type.NullableOfType ?? type;
				if (actual.KeyType is null || actual.ValueType is not { } valueType) return;

				string format =
					memberDictionaryFormat is not (null or XmlDictionaryFormatDefault) ? memberDictionaryFormat
					: this.ContextXmlDictionaryFormat is { } containerFormat && containerFormat != XmlDictionaryFormatDefault ? containerFormat
					: XmlDictionaryFormatDirect;

				if (format is not (XmlDictionaryFormatKeyAttribute or XmlDictionaryFormatKeyValueAttributes)) return;
				if (IsXmlScalar(valueType)) return;

				ReportDiagnostic(
					new(
						"CXML0011",
						"A dictionary value has no lexical form for the shape that was asked for",
						"The member '{0}' asks for the {1} dictionary shape, which carries the entry VALUE as text, but its value type '{2}' has no lexical form: only scalars (booleans, numbers, strings, enums, dates, durations, GUIDs, URIs, byte arrays) can land in a text position. Use the Direct or KeyValueElements shape instead, which hold the value as a nested element.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString(), format, valueType.FullName);
			}

			/// <summary>Reports <c>CXML0012</c>: a setting that was written explicitly, resolved, and then never consulted by the output the container produces</summary>
			/// <param name="location">Where the setting was written (the member, or the container's own declaration)</param>
			/// <param name="owner">Display name of the member or container carrying the setting</param>
			/// <param name="setting">The setting as written, ex: <c>ItemName = "tag"</c></param>
			/// <param name="why">Why the output never consults it, and what would make it meaningful; phrased as a sentence with no trailing period</param>
			/// <remarks>
			/// <para>info, deliberately, and the only member of the CXML range that is not an error. Every other CXML diagnostic
			/// rejects a shape whose document would be wrong or unwritable; an inert setting produces a document that is entirely
			/// correct, and only the declaration is misleading. Failing a build over a correct format would be the wrong trade, and a
			/// warning would land in the build log of consumers who did nothing wrong (a container inherited from a template, a
			/// setting that stopped applying when a member's type changed).</para>
			/// <para>It exists because the no-silent-configuration doctrine of this overlay cuts both ways: a setting that changes
			/// the output without being asked for is rejected, and a setting that asks for something the output never delivers should not
			/// pass unmentioned either. It is the same reasoning that made CXML0004 reject an inert member-level option on the compat
			/// format, applied where the resulting document is right and only the author's expectation is not.</para>
			/// </remarks>
			private void ReportInertXmlSetting(Location? location, string owner, string setting, string why)
			{
				ReportDiagnostic(
					new(
						"CXML0012",
						"An XML setting has no effect here",
						"The XML setting '{1}' declared on '{0}' has no effect: {2}. The document produced is correct; the setting simply does nothing, so remove it (or change what makes it inert).",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Info,
						isEnabledByDefault: true
					),
					location,
					owner, setting, why);
			}

			/// <summary>Reports <c>CXML0012</c> on the member-level settings a type's resolved format will never consult</summary>
			/// <remarks>
			/// <para>Run once every member of the type has resolved, for the same reason <see cref="ReportDuplicateXmlNames"/> is: what
			/// makes a setting inert is the member's resolved projection (attribute versus element, scalar versus sequence), not the
			/// attribute as written.</para>
			/// <para>The compat format needs no case of its own here: <c>ResolveXmlMember</c> rejects the whole member-level vocabulary
			/// on it (CXML0004) and hands back empty settings, so nothing this method reads is ever set on that profile.</para>
			/// </remarks>
			private void ReportInertXmlMemberSettings(List<CrystalJsonMemberMetadata> members, Dictionary<string, ISymbol> memberSymbols)
			{
				foreach (var member in members)
				{
					if (!memberSymbols.TryGetValue(member.MemberName, out var symbol)) continue;
					var location = symbol.Locations.Length > 0 ? symbol.Locations[0] : null;

					// the three reasons an ItemName can be inert are mutually exclusive, and the most specific one is the useful
					// one: a self-writing type is also "not written as items", and reporting it as such would send the author
					// looking for a collection to add rather than at the WriteXml that owns the content
					if (member.XmlItemName is not null)
					{
						string setting = "ItemName = \"" + member.XmlItemName + "\"";

						if (WritesItsOwnXmlContent(member.Type))
						{
							ReportInertXmlSetting(location, symbol.ToDisplayString(), setting, SelfWritingReason(member.Type));
						}
						else if (!HasXmlItems(member.Type))
						{ // ItemName names the items of a sequence, or the entries of a dictionary: a member that has neither has nothing to name
							ReportInertXmlSetting(
								location,
								symbol.ToDisplayString(),
								setting,
								$"the member's type '{member.Type.FullName}' is written as a single value, not as items: there is nothing for this name to apply to");
						}
						else if (IsXmlDictionary(member.Type) && ResolveXmlDictionaryFormat(member.CrystalXmlDictionaryFormat) == XmlDictionaryFormatDirect)
						{ // the Direct shape spells each entry with its own key, so it never asks for an entry name
							ReportInertXmlSetting(
								location,
								symbol.ToDisplayString(),
								setting,
								"the dictionary resolves to the Direct shape, whose entries are named after their own key: there is no entry name for this setting to supply. Pick one of the entry-naming shapes (KeyAttribute, KeyValueAttributes, KeyValueElements) if the entries should carry this name instead");
						}
					}

					if (member.CrystalXmlDictionaryFormat is not (null or XmlDictionaryFormatDefault) && WritesItsOwnXmlContent(member.Type))
					{ // the other half of the content vocabulary, inert for exactly the same reason
						ReportInertXmlSetting(
							location,
							symbol.ToDisplayString(),
							"DictionaryFormat = " + member.CrystalXmlDictionaryFormat,
							SelfWritingReason(member.Type));
					}

					if (member.XmlIsAttribute && member.IgnoreCondition == "Never")
					{ // an attribute has no nil form (there is no attribute of an attribute), so a null one is absent whatever was asked
						ReportInertXmlSetting(
							location,
							symbol.ToDisplayString(),
							"JsonIgnore(Condition = Never)",
							"the member is projected as an XML attribute, and an attribute has no nil form: a null value makes it absent whatever the condition asks for. Project the member as a nested element to get the explicit nil the condition is asking for (it stays honored on the JSON format either way)");
					}
				}
			}

			/// <summary>Tests whether a member's type writes its own XML content, which is what puts the content out of the member's reach</summary>
			/// <remarks>The emitter opens the element (under the member's name) and hands everything inside it to the type's
			/// <c>ICrystalXmlSerializable.WriteXml</c>. This branch wins over the collection and dictionary shapes in
			/// <c>WriteXmlValueContent</c>, so a self-writing type that is also a collection is not written as items, whatever its C#
			/// shape suggests. The member's name still applies, since the shell is the parent's to write.</remarks>
			private static bool WritesItsOwnXmlContent(TypeMetadata type) => (type.NullableOfType ?? type).IsCrystalXmlSerializable();

			/// <summary>The <c>why</c> of an option a self-writing type puts out of reach</summary>
			private static string SelfWritingReason(TypeMetadata type)
				=> $"the member's type '{type.FullName}' writes its own XML content (it implements ICrystalXmlSerializable), so only the element NAME comes from this member; everything inside the element is that type's own business";

			/// <summary>Tests whether a member's type is written as a dictionary on the XML format</summary>
			private static bool IsXmlDictionary(TypeMetadata type)
			{
				var actual = type.NullableOfType ?? type;
				return actual.KeyType is not null && actual.ValueType is not null;
			}

			/// <summary>Returns the dictionary shape a member resolves to: its own override, else the container's, else the profile's default</summary>
			/// <remarks>Deliberately the same three-step walk as the emitter's <c>Emitter.ResolveXmlDictionaryFormat</c>: what makes a
			/// setting inert is the shape the document is actually written in, so a diagnostic resolving it differently from the
			/// emitter would be reporting on a shape nobody produces.</remarks>
			private string ResolveXmlDictionaryFormat(string? memberFormat)
			{
				if (memberFormat is not (null or XmlDictionaryFormatDefault)) return memberFormat;
				if (this.ContextXmlDictionaryFormat is { } containerFormat && containerFormat != XmlDictionaryFormatDefault) return containerFormat;
				return XmlDictionaryFormatDirect;
			}

			/// <summary>Tests whether a member's type is written as a series of items on the XML format (a sequence's items, or a dictionary's entries), which is what an <c>ItemName</c> can name</summary>
			/// <remarks>Deliberately built on the same two predicates the emitter dispatches on, so that a member this reports as having no items is one the emitter writes as a single value.</remarks>
			private static bool HasXmlItems(TypeMetadata type)
			{
				var actual = type.NullableOfType ?? type;
				return (actual.KeyType is not null && actual.ValueType is not null) || IsBareXmlSequence(actual, out _);
			}

			/// <summary>Reports <c>CXML0005</c> when two members of a type resolve to the same effective XML name, once the <c>'@'</c> sugar has been normalized</summary>
			/// <remarks>
			/// <para>Elements and attributes are checked separately, because in XML they do not share a namespace: an attribute and a child element may legitimately carry the same name, and rejecting that pair would be a false positive on a perfectly readable document.</para>
			/// <para>Only member-versus-member: a collision with a polymorphic type's discriminator cannot be seen from here, because a derived type does not know its own hierarchy. It is checked over the whole container instead, by <see cref="ReportDiscriminatorXmlNameCollisions"/>, and reported under the same id.</para>
			/// <para>The remedy is profile-aware, because the obvious one is not available on both: on the DataContract format an <c>[XmlProperty]</c> rename is itself rejected (CXML0004), so the fix has to point at the <c>[DataMember(Name = ...)]</c> that owns the colliding name.</para>
			/// <para>This is also where the effective XML name of every member is validated on the general format (CXML0007). <c>ResolveXmlMember</c> only sees the names an <c>[XmlProperty]</c> declares, so a member that inherits its XML name from its JSON one (<c>[JsonPropertyName("$id")]</c>, or a raw member name the naming policy leaves alone) would otherwise reach the emitter unchecked and land in the document verbatim. The compat format is immune: it runs every name through <c>XmlConvert.EncodeLocalName</c>, which has a legal spelling for any input.</para>
			/// </remarks>
			private void ReportDuplicateXmlNames(INamedTypeSymbol type, List<CrystalJsonMemberMetadata> members, Dictionary<string, ISymbol> memberSymbols, string xmlProfile)
			{
				// naming the remedy the other format uses would send the author straight into CXML0004
				string remedy =
					xmlProfile == XmlProfileDataContract
						? "The names come from the data contract on this format, so rename one of them there, with [DataMember(Name = \"...\")]."
						: "Rename one of them for XML with [XmlProperty(\"...\")], which leaves the JSON name untouched.";

				var elements = new Dictionary<string, string>(StringComparer.Ordinal);
				var attributes = new Dictionary<string, string>(StringComparer.Ordinal);

				foreach (var member in members)
				{
					// the same name the emitter writes: the data contract's on the compat format, the JSON name on the general
					// one (which is what an XML name derives from there when the member does not override it)
					string effective =
						member.CrystalXmlName
						?? (xmlProfile == XmlProfileDataContract ? member.DataMemberName ?? member.MemberName : member.Name);
					var seen = member.XmlIsAttribute ? attributes : elements;

					if (xmlProfile == XmlProfileGeneral && member.CrystalXmlName is null && memberSymbols.TryGetValue(member.MemberName, out var symbol))
					{ // the name was not declared for XML: it fell back to the JSON one, which nothing has validated yet
						ValidateDerivedXmlName(symbol, effective);
					}

					if (!seen.TryGetValue(effective, out var previous))
					{
						seen.Add(effective, member.MemberName);
						continue;
					}

					ReportDiagnostic(
						new(
							"CXML0005",
							"Two members resolve to the same XML name",
							"The members '{1}' and '{2}' of type '{0}' both resolve to the XML {3} name '{4}': one of the two would silently win in the document, which parses either way. {5}",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						type.Locations.Length > 0 ? type.Locations[0] : null,
						type.ToDisplayString(), previous, member.MemberName, member.XmlIsAttribute ? "attribute" : "element", effective, remedy);
				}
			}

			/// <summary>Returns the XML name the type discriminator of a polymorphic root occupies: its JSON property name, with the leading <c>'$'</c> removed</summary>
			/// <param name="declaredPropertyName">The root's <c>TypeDiscriminatorPropertyName</c>, or <see langword="null"/> when it declares none (the JSON default, <c>$type</c>)</param>
			/// <returns>The attribute name, which may be empty when the declared name is nothing but the <c>'$'</c> (a shape the emitter rejects with a <c>#error</c>)</returns>
			/// <remarks><b>Shared with the emitter</b> (hence <c>internal</c>): the collision check below and <c>Emitter.WriteXmlDiscriminator</c> must resolve the same name, or the check would guard a name the document never carries. Spelling the rule twice is what would let them drift.</remarks>
			internal static string GetXmlDiscriminatorName(string? declaredPropertyName)
			{
				string declared = declaredPropertyName ?? "$type";
				return declared.StartsWith("$", StringComparison.Ordinal) ? declared.Substring(1) : declared;
			}

			/// <summary>Reports <c>CXML0005</c> when a member of a derived type resolves to the XML name the type discriminator will occupy</summary>
			/// <remarks>
			/// <para>General format only: this is the output that writes the discriminator as an XML attribute on every derived element,
			/// named after the JSON discriminator property with its leading <c>'$'</c> removed. Two attributes of one name on one
			/// element is not even a well-formed document, and nothing downstream would say so.</para>
			/// <para>Run over the whole container rather than per type, because a derived type does not know its own hierarchy: the
			/// discriminator is declared on the polymorphic root, which is a different type, parsed separately.</para>
			/// <para>Only attribute-projected members collide: a child element of the same name shares no namespace with an attribute,
			/// exactly as in the member-versus-member check.</para>
			/// </remarks>
			private void ReportDiscriminatorXmlNameCollisions(List<CrystalJsonTypeMetadata> includedTypes, HashSet<INamedTypeSymbol> mappedTypes, string xmlProfile)
			{
				if (xmlProfile != XmlProfileGeneral) return;

				var byRef = new Dictionary<TypeRef, CrystalJsonTypeMetadata>();
				foreach (var includedType in includedTypes)
				{
					byRef[includedType.Type.Ref] = includedType;
				}

				// This pass and the emitter must cover the same set, or the document would carry an attribute nothing checked.
				// The emitter annotates every type its PolymorphicMap has an entry for; that map is built (Emitter's ctor) by
				// walking the DerivedTypes of every included type, which is exactly what this loop walks. The IsPolymorphicRoot
				// guard below costs nothing today because the two are equivalent by construction: the flag is set by the very
				// [JsonDerivedType] parse that fills DerivedTypes, so a non-empty DerivedTypes implies the flag and vice-versa.
				// If either side ever stops implying the other (a derived-type list built from something other than that
				// attribute, or a root flagged without one), this is the pair to re-align.
				foreach (var root in includedTypes)
				{
					if (!root.IsPolymorphicRoot || root.DerivedTypes.Count == 0) continue;

					string name = GetXmlDiscriminatorName(root.TypeDiscriminatorPropertyName);
					if (name.Length == 0) continue; // the emitter rejects that shape on its own

					foreach (var (_, derivedType, _) in root.DerivedTypes)
					{
						if (!byRef.TryGetValue(derivedType.Ref, out var derived)) continue;

						foreach (var member in derived.Members)
						{
							if (!member.XmlIsAttribute) continue;
							if ((member.CrystalXmlName ?? member.Name) != name) continue;

							ReportDiagnostic(
								new(
									"CXML0005",
									"Two members resolve to the same XML name",
									"The member '{1}' of type '{0}' resolves to the XML attribute name '{2}', which is also where the type discriminator of '{3}' is written on this format: the element would carry that attribute twice, which is not a well-formed document. Rename the member for XML with [XmlProperty(\"...\")], which leaves the JSON name untouched, or rename the discriminator with [JsonPolymorphic(TypeDiscriminatorPropertyName = \"...\")].",
									"SnowBank.Serialization.Json.CodeGen",
									DiagnosticSeverity.Error,
									isEnabledByDefault: true
								),
								FindLocation(mappedTypes, derived.Type.Ref),
								derived.Type.FullName, member.MemberName, name, root.Type.FullName);
						}
					}
				}
			}

			/// <summary>Returns the declaration location of one of the crawled types, or the container's own when the symbol is out of reach</summary>
			private Location? FindLocation(HashSet<INamedTypeSymbol> mappedTypes, TypeRef type)
			{
				foreach (var symbol in mappedTypes)
				{
					if (symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == type.FullyQualifiedName)
					{
						return symbol.Locations.Length > 0 ? symbol.Locations[0] : this.ContextClassLocation;
					}
				}
				return this.ContextClassLocation;
			}

			/// <summary>Reports <c>CXML0008</c> when a member's custom converter has no XML facet, on a container that produces XML</summary>
			/// <remarks>
			/// <para>A converter attached to a member replaces the rules that would otherwise decide the member's format form. On a
			/// container that publishes two formats, a converter that only answers for one of them leaves the other to be written by
			/// the very rules it was declared to replace: the JSON says <c>"0"</c>/<c>"1"</c> while the XML says <c>true</c>/<c>false</c>,
			/// with nothing in the source saying so. That is the silently-divergent format this range exists to reject.</para>
			/// <para>This fires for the built-in converters too (<c>[JsonBooleanLiterals]</c>): they are JSON converters, and there is
			/// no XML form of "write this boolean as 0 or 1" that the generator may assume on the author's behalf.</para>
			/// </remarks>
			private void ReportMissingXmlConverterFacet(ISymbol member, TypeMetadata type, string converterType)
			{
				ReportDiagnostic(
					new(
						"CXML0008",
						"A member's custom converter has no XML facet",
						"The member '{0}' is written through the custom converter '{1}', but its container also produces XML, and that converter does not implement ICrystalXmlSerializer<{2}>: the converter owns the member's JSON form while its XML form would be written by the rules the converter replaced, so the two formats would disagree with nothing in the source saying so. Implement the XML facet on the converter, drop the converter (the member's own type is then written directly on both formats), or publish XML from a separate container (the dual-container pattern).",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString(), converterType, (type.NullableOfType ?? type).FullName);
			}

			/// <summary>Reports <c>CXML0009</c> when a member is projected as an XML attribute and also carries a custom converter</summary>
			/// <remarks>
			/// <para>A rejection by construction, not a missing feature: the XML facet's only entry point (<c>WriteXml</c>) writes an
			/// element, so there is no call a generated body could make that would turn a converter into an attribute value. The
			/// attribute path would therefore format the member with the very rules the converter was declared to replace, and the
			/// two formats would disagree with nothing in the source saying so - exactly what CXML0008 rejects, one door further on.</para>
			/// <para>Reported for any converter, including one that does implement the XML facet: having the facet is what makes the
			/// bypass silent rather than merely wrong, since the author has every reason to believe it is being used.</para>
			/// </remarks>
			private void ReportConvertedAttributeMember(ISymbol member, string converterType)
			{
				ReportDiagnostic(
					new(
						"CXML0009",
						"A member projected as an XML attribute cannot go through a custom converter",
						"The member '{0}' is projected as an XML attribute and is written through the custom converter '{1}': the XML facet of a converter writes an ELEMENT, so it cannot produce an attribute value, and the attribute would be written by the rules the converter replaced - the JSON and the XML of this member would disagree with nothing in the source saying so. Keep one of the two: drop the '@' projection, or drop the converter.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString(), converterType);
			}

			/// <summary>Reports <c>CXML0010</c> on a DataContract-profile member whose type carries <c>[CollectionDataContract]</c></summary>
			/// <remarks>
			/// <para>That attribute renames the collection's contract, its items and (for a dictionary) its key and value elements.
			/// This emission derives every one of those names from the item types instead, so honoring the attribute is not a matter
			/// of degree: a member carrying it would silently get a different format from the one the application reads today, which is
			/// the single failure mode this whole profile exists to prevent.</para>
			/// <para>Only the member's own type is probed. A collection nested inside another collection, or a dictionary value type,
			/// carrying the attribute is not seen here, which is a gap this diagnostic does not close.</para>
			/// </remarks>
			private void ReportUnsupportedCollectionDataContract(ISymbol member, ITypeSymbol memberType)
			{
				var named = GetUnderlyingValueType(memberType);
				bool present = false;
				foreach (var attribute in named.GetAttributes())
				{
					var attributeClass = attribute.AttributeClass;
					if (attributeClass?.Name == "CollectionDataContractAttribute" && attributeClass.ContainingNamespace?.ToDisplayString() == "System.Runtime.Serialization")
					{
						present = true;
						break;
					}
				}

				if (!present) return;

				ReportDiagnostic(
					new(
						"CXML0010",
						"[CollectionDataContract] is not honored by the generated DataContract XML format",
						"The member '{0}' is of type '{1}', which carries [CollectionDataContract]. The generated DataContract XML format derives the collection's element names from the item types, and does not read that attribute: the member would be written under names that differ from the ones DataContractSerializer produces for it. Replace the annotated collection type with a plain one (List<T>, T[], Dictionary<K,V>) on this DTO, or keep this member off the XML container.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString(), named.ToDisplayString());
			}

			/// <summary>Reports <c>CXML0013</c> on a read-only (get-only, or non-public-setter with no opt-in) <c>[DataMember]</c> property on a <c>[DataContract]</c> type</summary>
			/// <remarks>
			/// <para>Compat-only. The reference serializer's no-set-method check is property-only: a get-only (or otherwise
			/// setter-less) property carrying <c>[DataMember]</c> on a <c>[DataContract]</c> type is not a valid contract at all
			/// (<c>InvalidDataContractException</c>, "No set method for property..."), so there is no reference format to match. A
			/// <c>readonly</c> field is a different shape: that check does not look at fields, so DCS emits it, and this diagnostic
			/// does not fire for one.</para>
			/// <para>On a plain POCO (no <c>[DataContract]</c>) a get-only property is a legal, common shape: the reference
			/// serializer's reflection path just never sees a setter and omits the member, which <see
			/// cref="GetXmlDcsOrderedMembers"/> already reproduces by dropping it from emission. This diagnostic exists because that
			/// silent-omission behavior is wrong for a <c>[DataContract]</c> type: there, <c>[DataMember]</c> is the one membership
			/// signal the author wrote, and DCS rejects the contract outright rather than silently dropping the member. Emitting
			/// nothing here would print a document that hides the author's mistake instead of failing the build over it.</para>
			/// </remarks>
			private void ReportReadOnlyDataMemberProperty(ISymbol member)
			{
				ReportDiagnostic(
					new(
						"CXML0013",
						"A read-only property cannot carry [DataMember] on a [DataContract] type",
						"The member '{0}' has no accessible set method (get-only, init-only excepted, or a non-public setter with no opt-in) and carries [DataMember] on a [DataContract] type: the reference serializer rejects this contract (InvalidDataContractException: \"No set method for property...\"), so there is no format to reproduce. Add a setter (a private or init-only one is enough), remove [DataMember] from this member, or drop the type to POCO mode (no [DataContract]), where a read-only member is silently omitted instead.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString());
			}

			/// <summary>Returns whether a converter type implements the XML facet for the member's type, and whether it took the <c>Nullable&lt;T&gt;</c> form itself</summary>
			/// <remarks>The same probe order as <see cref="GetConverterFacets"/> on the JSON side: the exact form first (a converter declared for <c>T?</c> answers for the absent case itself), then the nullable-unwrapped lift.</remarks>
			private static (bool Serializer, bool NullableForm) GetXmlConverterFacet(INamedTypeSymbol? converterType, ITypeSymbol memberType)
			{
				if (converterType is null)
				{ // a converter with no symbol of its own is one of the built-ins, which are JSON-only by construction
					return (false, false);
				}

				var underlying = GetUnderlyingValueType(memberType);
				if (!ReferenceEquals(underlying, memberType) && ImplementsXmlSerializerFor(converterType, memberType))
				{
					return (true, true);
				}
				return (ImplementsXmlSerializerFor(converterType, underlying), false);
			}

			/// <inheritdoc cref="GetXmlConverterFacet"/>
			private static bool ImplementsXmlSerializerFor(INamedTypeSymbol converterType, ITypeSymbol valueType)
			{
				foreach (var iface in converterType.AllInterfaces)
				{
					if (iface.TypeArguments.Length != 1 || !SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], valueType)) continue;
					if (iface.Name == "ICrystalXmlSerializer" && iface.ContainingNamespace?.ToDisplayString() == KnownTypeSymbols.CrystalXmlNamespace)
					{
						return true;
					}
				}
				return false;
			}

			/// <summary>Tests whether a type has a lexical form on the XML format: the set the <c>CrystalXmlFormatters</c> cover, plus strings and enums</summary>
			/// <remarks>
			/// <para>This is what an XML attribute can hold, since an attribute value is text and nothing else. <c>Nullable&lt;T&gt;</c> is unwrapped (the absent case is a presence question, not a formatting one); a <c>byte[]</c> counts, because it renders as base64 text; a <c>string</c> counts even though C# makes it enumerable.</para>
			/// <para><b>Shared with the emitter</b> (hence <c>internal</c>): <c>Emitter.GetXmlScalarText</c> resolves a formatter for exactly this set, so a member the parser accepted as an attribute is one the emitter can format, and a member it rejected (CXML0003) never reaches an attribute position. Widening one without the other is what would break that.</para>
			/// </remarks>
			internal static bool IsXmlScalar(TypeMetadata type)
			{
				var actual = type.NullableOfType ?? type;

				if (actual.IsEnum()) return true;

				switch (actual.SpecialType)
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
					case SpecialType.System_Single:
					case SpecialType.System_Double:
					case SpecialType.System_Decimal:
					case SpecialType.System_String:
					case SpecialType.System_DateTime:
					{
						return true;
					}
				}

				if (actual.NameSpace == "System" && actual.Name is "TimeSpan" or "Guid" or "Uri")
				{ // the three the formatters cover that have no SpecialType of their own
					return true;
				}

				// a byte[] is base64 text on both formats; a List<byte> is not (it renders as a sequence of numbers)
				return actual.TypeKind == TypeKind.Array && actual.ElementType is { SpecialType: SpecialType.System_Byte };
			}

			/// <summary>Tests whether a type is projected as a bare sequence of unnamed children on the XML format, and hands back its item type</summary>
			/// <remarks>Bare means "brings no names of its own": a scalar is not a sequence at all (a <c>string</c> and a <c>byte[]</c> included, however enumerable C# considers them), and a dictionary is a sequence whose entries the dictionary format names.</remarks>
			private static bool IsBareXmlSequence(TypeMetadata type, [MaybeNullWhen(false)] out TypeMetadata itemType)
			{
				var actual = type.NullableOfType ?? type;
				if (!IsXmlScalar(actual) && actual.KeyType is null && actual.ElementType is { } element)
				{
					itemType = element;
					return true;
				}
				itemType = null;
				return false;
			}

			#endregion

			/// <summary>Warns (CJSON0012, suppressible) on an internal member with no include/exclude signal: the generated converter serializes it while the reflection path does not see it</summary>
			/// <remarks>The generated-only inclusion is kept for format compatibility (existing applications depend on it); the warning makes the cross-path divergence observable so the intent gets pinned explicitly ([JsonInclude] includes the member on both paths, [JsonIgnore] excludes it on both).</remarks>
			private void MaybeReportInternalUnannotated(ISymbol member)
			{
				if (member.DeclaredAccessibility is not (Accessibility.Internal or Accessibility.ProtectedOrInternal))
				{
					return;
				}
				foreach (var attribute in member.GetAttributes())
				{
					switch (attribute.AttributeClass?.Name)
					{
						case "JsonIncludeAttribute":
						case "JsonIgnoreAttribute":
						case "IgnoreDataMemberAttribute":
						{ // the intent is pinned: both paths resolve the member the same way
							return;
						}
					}
				}
				ReportDiagnostic(
					new(
						"CJSON0012",
						"An internal member is serialized by the generated converter but invisible to the reflection path",
						"The internal member '{0}' is included by the generated converter, but the reflection path does not see it: the two paths disagree on this member. Pin the intent explicitly: [JsonInclude] includes it on both paths, [JsonIgnore] excludes it on both. Suppress this warning to keep the generated-only inclusion.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Warning,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString());
			}

			#region Untagged abstract members...

			/// <summary>Warns (CJSON0023) on a serialized member whose declared type is abstract or an interface, and carries no polymorphic discriminator</summary>
			/// <remarks>
			/// <para>The writer picks the members of the runtime value and emits them with no discriminator, so nothing in the document names the type that produced them. A reader handed the declared type back has no way to choose a derived type, and the value cannot be rebuilt.</para>
			/// <para>Narrow on purpose: a collection or dictionary shape, a member a converter took over, and a type outside the application (the framework namespaces, the CrystalJson DOM) are all left alone, because none of them is a polymorphic slot the author can tag.</para>
			/// </remarks>
			private void MaybeReportUntaggedAbstractMember(ISymbol member, TypeMetadata type, ITypeSymbol typeSymbol, string? customConverterType)
			{
				if (customConverterType is not null)
				{ // the converter owns the member's form, discriminator included
					return;
				}

				if (typeSymbol is not INamedTypeSymbol declared || declared.TypeKind is not (TypeKind.Class or TypeKind.Interface))
				{ // an array, a struct, a delegate and an open type parameter are none of them an abstraction to tag
					return;
				}

				if (!declared.IsAbstract)
				{ // a concrete declared type carries the members the writer emits, so the document already matches it
					return;
				}

				if (type.ElementType is not null || type.KeyType is not null)
				{ // IList<T>, ISet<T>, IDictionary<K, V> and friends are shapes the writer projects natively, not polymorphism
					return;
				}

				if (!IsTypeOfInterest(type, declared))
				{ // the same gate the crawler applies: the framework namespaces and the CrystalJson DOM are not the author's to annotate
					return;
				}

				if (DeclaresPolymorphicDiscriminator(declared))
				{
					return;
				}

				ReportDiagnostic(
					new(
						"CJSON0023",
						"A serialized member declares an abstract type with no polymorphic discriminator",
						"The member '{0}' declares the {2} '{1}', which carries no [JsonPolymorphic] attribute. The writer emits the members of the runtime value with no discriminator, so a reader cannot bind the document back to '{1}'. Add [JsonPolymorphic] to '{1}', plus one [JsonDerivedType] per derived type.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Warning,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					// the annotation is dropped: the remedy names the type to decorate, and 'Shape?' is not what its declaration says
					member.ToDisplayString(), declared.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(), declared.TypeKind == TypeKind.Interface ? "interface" : "abstract class");
			}

#if ROSLYN5_9_OR_GREATER
			/// <summary>Tests whether a type is a C# 15 <c>closed</c> class</summary>
			/// <remarks>The compiler does not expose <c>[IsClosedTypeAttribute]</c> through <see cref="ISymbol.GetAttributes"/>, on a type declared in source or in a referenced assembly alike, so <see cref="ITypeSymbol.IsClosed"/> is the only test.</remarks>
			// ITypeSymbol.IsClosed is experimental in Roslyn 5.9 (RSEXPERIMENTAL006), and it is the only way to tell a closed class
#pragma warning disable RSEXPERIMENTAL006
			private static bool IsClosedType(INamedTypeSymbol type) => type.IsClosed;
#pragma warning restore RSEXPERIMENTAL006
#else
			/// <summary>Tests whether a type is a C# 15 <c>closed</c> class</summary>
			/// <remarks>This build is for the compilers that predate closed classes (before Roslyn 5.9), so every type reads as not closed.</remarks>
			private static bool IsClosedType(INamedTypeSymbol type) => false;
#endif

			/// <summary>Lists the derived types of a <c>closed</c> class with their discriminators, for <c>[JsonPolymorphic(InferClosedTypePolymorphism = true)]</c></summary>
			/// <param name="root">The type that carries the attribute</param>
			/// <param name="hasExplicitDerivedTypes">The type also carries <c>[JsonDerivedType]</c></param>
			/// <returns>The derived types, or <see langword="null"/> if the explicit registrations apply or if a diagnostic was reported</returns>
			/// <remarks>
			/// <para>The rules are the ones of System.Text.Json and of the runtime path (<c>CrystalJsonTypeResolver.InferClosedTypeDerivedTypes</c>):</para>
			/// <list type="bullet">
			/// <item>The discriminator of a derived type is its simple name, without type arguments.</item>
			/// <item>A derived type that is itself <c>closed</c> is replaced by its own derived types, recursively.</item>
			/// <item>A generic definition is constructed over the type arguments of the base type.</item>
			/// <item>A derived type that cannot be an instance of the constructed root is skipped: <c>IntFailure : Result&lt;int&gt;</c> for <c>Result&lt;string&gt;</c>, or a generic derived type whose base or constraints do not match the type arguments. System.Text.Json 11 throws on these.</item>
			/// <item>Explicit <c>[JsonDerivedType]</c> registrations replace the inferred list (<c>CJSON0029</c>).</item>
			/// <item>The opt-in on a type that is not closed is an error (<c>CJSON0028</c>), and so is a hierarchy that cannot be inferred (<c>CJSON0030</c>).</item>
			/// </list>
			/// <para>The derived types of a closed class are declared in the assembly of that class (the compiler rejects any other), so a walk over the types of that assembly finds them all.</para>
			/// </remarks>
			private List<(INamedTypeSymbol, TypeMetadata, object?)>? InferClosedTypeDerivedTypes(INamedTypeSymbol root, bool hasExplicitDerivedTypes)
			{
				var location = root.Locations.Length > 0 ? root.Locations[0] : this.ContextClassLocation;

				if (!IsClosedType(root))
				{
					ReportDiagnostic(
						new(
							"CJSON0028",
							"InferClosedTypePolymorphism requires a closed type",
#if ROSLYN5_9_OR_GREATER
							"The type '{0}' enables JsonPolymorphicAttribute.InferClosedTypePolymorphism but is not a closed type, so no derived types can be inferred. Declare the type 'closed' or register its derived types using JsonDerivedTypeAttribute.",
#else
							"The type '{0}' enables JsonPolymorphicAttribute.InferClosedTypePolymorphism, but the compiler predates closed classes, so no derived types can be inferred. Build with the .NET 11 SDK or later, or register the derived types using JsonDerivedTypeAttribute.",
#endif
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						location,
						root.ToDisplayString()
					);
					return null;
				}

				if (hasExplicitDerivedTypes)
				{
					ReportDiagnostic(
						new(
							"CJSON0029",
							"Explicit derived types replace the inferred derived types",
							"The type '{0}' enables JsonPolymorphicAttribute.InferClosedTypePolymorphism and also carries JsonDerivedTypeAttribute. The explicit registrations replace the inferred list, so the derived types that they do not list cannot be serialized. Remove InferClosedTypePolymorphism, or remove the JsonDerivedTypeAttribute registrations.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Warning,
							isEnabledByDefault: true
						),
						location,
						root.ToDisplayString()
					);
					return null;
				}

				var res = new List<(INamedTypeSymbol, TypeMetadata, object?)>();
				var names = new HashSet<string>(StringComparer.Ordinal);
				string? error = null;
				Walk(root);

				if (error is null && res.Count == 0)
				{
					error = root.IsGenericType ? "no derived type applies to its type arguments" : "the closed type has no derived type";
				}

				if (error is not null)
				{
					ReportDiagnostic(
						new(
							"CJSON0030",
							"The derived types of a closed type cannot be inferred",
							"The derived types of the closed type '{0}' cannot be inferred: {1}. Register the derived types with JsonDerivedTypeAttribute.",
							"SnowBank.Serialization.Json.CodeGen",
							DiagnosticSeverity.Error,
							isEnabledByDefault: true
						),
						location,
						root.ToDisplayString(), error
					);
					return null;
				}

				return res;

				void Walk(INamedTypeSymbol closedType)
				{
					foreach (var declared in FindDirectDerivedTypes(closedType))
					{
						if (error is not null) return;

						var derived = BindDerivedType(this.KnownSymbols.Compilation, declared, closedType, out error);
						if (derived is null)
						{
							if (error is null)
							{ // NOTE: a derived type that does not apply to the type arguments of the root is skipped, by design. System.Text.Json 11 throws InvalidOperationException for the whole root instead.
								continue;
							}
							error = $"'{declared.ToDisplayString()}' {error} '{closedType.ToDisplayString()}'";
							return;
						}

						// the generated code names every derived type, so each one must be accessible from the container
						if (!this.KnownSymbols.Compilation.IsSymbolAccessibleWithin(derived, this.KnownSymbols.Compilation.Assembly))
						{
							error = $"'{derived.ToDisplayString()}' is not accessible from the generated code";
							return;
						}

						if (IsClosedType(derived))
						{ // a nested closed hierarchy contributes its own derived types, but not itself
							Walk(derived);
							continue;
						}

						if (!names.Add(derived.Name))
						{
							error = $"two derived types have the same simple name '{derived.Name}'";
							return;
						}
						res.Add((derived, TypeMetadata.Create(derived), derived.Name));
					}
				}
			}

			/// <summary>Lists the types that derive directly from a class, in the assembly that declares it</summary>
			private static List<INamedTypeSymbol> FindDirectDerivedTypes(INamedTypeSymbol type)
			{
				var definition = type.OriginalDefinition;
				var res = new List<INamedTypeSymbol>();
				Visit(definition.ContainingAssembly.GlobalNamespace);
				// the order of the compiler's DerivedTypes list, which System.Text.Json reads
				res.Sort(static (x, y) => StringComparer.Ordinal.Compare(x.MetadataName, y.MetadataName));
				return res;

				void Visit(INamespaceOrTypeSymbol container)
				{
					foreach (var member in container.GetMembers())
					{
						if (member is INamespaceSymbol ns)
						{
							Visit(ns);
						}
						else if (member is INamedTypeSymbol candidate)
						{
							if (candidate.TypeKind == TypeKind.Class && SymbolEqualityComparer.Default.Equals(candidate.BaseType?.OriginalDefinition, definition))
							{
								res.Add(candidate);
							}
							Visit(candidate);
						}
					}
				}
			}

			/// <summary>Returns the derived type that matches the actual type arguments of its base, or <see langword="null"/> if there is none</summary>
			/// <param name="compilation">The compilation, for the type comparisons and the constraint checks</param>
			/// <param name="declared">A type that derives directly from the definition of <paramref name="baseType"/>, as declared (a generic definition is possible)</param>
			/// <param name="baseType">The closed base type, with its actual type arguments</param>
			/// <param name="error">Receives the end of the diagnostic message when the hierarchy is not supported: "&lt;reason&gt; '&lt;base type&gt;'". Stays <see langword="null"/> when the type does not apply to the type arguments of <paramref name="baseType"/>.</param>
			/// <remarks>
			/// <para>The rules are the ones of C#, and of <c>CrystalJsonTypeResolver.BindClosedTypeDerivedType</c>: a derived type whose base or constraints do not match the type arguments gives <see langword="null"/> with no error.</para>
			/// <para>One case differs: the CLR also accepts the array conversions between element types of the same size (<c>int[]</c> for a constraint <c>IEnumerable&lt;uint&gt;</c>). C# rejects them, so the runtime path keeps such a derived type, and this method skips it.</para>
			/// </remarks>
			private static INamedTypeSymbol? BindDerivedType(Compilation compilation, INamedTypeSymbol declared, INamedTypeSymbol baseType, out string? error)
			{
				error = null;
				var spec = declared.BaseType;
				if (spec is null) return null;

				// the type parameters of the derived type and of its containing types, bound by unification with the actual base type
				var bindings = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
				if (!TryUnify(spec, baseType)) return null;

				for (var container = declared.ContainingType; container is not null; container = container.ContainingType)
				{
					if (container.IsGenericType)
					{ // the derived type applies, but the type arguments of its containing type would have to be bound as well
						error = "is declared inside a generic type, which the source generator does not support, in the hierarchy of";
						return null;
					}
				}

				if (declared.TypeParameters.Length == 0)
				{ // ex: 'sealed class IntFailure : Result<int>' only derives from Result<int>
					return declared;
				}

				var args = new ITypeSymbol[declared.TypeParameters.Length];
				for (int i = 0; i < args.Length; i++)
				{
					if (!bindings.TryGetValue(declared.TypeParameters[i], out var arg)) return null;
					args[i] = arg;
				}
				for (int i = 0; i < args.Length; i++)
				{
					if (!SatisfiesConstraints(declared.TypeParameters[i], args[i])) return null;
				}
				return declared.Construct(args);

				// identity conversion: the same type up to tuple element names, 'dynamic' and nullable annotations, as for the CLR
				bool IsSameType(ITypeSymbol x, ITypeSymbol y) => SymbolEqualityComparer.Default.Equals(x, y) || ((CSharpCompilation) compilation).ClassifyConversion(x, y).IsIdentity;

				bool SatisfiesConstraints(ITypeParameterSymbol parameter, ITypeSymbol argument)
				{
					bool isNullableValueType = argument.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
					if (parameter.HasReferenceTypeConstraint && !argument.IsReferenceType) return false;
					if (parameter.HasValueTypeConstraint && (!argument.IsValueType || isNullableValueType)) return false;
					if (parameter.HasUnmanagedTypeConstraint && !argument.IsUnmanagedType) return false;
					if (parameter.HasConstructorConstraint && !argument.IsValueType)
					{
						if (argument is not INamedTypeSymbol { IsAbstract: false } named || !named.InstanceConstructors.Any(static c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public))
						{
							return false;
						}
					}
					foreach (var constraint in parameter.ConstraintTypes)
					{
						// a constraint can name the other type parameters of the derived type ('where TFirst : TSecond'), which are replaced by their bindings first
						if (Substitute(constraint) is not { } bound) return false;
						if (IsSameType(argument, bound)) continue;
						// a nullable value type satisfies no constraint type other than object and ValueType (CS0313 in C#, an ArgumentException from MakeGenericType)
						if (isNullableValueType && bound.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType)) return false;
						var conversion = ((CSharpCompilation) compilation).ClassifyConversion(argument, bound);
						if (!conversion.Exists || !conversion.IsImplicit || conversion.IsUserDefined || !(conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing))
						{
							return false;
						}
					}
					return true;
				}

				ITypeSymbol? Substitute(ITypeSymbol type)
				{
					switch (type)
					{
						case ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Type } parameter:
						{
							return bindings.TryGetValue(parameter, out var bound) ? bound : null;
						}
						case IArrayTypeSymbol array:
						{
							return Substitute(array.ElementType) is { } element ? compilation.CreateArrayTypeSymbol(element, array.Rank) : null;
						}
						case INamedTypeSymbol { IsGenericType: true } named:
						{
							// ex: 'Outer<U>.Inner' has no type arguments of its own, but its containing type has
							INamedTypeSymbol? definition;
							if (named.ContainingType is { } containing)
							{
								if (Substitute(containing) is not INamedTypeSymbol boundContaining) return null;
								definition = boundContaining.GetTypeMembers(named.Name, named.Arity).FirstOrDefault();
								if (definition is null) return null;
							}
							else
							{
								definition = named.OriginalDefinition;
							}
							if (named.Arity == 0) return definition;

							var typeArgs = new ITypeSymbol[named.TypeArguments.Length];
							for (int i = 0; i < typeArgs.Length; i++)
							{
								if (Substitute(named.TypeArguments[i]) is not { } typeArg) return null;
								typeArgs[i] = typeArg;
							}
							return definition.Construct(typeArgs);
						}
						default:
						{
							return type;
						}
					}
				}

				bool TryUnify(ITypeSymbol pattern, ITypeSymbol actual)
				{
					if (pattern is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Type } parameter)
					{
						if (bindings.TryGetValue(parameter, out var bound)) return IsSameType(bound, actual);
						bindings[parameter] = actual;
						return true;
					}

					if (pattern is IArrayTypeSymbol patternArray)
					{
						return actual is IArrayTypeSymbol actualArray
							&& patternArray.Rank == actualArray.Rank
							&& TryUnify(patternArray.ElementType, actualArray.ElementType);
					}

					if (pattern is INamedTypeSymbol { IsGenericType: true } patternNamed)
					{
						// 'IsGenericType' is also true for a type nested in a generic type ('Outer<U>.Inner'), whose type arguments are on the containing type
						if (actual is not INamedTypeSymbol actualNamed || !SymbolEqualityComparer.Default.Equals(patternNamed.OriginalDefinition, actualNamed.OriginalDefinition))
						{
							return false;
						}
						for (int i = 0; i < patternNamed.TypeArguments.Length; i++)
						{
							if (!TryUnify(patternNamed.TypeArguments[i], actualNamed.TypeArguments[i])) return false;
						}
						return patternNamed.ContainingType is null || (actualNamed.ContainingType is not null && TryUnify(patternNamed.ContainingType, actualNamed.ContainingType));
					}

					return IsSameType(pattern, actual);
				}
			}

			/// <summary>Tests whether a type is the declared root of a polymorphic tree, or inherits one from a base class or an interface</summary>
			/// <remarks><c>[JsonDerivedType]</c> counts on its own, because <see cref="ParseTypeMetadata"/> already treats a type carrying one as polymorphic. The walk mirrors <c>CrystalJsonTypeResolver.TryFindJsonPolymorphicAttribute</c>, so the two paths agree on which declared types carry a discriminator.</remarks>
			private static bool DeclaresPolymorphicDiscriminator(INamedTypeSymbol type)
			{
				for (INamedTypeSymbol? current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
				{
					if (HasPolymorphicAttribute(current)) return true;
				}

				foreach (var iface in type.AllInterfaces)
				{
					// no polymorphic vocabulary lives under System, and skipping it keeps the walk to the application's own interfaces
					var ns = iface.ContainingNamespace?.ToDisplayString();
					if (ns is null || ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)) continue;
					if (HasPolymorphicAttribute(iface)) return true;
				}

				return false;

				static bool HasPolymorphicAttribute(INamedTypeSymbol candidate)
				{
					foreach (var attribute in candidate.GetAttributes())
					{
						switch (attribute.AttributeClass?.ToDisplayString())
						{
							case JsonPolymorphicAttributeFullName:
							case JsonDerivedTypeAttributeFullName:
							{
								return true;
							}
						}
					}
					return false;
				}
			}

			#endregion

			/// <summary>Reports CJSON0022 on an explicit interface implementation that a <c>[DataContract]</c> type opted into its contract with <c>[DataMember]</c></summary>
			/// <remarks>
			/// <para><c>DataContractSerializer</c> ignores an explicit implementation on a plain DTO, because the member is private in metadata, and writes one on a <c>[DataContract]</c> type, under the qualified name. Skipping the member silently would write a document short of one element.</para>
			/// <para>Mangling the qualified name into an identifier would still give an element name that cannot match the reference format's, so the declaration is rejected instead.</para>
			/// </remarks>
			private void ReportExplicitInterfaceDataMember(ISymbol member)
			{
				ReportDiagnostic(
					new(
						"CJSON0022",
						"An explicit interface implementation cannot be a data member",
						"The member '{0}' is an explicit interface implementation carrying [DataMember], so it belongs to the data contract, but generated code cannot declare an accessor for a qualified member name. Promote it to a normal member (the explicit implementation can then delegate to it), or move the contract onto a DTO of its own.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					member.ToDisplayString());
			}

			/// <summary>Reports CJSON0020 (informational, once per container) when the generated JSON proxy surface (ToReadOnly/ToMutable, the ReadOnly/Writable proxy types) is left out</summary>
			/// <remarks>
			/// <para>Generating the proxy surface needs static abstract interface members, which require both a .NET 7+ runtime (the proxy interfaces are absent from the lite <c>netstandard2.0</c> build) and C# 11 (a consumer below that floor cannot implement them even when they are visible). <see cref="KnownTypeSymbols.SupportsJsonProxies"/> is the single source of truth for that combined test.</para>
			/// <para>Without this diagnostic, the loss is silent: the container still gets its converter, its <c>TypeMapper</c>, and (if requested) XML output, and a consumer only discovers the missing surface downstream, as a bare CS0117/CS1061 at whatever call site references <c>ToReadOnly</c>/<c>ToMutable</c> or the proxy types.</para>
			/// </remarks>
			private void MaybeReportProxySurfaceNotGenerated(ISymbol symbol)
			{
				if (this.KnownSymbols.SupportsJsonProxies)
				{
					return;
				}

				ReportDiagnostic(
					new(
						"CJSON0020",
						"The generated JSON proxy surface is not generated for this container",
						"The container '{0}' does not get its ToReadOnly/ToMutable methods or its ReadOnly/Writable proxy types: generating them requires a .NET 7+ runtime (static abstract interface members) and C# 11 or greater, and this compilation does not satisfy both. The converter, the TypeMapper, and any requested XML output are unaffected.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Info,
						isEnabledByDefault: true
					),
					this.ContextClassLocation,
					symbol.ToDisplayString());
			}

			/// <param name="xmlProfile"><inheritdoc cref="CrawlIncludedTypes" path="/param[@name='xmlProfile']"/></param>
			public (CrystalJsonMemberMetadata? Metadata, ITypeSymbol Type) ParseMemberMetadata(ISymbol member, TypeReferences references, string? namingPolicy, bool hasDataContract, string? xmlProfile)
			{
				// On a [DataContract] type the model is opt-in and accessibility-blind: [DataMember] is the only membership
				// signal, so a member without it is out whatever its accessibility, and a member with it is in whatever its
				// accessibility. Mirrors CrystalJsonTypeResolver.FilterMemberByAttributes, which is the reference behaviour.
				bool dataContractMember = hasDataContract && HasDataMemberAttribute(member);
				if (hasDataContract && !dataContractMember)
				{
					return default;
				}

				var memberName = member.Name;
				bool isField;
				ITypeSymbol typeSymbol;
				bool isReadOnly;
				bool isInitOnly;
				bool isRequired;
				bool isNonPublic = false;
				bool hasNonPublicGetter = false;
				bool hasNonPublicSetter = false;
				bool serializeOnly = false;

				switch (member)
				{
					case IPropertySymbol property:
					{
						if (property.IsStatic)
						{ // static members are never serialization state; an instance accessor over one would not compile (CS0176)
							return default;
						}
						if (property.IsIndexer)
						{ // an indexer is not serialization state either, and the reference serializer ignores it; its member name is "this[]", which no generated constant can carry (CS1001)
							return default;
						}
						if (!property.ExplicitInterfaceImplementations.IsDefaultOrEmpty)
						{ // an explicit implementation is private in metadata, so the reference serializer ignores it on a plain DTO; its member name is the qualified interface member, which is neither a legal identifier for the accessor thunk nor the metadata name that thunk asks for
							if (dataContractMember)
							{ // on a [DataContract] type membership is accessibility-blind, so this member is in the contract and the reference serializer writes it: reject the declaration instead of writing a document short of one element
								ReportExplicitInterfaceDataMember(member);
							}
							return default;
						}
						if (property.IsImplicitlyDeclared)
						{
							return default;
						}
						if (!IsReachableFromGeneratedCode(property.DeclaredAccessibility))
						{
							// non-public membership needs an opt-in, and there are two: [JsonInclude] in STJ mode, or
							// [DataMember] on a [DataContract] type. Either way every access goes through an accessor thunk.
							if (!HasJsonIncludeAttribute(property) && !dataContractMember)
							{
								return default;
							}
							isNonPublic = true;
						}
						else if (!dataContractMember)
						{ // in DataContract mode [DataMember] already pins the intent, so the two paths cannot disagree
							MaybeReportInternalUnannotated(property);
						}
						isField = false;
						typeSymbol = property.Type;
						isReadOnly = property.IsReadOnly;
						isRequired = property.IsRequired;

						if (!isNonPublic && property.GetMethod is { } getMethod && !IsReachableFromGeneratedCode(getMethod.DeclaredAccessibility))
						{
							// a member whose value cannot be read cannot be serialized: [JsonInclude], or [DataMember] on a
							// [DataContract] type, unlocks the accessor through a thunk; otherwise the member stays
							// invisible (same as the reflection path)
							if (!HasJsonIncludeAttribute(property) && !dataContractMember)
							{
								return default;
							}
							hasNonPublicGetter = true;
						}

						var setMethod = property.SetMethod;
						isInitOnly = false;
						if (setMethod is not null)
						{
							foreach (var mod in setMethod.ReturnTypeCustomModifiers)
							{
								if (mod.Modifier.Name == "IsExternalInit")
								{
									isInitOnly = true;
								}
							}
							if (!isNonPublic && !IsReachableFromGeneratedCode(setMethod.DeclaredAccessibility))
							{
								if (HasJsonIncludeAttribute(property) || dataContractMember)
								{ // [JsonInclude], or [DataMember] on a [DataContract] type, unlocks the non-public accessor (through a thunk)
									hasNonPublicSetter = true;
								}
								else
								{ // same as the reflection path without the opt-in: the member is serialize-only
									isReadOnly = true;
								}
							}
						}
						else if (dataContractMember
							&& property.GetMethod is { } writeGetMethod && IsReachableFromGeneratedCode(writeGetMethod.DeclaredAccessibility)
							&& property.Locations.Length > 0 && property.Locations.All(static l => l.IsInMetadata))
						{
							// A [DataMember] property from a referenced assembly reads as setter-less here: the default metadata
							// import (MetadataImportOptions.Public) drops a non-public setter, so SetMethod is null though the
							// setter exists and DataContractSerializer reaches it. The DataContract XML format is write-only and
							// needs the getter alone, so serialize the member from its getter instead of rejecting it as read-only.
							// IsReadOnly stays true, so a read path, when it lands, knows there is no direct setter and reaches the
							// value through the backing field or the hidden setter.
							serializeOnly = true;
						}

						break;
					}
					case IFieldSymbol field:
					{
						if (field.IsConst)
						{ // do not include constants
							return default;
						}
						if (field.IsStatic)
						{ // static members are never serialization state; an instance accessor over one would not compile (CS0176)
							return default;
						}
						if (field.IsImplicitlyDeclared)
						{
							return default;
						}
						if (!IsReachableFromGeneratedCode(field.DeclaredAccessibility))
						{
							if (!HasJsonIncludeAttribute(field) && !dataContractMember)
							{
								return default;
							}
							isNonPublic = true;
						}
						else if (!dataContractMember)
						{ // in DataContract mode [DataMember] already pins the intent, so the two paths cannot disagree
							MaybeReportInternalUnannotated(field);
						}
						isField = true;
						//Debug.Assert(field.Type is INamedTypeSymbol);
						typeSymbol = field.Type;
						isReadOnly = field.IsReadOnly;
						isInitOnly = false; // not possible on a field
						isRequired = field.IsRequired;
						break;
					}
					default:
					{
						return default;
					}
				}

				var type = TypeMetadata.Create(typeSymbol);

				if (typeSymbol is INamedTypeSymbol named)
				{
					MaybeAddLinkedType(type, named, references);
				}
				else if (type.ElementType is not null && typeSymbol is IArrayTypeSymbol array)
				{ // an array has no named symbol
					MaybeAddItemType(type.ElementType, array.ElementType, references, optional: array.ElementType is not INamedTypeSymbol);
				}

				var memberAttributes = member.GetAttributes();
#if FULL_DEBUG
				var attributes = memberAttributes.Select(attr => attr.ToString()).ToImmutableEquatableArray();
#endif

				bool isNotNull;
				if (type.IsValueType())
				{ 
					// only Nullable<T> is nullable
					isNotNull = type.NullableOfType == null;
				}
				else
				{
					// look for nullability annotations
					//TODO: should we check if nullability annotations are enabled for ths type/assembly?
					isNotNull = type.Nullability == NullableAnnotation.NotAnnotated;
				}

				// an "ignore this member" signal combined with an "include this member" signal is an application bug:
				// [JsonIgnore] still wins (both paths resolve it the same way), but silently letting it win hides a real defect,
				// so say so with an exception (the reflection path has no build step and cannot warn; this diagnostic is its only surface)
				{
					string? includeSignal = null;
					bool hasUnconditionalJsonIgnore = false;
					bool hasIgnoreDataMember = false;
					foreach (var attribute in memberAttributes)
					{
						switch (attribute.AttributeClass?.ToDisplayString())
						{
							case JsonIgnoreAttributeFullName:
							{ // only the exclusion form contradicts an include signal; a Condition of Never/WhenWritingNull/WhenWritingDefault is a serialization rule, not an exclusion
								int condition = 1;
								foreach (var kv in attribute.NamedArguments)
								{
									if (kv.Key == "Condition" && kv.Value.Value is int n) condition = n;
								}
								hasUnconditionalJsonIgnore |= condition == 1;
								break;
							}
							case IgnoreDataMemberAttributeFullName: hasIgnoreDataMember = true; break;
							case DataMemberAttributeFullName: includeSignal ??= "DataMember"; break;
							case JsonIncludeAttributeFullName: includeSignal ??= "JsonInclude"; break;
							case KnownTypeSymbols.JsonPropertyAttributeFullName: includeSignal ??= "JsonProperty"; break;
							default:
							{
								// a [JsonIgnore] spelled by another library (e.g. Newtonsoft) has no Condition property;
								// the reflection path matches it by name, so the conflict check must too
								if (attribute.AttributeClass?.Name == "JsonIgnoreAttribute") hasUnconditionalJsonIgnore = true;
								break;
							}
						}
					}
					if (hasUnconditionalJsonIgnore && includeSignal != null)
					{
						// an error, not a warning: a mid-port project carries thousands of interim warnings, and a
						// warning drowns where an error gets read. The dual-output DTO is not supported, so the
						// message leads with the split and never suggests a Condition (a Condition would flip the
						// member to included-with-a-write-rule and ship it onto the second format for the first time).
						// The reflection path rejects the same conflict when it builds the type's contract.
						ReportDiagnostic(
							new(
								"CJSON0008",
								"A member mixes an unconditional [JsonIgnore] with an attribute that includes it",
								"The member '{0}' carries an unconditional [JsonIgnore] next to [{1}]. In a DCJS-era two-serializer setup this pair put the member on one format and kept it off the other; that dual-output pattern is not supported here, because one type cannot serve two format contracts at once: split the type into one DTO per serializer, each with a single coherent set of attributes. If one of the two attributes is simply a mistake, remove it.",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Error,
								isEnabledByDefault: true
							),
							member.Locations.Length > 0 ? member.Locations[0] : null,
							member.ToDisplayString(), includeSignal);
					}
					else if (hasIgnoreDataMember && includeSignal != null)
					{
						ReportDiagnostic(
							new(
								"CJSON0008",
								"A member mixes [IgnoreDataMember] with an attribute that includes it",
								"The member '{0}' carries both [IgnoreDataMember] and [{1}]: the two contradict each other. The ignore signal wins (the member is excluded), but this is almost certainly a bug: keep only one of the two attributes.",
								"SnowBank.Serialization.Json.CodeGen",
								DiagnosticSeverity.Warning,
								isEnabledByDefault: true
							),
							member.Locations.Length > 0 ? member.Locations[0] : null,
							member.ToDisplayString(), includeSignal);
					}
				}

				// parameters that can be modified via attributes or keywords on the member
				string? name = null;
				string? dataMemberName = null;
				bool dataMemberIsRequired = false;
				int? dataMemberOrder = null;
				bool emitDefaultValue = true;
				bool hasXmlProperty = false;
				string? xmlRawName = null;
				bool xmlAttributeSpelled = false;
				bool xmlAttributeValue = false;
				string? xmlItemName = null;
				string? xmlDictionaryFormat = null;
				string? nativePropertyName = null;
				string? stjPropertyName = null;
				string? newtonsoftPropertyName = null;
				bool isKey = false;
				string? ignoreCondition = null;
				string? enumFormat = null;
				string? numberFormat = null;
				string? customConverterType = null;
				string? customConverterArgs = null;
				bool customConverterHasPacker = true;
				bool customConverterHasDeserializer = true;
				bool customConverterIsNullableForm = false;
				// the converter's symbol, kept next to its name so that a second format can probe its own facet on it (the XML one, below)
				INamedTypeSymbol? customConverterSymbol = null;
				string? nativeConverterType = null;
				bool nativeConverterHasPacker = true;
				bool nativeConverterHasDeserializer = true;
				bool nativeConverterIsNullableForm = false;
				INamedTypeSymbol? nativeConverterSymbol = null;

				TypedConstant? declaredDefault = null;

				foreach (var attribute in memberAttributes)
				{
					var attributeType = attribute.AttributeClass;
					if (attributeType is null) continue;

					// a [JsonIgnore] from another library (e.g. Newtonsoft) excludes the member: the reflection path
					// matches [JsonIgnore] by name (any namespace), so the generated converter must too. The
					// System.Text.Json spelling keeps its own case below (it may carry a Condition); every other
					// spelling has no Condition property and so is an unconditional exclusion.
					if (attributeType.Name == "JsonIgnoreAttribute" && attributeType.ToDisplayString() != JsonIgnoreAttributeFullName)
					{
						return default; // excluded from both serialization and deserialization
					}

					switch (attributeType.ToDisplayString())
					{
						case IgnoreDataMemberAttributeFullName:
						{ // [IgnoreDataMember]: the DataContract opt-out; the generator treats it like an unconditional [JsonIgnore]
							return default;
						}
						case JsonIgnoreAttributeFullName:
						{ // [JsonIgnore] or [JsonIgnore(Condition = ...)]
							// JsonIgnoreCondition values: 0 = Never, 1 = Always, 2 = WhenWritingDefault, 3 = WhenWritingNull
							// (the attribute's Condition property defaults to Always when not specified)
							int condition = 1;
							foreach (var kv in attribute.NamedArguments)
							{
								if (kv.Key == "Condition" && kv.Value.Value is int n)
								{
									condition = n;
								}
							}
							switch (condition)
							{
								case 0: ignoreCondition = "Never"; break;
								case 2: ignoreCondition = "WhenWritingDefault"; break;
								case 3: ignoreCondition = "WhenWritingNull"; break;
								default: return default; // Always: excluded from both serialization and deserialization
							}
							break;
						}
						case KnownTypeSymbols.JsonPropertyAttributeFullName:
						{ // [JsonProperty("fooBar", ...)] or [JsonProperty(PropertyName = "fooBar", ...)]
							if (attribute.ConstructorArguments.Length > 0)
							{
								name = nativePropertyName = (string) attribute.ConstructorArguments[0].Value!;
							}

							foreach(var kv in attribute.NamedArguments)
							{
								if (kv.Key == "PropertyName" && kv.Value.Value is string propertyName)
								{ // PropertyName is a settable property, so both spellings fill the same slot; the reflection
									// path reads that property whichever way it was filled, and this path must agree
									name = nativePropertyName = propertyName;
								}
								else if (kv.Key == "DefaultValue" && !kv.Value.IsNull)
								{
									declaredDefault = kv.Value;
								}
								else if (kv.Key == "EnumFormat" && kv.Value.Value is int ef)
								{ // JsonEnumFormat: 0 = Inherits, 1 = Number, 2 = String
									enumFormat = ef switch { 1 => "Number", 2 => "String", _ => null };
								}
								else if (kv.Key == "NumberFormat" && kv.Value.Value is int nf)
								{ // JsonNumberFormat: 0 = Inherits, 1 = Number, 2 = String; only String changes the output
									numberFormat = nf == 2 ? "String" : null;
								}
							}
							//TODO: check if a default value was provided!
							break;
						}
						case JsonPropertyNameAttributeFullName:
						{ // [JsonPropertyName("fooBar")]
							if (attribute.ConstructorArguments.Length > 0)
							{
								name = (string) attribute.ConstructorArguments[0].Value!;
								stjPropertyName = name;
							}
							break;
						}
						case DataMemberAttributeFullName:
						{ // [DataMember(Name = "fooBar", IsRequired = true, Order = 3, EmitDefaultValue = false)]
							// Order= and EmitDefaultValue= are read for the XML format, which honours both; the JSON side
							// keeps ignoring them, exactly as the reflection path does.
							foreach (var kv in attribute.NamedArguments)
							{
								if (kv.Key == "Name" && kv.Value.Value is string dmName)
								{
									dataMemberName = dmName;
								}
								else if (kv.Key == "IsRequired" && kv.Value.Value is bool dmRequired)
								{
									dataMemberIsRequired = dmRequired;
								}
								else if (kv.Key == "Order" && kv.Value.Value is int dmOrder)
								{ // a negative order means "unordered" to DataContractSerializer, and unordered is a different rule from ordered-at-zero
									dataMemberOrder = dmOrder >= 0 ? dmOrder : null;
								}
								else if (kv.Key == "EmitDefaultValue" && kv.Value.Value is bool dmEmitDefault)
								{
									emitDefaultValue = dmEmitDefault;
								}
							}
							break;
						}
						case KnownTypeSymbols.XmlPropertyAttributeFullName:
						{ // [XmlProperty("@id")], [XmlProperty(Name = "tags", ItemName = "tag", Attribute = false, DictionaryFormat = ...)]
							// captured raw here; the '@' sugar, the name validation and the rejections resolve below, once the
							// whole attribute list has been read (and only if the container actually produces XML)
							hasXmlProperty = true;
							if (attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is string xmlCtorName)
							{
								xmlRawName = xmlCtorName;
							}
							foreach (var kv in attribute.NamedArguments)
							{
								switch (kv.Key)
								{
									case "Name":
									{
										if (kv.Value.Value is string xmlNamedName) xmlRawName = xmlNamedName;
										break;
									}
									case "Attribute":
									{
										if (kv.Value.Value is bool xmlAttr)
										{ // remember that it was spelled: 'Attribute = false' next to the '@' sugar is a contradiction, while an absent one is not
											xmlAttributeSpelled = true;
											xmlAttributeValue = xmlAttr;
										}
										break;
									}
									case "ItemName":
									{
										if (kv.Value.Value is string xmlItem) xmlItemName = xmlItem;
										break;
									}
									case "DictionaryFormat":
									{
										xmlDictionaryFormat = GetEnumMemberName(kv.Value);
										break;
									}
								}
							}
							break;
						}
						case NewtonsoftJsonPropertyAttributeFullName:
						{ // Newtonsoft [JsonProperty("fooBar")]: not honoured, only observed for conflict detection
							if (attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is string njName)
							{
								newtonsoftPropertyName = njName;
							}
							foreach (var kv in attribute.NamedArguments)
							{
								if (kv.Key == "PropertyName" && kv.Value.Value is string njName2)
								{
									newtonsoftPropertyName = njName2;
								}
							}
							break;
						}
						case KeyAttributeFullName:
						{
							isKey = true;
							break;
						}
						case JsonConvertWithAttributeFullName:
						{ // the native [JsonConvertWith(typeof(...))]: wins over every other converter signal, and an
							// invalid converter type is a build error (our own attribute has no legacy meaning to preserve)
							if (attribute.ConstructorArguments.Length > 0
								&& attribute.ConstructorArguments[0].Value is INamedTypeSymbol nativeSymbol)
							{
								var facets = GetConverterFacets(nativeSymbol, typeSymbol);
								if (facets.Packer || facets.Deserializer)
								{
									nativeConverterType = nativeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
									nativeConverterSymbol = nativeSymbol;
									nativeConverterHasPacker = facets.Packer;
									nativeConverterHasDeserializer = facets.Deserializer;
									nativeConverterIsNullableForm = facets.NullableForm;
								}
								else
								{
									ReportDiagnostic(
										new(
											"CJSON0010",
											"[JsonConvertWith] names a type that is not a valid CrystalJson converter",
											"The member '{0}' carries [JsonConvertWith(typeof({1}))], but '{1}' implements neither IJsonPacker<T> nor IJsonDeserializer<T> for the member's type.",
											"SnowBank.Serialization.Json.CodeGen",
											DiagnosticSeverity.Error,
											isEnabledByDefault: true
										),
										member.Locations.Length > 0 ? member.Locations[0] : null,
										member.ToDisplayString(), nativeSymbol.Name);
								}
							}
							break;
						}
						case JsonConverterAttributeFullName:
						case NewtonsoftJsonConverterAttributeFullName:
						{ // [JsonConverter(typeof(...))], either spelling
							// honored for whichever facet(s) the named type implements for the member's type;
							// a type with neither facet (e.g. a real STJ or Newtonsoft converter) is ignored, same as the reflection path
							if (attribute.ConstructorArguments.Length > 0
								&& attribute.ConstructorArguments[0].Value is INamedTypeSymbol converterSymbol)
							{
								var facets = GetConverterFacets(converterSymbol, typeSymbol);
								if (facets.Packer || facets.Deserializer)
								{
									customConverterType = converterSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
									customConverterSymbol = converterSymbol;
									customConverterArgs = "";
									customConverterHasPacker = facets.Packer;
									customConverterHasDeserializer = facets.Deserializer;
									customConverterIsNullableForm = facets.NullableForm;
								}
							}
							break;
						}
						case JsonBooleanLiteralsAttributeFullName:
						{ // [JsonBooleanLiterals("0", "1")] or [JsonBooleanLiterals(0, 1)], with optional StrictLiterals
							if (GetUnderlyingValueType(typeSymbol) is not { SpecialType: SpecialType.System_Boolean })
							{
								ReportDiagnostic(
									new(
										"CJSON0009",
										"[JsonBooleanLiterals] can only be applied to boolean members",
										"The member '{0}' carries [JsonBooleanLiterals] but is not of type bool or bool?: the attribute is ignored.",
										"SnowBank.Serialization.Json.CodeGen",
										DiagnosticSeverity.Error,
										isEnabledByDefault: true
									),
									member.Locations.Length > 0 ? member.Locations[0] : null,
									member.ToDisplayString());
								break;
							}
							if (attribute.ConstructorArguments.Length == 2)
							{
								// the arguments are declared as `object`, so the compiler no longer type-checks them at the
								// callsite. Without this the change would be a net safety regression for generated
								// containers, which used to get a compile error for a bad literal type.
								if (!ValidateBooleanLiteral(member, attribute.ConstructorArguments[0], "whenFalse")
								 || !ValidateBooleanLiteral(member, attribute.ConstructorArguments[1], "whenTrue"))
								{
									break;
								}

								bool strict = false;
								foreach (var kv in attribute.NamedArguments)
								{
									if (kv.Key == "StrictLiterals" && kv.Value.Value is bool b) strict = b;
								}

								if (strict && attribute.ConstructorArguments[0].IsNull)
								{ // both arguments are known at compile time, so the contradiction can be pointed out where it is written
									ReportDiagnostic(
										new(
											"CJSON0018",
											"StrictLiterals has nothing to enforce when there is no false literal",
											"The member '{0}' combines StrictLiterals with a null false literal. Strict mode rejects genuine JSON true/false in favour of the configured literals, but with no false literal there is nothing on the false side to enforce: absence is what carries false. Remove StrictLiterals, or give the member a real false literal.",
											"SnowBank.Serialization.Json.CodeGen",
											DiagnosticSeverity.Warning,
											isEnabledByDefault: true
										),
										member.Locations.Length > 0 ? member.Locations[0] : null,
										member.ToDisplayString());
								}

								customConverterType = "global::SnowBank.Data.Json.JsonBooleanLiteralsConverter";
								customConverterArgs = $"{attribute.ConstructorArguments[0].ToCSharpString()}, {attribute.ConstructorArguments[1].ToCSharpString()}{(strict ? ", strictLiterals: true" : "")}";

								if (attribute.ConstructorArguments[0].IsNull)
								{ // "do not emit for false" is the same rule as [JsonIgnore(Condition = WhenWritingDefault)], resolved here so the writer side needs no special case
									ignoreCondition ??= "WhenWritingDefault";
								}
							}
							break;
						}
						//TODO: any other argument for setting a default value?
					}
				}

				if (dataContractMember)
				{
					// one member giving different format names to different serializers is two contracts on one type
					// (ex: [DataMember(Name="code")] for the legacy format plus [JsonProperty("ACTIF")] for another
					// consumer): report a build error instead of silently picking one; the fix is to split the DTO.
					// A bare [DataMember] names the member after itself, and that implied name counts: a [JsonProperty]
					// next to it used to win the whole resolution silently, and the JSON name reached the XML document.
					string contractName = dataMemberName ?? memberName;
					string contractSpelling = dataMemberName is not null ? $"[DataMember(Name=\"{dataMemberName}\")]" : "[DataMember], which names it after the member";
					foreach (var (foreignName, foreignFamily) in new[] { (nativePropertyName, "JsonProperty"), (stjPropertyName, "JsonPropertyName"), (newtonsoftPropertyName, "Newtonsoft.Json.JsonProperty") })
					{
						if (foreignName is not null && foreignName != contractName)
						{
							ReportDiagnostic(
								new(
									"CJSON0011",
									"A member declares two different format names for two different serializers",
									"The member '{0}' declares two different format names: the data contract names it '{1}' ({2}), and [{3}(\"{4}\")] names it '{4}'. One type cannot serve two format contracts at once: split it into one DTO per serializer, each carrying a single naming attribute.",
									"SnowBank.Serialization.Json.CodeGen",
									DiagnosticSeverity.Error,
									isEnabledByDefault: true
								),
								member.Locations.Length > 0 ? member.Locations[0] : null,
								member.ToDisplayString(), contractName, contractSpelling, foreignFamily, foreignName);
							break; // one member, one error: the remedy is the same whichever attribute is named second
						}
					}
				}

				// several JSON naming attributes on one member with different names is a dual-output DTO: reject it
				// the same way the reflection path does. When they agree the precedence is CrystalJson [JsonProperty]
				// > STJ [JsonPropertyName] > Newtonsoft [JsonProperty]; a disagreement is the defect, and the fix is
				// to split the type into one DTO per serializer.
				{
					string? namingReference = null;
					string? namingReferenceFamily = null;
					foreach (var (jsonName, family) in new[] { (nativePropertyName, "JsonProperty"), (stjPropertyName, "JsonPropertyName"), (newtonsoftPropertyName, "Newtonsoft.Json.JsonProperty") })
					{
						if (jsonName is null) continue;
						if (namingReference is null)
						{
							namingReference = jsonName;
							namingReferenceFamily = family;
						}
						else if (jsonName != namingReference)
						{
							ReportDiagnostic(
								new(
									"CJSON0011",
									"A member declares two different format names for two different serializers",
									"The member '{0}' declares two different format names: [{1}(\"{2}\")] and [{3}(\"{4}\")]. One type cannot serve two format contracts at once: split it into one DTO per serializer, each carrying a single naming attribute.",
									"SnowBank.Serialization.Json.CodeGen",
									DiagnosticSeverity.Error,
									isEnabledByDefault: true
								),
								member.Locations.Length > 0 ? member.Locations[0] : null,
								member.ToDisplayString(), namingReferenceFamily, namingReference, family, jsonName);
							break;
						}
					}
				}

				if (nativeConverterType != null)
				{ // the native attribute wins over [JsonBooleanLiterals] and the foreign [JsonConverter] spellings
					customConverterType = nativeConverterType;
					customConverterSymbol = nativeConverterSymbol;
					customConverterArgs = "";
					customConverterHasPacker = nativeConverterHasPacker;
					customConverterHasDeserializer = nativeConverterHasDeserializer;
					customConverterIsNullableForm = nativeConverterIsNullableForm;
				}

				string defaultLiteral = GetDefaultLiteral(type);
				bool hasNonZeroDefault = false;
				bool isDefaultZeroOfType = false;
				if (declaredDefault is { Kind: not TypedConstantKind.Error } declared)
				{ // "DefaultValue = 7" is an int, whatever the type of the member
					string? converted = null;
					bool isTruncated = false;
					if (customConverterType is null || customConverterHasDeserializer)
					{
						converted = ConvertDefaultValue(declared, typeSymbol, customConverterType is null ? null : $"((global::SnowBank.Data.Json.IJsonDeserializer<{GetTypeName(customConverterIsNullableForm ? typeSymbol : GetUnderlyingValueType(typeSymbol))}>) new {customConverterType}({customConverterArgs}))", ref isTruncated);
					}
					if (converted is not null)
					{
						if (isTruncated) ReportTruncatedDefaultValue(member, typeSymbol, declared);
						defaultLiteral = converted;
						hasNonZeroDefault = true;
						isDefaultZeroOfType = ReferenceEquals(GetUnderlyingValueType(typeSymbol), typeSymbol) && IsZeroValue(declared);
					}
					else
					{
						ReportInvalidDefaultValue(member, typeSymbol, declared);
					}
				}

				// reported here, past every exclusion above: an ignored member never reaches this point, and the
				// converter that would answer for the member's form is resolved
				MaybeReportUntaggedAbstractMember(member, type, typeSymbol, customConverterType);

				if (dataContractMember && dataMemberName is not null)
				{ // on a [DataContract] type the DataMember rename wins, as it does on the reflection path (attr.Name ?? name)
					name = dataMemberName;
				}

				if (string.IsNullOrEmpty(name))
				{ // no native [JsonProperty] / STJ [JsonPropertyName] / [DataMember] name: honor a Newtonsoft [JsonProperty]
					// name if one is present, matching the reflection resolver, which uses it as the same fallback
					name = newtonsoftPropertyName;
				}

				if (string.IsNullOrEmpty(name))
				{
					name = FormatName(memberName, namingPolicy);
				}

				string? xmlName = null;
				bool xmlIsAttribute = false;
				bool customConverterHasXmlSerializer = false;
				bool customConverterXmlFacetDeclaredForNullable = false;
				if (xmlProfile is null)
				{ // the container produces no XML: the whole member-level vocabulary is inert, diagnostics included
					xmlItemName = null;
					xmlDictionaryFormat = null;
				}
				else
				{
					bool xmlRejected = false;
					if (hasXmlProperty)
					{
						(xmlName, xmlIsAttribute, xmlItemName, xmlDictionaryFormat) = ResolveXmlMember(member, type, xmlProfile, xmlRawName, xmlAttributeSpelled, xmlAttributeValue, xmlItemName, xmlDictionaryFormat, out xmlRejected);
					}

					// structural, so it applies to every member of the General format, annotated or not; skipped for a member
					// whose settings were already rejected, so that one member never collects two stacked errors
					if (!xmlRejected && xmlProfile == XmlProfileGeneral)
					{
						ReportBareNestedCollection(member, type);
						ReportUnprojectableDictionaryValue(member, type, xmlDictionaryFormat);
					}

					if (!xmlRejected && xmlProfile == XmlProfileDataContract)
					{ // structural, and compat-only: the general format never reads [CollectionDataContract] in the first place
						ReportUnsupportedCollectionDataContract(member, typeSymbol);

						if (hasDataContract && isReadOnly && !isField && !serializeOnly)
						{ // the no-set-method check DCS applies is property-only: a readonly field is a different, valid shape.
						  // A serialize-only member (a referenced-assembly [DataMember] whose setter the default import hid) is
						  // kept for the write side instead, so it is not rejected here.
							ReportReadOnlyDataMemberProperty(member);
						}
					}

					if (customConverterType is not null)
					{ // the converter took the member's format form over; on an XML container it has to answer for both formats
						(customConverterHasXmlSerializer, customConverterXmlFacetDeclaredForNullable) = GetXmlConverterFacet(customConverterSymbol, typeSymbol);
						if (xmlIsAttribute)
						{ // no converter can answer for an attribute, facet or not: reported instead of the missing-facet rule,
						  // because one member gets one error, and fixing the facet would not make this shape work
							ReportConvertedAttributeMember(member, customConverterType);
						}
						else if (!customConverterHasXmlSerializer)
						{
							ReportMissingXmlConverterFacet(member, type, customConverterType);
						}
					}
				}

				return (
					new()
					{
						Type = type,
						Name = name!,
						MemberName = memberName,
						DataMemberName = dataContractMember ? dataMemberName : null,
						CrystalXmlName = xmlName,
						XmlIsAttribute = xmlIsAttribute,
						XmlItemName = xmlItemName,
						CrystalXmlDictionaryFormat = xmlDictionaryFormat,
						DeclaringDataContractNamespace = GetDataContractInfo(member.ContainingType).Namespace,
						DeclaringTypeNameSpace = member.ContainingType.ContainingNamespace is { IsGlobalNamespace: false } declaringNs ? declaringNs.ToDisplayString() : "",
						DataMemberOrder = dataMemberOrder,
						EmitDefaultValue = emitDefaultValue,
#if FULL_DEBUG
						Attributes = attributes,
#endif
						IsField = isField,
						IsReadOnly = isReadOnly,
						FillCollectionType = isReadOnly && !serializeOnly && !isNonPublic && !hasNonPublicGetter && member is IPropertySymbol { IsStatic: false } ? GetFillCollectionType(typeSymbol) : null,
						SerializeOnly = serializeOnly,
						IsInitOnly = isInitOnly,
						IsRequired = isRequired,
						IsRequiredPresence = dataContractMember && dataMemberIsRequired,
						IsNotNull = isNotNull,
						IsKey = isKey,
						HasNonZeroDefault = hasNonZeroDefault,
						IsDefaultZeroOfType = isDefaultZeroOfType,
						DefaultLiteral = defaultLiteral,
						IgnoreCondition = ignoreCondition,
						EnumFormat = enumFormat,
						NumberFormat = numberFormat,
						CustomConverterType = customConverterType,
						CustomConverterArgs = customConverterArgs,
						CustomConverterHasPacker = customConverterHasPacker,
						CustomConverterHasDeserializer = customConverterHasDeserializer,
						CustomConverterIsNullableForm = customConverterIsNullableForm,
						CustomConverterHasXmlSerializer = customConverterHasXmlSerializer,
						CustomConverterXmlFacetDeclaredForNullable = customConverterXmlFacetDeclaredForNullable,
						IsNonPublic = isNonPublic,
						HasNonPublicGetter = hasNonPublicGetter,
						HasNonPublicSetter = hasNonPublicSetter,
					},
					typeSymbol
				);
			}

			private static string GetDefaultLiteral(TypeMetadata type) => type.SpecialType switch
			{
				SpecialType.System_Boolean => "false",
				SpecialType.System_Char => "'\0'",
				SpecialType.System_SByte => "default(sbyte)",
				SpecialType.System_Byte => "default(byte)",
				SpecialType.System_Int16 => "default(short)",
				SpecialType.System_UInt16 => "default(ushort)",
				SpecialType.System_Int32 => "0",
				SpecialType.System_UInt32 => "0U",
				SpecialType.System_Int64 => "0L",
				SpecialType.System_UInt64 => "0UL",
				SpecialType.System_Decimal => "0m",
				SpecialType.System_Single => "0f",
				SpecialType.System_Double => "0d",
				SpecialType.System_String => "null",
				SpecialType.System_IntPtr => "global::System.IntPtr.Zero",
				SpecialType.System_UIntPtr => "global::System.UIntPtr.Zero",
				SpecialType.System_DateTime => "global::System.DateTime.MinValue",
				SpecialType.System_Enum => "0",
				_ => !type.IsValueType() || type.IsNullableOfT() ? "null" : "default"
			};

			/// <summary>Tests if the values of a type are also instances of another type</summary>
			private bool IsInstanceOf(ITypeSymbol type, ITypeSymbol other)
				=> this.KnownSymbols.Compilation.ClassifyCommonConversion(type, other) is { IsImplicit: true, IsUserDefined: false, IsNumeric: false, IsNullable: false };

			/// <summary>Tests if the case of a union has its own read method or converter</summary>
			/// <remarks>The runtime serializer uses the same rules: both must select the same case.</remarks>
			private static bool ReadsItself(ITypeSymbol type)
			{
				if (type.AllInterfaces.Any(static i => i.ToDisplayString() == KnownTypeSymbols.IUnionInterfaceFullName || (i.Name == "IJsonDeserializable" && i.ContainingNamespace.ToDisplayString() == KnownTypeSymbols.CrystalJsonNamespace)))
				{
					return true;
				}
				if (type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownTypeSymbols.UnionAttributeFullName))
				{
					return true;
				}
				if (type.GetMembers("JsonUnpack").Concat(type.GetMembers("JsonDeserialize")).Any(static m => m is IMethodSymbol { IsStatic: true }))
				{
					return true;
				}
				if (type is INamedTypeSymbol named && named.InstanceConstructors.Any(IsJsonConstructor))
				{
					return true;
				}

				for (var current = type; current is not null; current = current.BaseType)
				{
					foreach (var attribute in current.GetAttributes())
					{
						if (attribute.AttributeClass?.ToDisplayString() is JsonConvertWithAttributeFullName or JsonConverterAttributeFullName or NewtonsoftJsonConverterAttributeFullName
							&& attribute.ConstructorArguments.Length > 0
							&& attribute.ConstructorArguments[0].Value is INamedTypeSymbol converter
							&& GetConverterFacets(converter, type) is { Packer: true } or { Deserializer: true })
						{ // the converters of the other serializers are ignored
							return true;
						}
					}
				}
				return false;

				static bool IsJsonConstructor(IMethodSymbol constructor)
					=> constructor.Parameters.Length is 1 or 2
					&& constructor.Parameters[0].Type.ToDisplayString() is KnownTypeSymbols.JsonValueFullName or KnownTypeSymbols.JsonObjectFullName or KnownTypeSymbols.JsonArrayFullName
					&& (constructor.Parameters.Length == 1 || constructor.Parameters[1].Type.ToDisplayString() == KnownTypeSymbols.ICrystalJsonTypeResolverFullName);
			}

			/// <summary>Tests if the case of a union can have a type discriminator: only a class or an interface can have <c>[JsonDerivedType]</c></summary>
			private static bool CanHaveDiscriminator(ITypeSymbol type)
			{
				if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Interface }) return false;
				string ns = type.ContainingNamespace?.ToDisplayString() ?? "";
				if (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)) return false;
				for (var current = type; current is not null; current = current.BaseType)
				{
					if (current.ToDisplayString() == KnownTypeSymbols.JsonValueFullName) return false;
				}
				return true;
			}

			/// <summary>Unwraps <c>Nullable&lt;T&gt;</c>: returns <c>T</c> for a <c>T?</c> member, the type itself otherwise</summary>
			private static ITypeSymbol GetUnderlyingValueType(ITypeSymbol type)
			{
				return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } named
					? named.TypeArguments[0]
					: type;
			}

			/// <summary>Returns which of <c>IJsonPacker&lt;T&gt;</c> / <c>IJsonDeserializer&lt;T&gt;</c> a converter type implements for the member's type: the exact form first (a converter declared for <c>T?</c> takes responsibility for the nullable case itself), then the nullable-unwrapped lift - the same probe order as the reflection bridge</summary>
			/// <remarks>Recognition is per facet: a converter for a type that is only ever written (or only ever read) may implement a single facet. <c>NullableForm</c> is <see langword="true"/> when the exact probe matched on a <c>Nullable&lt;T&gt;</c> member, which changes which unpack helper the emitter calls.</remarks>
			private static (bool Packer, bool Deserializer, bool NullableForm) GetConverterFacets(INamedTypeSymbol converterType, ITypeSymbol memberType)
			{
				var underlying = GetUnderlyingValueType(memberType);
				if (!ReferenceEquals(underlying, memberType))
				{ // Nullable<T> member: probe the exact T? form first, with precedence over the lift
					var exact = GetConverterFacetsFor(converterType, memberType);
					if (exact.Packer || exact.Deserializer)
					{
						return (exact.Packer, exact.Deserializer, NullableForm: true);
					}
				}
				var lifted = GetConverterFacetsFor(converterType, underlying);
				return (lifted.Packer, lifted.Deserializer, NullableForm: false);
			}

			private static (bool Packer, bool Deserializer) GetConverterFacetsFor(INamedTypeSymbol converterType, ITypeSymbol valueType)
			{
				bool packer = false, deserializer = false;
				foreach (var iface in converterType.AllInterfaces)
				{
					if (iface.TypeArguments.Length != 1 || !SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], valueType)) continue;
					if (iface.ContainingNamespace?.ToDisplayString() != "SnowBank.Data.Json") continue;
					switch (iface.Name)
					{
						case "IJsonPacker": packer = true; break;
						case "IJsonDeserializer": deserializer = true; break;
					}
					if (packer && deserializer) break;
				}
				return (packer, deserializer);
			}

			private static INamedTypeSymbol[] GetTypeHierarchy(ITypeSymbol type)
			{
				if (type is not INamedTypeSymbol namedType)
				{
					return [ ];
				}

				if (type.TypeKind != TypeKind.Interface)
				{
					var list = new List<INamedTypeSymbol>();
					for (INamedTypeSymbol? current = namedType; current != null; current = current.BaseType)
					{
						list.Add(current);
					}
					list.Reverse();
					return list.ToArray();
				}
				else
				{
					return [ namedType ];
				}
			}
		}

	}

}
