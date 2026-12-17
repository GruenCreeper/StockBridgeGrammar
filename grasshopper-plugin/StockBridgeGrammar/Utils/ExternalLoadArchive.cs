using System;
using System.Globalization;
using System.Linq;
using GH_IO.Serialization;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rhino.Geometry;

namespace StockBridgeGrammar.Utils
{
    // Generic parameters rely on GH's goo registry to identify serialized
    // values. Keep an explicit, typed backup so vectors cannot be re-read as
    // points, including in older archives and headless document sessions.
    public static class ExternalLoadArchive
    {
        private const string SchemaKey = "ExternalLoadSchema";
        private const string PayloadKey = "ExternalLoadPersistentJson";

        public static void Write(Param_GenericObject parameter, GH_IWriter writer)
        {
            if (parameter == null) throw new ArgumentNullException(nameof(parameter));
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            var branches = new JArray();
            for (int i = 0; i < parameter.PersistentData.PathCount; i++)
            {
                branches.Add(new JObject
                {
                    ["path"] = new JArray(parameter.PersistentData.Paths[i].Indices),
                    ["items"] = new JArray(parameter.PersistentData.Branches[i].Select(Describe))
                });
            }
            writer.SetInt32(SchemaKey, 1);
            writer.SetString(PayloadKey, branches.ToString(Formatting.None));
        }

        public static void Restore(Param_GenericObject parameter, GH_IReader reader, GH_Chunk oldLoadChunk)
        {
            if (parameter == null) throw new ArgumentNullException(nameof(parameter));
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            bool explicitSchema = reader.ItemExists(SchemaKey);
            if (explicitSchema && reader.ItemExists(PayloadKey))
            {
                string json = reader.GetString(PayloadKey);
                var restored = new GH_Structure<IGH_Goo>();
                try
                {
                    if (reader.GetInt32(SchemaKey) != 1)
                        throw new FormatException("Unsupported external-load archive schema.");
                    var branches = JArray.Parse(json);
                    foreach (var token in branches)
                    {
                        if (!(token is JObject branch) || !(branch["path"] is JArray path) ||
                            !(branch["items"] is JArray items) || path.Count == 0 ||
                            path.Any(value => value.Type != JTokenType.Integer))
                            throw new FormatException("Invalid external-load branch payload.");
                        var indices = path.Select(value => value.Value<int>()).ToArray();
                        var dataPath = new GH_Path(indices);
                        restored.EnsurePath(dataPath);
                        foreach (var value in items) restored.Append(RestoreValue(value), dataPath);
                    }
                }
                catch (Exception ex) when (ex is JsonException || ex is FormatException || ex is OverflowException || ex is ArgumentException)
                {
                    // Keep damaged payloads explicitly invalid rather than
                    // accepting default zero vectors or partially restored data.
                    restored.Clear();
                    restored.Append(new GH_String("Invalid external-load archive: " + json), new GH_Path(0));
                }
                parameter.PersistentData.Clear();
                for (int i = 0; i < restored.PathCount; i++)
                {
                    parameter.PersistentData.EnsurePath(restored.Paths[i]);
                    foreach (var value in restored.Branches[i]) parameter.PersistentData.Append(value, restored.Paths[i]);
                }
                return;
            }

            // Prior Recognize components used Param_Vector at this position.
            // Read its payload through that concrete type before copying only
            // persistent values; base.Read still owns GUIDs and source wiring.
            if (!explicitSchema && oldLoadChunk != null && oldLoadChunk.ChunkExists("PersistentData"))
            {
                var legacy = new Param_Vector();
                legacy.Read(oldLoadChunk);
                parameter.PersistentData.Clear();
                for (int i = 0; i < legacy.PersistentData.PathCount; i++)
                {
                    var path = legacy.PersistentData.Paths[i];
                    parameter.PersistentData.EnsurePath(path);
                    foreach (var vector in legacy.PersistentData.Branches[i])
                        parameter.PersistentData.Append(vector == null ? null : new GH_Vector(vector.Value), path);
                }
            }
        }

        private static JObject Describe(IGH_Goo goo)
        {
            object value = goo;
            for (int depth = 0; value is GH_ObjectWrapper wrapper && depth < 32; depth++) value = wrapper.Value;
            if (value == null) return new JObject { ["kind"] = "null" };
            if (value is GH_ObjectWrapper) return new JObject
                { ["kind"] = "unsupported", ["type"] = value.GetType().FullName, ["text"] = "Unsupported nested external-load wrapper" };
            if (value is GH_Vector ghVector) return Vector(ghVector.Value);
            if (value is Vector3d vector) return Vector(vector);
            if (value is GH_Line ghLine) return LineValue(ghLine.Value);
            if (value is Line line) return LineValue(line);
            if (value is GH_Point ghPoint) return Point(ghPoint.Value);
            if (value is Point3d point) return Point(point);
            string text;
            try { text = value.ToString(); }
            catch { text = value.GetType().FullName; }
            return new JObject { ["kind"] = "unsupported", ["type"] = value.GetType().FullName, ["text"] = text ?? "" };
        }

        private static JObject Vector(Vector3d vector) => new JObject
        {
            ["kind"] = "vector", ["x"] = Number(vector.X), ["y"] = Number(vector.Y), ["z"] = Number(vector.Z)
        };

        private static JObject Point(Point3d point) => new JObject
        {
            ["kind"] = "point", ["x"] = Number(point.X), ["y"] = Number(point.Y), ["z"] = Number(point.Z)
        };

        private static JObject LineValue(Line line) => new JObject
        {
            ["kind"] = "line", ["from"] = Point(line.From), ["to"] = Point(line.To)
        };

        private static JToken Number(double value) => double.IsNaN(value) || double.IsInfinity(value)
            ? new JValue(value.ToString("R", CultureInfo.InvariantCulture)) : new JValue(value);

        private static double Coordinate(JObject value, string key)
        {
            var token = value[key];
            if (token == null) throw new FormatException("Missing coordinate.");
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) return token.Value<double>();
            if (token.Type == JTokenType.String)
            {
                string text = token.Value<string>();
                if (text == "NaN") return double.NaN;
                if (text == "Infinity") return double.PositiveInfinity;
                if (text == "-Infinity") return double.NegativeInfinity;
            }
            throw new FormatException("Invalid coordinate.");
        }

        private static Point3d ReadPoint(JToken token)
        {
            if (!(token is JObject point)) throw new FormatException("Missing point coordinates.");
            return new Point3d(Coordinate(point, "x"), Coordinate(point, "y"), Coordinate(point, "z"));
        }

        private static IGH_Goo RestoreValue(JToken token)
        {
            if (!(token is JObject value)) throw new FormatException("Invalid external-load item.");
            switch (value["kind"]?.Value<string>())
            {
                case "null": return null;
                case "vector": return new GH_Vector(new Vector3d(Coordinate(value, "x"), Coordinate(value, "y"), Coordinate(value, "z")));
                case "point": return new GH_Point(ReadPoint(value));
                case "line": return new GH_Line(new Line(ReadPoint(value["from"]), ReadPoint(value["to"])));
                case "unsupported": return new GH_String(value["text"]?.Value<string>() ?? "Unsupported external load value");
                default: throw new FormatException("Unknown external-load item kind.");
            }
        }
    }
}
