using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(CadSemanticAssistant.Plugin.Commands.PrepareTestAttributeDefinitionsCommands))]

namespace CadSemanticAssistant.Plugin.Commands;

/// <summary>
/// EXPLICIT test-fixture migration. CSA_SEEDTESTDATA's historical definitions omit
/// INSTANCE_CODE. This helper adds its ATTDEF ONLY to named experimental models
/// in a COPY named CadSemanticAssistant-Test-*. NEVER automatic or implicit.
/// Legacy block references are left as-is and may remain without INSTANCE_CODE.
/// Always run only on a throwaway COPY of the seeded DWG.
/// </summary>
public sealed class PrepareTestAttributeDefinitionsCommands
{
    private static readonly string[] ExperimentalModels =
    [
        "RACK_SC1_A", "RACK_SC2_A", "RACK_SC3_A", "MACHINE_A", "MACHINE_B"
    ];

    [CommandMethod("CSA_PREPARE_TEST_ATTRDEFS", CommandFlags.Modal)]
    public void PrepareTestAttributes()
    {
        Document? document = AcadApplication.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }
        Editor editor = document.Editor;
        string name = Path.GetFileNameWithoutExtension(document.Name);
        if (!name.StartsWith("CadSemanticAssistant-Test-", StringComparison.OrdinalIgnoreCase))
        {
            editor.WriteMessage("\nBLOCKED: available only in CadSemanticAssistant-Test-*.dwg copies.\n");
            return;
        }
        editor.WriteMessage("\nCAUTION: This command changes SHARED block definitions by adding " +
            "a hidden INSTANCE_CODE ATTDEF. Existing block references are not rewritten. " +
            "Use only on a disposable DWG copy.");
        PromptResult confirmation = editor.GetString(new PromptStringOptions(
            "\nType PREPARE to modify experimental definitions: ") { AllowSpaces = false });
        if (confirmation.Status != PromptStatus.OK ||
            !string.Equals(confirmation.StringResult, "PREPARE", StringComparison.Ordinal))
        {
            editor.WriteMessage("\nCANCELLED. No writes.\n");
            return;
        }
        try
        {
            using DocumentLock documentLock = document.LockDocument();
            using Transaction transaction = document.Database.TransactionManager.StartTransaction();
            BlockTable table = (BlockTable)transaction.GetObject(document.Database.BlockTableId, OpenMode.ForRead);
            List<BlockTableRecord> needsAttribute = [];
            foreach (string model in ExperimentalModels)
            {
                if (!table.Has(model))
                {
                    continue;
                }
                BlockTableRecord definition = (BlockTableRecord)transaction.GetObject(table[model], OpenMode.ForRead);
                bool found = false;
                foreach (ObjectId entityId in definition)
                {
                    if (transaction.GetObject(entityId, OpenMode.ForRead) is AttributeDefinition attribute &&
                        string.Equals(attribute.Tag, "INSTANCE_CODE", StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    needsAttribute.Add(definition);
                }
            }
            foreach (BlockTableRecord definition in needsAttribute)
            {
                definition.UpgradeOpen();
                AttributeDefinition attribute = new()
                {
                    Tag = "INSTANCE_CODE",
                    Prompt = "INSTANCE_CODE",
                    TextString = string.Empty,
                    Position = Point3d.Origin,
                    Height = 200,
                    Invisible = true,
                    TextStyleId = document.Database.Textstyle
                };
                definition.AppendEntity(attribute);
                transaction.AddNewlyCreatedDBObject(attribute, true);
            }
            transaction.Commit();
            editor.WriteMessage($"\nPrepared {needsAttribute.Count} test definition(s). " +
                "No existing block references were rewritten. Save the COPY before testing insertion.\n");
        }
        catch (System.Exception exception)
        {
            editor.WriteMessage($"\nTest preparation failed: {exception.Message}. No successful commit reported.\n");
        }
    }
}
