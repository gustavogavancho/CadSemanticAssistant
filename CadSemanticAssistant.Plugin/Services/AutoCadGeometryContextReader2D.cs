using System.Runtime.CompilerServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using CadSemanticAssistant.Application.Geometry;

namespace CadSemanticAssistant.Plugin.Services;

/// <summary>
/// Read-only AutoCAD boundary for v1.6/A1. Only direct model-space references are
/// converted; every other model-space entity is reported as an unmodeled obstacle.
/// The snapshot records the pick-first selection before prompting for any user text.
/// No OpenMode.ForWrite, no AppendEntity, no drawing changes.
/// </summary>
public sealed class AutoCadGeometryContextReader2D
{
    private static readonly ConditionalWeakTable<Document, DrawingIdentity> DrawingIdentities = new();

    public CapturedCadDrawing2D Capture(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Database database = document.Database;
        string drawingToken = DrawingIdentities.GetValue(document, static _ => new DrawingIdentity()).Value;

        // The command must use CommandFlags.UsePickSet; otherwise preselection may be lost.
        PromptSelectionResult pickFirst = document.Editor.SelectImplied();
        ObjectId[] selectedIds = pickFirst.Status == PromptStatus.OK && pickFirst.Value is not null
            ? pickFirst.Value.GetObjectIds()
            : [];

        List<CapturedCadBlock2D> blocks = [];
        List<string> nonBlocks = [];
        List<string> selected = [];

        using Transaction transaction = database.TransactionManager.StartTransaction();
        BlockTable blockTable = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
        BlockTableRecord modelSpace = (BlockTableRecord)transaction.GetObject(
            blockTable[BlockTableRecord.ModelSpace], OpenMode.ForRead);

        foreach (ObjectId objectId in modelSpace)
        {
            if (!objectId.IsValid || objectId.IsErased)
            {
                continue;
            }

            DBObject databaseObject = transaction.GetObject(objectId, OpenMode.ForRead);
            string key = drawingToken + ":" + databaseObject.Handle.ToString();
            if (databaseObject is not BlockReference blockReference)
            {
                nonBlocks.Add(key);
                continue;
            }

            BlockTableRecord rawDefinition = (BlockTableRecord)transaction.GetObject(
                blockReference.BlockTableRecord, OpenMode.ForRead);
            BlockTableRecord effectiveDefinition = blockReference.IsDynamicBlock
                ? (BlockTableRecord)transaction.GetObject(blockReference.DynamicBlockTableRecord, OpenMode.ForRead)
                : rawDefinition;
            bool isExternalReference = rawDefinition.IsFromExternalReference ||
                rawDefinition.IsFromOverlayReference || effectiveDefinition.IsFromExternalReference ||
                effectiveDefinition.IsFromOverlayReference;

            Dictionary<string, string?> attributes = new(StringComparer.OrdinalIgnoreCase);
            bool duplicateTags = false;
            foreach (ObjectId attributeId in blockReference.AttributeCollection)
            {
                if (!attributeId.IsValid || attributeId.IsErased)
                {
                    continue;
                }
                if (transaction.GetObject(attributeId, OpenMode.ForRead) is AttributeReference attribute)
                {
                    if (!attributes.TryAdd(attribute.Tag, attribute.TextString))
                    {
                        duplicateTags = true;
                    }
                }
            }

            Point3d position = blockReference.Position;
            Scale3d scale = blockReference.ScaleFactors;
            Vector3d normal = blockReference.Normal;
            blocks.Add(new CapturedCadBlock2D
            {
                Key = key,
                BlockName = effectiveDefinition.Name,
                Layer = blockReference.Layer,
                XMm = position.X,
                YMm = position.Y,
                ZMm = position.Z,
                RotationRadians = blockReference.Rotation,
                ScaleX = scale.X,
                ScaleY = scale.Y,
                ScaleZ = scale.Z,
                NormalX = normal.X,
                NormalY = normal.Y,
                NormalZ = normal.Z,
                IsDynamic = blockReference.IsDynamicBlock,
                IsExternalReference = isExternalReference,
                HasDuplicateAttributeTags = duplicateTags,
                Attributes = attributes
            });
        }

        // Selection might include entities not in model space; the normalizer flags them.
        foreach (ObjectId selectedId in selectedIds)
        {
            if (!selectedId.IsValid || selectedId.IsErased)
            {
                continue;
            }
            DBObject selectedObject = transaction.GetObject(selectedId, OpenMode.ForRead);
            selected.Add(drawingToken + ":" + selectedObject.Handle.ToString());
        }

        return new CapturedCadDrawing2D
        {
            DrawingToken = drawingToken,
            DrawingName = document.Name,
            InsertionUnitsCode = (int)database.Insunits,
            Blocks = blocks.AsReadOnly(),
            SelectedKeys = selected.AsReadOnly(),
            NonBlockEntityKeys = nonBlocks.AsReadOnly()
        };
    }

    private sealed class DrawingIdentity
    {
        public string Value { get; } = Guid.NewGuid().ToString("N");
    }
}
