///////////////////////////////////////////////////////////////////////////
// Real Silkroad handshake (Diffie-Hellman key exchange + challenge/response),
// server side. DarkEmu originally just sent a bare "no options" handshake
// (Option=Disable) and skipped straight to plaintext packets - real game
// clients tolerate that, but protocol-correct libraries (e.g. Silkroad.Net,
// used by MYBot) don't. This performs the real exchange instead, matching
// the publicly-known shape of the protocol. Packets stay plaintext
// afterward (we only ever advertise the KeyExchange option, not
// Encryption/Checksum), which is all that's needed here - Silkroad.Net only
// decrypts a message if the wire's own Encrypted bit is set, which DarkEmu
// never sets.
///////////////////////////////////////////////////////////////////////////
using System;
using System.Security.Cryptography;

namespace LoginServer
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
                // Matches Silkroad.Net's own range (RandomNumberGenerator.GetInt32(1, int.MaxValue)):
                // keeps generator/prime/localPrivate under 2^31 so the PowMod multiplication
                // (m*r as a signed 64-bit long) can't overflow.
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

            // Called for any packet received from a client whose handshake isn't
            // Completed yet. Returns true once normal packet dispatch may resume.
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
                // Anything else received before the handshake completes is ignored -
                // a real client never sends game opcodes this early.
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
                    // Invalid challenge - don't complete the handshake, just drop the connection.
                    client.Disconnect(client.clientSocket);
                    return;
                }

                var challenge = HandshakeHelpers.GetKey(client.HsLocalPublic, remotePublic);
                HandshakeHelpers.KeyTransformValue(challenge, commonSecret, (byte)(client.HsLocalPublic & 7));
                tempCipher.EncryptBlock(challenge, 0);

                HandshakeHelpers.KeyTransformValue(client.HsKey, commonSecret, 3);
                // client.HsKey now holds the final session key (unused further here, since
                // DarkEmu keeps sending plaintext, but this completes the exchange for real).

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
