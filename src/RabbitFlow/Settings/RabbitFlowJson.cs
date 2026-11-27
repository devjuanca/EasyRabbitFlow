using System.Text.Json;

namespace EasyRabbitFlow.Settings
{
    // The JSON options of the library: where they are registered and what they are when the application does not
    // configure any. Every component reads them from here, so they cannot drift apart.
    internal static class RabbitFlowJson
    {
        // Key of the JsonSerializerOptions registered by ConfigureJsonSerializerOptions.
        internal const string ServiceKey = "RabbitFlowJsonSerializer";

        // Used when the application configures nothing: camelCase names, case-insensitive reading, numbers accepted
        // as strings — the defaults ASP.NET Core uses for JSON.
        internal static JsonSerializerOptions Default => JsonSerializerOptions.Web;
    }
}
