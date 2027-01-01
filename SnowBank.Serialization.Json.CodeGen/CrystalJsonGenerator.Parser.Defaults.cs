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

namespace SnowBank.Serialization.Json.CodeGen
{
	using System;
	using System.Collections.Generic;
	using System.Globalization;
	using System.Linq;
	using Microsoft.CodeAnalysis;
	using Microsoft.CodeAnalysis.CSharp;

	public partial class CrystalJsonSourceGenerator
	{

		/// <summary>Conversion of the default value that is declared on a member into an expression of the type of the member</summary>
		/// <remarks>The rules are the ones of the runtime serializer: a number, a character or a value of a type with a conversion operator is converted with a cast, and any other value is converted as if it was read from a document.</remarks>
		internal sealed partial class Parser
		{

			private const string JsonNamespace = "global::SnowBank.Data.Json.";

			/// <summary>Reports <c>CJSON0032</c> on a member whose declared default value cannot be converted into its type</summary>
			private void ReportInvalidDefaultValue(ISymbol member, ITypeSymbol type, TypedConstant declared)
			{
				ReportDiagnostic(
					new(
						"CJSON0032",
						"The declared default value cannot be converted into the type of the member",
						"The default value {1} declared on the member '{0}' cannot be converted into the type '{2}'. Use a value of this type, or a string or number that this type can be read from.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Error,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					[ member.ToDisplayString(), declared.ToCSharpString(), type.ToDisplayString() ]
				);
			}

			/// <summary>Reports <c>CJSON0033</c> on a member whose declared default value loses its fraction</summary>
			private void ReportTruncatedDefaultValue(ISymbol member, ITypeSymbol type, TypedConstant declared)
			{
				ReportDiagnostic(
					new(
						"CJSON0033",
						"The declared default value loses its fraction",
						"The default value {1} declared on the member '{0}' loses its fraction when it is converted into the type '{2}'. Use a whole number.",
						"SnowBank.Serialization.Json.CodeGen",
						DiagnosticSeverity.Warning,
						isEnabledByDefault: true
					),
					member.Locations.Length > 0 ? member.Locations[0] : null,
					[ member.ToDisplayString(), declared.ToCSharpString(), type.ToDisplayString() ]
				);
			}

			/// <summary>Converts a declared default value into an expression of the type of the member</summary>
			/// <param name="declared">Value declared by the attribute</param>
			/// <param name="memberType">Type of the member</param>
			/// <param name="converterExpr">Expression that creates the converter of the member, if it has one that can read</param>
			/// <param name="isTruncated">Set to <see langword="true"/> if a number has lost its fraction</param>
			/// <returns>C# expression, or <see langword="null"/> if the value cannot be converted</returns>
			private static string? ConvertDefaultValue(TypedConstant declared, ITypeSymbol memberType, string? converterExpr, ref bool isTruncated)
			{
				var target = GetUnderlyingValueType(memberType);
				var source = declared.Type;
				if (source is null) return null;

				if (declared.IsNull)
				{ // only possible for an item of an array
					return !memberType.IsValueType ? "null!" : !ReferenceEquals(target, memberType) ? "null" : null;
				}

				if (SymbolEqualityComparer.Default.Equals(source, target) || target.SpecialType == SpecialType.System_Object || (declared.Kind != TypedConstantKind.Array && IsAssignableTo(source, target)))
				{
					return GetConstantExpr(declared);
				}

				var number = GetNumberType(target);
				if (number is not null && declared.Kind is TypedConstantKind.Primitive or TypedConstantKind.Enum && declared.Value is not (string or bool or null))
				{
					return ConvertNumber(declared.Value!, number, ref isTruncated) is { } converted ? GetNumberExpr(converted, target) : null;
				}

				if (GetConversionOperatorSource(declared, target) is { } operand)
				{
					if (GetNumberType(operand) is { } operandType && operand.TypeKind != TypeKind.Enum && ConvertNumber(declared.Value!, operandType, ref isTruncated) is null) return null;
					return $"({GetTypeName(target)}) ({GetTypeName(operand)}) ({GetConstantExpr(declared)})";
				}

				if (converterExpr is not null)
				{
					return $"{converterExpr}.Unpack({GetJsonExpr(declared)}, null)";
				}

				string readExpr = $"{JsonNamespace}JsonValueExtensions.Required<{GetTypeName(target)}>({GetJsonExpr(declared)})";

				if (declared.Kind == TypedConstantKind.Array)
				{
					return ConvertDefaultArray(declared, target, readExpr, ref isTruncated);
				}
				if (declared.Kind == TypedConstantKind.Type)
				{
					return target.SpecialType == SpecialType.System_String || IsJsonValueType(target) ? readExpr : null;
				}

				string? text = declared.Kind == TypedConstantKind.Enum ? "?" : declared.Value switch { string s => s, char c => c.ToString(), _ => null };
				if (text is { Length: 0 })
				{ // an empty string is read as the default of most types
					return readExpr;
				}

				if (number is not null)
				{
					if (text is null) return target.TypeKind != TypeKind.Enum ? GetNumberExpr(ConvertNumber((bool) declared.Value! ? 1 : 0, number, ref isTruncated)!, target) : null;
					return target.TypeKind == TypeKind.Enum ? ParseEnum(text, (INamedTypeSymbol) target, number) : ParseNumber(text, number) is { } parsed ? GetNumberExpr(parsed, target) : null;
				}

				switch (target.SpecialType)
				{
					case SpecialType.System_String:
					{
						return declared.Value switch
						{
							char c => CSharpCodeBuilder.Constant(c.ToString()),
							bool b => b ? "\"true\"" : "\"false\"",
							int n when declared.Kind == TypedConstantKind.Primitive => CSharpCodeBuilder.Constant(n.ToString(CultureInfo.InvariantCulture)),
							_ => readExpr,
						};
					}
					case SpecialType.System_Boolean:
					{
						if (declared.Kind == TypedConstantKind.Enum) return null;
						if (text is null) return Convert.ToDouble(declared.Value, CultureInfo.InvariantCulture) != 0 ? "true" : "false";
						return bool.TryParse(text, out bool flag) ? (flag ? "true" : "false") : null;
					}
					case SpecialType.System_Char:
					{
						return declared.Kind == TypedConstantKind.Primitive && text is not null ? CSharpCodeBuilder.Constant(text[0]) : readExpr;
					}
					case SpecialType.System_DateTime:
					{
						return text is null ? (declared.Value is bool ? null : readExpr) : ConvertDateTime(text, readExpr);
					}
				}

				switch (target.ContainingNamespace?.ToDisplayString(), target.Name)
				{
					case ("System", "Guid"):
					{
						return text is not null && Guid.TryParse(text, out var guid) ? $"new global::System.Guid(\"{guid:D}\")" : null;
					}
					case ("SnowBank.Data", "Uuid128") or ("System", "Uuid128"):
					{
						return text is not null && Guid.TryParse(text, out _) ? readExpr : null;
					}
					case ("System", "TimeSpan"):
					{
						return ConvertTimeSpan(declared.Value, text) is { } duration ? $"new global::System.TimeSpan({duration.Ticks.ToString(CultureInfo.InvariantCulture)}L)" : null;
					}
					case ("System", "DateTimeOffset") or ("System", "DateOnly"):
					{
						return text is null ? (declared.Value is bool ? null : readExpr) : ConvertDateTime(text, readExpr) is not null ? readExpr : null;
					}
					case ("System", "Version"):
					{
						return text is not null && Version.TryParse(text, out _) ? readExpr : null;
					}
					case ("System", "Uri"):
					{
						return text is not null && Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out _) ? readExpr : null;
					}
				}

				if (IsJsonValueType(target))
				{
					return target.Name == "JsonValue" || target.Name == (declared.Value is string or char ? "JsonString" : declared.Kind == TypedConstantKind.Enum ? "JsonString" : declared.Value is bool ? "JsonBoolean" : "JsonNumber") ? readExpr : null;
				}

				if (IsByteArray(target) && text is not null)
				{
					try { _ = Convert.FromBase64String(text); } catch (FormatException) { return null; }
					return readExpr;
				}

				return target is IArrayTypeSymbol { ElementType.SpecialType: not SpecialType.System_Char } || IsSystemCollection(target) || !CanReadScalar(target) ? null : readExpr;
			}

			/// <summary>Tests if a declared default value is the zero value of a character, a <see cref="Guid"/> or a <c>Uuid*</c></summary>
			private static bool IsZeroValue(TypedConstant declared)
				=> declared.Kind == TypedConstantKind.Primitive && declared.Value switch
				{
					char c => c == '\0',
					string s => s == "\0" || (s.IndexOf('0') >= 0 && s.All(static c => c is '0' or '-' or '{' or '}' or '(' or ')')),
					int n => n == 0,
					_ => false,
				};

			/// <summary>Converts an array into an expression that creates a new collection</summary>
			private static string? ConvertDefaultArray(TypedConstant declared, ITypeSymbol target, string readExpr, ref bool isTruncated)
			{
				if (IsJsonValueType(target)) return target.Name is "JsonValue" or "JsonArray" ? readExpr : null;

				ITypeSymbol? itemType = target is IArrayTypeSymbol { Rank: 1 } array ? array.ElementType : null;
				if (itemType is null)
				{
					if (target is not INamedTypeSymbol named || target.SpecialType != SpecialType.None && !IsSystemCollection(target)) return null;
					var interfaces = named.AllInterfaces.Add(named);
					if (interfaces.Any(static i => i.Name is "IDictionary" or "IReadOnlyDictionary" && i.IsGenericType))
					{ // an attribute cannot declare the entries of a dictionary
						return declared.Values.IsEmpty ? readExpr : null;
					}
					itemType = interfaces.FirstOrDefault(static i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];
					if (itemType is null) return CanReadScalar(target) ? readExpr : null;
				}

				var items = new List<string>(declared.Values.Length);
				foreach (var value in declared.Values)
				{
					if (ConvertDefaultValue(value, itemType, null, ref isTruncated) is not { } item) return null;
					items.Add(item);
				}

				string itemName = GetTypeName(itemType);
				string content = items.Count == 0 ? "{ }" : $"{{ {string.Join(", ", items)} }}";
				if (target is IArrayTypeSymbol) return $"new {itemName}[] {content}";
				if (target.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic" && target.Name == "List") return $"new global::System.Collections.Generic.List<{itemName}>() {content}";
				return readExpr;
			}

			/// <summary>Returns the expression of a constant, with its own type</summary>
			private static string GetConstantExpr(TypedConstant value)
			{
				switch (value.Kind)
				{
					case TypedConstantKind.Array:
					{
						return $"new {GetTypeName(value.Type!)} {{ {string.Join(", ", value.Values.Select(static item => item.IsNull ? "null!" : GetConstantExpr(item)))} }}";
					}
					case TypedConstantKind.Type:
					{
						return $"typeof({GetTypeName((ITypeSymbol) value.Value!)})";
					}
				}
				return value.Value switch
				{
					string s => CSharpCodeBuilder.Constant(s),
					bool b => b ? "true" : "false",
					char c => CSharpCodeBuilder.Constant(c),
					{ } number => GetNumberExpr(number, value.Type!),
					null => "null!",
				};
			}

			/// <summary>Returns the expression of the JSON value for a constant</summary>
			private static string GetJsonExpr(TypedConstant value)
			{
				if (value.IsNull) return $"{JsonNamespace}JsonNull.Null";
				if (value.Kind == TypedConstantKind.Array) return $"{JsonNamespace}JsonArray.Create(new {JsonNamespace}JsonValue[] {{ {string.Join(", ", value.Values.Select(static item => GetJsonExpr(item)))} }})";
				if (value.Kind == TypedConstantKind.Primitive)
				{
					switch (value.Value)
					{
						case string s: return $"{JsonNamespace}JsonString.Return({CSharpCodeBuilder.Constant(s)})";
						case char c: return $"{JsonNamespace}JsonString.Return({CSharpCodeBuilder.Constant(c.ToString())})";
						case bool b: return $"{JsonNamespace}JsonBoolean.{(b ? "True" : "False")}";
						default: return $"{JsonNamespace}JsonNumber.Return({GetConstantExpr(value)})";
					}
				}
				return $"{JsonNamespace}JsonValue.FromValue<{(value.Kind == TypedConstantKind.Type ? "global::System.Type" : GetTypeName(value.Type!))}>({GetConstantExpr(value)})";
			}

			/// <summary>Returns the expression of a number, or of an enum value, with its own type</summary>
			private static string GetNumberExpr(object value, ITypeSymbol type)
			{
				string literal = value switch
				{
					double d when double.IsNaN(d) => "double.NaN",
					double d when double.IsInfinity(d) => d > 0 ? "double.PositiveInfinity" : "double.NegativeInfinity",
					double d => d.ToString("R", CultureInfo.InvariantCulture) + "d",
					float f when float.IsNaN(f) => "float.NaN",
					float f when float.IsInfinity(f) => f > 0 ? "float.PositiveInfinity" : "float.NegativeInfinity",
					float f => f.ToString("R", CultureInfo.InvariantCulture) + "f",
					decimal m => m.ToString(CultureInfo.InvariantCulture) + "m",
					long l => l.ToString(CultureInfo.InvariantCulture) + "L",
					ulong u => u.ToString(CultureInfo.InvariantCulture) + "UL",
					uint u => u.ToString(CultureInfo.InvariantCulture) + "U",
					_ => Convert.ToString(value, CultureInfo.InvariantCulture)!,
				};
				return type.TypeKind == TypeKind.Enum || value is byte or sbyte or short or ushort || type.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
					? $"({GetTypeName(type)}) ({literal})"
					: literal;
			}

			/// <summary>Converts a number or a character into another type of number like a C# cast, or returns <see langword="null"/> if the value is not in the range of this type</summary>
			private static object? ConvertNumber(object value, Type type, ref bool isTruncated)
			{
				try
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
						return double.IsInfinity(Convert.ToDouble(number, CultureInfo.InvariantCulture)) && !double.IsInfinity(real) ? null : number;
					}

					// ChangeType(..) rounds to the nearest integer, and a cast removes the fraction
					double whole = Math.Truncate(real);
					var integer = Convert.ChangeType(whole < 0 ? Convert.ToInt64(whole) : (object) Convert.ToUInt64(whole), type, CultureInfo.InvariantCulture);
					isTruncated |= whole != real;
					return integer;
				}
				catch (OverflowException)
				{
					return null;
				}
			}

			/// <summary>Returns the type of the parameter of the conversion operator that converts a declared default value into the type of the member</summary>
			/// <returns><see langword="null"/> if the type does not have a conversion operator for this value</returns>
			private static ITypeSymbol? GetConversionOperatorSource(TypedConstant declared, ITypeSymbol target)
			{
				if (declared.Kind is not (TypedConstantKind.Primitive or TypedConstantKind.Enum) || target.SpecialType != SpecialType.None || IsJsonValueType(target)) return null;

				var source = declared.Type!;
				var candidates = new List<ITypeSymbol>();
				foreach (var name in (string[]) [ WellKnownMemberNames.ImplicitConversionName, WellKnownMemberNames.ExplicitConversionName ])
				{
					foreach (var method in target.GetMembers(name).OfType<IMethodSymbol>())
					{
						if (method.Parameters.Length != 1 || !SymbolEqualityComparer.Default.Equals(method.ReturnType, target)) continue;
						if (SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, source)) return method.Parameters[0].Type;
						candidates.Add(method.Parameters[0].Type);
					}
				}
				if (declared.Kind == TypedConstantKind.Enum) return null;

				// same rules as a C# cast: the smallest type that has all the values of the source, or else the largest type
				var larger = candidates.FindAll(type => IsImplicitNumericConversion(source, type) || IsImplicitConstantConversion(declared.Value!, type));
				var smaller = candidates.FindAll(type => IsImplicitNumericConversion(type, source));
				return larger.Find(type => larger.TrueForAll(other => SymbolEqualityComparer.Default.Equals(type, other) || IsImplicitNumericConversion(type, other)))
					?? smaller.Find(type => smaller.TrueForAll(other => SymbolEqualityComparer.Default.Equals(type, other) || IsImplicitNumericConversion(other, type)));
			}

			/// <summary>Tests if C# converts a constant into a smaller type of integer without a cast</summary>
			private static bool IsImplicitConstantConversion(object value, ITypeSymbol to) => value switch
			{
				int n => to.SpecialType switch
				{
					SpecialType.System_SByte => n is >= sbyte.MinValue and <= sbyte.MaxValue,
					SpecialType.System_Byte => n is >= byte.MinValue and <= byte.MaxValue,
					SpecialType.System_Int16 => n is >= short.MinValue and <= short.MaxValue,
					SpecialType.System_UInt16 => n is >= ushort.MinValue and <= ushort.MaxValue,
					SpecialType.System_UInt32 or SpecialType.System_UInt64 => n >= 0,
					_ => false,
				},
				long n => to.SpecialType is SpecialType.System_UInt64 && n >= 0,
				_ => false,
			};

			/// <summary>Tests if C# converts a type of number, or a character, into another type of number without a cast</summary>
			private static bool IsImplicitNumericConversion(ITypeSymbol from, ITypeSymbol to) => from.SpecialType switch
			{
				SpecialType.System_SByte => to.SpecialType is SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal,
				SpecialType.System_Byte => to.SpecialType is >= SpecialType.System_Int16 and <= SpecialType.System_Double,
				SpecialType.System_Int16 => to.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal,
				SpecialType.System_Char => to.SpecialType is >= SpecialType.System_UInt16 and <= SpecialType.System_Double,
				SpecialType.System_UInt16 => to.SpecialType is >= SpecialType.System_Int32 and <= SpecialType.System_Double,
				SpecialType.System_Int32 => to.SpecialType is SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal,
				SpecialType.System_UInt32 => to.SpecialType is >= SpecialType.System_Int64 and <= SpecialType.System_Double,
				SpecialType.System_Int64 or SpecialType.System_UInt64 => to.SpecialType is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal,
				SpecialType.System_Single => to.SpecialType is SpecialType.System_Double,
				_ => false,
			};

			/// <summary>Reads a number from a string, or returns <see langword="null"/> if it is not a number of this type</summary>
			private static object? ParseNumber(string text, Type type)
			{
				try
				{
					return Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
				}
				catch (Exception e) when (e is OverflowException or FormatException)
				{
					return null;
				}
			}

			/// <summary>Reads an enum value from its name, its custom token, its number, or a list of names</summary>
			private static string? ParseEnum(string text, INamedTypeSymbol type, Type number)
			{
				if (ParseNumber(text.Trim(), number) is { } value) return GetNumberExpr(value, type);

				var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
				foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
				{
					if (field.HasConstantValue) fields[field.Name] = field.ConstantValue!;
				}
				foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
				{
					if (!field.HasConstantValue) continue;
					foreach (var attribute in field.GetAttributes())
					{
						var token = attribute.AttributeClass?.Name switch
						{
							"EnumMemberAttribute" => attribute.NamedArguments.FirstOrDefault(static kv => kv.Key == "Value").Value.Value as string,
							"JsonStringEnumMemberNameAttribute" => attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string : null,
							_ => null,
						};
						if (token is not null) fields[token] = field.ConstantValue!;
					}
				}

				if (fields.TryGetValue(text.Trim(), out var single)) return GetNumberExpr(single, type);

				ulong bits = 0;
				foreach (var part in text.Split(','))
				{
					if (!fields.TryGetValue(part.Trim(), out var flag)) return null;
					bits |= flag is ulong u ? u : unchecked((ulong) Convert.ToInt64(flag, CultureInfo.InvariantCulture));
				}
				return $"({GetTypeName(type)}) ({(number == typeof(ulong) ? GetNumberExpr(bits, type.EnumUnderlyingType!) : GetNumberExpr(unchecked((long) bits), type.EnumUnderlyingType!))})";
			}

			/// <summary>Converts a date that does not depend on the time zone of the computer into a constant expression</summary>
			/// <returns>The constant, or <paramref name="readExpr"/> for the other dates, or <see langword="null"/> if the text is not a date</returns>
			private static string? ConvertDateTime(string text, string readExpr)
			{
				if (text.StartsWith("/Date(", StringComparison.Ordinal) || text.StartsWith("\\/Date(", StringComparison.Ordinal)) return readExpr;

				string[] formats = [ "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF" ];
				if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
				{
					return $"new global::System.DateTime({date.Ticks.ToString(CultureInfo.InvariantCulture)}L, global::System.DateTimeKind.Unspecified)";
				}
				if (text.EndsWith("Z", StringComparison.Ordinal) && DateTime.TryParseExact(text.Substring(0, text.Length - 1), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
				{
					return $"new global::System.DateTime({date.Ticks.ToString(CultureInfo.InvariantCulture)}L, global::System.DateTimeKind.Utc)";
				}
				return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? readExpr : null;
			}

			/// <summary>Converts a number of seconds, or the text of a duration</summary>
			private static TimeSpan? ConvertTimeSpan(object? value, string? text)
			{
				if (text is null)
				{
					if (value is null or bool) return null;
					double ticks = Math.Round(Convert.ToDouble(value, CultureInfo.InvariantCulture) * TimeSpan.TicksPerSecond, MidpointRounding.AwayFromZero);
					return ticks >= long.MaxValue ? TimeSpan.MaxValue : ticks <= long.MinValue ? TimeSpan.MinValue : double.IsNaN(ticks) ? null : new TimeSpan((long) ticks);
				}
				if (text.StartsWith("P", StringComparison.Ordinal) || text.StartsWith("-P", StringComparison.Ordinal))
				{
					try { return System.Xml.XmlConvert.ToTimeSpan(text); } catch (Exception e) when (e is FormatException or OverflowException) { return null; }
				}
				return TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var duration) ? duration : null;
			}

			private static string GetTypeName(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

			/// <summary>Returns the runtime type of a number, or of the underlying number of an enum</summary>
			private static Type? GetNumberType(ITypeSymbol type)
			{
				var number = type is INamedTypeSymbol { EnumUnderlyingType: { } underlying } ? underlying : type;
				return number.SpecialType switch
				{
					SpecialType.System_SByte => typeof(sbyte),
					SpecialType.System_Byte => typeof(byte),
					SpecialType.System_Int16 => typeof(short),
					SpecialType.System_UInt16 => typeof(ushort),
					SpecialType.System_Int32 => typeof(int),
					SpecialType.System_UInt32 => typeof(uint),
					SpecialType.System_Int64 => typeof(long),
					SpecialType.System_UInt64 => typeof(ulong),
					SpecialType.System_Single => typeof(float),
					SpecialType.System_Double => typeof(double),
					SpecialType.System_Decimal => typeof(decimal),
					_ => null
				};
			}

			private static bool IsAssignableTo(ITypeSymbol source, ITypeSymbol target)
			{
				for (var current = source.BaseType; current is not null; current = current.BaseType)
				{
					if (SymbolEqualityComparer.Default.Equals(current, target)) return true;
				}
				return source.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, target));
			}

			private static bool IsJsonValueType(ITypeSymbol type)
			{
				for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
				{
					if (current.Name == "JsonValue" && current.ContainingNamespace?.ToDisplayString() == "SnowBank.Data.Json") return true;
				}
				return false;
			}

			private static bool IsByteArray(ITypeSymbol type) => type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte };

			private static bool IsSystemCollection(ITypeSymbol type) => type.ContainingNamespace?.ToDisplayString().StartsWith("System.Collections", StringComparison.Ordinal) ?? false;

			/// <summary>Tests if a type can be read from another JSON value than an object</summary>
			private static bool CanReadScalar(ITypeSymbol type)
			{
				if (type is not INamedTypeSymbol named || type.TypeKind is not (TypeKind.Class or TypeKind.Struct)) return true;
				var root = type.ContainingNamespace;
				while (root is { IsGlobalNamespace: false, ContainingNamespace.IsGlobalNamespace: false }) root = root.ContainingNamespace;
				if (root?.Name is "System" or "NodaTime" or "SnowBank") return true;

				if (type.AllInterfaces.Any(static i => i.Name is "IUnion" || i.ContainingNamespace?.ToDisplayString() == "SnowBank.Data.Json")) return true;
				for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
				{
					if (current.GetAttributes().Any(static a => a.AttributeClass?.Name is "UnionAttribute" or "JsonConvertWithAttribute" or "JsonConverterAttribute")) return true;
				}
				return named.InstanceConstructors.Concat(named.GetMembers().OfType<IMethodSymbol>().Where(static m => m.IsStatic)).Any(static m => m.Parameters.Any(static p => IsJsonValueType(p.Type)));
			}

		}

	}

}
