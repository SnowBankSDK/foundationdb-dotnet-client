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

namespace FoundationDB.FdbLite.Tests
{
	using FoundationDB.Client;
	using FoundationDB.FdbLite;

	/// <summary>Wrong uses of the engine must throw and leave the store intact, and the cost of a commit must not depend on the size of the store.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteEngineRulesFacts : SimpleTest
	{

		private static byte[] Key(int id) => Slice.FromFixed32BE(id).ToArray();

		/// <summary>Creates a store with the keys 0 to <paramref name="count"/></summary>
		private static (FdbLiteEngine Engine, FdbLiteRandomModelFacts.FailingPager Pager) CreateStore(int count, int valueSize = 100, ulong version = 1)
		{
			var pager = new FdbLiteRandomModelFacts.FailingPager(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14)));
			var engine = FdbLiteEngine.Create(pager);
			engine.Write(version, writer =>
			{
				var value = new byte[valueSize];
				for (int i = 0; i < count; i++) writer.Insert(Key(i), value);
			});
			return (engine, pager);
		}

		[Test]
		public void Test_Commit_Of_A_Closed_Writer_Throws()
		{
			var (engine, _) = CreateStore(1_000);
			using (engine)
			{
				var writer = engine.BeginWrite();
				for (int i = 0; i < 500; i++) writer.Insert(Key(5_000 + i), new byte[100]);
				engine.Abandon(writer);
				Assert.That(() => engine.Commit(writer, 2), Throws.InvalidOperationException, "abandoned");

				var tr = engine.Write();
				tr.Writer.Insert(Key(5_000), new byte[100]);
				tr.Dispose();
				Assert.That(() => tr.Commit(2), Throws.InvalidOperationException, "disposed");

				tr = engine.Write();
				tr.Writer.Insert(Key(5_000), new byte[100]);
				tr.Commit(2);
				Assert.That(() => tr.Commit(3), Throws.InvalidOperationException, "already committed");
				tr.Dispose();

				Assert.That(engine.CheckIntegrity(), Is.Empty);
				Assert.That(engine.Durable.KeyCount, Is.EqualTo(1_001));
			}
		}

		[Test]
		public void Test_Dispose_After_A_Failed_Commit_Does_Not_Hide_The_Error()
		{
			var (engine, pager) = CreateStore(1_000);
			using (engine)
			{
				Assert.That(() =>
				{
					using var tr = engine.Write();
					tr.Writer.Insert(Key(5_000), new byte[100]);
					pager.WritesBeforeFailure = 1;
					tr.Commit(2);
				}, Throws.InstanceOf<IOException>());
				pager.WritesBeforeFailure = -1;
				engine.Write(2, writer => writer.Insert(Key(5_000), new byte[100]));
				Assert.That(engine.CheckIntegrity(), Is.Empty);
			}
		}

		[Test]
		public void Test_Wrong_Arguments_Throw_An_Argument_Exception()
		{
			var (engine, _) = CreateStore(10);
			using (engine)
			{
				Assert.That(() => engine.VacuumStep(1), Throws.InstanceOf<ArgumentException>());
				Assert.That(() => engine.Abandon(null!), Throws.ArgumentNullException);
				engine.Write(2, writer => writer.Insert(Key(5_000), new byte[100]));
			}
			Assert.That(() => FdbLiteEngine.LeafSlotGrowth = 0, Throws.InstanceOf<ArgumentException>());
			Assert.That(FdbLiteEngine.LeafSlotGrowth, Is.GreaterThan(0));
			Assert.That(() => FdbLiteStore.CreateInMemory(default), Throws.InstanceOf<ArgumentException>().With.Message.Contains("geometry"));
			Assert.That(() => FdbLiteStore.OpenOrCreateFile(GetTemporaryPath("default.fdblite"), default), Throws.InstanceOf<ArgumentException>().With.Message.Contains("geometry"));
			Assert.That(() => new FdbLiteHeapPager(FdbLiteGeometry.Default, 3_000), Throws.InstanceOf<ArgumentException>());
		}

		[Test]
		public async Task Test_An_Open_Store_Reads_Every_Key_After_Each_Vacuum_Step()
		{
			var (engine, _) = CreateStore(0);
			using var store = new FdbLiteStore(engine);
			using var db = store.OpenDatabase(FdbPath.Root, readOnly: false);
			for (int i = 0; i < 40; i++)
			{
				await db.WriteAsync(tr =>
				{
					for (int j = 0; j < 1_000; j++) tr.Set(Slice.FromFixed32BE((i * 1_000) + j), Slice.Zero(100));
				}, this.Cancellation);
			}
			engine.PreCommitConsolidation = FdbLitePreCommitConsolidation.Off;
			for (int i = 0; i < 40; i++)
			{
				await db.WriteAsync(tr =>
				{
					for (int j = 0; j < 1_000; j++) if (j % 10 != 0) tr.Clear(Slice.FromFixed32BE((i * 1_000) + j));
				}, this.Cancellation);
			}

			async Task Check(IFdbReadOnlyTransaction tr, string label)
			{
				Assert.That(await tr.GetRange(Slice.FromFixed32BE(0), Slice.FromFixed32BE(40_000)).CountAsync(), Is.EqualTo(4_000), label);
			}

			using var older = db.BeginReadOnlyTransaction(this.Cancellation);
			await Check(older, "before");
			int steps = 0;
			while (engine.VacuumStep().PagesFreed != 0)
			{
				steps++;
				if (steps == 5) older.Dispose(); else if (steps < 5) await Check(older, $"older transaction after step {steps}");
				using var tr = db.BeginReadOnlyTransaction(this.Cancellation);
				await Check(tr, $"new transaction after step {steps}");
			}
			Assert.That(steps, Is.GreaterThan(8));
			await db.WriteAsync(tr => tr.Set(Slice.FromFixed32BE(1), Slice.Zero(1)), this.Cancellation);
			Assert.That(engine.CheckIntegrity(), Is.Empty);
		}

		[Test]
		public void Test_A_Small_Commit_Does_Not_Read_Every_Sibling()
		{
			var (engine, pager) = CreateStore(100_000);
			using (engine)
			{
				Assert.That(engine.GetTreeAggregates().LeafCount, Is.GreaterThan(600));
				var rnd = new Random(1234);
				for (int i = 0; i < 20; i++)
				{
					pager.Reads = 0;
					engine.Write((ulong) (i + 2), writer => writer.Insert(Key(rnd.Next(100_000)), new byte[100 + (i % 3)]));
					Assert.That(pager.Reads, Is.LessThan(40), $"commit {i}");
				}
				Assert.That(engine.CheckIntegrity(), Is.Empty);
			}
		}

		[Test]
		public void Test_A_Range_Clear_Does_Not_Visit_Every_Leaf([Values("inside a leaf", "first key", "before the first key")] string from)
		{
			// long keys give a tree with three levels or more
			static byte[] LongKey(int id)
			{
				var key = new byte[500];
				new Random(id).NextBytes(key);
				Key(id).CopyTo(key, 0);
				return key;
			}

			int first = from == "inside a leaf" ? 1_000 : 0;
			byte[] begin = from == "before the first key" ? [ ] : LongKey(first);
			for (int end = 2_000; end <= 30_000; end += 4_000)
			{
				using var engine = FdbLiteEngine.Create(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14)));
				engine.Write(1, w =>
				{
					for (int i = 0; i < 30_000; i++) w.Insert(LongKey(i), new byte[20]);
				});
				{
					var writer = engine.BeginWrite();
					Assert.That(writer.RemoveRange(begin, LongKey(end)), Is.EqualTo(end - first));
					Assert.That(writer.LeafDescents, Is.LessThan(20), $"clear up to {end}");
					engine.Commit(writer, 2);
					Assert.That(engine.CheckIntegrity(), Is.Empty, $"clear up to {end}");
				}
			}
		}

		[Test]
		public void Test_An_In_Memory_Store_Merges_Sparse_Leaves()
		{
			using var store = FdbLiteStore.CreateInMemory(FdbLiteGeometry.Uniform(14));
			var engine = store.Engine;
			ulong version = engine.Durable.DatabaseVersion;
			engine.Write(++version, writer =>
			{
				for (int i = 0; i < 20_000; i++) writer.Insert(Key(i), new byte[100]);
			});
			uint before = engine.GetTreeAggregates().LeafCount;
			var order = Enumerable.Range(0, 20_000).ToArray();
			new Random(1234).Shuffle(order);
			foreach (var batch in order.Take(18_000).Chunk(100))
			{
				engine.Write(++version, writer =>
				{
					foreach (int id in batch) writer.Remove(Key(id));
				});
			}
			uint after = engine.GetTreeAggregates().LeafCount;
			Log($"{before} leaves before, {after} after");
			Assert.That(after, Is.LessThan(before / 3));
			Assert.That(engine.CheckIntegrity(), Is.Empty);
		}

		[Test]
		public void Test_The_Buffers_Of_A_Large_Transaction_Are_Given_Back()
		{
			var (engine, _) = CreateStore(200_000);
			using (engine)
			{
				var pool = FdbLitePageBufferPool.Shared(1 << 14);
				engine.Write(2, writer =>
				{
					for (int i = 0; i < 200_000; i += 100) writer.Insert(Key(i), new byte[90]);
				});
				Assert.That(pool.RetainedCount, Is.GreaterThan(1_000));
				for (int i = 0; i < 5; i++)
				{
					engine.Write((ulong) (i + 3), writer => writer.Insert(Key(i), new byte[90]));
					GC.Collect();
					GC.WaitForPendingFinalizers();
				}
				Assert.That(pool.RetainedCount, Is.LessThan(500));
			}
		}

	}

}
