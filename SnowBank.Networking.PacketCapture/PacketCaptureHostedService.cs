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

namespace SnowBank.Networking.PacketCapture
{
	using Microsoft.Extensions.Hosting;

	/// <summary>Starts the processing of captured packets when the host starts, and completes it when the host stops.</summary>
	/// <remarks>Without a running <see cref="PacketCaptureManager"/>, captured packets queue in memory and never reach a sink. This service runs in every host, a generic host included, so an application only calls <see cref="PacketCaptureDependencyInjectionExtensions.AddPacketCapture"/>.</remarks>
	internal sealed class PacketCaptureHostedService : IHostedService
	{

		public PacketCaptureHostedService(PacketCaptureManager manager)
		{
			this.Manager = manager;
		}

		private PacketCaptureManager Manager { get; }

		/// <inheritdoc />
		public Task StartAsync(CancellationToken cancellationToken)
		{
			if (this.Manager.Options.Enabled)
			{
				this.Manager.Start();
			}
			return Task.CompletedTask;
		}

		/// <inheritdoc />
		public Task StopAsync(CancellationToken cancellationToken)
		{
			// completes the queue: the packets already captured still reach the sinks
			this.Manager.PrepareShutdown();
			return Task.CompletedTask;
		}

	}

}
