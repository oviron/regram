// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System.Text.Json.Serialization;

namespace Telegram.Tau.Core
{
    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(KeptMediaEntry[]))]
    [JsonSerializable(typeof(KeptMediaIndex))]
    public partial class ViewOnceKeeperJsonContext : JsonSerializerContext { }
}
