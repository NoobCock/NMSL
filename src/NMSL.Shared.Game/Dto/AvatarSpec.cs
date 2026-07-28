using System.IO;
using NMSL.Shared.Protocol;

namespace NMSL.Shared.Dto
{
    /// <summary>
    /// Player avatar identity (v12). Procedural art is derived from Seed + Style;
    /// Seed 0 means "hash the username" on the client/mod.
    /// </summary>
    public struct AvatarSpec
    {
        /// <summary>Stable color/pattern seed. 0 = derive from username.</summary>
        public int Seed;

        /// <summary>Visual variant 0–7 (layout of bars/monogram weight).</summary>
        public byte Style;

        public const byte MaxStyle = 7;

        public static AvatarSpec Default
        {
            get { return new AvatarSpec { Seed = 0, Style = 0 }; }
        }

        /// <summary>v13: true when a custom uploaded image is stored on the server.</summary>
        public bool HasCustomImage;

        /// <summary>v13: bumps when the custom image is replaced (client cache bust).</summary>
        public int ImageRevision;

        public void Write(BinaryWriter w)
        {
            w.Write(Seed);
            w.Write(Style);
            w.Write(HasCustomImage);
            w.Write(ImageRevision);
        }

        public static AvatarSpec Read(BinaryReader r)
        {
            var a = new AvatarSpec
            {
                Seed = r.ReadInt32(),
                Style = r.ReadByte(),
            };
            // v13 fields (additive).
            if (r.BaseStream.Position < r.BaseStream.Length)
            {
                a.HasCustomImage = r.ReadBoolean();
                if (r.BaseStream.Position + 4 <= r.BaseStream.Length)
                    a.ImageRevision = r.ReadInt32();
            }
            return a;
        }

        /// <summary>Effective seed for drawing (never 0).</summary>
        public int EffectiveSeed(string username)
        {
            if (Seed != 0)
                return Seed;
            return HashName(username);
        }

        public static int HashName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return 1;
            unchecked
            {
                int h = 216613626;
                for (int i = 0; i < name.Length; i++)
                {
                    h ^= char.ToLowerInvariant(name[i]);
                    h *= 16777619;
                }
                return h == 0 ? 1 : h;
            }
        }

        public AvatarSpec Clamped()
        {
            var a = this;
            if (a.Style > MaxStyle)
                a.Style = MaxStyle;
            return a;
        }
    }
}
