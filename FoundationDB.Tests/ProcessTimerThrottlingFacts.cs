#region Copyright (c) 2023-2026 SnowBank SAS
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

namespace FoundationDB.Client.Tests
{
	using System.Runtime.InteropServices;
	using FoundationDB.Client.Native;

	/// <summary>The start of the client makes Windows 11 respect the timer resolution of a process without a visible window</summary>
	[TestFixture]
	[Category("Fdb-Client-Live")]
	[NonParallelizable]
	public class ProcessTimerThrottlingFacts : FdbTest
	{

		private const uint TIMER = ProcessTimerThrottling.IgnoreTimerResolution;

		/// <summary>PROCESS_POWER_THROTTLING_EXECUTION_SPEED: a policy that belongs to the application</summary>
		private const uint SPEED = 0x1;

		private ProcessTimerThrottling.State Before;

		protected override void OnBeforeEachTest()
		{
			base.OnBeforeEachTest();
			Assume.That(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "The policy only exists on Windows.");
			Assume.That(ProcessTimerThrottling.TryRead(out this.Before), "This version of Windows does not have power throttling policies.");
			Assume.That(ProcessTimerThrottling.TryWrite(TIMER, 0), "This version of Windows does not have the policy for the timer resolution.");
		}

		protected override void OnAfterEachTest()
		{
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) ProcessTimerThrottling.TryWrite(this.Before.ControlMask, this.Before.StateMask);
			base.OnAfterEachTest();
		}

		private static (uint Control, uint State) Read()
		{
			Assert.That(ProcessTimerThrottling.TryRead(out var state), Is.True);
			return (state.ControlMask, state.StateMask);
		}

		[Test]
		public void Test_Start_Makes_Windows_Respect_The_Timer_Resolution()
		{
			// the client starts once per process, before the first test
			Assert.That(Fdb.Options.AllowTimerThrottling, Is.False, "Default value");
			Assert.That(this.Before.ControlMask & TIMER, Is.EqualTo(TIMER), "The process controls the policy");
			Assert.That(this.Before.StateMask & TIMER, Is.Zero, "The policy is disabled");
		}

		[Test]
		public void Test_Disable_Takes_Control_Of_The_Policy()
		{
			Assert.That(ProcessTimerThrottling.TryWrite(0, 0), Is.True);

			Assert.That(ProcessTimerThrottling.TryDisable(), Is.True);
			Assert.That(Read(), Is.EqualTo((TIMER, 0u)));
		}

		[Test]
		public void Test_Disable_Preserves_The_Other_Policies_Of_The_Application()
		{
			Assert.That(ProcessTimerThrottling.TryWrite(SPEED, SPEED), Is.True);

			Assert.That(ProcessTimerThrottling.TryDisable(), Is.True);
			Assert.That(Read(), Is.EqualTo((SPEED | TIMER, SPEED)));
		}

		[Test]
		public void Test_Disable_Preserves_The_Choice_Of_The_Application()
		{
			Assert.That(ProcessTimerThrottling.TryWrite(TIMER, TIMER), Is.True);

			Assert.That(ProcessTimerThrottling.TryDisable(), Is.True);
			Assert.That(Read(), Is.EqualTo((TIMER, TIMER)));
		}

	}

}
