using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using Xunit;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadNlPlacementRevisionParserTests
{
    private static BlockInsertionRequest Original() => new()
    {
        OriginalText = "Inserta un rack SC2 a la derecha del seleccionado dejando 500 milímetros.",
        Kind = CadInstructionKind.Insert,
        BlockName = "RACK_SC2_A",
        Quantity = 1,
        Attributes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["HEIGHT"] = "12000", ["CAPACITY"] = "40"
        },
        Placement = new PlacementSpecification
        {
            Reference = PlacementReference.SelectedEntity,
            Direction = RelativeDirection.Right,
            InterBlockSpacingMm = 500,
            MinimumClearanceMm = 0
        }
    };

    [Theory]
    [InlineData("Mejor colócalo debajo, dejando un metro de separación.", RelativeDirection.Below, 1000.0)]
    [InlineData("Ponlo arriba y con separación de 80 cm", RelativeDirection.Above, 800.0)]
    [InlineData("Mejor a la izquierda, dejando 1,5 metros de separación", RelativeDirection.Left, 1500.0)]
    [InlineData("Muévelo a la derecha con 2 metros", RelativeDirection.Right, 2000.0)]
    [InlineData("Colócalo encima con separación de 500 mm", RelativeDirection.Above, 500.0)]
    [InlineData("Déjalo abajo con separación de medio metro", RelativeDirection.Below, 500.0)]
    public void ChangesOnlySpatialConstraints(string text, RelativeDirection direction, double mm)
    {
        BlockInsertionRequest original = Original();
        Assert.True(CadNlPlacementRevisionParser.TryApply(original, text,
            out BlockInsertionRequest? revised, out string message), message);
        Assert.NotNull(revised);
        Assert.Equal(direction, revised!.Placement.Direction);
        Assert.Equal(mm, revised.Placement.InterBlockSpacingMm);
        Assert.Equal(original.BlockName, revised.BlockName);
        Assert.Equal(original.Quantity, revised.Quantity);
        Assert.Equal(original.Placement.Reference, revised.Placement.Reference);
        Assert.Equal(original.Attributes["HEIGHT"], revised.Attributes["HEIGHT"]);
        Assert.Equal(original.Attributes["CAPACITY"], revised.Attributes["CAPACITY"]);
        Assert.Equal(RelativeDirection.Right, original.Placement.Direction);
        Assert.Equal(500, original.Placement.InterBlockSpacingMm);
    }

    [Fact]
    public void MultipleTurnsKeepUpdatedDirectionAndGap()
    {
        BlockInsertionRequest original = Original();
        Assert.True(CadNlPlacementRevisionParser.TryApply(original,
            "Mejor colócalo debajo, dejando un metro de separación.",
            out BlockInsertionRequest? second, out _));
        Assert.True(CadNlPlacementRevisionParser.TryApply(second!,
            "Mejor a la izquierda", out BlockInsertionRequest? third, out _));
        Assert.Equal(RelativeDirection.Left, third!.Placement.Direction);
        Assert.Equal(1000, third.Placement.InterBlockSpacingMm);
        Assert.Equal(original.Attributes["HEIGHT"], third.Attributes["HEIGHT"]);
    }

    [Theory]
    [InlineData("Mejor ponlo a la izquierda y cambia el modelo a SC3")]
    [InlineData("Colócalo debajo pero cambia la capacidad a 90")]
    [InlineData("Colócalo abajo, gíralo 90 grados")]
    [InlineData("Mejor ponlo abajo y borra la estantería")]
    [InlineData("Cambia la altura a 15000")]
    [InlineData("Separa el rack 2 metros de altura")]
    [InlineData("Muévelo derecha e izquierda")]
    [InlineData("ponlo debajo con 25 metros")]
    [InlineData("ponlo a la derecha con separación de 500 mm")]
    [InlineData("")]
    public void RejectsUnsupportedOrNoOpFollowups(string followUp)
    {
        Assert.False(CadNlPlacementRevisionParser.TryApply(Original(), followUp,
            out BlockInsertionRequest? updated, out string message));
        Assert.Null(updated);
        Assert.False(string.IsNullOrWhiteSpace(message));
    }

    [Fact]
    public void DoesNotSilentlyChangeSelectedReference()
    {
        BlockInsertionRequest original = Original();
        Assert.False(CadNlPlacementRevisionParser.TryApply(original,
            "Colócalo debajo del rack RK-007", out _, out _));
        Assert.Equal(PlacementReference.SelectedEntity, original.Placement.Reference);
    }
}
