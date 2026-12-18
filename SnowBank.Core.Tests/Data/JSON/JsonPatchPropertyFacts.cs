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

namespace SnowBank.Data.Json.Tests
{
	using System.Text;

	/// <summary>Randomized property tests for the JSON patch code (<c>ComputePatch</c> and <c>ApplyPatch</c>)</summary>
	/// <remarks>
	/// <para>Each case derives a document pair (before, after) from a seed. A failure message names the seed, and <see cref="Test_Reproduce_Seed"/> replays one seed.</para>
	/// <para>Equality rule: inside an object, a missing key and a key with an explicit null are the same (a patch drops new null keys and turns null into a deletion). Inside an array, a null item is a real item and must survive.</para>
	/// </remarks>
	[TestFixture]
	[Category("Core-SDK")]
	[Category("Core-JSON")]
	[Parallelizable(ParallelScope.All)]
	public sealed class JsonPatchPropertyFacts : SimpleTest
	{

		private const int BaseSeed = 20261218;

		private const int CaseCount = 500;

		private static readonly string[] Keys = [ "a", "b", "c", "d", "e", "0", "1" ];

		private static readonly string[] Words = [ "x", "hello", "wörld", "a\"b", "line\nbreak" ];

		#region Generator and mutator...

		/// <summary>Random source of a case</summary>
		/// <remarks>
		/// <para>JsonValue.Equals compares a number, a string and a boolean loosely (a non-zero number equals true), and ComputePatch skips the items that are equal, so a change from 5 to true is lost. By default, a document uses numbers or booleans (never both), and strings that do not look like a number or a boolean. <see cref="CaseOptions.ScalarTypeChanges"/> lifts that limit.</para>
		/// </remarks>
		private sealed class Gen
		{

			public Gen(int seed, CaseOptions options)
			{
				bool allScalars = options.ScalarTypeChanges;
				this.ObjectOverNonObject = options.ObjectOverNonObject;
				this.Rnd = new Random(seed);
				this.UseNumbers = allScalars || (seed & 1) == 0;
				this.UseBooleans = allScalars || (seed & 1) == 1;
			}

			private Random Rnd { get; }

			public bool UseNumbers { get; }

			public bool ObjectOverNonObject { get; }

			public bool UseBooleans { get; }

			public int Next(int max) => this.Rnd.Next(max);

			public int Next(int min, int max) => this.Rnd.Next(min, max);

		}

		/// <summary>Options of the generator</summary>
		/// <param name="NullKeys">If <see langword="true"/>, an object may hold a key with an explicit null value</param>
		/// <param name="ScalarTypeChanges">If <see langword="true"/>, a value may change between number, string and boolean</param>
		/// <param name="ObjectOverNonObject">If <see langword="true"/>, an object key that holds a scalar or an array may get an object value</param>
		private readonly record struct CaseOptions(bool NullKeys = false, bool ScalarTypeChanges = false, bool ObjectOverNonObject = false);

		private static JsonValue GenScalar(Gen rnd)
		{
			switch (rnd.Next(5))
			{
				case 0: return JsonString.Return(Words[rnd.Next(Words.Length)]);
				case 1: return rnd.UseNumbers ? JsonNumber.Return(rnd.Next(-5, 6)) : JsonString.Return("y");
				case 2: return rnd.UseNumbers ? JsonNumber.Return(rnd.Next(-5, 6) + 0.5) : JsonNull.Null;
				case 3: return rnd.UseBooleans ? JsonBoolean.Return(rnd.Next(2) == 0) : JsonString.Return("z");
				default: return JsonNull.Null;
			}
		}

		private static JsonValue GenValue(Gen rnd, int depth)
		{
			if (depth <= 0) return GenScalar(rnd);
			switch (rnd.Next(8))
			{
				case 0: return GenObject(rnd, depth - 1);
				case 1: return GenArray(rnd, depth - 1);
				default: return GenScalar(rnd);
			}
		}

		private static JsonObject GenObject(Gen rnd, int depth)
		{
			var obj = new JsonObject();
			int n = rnd.Next(0, 5);
			for (int i = 0; i < n; i++)
			{
				obj[Keys[rnd.Next(Keys.Length)]] = GenValue(rnd, depth);
			}
			return obj;
		}

		private static JsonArray GenArray(Gen rnd, int depth)
		{
			var arr = new JsonArray();
			int n = rnd.Next(0, 6);
			for (int i = 0; i < n; i++)
			{
				arr.Add(GenValue(rnd, depth));
			}
			return arr;
		}

		/// <summary>Derives a changed version of a value (the input is never modified)</summary>
		private static JsonValue Mutate(Gen rnd, JsonValue value, int depth)
		{
			switch (value)
			{
				case JsonObject o: return depth > 0 ? MutateObject(rnd, o, depth) : GenValue(rnd, 0);
				case JsonArray a: return depth > 0 ? MutateArray(rnd, a, depth) : GenValue(rnd, 0);
				default: return GenValue(rnd, Math.Min(depth, 2)); // may change the type
			}
		}

		/// <summary>Replaces an object by a scalar when it would take the place of a value that is not an object, unless the options allow it</summary>
		private static JsonValue KeepOutOfObject(Gen rnd, JsonValue previous, JsonValue candidate)
		{
			return rnd.ObjectOverNonObject || candidate is not JsonObject || previous is JsonObject ? candidate : GenScalar(rnd);
		}

		private static JsonObject MutateObject(Gen rnd, JsonObject before, int depth)
		{
			var after = new JsonObject();
			foreach (var kv in before)
			{
				int roll = rnd.Next(100);
				if (roll < 50) after[kv.Key] = kv.Value.Copy(); // unchanged
				else if (roll < 72) after[kv.Key] = KeepOutOfObject(rnd, kv.Value, Mutate(rnd, kv.Value, depth - 1)); // nested change
				else if (roll < 82) after[kv.Key] = JsonNull.Null; // set to null
				else if (roll < 90) { } // removed
				else after[kv.Key] = KeepOutOfObject(rnd, kv.Value, GenValue(rnd, Math.Min(depth, 2))); // replaced, usually with another type
			}
			int added = rnd.Next(0, 3);
			for (int i = 0; i < added; i++)
			{
				var key = Keys[rnd.Next(Keys.Length)];
				if (after.ContainsKey(key)) continue;
				var value = GenValue(rnd, Math.Min(depth, 2));
				after[key] = before.ContainsKey(key) ? KeepOutOfObject(rnd, before[key], value) : value;
			}
			return after;
		}

		private static JsonArray MutateArray(Gen rnd, JsonArray before, int depth)
		{
			var items = new List<JsonValue>();
			for (int i = 0; i < before.Count; i++) items.Add(before[i].Copy());

			int ops = rnd.Next(0, 4);
			for (int k = 0; k < ops; k++)
			{
				switch (rnd.Next(8))
				{
					case 0: // change one item, possibly its type
						if (items.Count > 0) { int i = rnd.Next(items.Count); items[i] = Mutate(rnd, items[i], depth - 1); }
						break;
					case 1: // set one item to null
						if (items.Count > 0) items[rnd.Next(items.Count)] = JsonNull.Null;
						break;
					case 2: // grow with items at the end, null items included
					{
						int n = rnd.Next(1, 4);
						for (int i = 0; i < n; i++) items.Add(rnd.Next(3) == 0 ? JsonNull.Null : GenValue(rnd, Math.Min(depth, 2)));
						break;
					}
					case 3: // grow with null items at the end
					{
						int n = rnd.Next(1, 4);
						for (int i = 0; i < n; i++) items.Add(JsonNull.Null);
						break;
					}
					case 4: // insert a null item in the middle
						items.Insert(rnd.Next(items.Count + 1), JsonNull.Null);
						break;
					case 5: // truncate, possibly to empty
						{
							int keep = rnd.Next(items.Count + 1);
							items.RemoveRange(keep, items.Count - keep);
						}
						break;
					case 6: // remove an item in the middle
						if (items.Count > 0) items.RemoveAt(rnd.Next(items.Count));
						break;
					default: // insert a non-null item
						items.Insert(rnd.Next(items.Count + 1), GenValue(rnd, Math.Min(depth, 2)));
						break;
				}
			}

			var after = new JsonArray();
			foreach (var item in items) after.Add(item);
			return after;
		}

		/// <summary>Builds the (before, after) pair of a seed</summary>
		private static (JsonValue Before, JsonValue After) MakeCase(int seed, bool rootIsArray, CaseOptions options = default)
		{
			var rnd = new Gen(seed, options);
			JsonValue before, after;
			if (rootIsArray)
			{
				var b = GenArray(rnd, 3);
				before = b;
				after = MutateArray(rnd, b, 4);
			}
			else
			{
				var b = GenObject(rnd, 3);
				before = b;
				after = MutateObject(rnd, b, 4);
			}
			return options.NullKeys ? (before, after) : (StripNullKeys(before), StripNullKeys(after));
		}

		/// <summary>Removes the object keys that hold an explicit null, at any depth (null items inside arrays are kept)</summary>
		private static JsonValue StripNullKeys(JsonValue value)
		{
			switch (value)
			{
				case JsonObject o:
				{
					var res = new JsonObject();
					foreach (var kv in o)
					{
						if (kv.Value is JsonNull) continue;
						res[kv.Key] = StripNullKeys(kv.Value);
					}
					return res;
				}
				case JsonArray a:
				{
					var res = new JsonArray();
					for (int i = 0; i < a.Count; i++) res.Add(StripNullKeys(a[i]));
					return res;
				}
				default:
				{
					return value;
				}
			}
		}

		#endregion

		#region Comparison...

		/// <summary>Canonical text of a value, where a missing key and a null key are the same inside an object, and a null item is kept inside an array</summary>
		private static string Canon(JsonValue? value)
		{
			var sb = new StringBuilder();
			WriteCanon(sb, value);
			return sb.ToString();
		}

		private static void WriteCanon(StringBuilder sb, JsonValue? value)
		{
			switch (value)
			{
				case null:
				{ // a C# null slot is a bug
					sb.Append("<csnull>");
					break;
				}
				case JsonObject obj:
				{
					sb.Append('{');
					bool first = true;
					foreach (var key in obj.Keys.OrderBy(k => k, StringComparer.Ordinal))
					{
						var child = obj[key];
						if (child is null || child is JsonNull) continue;
						if (!first) sb.Append(',');
						first = false;
						sb.Append(JsonString.Return(key).ToJsonTextCompact()).Append(':');
						WriteCanon(sb, child);
					}
					sb.Append('}');
					break;
				}
				case JsonArray arr:
				{
					sb.Append('[');
					for (int i = 0; i < arr.Count; i++)
					{
						if (i > 0) sb.Append(',');
						var item = arr[i];
						if (ReferenceEquals(item, JsonNull.Missing)) sb.Append("<missing>");
						else WriteCanon(sb, item);
					}
					sb.Append(']');
					break;
				}
				case JsonNull:
				{
					sb.Append("null");
					break;
				}
				default:
				{
					sb.Append(value.ToJsonTextCompact());
					break;
				}
			}
		}

		private static JsonValue ShallowMutableCopy(JsonValue readOnly) => readOnly switch
		{
			JsonObject o => JsonObject.Copy(o, deep: false, readOnly: false),
			JsonArray a => JsonArray.Copy(a, deep: false, readOnly: false),
			_ => throw new InvalidOperationException(),
		};

		/// <summary>Applies a patch with the library reference implementation</summary>
		private static JsonValue ApplyReference(JsonValue target, JsonValue patch, bool deepCopy = false)
		{
			if (patch is JsonObject p)
			{
				switch (target)
				{
					case JsonObject o: o.ApplyPatch(p, deepCopy); return o;
					case JsonArray a: a.ApplyPatch(p, deepCopy); return a;
				}
				throw new InvalidOperationException("Cannot patch a " + target.Type);
			}
			// an array patch is a plain replacement
			return patch.Copy();
		}

		private static string Describe(int seed, bool rootIsArray, JsonValue before, JsonValue after, JsonValue? patch, string what, Exception? error = null)
		{
			return $"seed={seed} root={(rootIsArray ? "array" : "object")} [{what}]{(error != null ? " threw " + error.GetType().Name + ": " + error.Message : "")}\n  before: {Canon(before)}\n  after : {Canon(after)}\n  patch : {patch?.ToJsonTextCompact()}";
		}

		private static void AssertNoFailures(List<string> failures, int total)
		{
			if (failures.Count == 0) return;
			Assert.Fail($"{failures.Count} of {total} cases failed. First failures:\n" + string.Join("\n", failures.Take(3)));
		}

		#endregion

		#region Round trip...

		/// <summary>Checks all the round-trip variants of one case, and returns the failures</summary>
		private static void CheckRoundTrip(int seed, bool rootIsArray, List<string> failures, CaseOptions options = default)
		{
			var (before, after) = MakeCase(seed, rootIsArray, options);
			string expected = Canon(after);
			string beforeCanon = Canon(before);

			void Check(string what, Func<JsonValue> run)
			{
				try
				{
					var result = run();
					var actual = Canon(result);
					if (actual != expected)
					{
						failures.Add(Describe(seed, rootIsArray, before, after, null, what) + "\n  actual: " + actual);
						return;
					}
					// the result must be convertible to a read-only value
					var ro = result.ToReadOnly();
					if (Canon(ro) != expected) failures.Add(Describe(seed, rootIsArray, before, after, null, what + " ToReadOnly changed the value") + "\n  actual: " + Canon(ro));
				}
				catch (Exception e)
				{
					failures.Add(Describe(seed, rootIsArray, before, after, null, what, e));
				}
			}

			JsonValue Compute(JsonValue b, JsonValue a, bool deepCopy, bool readOnly) => b is JsonObject bo ? bo.ComputePatch((JsonObject) a, deepCopy, readOnly) : ((JsonArray) b).ComputePatch((JsonArray) a, deepCopy, readOnly);

			// mutable input and mutable patch
			Check("mutable", () =>
			{
				var target = before.Copy();
				var patch = Compute(target, after, false, false);
				var patchCanon = Canon(patch);
				var result = ApplyReference(target, patch);
				if (Canon(patch) != patchCanon) throw new InvalidOperationException("ApplyPatch modified the patch");
				return result;
			});

			// the same document read-only, converted back to mutable
			Check("read-only to mutable", () =>
			{
				var ro = before.ToReadOnly();
				var patch = Compute(ro, after, false, true);
				var result = ApplyReference(ro.ToMutable(), patch);
				if (Canon(ro) != beforeCanon) throw new InvalidOperationException("the read-only source was modified");
				return result;
			});

			// a mutable root over read-only children, which the patch must clone before changing them
			Check("mutable root over read-only children", () =>
			{
				var ro = before.ToReadOnly();
				var target = ShallowMutableCopy(ro);
				var patch = Compute(target, after, false, true);
				var result = ApplyReference(target, patch);
				if (Canon(ro) != beforeCanon) throw new InvalidOperationException("the read-only children were modified");
				return result;
			});

			// deep copy on both sides, and the result must not alias the 'after' document
			Check("deep copy", () =>
			{
				var target = before.Copy();
				var patch = Compute(target, after, true, false);
				var result = ApplyReference(target, patch, deepCopy: true);
				if (Canon(after) != expected) throw new InvalidOperationException("the after document was modified");
				return result;
			});
		}

		private static void CheckTextRoundTrip(int seed, bool rootIsArray, List<string> failures, CaseOptions options = default)
		{
			var (before, after) = MakeCase(seed, rootIsArray, options);
			JsonValue? patch = null;
			try
			{
				patch = before is JsonObject bo ? bo.ComputePatch((JsonObject) after, false, true) : ((JsonArray) before).ComputePatch((JsonArray) after, false, true);
				var text = patch.ToJsonTextCompact();
				var parsed = CrystalJson.Parse(text);
				if (Canon(parsed) != Canon(patch))
				{
					failures.Add(Describe(seed, rootIsArray, before, after, patch, "patch changed by the text round trip") + "\n  parsed: " + Canon(parsed));
					return;
				}

				var result = ApplyReference(before.Copy(), parsed);
				if (Canon(result) != Canon(after)) failures.Add(Describe(seed, rootIsArray, before, after, patch, "text round trip") + "\n  actual: " + Canon(result));
				result.ToReadOnly();
			}
			catch (Exception e)
			{
				failures.Add(Describe(seed, rootIsArray, before, after, patch, "text round trip", e));
			}
		}

		[Test]
		[TestCase(false)]
		[TestCase(true)]
		public void Test_Patch_RoundTrip(bool rootIsArray)
		{
			var failures = new List<string>();
			for (int i = 0; i < CaseCount; i++)
			{
				CheckRoundTrip(BaseSeed + i, rootIsArray, failures);
			}
			AssertNoFailures(failures, CaseCount);
		}

		[Test]
		[TestCase(false)]
		[TestCase(true)]
		public void Test_Patch_RoundTrip_Through_Text(bool rootIsArray)
		{
			var failures = new List<string>();
			for (int i = 0; i < CaseCount; i++)
			{
				CheckTextRoundTrip(BaseSeed + 10_000 + i, rootIsArray, failures);
			}
			AssertNoFailures(failures, CaseCount);
		}

		[Test]
		[TestCase(false)]
		[TestCase(true)]
		public void Test_Patch_RoundTrip_Scalar_Type_Changes(bool rootIsArray)
		{
			var failures = new List<string>();
			var options = new CaseOptions(ScalarTypeChanges: true);
			for (int i = 0; i < CaseCount; i++)
			{
				CheckRoundTrip(BaseSeed + 30_000 + i, rootIsArray, failures, options);
				CheckTextRoundTrip(BaseSeed + 30_000 + i, rootIsArray, failures, options);
			}
			AssertNoFailures(failures, CaseCount);
		}

		[Test]
		[TestCase(false)]
		[TestCase(true)]
		public void Test_MutableJsonValue_Object_Over_Non_Object(bool rootIsArray)
		{
			var failures = new List<string>();
			var options = new CaseOptions(ObjectOverNonObject: true);
			for (int i = 0; i < CaseCount; i++)
			{
				CheckDifferential(BaseSeed + 50_000 + i, rootIsArray, failures, options);
			}
			AssertNoFailures(failures, CaseCount);
		}

		[Test]
		[TestCase(false)]
		[TestCase(true)]
		public void Test_Patch_RoundTrip_Explicit_Null_Keys(bool rootIsArray)
		{
			var failures = new List<string>();
			var options = new CaseOptions(NullKeys: true);
			for (int i = 0; i < CaseCount; i++)
			{
				CheckRoundTrip(BaseSeed + 40_000 + i, rootIsArray, failures, options);
				CheckDifferential(BaseSeed + 40_000 + i, rootIsArray, failures, options);
			}
			AssertNoFailures(failures, CaseCount);
		}

		#endregion

		#region Differential: MutableJsonValue versus JsonObject / JsonArray...

		private static JsonValue Wrap(JsonValue child) => new JsonObject { ["id"] = JsonString.Return("x"), ["child"] = child };

		/// <summary>Replays the changes recorded by a context on a copy of the original document, the way a remote reader applies them</summary>
		private static JsonValue Replay(JsonValue original, MutableJsonValueFacts.FakeMutableContext ctx)
		{
			var result = original.Copy();
			foreach (var (op, path, arg) in ctx.Changes)
			{
				var segments = path.GetSegments();
				if (segments.Count == 0)
				{
					result = ReplayOp(op, result, arg);
					continue;
				}

				JsonValue parent = result;
				for (int i = 0; i < segments.Count - 1; i++) parent = GetChild(parent, segments[i]);
				var last = segments[^1];
				switch (op)
				{
					case "delete":
					{
						if (parent is not JsonObject o) throw new InvalidOperationException($"delete at {path} on a {parent.Type}");
						o.Remove(last.Name.ToString());
						break;
					}
					case "update":
					case "patch":
					{
						SetChild(parent, last, ReplayOp(op, GetChild(parent, last), arg));
						break;
					}
					default:
					{
						throw new InvalidOperationException($"unexpected {op} at {path}");
					}
				}
			}
			return result;
		}

		private static JsonValue ReplayOp(string op, JsonValue current, JsonValue? arg)
		{
			if (arg is null) throw new InvalidOperationException($"{op} without argument");
			if (op == "update") return arg.Copy();
			if (op != "patch") throw new InvalidOperationException($"unexpected {op}");
			if (arg is not JsonObject p) return arg.Copy();
			if (current is JsonArray a && p.ContainsKey("__patch")) { a.ApplyPatch(p); return a; }
			if (current is JsonObject o) { o.ApplyPatch(p); return o; }
			// a patch on a node that does not exist yet creates it
			var created = new JsonObject();
			created.ApplyPatch(p);
			return created;
		}

		private static JsonValue GetChild(JsonValue parent, JsonPathSegment segment)
		{
			if (segment.IsIndex() && parent is JsonArray a)
			{
				int idx = segment.Index!.Value.Value;
				return idx < a.Count ? a[idx] : JsonNull.Missing;
			}
			if (parent is JsonObject o)
			{
				var name = segment.Name.ToString();
				return o.ContainsKey(name) ? o[name] : JsonNull.Missing;
			}
			throw new InvalidOperationException($"cannot read child {segment} of a {parent.Type}");
		}

		private static void SetChild(JsonValue parent, JsonPathSegment segment, JsonValue value)
		{
			if (segment.IsIndex() && parent is JsonArray a)
			{
				int idx = segment.Index!.Value.Value;
				while (a.Count <= idx) a.Add(JsonNull.Null);
				a[idx] = value;
				return;
			}
			if (parent is JsonObject o)
			{
				o[segment.Name.ToString()] = value;
				return;
			}
			throw new InvalidOperationException($"cannot write child {segment} of a {parent.Type}");
		}

		private static void CheckDifferential(int seed, bool rootIsArray, List<string> failures, CaseOptions options = default)
		{
			var (before, after) = MakeCase(seed, rootIsArray, options);
			var roBefore = before.ToReadOnly();
			var patch = roBefore is JsonObject bo ? bo.ComputePatch((JsonObject) after, false, true) : ((JsonArray) roBefore).ComputePatch((JsonArray) after, false, true);

			// reference results from the object model
			string refRoot = Canon(ApplyReference(before.Copy(), patch));
			var wrappedBefore = Wrap(before.Copy()).ToReadOnly();
			var wrappedPatch = new JsonObject { ["child"] = patch };
			var refNestedValue = ApplyReference(Wrap(before.Copy()), wrappedPatch);
			string refNested = Canon(refNestedValue);
			string refChild = Canon(((JsonObject) refNestedValue)["child"]);

			void Check(string what, string expected, Func<string> run)
			{
				try
				{
					var actual = run();
					if (actual != expected) failures.Add(Describe(seed, rootIsArray, before, after, patch, what) + "\n  expected: " + expected + "\n  actual  : " + actual);
				}
				catch (Exception e)
				{
					failures.Add(Describe(seed, rootIsArray, before, after, patch, what, e));
				}
			}

			// root nodes only accept an object patch (an array patch is a plain replacement and goes through the parent)
			if (patch is JsonObject objPatch)
			{
				Check("untracked root, read-only source", refRoot, () =>
				{
					var root = MutableJsonValue.Untracked(roBefore);
					root.ApplyPatch(objPatch);
					var json = root.ToJsonValue();
					json.ToReadOnly();
					return Canon(json);
				});

				Check("untracked root, mutable source", refRoot, () =>
				{
					var root = MutableJsonValue.Untracked(before.Copy());
					root.ApplyPatch(objPatch);
					return Canon(root.ToJsonValue());
				});

				Check("tracked root", refRoot, () =>
				{
					var ctx = new MutableJsonValueFacts.FakeMutableContext();
					var root = ctx.FromJson(roBefore);
					root.ApplyPatch(objPatch);
					var json = root.ToJsonValue();
					json.ToReadOnly();
					return Canon(json);
				});

				Check("tracked root, replayed changes", refRoot, () =>
				{
					var ctx = new MutableJsonValueFacts.FakeMutableContext();
					var root = ctx.FromJson(roBefore);
					root.ApplyPatch(objPatch);
					return Canon(Replay(roBefore, ctx));
				});

				Check("tracked root, a real change is recorded", refRoot, () =>
				{
					var ctx = new MutableJsonValueFacts.FakeMutableContext();
					var root = ctx.FromJson(roBefore);
					root.ApplyPatch(objPatch);
					if (Canon(before) != Canon(after) && !ctx.HasMutations) throw new InvalidOperationException("the context recorded no change");
					return refRoot;
				});
			}

			Check("untracked child of a parent", refNested, () =>
			{
				var root = MutableJsonValue.Untracked(wrappedBefore);
				root.ApplyPatch(wrappedPatch);
				var json = root.ToJsonValue();
				json.ToReadOnly();
				return Canon(json);
			});

			Check("tracked child of a parent", refNested, () =>
			{
				var ctx = new MutableJsonValueFacts.FakeMutableContext();
				var root = ctx.FromJson(wrappedBefore);
				root.ApplyPatch(wrappedPatch);
				var json = root.ToJsonValue();
				json.ToReadOnly();
				return Canon(json);
			});

			Check("tracked child of a parent, replayed changes", refNested, () =>
			{
				var ctx = new MutableJsonValueFacts.FakeMutableContext();
				var root = ctx.FromJson(wrappedBefore);
				root.ApplyPatch(wrappedPatch);
				return Canon(Replay(wrappedBefore, ctx));
			});

			Check("tracked child of a parent, read through the child node", refChild, () =>
			{
				var ctx = new MutableJsonValueFacts.FakeMutableContext();
				var root = ctx.FromJson(wrappedBefore);
				root.ApplyPatch(wrappedPatch);
				return Canon(root["child"].ToJsonValue());
			});
		}

		[Test]
		[TestCase(false)]
		[TestCase(true)]
		public void Test_MutableJsonValue_Matches_ObjectModel(bool rootIsArray)
		{
			var failures = new List<string>();
			for (int i = 0; i < CaseCount; i++)
			{
				CheckDifferential(BaseSeed + 20_000 + i, rootIsArray, failures);
			}
			AssertNoFailures(failures, CaseCount);
		}

		#endregion

		#region Soak and reproduction...

		/// <summary>Runs every property on many more seeds, starting from a random base. The base is logged so a failure can be replayed.</summary>
		[Test, Explicit("Soak test with a random base seed")]
		public void Test_Soak()
		{
			int baseSeed = Random.Shared.Next(1, int.MaxValue - 200_000);
			Log($"base seed: {baseSeed}");
			var failures = new List<string>();
			for (int i = 0; i < 20_000; i++)
			{
				foreach (var rootIsArray in new[] { false, true })
				{
					CheckRoundTrip(baseSeed + i, rootIsArray, failures);
					CheckDifferential(baseSeed + i, rootIsArray, failures);
				}
			}
			AssertNoFailures(failures, 40_000);
		}

		/// <summary>Replays one seed reported by a failure of another test</summary>
		[Test, Explicit("Set the seed of a failure, then run")]
		[TestCase(BaseSeed, false)]
		public void Test_Reproduce_Seed(int seed, bool rootIsArray)
		{
			var failures = new List<string>();
			CheckRoundTrip(seed, rootIsArray, failures);
			CheckDifferential(seed, rootIsArray, failures);
			AssertNoFailures(failures, 1);
		}

		#endregion

	}

}
