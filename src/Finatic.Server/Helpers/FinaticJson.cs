// Hand-written (not generated).
#nullable enable
using System.Text.Json;

namespace Finatic.Server
{
    /// <summary>Fixes for the generated JSON converters, installed on every serializer the SDK uses.</summary>
    internal static class FinaticJson
    {
        internal static void Install(JsonSerializerOptions options)
        {
            PrimitiveUnionConverterFactory.Install(options);
            AdditionalPropertiesConverterFactory.Install(options);
        }
    }
}
