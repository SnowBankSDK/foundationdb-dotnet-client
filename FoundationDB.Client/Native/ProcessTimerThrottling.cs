#region Copyright (c) 2023-2027 SnowBank SAS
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

namespace FoundationDB.Client.Native
{

	/// <summary>Access to the policy that lets Windows 11 ignore the timer resolution requested by a process</summary>
	/// <remarks>
	/// <para>The network thread of the native client requests a resolution of 1 ms, and waits on a timer before most read versions.</para>
	/// <para>Windows 11 ignores this request a few seconds after the start of a process that has no visible window. The resolution is then 15.6 ms, and a transaction that runs alone takes about 15 ms longer.</para>
	/// </remarks>
	internal static class ProcessTimerThrottling
	{

		/// <summary>PROCESS_INFORMATION_CLASS.ProcessPowerThrottling</summary>
		private const int ProcessPowerThrottling = 4;

		/// <summary>PROCESS_POWER_THROTTLING_CURRENT_VERSION</summary>
		private const uint CurrentVersion = 1;

		/// <summary>PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION</summary>
		internal const uint IgnoreTimerResolution = 0x4;

		/// <summary>PROCESS_POWER_THROTTLING_STATE</summary>
		[StructLayout(LayoutKind.Sequential)]
		internal struct State
		{

			public uint Version;

			/// <summary>Policies that the process controls. Windows decides for the others.</summary>
			public uint ControlMask;

			/// <summary>Policies that are enabled, among the ones that the process controls</summary>
			public uint StateMask;

		}

		[DllImport("kernel32", ExactSpelling = true)]
		private static extern nint GetCurrentProcess();

		[DllImport("kernel32", ExactSpelling = true, SetLastError = true)]
		private static extern int GetProcessInformation(nint process, int informationClass, ref State information, int size);

		[DllImport("kernel32", ExactSpelling = true, SetLastError = true)]
		private static extern int SetProcessInformation(nint process, int informationClass, ref State information, int size);

		/// <summary>Reads the policies of the current process</summary>
		/// <returns><c>false</c> if this version of Windows does not have them</returns>
		internal static bool TryRead(out State state)
		{
			state = new State { Version = CurrentVersion };
			return GetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<State>()) != 0;
		}

		/// <summary>Changes the policies of the current process</summary>
		/// <returns><c>false</c> if this version of Windows does not support one of them</returns>
		internal static bool TryWrite(uint controlMask, uint stateMask)
		{
			var state = new State { Version = CurrentVersion, ControlMask = controlMask, StateMask = stateMask };
			return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<State>()) != 0;
		}

		/// <summary>Makes Windows respect the timer resolution requested by the current process, unless the application already chose a policy</summary>
		/// <returns><c>false</c> on another operating system, or on a version of Windows without this policy</returns>
		public static bool TryDisable()
		{
			if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;

			if (!TryRead(out var state)) return false;
			if ((state.ControlMask & IgnoreTimerResolution) != 0) return true;

			// a write replaces every policy: the ones that the application set must be written again
			return TryWrite(state.ControlMask | IgnoreTimerResolution, state.StateMask);
		}

	}

}
