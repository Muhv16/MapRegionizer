using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>Unit vector in 3D geocentric Cartesian space (X = 0°E/0°N, Y = 90°E/0°N, Z = North Pole).</summary>
internal readonly record struct UnitVector3(double X, double Y, double Z)
{
    public double LengthSquared => X * X + Y * Y + Z * Z;
    public double Length => Math.Sqrt(LengthSquared);

    public UnitVector3 Normalized()
    {
        var len = Length;
        return len <= 1e-12 ? new UnitVector3(1, 0, 0) : new UnitVector3(X / len, Y / len, Z / len);
    }

    public double Dot(UnitVector3 other) => X * other.X + Y * other.Y + Z * other.Z;

    public UnitVector3 Cross(UnitVector3 other) => new(
        Y * other.Z - Z * other.Y,
        Z * other.X - X * other.Z,
        X * other.Y - Y * other.X);

    public static UnitVector3 operator +(UnitVector3 a, UnitVector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static UnitVector3 operator -(UnitVector3 a, UnitVector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static UnitVector3 operator -(UnitVector3 v) => new(-v.X, -v.Y, -v.Z);
    public static UnitVector3 operator *(UnitVector3 v, double scale) => new(v.X * scale, v.Y * scale, v.Z * scale);
    public static UnitVector3 operator *(double scale, UnitVector3 v) => new(v.X * scale, v.Y * scale, v.Z * scale);

    /// <summary>Computes the numerically stable great-circle angle in radians between two unit vectors.</summary>
    public double AngleTo(UnitVector3 other)
    {
        var dx = X - other.X;
        var dy = Y - other.Y;
        var dz = Z - other.Z;
        var halfChord = 0.5 * Math.Sqrt(dx * dx + dy * dy + dz * dz);
        return 2.0 * Math.Asin(Math.Clamp(halfChord, 0.0, 1.0));
    }
}

/// <summary>Precomputed physical metric values for one raster row.</summary>
internal readonly record struct CellMetricRow(
    double LatitudeRad,
    double CosLat,
    double StepXKm,
    double StepYKm,
    double DiagonalKm,
    double AreaKm2);

/// <summary>
/// Physical spatial calculations for tectonic stages: spherical and planar row metrics, geocentric
/// coordinates, local tangent frames, and symmetric physical-kilometer weighted Dijkstra traversals.
/// </summary>
internal static class TectonicSpatialMath
{
    internal const double DefaultPlanetRadiusKm = 6371.0;
    /// <summary>Shared reference oceanic half-spreading rate (km/Ma) for normalized divergence = 1.0.</summary>
    internal const double CharacteristicHalfSpreadingKmPerMa = 32.0;
    private const double MinCosLatitude = 0.035; // ~2 degrees from pole keeps grid steps finite and well-conditioned.
    private const double DegreesToRadians = Math.PI / 180.0;

    internal static readonly (int Dx, int Dy)[] CardinalOffsets = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    internal static readonly (int Dx, int Dy)[] EightOffsets =
    [
        (-1, -1), (0, -1), (1, -1),
        (-1, 0),           (1, 0),
        (-1, 1),  (0, 1),  (1, 1)
    ];

    internal static double ResolvePlanetRadiusKm(MapSpatialContext? spatialContext)
    {
        if (spatialContext is null)
            return DefaultPlanetRadiusKm;

        var world = spatialContext.SpatialReference.WorldModel;
        return world.Kind == WorldModelKind.Spherical
            ? (world.PlanetRadiusKilometers ?? DefaultPlanetRadiusKm)
            : DefaultPlanetRadiusKm;
    }

    internal static bool IsSpherical(MapSpatialContext? spatialContext) =>
        spatialContext is null || spatialContext.SpatialReference.WorldModel.Kind == WorldModelKind.Spherical;

    /// <summary>
    /// Precomputes physical row metrics (step lengths in km and cell area in km^2) for every row of the raster.
    /// Uses latitude-aware spherical geometry for <see cref="WorldModelKind.Spherical"/> (supporting both
    /// Equirectangular and WebMercator grids) and uniform Euclidean spacing for <see cref="WorldModelKind.Planar"/>.
    /// </summary>
    internal static CellMetricRow[] BuildRowMetrics(MapSpatialContext? spatialContext, int width, int height)
    {
        var safeWidth = Math.Max(1, width);
        var safeHeight = Math.Max(1, height);
        var rows = new CellMetricRow[safeHeight];

        var useContext = spatialContext is not null &&
                         spatialContext.SpatialReference.GridWidth == safeWidth &&
                         spatialContext.SpatialReference.GridHeight == safeHeight;

        var radiusKm = useContext ? ResolvePlanetRadiusKm(spatialContext) : DefaultPlanetRadiusKm;
        var spherical = !useContext || spatialContext!.SpatialReference.WorldModel.Kind == WorldModelKind.Spherical;
        var lonSpanDeg = useContext ? spatialContext!.SpatialReference.Longitude.SpanDegrees : 360.0;
        var latSpanDeg = useContext ? spatialContext!.SpatialReference.Coverage.LatitudeSpan : 180.0;
        var dLonRad = (lonSpanDeg / safeWidth) * DegreesToRadians;

        if (!spherical)
        {
            var stepXKm = Math.Max(1e-3, radiusKm * dLonRad);
            var stepYKm = Math.Max(1e-3, radiusKm * (latSpanDeg / safeHeight) * DegreesToRadians);
            var diagKm = Math.Sqrt(stepXKm * stepXKm + stepYKm * stepYKm);
            var areaKm2 = Math.Max(1e-4, stepXKm * stepYKm);

            for (var y = 0; y < safeHeight; y++)
            {
                var latDeg = useContext
                    ? spatialContext!.GridToGeographic(new GridCoordinate(0.5, y + 0.5)).LatitudeDegrees
                    : 90.0 - ((y + 0.5) / safeHeight) * 180.0;
                rows[y] = new CellMetricRow(latDeg * DegreesToRadians, 1.0, stepXKm, stepYKm, diagKm, areaKm2);
            }

            return rows;
        }

        var radiusSq = radiusKm * radiusKm;
        for (var y = 0; y < safeHeight; y++)
        {
            double northLatDeg;
            double southLatDeg;
            if (useContext)
            {
                northLatDeg = spatialContext!.GridToGeographic(new GridCoordinate(0.5, y)).LatitudeDegrees;
                southLatDeg = spatialContext.GridToGeographic(new GridCoordinate(0.5, y + 1.0)).LatitudeDegrees;
            }
            else
            {
                northLatDeg = 90.0 - (y / (double)safeHeight) * 180.0;
                southLatDeg = 90.0 - ((y + 1.0) / safeHeight) * 180.0;
            }

            var northRad = Math.Clamp(northLatDeg, -90.0, 90.0) * DegreesToRadians;
            var southRad = Math.Clamp(southLatDeg, -90.0, 90.0) * DegreesToRadians;
            var centerRad = 0.5 * (northRad + southRad);
            var cosLat = Math.Max(MinCosLatitude, Math.Cos(centerRad));
            var dLatRad = Math.Abs(northRad - southRad);

            var stepYKm = Math.Max(1e-3, radiusKm * dLatRad);
            var stepXKm = Math.Max(1e-3, radiusKm * cosLat * dLonRad);
            var diagKm = Math.Sqrt(stepXKm * stepXKm + stepYKm * stepYKm);
            var areaKm2 = Math.Max(1e-4, radiusSq * dLonRad * Math.Abs(Math.Sin(northRad) - Math.Sin(southRad)));

            rows[y] = new CellMetricRow(centerRad, cosLat, stepXKm, stepYKm, diagKm, areaKm2);
        }

        return rows;
    }

    internal static UnitVector3 GeoToUnitVector(double longitudeDegrees, double latitudeDegrees)
    {
        var lon = longitudeDegrees * DegreesToRadians;
        var lat = Math.Clamp(latitudeDegrees, -90.0, 90.0) * DegreesToRadians;
        var cosLat = Math.Cos(lat);
        return new UnitVector3(
            cosLat * Math.Cos(lon),
            cosLat * Math.Sin(lon),
            Math.Sin(lat));
    }

    internal static (double LongitudeDegrees, double LatitudeDegrees) CellToGeographic(
        MapSpatialContext? spatialContext,
        int width,
        int height,
        double x,
        double y)
    {
        if (spatialContext is not null &&
            spatialContext.SpatialReference.GridWidth == width &&
            spatialContext.SpatialReference.GridHeight == height)
        {
            var geo = spatialContext.GridToGeographic(new GridCoordinate(x + 0.5, y + 0.5));
            return (geo.LongitudeDegrees, geo.LatitudeDegrees);
        }

        var lonDeg = -180.0 + ((x + 0.5) / Math.Max(1, width)) * 360.0;
        var latDeg = 90.0 - ((y + 0.5) / Math.Max(1, height)) * 180.0;
        return (lonDeg, latDeg);
    }

    internal static UnitVector3 CellToUnitVector(MapSpatialContext? spatialContext, int width, int height, double x, double y)
    {
        var (lonDeg, latDeg) = CellToGeographic(spatialContext, width, height, x, y);
        return GeoToUnitVector(lonDeg, latDeg);
    }

    /// <summary>
    /// Returns the local orthonormal (East, North) tangent vectors on the unit sphere at the specified geographic position.
    /// </summary>
    internal static (UnitVector3 East, UnitVector3 North) LocalTangentBasis(double longitudeDegrees, double latitudeDegrees)
    {
        var lon = longitudeDegrees * DegreesToRadians;
        var lat = Math.Clamp(latitudeDegrees, -89.999, 89.999) * DegreesToRadians;
        var sinLon = Math.Sin(lon);
        var cosLon = Math.Cos(lon);
        var sinLat = Math.Sin(lat);
        var cosLat = Math.Cos(lat);

        var east = new UnitVector3(-sinLon, cosLon, 0.0);
        var north = new UnitVector3(-sinLat * cosLon, -sinLat * sinLon, cosLat);
        return (east, north);
    }

    /// <summary>
    /// Converts a grid-aligned tangent vector (<c>+X</c> = East, <c>+Y</c> = South) into 3D geocentric tangent space.
    /// </summary>
    internal static UnitVector3 LocalGridVectorTo3D(double longitudeDegrees, double latitudeDegrees, double vxEast, double vySouth)
    {
        var (east, north) = LocalTangentBasis(longitudeDegrees, latitudeDegrees);
        return east * vxEast - north * vySouth;
    }

    /// <summary>
    /// Evaluates rigid-body surface velocity <c>omega × p</c> projected onto grid-aligned tangent coordinates
    /// (<c>+X</c> = East, <c>+Y</c> = South).
    /// </summary>
    internal static GridVector EvaluateAngularVelocity(UnitVector3 omega, double longitudeDegrees, double latitudeDegrees)
    {
        var position = GeoToUnitVector(longitudeDegrees, latitudeDegrees);
        var velocity3D = omega.Cross(position);
        var (east, north) = LocalTangentBasis(longitudeDegrees, latitudeDegrees);
        var vEast = velocity3D.Dot(east);
        var vNorth = velocity3D.Dot(north);
        return new GridVector(vEast, -vNorth);
    }

    internal static GridVector EvaluateEulerVelocity(EulerPole pole, double longitudeDegrees, double latitudeDegrees)
    {
        var axis = new UnitVector3(pole.AxisX, pole.AxisY, pole.AxisZ).Normalized();
        return EvaluateAngularVelocity(axis * pole.AngularVelocity, longitudeDegrees, latitudeDegrees);
    }

    internal static GridVector EvaluatePlateVelocity(
        PlateDomain plate,
        MapSpatialContext? spatialContext,
        int width,
        int height,
        double x,
        double y,
        bool useSphericalKinematics)
    {
        if (useSphericalKinematics && IsSpherical(spatialContext) && plate.EulerPole is { } pole)
        {
            var (lonDeg, latDeg) = CellToGeographic(spatialContext, width, height, x, y);
            return EvaluateEulerVelocity(pole, lonDeg, latDeg);
        }

        return plate.Motion;
    }

    internal static EulerPole ToEulerPole(UnitVector3 omega)
    {
        var speed = omega.Length;
        if (speed <= 1e-12)
            return new EulerPole(0.0, 0.0, 1.0, 0.0);

        return new EulerPole(omega.X / speed, omega.Y / speed, omega.Z / speed, speed);
    }

    internal static UnitVector3 ToAngularVector(EulerPole pole)
    {
        var axis = new UnitVector3(pole.AxisX, pole.AxisY, pole.AxisZ).Normalized();
        return axis * pole.AngularVelocity;
    }

    /// <summary>Rotates <paramref name="vector"/> around unit axis <paramref name="unitAxis"/> by <paramref name="angleRadians"/> (Rodrigues formula).</summary>
    internal static UnitVector3 RotateAroundAxis(UnitVector3 vector, UnitVector3 unitAxis, double angleRadians)
    {
        var cos = Math.Cos(angleRadians);
        var sin = Math.Sin(angleRadians);
        var cross = unitAxis.Cross(vector);
        var dot = unitAxis.Dot(vector);
        return (vector * cos + cross * sin + unitAxis * (dot * (1.0 - cos))).Normalized();
    }

    /// <summary>Converts a geocentric unit vector back to <c>(LongitudeDegrees, LatitudeDegrees)</c>.</summary>
    internal static (double LongitudeDegrees, double LatitudeDegrees) UnitVectorToGeo(UnitVector3 vector)
    {
        var unit = vector.Normalized();
        var latDeg = Math.Asin(Math.Clamp(unit.Z, -1.0, 1.0)) * (180.0 / Math.PI);
        var lonDeg = Math.Atan2(unit.Y, unit.X) * (180.0 / Math.PI);
        return (lonDeg, latDeg);
    }

    /// <summary>
    /// Converts a geocentric unit vector to a discrete grid cell within the active spatial domain, respecting
    /// <see cref="IGridTopology"/> and projection bounds. Returns <see langword="false"/> when outside the map.
    /// </summary>
    internal static bool TryUnitVectorToCell(
        UnitVector3 vector,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        int width,
        int height,
        out GridPoint cell)
    {
        var (lonDeg, latDeg) = UnitVectorToGeo(vector);
        double gx;
        double gy;

        if (spatialContext is not null &&
            spatialContext.SpatialReference.GridWidth == width &&
            spatialContext.SpatialReference.GridHeight == height)
        {
            var reference = spatialContext.SpatialReference;
            if (latDeg < reference.SouthLatitude || latDeg > reference.NorthLatitude)
            {
                cell = default;
                return false;
            }

            if (reference.GridMapping == GridMappingKind.WebMercator &&
                Math.Abs(latDeg) > WebMercatorGridMapping.WebMercatorLatitudeLimit)
            {
                cell = default;
                return false;
            }

            var gridCoord = spatialContext.GeographicToGrid(new GeoCoordinate(lonDeg, latDeg));
            gx = gridCoord.X;
            gy = gridCoord.Y;
        }
        else
        {
            gx = ((lonDeg + 180.0) / 360.0) * width;
            gy = ((90.0 - latDeg) / 180.0) * height;
        }

        if (!double.IsFinite(gx) || !double.IsFinite(gy))
        {
            cell = default;
            return false;
        }

        var iy = (int)Math.Floor(gy);
        if (iy < 0 || iy >= height)
        {
            cell = default;
            return false;
        }

        var ix = (int)Math.Floor(gx);
        if (topology is CylindricalXTopology)
        {
            ix = GridTopologyMath.NormalizeX(topology, ix);
        }
        else if (ix < 0 || ix >= width)
        {
            cell = default;
            return false;
        }

        cell = new GridPoint(ix, iy);
        return true;
    }

    internal static double GreatCircleDistanceKm(UnitVector3 a, UnitVector3 b, double radiusKm) =>
        a.AngleTo(b) * radiusKm;

    internal static double PhysicalDistanceKm(
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        int width,
        int height,
        GridPoint a,
        GridPoint b)
    {
        if (IsSpherical(spatialContext))
        {
            var radiusKm = ResolvePlanetRadiusKm(spatialContext);
            var va = CellToUnitVector(spatialContext, width, height, a.X, a.Y);
            var vb = CellToUnitVector(spatialContext, width, height, b.X, b.Y);
            return GreatCircleDistanceKm(va, vb, radiusKm);
        }

        var dxCells = GridTopologyMath.WrappedDeltaX(topology, b.X - a.X);
        var dyCells = b.Y - a.Y;
        var dxKm = dxCells * rows[0].StepXKm;
        var dyKm = dyCells * rows[0].StepYKm;
        return Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
    }

    /// <summary>Symmetric step cost in kilometers between adjacent cells across a cardinal or diagonal offset.</summary>
    internal static double StepCostKm(CellMetricRow[] rows, int fromY, int toY, int dx, int dy)
    {
        if (dy == 0)
            return rows[fromY].StepXKm;

        var dyKm = 0.5 * (rows[fromY].StepYKm + rows[toY].StepYKm);
        if (dx == 0)
            return dyKm;

        var dxKm = 0.5 * (rows[fromY].StepXKm + rows[toY].StepXKm);
        return Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
    }

    /// <summary>
    /// Computes physical-kilometer distances from all cells satisfying <paramref name="isSource"/>
    /// using an 8-neighbor latitude-weighted Dijkstra pass respecting <paramref name="topology"/>.
    /// </summary>
    internal static double[] ComputeWeightedDistanceKm(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        Func<int, bool> isSource,
        double maxDistanceKm = double.PositiveInfinity)
    {
        var length = width * height;
        var distance = new double[length];
        Array.Fill(distance, double.PositiveInfinity);
        var queue = new PriorityQueue<int, double>();

        for (var i = 0; i < length; i++)
        {
            if (!isSource(i))
                continue;

            distance[i] = 0.0;
            queue.Enqueue(i, 0.0);
        }

        while (queue.Count > 0)
        {
            queue.TryDequeue(out var currentIndex, out var queuedDist);
            if (queuedDist > distance[currentIndex] + 1e-9)
                continue;

            var cx = currentIndex % width;
            var cy = currentIndex / width;
            var current = new GridPoint(cx, cy);

            foreach (var (dx, dy) in EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;

                var neighborIndex = neighbor.Y * width + neighbor.X;
                var nextDist = queuedDist + StepCostKm(rows, cy, neighbor.Y, dx, dy);
                if (nextDist > maxDistanceKm || nextDist >= distance[neighborIndex] - 1e-9)
                    continue;

                distance[neighborIndex] = nextDist;
                queue.Enqueue(neighborIndex, nextDist);
            }
        }

        return distance;
    }

    /// <summary>
    /// Runs multi-source weighted Dijkstra (optionally restricted by <paramref name="canEnter"/> and modulated
    /// by <paramref name="stepMultiplier"/>) returning both distance in km and winning seed ID per cell.
    /// </summary>
    internal static (double[] DistanceKm, int[] OwnerId) ComputeMultiSourceDomainKm(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        IEnumerable<(GridPoint Point, int OwnerId)> seeds,
        Func<int, bool>? canEnter = null,
        Func<int, int, double>? stepMultiplier = null,
        double maxDistanceKm = double.PositiveInfinity)
    {
        var length = width * height;
        var distance = new double[length];
        var owner = new int[length];
        Array.Fill(distance, double.PositiveInfinity);
        var queue = new PriorityQueue<(int Index, int OwnerId), (double Dist, int OwnerId, int Index)>();

        foreach (var (point, ownerId) in seeds)
        {
            var index = point.Y * width + point.X;
            if (canEnter is not null && !canEnter(index))
                continue;

            if (distance[index] == 0.0 && owner[index] > 0 && owner[index] <= ownerId)
                continue;

            distance[index] = 0.0;
            owner[index] = ownerId;
            queue.Enqueue((index, ownerId), (0.0, ownerId, index));
        }

        while (queue.Count > 0)
        {
            queue.TryDequeue(out var item, out var priority);
            var currentIndex = item.Index;
            var currentOwner = item.OwnerId;
            if (priority.Dist > distance[currentIndex] + 1e-9 || owner[currentIndex] != currentOwner)
                continue;

            var cx = currentIndex % width;
            var cy = currentIndex / width;
            var current = new GridPoint(cx, cy);

            foreach (var (dx, dy) in EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;

                var neighborIndex = neighbor.Y * width + neighbor.X;
                if (canEnter is not null && !canEnter(neighborIndex))
                    continue;

                var mult = stepMultiplier is null ? 1.0 : Math.Max(0.1, stepMultiplier(neighborIndex, currentOwner));
                var nextDist = priority.Dist + StepCostKm(rows, cy, neighbor.Y, dx, dy) * mult;
                if (nextDist > maxDistanceKm)
                    continue;

                var existingDist = distance[neighborIndex];
                if (nextDist > existingDist + 1e-9)
                    continue;

                if (Math.Abs(nextDist - existingDist) <= 1e-9 && owner[neighborIndex] > 0 && owner[neighborIndex] <= currentOwner)
                    continue;

                distance[neighborIndex] = nextDist;
                owner[neighborIndex] = currentOwner;
                queue.Enqueue((neighborIndex, currentOwner), (nextDist, currentOwner, neighborIndex));
            }
        }

        return (distance, owner);
    }

    internal static double ComputeTotalAreaKm2(CellMetricRow[] rows, int width)
    {
        var total = 0.0;
        for (var y = 0; y < rows.Length; y++)
            total += rows[y].AreaKm2 * width;
        return total;
    }

    internal static double ComputeCharacteristicExtentKm(CellMetricRow[] rows, int width)
    {
        var midRow = rows[rows.Length / 2];
        var widthKm = midRow.StepXKm * width;
        var heightKm = 0.0;
        for (var y = 0; y < rows.Length; y++)
            heightKm += rows[y].StepYKm;
        return Math.Min(widthKm, heightKm);
    }
}
