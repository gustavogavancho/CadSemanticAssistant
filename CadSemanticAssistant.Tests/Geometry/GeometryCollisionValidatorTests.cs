using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class GeometryCollisionValidatorTests
{
    private static string CatalogPath => Path.Combine(AppContext.BaseDirectory, "TestData", "catalogo_bloques.v1.json");

    private static GeometryCollisionValidator CreateValidator()
    {
        return new GeometryCollisionValidator(new JsonBlockCatalogProvider(CatalogPath));
    }

    [Fact]
    public void ProposedRackCrossingExistingRack_ReportsGeom001()
    {
        GeometryCollisionValidationResult result = CreateValidator().Validate(
            [Placement("existing", "RACK_SC2_A", 0, 0)],
            [Placement("candidate", "RACK_SC1_A", 3500, 0)]);
        GeometryCollisionIssue issue = Assert.Single(result.Issues);
        Assert.Equal("GEOM-001", issue.RuleCode);
        Assert.Equal("candidate", issue.FirstKey);
        Assert.Equal("existing", issue.SecondKey);
        Assert.Equal(0, issue.MeasuredClearanceMm);
    }

    [Fact]
    public void ProposedRackTangentialToExisting_ReportsContact()
    {
        GeometryCollisionValidationResult result = CreateValidator().Validate(
            [Placement("old", "RACK_SC2_A", 0, 0)],
            [Placement("new", "RACK_SC2_A", 4000, 0)]);
        Assert.Equal("GEOM-001", Assert.Single(result.Issues).RuleCode);
    }

    [Fact]
    public void ProposedRackSeparatedByFiveHundred_RespectsClearance()
    {
        GeometryCollisionValidator validator = CreateValidator();
        CadBlockPlacement2D[] existing = [Placement("old", "RACK_SC2_A", 0, 0)];
        CadBlockPlacement2D[] proposed = [Placement("new", "RACK_SC2_A", 4500, 0)];

        Assert.True(validator.Validate(existing, proposed, 500).IsValid);
        GeometryCollisionIssue issue = Assert.Single(validator.Validate(existing, proposed, 600).Issues);
        Assert.Equal("GEOM-002", issue.RuleCode);
        Assert.Equal(500, issue.MeasuredClearanceMm, 6);
        Assert.Equal(600.0, issue.RequiredClearanceMm);
    }

    [Fact]
    public void OnlyProposedPairsAreComparedToOtherProposedPairsOnce()
    {
        GeometryCollisionValidationResult result = CreateValidator().Validate([], [
            Placement("a", "RACK_SC2_A", 0, 0),
            Placement("b", "RACK_SC2_A", 3500, 0),
            Placement("c", "RACK_SC2_A", 10000, 0)]);
        GeometryCollisionIssue issue = Assert.Single(result.Issues);
        Assert.Equal("a", issue.FirstKey);
        Assert.Equal("b", issue.SecondKey);
    }

    [Fact]
    public void ExistingExistingCollisions_AreNotReported()
    {
        GeometryCollisionValidationResult result = CreateValidator().Validate([
            Placement("old1", "MACHINE_A", 0, 0),
            Placement("old2", "MACHINE_B", 100, 0)],
            [Placement("new", "RACK_SC2_A", 10000, 0)]);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void RotatedRackCollidingWithMachine_IsDetected()
    {
        CadBlockPlacement2D rotatedRack = new()
        {
            Key = "rotated", BlockName = "RACK_SC2_A",
            Pose = new CadPose2D(new CadPoint2D(1000, 1000), Math.PI / 2)
        };
        GeometryCollisionValidationResult result = CreateValidator().Validate(
            [Placement("machine", "MACHINE_A", 1000, 1500)], [rotatedRack]);
        Assert.Equal("GEOM-001", Assert.Single(result.Issues).RuleCode);
    }

    [Fact]
    public void LegacyBlockWithoutInstanceCode_CanBeEvaluatedByStableKey()
    {
        GeometryCollisionValidationResult result = CreateValidator().Validate(
            [Placement("ObjectId:AA03", "MACHINE_A", 0, 0)],
            [Placement("Proposal:1", "RACK_SC2_A", 5000, 0)]);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void DuplicateInputKeys_AreRejected()
    {
        Assert.Throws<ArgumentException>(() => CreateValidator().Validate(
            [Placement("same", "MACHINE_A", 0, 0)],
            [Placement("same", "MACHINE_A", 5000, 0)]));
    }

    [Fact]
    public void UnknownBlock_DoesNotSilentlySkipCollision()
    {
        Assert.Throws<ArgumentException>(() => CreateValidator().Validate([], [
            Placement("bad", "NOT_REGISTERED", 0, 0)]));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidMinimumClearance_IsRejected(double clearance)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValidator().Validate([], [], clearance));
    }

    private static CadBlockPlacement2D Placement(string key, string block, double x, double y)
    {
        return new CadBlockPlacement2D
        {
            Key = key,
            BlockName = block,
            Pose = new CadPose2D(new CadPoint2D(x, y), 0)
        };
    }
}
