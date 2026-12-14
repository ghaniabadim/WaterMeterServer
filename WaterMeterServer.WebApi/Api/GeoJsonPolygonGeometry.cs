using System.Text.Json;

namespace WaterMeterServer.WebApi;

internal static class GeoJsonPolygonGeometry
{
    public static bool ContainsPoint(string geoJson, double longitude, double latitude)
    {
        try
        {
            using var document = JsonDocument.Parse(geoJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "Polygon" ||
                !root.TryGetProperty("coordinates", out var rings) ||
                rings.ValueKind != JsonValueKind.Array || rings.GetArrayLength() == 0)
                return false;

            var ringIndex = 0;
            foreach (var ring in rings.EnumerateArray())
            {
                if (ring.ValueKind != JsonValueKind.Array || ring.GetArrayLength() < 4)
                    return false;
                var points = new List<(double Longitude, double Latitude)>();
                foreach (var point in ring.EnumerateArray())
                {
                    if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 2)
                        return false;
                    var coordinate = point.EnumerateArray().ToArray();
                    if (coordinate[0].ValueKind != JsonValueKind.Number ||
                        coordinate[1].ValueKind != JsonValueKind.Number)
                        return false;
                    double pointLongitude = coordinate[0].GetDouble();
                    double pointLatitude = coordinate[1].GetDouble();
                    if (!double.IsFinite(pointLongitude) || !double.IsFinite(pointLatitude) ||
                        pointLongitude is < -180 or > 180 || pointLatitude is < -90 or > 90)
                        return false;
                    points.Add((pointLongitude, pointLatitude));
                }
                if (points[0] != points[^1]) return false;

                var containment = ContainsInRing(points.ToArray(), longitude, latitude);
                if (ringIndex++ == 0)
                {
                    if (!containment) return false;
                }
                else if (containment)
                {
                    // A point on a hole boundary is not inside the polygon.
                    return false;
                }
            }
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or
                                           IndexOutOfRangeException or FormatException)
        {
            return false;
        }
    }

    private static bool ContainsInRing(
        (double Longitude, double Latitude)[] points, double longitude, double latitude)
    {
        bool inside = false;
        for (int current = 0, previous = points.Length - 1; current < points.Length; previous = current++)
        {
            var a = points[previous];
            var b = points[current];
            if (IsOnSegment(a, b, longitude, latitude)) return true;

            bool crossesLatitude = (a.Latitude > latitude) != (b.Latitude > latitude);
            if (crossesLatitude && longitude <
                (b.Longitude - a.Longitude) * (latitude - a.Latitude) /
                (b.Latitude - a.Latitude) + a.Longitude)
                inside = !inside;
        }
        return inside;
    }

    private static bool IsOnSegment(
        (double Longitude, double Latitude) a,
        (double Longitude, double Latitude) b,
        double longitude,
        double latitude)
    {
        const double epsilon = 1e-10;
        double cross = (longitude - a.Longitude) * (b.Latitude - a.Latitude) -
                       (latitude - a.Latitude) * (b.Longitude - a.Longitude);
        if (Math.Abs(cross) > epsilon) return false;
        return longitude >= Math.Min(a.Longitude, b.Longitude) - epsilon &&
               longitude <= Math.Max(a.Longitude, b.Longitude) + epsilon &&
               latitude >= Math.Min(a.Latitude, b.Latitude) - epsilon &&
               latitude <= Math.Max(a.Latitude, b.Latitude) + epsilon;
    }
}
