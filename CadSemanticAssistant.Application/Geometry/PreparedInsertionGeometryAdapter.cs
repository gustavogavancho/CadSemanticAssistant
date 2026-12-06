using System.Globalization;
using CadSemanticAssistant.Application.Insertions.Interpretetions;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Connects the completed v1.3 semantic preparation to the read-only v1.4/A2
/// geometric planner. The AutoCAD adapter must separately supply existing poses,
/// optional INSTANCE_CODE values, selection keys and/or an absolute insertion point.
/// </summary>
public static class PreparedInsertionGeometryAdapter
{
    public static RelativePlacementPlanRequest FromPreparation(
        InsertionPreparationResult prepared,
        IReadOnlyList<ExistingGeometryReference2D> existingGeometry,
        IReadOnlyList<string> selectedExistingKeys,
        CadPoint2D? absoluteOriginMm = null,
        RelativeDirection absoluteBatchDirection = RelativeDirection.None,
        double rotationRadians = 0,
        string proposalKeyPrefix = "Candidate",
        double defaultReferenceGapMm = 500,
        double defaultInterBlockGapMm = 500)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(existingGeometry);
        ArgumentNullException.ThrowIfNull(selectedExistingKeys);

        if (!prepared.CanProceedToGeometry || prepared.Batch is null)
        {
            throw new InvalidOperationException(
                "Semantic preparation must be valid and fully clarified before geometric planning.");
        }

        if (string.IsNullOrWhiteSpace(proposalKeyPrefix) || !double.IsFinite(rotationRadians))
        {
            throw new ArgumentException("Proposal prefix and rotation must be valid.");
        }

        List<ProposedGeometryItem2D> proposed = new(prepared.Batch.Proposed.Count);
        for (int index = 0; index < prepared.Batch.Proposed.Count; index++)
        {
            BlockInsertionDraft draft = prepared.Batch.Proposed[index];
            if (draft is null || string.IsNullOrWhiteSpace(draft.BlockName))
            {
                throw new InvalidOperationException("Prepared insertion contains an invalid draft.");
            }

            proposed.Add(new ProposedGeometryItem2D
            {
                Key = proposalKeyPrefix + ":" + (index + 1).ToString("D3", CultureInfo.InvariantCulture),
                BlockName = draft.BlockName,
                RotationRadians = rotationRadians
            });
        }

        return new RelativePlacementPlanRequest
        {
            Existing = existingGeometry,
            Proposed = proposed.AsReadOnly(),
            Specification = prepared.Placement,
            SelectedExistingKeys = selectedExistingKeys,
            AbsoluteOriginMm = absoluteOriginMm,
            AbsoluteBatchDirection = absoluteBatchDirection,
            DefaultReferenceGapMm = defaultReferenceGapMm,
            DefaultInterBlockGapMm = defaultInterBlockGapMm
        };
    }
}
