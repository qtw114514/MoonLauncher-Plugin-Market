using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MoonLauncher.Core.Game.Bedrock.Auth
{
    public static class BedrockBridgeProtocol
    {
        public const string PipeNamePrefix = "BMCBL.XUser.";
        private const int HeaderSize = 80;
        private const int MaxPayloadSize = 256 * 1024;

        public static byte[] BuildFrame(int targetPid, byte[] payload)
        {
            if (payload == null || payload.Length == 0 || payload.Length > MaxPayloadSize)
            {
                throw new InvalidDataException("XUser session payload size is invalid.");
            }
            ulong issued = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            byte[] header = new byte[HeaderSize];
            byte[] magic = Encoding.ASCII.GetBytes("BMCBLXU1");
            Buffer.BlockCopy(magic, 0, header, 0, magic.Length);
            WriteUInt32Le(header, 8, 1);
            WriteUInt32Le(header, 12, (uint)targetPid);
            WriteUInt32Le(header, 16, (uint)Process.GetCurrentProcess().Id);
            WriteUInt64Le(header, 24, issued);
            WriteUInt64Le(header, 32, issued + 90);
            WriteUInt32Le(header, 40, (uint)payload.Length);
            using (var sha = SHA256.Create())
            {
                Buffer.BlockCopy(sha.ComputeHash(payload), 0, header, 48, 32);
            }
            byte[] frame = new byte[HeaderSize + payload.Length];
            Buffer.BlockCopy(header, 0, frame, 0, HeaderSize);
            Buffer.BlockCopy(payload, 0, frame, HeaderSize, payload.Length);
            return frame;
        }

        public static Task BeginPipeAsync(int processId, BedrockXUserSession session, CancellationToken cancellationToken)
        {
            if (session == null)
            {
                throw new ArgumentNullException(nameof(session));
            }
            byte[] payload = session.ToUtf8JsonBytes();
            if (payload.Length == 0 || payload.Length > MaxPayloadSize)
            {
                throw new InvalidDataException("XUser session payload size is invalid.");
            }
            var pipe = new NamedPipeServerStream(
                PipeNamePrefix + processId,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.WriteThrough);
            return ServePipeCoreAsync(pipe, processId, payload, cancellationToken);
        }

        private static async Task ServePipeCoreAsync(NamedPipeServerStream pipe, int processId, byte[] payload, CancellationToken cancellationToken)
        {
            try
            {
                using (cancellationToken.Register(delegate
                {
                    try { pipe.Dispose(); } catch { }
                }))
                {
                    await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                byte[] frame = BuildFrame(processId, payload);
                byte[] header = new byte[HeaderSize];
                Buffer.BlockCopy(frame, 0, header, 0, HeaderSize);
                await pipe.WriteAsync(header, 0, header.Length).ConfigureAwait(false);
                await pipe.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
                await pipe.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                pipe.Dispose();
            }
        }

        private static void WriteUInt32Le(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static void WriteUInt64Le(byte[] buffer, int offset, ulong value)
        {
            for (int i = 0; i < 8; i++)
            {
                buffer[offset + i] = (byte)(value >> (8 * i));
            }
        }
    }
}
