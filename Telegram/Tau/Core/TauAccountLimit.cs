// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;

namespace Telegram.Tau.Core
{
    public static class TauAccountLimit
    {
        public const int DefaultBaseLimit = 3;
        public const int ExtendedMinimumLimit = 10;

        public static int GetMaxAccounts(int premiumAccountCount, bool extendedLimitEnabled)
        {
            var upstreamLimit = DefaultBaseLimit + Math.Max(0, premiumAccountCount);
            return extendedLimitEnabled ? Math.Max(ExtendedMinimumLimit, upstreamLimit + 7) : upstreamLimit;
        }

        public static bool CanAddAccount(int nonTestAccountCount, int premiumAccountCount,
            bool extendedLimitEnabled) => nonTestAccountCount < GetMaxAccounts(premiumAccountCount, extendedLimitEnabled);
    }
}
