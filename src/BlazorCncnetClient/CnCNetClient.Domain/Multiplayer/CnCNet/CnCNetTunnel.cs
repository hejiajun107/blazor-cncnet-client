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

        /// <summary>规范化后的端口下限（低于此值视为隧道返回的无效编号）。</summary>
        private const int MIN_VALID_PORT = 1024;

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
        /// Gets a list of player ports to use from a specific V2 tunnel server.
        /// </summary>
        /// <remarks>
        /// 隧道服务按有符号 16 位序列化端口（实测多个节点会返回 -896 这类负数），
        /// 这里统一还原为 0..65535 的合法端口，并丢弃非法与重复的编号——
        /// 否则负数端口会被原样写进 START 与 spawn.ini，重复编号会让两名玩家抢同一隧道端口。
        /// </remarks>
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

                data = data.Replace("[", String.Empty);
                data = data.Replace("]", String.Empty);

                string[] portIDs = data.Split(',');
                List<int> playerPorts = new List<int>();
                HashSet<int> allocated = new HashSet<int>();

                foreach (string _port in portIDs)
                {
                    if (!int.TryParse(_port.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw))
                    {
                        Logger.Log($"Ignored malformed port entry \"{_port}\" from tunnel {Name}");
                        continue;
                    }

                    int port = raw & 0xFFFF;

                    if (port < MIN_VALID_PORT)
                    {
                        Logger.Log($"Ignored out-of-range port {raw} (normalized {port}) from tunnel {Name}");
                        continue;
                    }

                    if (!allocated.Add(port))
                    {
                        Logger.Log($"Ignored duplicate port {port} from tunnel {Name}");
                        continue;
                    }

                    playerPorts.Add(port);
                    Logger.Log($"Added port {port}" + (raw != port ? $" (raw {raw})" : string.Empty));
                }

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
