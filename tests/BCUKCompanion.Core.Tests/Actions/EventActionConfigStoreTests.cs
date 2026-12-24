using BCUKCompanion.Core.Actions;
using Xunit;

namespace BCUKCompanion.Core.Tests.Actions;

internal sealed record TestConfig
{
    public List<EventActionMapping> Mappings { get; init; } = [];
}

internal sealed class TestConfigStore(string dataFolderName, EventActionTypeRegistry registry)
    : EventActionConfigStore<TestConfig>(dataFolderName, "test-config.json", registry);

internal sealed class NamedConfigStore(string configFileName)
    : EventActionConfigStore<TestConfig>("BCUKCompanion.Core.Tests.Unused", configFileName, new EventActionTypeRegistry());

public sealed class EventActionConfigStoreTests : IDisposable
{
    private readonly string dataFolderName = $"BCUKCompanion.Core.Tests.{Guid.NewGuid():N}";
    private readonly TestConfigStore store;

    public EventActionConfigStoreTests()
    {
        store = new TestConfigStore(dataFolderName, new EventActionTypeRegistry());
    }

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(store.ConfigFilePath)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CopyAction_ReturnsASeparateObjectWithTheSameValues()
    {
        var store = new TestConfigStore("copy", new EventActionTypeRegistry());
        var original = new DelayAction { DelaySeconds = 2 };

        var copy = Assert.IsType<DelayAction>(store.CopyAction(original));
        copy.DelaySeconds = 9;

        Assert.NotSame(original, copy);
        Assert.Equal(2, original.DelaySeconds);
    }

    [Theory]
    [InlineData("""{"kind":"gone","level":3}""")]
    [InlineData("null")]
    public void CopyAction_CopiesAnUnrecognizedActionUnchanged(string json)
    {
        var store = new TestConfigStore("copy", new EventActionTypeRegistry());
        var original = new UnrecognizedEventAction("gone", json, "Unknown.");

        var copy = Assert.IsType<UnrecognizedEventAction>(store.CopyAction(original));

        Assert.NotSame(original, copy);
        Assert.Equal(json, copy.RawJson);
    }

    [Fact]
    public void CopyAction_OfAnUnregisteredKind_Throws()
    {
        var store = new TestConfigStore("copy", new EventActionTypeRegistry());

        var ex = Assert.Throws<InvalidOperationException>(() => store.CopyAction(new UnregisteredAction()));

        Assert.Contains("unregistered", ex.Message);
    }

    private sealed class UnregisteredAction : IEventAction
    {
        public string Kind => "unregistered";

        public string Describe(IEventActionContext context) => Kind;

        public IReadOnlyList<string> Validate(IEventActionContext context) => [];

        public Task<bool> ExecuteAsync(IEventActionContext context, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    [Fact]
    public void Constructor_RootedConfigFileName_Throws()
    {
        var rooted = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "config.json");

        var ex = Assert.Throws<ArgumentException>(() => new NamedConfigStore(rooted));

        Assert.Equal("configFileName", ex.ParamName);
    }

    [Fact]
    public void Constructor_ConfigFileNameClimbingOutOfTheDataFolder_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => new NamedConfigStore(Path.Combine("..", "config.json")));

        Assert.Equal("configFileName", ex.ParamName);
    }

    [Fact]
    public void Constructor_RelativeConfigFileName_ResolvesInsideTheDataFolder()
    {
        var namedStore = new NamedConfigStore(Path.Combine("sub", "config.json"));

        Assert.EndsWith(Path.Combine("BCUKCompanion.Core.Tests.Unused", "sub", "config.json"), namedStore.ConfigFilePath);
    }

    [Fact]
    public void Load_MissingFile_ReturnsNewConfig()
    {
        var config = store.Load();

        Assert.Empty(config.Mappings);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsTheRewardId()
    {
        var config = new TestConfig
        {
            Mappings = [new EventActionMapping("Hydrate!", []) { RewardId = "reward-1" }, new EventActionMapping("Stretch", [])],
        };

        store.Save(config);
        var loaded = store.Load();

        Assert.Equal(["reward-1", null], loaded.Mappings.Select(m => m.RewardId));
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsMappings()
    {
        var config = new TestConfig { Mappings = [new EventActionMapping("Hydrate!", [new DelayAction { DelaySeconds = 5 }])] };

        store.Save(config);
        var loaded = store.Load();

        var mapping = Assert.Single(loaded.Mappings);
        Assert.Equal("Hydrate!", mapping.RewardTitle);
        var action = Assert.IsType<DelayAction>(Assert.Single(mapping.Actions));
        Assert.Equal(5, action.DelaySeconds);
    }

    [Fact]
    public void Load_CorruptFile_BacksUpAndReturnsNewConfig()
    {
        var directory = Path.GetDirectoryName(store.ConfigFilePath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(store.ConfigFilePath, "{ not valid json");

        var config = store.Load();

        Assert.Empty(config.Mappings);
        Assert.True(File.Exists(store.ConfigFilePath + ".bak"));
    }

    // Runs on Windows too: there the move onto a folder fails with UnauthorizedAccessException, not IOException.
    [Fact]
    [Trait("Platform", "Windows")]
    public void Save_FailedWrite_LeavesNoTempFileAndThrows()
    {
        Directory.CreateDirectory(store.ConfigFilePath);

        Exception ex = Assert.ThrowsAny<Exception>(() => store.Save(new TestConfig()));

        Assert.True(ex is IOException or UnauthorizedAccessException, ex.ToString());
        Assert.False(File.Exists(store.ConfigFilePath + ".tmp"));
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsCommandMappingsAsAString()
    {
        store.Save(new TestConfig { Mappings = [new EventActionMapping("Lights", [], EventActionTriggerKind.Command)] });

        Assert.Contains("\"TriggerKind\": \"Command\"", File.ReadAllText(store.ConfigFilePath));
        Assert.Equal(EventActionTriggerKind.Command, Assert.Single(store.Load().Mappings).TriggerKind);
    }

    [Fact]
    public void Load_ConfigSavedBeforeTriggerKinds_DefaultsToReward()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(store.ConfigFilePath)!);
        File.WriteAllText(store.ConfigFilePath, """{"Mappings":[{"RewardTitle":"Hydrate!","Actions":[]}]}""");

        var mapping = Assert.Single(store.Load().Mappings);

        Assert.Equal("Hydrate!", mapping.RewardTitle);
        Assert.Equal(EventActionTriggerKind.Reward, mapping.TriggerKind);
    }
}

internal sealed class HookedTestConfigStore(string dataFolderName, EventActionTypeRegistry registry)
    : EventActionConfigStore<TestConfig>(dataFolderName, "test-config.json", registry)
{
    public int CreateWhenMissingCalls { get; private set; }

    protected override TestConfig CreateWhenMissing()
    {
        CreateWhenMissingCalls++;
        var migrated = new TestConfig { Mappings = [new EventActionMapping("Migrated", [])] };
        Save(migrated);
        return migrated;
    }

    protected override TestConfig OnLoaded(TestConfig config) =>
        config with { Mappings = config.Mappings.Where(m => m.RewardTitle != "Invalid").ToList() };
}

public sealed class EventActionConfigStoreHookTests : IDisposable
{
    private readonly HookedTestConfigStore store =
        new($"BCUKCompanion.Core.Tests.{Guid.NewGuid():N}", new EventActionTypeRegistry());

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(store.ConfigFilePath)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Load_MissingFile_UsesCreateWhenMissingOnce()
    {
        Assert.Equal("Migrated", Assert.Single(store.Load().Mappings).RewardTitle);
        Assert.Equal("Migrated", Assert.Single(store.Load().Mappings).RewardTitle);

        Assert.Equal(1, store.CreateWhenMissingCalls);
    }

    [Fact]
    public void Load_ExistingFile_PassesThroughOnLoaded()
    {
        store.Save(new TestConfig { Mappings = [new EventActionMapping("Invalid", []), new EventActionMapping("Valid", [])] });

        Assert.Equal("Valid", Assert.Single(store.Load().Mappings).RewardTitle);
        Assert.Equal(0, store.CreateWhenMissingCalls);
    }

    [Fact]
    public void Load_CorruptFile_PassesThroughOnLoadedWithoutMigrating()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(store.ConfigFilePath)!);
        File.WriteAllText(store.ConfigFilePath, "{ not valid json");

        Assert.Empty(store.Load().Mappings);
        Assert.Equal(0, store.CreateWhenMissingCalls);
    }

    [Fact]
    public void Load_FileWithAnUnknownActionKind_KeepsEveryOtherActionAndSavesTheUnknownOneBack()
    {
        var directory = Path.GetDirectoryName(store.ConfigFilePath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(store.ConfigFilePath, """
            {"Mappings":[{"RewardTitle":"Hydrate!","Actions":[
              {"kind":"delay","DelaySeconds":5},
              {"kind":"wiz.removedKind","DeviceId":"abc"}
            ]}]}
            """);

        var loaded = store.Load();

        var mapping = Assert.Single(loaded.Mappings);
        Assert.IsType<DelayAction>(mapping.Actions[0]);
        Assert.Equal("wiz.removedKind", Assert.IsType<UnrecognizedEventAction>(mapping.Actions[1]).Kind);
        Assert.False(File.Exists(store.ConfigFilePath + ".bak"));

        store.Save(loaded);
        var reloaded = store.Load();
        var kept = Assert.IsType<UnrecognizedEventAction>(Assert.Single(reloaded.Mappings).Actions[1]);
        using var keptJson = System.Text.Json.JsonDocument.Parse(kept.RawJson);
        Assert.Equal("abc", keptJson.RootElement.GetProperty("DeviceId").GetString());
    }
}
