using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.WorldData;
using Obsidian.API;
using Obsidian.API.World.Generator.RandomSources;
using System.Reflection;

namespace Obsidian.Tests.Fakes;

// Bind internal instrumentation once, outside measurement, without adding friend access to the server.
// Missing or renamed members fail at startup so a server change cannot silently invalidate the benchmark.
internal static class BenchAccess
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static readonly Action<Mob, bool> InitializeAi = Method<Mob>("InitializeAi")
        .CreateDelegate<Action<Mob, bool>>();

    public static readonly Func<Navigator, bool> CanUpdatePath = Method<Navigator>("CanUpdatePath")
        .CreateDelegate<Func<Navigator, bool>>();

    public static readonly Action<Entity, int> SetEntityId = Method<Entity>("set_EntityId")
        .CreateDelegate<Action<Entity, int>>();

    public static readonly Action<Entity, Guid> SetUuid = Method<Entity>("set_Uuid")
        .CreateDelegate<Action<Entity, Guid>>();

    private static readonly Action<World, string> SetFolder = Method<World>("UseFolder")
        .CreateDelegate<Action<World, string>>();

    private static readonly Action<AbstractLevel, TimeSpan> SetSaveBudget = Method<AbstractLevel>("set_EagerSaveTickBudget")
        .CreateDelegate<Action<AbstractLevel, TimeSpan>>();

    private static readonly Action<AbstractLevel, IRandomSource> SetGrowthRandom =
        Method<AbstractLevel>("set_GrowthRandom").CreateDelegate<Action<AbstractLevel, IRandomSource>>();

    private static readonly Func<Mob, Random> GetRandom = Method<Mob>("get_Random")
        .CreateDelegate<Func<Mob, Random>>();

    private static readonly FieldInfo EntityTimes = typeof(AbstractLevel).GetField("entityTypeTimes", Instance)
        ?? throw new MissingFieldException("AbstractLevel.entityTypeTimes");

    public static void UseFolder(this World world, string folder) => SetFolder(world, folder);

    public static void DisableSaves(World world) => SetSaveBudget(world, TimeSpan.Zero);

    public static void SeedLevel(World world, long seed) => SetGrowthRandom(world, new LegacyRandomSource(seed));

    public static Dictionary<Type, (double Ms, int Count)> Times(World world) =>
        (Dictionary<Type, (double Ms, int Count)>)EntityTimes.GetValue(world)!;

    public static void Seed(Mob mob, long seed)
    {
        var random = GetRandom(mob);
        var method = random.GetType().GetMethod("SetSeed", Instance)
            ?? throw new MissingMethodException("MobRandom.SetSeed");
        method.Invoke(random, [seed]);
    }

    public static IBlock Block(string name)
    {
        var registry = typeof(Mob).Assembly.GetType("Obsidian.Registries.BlocksRegistry", throwOnError: true)!;
        var getter = registry.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method => method.Name == "Get" && method.GetParameters() is var parameters
                && parameters.Length == 2 && parameters[0].ParameterType == typeof(string));
        return (IBlock)getter.Invoke(null, [name, null])!;
    }

    private static MethodInfo Method<T>(string name) => typeof(T).GetMethod(name, Instance)
        ?? throw new MissingMethodException(typeof(T).FullName, name);
}
