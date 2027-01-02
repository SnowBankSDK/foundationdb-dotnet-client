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

#if FDBSHELL_TESTS

namespace FoundationDB.Testing.Tests
{
	using System.Runtime.CompilerServices;
	using FdbShell;
	using FoundationDB.Client;
	using SnowBank.Data.Tuples;

	/// <summary>Commands of FdbShell, run against the in-memory database</summary>
	[TestFixture]
	[Category("FakeDb-Client")]
	public class FdbShellCommandFacts : FakeDbTest
	{

		/// <summary>Terminal that records the lines written by a command</summary>
		private sealed class RecordingTerminal : IFdbShellTerminal
		{

			public List<string> Output { get; } = [ ];

			public List<string> Errors { get; } = [ ];

			public bool IsInteractive => false;

			public void StdOut(string? msg = null, ConsoleColor color = ConsoleColor.DarkGray, bool newLine = true) => this.Output.Add(msg ?? "");

			public void StdOut(ref InvariantInterpolatedStringHandler msg, ConsoleColor color = ConsoleColor.DarkGray, bool newLine = true) => this.Output.Add(msg.ToStringAndClear());

			public string Escape(string? msg) => msg ?? "";

			public void Markup(string? msg = null, bool newLine = true) => this.Output.Add(msg ?? "");

			public void Markup(ref InvariantInterpolatedStringHandler msg, bool newLine = true) => this.Output.Add(msg.ToStringAndClear());

			public void StdErr(string msg, ConsoleColor color = ConsoleColor.DarkRed) => this.Errors.Add(msg);

			public void StdErr(ref InvariantInterpolatedStringHandler msg, ConsoleColor color = ConsoleColor.DarkRed) => this.Errors.Add(msg.ToStringAndClear());

			public void Beep() { }

			public bool SetWindowSize(int? width, int? height) => false;

		}

		/// <summary>Creates the directory <paramref name="path"/> with four keys: (2023, "a"), (2024, "a"), (2024, "b") and (2025, "a")</summary>
		private async Task FillDirectory(IFdbDatabase db, FdbPath path)
		{
			await db.WriteAsync(async tr =>
			{
				var folder = await db.DirectoryLayer.CreateOrOpenAsync(tr, path);
				tr.Set(folder.Key(2023, "a"), Value("one"));
				tr.Set(folder.Key(2024, "a"), Value("two"));
				tr.Set(folder.Key(2024, "b"), Value("three"));
				tr.Set(folder.Key(2025, "a"), Value("four"));
			}, this.Cancellation);
		}

		/// <summary>Returns the arguments of a command, parsed like the shell parses the tuples of a command line</summary>
		private static IVarTuple Args(params string[] tuples)
		{
			IVarTuple extras = STuple.Empty;
			foreach (var text in tuples)
			{
				STuple.Deformatter.ParseNext(text, out var token, out _);
				extras = extras.Append(token);
			}
			return extras;
		}

		/// <summary>Returns the keys of the directory <paramref name="path"/>, as the text of their tuples</summary>
		private Task<List<string>> ListKeys(IFdbDatabase db, FdbPath path)
		{
			return db.ReadAsync(async tr =>
			{
				var folder = await db.DirectoryLayer.OpenAsync(tr, path);
				var keys = await tr.GetRange(folder.ToRange()).Select(kv => folder.Unpack(kv.Key).ToString()!).ToListAsync();
				return keys;
			}, this.Cancellation);
		}

		[Test]
		public async Task Test_ClearRange_With_A_Prefix_Clears_Only_The_Keys_With_This_Prefix()
		{
			using var db = await OpenTestDatabaseAsync();
			var path = FdbPath.Absolute("Tests", "Orders");
			await FillDirectory(db, path);

			var terminal = new RecordingTerminal();
			await BasicCommands.ClearRange(path, Args("(2024,)"), db, terminal, this.Cancellation);

			Assert.That(terminal.Errors, Is.Empty);
			Assert.That(await ListKeys(db, path), Is.EqualTo(new[] { "(2023, \"a\")", "(2025, \"a\")" }));
			Assert.That(terminal.Output[^1], Does.Not.Contain("all content"));
			Assert.That(terminal.Output[^1], Does.Contain("/Tests/Orders"));
		}

		[Test]
		public async Task Test_ClearRange_With_Two_Keys_Clears_From_The_First_To_The_Second()
		{
			using var db = await OpenTestDatabaseAsync();
			var path = FdbPath.Absolute("Tests", "Orders");
			await FillDirectory(db, path);

			// the end key is excluded
			var terminal = new RecordingTerminal();
			await BasicCommands.ClearRange(path, Args("(2024, \"a\")", "(2024, \"b\")"), db, terminal, this.Cancellation);

			Assert.That(terminal.Errors, Is.Empty);
			Assert.That(await ListKeys(db, path), Is.EqualTo(new[] { "(2023, \"a\")", "(2024, \"b\")", "(2025, \"a\")" }));
		}

		[Test]
		public async Task Test_ClearRange_With_A_Star_Clears_The_Directory()
		{
			using var db = await OpenTestDatabaseAsync();
			var path = FdbPath.Absolute("Tests", "Orders");
			await FillDirectory(db, path);

			var terminal = new RecordingTerminal();
			await BasicCommands.ClearRange(path, STuple.Create<object>("*"), db, terminal, this.Cancellation);

			Assert.That(terminal.Errors, Is.Empty);
			Assert.That(await ListKeys(db, path), Is.Empty);
			Assert.That(terminal.Output[^1], Does.Contain("all content"));
		}

		[Test]
		public async Task Test_ClearRange_With_No_Key_In_The_Range_Changes_Nothing()
		{
			using var db = await OpenTestDatabaseAsync();
			var path = FdbPath.Absolute("Tests", "Orders");
			await FillDirectory(db, path);

			var terminal = new RecordingTerminal();
			await BasicCommands.ClearRange(path, Args("(1999,)"), db, terminal, this.Cancellation);

			Assert.That(terminal.Errors, Is.Empty);
			Assert.That(await ListKeys(db, path), Has.Count.EqualTo(4));
			Assert.That(terminal.Output[^1], Does.Not.Contain("already empty"));
			Assert.That(terminal.Output[^1], Does.Contain("No key"));
		}

	}

}

#endif
