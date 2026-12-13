// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Finatic.Server
{
    /// <summary>
    /// Keeps <c>AdditionalProperties</c> on generated object models. The generated
    /// converters skip unknown keys on read and never write AdditionalProperties, so
    /// provider-specific order fields (<c>symbol</c>, <c>side</c>, <c>orderType</c>, ...)
    /// would be dropped from place/modify bodies and from responses. This wraps the
    /// generated converter: on read, unknown keys go into AdditionalProperties; on
    /// write, AdditionalProperties are added after the typed fields (a typed field
    /// that was written wins over an extra with the same name).
    /// </summary>
    internal sealed class AdditionalPropertiesConverterFactory : JsonConverterFactory
    {
        private static readonly HashSet<Type> Types = new(AdditionalPropertiesModels.Types);

        public override bool CanConvert(Type typeToConvert) => Types.Contains(typeToConvert);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        {
            var inner = options.Converters.First(c => c is not JsonConverterFactory && c.CanConvert(typeToConvert));
            return (JsonConverter)Activator.CreateInstance(typeof(AdditionalPropertiesConverter<>).MakeGenericType(typeToConvert), inner)!;
        }

        /// <summary>Install ahead of the generated converters.</summary>
        internal static void Install(JsonSerializerOptions options)
        {
            if (!options.Converters.Any(c => c is AdditionalPropertiesConverterFactory))
                options.Converters.Insert(0, new AdditionalPropertiesConverterFactory());
        }
    }

    internal sealed class AdditionalPropertiesConverter<T> : JsonConverter<T> where T : class
    {
        private static readonly PropertyInfo Extra = typeof(T).GetProperty("AdditionalProperties")!;

        private static readonly HashSet<string> Known = new(typeof(T).GetProperties()
            .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
            .Where(n => n != null)!, StringComparer.Ordinal);

        private readonly JsonConverter<T> _inner;

        public AdditionalPropertiesConverter(JsonConverter<T> inner) => _inner = inner;

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(root);
            var copy = new Utf8JsonReader(bytes);
            copy.Read();
            var value = _inner.Read(ref copy, typeToConvert, options);
            if (root.ValueKind == JsonValueKind.Object && Extra.GetValue(value) is Dictionary<string, JsonElement> extra)
            {
                foreach (var property in root.EnumerateObject())
                {
                    if (!Known.Contains(property.Name)) extra[property.Name] = property.Value.Clone();
                }
            }
            return value!;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var extra = Extra.GetValue(value) as Dictionary<string, JsonElement>;
            if (extra == null || extra.Count == 0)
            {
                _inner.Write(writer, value, options);
                return;
            }
            using var buffer = new MemoryStream();
            using (var inner = new Utf8JsonWriter(buffer))
            {
                _inner.Write(inner, value, options);
            }
            using var doc = JsonDocument.Parse(buffer.ToArray());
            writer.WriteStartObject();
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                written.Add(property.Name);
                property.WriteTo(writer);
            }
            foreach (var (name, element) in extra)
            {
                if (written.Contains(name)) continue;
                writer.WritePropertyName(name);
                element.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
    }
}
