///////////////////////////////////////////////////////////////////////////
// DarkEmu: Character listening
// Created by: http://www.xfsgames.com.ar
///////////////////////////////////////////////////////////////////////////

using System;
using Framework;

namespace DarkEmu_GameServer
{
    public partial class Systems
    {
        //Listening main uses a single packet only so we write our packet here
        public static byte[] CharacterListing(player p)
        {
            //Create new sql query to get all characters except fully deleted
            Systems.MsSQL ms = new Systems.MsSQL("SELECT TOP 4 * FROM character WHERE account='" + p.AccountName + "' AND deleted='0' OR account='" + p.AccountName + "' AND deleted ='1'");
            //Create new packet writer
            PacketWriter Writer = new PacketWriter();
            Writer.Create(Systems.SERVER_CHARACTERSCREEN);      // Select opcode
            Writer.Byte(2);                                     // Static byte 2
            Writer.Byte(1);                                     // Static byte 1
            Writer.Byte(ms.Count());                            // Byte Character Count
            //Create new sql data reader
            using (System.Data.SqlClient.SqlDataReader reader = ms.Read())
            {
                //While the reader is reading data from the database
                while (reader.Read())
                {
                    Writer.DWord(reader.GetInt32(3));           // DWord RefObjID (skin model)
                    Writer.Text(reader.GetString(2));           // String Name
                    //Real ("Global"-and-up) clients read an extra string here between Name and
                    //Scale that isn't in DarkEmu's original 2011 layout at all (RSBot's own author
                    //flagged it "what is this?" - nobody knows what it's for, so this always writes
                    //empty). Skipping it desyncs every field for the rest of this character's entry.
                    Writer.Text("");                            // String Unknown (real clients expect it, meaning is undocumented)
                    Writer.Byte(reader.GetByte(4));              // Byte Scale (skin volume)
                    Writer.Byte(reader.GetByte(5));             // Byte Level
                    Writer.LWord(reader.GetInt64(12));          // Long Experience
                    Writer.Word(reader.GetInt16(6));            // Word STR
                    Writer.Word(reader.GetInt16(7));            // Word INT
                    Writer.Word(reader.GetInt16(8));            // Attribute points
                    Writer.DWord(reader.GetInt32(14));          // DWord Skill points ("sp" column - also missing from the original layout)
                    Writer.DWord(reader.GetInt32(9));           // HP
                    Writer.DWord(reader.GetInt32(10));          // MP
                    //Region id - real clients expect this packed (xsect low byte, ysect high byte),
                    //also missing from the original layout.
                    Writer.Word((ushort)(reader.GetByte(16) | (reader.GetByte(17) << 8)));
                    //Set defnition for current time
                    DateTime CurrentTime = DateTime.Now;
                    //Subtract the current time with deletion time information
                    TimeSpan TIMESPAN = reader.GetDateTime(43) - DateTime.Now;
                    //If the character has been deleted but still sitting
                    if (reader.GetByte(42) == 1)
                    {
                        //Write state byte 1 for sitting
                        Writer.Byte(1);
                        //Display deletion time reamining
                        Writer.DWord((double)TIMESPAN.TotalMinutes);
                        //If time has expired delete the character
                        if (TIMESPAN.TotalMinutes <= 0)
                        {
                            //Note: There are more ways like full delete but if someone got deleted by someone else's action
                            //It will be easy to recover the character by changing the deletion byte in the database
                            //0 = Not deleted , 1 = Deletion in progress, 2 = Deleted

                            //Set deletion state so it wont be listed again.
                            Systems.MsSQL.UpdateData("UPDATE character SET deleted='2' Where id='" + reader.GetInt32(0) + "'");
                        }
                    }
                    //If not deleted
                    else
                    {
                        //State byte = 0 Standing
                        Writer.Byte(0);
                    }
                    //Last logout timestamp - also missing from the original layout, and DarkEmu
                    //doesn't track this anywhere; 0 is an honest "unknown" rather than a guess.
                    Writer.DWord(0);
                    //Guild membership - DarkEmu's schema has no per-character guild membership data
                    //available here, so this honestly reports "no guild" (0) rather than guessing;
                    //the rename-name flag must stay 0 too, since a nonzero flag tells the real client
                    //to read one more string field, and guessing that wrong would desync every
                    //character after this one.
                    Writer.Byte(0);                             // Byte Guild member class (0 = no guild)
                    Writer.Byte(0);                             // Byte Guild rename-required flag (0 = no trailing name field)
                    Writer.Byte(0);                             // Byte Academy member class
                    //Get normal equipped items upto slot 8 not in avatar slots
                    Function.Items.PrivateItemPacket(Writer, reader.GetInt32(0), 8, 0, false);
                    //Get avatar type items
                    Function.Items.PrivateItemPacket(Writer, reader.GetInt32(0), 5, 1, false);
                }
                //Jobtype information
                int jobinfo = Systems.MsSQL.GetDataInt("SELECT * FROM users WHERE id='" + p.AccountName + "'", "jobtype");
                Writer.Byte(Convert.ToByte(jobinfo));
            }
            ms.Close();
            //Return all bytes to the client
            return Writer.GetBytes();
        }
    }
}