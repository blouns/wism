using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Wism.Client.Data
{
    // The shared build key deters casual edits only. Never trust the contents without validation.
    public static class SaveEnvelope
    {
        private const int Limit = 64 * 1024 * 1024;
        private const string KeyId = "portable-1";
        private const string Algorithm = "HMAC-SHA256";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private static byte[] Sign(string payload, string kind)
        {
            using var mac = new HMACSHA256(Utf8.GetBytes("WISM portable save integrity v3 / community build"));
            return mac.ComputeHash(Utf8.GetBytes("WISM.Save|3|3|" + Algorithm + "|" + KeyId + "|" + kind + "|" + payload));
        }

        public static string Seal(string json, string displayName, string kind = "Unity")
        {
            var bytes = Utf8.GetBytes(json);
            if (bytes.Length > Limit) throw new InvalidDataException("Campaign exceeds the save size limit.");
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
                gzip.Write(bytes, 0, bytes.Length);
            var payload = Convert.ToBase64String(buffer.ToArray());
            var envelope = new JObject
            {
                ["DisplayName"] = displayName, // Untrusted picker label only.
                ["SaveFormat"] = new JObject
                {
                    ["Format"] = SaveFileFormat.FormatName, ["SchemaVersion"] = 3,
                    ["MinimumReaderVersion"] = 3, ["Kind"] = kind
                },
                ["Integrity"] = new JObject
                {
                    ["Alg"] = Algorithm, ["KeyId"] = KeyId,
                    ["Mac"] = Convert.ToBase64String(Sign(payload, kind))
                },
                ["Payload"] = payload
            };
            var result = envelope.ToString(Formatting.None);
            if (result.Length > Limit) throw new InvalidDataException("Campaign exceeds the save size limit.");
            return result;
        }

        public static JObject Open(string json, string kind = "Unity")
        {
            var root = Parse(json);
            if (root["Payload"] == null && root["Integrity"] == null)
            {
                if (kind == "Terminal" && root["SaveFormat"] != null) throw Invalid();
                return root;
            }
            if (!(root["SaveFormat"] is JObject header) || !(root["Integrity"] is JObject integrity) ||
                root.Count != 4 || header.Count != 4 || integrity.Count != 3 ||
                root["DisplayName"]?.Type != JTokenType.String ||
                !JToken.DeepEquals(header["Format"], new JValue(SaveFileFormat.FormatName)) ||
                !JToken.DeepEquals(header["SchemaVersion"], new JValue(3)) ||
                !JToken.DeepEquals(header["MinimumReaderVersion"], new JValue(3)) ||
                !JToken.DeepEquals(header["Kind"], new JValue(kind)) ||
                !JToken.DeepEquals(integrity["Alg"], new JValue(Algorithm)) ||
                !JToken.DeepEquals(integrity["KeyId"], new JValue(KeyId)) ||
                integrity["Mac"]?.Type != JTokenType.String || root["Payload"]?.Type != JTokenType.String)
                throw Invalid();
            var payload = (string)root["Payload"];
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(Sign(payload, kind),
                        Convert.FromBase64String((string)integrity["Mac"]))) throw Invalid();
                using var source = new MemoryStream(Convert.FromBase64String(payload));
                using var gzip = new GZipStream(source, CompressionMode.Decompress);
                using var decoded = new MemoryStream();
                var block = new byte[8192];
                int count;
                while ((count = gzip.Read(block, 0, block.Length)) != 0)
                {
                    if (decoded.Length + count > Limit) throw Invalid();
                    decoded.Write(block, 0, count);
                }
                var data = Parse(Utf8.GetString(decoded.ToArray()));
                if (data["Payload"] != null || data["Integrity"] != null) throw Invalid();
                return data;
            }
            catch (FormatException) { throw Invalid(); }
            catch (InvalidDataException) { throw Invalid(); }
        }

        private static JObject Parse(string json)
        {
            if (json == null || json.Length > Limit) throw Invalid();
            using var reader = new JsonTextReader(new StringReader(json))
            {
                MaxDepth = 64, DateParseHandling = DateParseHandling.None
            };
            var root = JObject.Load(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (reader.Read()) throw Invalid();
            return root;
        }

        private static SaveCompatibilityException Invalid() =>
            new SaveCompatibilityException("Save integrity or format check failed. Restore a backup or try the previous autosave.");
    }
}
