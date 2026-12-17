using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Rcle.Core.Util
{
    /// <summary>Single JSON configuration for stores and for the structured API protocol.</summary>
    public static class RcleJson
    {
        public static readonly JsonSerializerSettings Settings = CreateSettings();
        public static readonly JsonSerializerSettings IndentedSettings = CreateSettings();

        private static JsonSerializerSettings CreateSettings()
        {
            var s = new JsonSerializerSettings
            {
                ContractResolver = new CamelCasePropertyNamesContractResolver(),
                NullValueHandling = NullValueHandling.Ignore,
                Formatting = Formatting.None,
                DateParseHandling = DateParseHandling.None,
                Culture = CultureInfo.InvariantCulture,
                FloatParseHandling = FloatParseHandling.Double,
                TypeNameHandling = TypeNameHandling.None,
                MetadataPropertyHandling = MetadataPropertyHandling.Ignore
            };
            return s;
        }

        public static string Serialize(object value, bool indented = false)
        {
            if (value == null) return "null";
            if (!indented) return JsonConvert.SerializeObject(value, Settings);
            return JsonConvert.SerializeObject(value, Formatting.Indented, Settings);
        }

        public static T Deserialize<T>(string json)
        {
            return JsonConvert.DeserializeObject<T>(json, Settings);
        }

        public static object Deserialize(string json, Type type)
        {
            return JsonConvert.DeserializeObject(json, type, Settings);
        }

        public static string SerializeForStorage(object value)
        {
            return JsonConvert.SerializeObject(value, Formatting.Indented, Settings);
        }
    }

    public static class RcleTime
    {
        public static string NowUtc()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        }
    }

    public static class RcleTextIO
    {
        public static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string ReadAllText(string path)
        {
            if (!File.Exists(path)) return null;
            return File.ReadAllText(path, Encoding.UTF8);
        }

        public static string ReadAllTextOrNull(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; }
            catch { return null; }
        }
    }
}
