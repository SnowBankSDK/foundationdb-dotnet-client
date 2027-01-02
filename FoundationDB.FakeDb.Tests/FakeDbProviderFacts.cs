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

namespace FoundationDB.Testing.Tests
{
	using FoundationDB.Client;
	using FoundationDB.FakeDb;
	using Microsoft.Extensions.DependencyInjection;

	/// <summary>The <c>AddFakeDb(...)</c> door: the registration shape the README documents.</summary>
	[TestFixture]
	[Category("FakeDb-Client")]
	public class FakeDbProviderFacts : FakeDbTest
	{

		[Test]
		public async Task Test_A_Second_Start_Keeps_The_Database()
		{
			var services = new ServiceCollection();
			services.AddFakeDb(730);
			using var sp = services.BuildServiceProvider();
			var provider = (FakeDbProvider) sp.GetRequiredService<IFdbDatabaseProvider>();
			var db = await provider.GetDatabase(this.Cancellation);
			await db.WriteAsync(tr => tr.Set(Slice.FromString("hello"), Slice.FromString("world")), this.Cancellation);
			provider.Start();
			Assert.That(await provider.GetDatabase(this.Cancellation), Is.SameAs(db));
			Assert.That(await db.ReadAsync(tr => tr.GetAsync(Slice.FromString("hello")), this.Cancellation), Is.EqualTo(Slice.FromString("world")));
		}

		[Test]
		public async Task Test_AddFakeDb_With_No_Root_Opens_The_Cluster_Root()
		{
			// `services.AddFakeDb(730)` is the documented one-liner: the omitted root must mean the cluster root
			var services = new ServiceCollection();
			services.AddFakeDb(730);
			using var sp = services.BuildServiceProvider();

			var provider = sp.GetRequiredService<IFdbDatabaseProvider>();
			var db = await provider.GetDatabase(this.Cancellation);
			Assert.That(db.Root.Path, Is.EqualTo(FdbPath.Root));
			Assert.That(provider.IsAvailable, Is.True, "a started provider with a database is available");

			await db.WriteAsync(tr => tr.Set(Key("k1"), Value("v1")), this.Cancellation);
			Assert.That(await db.ReadAsync(tr => tr.GetAsync(Key("k1")), this.Cancellation), Is.EqualTo(Value("v1")));
		}

		[Test]
		public async Task Test_ReadOnly_Database_With_A_Root_Path_Cannot_Write()
		{
			using var store = new FakeDbStore();
			var path = FdbPath.Absolute("Tests", "ReadOnlyRoot");

			// a writable database creates the root directory and one key
			using (var db = store.OpenDatabase(path, readOnly: false, ownsStore: false))
			{
				Assert.That(db.IsReadOnly, Is.False);
				await db.WriteAsync(async tr =>
				{
					var subspace = await db.Root.ResolveOrCreate(tr);
					tr.Set(subspace.Key("hello"), Value("world"));
				}, this.Cancellation);
			}

			using (var db = store.OpenDatabase(path, readOnly: true, ownsStore: false))
			{
				Assert.That(db.IsReadOnly, Is.True);

				// reads go through
				var value = await db.ReadAsync(async tr =>
				{
					var subspace = await db.Root.Resolve(tr);
					return await tr.GetAsync(subspace.Key("hello"));
				}, this.Cancellation);
				Assert.That(value, Is.EqualTo(Value("world")));

				// the retry loops throw before the handler runs
				bool called = false;
				Assert.That(async () => await db.WriteAsync(tr => { called = true; }, this.Cancellation), Throws.InvalidOperationException);
				Assert.That(async () => await db.ReadWriteAsync(tr => { called = true; return Task.FromResult(123); }, this.Cancellation), Throws.InvalidOperationException);
				Assert.That(called, Is.False);

				// a transaction is read-only even when the caller asks for a writable one
				using (var tr = db.BeginTransaction(this.Cancellation))
				{
					Assert.That(tr.IsReadOnly, Is.True);
					var subspace = await db.Root.Resolve(tr);
					Assert.That(() => tr.Set(subspace.Key("hello"), Value("changed")), Throws.InvalidOperationException);
					Assert.That(() => tr.Clear(subspace.Key("hello")), Throws.InvalidOperationException);
					Assert.That(() => tr.ClearRange(subspace.ToRange()), Throws.InvalidOperationException);
				}
			}

			// the key is unchanged
			using (var db = store.OpenDatabase(path, readOnly: false, ownsStore: false))
			{
				var value = await db.ReadAsync(async tr =>
				{
					var subspace = await db.Root.Resolve(tr);
					return await tr.GetAsync(subspace.Key("hello"));
				}, this.Cancellation);
				Assert.That(value, Is.EqualTo(Value("world")));
			}
		}

		[Test]
		public async Task Test_ReadOnly_Database_With_A_Missing_Root_Path_Does_Not_Create_It()
		{
			using var store = new FakeDbStore();
			var path = FdbPath.Absolute("Tests", "MissingRoot");

			// the open throws the same exception as on a real cluster
			Assert.That(
				() => store.OpenDatabase(path, readOnly: true, ownsStore: false),
				Throws.InvalidOperationException.With.Message.EqualTo("The root directory '/Tests/MissingRoot' does not exist in the database, and a read-only database cannot create it.")
			);

			// the directory does not exist afterwards
			using (var db = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false))
			{
				var folder = await db.ReadAsync(tr => db.DirectoryLayer.TryOpenAsync(tr, path), this.Cancellation);
				Assert.That(folder, Is.Null);
			}

			// a provider reports the same exception
			var services = new ServiceCollection();
			services.AddFakeDb(store, path, options => options.ConnectionOptions.ReadOnly = true);
			using var sp = services.BuildServiceProvider();
			var provider = sp.GetRequiredService<IFdbDatabaseProvider>();
			Assert.That(
				async () => await provider.GetDatabase(this.Cancellation),
				Throws.InvalidOperationException.With.Message.Contains("/Tests/MissingRoot").And.Message.Contains("read-only database cannot create it")
			);
		}

		[Test]
		public async Task Test_Database_With_A_Root_Path_Creates_It_When_It_Opens()
		{
			using var store = new FakeDbStore();
			var path = FdbPath.Absolute("Tests", "CreatedRoot");

			// the root directory exists as soon as a writable database is open, like on a real cluster
			using (var db = store.OpenDatabase(path, readOnly: false, ownsStore: false))
			{
				Assert.That(db.Root.Path, Is.EqualTo(path));
			}
			using (var db = store.OpenDatabase(FdbPath.Root, readOnly: false, ownsStore: false))
			{
				var folder = await db.ReadAsync(tr => db.DirectoryLayer.TryOpenAsync(tr, path), this.Cancellation);
				Assert.That(folder, Is.Not.Null);
			}

			// a read-only database opens it
			using (var db = store.OpenDatabase(path, readOnly: true, ownsStore: false))
			{
				Assert.That(db.IsReadOnly, Is.True);
				var subspace = await db.ReadAsync(tr => db.Root.Resolve(tr).AsTask(), this.Cancellation);
				Assert.That(subspace, Is.Not.Null);
			}

			// opening the same root again changes nothing
			using (var db = store.OpenDatabase(path, readOnly: false, ownsStore: false))
			{
				await db.WriteAsync(async tr =>
				{
					var subspace = await db.Root.Resolve(tr);
					tr.Set(subspace.Key("hello"), Value("world"));
				}, this.Cancellation);
			}
			using (var db = store.OpenDatabase(path, readOnly: false, ownsStore: false))
			{
				var value = await db.ReadAsync(async tr =>
				{
					var subspace = await db.Root.Resolve(tr);
					return await tr.GetAsync(subspace.Key("hello"));
				}, this.Cancellation);
				Assert.That(value, Is.EqualTo(Value("world")));
			}
		}

		[Test]
		public async Task Test_AddFakeDb_ReadOnly_With_A_Root_Path_Cannot_Write()
		{
			using var store = new FakeDbStore();
			var path = FdbPath.Absolute("Tests", "ReadOnlyProvider");

			using (var db = store.OpenDatabase(path, readOnly: false, ownsStore: false))
			{
				await db.WriteAsync(async tr =>
				{
					var subspace = await db.Root.ResolveOrCreate(tr);
					tr.Set(subspace.Key("hello"), Value("world"));
				}, this.Cancellation);
			}

			var services = new ServiceCollection();
			services.AddFakeDb(store, path, options => options.ConnectionOptions.ReadOnly = true);
			using var sp = services.BuildServiceProvider();

			var provider = sp.GetRequiredService<IFdbDatabaseProvider>();
			var readOnlyDb = await provider.GetDatabase(this.Cancellation);
			Assert.That(readOnlyDb.Root.Path, Is.EqualTo(path));
			Assert.That(readOnlyDb.IsReadOnly, Is.True);

			Assert.That(async () => await provider.WriteAsync(tr => { }, this.Cancellation), Throws.InvalidOperationException);
			Assert.That(async () => await readOnlyDb.WriteAsync(tr => { }, this.Cancellation), Throws.InvalidOperationException);

			var value = await provider.ReadAsync(async tr =>
			{
				var subspace = await readOnlyDb.Root.Resolve(tr);
				return await tr.GetAsync(subspace.Key("hello"));
			}, this.Cancellation);
			Assert.That(value, Is.EqualTo(Value("world")));
		}

	}

}
