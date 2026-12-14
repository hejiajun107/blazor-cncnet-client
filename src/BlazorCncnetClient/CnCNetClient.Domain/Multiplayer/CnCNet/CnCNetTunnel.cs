using CnCNetClient.Tools;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;

namespace CnCNetClient.Domain.Multiplayer.CnCNet
{
    /// <summary>
    /// A CnCNet tunnel server.
    /// </summary>
    public class CnCNetTunnel
    {
        private const int REQUEST_TIMEOUT = 10000; // In milliseconds
        private const int PING_TIMEOUT = 1000;

        public CnCNetTunnel() { }

        /// <summary>
        /// Parses a formatted string that contains the tunnel server's 
        /// information into a CnCNetTunnel instance.
        /// </summary>
        /// <param name="str">The string that contains the tunnel server's information.</param>
        /// <returns>A CnCNetTunnel instance parsed from the given string.</returns>
        public static CnCNetTunnel Parse(string str)
        {
            // For the format, check http://cncnet.org/master-list

            try
            {
                var tunnel = new CnCNetTunnel();
                string[] parts = str.Split(';');

                string address = parts[0];
                string[] detailedAddress = address.Split(new char[] { ':' });

                tunnel.Address = detailedAddress[0];

                if (!IPAddress.TryParse(tunnel.Address, out _))
                    throw new FormatException($"Invalid tunnel address '{tunnel.Address}'");

                tunnel.Port = int.Parse(detailedAddress[1]);
                tunnel.Country = parts[1];
                tunnel.CountryCode = parts[2];
                tunnel.Name = parts[3];
                tunnel.RequiresPassword = parts[4] != "0";
                tunnel.Clients = int.Parse(parts[5]);
                tunnel.MaxClients = int.Parse(parts[6]);
                int status = int.Parse(parts[7]);
                tunnel.Official = status == 2;
                if (!tunnel.Official)
                    tunnel.Recommended = status == 1;

                CultureInfo cultureInfo = CultureInfo.InvariantCulture;

                tunnel.Latitude = double.Parse(parts[8], cultureInfo);
                tunnel.Longitude = double.Parse(parts[9], cultureInfo);
                tunnel.Version = int.Parse(parts[10]);
                tunnel.Distance = double.Parse(parts[11], cultureInfo);

                return tunnel;
            }
            catch (Exception ex)
            {
                if (ex is FormatException || ex is OverflowException || ex is IndexOutOfRangeException)
                {
                    Logger.Log("Parsing tunnel information failed: " + ex.ToString() + Environment.NewLine + "Parsed string: " + str);
                    return null;
                }

                throw;
            }
        }

        public string Address { get; private set; }
        public int Port { get; private set; }
        public string Country { get; private set; }
        public string CountryCode { get; private set; }
        public string Name { get; private set; }
        public bool RequiresPassword { get; private set; }
        public int Clients { get; private set; }
        public int MaxClients { get; private set; }
        public bool Official { get; private set; }
        public bool Recommended { get; private set; }
        public double Latitude { get; private set; }
        public double Longitude { get; private set; }
        public int Version { get; private set; }
        public double Distance { get; private set; }
        public int PingInMs { get; set; } = -1;

        /// <summary>
        /// Updates this tunnel's metadata from another tunnel instance, preserving Address, Port, and existing PingInMs.
        /// </summary>
        internal void UpdateFrom(CnCNetTunnel updatedTunnel)
        {
            Country = updatedTunnel.Country;
            CountryCode = updatedTunnel.CountryCode;
            Name = updatedTunnel.Name;
            Clients = updatedTunnel.Clients;
            MaxClients = updatedTunnel.MaxClients;
            Official = updatedTunnel.Official;
            Recommended = updatedTunnel.Recommended;
            Version = updatedTunnel.Version;

            RequiresPassword = updatedTunnel.RequiresPassword;
            Latitude = updatedTunnel.Latitude;
            Longitude = updatedTunnel.Longitude;
            Distance = updatedTunnel.Distance;
        }

        /// <summary>
        /// 解析隧道服务返回的编号列表（形如 <c>[10639,-896,-28115]</c>）。
        /// </summary>
        /// <remarks>
        /// <para>隧道服务按有符号 16 位序列化编号：<c>-896</c> 与 <c>64640</c> 是同一个编号。
        /// 这里只把 <c>-32768..-1</c> 还原为 <c>32768..65535</c>，其余取值按原样使用。</para>
        /// <para>越界（&lt; -32768 或 &gt; 65535）、零、重复、无法解析的条目一律丢弃：
        /// 零端口无法绑定，重复编号会让两名玩家抢同一隧道端口。</para>
        /// </remarks>
        public static List<int> ParsePlayerPorts(string data)
        {
            var playerPorts = new List<int>();
            var allocated = new HashSet<int>();
            if (string.IsNullOrWhiteSpace(data))
                return playerPorts;

            foreach (string entry in data.Replace("[", string.Empty).Replace("]", string.Empty).Split(','))
            {
                if (!int.TryParse(entry.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw))
                {
                    Logger.Log($"Ignored malformed port entry \"{entry}\"");
                    continue;
                }

                if (raw < short.MinValue || raw > ushort.MaxValue)
                {
                    Logger.Log($"Ignored out-of-range port id {raw}");
                    continue;
                }

                int port = raw < 0 ? raw + (ushort.MaxValue + 1) : raw;

                if (port <= 0)
                {
                    Logger.Log($"Ignored invalid port {port} (raw {raw})");
                    continue;
                }

                if (!allocated.Add(port))
                {
                    Logger.Log($"Ignored duplicate port {port}");
                    continue;
                }

                playerPorts.Add(port);
                if (raw != port)
                    Logger.Log($"Normalized port id {raw} to {port}");
            }

            return playerPorts;
        }

        /// <summary>
        /// Gets a list of player ports to use from a specific V2 tunnel server.
        /// </summary>
        /// <returns>A list of player ports to use.</returns>
        public List<int> GetPlayerPortInfo(int playerCount)
        {
            try
            {
                Logger.Log($"Contacting tunnel at {Address}:{Port}");

                // Do not use https here as not supported by tunnels
                string addressString = $"http://{Address}:{Port}/request?clients={playerCount}";
                Logger.Log($"Downloading from {addressString}");

                string data = new TimedHttpClient(REQUEST_TIMEOUT).GetString(addressString);

                List<int> playerPorts = ParsePlayerPorts(data);
                foreach (int port in playerPorts)
                    Logger.Log($"Added port {port}");

                return playerPorts;
            }
            catch (Exception ex)
            {
                Logger.Log("Unable to connect to the specified tunnel server. Returned error message: " + ex.ToString());
            }

            return new List<int>();
        }

        public void UpdatePing()
        {
            using (Ping p = new Ping())
            {
                try
                {
                    PingReply reply = p.Send(IPAddress.Parse(Address), PING_TIMEOUT);
                    if (reply.Status == IPStatus.Success)
                        PingInMs = Convert.ToInt32(reply.RoundtripTime);
                }
                catch (PingException ex)
                {
                    Logger.Log($"Caught an exception when pinging {Name} tunnel server: {ex.ToString()}");
                }
            }
        }
    }
}
