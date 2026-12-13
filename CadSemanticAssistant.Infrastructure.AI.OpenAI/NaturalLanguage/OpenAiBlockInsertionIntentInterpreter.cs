using System.Text;
using System.Text.Json;
using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Application.Insertions.Interpretetions;
using CadSemanticAssistant.Application.Interaction;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Insertions;
using OpenAI.Chat;

namespace CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;

/// <summary>
/// Separate from the v1.0 semantic QUERY interpreter. Interpret only:
/// never execute AutoCAD commands, infer CAD coordinates or modify drawings.
/// </summary>
public sealed class OpenAiBlockInsertionIntentInterpreter : IBlockInsertionIntentInterpreter
{
    private readonly IBlockCatalogProvider _catalogProvider;
    private readonly string? _apiKey;
    private readonly string? _model;
    private readonly string _effort;
    private ChatClient? _client;

    public OpenAiBlockInsertionIntentInterpreter(
        IBlockCatalogProvider catalogProvider,
        string? apiKey,
        string? model,
        string? reasoningEffort = null)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _apiKey = apiKey;
        _model = model;
        _effort = OpenAiNaturalLanguageQueryInterpreter.ParseReasoningEffort(reasoningEffort);
    }

    // Existing AutoCAD command and other clients continue using this method unchanged.
    public async Task<BlockInsertionRequest> InterpretAsync(
        string utterance,
        InteractionContext context,
        CancellationToken cancellationToken = default) =>
        (await InterpretWithUsageAsync(utterance, context, cancellationToken)).Request;

    /// <summary>Same interpretation with token counts for a reproducible benchmark.</summary>
    public async Task<InsertionInterpretationWithUsage> InterpretWithUsageAsync(
        string utterance,
        InteractionContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(utterance))
        {
            throw new ArgumentException("La instrucción no puede estar vacía.", nameof(utterance));
        }
        ArgumentNullException.ThrowIfNull(context);

        BlockCatalog catalog = _catalogProvider.GetCatalog();
        List<ChatMessage> messages =
        [
            new SystemChatMessage(BuildPrompt(catalog, context)),
            new UserChatMessage(utterance)
        ];
        ChatCompletionOptions options = new()
        {
#pragma warning disable OPENAI001
            ReasoningEffortLevel = _effort switch
            {
                "low" => ChatReasoningEffortLevel.Low,
                "medium" => ChatReasoningEffortLevel.Medium,
                _ => ChatReasoningEffortLevel.High
            },
#pragma warning restore OPENAI001
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                jsonSchemaFormatName: "cad_insertion_intent",
                jsonSchema: BinaryData.FromBytes(Encoding.UTF8.GetBytes(Schema)),
                jsonSchemaIsStrict: true)
        };
        ChatCompletion completion = await GetClient().CompleteChatAsync(
            messages, options, cancellationToken);
        string? json = completion.Content.FirstOrDefault()?.Text;
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException("OpenAI devolvió una respuesta vacía.");
        }
        BlockInsertionRequest request = ParseResponse(json, utterance);
        request = CatalogAttributeValueCanonicalizer.Normalize(request, catalog).Request;
        return new InsertionInterpretationWithUsage(
            request,
            completion.Usage?.InputTokenCount,
            completion.Usage?.OutputTokenCount,
            completion.Usage?.TotalTokenCount);
    }

    private ChatClient GetClient()
    {
        if (_client is not null)
        {
            return _client;
        }
        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            throw new InvalidOperationException("OPENAI_API_KEY no está configurada.");
        }
        if (string.IsNullOrWhiteSpace(_model))
        {
            throw new InvalidOperationException("CSA_OPENAI_MODEL no está configurada.");
        }
        _client = new ChatClient(_model, _apiKey);
        return _client;
    }

    internal static string BuildPrompt(BlockCatalog catalog, InteractionContext context)
    {
        StringBuilder prompt = new();
        prompt.AppendLine("""
            You are an intent INTERPRETER for a read-only CAD insertion prototype.
            Classify the instruction as Insert, Query, or Unsupported.
            If it is a query such as 'busca', 'cuenta', 'muestra', use Query;
            the existing query pipeline handles queries separately.
            An Insert instruction can request ONE block model with ANY quantity,
            including quantities outside the allowed domain range 1..6. Preserve
            the user's requested quantity exactly, and classify the intent as
            Insert even if the request would be rejected by SEM-005. The
            deterministic validator (not you) enforces quantity limits.
            If multiple DIFFERENT models are requested in one utterance, classify
            as Unsupported. NEVER silently omit any requested model or requirement.
            Map the requested model to the EXACT catalog blockName; unknown models
            must preserve their requested name for the deterministic validator.
            Attributes are explicitly stated user values ONLY. Return an empty
            attribute array when none were specified. Omit unspecified attributes
            entirely: NEVER emit an attribute with a null value just because it
            appears in the catalog. In particular, do NOT emit INSTANCE_CODE;
            the application generates provisional identities, and supplies fixed
            MODEL/TYPE attributes. Do NOT invent missing HEIGHT, CAPACITY,
            PARENT_CODE, FUNCTION or other values.
            For enumerated attributes, the catalog lists allowedValues. Interpret
            explicitly requested values by meaning, not only exact word matching.
            If the meaning uniquely matches one allowed value, return that exact
            canonical value, including its spelling and case. Do not copy a
            descriptive synonym when its meaning clearly identifies a listed value.
            For BEACON_A MODE, if both values are listed, Steady means continuous
            illumination without interruption; Flash means repeated transitions
            between illumination and darkness. These are semantic definitions,
            not additional permitted values. Apply them only to that block/attribute.
            Do not choose a value solely by eliminating a negated option, by
            default, or from ambiguous alternatives. Respect explicit corrections
            with a clear affirmative choice. Preserve genuinely unresolved or
            unsupported attribute constraints as original short phrases in
            unsupportedRequirements; never silently drop them or guess a value.
            An explicit postponement of an attribute choice is not a constraint:
            omit that attribute and do not list the postponement as unsupported.
            Distinguish such postponements from an actual ambiguous requirement.
            A clearly expressed supported attribute requirement is not unsupported
            merely because the user expressed it descriptively. Preserve unrelated
            unsupported requirements independently; do not remove them.
            Convert user-specified dimensions for catalog numeric attributes to
            catalog units (e.g. 12 m -> 12000 mm). Store numbers as strings
            with invariant decimal point and no unit text.
            Do NOT invent coordinates, CAD handles, ObjectIds or anchor IDs.
            For spatial requests, capture reference (SelectedEntity, InstanceCode,
            Unresolved, None), direction (Right, Left, Above, Below, None, Unresolved),
            spacing and clearance in mm. A statement 'esta máquina' can refer to
            SelectedEntity only when the utterance explicitly says selected/this.
            If it references 'MX100' as a model without uniquely identifying an
            instance, Reference=Unresolved, not InstanceCode.
            If a relative direction is requested WITHOUT specifying the reference
            object, use Reference=Unresolved (NOT None), e.g. 'a la derecha'
            means Direction=Right, Reference=Unresolved. Reference=None means
            no reference relationship was requested at all.
            'Al lado de esta maquina' means Reference=SelectedEntity and
            Direction=Unresolved: the side must be clarified. The 'al lado' phrase
            is already represented by that unresolved relationship, so do not
            list it again as an additional unsupported requirement.
            Capture OTHER spatial requirements that are not already represented
            by reference/direction/spacing/clearance, such as inside a specific
            area, along a wall, no collisions, rotations, etc., in
            unsupportedRequirements as ORIGINAL short phrases. Never discard
            independent requirements; do not duplicate already captured ones.
            A generic 'sin colisiones' goes to unsupportedRequirements until v1.4.
            Fill every schema field, use null for unspecified numeric/string values.
            This output is NOT an insertion command or a geometry-verified plan.
            """);
        prompt.AppendLine($"Selected semantic entities: {context.SelectedEntities.Count}.");
        prompt.AppendLine("CATALOG:");
        foreach (CatalogBlockDefinition block in catalog.CatalogItems)
        {
            prompt.AppendLine($"- {block.BlockName}, type={block.SemanticType}:");
            foreach (CatalogAttributeDefinition attribute in block.Attributes)
            {
                string fix = attribute.FixedValue is null ? "" : $", fixed={attribute.FixedValue}";
                string unit = attribute.Unit is null ? "" : $", unit={attribute.Unit}";
                string allowed = attribute.AllowedValues is { Length: > 0 }
                    ? $", allowedValues={JsonSerializer.Serialize(attribute.AllowedValues)}"
                    : string.Empty;
                prompt.AppendLine($"    {attribute.Name}: {attribute.Type}{fix}{unit}{allowed}");
            }
        }
        return prompt.ToString();
    }

    internal static BlockInsertionRequest ParseResponse(string json, string originalText)
    {
        AiInsertionDto? dto = JsonSerializer.Deserialize<AiInsertionDto>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (dto is null || dto.Placement is null)
        {
            throw new InvalidOperationException("La salida estructurada no es válida.");
        }
        if (!Enum.TryParse(dto.Intent, ignoreCase: true, out CadInstructionKind kind) ||
            !Enum.IsDefined(kind))
        {
            throw new InvalidOperationException("Intención de IA no reconocida.");
        }
        if (!Enum.TryParse(dto.Placement.Reference, true, out PlacementReference reference) ||
            !Enum.IsDefined(reference))
        {
            reference = PlacementReference.Unresolved;
        }
        if (!Enum.TryParse(dto.Placement.Direction, true, out RelativeDirection direction) ||
            !Enum.IsDefined(direction))
        {
            direction = RelativeDirection.Unresolved;
        }

        Dictionary<string, string?> attributes = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenAttributeNames = new(StringComparer.OrdinalIgnoreCase);
        foreach (AiAttributeDto attribute in dto.Attributes ?? [])
        {
            string name = attribute.Name?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name) || !seenAttributeNames.Add(name))
            {
                // Reject duplicate names even if one of the values is null.
                throw new InvalidOperationException("La IA devolvió atributos duplicados o sin nombre.");
            }
            if (attribute.Value is not null)
            {
                // A missing user attribute is ABSENT, not a null-valued key.
                // This leaves the deterministic validator to report SEM-002.
                attributes.Add(name, attribute.Value);
            }
        }
        if (reference == PlacementReference.None && direction != RelativeDirection.None)
        {
            // No silent loss of a relative direction without a reference object.
            reference = PlacementReference.Unresolved;
        }
        return new BlockInsertionRequest
        {
            OriginalText = originalText,
            Kind = kind,
            BlockName = dto.BlockName?.Trim() ?? string.Empty,
            Quantity = dto.Quantity,
            Attributes = attributes,
            Placement = new PlacementSpecification
            {
                Reference = reference,
                Direction = direction,
                ReferenceInstanceCode = dto.Placement.ReferenceInstanceCode,
                InterBlockSpacingMm = dto.Placement.InterBlockSpacingMm,
                MinimumClearanceMm = dto.Placement.MinimumClearanceMm,
                UnsupportedRequirements = dto.Placement.UnsupportedRequirements ?? []
            }
        };
    }

    internal sealed class AiInsertionDto
    {
        public string? Intent { get; set; }
        public string? BlockName { get; set; }
        public int Quantity { get; set; }
        public List<AiAttributeDto>? Attributes { get; set; }
        public AiPlacementDto? Placement { get; set; }
    }
    internal sealed class AiAttributeDto
    {
        public string Name { get; set; } = string.Empty;
        public string? Value { get; set; }
    }
    internal sealed class AiPlacementDto
    {
        public string? Reference { get; set; }
        public string? Direction { get; set; }
        public string? ReferenceInstanceCode { get; set; }
        public double? InterBlockSpacingMm { get; set; }
        public double? MinimumClearanceMm { get; set; }
        public List<string>? UnsupportedRequirements { get; set; }
    }

    // Strict JSON Schema compatible with the OpenAI.Chat 2.14.0 structured output pattern.
    private const string Schema = """
    {
      "type": "object",
      "additionalProperties": false,
      "properties": {
        "intent": { "type": "string", "enum": ["Insert", "Query", "Unsupported"] },
        "blockName": { "type": "string" },
        "quantity": { "type": "integer" },
        "attributes": {
          "type": "array",
          "items": {
            "type": "object", "additionalProperties": false,
            "properties": {
              "name": { "type": "string" },
              "value": { "type": ["string", "null"] }
            },
            "required": ["name", "value"]
          }
        },
        "placement": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "reference": { "type": "string", "enum": ["None", "SelectedEntity", "InstanceCode", "Unresolved"] },
            "direction": { "type": "string", "enum": ["None", "Right", "Left", "Above", "Below", "Unresolved"] },
            "referenceInstanceCode": { "type": ["string", "null"] },
            "interBlockSpacingMm": { "type": ["number", "null"] },
            "minimumClearanceMm": { "type": ["number", "null"] },
            "unsupportedRequirements": { "type": "array", "items": { "type": "string" } }
          },
          "required": ["reference", "direction", "referenceInstanceCode",
                       "interBlockSpacingMm", "minimumClearanceMm", "unsupportedRequirements"]
        }
      },
      "required": ["intent", "blockName", "quantity", "attributes", "placement"]
    }
    """;
}
