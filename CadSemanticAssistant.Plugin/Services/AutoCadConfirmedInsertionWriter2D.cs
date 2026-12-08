using System.IO;
using System.Security.Cryptography;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;

namespace CadSemanticAssistant.Plugin.Services;

public sealed class CadAutoCadInsertResult2D
{
    public required bool Committed { get; init; }
    public required string Code { get; init; }
    public required string Message { get; init; }
    public IReadOnlyList<string> InsertedHandles { get; init; } = [];
}

/// <summary>
/// ONLY writer for v1.6/A3: one document lock, one transaction, snapshot recheck,
/// geometric+semantic gate, definition/ATTDEF checks, and all-or-nothing commit.
/// No transaction is committed on a failed precondition or thrown exception.
/// Call only after separate OPTION selection and explicit CONFIRM prompt.
/// </summary>
public sealed class AutoCadConfirmedInsertionWriter2D
{
    private const double GeometryToleranceMm = 0.001;

    public CadAutoCadInsertResult2D Commit(
        Document document,
        CadDrawingGeometryContext2D originalSnapshot,
        InteractiveConstraintResolutionSession selectedSession,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> attributesByProposalKey,
        string catalogPath,
        byte[] reviewedCatalogSha256, CadE2EProbeMode2D probeMode = CadE2EProbeMode2D.None)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(originalSnapshot);
        ArgumentNullException.ThrowIfNull(selectedSession);
        ArgumentNullException.ThrowIfNull(attributesByProposalKey);
        ArgumentNullException.ThrowIfNull(reviewedCatalogSha256);

        // E2E fault injection is never permitted on ordinary drawings.
        if (probeMode != CadE2EProbeMode2D.None &&
            !CadE2EProbePolicy2D.IsEligibleCopy(document.Name))
        {
            return Failed("E2E-001", "E2E probe requires a dedicated CadSemanticAssistant-Test-E2E-*.dwg COPY.");
        }

        // The confirmation prompt has already occurred. No prompts may take place
        // under this lock, and no separate read transaction is used after approval.
        using DocumentLock documentLock = document.LockDocument();
        using Transaction transaction = document.Database.TransactionManager.StartTransaction();

        if (!File.Exists(catalogPath) ||
            !SHA256.HashData(File.ReadAllBytes(catalogPath)).SequenceEqual(reviewedCatalogSha256))
        {
            return Failed("INS-002", "Catalog file changed since review; replan without inserting.");
        }

        JsonBlockCatalogProvider catalog = new(catalogPath); // fresh instance, not a stale cached catalog
        // E2E-STALE: simulate a newly inserted obstacle AFTER user approval,
        // but INSIDE the uncommitted transaction. The gate must reject the
        // changed drawing; disposing the transaction discards the obstacle.
        if (probeMode == CadE2EProbeMode2D.StaleObstacle)
        {
            BlockTable testTable = (BlockTable)transaction.GetObject(
                document.Database.BlockTableId, OpenMode.ForRead);
            BlockTableRecord testSpace = (BlockTableRecord)transaction.GetObject(
                testTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            CadGeometryBlockContext2D? first = originalSnapshot.Blocks.FirstOrDefault();
            if (first is null || !testTable.Has(first.Placement.BlockName))
            {
                return Failed("E2E-002", "No existing block definition for controlled stale-context probe.");
            }
            // Deliberately duplicate a catalog block, so the complete recapture
            // is still modelable but no longer matches the original snapshot.
            BlockReference transientObstacle = new(
                new Point3d(first.Placement.Pose.OriginMm.XMm,
                    first.Placement.Pose.OriginMm.YMm, 0),
                testTable[first.Placement.BlockName]);
            testSpace.AppendEntity(transientObstacle);
            transaction.AddNewlyCreatedDBObject(transientObstacle, true);
        }

        AutoCadGeometryContextReader2D reader = new();
        CapturedCadDrawing2D freshCapture = reader.CaptureForTransactionalRecheck(
            document, transaction, originalSnapshot.SelectedExistingKeys);
        CadDrawingGeometryContext2D fresh =
            new CadDrawingGeometryContextNormalizer2D(catalog).Normalize(freshCapture);

        CadInsertionGateResult2D gate = new CadDrawingInsertionApprovalGate2D(catalog).Authorize(
            originalSnapshot, fresh, selectedSession, attributesByProposalKey, true);
        if (!gate.CanCommit)
        {
            string context = probeMode == CadE2EProbeMode2D.StaleObstacle
                ? " [E2E: transient obstacle was NOT committed.]" : string.Empty;
            return Failed(gate.Code, gate.Explanation + context);
        }
        if (probeMode == CadE2EProbeMode2D.StaleObstacle)
        {
            // Fail closed even if the gate is accidentally weakened later.
            return Failed("E2E-003", "ERROR: stale probe was unexpectedly authorized. No commit.");
        }

        Database database = document.Database;
        BlockTable blockTable = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
        LayerTable layerTable = (LayerTable)transaction.GetObject(database.LayerTableId, OpenMode.ForRead);
        BlockTableRecord modelSpace = (BlockTableRecord)transaction.GetObject(
            blockTable[BlockTableRecord.ModelSpace], OpenMode.ForRead);

        // The entire obstacle model must agree with the catalog, not just the
        // proposed block. A renamed or redefined legacy block cannot silently
        // invalidate the collision check.
        foreach (string modelName in fresh.Blocks.Select(value => value.Placement.BlockName)
            .Concat(gate.Proposed.Select(value => value.BlockName))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            CatalogBlockDefinition? expected = catalog.GetCatalog().FindByBlockName(modelName);
            if (expected is null || !blockTable.Has(modelName))
            {
                return Failed("INS-006", $"Definition {modelName} not available for footprint verification.");
            }
            BlockTableRecord actualDefinition = (BlockTableRecord)transaction.GetObject(
                blockTable[modelName], OpenMode.ForRead);
            if (!IsGeometryIdenticalToCatalog(actualDefinition, expected.Footprint, transaction))
            {
                return Failed("INS-006", $"Block definition {modelName} is not equal to catalog geometry.");
            }
        }

        // Preflight ALL definitions before opening Model Space for write. The
        // experimental insertion contract requires an ATTDEF for every required
        // catalog attribute, including INSTANCE_CODE; never fabricate one silently.
        Dictionary<string, InsertDefinition> definitions = new(StringComparer.OrdinalIgnoreCase);
        foreach (CadBlockPlacement2D placement in gate.Proposed)
        {
            if (!definitions.ContainsKey(placement.BlockName))
            {
                CatalogBlockDefinition? model = catalog.GetCatalog().FindByBlockName(placement.BlockName);
                if (model is null || !model.InsertionEnabled ||
                    !blockTable.Has(model.BlockName) || !layerTable.Has(model.Layer))
                {
                    return Failed("INS-005", $"Definition/layer for {placement.BlockName} missing or disabled.");
                }
                BlockTableRecord blockDefinition = (BlockTableRecord)transaction.GetObject(
                    blockTable[model.BlockName], OpenMode.ForRead);
                LayerTableRecord layerDefinition = (LayerTableRecord)transaction.GetObject(
                    layerTable[model.Layer], OpenMode.ForRead);
                if (layerDefinition.IsLocked || layerDefinition.IsFrozen || layerDefinition.IsOff)
                {
                    return Failed("INS-005", $"The target layer {model.Layer} must be unlocked and visible.");
                }
                if (!IsGeometryIdenticalToCatalog(blockDefinition, model.Footprint, transaction))
                {
                    return Failed("INS-006", $"Definition {model.BlockName} differs from its catalog footprint; no insertions.");
                }
                Dictionary<string, AttributeDefinition> attdefs = new(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId entityId in blockDefinition)
                {
                    if (transaction.GetObject(entityId, OpenMode.ForRead) is AttributeDefinition attribute)
                    {
                        if (!attdefs.TryAdd(attribute.Tag, attribute) || attribute.Constant)
                        {
                            return Failed("INS-005", $"Duplicate or constant attribute definition in {model.BlockName}.");
                        }
                    }
                }
                foreach (CatalogAttributeDefinition attribute in model.Attributes.Where(value => value.RequiredOnInsertion))
                {
                    if (!attdefs.ContainsKey(attribute.Name))
                    {
                        return Failed("INS-005", $"Missing ATTDEF '{attribute.Name}' in {model.BlockName}. " +
                            "For the seeded test drawing, run CSA_PREPARE_TEST_ATTRDEFS on a COPY.");
                    }
                }
                // Additional noncatalog tags can be defaulted in AutoCAD; the
                // catalog-required tags must always have explicit values.
                definitions.Add(model.BlockName, new InsertDefinition(blockDefinition.ObjectId, model.Layer, attdefs));
            }
        }

        modelSpace.UpgradeOpen();
        List<string> inserted = new(gate.Proposed.Count);
        foreach (CadBlockPlacement2D placement in gate.Proposed)
        {
            InsertDefinition definition = definitions[placement.BlockName];
            BlockReference reference = new(
                new Point3d(placement.Pose.OriginMm.XMm, placement.Pose.OriginMm.YMm, 0),
                definition.DefinitionId)
            {
                Layer = definition.Layer,
                Rotation = placement.Pose.RotationRadians,
                ScaleFactors = new Scale3d(1, 1, 1)
            };
            modelSpace.AppendEntity(reference);
            transaction.AddNewlyCreatedDBObject(reference, true);
            IReadOnlyDictionary<string, string?> values = attributesByProposalKey[placement.Key];
            foreach (KeyValuePair<string, AttributeDefinition> entry in definition.Attributes)
            {
                AttributeReference instanceAttribute = new();
                instanceAttribute.SetAttributeFromBlock(entry.Value, reference.BlockTransform);
                if (values.TryGetValue(entry.Key, out string? value) && value is not null)
                {
                    instanceAttribute.TextString = value;
                }
                reference.AttributeCollection.AppendAttribute(instanceAttribute);
                transaction.AddNewlyCreatedDBObject(instanceAttribute, true);
            }
            inserted.Add(reference.Handle.ToString());
            if (CadE2EProbePolicy2D.AbortAfterAppend(probeMode, inserted.Count))
            {
                // This executes AFTER BlockReference and AttributeReferences are
                // appended, BEFORE transaction.Commit(). Disposal rolls all back.
                return Failed("E2E-ROLLBACK", $"Injected failure after {inserted.Count} of " +
                    $"{gate.Proposed.Count} block(s). Transaction not committed; verify snapshot.");
            }
        }
        if (probeMode != CadE2EProbeMode2D.None)
        {
            return Failed("E2E-004", "E2E probe never commits; expected fault was not reached.");
        }

        // Only this line makes DWG changes durable. Failure before commit leaves
        // all appended blocks and attributes uncommitted in the same transaction.
        transaction.Commit();
        return new CadAutoCadInsertResult2D
        {
            Committed = true,
            Code = "INS-200",
            Message = $"Committed {inserted.Count} catalog block(s) after atomic revalidation.",
            InsertedHandles = inserted.AsReadOnly()
        };
    }

    private static CadAutoCadInsertResult2D Failed(string code, string message) =>
        new() { Committed = false, Code = code, Message = message };

    private static bool IsGeometryIdenticalToCatalog(BlockTableRecord definition,
        CatalogFootprint footprint, Transaction transaction)
    {
        if (definition.IsFromExternalReference || definition.IsFromOverlayReference ||
            definition.IsLayout || definition.Origin.DistanceTo(Point3d.Origin) > GeometryToleranceMm)
        {
            return false;
        }
        List<Entity> geometry = [];
        foreach (ObjectId id in definition)
        {
            DBObject entity = transaction.GetObject(id, OpenMode.ForRead);
            if (entity is AttributeDefinition)
            {
                continue;
            }
            if (entity is not Entity drawable)
            {
                return false;
            }
            geometry.Add(drawable);
        }
        if (geometry.Count != 1)
        {
            return false;
        }
        if (string.Equals(footprint.Kind, "polygon", StringComparison.OrdinalIgnoreCase) &&
            geometry[0] is Polyline polyline && footprint.VerticesLocalMm is { Length: >= 3 } vertices &&
            polyline.Closed && polyline.NumberOfVertices == vertices.Length &&
            Math.Abs(polyline.Elevation) < GeometryToleranceMm &&
            Math.Abs(polyline.Thickness) < GeometryToleranceMm &&
            polyline.Normal.IsEqualTo(Vector3d.ZAxis))
        {
            for (int i = 0; i < vertices.Length; i++)
            {
                Point2d point = polyline.GetPoint2dAt(i);
                if (vertices[i].Length != 2 ||
                    Math.Abs(point.X - vertices[i][0]) > GeometryToleranceMm ||
                    Math.Abs(point.Y - vertices[i][1]) > GeometryToleranceMm ||
                    Math.Abs(polyline.GetBulgeAt(i)) > 1e-12 ||
                    Math.Abs(polyline.GetStartWidthAt(i)) > GeometryToleranceMm ||
                    Math.Abs(polyline.GetEndWidthAt(i)) > GeometryToleranceMm)
                {
                    return false;
                }
            }
            return true;
        }
        if (string.Equals(footprint.Kind, "circle", StringComparison.OrdinalIgnoreCase) &&
            geometry[0] is Circle circle && footprint.CenterLocalMm is { Length: 2 } center &&
            footprint.RadiusMm is double radius &&
            Math.Abs(circle.Center.X - center[0]) <= GeometryToleranceMm &&
            Math.Abs(circle.Center.Y - center[1]) <= GeometryToleranceMm &&
            Math.Abs(circle.Center.Z) <= GeometryToleranceMm &&
            Math.Abs(circle.Radius - radius) <= GeometryToleranceMm &&
            Math.Abs(circle.Thickness) <= GeometryToleranceMm &&
            circle.Normal.IsEqualTo(Vector3d.ZAxis))
        {
            return true;
        }
        return false;
    }

    private sealed record InsertDefinition(ObjectId DefinitionId, string Layer,
        IReadOnlyDictionary<string, AttributeDefinition> Attributes);
}
