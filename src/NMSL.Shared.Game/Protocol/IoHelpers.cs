using System.IO;

namespace NMSL.Shared.Protocol
{
    public static class IoHelpers
    {
        /// <summary>Writes a possibly-null string (null becomes empty).</summary>
        public static void WriteStr(this BinaryWriter w, string value)
        {
            w.Write(value ?? string.Empty);
        }

        public static void WriteBytes(this BinaryWriter w, byte[] data)
        {
            data = data ?? new byte[0];
            w.Write(data.Length);
            w.Write(data);
        }

        public static byte[] ReadByteArray(this BinaryReader r)
        {
            int len = r.ReadInt32();
            if (len < 0 || len > Framing.MaxFrameSize)
                throw new InvalidDataException("Invalid byte array length: " + len);
            return r.ReadBytes(len);
        }

        public static int ReadCount(this BinaryReader r, int max = 1000000)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > max)
                throw new InvalidDataException("Invalid collection count: " + count);
            return count;
        }
    }
}
