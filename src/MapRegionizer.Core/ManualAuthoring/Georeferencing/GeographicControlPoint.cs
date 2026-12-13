using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.ManualAuthoring.Georeferencing;

/// <summary>Coordinate space in which a <see cref="GeographicControlPoint"/> is anchored.</summary>
public enum GeographicControlPointAnchorKind
{
    /// <summary>Anchored directly in authoring map units.</summary>
    MapUnits,
    /// <summary>Anchored in normalized [0, 1] UV coordinates of a background image.</summary>
    BackgroundImageUv
}

/// <summary>Whether a <see cref="GeographicControlPoint"/> participates in parameter fitting or independent validation.</summary>
public enum GeographicControlPointRole
{
    /// <summary>Used to fit georeferencing calibration parameters.</summary>
    Calibration,
    /// <summary>Held out from fitting to evaluate independent residual error.</summary>
    Validation
}

/// <summary>A known geographic location tied to an authoring map or background image.</summary>
/// <param name="Id">Positive unique identifier for the control point.</param>
/// <param name="Name">Human-readable label for diagnostics and UI display.</param>
/// <param name="AnchorKind">Coordinate space used to locate the control point on the canvas or background image.</param>
/// <param name="Role">Whether this point is used for calibration fitting or held-out validation.</param>
/// <param name="GeographicPosition">Known target geographic coordinate in degrees (longitude in [-180, 180], latitude in [-90, 90]).</param>
/// <param name="MapPosition">Anchor position in authoring map units when <paramref name="AnchorKind"/> is <see cref="GeographicControlPointAnchorKind.MapUnits"/>.</param>
/// <param name="BackgroundU">Normalized horizontal image coordinate in [0, 1] when anchored to a background image.</param>
/// <param name="BackgroundV">Normalized vertical image coordinate in [0, 1] when anchored to a background image.</param>
/// <param name="IsActive">Whether the control point is included when solving or evaluating calibration.</param>
/// <param name="BackgroundPlacementAtCapture">Optional background image placement snapshot recorded when the point was captured.</param>
/// <param name="BackgroundImageId">Optional identifier of the background image associated with this control point.</param>
/// <param name="SourceReferenceAtCapture">Optional source spatial reference snapshot recorded when the point was captured.</param>
public sealed record GeographicControlPoint(
    int Id,
    string Name,
    GeographicControlPointAnchorKind AnchorKind,
    GeographicControlPointRole Role,
    GeoCoordinate GeographicPosition,
    MapPoint? MapPosition = null,
    double? BackgroundU = null,
    double? BackgroundV = null,
    bool IsActive = true,
    BackgroundImagePlacement? BackgroundPlacementAtCapture = null,
    string? BackgroundImageId = null,
    MapSpatialReference? SourceReferenceAtCapture = null);

/// <summary>The image's independent placement in map units, including its display rotation.</summary>
/// <param name="X">Unrotated left edge X coordinate in map units.</param>
/// <param name="Y">Unrotated top edge Y coordinate in map units.</param>
/// <param name="Width">Positive image width in map units.</param>
/// <param name="Height">Positive image height in map units.</param>
/// <param name="RotationDegrees">Clockwise rotation in degrees around the image center.</param>
public sealed record BackgroundImagePlacement(
    double X,
    double Y,
    double Width,
    double Height,
    double RotationDegrees = 0)
{
    /// <summary>Transforms normalized image UV coordinates to authoring map units, applying center rotation.</summary>
    /// <param name="u">Finite horizontal image coordinate (0 at left edge, 1 at right edge).</param>
    /// <param name="v">Finite vertical image coordinate (0 at top edge, 1 at bottom edge).</param>
    /// <returns>The corresponding position in map units.</returns>
    public MapPoint ToMapPoint(double u, double v)
    {
        Validate();
        if (!double.IsFinite(u) || !double.IsFinite(v))
            throw new ArgumentOutOfRangeException(nameof(u), "Background image coordinates must be finite.");
        var centerX = X + Width / 2;
        var centerY = Y + Height / 2;
        var pointX = X + u * Width;
        var pointY = Y + v * Height;
        var angle = RotationDegrees * Math.PI / 180;
        var dx = pointX - centerX;
        var dy = pointY - centerY;
        return new MapPoint(centerX + dx * Math.Cos(angle) - dy * Math.Sin(angle), centerY + dx * Math.Sin(angle) + dy * Math.Cos(angle));
    }

    /// <summary>Transforms a position in authoring map units to normalized image UV coordinates, inverting center rotation.</summary>
    /// <param name="mapPosition">Position in authoring map units.</param>
    /// <returns>Normalized <c>(U, V)</c> image coordinates, which may lie outside [0, 1] if outside the image bounds.</returns>
    public (double U, double V) ToImageUv(MapPoint mapPosition)
    {
        Validate();
        var centerX = X + Width / 2;
        var centerY = Y + Height / 2;
        var dx = mapPosition.X - centerX;
        var dy = mapPosition.Y - centerY;
        var angle = -RotationDegrees * Math.PI / 180;
        var unrotatedX = centerX + dx * Math.Cos(angle) - dy * Math.Sin(angle);
        var unrotatedY = centerY + dx * Math.Sin(angle) + dy * Math.Cos(angle);
        return ((unrotatedX - X) / Width, (unrotatedY - Y) / Height);
    }

    /// <summary>Validates that position and rotation are finite and dimensions are positive.</summary>
    public void Validate()
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) || !double.IsFinite(Height) || Width <= 0 || Height <= 0 || !double.IsFinite(RotationDegrees))
            throw new ArgumentException("Background image placement must have finite position, positive size, and finite rotation.");
    }
}

/// <summary>Serializable inverse-map recipe for rebuilding a transformed background from its source image.</summary>
/// <param name="SourceReference">Spatial reference of the source authoring canvas.</param>
/// <param name="TargetReference">Spatial reference of the reprojected target canvas.</param>
/// <param name="SourcePlacement">Placement of the source background image in source map units.</param>
/// <param name="SourceLongitudeOffsetDegrees">Additional longitude offset in degrees applied to source coordinates.</param>
/// <param name="CalibrationParameters">Optional fitted geographic calibration parameters applied during reprojection.</param>
/// <param name="SourceImageId">Optional identifier of the source background image.</param>
public sealed record BackgroundReprojectionState(
    MapSpatialReference SourceReference,
    MapSpatialReference TargetReference,
    BackgroundImagePlacement SourcePlacement,
    double SourceLongitudeOffsetDegrees = 0,
    GeographicCalibrationParameters? CalibrationParameters = null,
    string? SourceImageId = null);

/// <summary>Stable, JSON-friendly parameters for the MVP geographic correction model.</summary>
/// <param name="Version">Schema version of the calibration parameter model.</param>
/// <param name="SourceMapping">Grid projection kind assumed for the source canvas.</param>
/// <param name="LongitudeOffsetDegrees">Fitted longitude shift in degrees applied to source coordinates.</param>
/// <param name="SourceSouthLatitude">Fitted southern latitude bound in degrees.</param>
/// <param name="SourceNorthLatitude">Fitted northern latitude bound in degrees.</param>
/// <param name="IsApplied">Whether the calibration has been applied to the draft geography.</param>
/// <param name="IsAppliedToBackground">Whether the calibration has been applied to the background image.</param>
/// <param name="SourceReference">Optional source spatial reference used when fitting these parameters.</param>
public sealed record GeographicCalibrationParameters(
    int Version,
    GridMappingKind SourceMapping,
    double LongitudeOffsetDegrees,
    double SourceSouthLatitude,
    double SourceNorthLatitude,
    bool IsApplied = false,
    bool IsAppliedToBackground = false,
    MapSpatialReference? SourceReference = null);

/// <summary>Per-control-point error measurement comparing expected and calibrated geographic coordinates.</summary>
/// <param name="ControlPointId">Identifier of the evaluated control point.</param>
/// <param name="Name">Label of the evaluated control point.</param>
/// <param name="Role">Role of the control point (calibration or validation).</param>
/// <param name="Expected">Known target geographic coordinate in degrees.</param>
/// <param name="Before">Geographic coordinate produced by the uncalibrated source reference.</param>
/// <param name="After">Geographic coordinate produced after applying the fitted calibration.</param>
/// <param name="DeltaLongitudeDegrees">Normalized longitude residual (<c>After - Expected</c>) in degrees.</param>
/// <param name="DeltaLatitudeDegrees">Latitude residual (<c>After - Expected</c>) in degrees.</param>
/// <param name="AngularErrorDegrees">Great-circle angular distance between <paramref name="After"/> and <paramref name="Expected"/> in degrees.</param>
public sealed record GeographicPointResidual(
    int ControlPointId,
    string Name,
    GeographicControlPointRole Role,
    GeoCoordinate Expected,
    GeoCoordinate Before,
    GeoCoordinate After,
    double DeltaLongitudeDegrees,
    double DeltaLatitudeDegrees,
    double AngularErrorDegrees);

/// <summary>Aggregate accuracy metrics across calibration and held-out validation control points.</summary>
/// <param name="CalibrationPointCount">Number of active calibration points used to fit the model.</param>
/// <param name="ValidationPointCount">Number of active validation points evaluated independently.</param>
/// <param name="CalibrationRmsDegrees">Root-mean-square angular error over calibration points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="CalibrationMaximumDegrees">Maximum angular error over calibration points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="ValidationRmsDegrees">Root-mean-square angular error over validation points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="ValidationP95Degrees">95th-percentile angular error over validation points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="ValidationMaximumDegrees">Maximum angular error over validation points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="ValidationTargetReached">True when validation points exist and both P95 and maximum errors meet the configured thresholds.</param>
/// <param name="ValidationStatus">Human-readable summary of the validation outcome.</param>
/// <param name="CalibrationMeanAbsoluteLongitudeErrorDegrees">Mean absolute longitude error over calibration points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="CalibrationMeanAbsoluteLatitudeErrorDegrees">Mean absolute latitude error over calibration points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="ValidationMeanAbsoluteLongitudeErrorDegrees">Mean absolute longitude error over validation points in degrees, or <see cref="double.NaN"/> if none.</param>
/// <param name="ValidationMeanAbsoluteLatitudeErrorDegrees">Mean absolute latitude error over validation points in degrees, or <see cref="double.NaN"/> if none.</param>
public sealed record GeographicCalibrationMetrics(
    int CalibrationPointCount,
    int ValidationPointCount,
    double CalibrationRmsDegrees,
    double CalibrationMaximumDegrees,
    double ValidationRmsDegrees,
    double ValidationP95Degrees,
    double ValidationMaximumDegrees,
    bool ValidationTargetReached,
    string ValidationStatus,
    double CalibrationMeanAbsoluteLongitudeErrorDegrees = double.NaN,
    double CalibrationMeanAbsoluteLatitudeErrorDegrees = double.NaN,
    double ValidationMeanAbsoluteLongitudeErrorDegrees = double.NaN,
    double ValidationMeanAbsoluteLatitudeErrorDegrees = double.NaN);

/// <summary>Diagnostic message produced while validating or solving a geographic calibration request.</summary>
/// <param name="Code">Stable machine-readable diagnostic code.</param>
/// <param name="Message">Human-readable diagnostic description.</param>
/// <param name="IsError">True if this diagnostic blocks a successful calibration result.</param>
/// <param name="ControlPointId">Optional identifier of the control point associated with this diagnostic.</param>
public sealed record GeographicCalibrationDiagnostic(
    string Code,
    string Message,
    bool IsError = false,
    int? ControlPointId = null);

/// <summary>Result of solving a parametric georeferencing calibration request.</summary>
/// <param name="Parameters">Fitted calibration parameters, or <see langword="null"/> when calibration failed.</param>
/// <param name="Residuals">Per-point residuals for all resolved active control points.</param>
/// <param name="Metrics">Aggregate accuracy metrics, or <see langword="null"/> when calibration failed.</param>
/// <param name="Diagnostics">Errors and warnings recorded during calibration.</param>
/// <param name="IsSuccessful">True when calibration succeeded without blocking errors.</param>
public sealed record GeographicCalibrationResult(
    GeographicCalibrationParameters? Parameters,
    IReadOnlyList<GeographicPointResidual> Residuals,
    GeographicCalibrationMetrics? Metrics,
    IReadOnlyList<GeographicCalibrationDiagnostic> Diagnostics,
    bool IsSuccessful);
