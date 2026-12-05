// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Diagnostics;
using Telegram.Tau.Core;
using Telegram.Td.Api;

namespace Telegram.Services
{
    public partial class ClientService
    {
        // P1.1 is a passthrough scaffold, not Ghost protection. Future suppression must
        // invoke handler exactly once with Ok/Error before returning true, including
        // on privacy-policy failure. Never retry a failed hook via raw transport.
        private bool TryInterceptTauOutgoing(Function function, Action<Telegram.Td.Api.Object> handler)
        {
            TauSettings.EnsureInitialized();
            return false;
        }

        private void OnTauIncomingUpdate(Telegram.Td.Api.Object update)
        {
            try
            {
                // Future per-session interception runs here before cache mutation/publication.
                // Request responses have their own callback path, not OnResult.
            }
            catch (Exception error)
            {
                Debug.WriteLine(error);
            }
        }

        // Raw-send inventory: Initialize's configuration options and parameters remain
        // bootstrap-only (online=false before SetTdlibParameters). Its guard also covers
        // restart initialization. The three Close sends are lifecycle-only. Client's
        // constructor GetOption("version") is local capability discovery; Client.Execute
        // calls in this service are synchronous diagnostics, outside the request gateway.
    }
}
