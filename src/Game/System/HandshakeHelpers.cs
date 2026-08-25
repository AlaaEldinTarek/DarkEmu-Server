///////////////////////////////////////////////////////////////////////////
// Small math helpers for the Silkroad handshake key exchange (modular
// exponentiation + key-derivation transform). Independently implemented
// from the publicly-known protocol shape.
///////////////////////////////////////////////////////////////////////////
using System;

namespace DarkEmu_GameServer
{
    public partial class Systems
    {
        public static class HandshakeHelpers
        {
            public static uint PowMod(uint g, uint x, uint p)
            {
                long r = 1;
                long m = g;

                if (x == 0) return 1;

                while (x != 0)
                {
                    if ((x & 1) > 0) r = m * r % p;
                    x >>= 1;
                    m = m * m % p;
                }

                return (uint)r;
            }

            public static void KeyTransformValue(byte[] value, uint key, byte keyByte)
            {
                value[0] ^= (byte)(value[0] + ((key >> 00) & 0xFF) + keyByte);
                value[1] ^= (byte)(value[1] + ((key >> 08) & 0xFF) + keyByte);
                value[2] ^= (byte)(value[2] + ((key >> 16) & 0xFF) + keyByte);
                value[3] ^= (byte)(value[3] + ((key >> 24) & 0xFF) + keyByte);

                value[4] ^= (byte)(value[4] + ((key >> 00) & 0xFF) + keyByte);
                value[5] ^= (byte)(value[5] + ((key >> 08) & 0xFF) + keyByte);
                value[6] ^= (byte)(value[6] + ((key >> 16) & 0xFF) + keyByte);
                value[7] ^= (byte)(value[7] + ((key >> 24) & 0xFF) + keyByte);
            }

            public static byte[] GetKey(uint a, uint b)
            {
                byte[] result = new byte[8];
                Array.Copy(BitConverter.GetBytes(a), 0, result, 0, 4);
                Array.Copy(BitConverter.GetBytes(b), 0, result, 4, 4);
                return result;
            }
        }
    }
}
