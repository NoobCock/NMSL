using System;
using System.IO;
using System.Reflection;

namespace NMSL.Shared.Protocol
{
    /// <summary>
    /// Wire format: [int32 LE payload length][payload], payload = [byte MsgType][message body].
    /// Defaults to <see cref="GameCodec"/> (mod). When NMSL.Shared (platform) is loaded,
    /// its <c>Codec</c> static constructor rewires Encode/Decode to the full factory.
    /// </summary>
    public static class Framing
    {
        public const int MaxFrameSize = 64 * 1024 * 1024;

        private static Func<IMessage, byte[]> _encode = GameCodec.Encode;
        private static Func<byte[], IMessage> _decode = GameCodec.Decode;
        private static bool _platformProbed;

        /// <summary>Install full platform codec (called from NMSL.Shared.Codec static ctor).</summary>
        public static void UseCodec(Func<IMessage, byte[]> encode, Func<byte[], IMessage> decode)
        {
            if (encode == null || decode == null)
                throw new ArgumentNullException();
            _encode = encode;
            _decode = decode;
            _platformProbed = true;
        }

        public static void WriteMessage(Stream stream, IMessage message)
        {
            EnsurePlatformCodec();
            byte[] payload = _encode(message);
            byte[] frame = new byte[4 + payload.Length];
            frame[0] = (byte)(payload.Length & 0xFF);
            frame[1] = (byte)((payload.Length >> 8) & 0xFF);
            frame[2] = (byte)((payload.Length >> 16) & 0xFF);
            frame[3] = (byte)((payload.Length >> 24) & 0xFF);
            Buffer.BlockCopy(payload, 0, frame, 4, payload.Length);
            stream.Write(frame, 0, frame.Length);
            stream.Flush();
        }

        /// <summary>Blocking read of one message. Returns null on clean end-of-stream.</summary>
        public static IMessage ReadMessage(Stream stream)
        {
            EnsurePlatformCodec();
            byte[] lenBuf = new byte[4];
            if (!ReadExactly(stream, lenBuf, allowCleanEof: true))
                return null;
            int len = lenBuf[0] | (lenBuf[1] << 8) | (lenBuf[2] << 16) | (lenBuf[3] << 24);
            if (len <= 0 || len > MaxFrameSize)
                throw new InvalidDataException("Invalid frame length: " + len);
            byte[] payload = new byte[len];
            if (!ReadExactly(stream, payload, allowCleanEof: false))
                return null;
            return _decode(payload);
        }

        /// <summary>
        /// If the platform assembly is loaded in this process, force its Codec
        /// static ctor so Framing uses the full message factory.
        /// </summary>
        private static void EnsurePlatformCodec()
        {
            if (_platformProbed)
                return;
            _platformProbed = true;
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "NMSL.Shared")
                        continue;
                    Type t = asm.GetType("NMSL.Shared.Protocol.Codec");
                    if (t != null)
                        RuntimeHelpersRunClassConstructor(t);
                    break;
                }
            }
            catch
            {
                // mod-only process: keep GameCodec
            }
        }

        private static void RuntimeHelpersRunClassConstructor(Type t)
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle);
        }

        private static bool ReadExactly(Stream stream, byte[] buffer, bool allowCleanEof)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int read = stream.Read(buffer, offset, buffer.Length - offset);
                if (read <= 0)
                {
                    if (allowCleanEof && offset == 0)
                        return false;
                    throw new EndOfStreamException("Connection closed mid-frame.");
                }
                offset += read;
            }
            return true;
        }
    }
}
