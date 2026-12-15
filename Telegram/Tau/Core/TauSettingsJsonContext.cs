// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System.Text.Json.Serialization;

namespace Telegram.Tau.Core
{
    // Keep explicit false values. Missing CheckGitHubUpdates in older snapshots means true.
    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
    [JsonSerializable(typeof(TauSettingsSnapshot))]
    public partial class TauSettingsJsonContext : JsonSerializerContext
    {
    }
}
