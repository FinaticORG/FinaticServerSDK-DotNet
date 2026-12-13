// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Finatic.Server.Client;

namespace Finatic.Server
{
    /// <summary>
    /// Reads and writes generated primitive unions (e.g. <c>Quantity</c> = string | number,
    /// <c>Status</c> = FDXOrderStatus | string) as the JSON scalars the API sends. The
    /// generated converters only handle JSON objects for these types.
    /// </summary>
    internal sealed class PrimitiveUnionConverterFactory : JsonConverterFactory
    {
        private static readonly HashSet<Type> Types = new(PrimitiveUnions.Types);

        public override bool CanConvert(Type typeToConvert) => Types.Contains(typeToConvert);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(PrimitiveUnionConverter<>).MakeGenericType(typeToConvert))!;

        /// <summary>Install ahead of the generated converters.</summary>
        internal static void Install(JsonSerializerOptions options)
        {
            if (!options.Converters.Any(c => c is PrimitiveUnionConverterFactory))
                options.Converters.Insert(0, new PrimitiveUnionConverterFactory());
        }
    }

    internal sealed class PrimitiveUnionConverter<T> : JsonConverter<T> where T : class
    {
        private static readonly ConstructorInfo Ctor = typeof(T)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(c => c.GetParameters().Length > 0 && c.GetParameters().All(p => IsOption(p.ParameterType)));

        private static readonly (Type Option, Type Value, PropertyInfo Property)[] Members = Ctor.GetParameters()
            .Select(p =>
            {
                var valueType = p.ParameterType.GetGenericArguments()[0];
                var name = p.Name!.TrimStart('@');
                var property = typeof(T).GetProperties()
                    .Single(x => x.PropertyType == p.ParameterType && string.Equals(x.Name, name + "Option", StringComparison.OrdinalIgnoreCase));
                return (p.ParameterType, valueType, property);
            })
            .ToArray();

        private static bool IsOption(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Option<>);

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var element = doc.RootElement;
            if (element.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                throw new JsonException($"{typeof(T).Name} expects a JSON scalar");
            var args = new object?[Members.Length];
            var matched = false;
            for (var i = 0; i < Members.Length; i++)
            {
                var (optionType, valueType, _) = Members[i];
                object? value = null;
                try
                {
                    value = element.Deserialize(valueType, options);
                }
                catch (Exception e) when (e is JsonException || e is FormatException || e is InvalidOperationException || e is NotSupportedException)
                {
                }
                if (value != null)
                {
                    args[i] = Activator.CreateInstance(optionType, value);
                    matched = true;
                }
                else
                {
                    args[i] = Activator.CreateInstance(optionType);
                }
            }
            if (!matched) throw new JsonException($"{element.GetRawText()} matches no member of {typeof(T).Name}");
            return (T)Ctor.Invoke(args);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            foreach (var (optionType, valueType, property) in Members)
            {
                var option = property.GetValue(value);
                if (option == null) continue;
                var isSet = (bool)optionType.GetProperty("IsSet", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(option)!;
                var inner = optionType.GetProperty("Value")!.GetValue(option);
                if (isSet && inner != null)
                {
                    JsonSerializer.Serialize(writer, inner, valueType, options);
                    return;
                }
            }
            writer.WriteNullValue();
        }
    }
}
