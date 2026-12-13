using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using NetTopologySuite.Geometries;

namespace MapRegionizer.Core.Generation;

/// <summary>
/// Stateless high-level facade that runs a <see cref="MapGenerationPipeline"/> to completion
/// and returns the resulting <see cref="GeneratedMap"/>.
/// </summary>
public sealed class MapGenerator
{
    private readonly GeometryFactory _geometryFactory;
    private readonly MapGenerationPipeline _pipeline;

    /// <summary>Creates a generator with the default <see cref="GeometryFactory"/> and default pipeline.</summary>
    public MapGenerator()
        : this(new GeometryFactory(), MapGenerationPipelineBuilder.CreateDefault().Build())
    {
    }

    /// <summary>Creates a generator using the supplied <paramref name="geometryFactory"/> and default pipeline.</summary>
    public MapGenerator(GeometryFactory geometryFactory)
        : this(geometryFactory, MapGenerationPipelineBuilder.CreateDefault().Build())
    {
    }

    /// <summary>Creates a generator using the default <see cref="GeometryFactory"/> and the supplied <paramref name="pipeline"/>.</summary>
    public MapGenerator(MapGenerationPipeline pipeline)
        : this(new GeometryFactory(), pipeline)
    {
    }

    /// <summary>Creates a generator with explicit <paramref name="geometryFactory"/> and <paramref name="pipeline"/> instances.</summary>
    public MapGenerator(GeometryFactory geometryFactory, MapGenerationPipeline pipeline)
    {
        _geometryFactory = geometryFactory;
        _pipeline = pipeline;
    }

    /// <summary>Generates a map directly from <paramref name="mask"/> using legacy isolated spatial semantics.</summary>
    public GeneratedMap Generate(MapMask mask, MapGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(mask);
        options ??= new MapGenerationOptions();
        var session = MapGenerationSession.Create(mask, options, _pipeline, _geometryFactory);
        session.RunFull();
        return session.CurrentMap;
    }

    /// <summary>Generates an aligned spatial request, executing on its working domain and cropping at the end.</summary>
    public GeneratedMap Generate(MapGenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var session = MapGenerationSession.Create(request, _pipeline, _geometryFactory);
        session.RunFull();
        return session.CurrentMap;
    }
}
