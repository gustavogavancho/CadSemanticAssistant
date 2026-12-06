using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CatalogFootprintProjectorTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory, "TestData", "catalogo_bloques.v1.json");

    [Fact]
    public void Catalog_HasNineProjectableFootprints()
    {
        BlockCatalog catalog = new JsonBlockCatalogProvider(CatalogPath).GetCatalog();
        Assert.Equal(9, catalog.CatalogItems.Length);
        foreach (CatalogBlockDefinition definition in catalog.CatalogItems)
        {
            WorldFootprint2D footprint = CatalogFootprintProjector.Project(definition.Footprint,
                new CadPose2D(new CadPoint2D(0, 0), 0));
            Assert.True(footprint.Bounds.WidthMm > 0);
            Assert.True(footprint.Bounds.HeightMm > 0);
        }
    }

    [Fact]
    public void RackPolygon_ProjectsTranslationAndNinetyDegreeRotation()
    {
        BlockCatalog catalog = new JsonBlockCatalogProvider(CatalogPath).GetCatalog();
        CatalogFootprint definition = catalog.FindByBlockName("RACK_SC2_A")!.Footprint;
        WorldPolygon2D polygon = Assert.IsType<WorldPolygon2D>(
            CatalogFootprintProjector.Project(definition,
                new CadPose2D(new CadPoint2D(250, 500), Math.PI / 2)));

        Assert.Equal(-750, polygon.Bounds.MinX, 6);
        Assert.Equal(250, polygon.Bounds.MaxX, 6);
        Assert.Equal(500, polygon.Bounds.MinY, 6);
        Assert.Equal(4500, polygon.Bounds.MaxY, 6);
        Assert.Equal(4, polygon.Vertices.Count);
    }

    [Fact]
    public void RotatedCircle_TransformsLocalCenter()
    {
        CatalogFootprint definition = new()
        {
            Kind = "circle",
            CenterLocalMm = [100, 0],
            RadiusMm = 50,
            Anchor = "center"
        };
        WorldCircle2D circle = Assert.IsType<WorldCircle2D>(
            CatalogFootprintProjector.Project(definition,
                new CadPose2D(new CadPoint2D(1000, 2000), Math.PI / 2)));
        Assert.Equal(1000, circle.CenterMm.XMm, 6);
        Assert.Equal(2100, circle.CenterMm.YMm, 6);
        Assert.Equal(50.0, circle.RadiusMm);
    }

    [Fact]
    public void NonFinitePose_IsRejected()
    {
        CatalogFootprint definition = new() { Kind = "circle", CenterLocalMm = [0, 0], RadiusMm = 100 };
        Assert.Throws<ArgumentOutOfRangeException>(() => CatalogFootprintProjector.Project(definition,
            new CadPose2D(new CadPoint2D(double.NaN, 0), 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => CatalogFootprintProjector.Project(definition,
            new CadPose2D(new CadPoint2D(0, 0), double.PositiveInfinity)));
    }
}
