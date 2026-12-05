// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System.Text.Json.Serialization;

#nullable enable

namespace Telegram.Tau.Database
{
    public sealed record TauTextEntity(int Offset, int Length, string Kind, string? Value = null);
    // Local paths and download progress deliberately do not participate in content identity.
    public sealed record TauMediaMetadata(string Kind, string? RemoteId, string? FileName, long Size,
        int FileId = 0, string? CompletedLocalPath = null);

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(TauTextEntity[]))]
    [JsonSerializable(typeof(TauMediaMetadata))]
    public partial class RegramDatabaseJsonContext : JsonSerializerContext { }
}
