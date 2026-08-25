///////////////////////////////////////////////////////////////////////////
// Real Silkroad handshake (Diffie-Hellman key exchange + challenge/response),
// server side. Mirrors LoginServer/Utility/Handshake.cs - GameServer has its
// own, separate networking framework (not shared with LoginServer), so this
// needs its own copy. See that file for the full rationale.
///////////////////////////////////////////////////////////////////////////
using System;
using System.Security.Cryptography;
using Framework;

namespace DarkEmu_GameServer
{
    public enum HandshakeState
    {
        None,
        WaitChallenge,
        WaitAccept,
        Completed,
    }

    public partial class Systems
    {
        public static class Handshake
        {
            private const ushort HANDSHAKE = 0x5000;
            private const ushort HANDSHAKE_ACCEPT = 0x9000;
            private const byte OPTION_KEY_EXCHANGE = 8;
            private const byte OPTION_KEY_CHALLENGE = 16;

            private static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

            private static uint RandomUInt31()
            {
                var bytes = new byte[4];
                Rng.GetBytes(bytes);
                uint v = BitConverter.ToUInt32(bytes, 0) & 0x7FFFFFFF;
                return v == 0 ? 1u : v;
            }

            public static void SendBegin(Client client)
            {
                client.HsGenerator = RandomUInt31();
                client.HsPrime = RandomUInt31();
                client.HsLocalPrivate = RandomUInt31();
                client.HsLocalPublic = HandshakeHelpers.PowMod(client.HsGenerator, client.HsLocalPrivate, client.HsPrime);
                client.HsKey = new byte[8];
                Rng.GetBytes(client.HsKey);

                var pw = new PacketWriter();
                pw.Create(HANDSHAKE);
                pw.Byte(OPTION_KEY_EXCHANGE);
                pw.AddBuffer(client.HsKey);
                pw.DWord(client.HsGenerator);
                pw.DWord(client.HsPrime);
                pw.DWord(client.HsLocalPublic);

                client.HsState = HandshakeState.WaitChallenge;
                client.Send(pw.GetBytes());
            }

            public static void HandlePacket(Decode de, Client client)
            {
                if (de.opcode == HANDSHAKE && client.HsState == HandshakeState.WaitChallenge)
                {
                    HandleChallengeResponse(de, client);
                }
                else if (de.opcode == HANDSHAKE_ACCEPT && client.HsState == HandshakeState.WaitAccept)
                {
                    client.HsState = HandshakeState.Completed;
                }
            }

            private static void HandleChallengeResponse(Decode de, Client client)
            {
                var reader = new PacketReader(de.buffer);
                uint remotePublic = reader.UInt32();
                byte[] remoteChallenge = new byte[8];
                for (int i = 0; i < 8; i++) remoteChallenge[i] = reader.Byte();
                reader.Close();

                client.HsRemotePublic = remotePublic;
                uint commonSecret = HandshakeHelpers.PowMod(remotePublic, client.HsLocalPrivate, client.HsPrime);

                var key = HandshakeHelpers.GetKey(client.HsLocalPublic, remotePublic);
                HandshakeHelpers.KeyTransformValue(key, commonSecret, (byte)(commonSecret & 3));
                var tempCipher = new Blowfish(key);
                tempCipher.DecryptBlock(remoteChallenge, 0);

                var expected = HandshakeHelpers.GetKey(remotePublic, client.HsLocalPublic);
                HandshakeHelpers.KeyTransformValue(expected, commonSecret, (byte)(remotePublic & 7));

                bool match = true;
                for (int i = 0; i < 8; i++)
                    if (remoteChallenge[i] != expected[i]) match = false;

                if (!match)
                {
                    client.Disconnect(client.clientSocket);
                    return;
                }

                var challenge = HandshakeHelpers.GetKey(client.HsLocalPublic, remotePublic);
                HandshakeHelpers.KeyTransformValue(challenge, commonSecret, (byte)(client.HsLocalPublic & 7));
                tempCipher.EncryptBlock(challenge, 0);

                HandshakeHelpers.KeyTransformValue(client.HsKey, commonSecret, 3);

                var pw = new PacketWriter();
                pw.Create(HANDSHAKE);
                pw.Byte(OPTION_KEY_CHALLENGE);
                pw.AddBuffer(challenge);

                client.HsState = HandshakeState.WaitAccept;
                client.Send(pw.GetBytes());
            }
        }
    }
}
