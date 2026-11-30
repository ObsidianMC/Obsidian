using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Obsidian.SourceGenerators.Registry;

/// <summary>
/// Generates vanilla's brain registries from what the asset generator dumps from the jar: <c>VanillaMemories</c>, a
/// typed public key per memory module type (<c>memory_module_types.json</c>), in <c>Obsidian.API</c>, and
/// <c>VanillaSensorTypes</c>, each sensor type's scan interval and memories (<c>sensor_types.json</c>), in
/// <c>Obsidian</c>.
/// </summary>
[Generator]
public sealed class BrainRegistriesGenerator : IIncrementalGenerator
{
    private const string MemoriesFile = "memory_module_types.json";
    private const string SensorsFile = "sensor_types.json";

    // Vanilla's value types and the API types the keys hold instead: the narrowest the API has. Hoglin,
    // AbstractPiglin, AgeableMob and ItemEntity have no API type of their own, so their keys take any IMob or IEntity
    // (docs/known-gaps/mob-brains.md).
    private static readonly Dictionary<string, string> types = new()
    {
        ["Void"] = "MemoryFlag",
        ["Unit"] = "MemoryFlag",
        ["Boolean"] = "bool",
        ["Integer"] = "int",
        ["Long"] = "long",
        ["UUID"] = "System.Guid",
        ["BlockPos"] = "Vector",
        ["Vec3"] = "VectorD",
        ["GlobalPos"] = "GlobalPos",
        ["LivingEntity"] = "ILiving",
        ["Hoglin"] = "IMob",
        ["AbstractPiglin"] = "IMob",
        ["Player"] = "IPlayer",
        ["Entity"] = "IEntity",
        ["ItemEntity"] = "IEntity",
        ["Mob"] = "IMob",
        ["AgeableMob"] = "IMob",
        ["NearestVisibleLivingEntities"] = "VisibleLivingEntities",
        ["WalkTarget"] = "WalkTarget",
        ["PositionTracker"] = "PositionTarget",
        ["Path"] = "MemoryPath",
        ["DamageSource"] = "Obsidian.API.Entities.DamageSource",
        ["SpearAttack.SpearStatus"] = "SpearStatus",
    };

    // The codecs of the saved memories' value types (MemoryCodecs), by vanilla's type.
    private static readonly Dictionary<string, string> codecs = new()
    {
        ["Unit"] = "Flag",
        ["Boolean"] = "Bool",
        ["Integer"] = "Int",
        ["Long"] = "Long",
        ["UUID"] = "Uuid",
        ["BlockPos"] = "BlockPos",
        ["GlobalPos"] = "GlobalPos",
        ["List<GlobalPos>"] = "GlobalPosList",
        ["Set<GlobalPos>"] = "GlobalPosSet",
    };

    public void Initialize(IncrementalGeneratorInitializationContext ctx)
    {
        var files = ctx.AdditionalTextsProvider
            .Where(static file => Path.GetFileName(file.Path) is MemoriesFile or SensorsFile)
            .Select(static (file, ct) => (name: Path.GetFileName(file.Path), json: file.GetText(ct)!.ToString()))
            .Collect();

        ctx.RegisterSourceOutput(ctx.CompilationProvider.Combine(files),
            static (spc, source) => Generate(spc, source.Left, source.Right));
    }

    private static void Generate(SourceProductionContext context, Compilation compilation,
        ImmutableArray<(string name, string json)> files)
    {
        var file = compilation.AssemblyName switch
        {
            "Obsidian.API" => MemoriesFile,
            "Obsidian" => SensorsFile,
            _ => null,
        };
        if (file is null)
            return;

        var json = files.FirstOrDefault(entry => entry.name == file).json;
        if (json is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(new DiagnosticDescriptor("OBSBR001", "Missing brain registry",
                "{0} was not generated; run the asset generator", "Obsidian", DiagnosticSeverity.Error, true),
                Location.None, file));
            return;
        }

        if (file == MemoriesFile)
            GenerateMemories(context, json);
        else
            GenerateSensors(context, json);
    }

    private static void GenerateMemories(SourceProductionContext context, string json)
    {
        var builder = new StringBuilder();
        builder.AppendLine(ApiDocs.MissingDocsPragma);
        builder.AppendLine("namespace Obsidian.API.AI;");
        builder.AppendLine();
        builder.AppendLine("/// <summary>");
        builder.AppendLine("/// Vanilla's memory module types, generated from the jar, in its order. Keys with a codec are saved with the mob.");
        builder.AppendLine("/// </summary>");
        builder.AppendLine("public static class VanillaMemories");
        builder.AppendLine("{");

        using var document = JsonDocument.Parse(json);
        foreach (var memory in document.RootElement.EnumerateArray())
        {
            var id = memory.GetProperty("id").GetString()!;
            var vanillaType = memory.GetProperty("type").GetString()!;
            var saved = memory.GetProperty("saved").GetBoolean();
            var type = MapType(vanillaType);
            if (type is null || (saved && !codecs.ContainsKey(vanillaType)))
            {
                context.ReportDiagnostic(Diagnostic.Create(new DiagnosticDescriptor("OBSBR002",
                    "Unmapped memory type", "The memory {0} holds {1}, which has no API type or codec here",
                    "Obsidian", DiagnosticSeverity.Error, true), Location.None, id, vanillaType));
                continue;
            }

            var codec = saved ? $"MemoryCodecs.{codecs[vanillaType]}" : "null";
            var name = NameHelper.ToPascalCase(id.Substring(id.IndexOf(':') + 1));
            var summaryType = EscapeXml(vanillaType) + (saved ? ", saved" : string.Empty);
            builder.AppendLine($"    /// <summary>Vanilla's <c>{id}</c> memory ({summaryType}).</summary>");
            builder.AppendLine($"    public static readonly MemoryKey<{type}> {name} = MemoryKey.Vanilla<{type}>(\"{id}\", {codec});");
            builder.AppendLine();
        }

        builder.AppendLine("}");
        context.AddSource("VanillaMemories.g.cs", builder.ToString());
    }

    // Vanilla's generic type names, such as List<UUID>, in a doc comment.
    private static string EscapeXml(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string? MapType(string vanillaType)
    {
        foreach (var collection in new[] { "List", "Set" })
        {
            var prefix = collection + "<";
            if (!vanillaType.StartsWith(prefix) || !vanillaType.EndsWith(">"))
                continue;

            var element = MapType(vanillaType.Substring(prefix.Length, vanillaType.Length - prefix.Length - 1));
            return element is null ? null : $"IReadOnly{collection}<{element}>";
        }
        return types.TryGetValue(vanillaType, out var type) ? type : null;
    }

    private static void GenerateSensors(SourceProductionContext context, string json)
    {
        var builder = new StringBuilder();
        builder.AppendLine("#nullable enable");
        builder.AppendLine("namespace Obsidian.Entities.AI.Brain;");
        builder.AppendLine();
        builder.AppendLine("/// <summary>Vanilla's sensor types, generated from the jar: each one's scan interval and the memories it registers.</summary>");
        builder.AppendLine("internal static class VanillaSensorTypes");
        builder.AppendLine("{");
        builder.AppendLine("    public static readonly IReadOnlyDictionary<string, SensorTypeInfo> All = new Dictionary<string, SensorTypeInfo>");
        builder.AppendLine("    {");

        using var document = JsonDocument.Parse(json);
        foreach (var sensor in document.RootElement.EnumerateArray())
        {
            var id = sensor.GetProperty("id").GetString()!;
            var interval = sensor.GetProperty("interval").GetInt32();
            var memories = sensor.GetProperty("memories").EnumerateArray().Select(memory => $"\"{memory.GetString()}\"");
            builder.AppendLine($"        [\"{id}\"] = new(\"{id}\", {interval}, [{string.Join(", ", memories)}]),");
        }

        builder.AppendLine("    };");
        builder.AppendLine("}");
        context.AddSource("VanillaSensorTypes.g.cs", builder.ToString());
    }
}
