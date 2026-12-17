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
	/// <summary>JSON Text reader that wraps a string</summary>
	[DebuggerDisplay("Pos={Pos}, Length={Text.Length}")]
	public struct JsonStringReader : IJsonReader
	{

		/// <summary>Source literal</summary>
		public readonly string Text;

		/// <summary>Position in the source</summary>
		public int Pos;

		/// <summary>Constructs an instance that will read from the specified string</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public JsonStringReader(string? text)
		{
			this.Text = text ?? string.Empty;
			this.Pos = 0;
		}

		/// <inheritdoc />
		public int Read()
		{
			int pos = this.Pos;
			var text = this.Text;
			if (pos >= text.Length) return -1;
			char c = text[pos];
			this.Pos = pos + 1;
			return c;
		}

		/// <inheritdoc />
		public readonly bool? HasMore => this.Pos < this.Text.Length;

		/// <inheritdoc />
		public readonly int? Remaining => Math.Max(this.Text.Length - this.Pos, 0);


#if NET8_0_OR_GREATER
		/// <summary>Reads the rest of a string literal up to its closing quote, in bulk</summary>
		/// <param name="table">Table used to intern the result, or <see langword="null"/> to allocate it</param>
		/// <param name="result">Receives the decoded literal (without the quotes)</param>
		/// <returns><see langword="false"/> if the literal has an invalid escape sequence or no closing quote: nothing is consumed, the caller reads it character by character</returns>
		internal bool TryReadString(SnowBank.Text.StringTable? table, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string result)
		{
			var span = this.Text.AsSpan(this.Pos);
			int idx = span.IndexOfAny('"', '\\');
			if (idx >= 0 && span[idx] == '"')
			{ // no escape sequence
				var body = span[..idx];
				this.Pos += idx + 1;
				result = body.Length == 0 ? string.Empty : table != null ? table.Add(body) : new string(body);
				return true;
			}
			if (idx < 0 || !JsonStringDecoder.TryDecode(span, table, out result, out int consumed))
			{
				result = null;
				return false;
			}
			this.Pos += consumed;
			return true;
		}
#endif

	}

}
