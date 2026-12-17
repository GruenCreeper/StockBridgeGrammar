using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;

namespace StockBridgeGrammar.Utils
{
    public sealed class ExternalLoadData
    {
        public List<Point3d> Points { get; set; } = new List<Point3d>();
        public List<Vector3d> Vectors { get; set; } = new List<Vector3d>();
        public bool FromLines { get; set; }
    }

    // VGS Extract Form exports Load.ln without display scaling. Its From is
    // ExtForceAppPt, and its direction is the original external-force vector.
    public static class ExternalLoadInput
    {
        // Omitted optional inputs preserve G0 loads (or permit geometry-only
        // recognition), but a connected source with no values must not silently
        // look like a successful external-load import.
        public static void ValidateSources(bool pointsConnected, bool valuesConnected,
            int pointCount, int valueCount)
        {
            if (valuesConnected && valueCount == 0)
                throw new ArgumentException("Connected LV / ExtForceLn supplied no external loads. Check the VGS load model and Extract Form Diagram output before updating the graph. EdgeMag contains member forces, not external loads.");
            if (pointsConnected && pointCount == 0)
                throw new ArgumentException("Connected LP / ExtForceAppPt supplied no load points. Check the VGS output, or disconnect LP to infer application points from original ExtForceLn lines connected to LV.");
        }

        public static ExternalLoadData Convert(IList<IGH_Goo> values, IList<Point3d> points,
            double tolerance, List<string> report)
        {
            if (!Finite(tolerance) || tolerance < 0)
                throw new ArgumentException("Load matching tolerance must be finite and >= 0.");
            var result = new ExternalLoadData { Points = points == null ? new List<Point3d>() : points.ToList() };
            if (result.Points.Any(p => !Valid(p)))
                throw new ArgumentException("LP / ExtForceAppPt contains an invalid point.");
            if (values == null || values.Count == 0) return result;

            var lines = new List<Line>();
            var vectors = new List<Vector3d>();
            for (int i = 0; i < values.Count; i++)
            {
                object value = values[i];
                for (int depth = 0; value is GH_ObjectWrapper && depth < 16; depth++)
                    value = ((GH_ObjectWrapper)value).Value;
                if (value is GH_Line ghLine) value = ghLine.Value;
                else if (value is GH_Vector ghVector) value = ghVector.Value;

                if (value is Line line)
                {
                    // Coincident finite endpoints represent a known zero force.
                    if (!Valid(line.From) || !Valid(line.To))
                        throw new ArgumentException($"ExtForceLn item {i + 1} has invalid endpoints.");
                    lines.Add(line);
                }
                else if (value is Vector3d vector)
                {
                    if (!Finite(vector.X) || !Finite(vector.Y) || !Finite(vector.Z))
                        throw new ArgumentException($"LV item {i + 1} has a non-finite force component.");
                    vectors.Add(vector);
                }
                else
                    throw new ArgumentException($"External load item {i + 1} is null or unsupported. Connect VGS ExtForceLn lines or LV vectors.");
            }
            if (lines.Count > 0 && vectors.Count > 0)
                throw new ArgumentException("Use either ExtForceLn lines or LV vectors for one import; do not merge both representations.");
            if (lines.Count > 0)
            {
                result.FromLines = true;
                if (result.Points.Count == 0)
                {
                    result.Points = lines.Select(l => l.From).ToList();
                    report?.Add("ExtForceAppPt was not supplied; external-load points were read from each ExtForceLn.From.");
                }
                else if (result.Points.Count != lines.Count)
                    throw new ArgumentException("ExtForceLn and ExtForceAppPt must have the same number of entries, in the same order.");
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].From.DistanceTo(result.Points[i]) > tolerance)
                    {
                        if (lines[i].To.DistanceTo(result.Points[i]) <= tolerance)
                            throw new ArgumentException($"ExtForceLn item {i + 1} is reversed: ExtForceAppPt must match line.From. Connect the original VGS Extract Form line.");
                        throw new ArgumentException($"ExtForceLn item {i + 1} does not start at its ExtForceAppPt. Check point/line order and use original VGS Extract Form outputs.");
                    }
                    Vector3d force = lines[i].To - lines[i].From;
                    if (!Finite(force.X) || !Finite(force.Y) || !Finite(force.Z))
                        throw new ArgumentException($"ExtForceLn item {i + 1} exceeds the finite vector range.");
                    result.Vectors.Add(force);
                }
                report?.Add($"Imported {lines.Count} VGS external-load vectors as ExtForceLn.To - ExtForceLn.From, without display scaling.");
            }
            else
            {
                if (result.Points.Count != vectors.Count)
                    throw new ArgumentException("LV vectors require one corresponding LP / ExtForceAppPt per vector, in the same order.");
                result.Vectors = vectors;
            }
            return result;
        }

        private static bool Finite(double number) => !double.IsNaN(number) && !double.IsInfinity(number);
        private static bool Valid(Point3d point) => Finite(point.X) && Finite(point.Y) && Finite(point.Z) && point.IsValid;
    }
}
