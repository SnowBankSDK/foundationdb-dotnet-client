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
	using FoundationDB.FdbLite;

	/// <summary>Each test damages a sound store in one way, and expects the integrity check to report it.</summary>
	[TestFixture]
	[Category("FdbLite")]
	public class FdbLiteIntegrityFacts : SimpleTest
	{

		private static FdbLiteEngine CreateStore()
		{
			var engine = FdbLiteEngine.Create(new FdbLiteHeapPager(FdbLiteGeometry.Uniform(14)));
			for (int pass = 0; pass < 3; pass++)
			{
				engine.Write((ulong) (pass + 1), writer =>
				{
					for (int i = pass; i < 2_000; i += pass + 1) { writer.Insert(Slice.FromFixed32BE(i).Span, new byte[i == 1_000 ? 50_000 : 100]); }
				});
			}
			Assert.That(engine.CheckIntegrity(), Is.Empty, "the store is sound before the damage");
			return engine;
		}

		private static uint GetChild(FdbLiteEngine engine, int index)
		{
			var root = engine.Pager.ReadBlocks(engine.Durable.RootPageId, 1);
			Assert.That(FdbLitePageHeader.GetPageType(root), Is.EqualTo(FdbLitePageType.Internal));
			return FdbLiteTreePage.GetChild(root, index);
		}

		private static void Change(FdbLiteEngine engine, uint block, Action<byte[]> change, bool seal)
		{
			var page = engine.Pager.ReadBlocks(block, 1).ToArray();
			change(page);
			if (seal) { FdbLitePageHeader.Seal(page, block); }
			engine.Pager.WriteBlocks(block, page);
		}

		private static void AssertFinds(FdbLiteEngine engine, string expected)
		{
			var problems = engine.CheckIntegrity();
			foreach (var problem in problems) { Log($"- {problem}"); }
			Assert.That(problems, Has.Some.Contains(expected));
		}

		[Test]
		public void Test_Finds_A_Damaged_Page()
		{
			using var engine = CreateStore();
			Change(engine, GetChild(engine, 2), page => page[^1] ^= 1, seal: false);
			AssertFinds(engine, "does not match its checksum");
		}

		[Test]
		public void Test_Finds_A_Damaged_Large_Value()
		{
			using var engine = CreateStore();
			uint extent = 0;
			for (int i = 0; i < FdbLiteTreePage.GetChildCount(engine.Pager.ReadBlocks(engine.Durable.RootPageId, 1)); i++)
			{
				var leaf = engine.Pager.ReadBlocks(GetChild(engine, i), 1);
				for (int j = 0; j < FdbLitePageHeader.GetCellCount(leaf); j++)
				{
					if ((FdbLiteTreePage.GetLeafFlags(leaf, j) & FdbLiteTreePage.FlagValueIsExtent) != 0) { extent = FdbLiteTreePage.GetLeafExtentDescriptor(leaf, j).StartBlock; }
				}
			}
			Assert.That(extent, Is.Not.Zero);
			Change(engine, extent, page => page[10] ^= 1, seal: false);
			AssertFinds(engine, "fails its checksum");
		}

		[Test]
		public void Test_Finds_A_Page_From_A_Later_Generation()
		{
			using var engine = CreateStore();
			Change(engine, GetChild(engine, 2), page => FdbLitePageHeader.SetGeneration(page, engine.Durable.Generation + 1), seal: true);
			AssertFinds(engine, "above its parent");
		}

		[Test]
		public void Test_Finds_A_Wrong_Number_Of_Keys()
		{
			using var engine = CreateStore();
			var wrong = engine.Durable with { KeyCount = engine.Durable.KeyCount + 1 };
			var block = new byte[engine.Pager.Geometry.BlockSize];
			wrong.Write(block, 1, null, null);
			engine.Pager.WriteBlocks(1, block);
			Assert.That(FdbLiteTreeAudit.Check(engine.Pager, 1, in wrong, wrong.AllocationFrontier, new(), 1_000), Has.Some.Contains("keys, the tree has"));
		}

		[Test]
		public void Test_Finds_A_Block_With_Two_Owners_Or_None()
		{
			using var engine = CreateStore();
			uint slot = FdbLiteSnapshotHeader.TryRead(engine.Pager.ReadBlocks(1, 1), 1, out var header) && header == engine.Durable ? 1u : 2u;

			// the free ranges in memory are lost
			var problems = FdbLiteTreeAudit.Check(engine.Pager, slot, engine.Durable, engine.Durable.AllocationFrontier, new(), 1_000);
			Assert.That(problems, Has.Some.Contains("have no owner"));

			// a page of the tree is free
			var freeSpace = new FdbLiteFreeSpaceMap();
			freeSpace.Free(GetChild(engine, 2), 1, engine.Durable.Generation);
			problems = FdbLiteTreeAudit.Check(engine.Pager, slot, engine.Durable, engine.Durable.AllocationFrontier, freeSpace, 16);
			Assert.That(problems, Has.Some.Contains("is already used (TreePage)"));
		}

	}

}
