using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadDrawingGeometryContextNormalizer2DTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory,
        "TestData", "catalogo_bloques.v1.json");

    private static CadDrawingGeometryContextNormalizer2D CreateNormalizer()
    {
        return new CadDrawingGeometryContextNormalizer2D(new JsonBlockCatalogProvider(CatalogPath));
    }

    private static CapturedCadBlock2D Block(string key = "drawing-1:A", string name = "RACK_SC2_A",
        double x = 1200, double y = 600, double rotation = 0,
        double z = 0, double sx = 1, double sy = 1, double sz = 1,
        double nx = 0, double ny = 0, double nz = 1,
        bool isDynamic = false, bool isExternal = false,
        bool duplicateTags = false, IReadOnlyDictionary<string, string?>? attrs = null)
    {
        return new CapturedCadBlock2D
        {
            Key = key,
            BlockName = name,
            Layer = "RACKS",
            XMm = x,
            YMm = y,
            ZMm = z,
            RotationRadians = rotation,
            ScaleX = sx,
            ScaleY = sy,
            ScaleZ = sz,
            NormalX = nx,
            NormalY = ny,
            NormalZ = nz,
            IsDynamic = isDynamic,
            IsExternalReference = isExternal,
            HasDuplicateAttributeTags = duplicateTags,
            Attributes = attrs ?? new Dictionary<string, string?>
            {
                ["INSTANCE_CODE"] = "R-001",
                ["MODEL"] = "SC2"
            }
        };
    }

    private static CapturedCadDrawing2D Drawing(
        IReadOnlyList<CapturedCadBlock2D>? blocks = null,
        IReadOnlyList<string>? selected = null,
        IReadOnlyList<string>? nonBlocks = null,
        int units = 4, string token = "drawing-1")
    {
        return new CapturedCadDrawing2D
        {
            DrawingToken = token,
            DrawingName = "Example.dwg",
            InsertionUnitsCode = units,
            Blocks = blocks ?? [Block()],
            SelectedKeys = selected ?? [],
            NonBlockEntityKeys = nonBlocks ?? []
        };
    }

    private static CadDrawingGeometryContext2D Normalize(CapturedCadDrawing2D drawing)
    {
        return CreateNormalizer().Normalize(drawing);
    }

    [Fact]
    public void NormalKnownModel_ExposesPoseAttributesAndInstanceCode()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(selected: ["drawing-1:A"]));

        Assert.True(snapshot.IsSafeForGeometryPlanning);
        Assert.Empty(snapshot.Issues);
        CadGeometryBlockContext2D block = Assert.Single(snapshot.Blocks);
        ExistingGeometryReference2D reference = Assert.Single(snapshot.Existing);
        Assert.Equal("drawing-1:A", block.Placement.Key);
        Assert.Equal("RACK_SC2_A", reference.Placement.BlockName);
        Assert.Equal(new CadPose2D(new CadPoint2D(1200, 600), 0), reference.Placement.Pose);
        Assert.Equal("R-001", reference.InstanceCode);
        Assert.Equal("SC2", block.Attributes["MODEL"]);
        Assert.Equal("RACKS", block.Layer);
        Assert.Equal("drawing-1:A", Assert.Single(snapshot.SelectedExistingKeys));
    }

    [Fact]
    public void LegacyBlockWithoutInstanceCode_IsRecognizedByKey()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(attrs: new Dictionary<string, string?>())]));

        Assert.True(snapshot.IsSafeForGeometryPlanning);
        Assert.Null(Assert.Single(snapshot.Existing).InstanceCode);
        Assert.Equal("drawing-1:A", Assert.Single(snapshot.Existing).Placement.Key);
    }

    [Fact]
    public void InstanceCode_IsReadCaseInsensitivelyAndTrimmed()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(attrs: new Dictionary<string, string?> { ["instance_code"] = "  machine-01  " })]));

        Assert.True(snapshot.IsSafeForGeometryPlanning);
        Assert.Equal("machine-01", Assert.Single(snapshot.Existing).InstanceCode);
    }

    [Fact]
    public void EmptyModelSpace_CanBeSafe()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks: []));
        Assert.True(snapshot.IsSafeForGeometryPlanning);
        Assert.Empty(snapshot.Existing);
    }

    [Fact]
    public void AllNineCatalogModels_AreAccepted()
    {
        string[] models =
        [
            "RACK_SC1_A", "RACK_SC2_A", "RACK_SC3_A", "MACHINE_A",
            "MACHINE_B", "MACHINE_C", "MACHINE_D", "BEACON_A", "BUTTON_STATION_A"
        ];
        List<CapturedCadBlock2D> captures = [];
        for (int i = 0; i < models.Length; i++)
        {
            captures.Add(Block(key: "drawing-1:" + i, name: models[i],
                attrs: new Dictionary<string, string?>()));
        }
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(captures));
        Assert.True(snapshot.IsSafeForGeometryPlanning);
        Assert.Equal(9, snapshot.Existing.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    public void NonMillimetreDrawing_IsBlocked(int units)
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(units: units));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-003");
    }

    [Fact]
    public void UnknownBlock_CannotDisappearFromCollisionCheck()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(name: "INVISIBLE_UNKNOWN_BLOCK")]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-007");
        Assert.Empty(snapshot.Existing);
    }

    [Fact]
    public void AnyNonBlockEntity_PreventsIncompleteGeometry()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(nonBlocks: ["drawing-1:PLINE"]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-005");
    }

    [Fact]
    public void DynamicBlock_IsBlockedUntilItsFootprintIsVerified()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(isDynamic: true)]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-008");
    }

    [Fact]
    public void ExternalReference_IsBlockedUntilItsFootprintIsVerified()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(isExternal: true)]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-008");
    }

    [Theory]
    [InlineData(2, 1, 1)]
    [InlineData(1, -1, 1)]
    [InlineData(1, 1, 1.1)]
    public void ScaledOrMirroredBlocks_AreNotInterpretedAsRigid2D(double sx, double sy, double sz)
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(sx: sx, sy: sy, sz: sz)]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-009");
    }

    [Theory]
    [InlineData(0, 0, -1)]
    [InlineData(0.5, 0, 0.866025403784439)]
    public void TiltedOrReversedNormals_AreBlocked(double nx, double ny, double nz)
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(nx: nx, ny: ny, nz: nz)]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-009");
    }

    [Fact]
    public void NonzeroZ_IsBlocked()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks: [Block(z: 5)]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-009");
    }

    [Fact]
    public void NonfiniteRotation_IsBlocked()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(rotation: double.NaN)]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-009");
    }

    [Fact]
    public void DuplicateHandles_AreNotMergedSilently()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(), Block(key: "drawing-1:a")]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-006");
    }

    [Fact]
    public void DuplicateInstanceCodes_AreFlaggedAsAmbiguous()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(), Block(key: "drawing-1:B", attrs: new Dictionary<string, string?>
            {
                ["INSTANCE_CODE"] = "r-001"
            })]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-011");
    }

    [Fact]
    public void DuplicateAttributeTags_AreFlagged()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(blocks:
            [Block(duplicateTags: true)]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-010");
    }

    [Fact]
    public void SelectionOutsideModelSpace_IsBlocked()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(selected:
            ["drawing-1:NOT_IN_MODELSPACE"]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-012");
    }

    [Fact]
    public void EmptySelectedKey_IsBlocked()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(selected: [" "]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-012");
    }

    [Fact]
    public void SelectedKeys_AreSortedAndDeduplicated()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(
            blocks: [Block(key: "drawing-1:B", attrs: new Dictionary<string, string?>()),
                Block(key: "drawing-1:A")],
            selected: ["drawing-1:B", "drawing-1:A", "drawing-1:a"]));

        Assert.True(snapshot.IsSafeForGeometryPlanning);
        Assert.Equal(new[] { "drawing-1:A", "drawing-1:B" }, snapshot.SelectedExistingKeys.ToArray());
        Assert.Equal(new[] { "drawing-1:A", "drawing-1:B" },
            snapshot.Existing.Select(item => item.Placement.Key).ToArray());
    }

    [Fact]
    public void ChangingCaptureAfterNormalize_DoesNotMutateSnapshotAttributes()
    {
        Dictionary<string, string?> sourceAttributes = new()
        {
            ["INSTANCE_CODE"] = "ORIGINAL"
        };
        CapturedCadDrawing2D source = Drawing(blocks:
            [Block(attrs: sourceAttributes)]);
        CadDrawingGeometryContext2D snapshot = Normalize(source);
        sourceAttributes["INSTANCE_CODE"] = "CHANGED";

        Assert.Equal("ORIGINAL", Assert.Single(snapshot.Existing).InstanceCode);
        Assert.Equal("ORIGINAL", Assert.Single(snapshot.Blocks).Attributes["INSTANCE_CODE"]);
    }

    [Fact]
    public void CrossDocumentEntityKey_IsRejected()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(
            token: "DIFFERENT-DOCUMENT", blocks: [Block(key: "drawing-1:A")]));
        Assert.False(snapshot.IsSafeForGeometryPlanning);
        Assert.Contains(snapshot.Issues, issue => issue.Code == "CAP-013");
    }

    [Fact]
    public void DrawingIdentity_IsPreservedForCrossDocumentIsolation()
    {
        CadDrawingGeometryContext2D snapshot = Normalize(Drawing(
            token: "OPEN-DOCUMENT-UUID",
            blocks: [Block(key: "OPEN-DOCUMENT-UUID:A")]));
        Assert.Equal("OPEN-DOCUMENT-UUID", snapshot.DrawingToken);
        Assert.Equal("Example.dwg", snapshot.DrawingName);
    }
}
