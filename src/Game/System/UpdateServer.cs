using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Framework;
using DarkEmu_GameServer.Network;

namespace DarkEmu_GameServer
{
    public partial class Systems
    {

        /////////////////////////////////////////////////////////////////////////////////
        // Update Serverinfo
        /////////////////////////////////////////////////////////////////////////////////
        public static void UpdateServerInfo(byte bStatus)
        {
            foreach (KeyValuePair<int, Systems.SRX_Serverinfo> LS in Systems.LSList)
            {
                try
                {
                    byte[] tBuf = Systems.IPC.PacketResponseServerInfo(Servers.IPCPort, bStatus, (UInt16)Systems.maxSlots, (UInt16)Systems.clients.Count, (UInt16)DarkEmu_GameServer.Global.Versions.clientVersion);
                    Servers.IPCenCode(ref tBuf, LS.Value.code);
                    Systems.IPC.Send(LS.Value.ip, LS.Value.ipcport, tBuf);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[IPC] Error informing LoginServer {0}:{1}> {2}", LS.Value.ip, LS.Value.ipcport, ex);
                }
            }
        }

        public static void UpdateServerInfo()
        {
            UpdateServerInfo(1);
        }
        /////////////////////////////////////////////////////////////////////////////////
        // Login user
        /////////////////////////////////////////////////////////////////////////////////
        // aPass is compared as-received (plaintext) by default. Some client builds
        // (e.g. the "Global" type) send SHA-256(password) instead of the plaintext
        // password for AGENT auth - pass hashed:true for those, and the DB's stored
        // plaintext password gets hashed server-side for the comparison instead.
        public static int LoginUser(string aID, ref string aPass, ref DarkEmu_GameServer.player aPlayer, bool localConnect, bool hashed = false)
        {
            //Console.WriteLine("Login User: {0} - {1}",aID,aPass);

            MsSQL ms = new MsSQL("SELECT * FROM users WHERE id='" + aID.Replace("'", "''") + "'");
            using (System.Data.SqlClient.SqlDataReader reader = ms.Read())
            {

                if (Systems.clients.Count>=Systems.maxSlots)
                {
                    ms.Close();
                    return 2; // crowded
                }

                while (reader.Read())
                {
                    if (reader.GetString(1).ToLower() == aID.ToLower()) // id
                    {
                        string dbPassword = reader.GetString(2);
                        string suppliedPassword = hashed ? Sha256Hex(dbPassword) : dbPassword;
                        if (suppliedPassword != aPass)
                            return 1; // wrong password

                        if (reader.GetByte(3) == 1) // online
                        {
                            ms.Close();
                            return 3; // already online
                        }

                        if (reader.GetInt32(5) == 1) // banned
                        {
                            aPass = reader.GetString(4);
                            ms.Close();
                            return 4; // banned
                        }

                        if (aPlayer == null && localConnect) MsSQL.UpdateData("UPDATE users SET online=1 WHERE userid='" + reader.GetInt32(0) + "'");
                        aPlayer = new player();
                        aPlayer.AccountName = aID;
                        aPlayer.Password = dbPassword;
                        aPlayer.ID = reader.GetInt32(0);
                        aPlayer.pGold = reader.GetInt64(7);
                        aPlayer.Silk = reader.GetInt32(6);
                        aPlayer.SilkPrem = reader.GetInt32(9);
                        aPlayer.wSlots = reader.GetByte(11);
                        ms.Close();
                        //Console.WriteLine("Login..!!");
                        return 0;
                    }
                }
            }
            ms.Close();
            return 1; // not found
        }

        private static string Sha256Hex(string value)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }
    }
}
