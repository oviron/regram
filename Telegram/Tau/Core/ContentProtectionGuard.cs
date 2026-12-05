// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
namespace Telegram.Tau.Core
{
    public static class ContentProtectionGuard
    {
        public static bool CanBypassProtection(TauSettingsSnapshot snapshot) =>
            snapshot.DangerousFeaturesAllowed && snapshot.BypassContentProtection;

        // A false permission alone may represent an unrelated restriction. Only a known
        // protected, non-secret chat supplies evidence that protection can be overridden.
        public static bool EffectiveCanBeSaved(TauSettingsSnapshot snapshot, bool tdlibCanBeSaved,
            bool chatHasProtectedContent, bool isSecretChat) => tdlibCanBeSaved
                || (!isSecretChat && chatHasProtectedContent && CanBypassProtection(snapshot));

        public static bool EffectiveCanBeForwarded(TauSettingsSnapshot snapshot, bool tdlibCanBeForwarded,
            bool chatHasProtectedContent, bool isSecretChat) => tdlibCanBeForwarded
                || (!isSecretChat && chatHasProtectedContent && CanBypassProtection(snapshot));

        public static bool ShouldRouteForwardAsCopy(TauSettingsSnapshot snapshot,
            bool sourceChatHasProtectedContent, bool anyMessageCannotBeForwarded) =>
            CanBypassProtection(snapshot) && (sourceChatHasProtectedContent || anyMessageCannotBeForwarded);
    }
}
