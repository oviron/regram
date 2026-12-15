//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Td.Api;
using Windows.Networking.Connectivity;

namespace Telegram.Services
{
    public interface INetworkService
    {
        void Reconnect();

        /// <summary>
        /// Null until the first update has run. A client attached before then is sent the type by
        /// that update.
        /// </summary>
        NetworkType Type { get; }
        bool IsMetered { get; }

        void Attach(IClientService client);
        void Detach(IClientService client);
    }

    public partial class NetworkService : INetworkService
    {
        private readonly object _lock = new();
        private readonly object _updateLock = new();
        private readonly List<IClientService> _clients = new();

        private NetworkType _type;
        private bool _isMetered;

        public NetworkService()
        {
            // Never removed: the service lives as long as the process.
            NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;

            // GetInternetConnectionProfile is a cross-process call into the network list service.
            Task.Run(Refresh);
        }

        public void Attach(IClientService client)
        {
            lock (_lock)
            {
                _clients.Add(client);
            }
        }

        public void Detach(IClientService client)
        {
            lock (_lock)
            {
                _clients.Remove(client);
            }
        }

        public NetworkType Type
        {
            get
            {
                lock (_lock)
                {
                    return _type;
                }
            }
        }

        public bool IsMetered
        {
            get
            {
                lock (_lock)
                {
                    return _isMetered;
                }
            }
        }

        public void Reconnect()
        {
            Task.Run(RefreshOrResend);
        }

        private void OnNetworkStatusChanged(object sender)
        {
            Update(false);
        }

        private void Refresh()
        {
            Update(false);
        }

        private void RefreshOrResend()
        {
            Update(true);
        }

        private void Update(bool resend)
        {
            // Serialized so that two updates racing cannot leave the older answer as the last one sent.
            lock (_updateLock)
            {
                NetworkType type;
                IClientService[] clients;

                try
                {
                    type = GetNetworkType(NetworkInformation.GetInternetConnectionProfile(), out bool metered);

                    lock (_lock)
                    {
                        _type = type;
                        _isMetered = metered;
                        clients = _clients.ToArray();
                    }
                }
                catch
                {
                    lock (_lock)
                    {
                        type = _type;
                        clients = _clients.ToArray();
                    }

                    if (type == null || !resend)
                    {
                        return;
                    }
                }

                // Every send counts as a network change to TDLib, which drops its connections.
                foreach (var client in clients)
                {
                    client.Send(new SetNetworkType(type));
                }
            }
        }

        private static NetworkType GetNetworkType(ConnectionProfile profile, out bool metered)
        {
            metered = false;

            if (profile == null)
            {
                //return new NetworkTypeNone();
                return new NetworkTypeWiFi();
            }

            var cost = profile.GetConnectionCost();
            if (cost != null)
            {
                metered = cost.NetworkCostType is not NetworkCostType.Unrestricted and not NetworkCostType.Unknown;
            }

            var level = profile.GetNetworkConnectivityLevel();
            if (level is NetworkConnectivityLevel.LocalAccess or NetworkConnectivityLevel.None)
            {
                //return new NetworkTypeNone();
                return new NetworkTypeWiFi();
            }

            if (cost != null && cost.Roaming)
            {
                return new NetworkTypeMobileRoaming();
            }
            else if (profile.IsWlanConnectionProfile)
            {
                return new NetworkTypeWiFi();
            }
            else if (profile.IsWwanConnectionProfile)
            {
                return new NetworkTypeMobile();
            }

            // This is most likely cable connection.
            //return new NetworkTypeOther();
            return new NetworkTypeWiFi();
        }
    }
}
