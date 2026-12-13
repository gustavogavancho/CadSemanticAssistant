using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;
using Xunit;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadNlDrawingSnapshotGuardTests
{
    [Fact]
    public void SameDrawingAfterPickfirstDisappears_IsAccepted()
    {
        Assert.True(CadNlDrawingSnapshotGuard.IsUnchanged(Snapshot(), Snapshot(selected: false)));
    }

    [Fact]
    public void AMovedExistingBlock_PreventsReplanning()
    {
        Assert.False(CadNlDrawingSnapshotGuard.IsUnchanged(Snapshot(), Snapshot(x: 125)));
    }

    [Fact]
    public void ChangedAttributes_PreventReplanning()
    {
        Assert.False(CadNlDrawingSnapshotGuard.IsUnchanged(Snapshot(), Snapshot(height: "9999")));
    }

    [Fact]
    public void DifferentDrawingToken_PreventsReplanning()
    {
        Assert.False(CadNlDrawingSnapshotGuard.IsUnchanged(Snapshot(), Snapshot(token: "other")));
    }

    [Fact]
    public void NewUnmodeledGeometry_PreventsReplanning()
    {
        Assert.False(CadNlDrawingSnapshotGuard.IsUnchanged(Snapshot(), Snapshot(blocked: true)));
    }

    private static CadDrawingGeometryContext2D Snapshot(double x = 0, bool selected = true,
        string height = "12000", string token = "drawing", bool blocked = false)
    {
        CadBlockPlacement2D placement = new()
        {
            Key = token + ":349", BlockName = "RACK_SC2_A",
            Pose = new CadPose2D(new CadPoint2D(x, 0), 0)
        };
        Dictionary<string, string?> attributes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["HEIGHT"] = height, ["MODEL"] = "SC2"
        };
        return new CadDrawingGeometryContext2D
        {
            DrawingToken = token,
            DrawingName = "CadSemanticAssistant-Test-v18a4.dwg",
            Blocks = [new CadGeometryBlockContext2D
            {
                Placement = placement, Layer = "CSA-RACKS", Attributes = attributes
            }],
            Existing = [new ExistingGeometryReference2D { Placement = placement }],
            SelectedExistingKeys = selected ? [placement.Key] : [],
            Issues = blocked ? [new CadGeometryCaptureIssue2D("CAP-005", "unknown entity")] : []
        };
    }
}
