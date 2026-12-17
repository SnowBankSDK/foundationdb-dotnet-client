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

#if NET8_0_OR_GREATER

namespace SnowBank.Data.Json
{
	using System.Buffers;
	using System.Globalization;
	using System.Runtime.InteropServices;
	using System.Text;
	using System.Text.Unicode;
	using SnowBank.Text;

	/// <summary>Decodes a JSON string literal held in memory, in two passes</summary>
	/// <remarks>
	/// <para>The first pass finds the closing quote and measures the decoded length. The second pass writes the characters into a string of that exact length, so a literal of N characters allocates N characters.</para>
	/// <para>A literal with an invalid escape sequence, invalid UTF-8 or no closing quote is not decoded: the parser then reads it character by character, and reports the error at its position.</para>
	/// </remarks>
	internal static class JsonStringDecoder
	{

		/// <summary>Largest decoded literal that is staged on the stack before it is interned</summary>
		private const int StackLimit = 256;

		/// <summary>Decodes a literal from characters</summary>
		/// <param name="input">Characters that follow the opening quote, up to the end of the document</param>
		/// <param name="table">Table used to intern the result, or <see langword="null"/> to allocate it</param>
		/// <param name="result">Receives the decoded literal</param>
		/// <param name="consumed">Receives the number of characters read, including the closing quote</param>
		public static bool TryDecode(ReadOnlySpan<char> input, StringTable? table, [MaybeNullWhen(false)] out string result, out int consumed)
		{
			if (!TryMeasure(input, out int end, out int length))
			{
				result = null;
				consumed = 0;
				return false;
			}

			var body = input[..end];
			consumed = end + 1;

			if (length == 0)
			{
				result = string.Empty;
			}
			else if (table == null)
			{
				result = new string('\0', length);
				Decode(body, GetWritableSpan(result));
			}
			else if (length <= StackLimit)
			{
				Span<char> buffer = stackalloc char[length];
				Decode(body, buffer);
				result = table.Add(buffer);
			}
			else
			{
				var buffer = ArrayPool<char>.Shared.Rent(length);
				Decode(body, buffer.AsSpan(0, length));
				result = table.Add(buffer.AsSpan(0, length));
				ArrayPool<char>.Shared.Return(buffer);
			}
			return true;
		}

		/// <summary>Decodes a literal from UTF-8 bytes</summary>
		/// <param name="input">Bytes that follow the opening quote, up to the end of the document</param>
		/// <param name="table">Table used to intern the result, or <see langword="null"/> to allocate it</param>
		/// <param name="result">Receives the decoded literal</param>
		/// <param name="consumed">Receives the number of bytes read, including the closing quote</param>
		public static bool TryDecode(ReadOnlySpan<byte> input, StringTable? table, [MaybeNullWhen(false)] out string result, out int consumed)
		{
			if (!TryMeasure(input, out int end, out int length))
			{
				result = null;
				consumed = 0;
				return false;
			}

			var body = input[..end];
			consumed = end + 1;

			if (length == 0)
			{
				result = string.Empty;
			}
			else if (table == null)
			{
				result = new string('\0', length);
				Decode(body, GetWritableSpan(result));
			}
			else if (length <= StackLimit)
			{
				Span<char> buffer = stackalloc char[length];
				Decode(body, buffer);
				result = table.Add(buffer);
			}
			else
			{
				var buffer = ArrayPool<char>.Shared.Rent(length);
				Decode(body, buffer.AsSpan(0, length));
				result = table.Add(buffer.AsSpan(0, length));
				ArrayPool<char>.Shared.Return(buffer);
			}
			return true;
		}

		/// <summary>Returns the characters of a string that was just allocated, so that they can be filled</summary>
		/// <remarks>The string must not be visible to any other code before it is filled.</remarks>
		private static Span<char> GetWritableSpan(string fresh) => MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(fresh.AsSpan()), fresh.Length);

		/// <summary>Finds the closing quote of a literal and measures its decoded length</summary>
		/// <param name="input">Characters that follow the opening quote</param>
		/// <param name="end">Receives the offset of the closing quote</param>
		/// <param name="length">Receives the number of characters of the decoded literal</param>
		/// <returns><see langword="false"/> if the literal has no closing quote or an invalid escape sequence</returns>
		private static bool TryMeasure(ReadOnlySpan<char> input, out int end, out int length)
		{
			int pos = 0;
			length = 0;
			while (true)
			{
				int idx = input[pos..].IndexOfAny('"', '\\');
				if (idx < 0)
				{
					break;
				}
				pos += idx;
				length += idx;

				if (input[pos] == '"')
				{
					end = pos;
					return true;
				}

				int size = MeasureEscape(input[pos..]);
				if (size == 0)
				{
					break;
				}
				pos += size;
				length += 1;
			}

			end = 0;
			length = 0;
			return false;
		}

		/// <summary>Finds the closing quote of a literal and measures its decoded length</summary>
		/// <param name="input">UTF-8 bytes that follow the opening quote</param>
		/// <param name="end">Receives the offset of the closing quote</param>
		/// <param name="length">Receives the number of characters of the decoded literal</param>
		/// <returns><see langword="false"/> if the literal has no closing quote, an invalid escape sequence, or invalid UTF-8</returns>
		private static bool TryMeasure(ReadOnlySpan<byte> input, out int end, out int length)
		{
			int pos = 0;
			length = 0;
			while (true)
			{
				int idx = input[pos..].IndexOfAny((byte) '"', (byte) '\\');
				if (idx < 0)
				{
					break;
				}

				// '"' and '\' are ASCII, so a segment between them never splits a multibyte sequence
				var segment = input.Slice(pos, idx);
				if (Ascii.IsValid(segment))
				{
					length += idx;
				}
				else if (Utf8.IsValid(segment))
				{
					length += Encoding.UTF8.GetCharCount(segment);
				}
				else
				{
					break;
				}
				pos += idx;

				if (input[pos] == (byte) '"')
				{
					end = pos;
					return true;
				}

				int size = MeasureEscape(input[pos..]);
				if (size == 0)
				{
					break;
				}
				pos += size;
				length += 1;
			}

			end = 0;
			length = 0;
			return false;
		}

		/// <summary>Returns the length of the escape sequence at the start of a span, or 0 if it is invalid</summary>
		private static int MeasureEscape(ReadOnlySpan<char> input)
		{
			if (input.Length < 2)
			{
				return 0;
			}
			switch (input[1])
			{
				case '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't':
				{
					return 2;
				}
				case 'u':
				{
					return input.Length >= 6 && ushort.TryParse(input.Slice(2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _) ? 6 : 0;
				}
				default:
				{
					return 0;
				}
			}
		}

		/// <summary>Returns the length of the escape sequence at the start of a span, or 0 if it is invalid</summary>
		private static int MeasureEscape(ReadOnlySpan<byte> input)
		{
			if (input.Length < 2)
			{
				return 0;
			}
			switch (input[1])
			{
				case (byte) '"' or (byte) '\\' or (byte) '/' or (byte) 'b' or (byte) 'f' or (byte) 'n' or (byte) 'r' or (byte) 't':
				{
					return 2;
				}
				case (byte) 'u':
				{
					return input.Length >= 6 && ushort.TryParse(input.Slice(2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _) ? 6 : 0;
				}
				default:
				{
					return 0;
				}
			}
		}

		/// <summary>Writes the decoded characters of a literal that <see cref="TryMeasure(ReadOnlySpan{char},out int,out int)"/> accepted</summary>
		private static void Decode(ReadOnlySpan<char> body, Span<char> output)
		{
			while (true)
			{
				int idx = body.IndexOf('\\');
				if (idx < 0)
				{
					body.CopyTo(output);
					Contract.Debug.Assert(output.Length == body.Length);
					return;
				}
				body[..idx].CopyTo(output);
				output[idx] = DecodeEscape(body[idx + 1], body, idx, out int size);
				body = body[(idx + size)..];
				output = output[(idx + 1)..];
			}
		}

		/// <summary>Writes the decoded characters of a literal that <see cref="TryMeasure(ReadOnlySpan{byte},out int,out int)"/> accepted</summary>
		private static void Decode(ReadOnlySpan<byte> body, Span<char> output)
		{
			while (true)
			{
				int idx = body.IndexOf((byte) '\\');
				var segment = idx < 0 ? body : body[..idx];
				int written = Encoding.UTF8.GetChars(segment, output);
				if (idx < 0)
				{
					Contract.Debug.Assert(written == output.Length);
					return;
				}
				output[written] = DecodeEscape((char) body[idx + 1], body, idx, out int size);
				body = body[(idx + size)..];
				output = output[(written + 1)..];
			}
		}

		/// <summary>Decodes an escape sequence that was already validated</summary>
		private static char DecodeEscape(char code, ReadOnlySpan<char> body, int idx, out int size)
		{
			if (code != 'u')
			{
				size = 2;
				return Unescape(code);
			}
			size = 6;
			return (char) ushort.Parse(body.Slice(idx + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
		}

		/// <summary>Decodes an escape sequence that was already validated</summary>
		private static char DecodeEscape(char code, ReadOnlySpan<byte> body, int idx, out int size)
		{
			if (code != 'u')
			{
				size = 2;
				return Unescape(code);
			}
			size = 6;
			return (char) ushort.Parse(body.Slice(idx + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
		}

		private static char Unescape(char code) => code switch
		{
			'b' => '\b',
			'f' => '\f',
			'n' => '\n',
			'r' => '\r',
			't' => '\t',
			_ => code, // '"', '\' or '/'
		};

	}

}

#endif
