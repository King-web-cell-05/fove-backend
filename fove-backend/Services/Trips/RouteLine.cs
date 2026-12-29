namespace fove_backend.Services.Trips;

/// <summary>The line of a route on the map, measured in km from the start.</summary>
public class RouteLine
{
    private const double KmPerDegree = 111.195;

    private readonly (double Lat, double Lng, double Km)[] _points;

    public RouteLine(string shape)
    {
        var points = new List<(double, double, double)>();
        double km = 0, lastLat = 0, lastLng = 0;
        foreach (var (lat, lng) in Decode(shape))
        {
            if (points.Count > 0)
            {
                km += Distance(lastLat, lastLng, lat, lng);
            }

            points.Add((lat, lng, km));
            (lastLat, lastLng) = (lat, lng);
        }

        _points = [.. points];
    }

    /// <summary>False for text that is not an encoded line in or near Nigeria.</summary>
    public static bool IsValid(string shape)
    {
        int values = 0, length = 0;
        foreach (var letter in shape)
        {
            // Six letters are enough for any place on earth
            if (letter is < (char)63 or > (char)126 || ++length > 6)
            {
                return false;
            }

            if (letter < 63 + 32)
            {
                values++;
                length = 0;
            }
        }

        return length == 0
            && values >= 4
            && values % 2 == 0
            && Decode(shape).All(point => point is { Lat: >= 3 and <= 15, Lng: >= 1.5 and <= 16 });
    }

    public double Km => _points[^1].Km;

    public (double South, double West, double North, double East) Bounds => (
        _points.Min(point => point.Lat),
        _points.Min(point => point.Lng),
        _points.Max(point => point.Lat),
        _points.Max(point => point.Lng));

    public (double Lat, double Lng) At(double km)
    {
        var point = _points.FirstOrDefault(point => point.Km >= km, _points[^1]);
        return (point.Lat, point.Lng);
    }

    public (double Lat, double Lng) Point(int index)
    {
        var point = _points[Math.Clamp(index, 0, _points.Length - 1)];
        return (point.Lat, point.Lng);
    }

    /// <summary>How far a place is from the line, and where on the line that is.</summary>
    public (double AwayKm, double AtKm) Nearest(double lat, double lng)
    {
        var lngScale = KmPerDegree * Math.Cos(lat * Math.PI / 180);
        (double Away, double At) best = (double.MaxValue, 0);

        for (var i = 0; i < _points.Length; i++)
        {
            var (aLat, aLng, aKm) = _points[i];
            var (bLat, bLng, bKm) = _points[Math.Min(i + 1, _points.Length - 1)];

            // Flat coordinates in km, with the place itself at zero
            double ax = (aLng - lng) * lngScale, ay = (aLat - lat) * KmPerDegree;
            double dx = (bLng - aLng) * lngScale, dy = (bLat - aLat) * KmPerDegree;
            var length = dx * dx + dy * dy;
            var part = length == 0 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / length, 0, 1);

            var away = Math.Sqrt(Math.Pow(ax + part * dx, 2) + Math.Pow(ay + part * dy, 2));
            if (away < best.Away)
            {
                best = (away, aKm + part * (bKm - aKm));
            }
        }

        return best;
    }

    public static double Distance(double aLat, double aLng, double bLat, double bLng)
    {
        var x = (bLng - aLng) * Math.Cos((aLat + bLat) / 2 * Math.PI / 180);
        return Math.Sqrt(x * x + Math.Pow(bLat - aLat, 2)) * KmPerDegree;
    }

    // https://developers.google.com/maps/documentation/utilities/polylinealgorithm
    // but with six decimals instead of five
    private static IEnumerable<(double Lat, double Lng)> Decode(string shape)
    {
        int index = 0, lat = 0, lng = 0;
        while (index < shape.Length)
        {
            lat += Next();
            lng += Next();
            yield return (lat / 1e6, lng / 1e6);
        }

        int Next()
        {
            int value = 0, shift = 0, part;
            do
            {
                part = shape[index++] - 63;
                value |= (part & 31) << shift;
                shift += 5;
            }
            while (part >= 32);
            return (value & 1) == 1 ? ~(value >> 1) : value >> 1;
        }
    }
}
