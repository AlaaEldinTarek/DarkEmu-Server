///////////////////////////////////////////////////////////////////////////
// Copyright (C) <2011>  <DarkEmu>
// HOMEPAGE: WWW.XFSGAMES.COM.AR
///////////////////////////////////////////////////////////////////////////
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LoginServer
{
    public partial class Systems
    {
        // SERVER_GATEWAY_PATCH_RESPONSE (0xA100): always report "up to date" (single
        // byte 0x01) rather than a version mismatch, since DarkEmu doesn't track a
        // real patch/file-manifest system - clients that report any version are let
        // through. The client's own reported version (if any) is still parsed and
        // stored on the connection.
        public void Patch()
        {
            try
            {
                PacketReader reader = new PacketReader(PacketInformation.buffer);
                try
                {
                    if (reader.Text() == "SR_Client")
                    {
                        client.Version = reader.Int32();
                    }
                }
                catch (Exception) { }
                reader.Close();

                PacketWriter writer = new PacketWriter();
                writer.Create(0xA100);
                writer.Byte(0x01); // up to date
                client.Send(writer.GetBytes());
            }
            catch (Exception)
            {
            }
        }
    }
}